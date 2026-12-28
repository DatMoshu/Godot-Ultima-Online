#if TOOLS
namespace GUO.Editor;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Godot;

/// <summary>Writes the live editor viewport and its visible GUO control tree for each review screen.</summary>
[Tool]
public partial class EditorScreens : Node
{
    internal const string Flag = "--guo-editor-screens";
    private const string OnlyFlag = "--guo-editor-screens-only";
    private const string Schema = "guo/editor-screen-measured@1";
    private const string IndexFile = "screens.measured.index.json";
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private sealed record Region(string Name, string Role, Node Root, Node FrameArea = null);
    private sealed record Skipped(string name, string reason);
    private readonly List<Region> _regions = new();
    private readonly List<string> _written = new();
    private readonly List<Skipped> _skipped = new();
    private readonly HashSet<string> _names = new(StringComparer.Ordinal);
    private string _out;
    private EditorData _data;
    private RunBar _run;
    private bool _started;
    private double _waited;
    private Regex _privateNames;

    internal SearchPopup Search { get; set; }
    internal AiDock Ai { get; set; }

    public EditorScreens() { }

    internal EditorScreens(string output, EditorData data, RunBar run, SearchPopup search, AiDock ai)
    {
        Name = "GuoEditorScreens";
        _out = Path.GetFullPath(output);
        _data = data;
        _run = run;
        Search = search;
        Ai = ai;
    }

    public override void _Process(double delta)
    {
        if (_out == null || _started) return;
        _waited += delta;
        if (_data.IsLoaded || _data.Error != null || _waited > 180 || DisplayServer.GetName() == "headless")
        {
            _started = true;
            _ = CaptureAsync();
        }
    }

    private async Task Frames(int count = 6)
    {
        for (int i = 0; i < count; i++)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if (!GodotObject.IsInstanceValid(this) || !IsInsideTree()) throw new OperationCanceledException();
        }
    }

    private async Task CaptureAsync()
    {
        try
        {
            if (DisplayServer.GetName() == "headless") throw new InvalidOperationException("Capture needs a windowed editor.");
            if (!_data.IsLoaded) throw new InvalidOperationException("Client data did not load. Check the editor data setup.");
            Directory.CreateDirectory(_out);
            File.Delete(Path.Combine(_out, IndexFile));
            SetPrivateNames();

            Window editor = EditorInterface.Singleton.GetBaseControl().GetWindow();
            editor.GuiEmbedSubwindows = true;
            EditorTour.SizeWindow(EditorTour.ParseWindowSize(EditorSmoke.ArgValue(EditorTour.SizeFlag)));
            await Frames(40);
            MainScreen("2D");
            await Frames(10);
            if (EditorSmoke.ArgValue(OnlyFlag) == "ai")
            {
                await CaptureAiAsync((GuoEditorPlugin)GetParent());
                GetTree().Quit();
                return;
            }

            await VisitAsync((GuoEditorPlugin)GetParent());

            // The full skip list belongs in every measured file, including skips discovered late in the run.
            foreach (string name in _written)
            {
                string path = Path.Combine(_out, name + ".measured.json");
                var measured = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path));
                measured["not_captured"] = JsonSerializer.SerializeToNode(_skipped);
                File.WriteAllText(path, measured.ToJsonString(JsonOptions));
            }

            WriteJson(IndexFile, new
            {
                schema = Schema,
                screens = _written.Select(name => new { name, png = name + ".png", measured = name + ".measured.json" }),
                not_captured = _skipped,
            });
            GD.Print($"[GUO editor screens] {_written.Count} captured, {_skipped.Count} skipped");
            GetTree().Quit();
        }
        catch (OperationCanceledException) when (!GodotObject.IsInstanceValid(this) || !IsInsideTree()) { }
        catch (Exception ex)
        {
            GD.PrintErr($"[GUO editor screens] {Clean(ex.Message)}");
            if (GodotObject.IsInstanceValid(this) && IsInsideTree()) GetTree().Quit(1);
        }
    }

    private static void MainScreen(string tab) => EditorInterface.Singleton.SetMainScreenEditor(tab);

    // Production entry points used by the tour and smoke suite. The capture pass changes
    // selection and visibility only and never invokes build, save, login or launch actions.
    private async Task VisitAsync(GuoEditorPlugin plugin)
    {
        // All known GUO roots contribute measurements whenever they are in the frame.
        // Their screen IDs are also the region IDs used to scope relative control paths.
        await VisitAssets();
        await VisitWorld(plugin);
        await VisitMain("mapgen", MapGenView.TabName, GuoEditorPlugin.MapGenMain);
        await VisitMain("store", StoreView.TabName, GuoEditorPlugin.StoreMain);
        await VisitMain("admin", AdminView.TabName, GuoEditorPlugin.AdminMain);
        await VisitMain("multi_editor", MultiEditView.TabName, GuoEditorPlugin.MultiEditMain);
        GumpStudio gumps = GuoEditorPlugin.GumpsMain;
        await VisitMain("gumps_view", "Gumps", gumps);
        gumps.ClientGumpDialog();
        Window gumpLibrary = await CaptureDialog("gumps_client_library", gumps);
        gumpLibrary.QueueFree();

        foreach (Region region in _regions.ToArray())
        {
            if (region.Root is not EditorDock dock) continue;
            plugin.HideBottomPanel();
            dock.MakeVisible();
            await Shot(region.Name, dock);
            await VisitTabs(region.Name, dock);
        }
        plugin.HideBottomPanel();
        if (AiFeatures.Enabled && GodotObject.IsInstanceValid(Ai))
        {
            _regions.Add(new("ai", "dock", Ai));
            Ai.ShowTab("Chat");
            await Shot("ai", Ai);
            foreach (string page in AiPages)
            {
                Ai.ShowTab(page);
                await Shot("ai_" + Id(page), Ai);
            }

            Ai.ShowTab("Chat");
            _regions.RemoveAt(_regions.Count - 1);
        }
        else
        {
            Skip("ai", "AI features are disabled in Editor Settings.");
            Skip("ai_setup", "AI features are disabled in Editor Settings.");
        }

        var search = Search;
        search.Open("backpack");
        _regions.Add(new("search", "dialog", search, Nodes(search).OfType<PanelContainer>().First()));
        await Shot("search", search);
        search.Close();
        _regions.RemoveAt(_regions.Count - 1);
        await Shot("run_bar", _run);

        // Press only the manager button. The same Run Bar handler opens the regular dialog.
        Nodes(_run).OfType<Button>().Single(button => button.AccessibilityName == "Manage servers")
            .EmitSignal(BaseButton.SignalName.Pressed);
        Window manager = await CaptureDialog("server_manager", _run);
        manager.QueueFree();

        Skip("shard_live", "Requires a shard and an editor bridge connection.");
        Skip("admin_live_actions", "Account, command and backup actions require a connected shard.");
        Skip("gumps_live_capture", "Requires the game client on a shard with the target gump open.");
        Skip("client_launch", "Starts an external game client.");
        Skip("server_build_and_launch", "Starts an external build or shard process.");
        Skip("asset_parity_comparison", "Requires the external uoasset program.");
        Skip("animation_external_editor", "Opens the external Pixelorama editor.");
    }

    internal void AddRegion(string name, string role, Node root) => _regions.Add(new(name, role, root));

    private async Task<Window> CaptureDialog(string name, Node owner)
    {
        Window window = Nodes(owner).OfType<Window>().Single(window => window.Visible);
        _regions.Add(new(name, "dialog", window));
        await Shot(name, window);
        await VisitTabs(name, window);
        _regions.RemoveAt(_regions.Count - 1);
        window.Hide();
        return window;
    }

    private async Task VisitAssets()
    {
        AssetsView assets = GuoEditorPlugin.AssetsMain;
        ArtPanel art = assets.Panel<ArtPanel>();
        EditorTour.OpenAssetPanel(assets, art);
        await Shot("assets", assets);
        art.Search("anvil");
        await Shot("inspector", _regions.Single(region => region.Name == "inspector").Root);
        foreach (AssetPanel panel in assets.Panels)
        {
            string name = panel is AnimationPanel ? "animations" : Id(panel.Name);
            EditorTour.OpenAssetPanel(assets, panel);
            await Shot(name, panel);
            await VisitTabs(name, panel);
        }
    }

    private async Task VisitWorld(GuoEditorPlugin plugin)
    {
        MainScreen(GuoEditorPlugin.WorldTabName);
        var world = (WorldView)_regions.Single(region => region.Name == "world").Root;
        await Frames();
        world.GoTo(0, 1496, 1628);
        for (int i = 0; i < 900 && !world.IsBooted && world.Error == null; i++) await Frames(1);
        if (!world.IsBooted) throw new InvalidOperationException("The World view did not boot.");

        world.FinishView(); // the pictures show a loaded view
        await Shot("world", world);
        foreach (string mode in new[] { "Off" }.Concat(world.Modes.ModeNames))
        {
            EditorTour.PrepareViewMode(world, mode);
            if (!world.SetViewMode(mode)) throw new InvalidOperationException($"Could not select World mode {mode}.");
            await Shot("world_" + Id(mode), world);
        }
        world.SetViewMode("Off");
        foreach (var (tool, button) in world.RailButtons)
        {
            if (!button.IsVisibleInTree()) continue;
            world.Tool = tool;
            string name = tool == WorldTool.Brush ? "world_paint" : "world_tool_" + Id(WorldView.ToolName(tool));
            await Shot(name, world);
        }
        world.Tool = WorldTool.Select;
        foreach (IWorldViewMode mode in WorldView.RegisteredViewModes.ToArray())
        {
            world.EnterViewMode(mode);
            if (world.ActiveViewMode == mode) await Shot("world_" + Id(mode.Name), world);
            else Skip("world_" + Id(mode.Name), "The editor could not activate this mode.");
        }
        world.EnterViewMode(null);

        await Shot("settings", world.SettingsTabs);
        await VisitTabs("settings", world.SettingsTabs);
        await VisitTabs("world", world, world.SettingsTabs);
        plugin.HideBottomPanel();
    }

    private async Task VisitMain(string name, string tab, Control root)
    {
        MainScreen(tab);
        await Shot(name, root);
        await VisitTabs(name, root);
    }

    private async Task VisitTabs(string prefix, Node root, Node exclude = null)
    {
        if (root is TabContainer { TabsVisible: true } tabs && tabs.GetTabCount() > 1)
        {
            int previous = tabs.CurrentTab;
            for (int i = 0; i < tabs.GetTabCount(); i++)
            {
                if (tabs.IsTabHidden(i) || tabs.IsTabDisabled(i)) continue;
                tabs.CurrentTab = i;
                Control page = tabs.GetTabControl(i);
                string name = prefix + "_" + Id(prefix == "logs" ? page.Name.ToString() : tabs.GetTabTitle(i));
                await Shot(name, page);
                await VisitTabs(name, page, exclude);
            }
            tabs.CurrentTab = previous;
            await Frames();
            return;
        }

        foreach (Node child in root.GetChildren())
        {
            if (child != exclude && IsShown(child)) await VisitTabs(prefix, child, exclude);
        }
    }

    private static bool IsShown(Node node) => node switch
    {
        Control control => control.IsVisibleInTree(),
        Window window => window.Visible,
        SubViewport => false,
        _ => true,
    };

    private static IEnumerable<Node> Nodes(Node root)
    {
        yield return root;
        foreach (Node child in root.GetChildren())
        foreach (Node node in Nodes(child))
            yield return node;
    }

    private static string Id(string label) => Regex.Replace(label.ToLowerInvariant(), "[^a-z0-9]+", "_").Trim('_');

    private void Skip(string name, string reason)
    {
        Reserve(name);
        _skipped.Add(new(name, reason));
    }

    private void Reserve(string name)
    {
        if (!_names.Add(name)) throw new InvalidOperationException($"Duplicate screen ID: {name}");
    }

    private void WriteJson(string file, object value) =>
        File.WriteAllText(Path.Combine(_out, file), JsonSerializer.Serialize(value, JsonOptions));
}
#endif
