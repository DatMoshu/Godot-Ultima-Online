#if TOOLS
namespace GUO.Editor;

using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Godot;

/// <summary>
/// The AI panel in each state a person meets (tools/editor_screens/run.py --only ai). The answers come from
/// tools/ai_hub/stub_ollama.py through the panel's real client: no model runs.
/// </summary>
public partial class EditorScreens
{
    private static readonly string[] AiPages = { "History", "Settings", "Setup", "Agents", "Services", "Queue", "Sessions" };

    private async Task Snap(string name)
    {
        await Frames(8);
        using Image image = EditorInterface.Singleton.GetBaseControl().GetWindow().GetTexture()?.GetImage();
        if (image == null || image.IsEmpty()) throw new InvalidOperationException("The editor viewport returned no image.");
        image.SavePng(Path.Combine(_out, name + ".png"));
        GD.Print($"[GUO editor screens] {name}");
    }

    private async Task Wait(Func<bool> done, double seconds, string what)
    {
        ulong until = Time.GetTicksMsec() + (ulong)(seconds * 1000);
        while (!done())
        {
            if (Time.GetTicksMsec() > until) throw new TimeoutException($"{what} did not happen within {seconds} s");
            await Frames(1);
        }
    }

    private async Task CaptureAiAsync(GuoEditorPlugin plugin)
    {
        AiChatTab chat = Ai.Chat;
        string stub = chat.OllamaUrl, path = System.Environment.GetEnvironmentVariable("PATH");
        GD.Print($"[GUO editor screens] AI panel at scale {AiUi.Scale:0.##}, window {DisplayServer.WindowGetSize()}, panel {Ai.Size}");

        // The user's own servers, sessions and queue stay out of the pictures.
        string scratch = Path.Combine(_out, "ai");
        Directory.CreateDirectory(scratch);
        Ai.Hub.UseBooks(new EndpointBook(Path.Combine(scratch, "endpoints.json")), Path.Combine(scratch, "services.json"));
        Ai.Sessions.Home = scratch;
        Ai.Queue.Db = Path.Combine(scratch, "queue.db");

        // The first tab with room for it gives the panel its first width.
        MainScreen(AssetsView.TabName);
        for (int i = 0; i < 600 && Ai.Size.X < AiUi.Px(360); i++) await Frames(1);
        GD.Print($"[GUO editor screens] first width {Ai.Size.X}: {Ai.WidthReport()}");

        // Nothing configured: no local server, no agent on PATH.
        System.Environment.SetEnvironmentVariable("PATH", "");
        chat.OllamaUrl = "http://127.0.0.1:1";
        await Wait(() => chat.LastError != null, 15, "the closed port");
        chat.NewChat();
        await Snap("01_first_run");
        System.Environment.SetEnvironmentVariable("PATH", path);

        chat.OllamaUrl = stub;
        await Wait(() => chat.Current?.Model.Length > 0, 15, "the stub's model list");
        chat.NewChat();
        await Snap("02_empty");
        chat.ToolsEnabled = true;

        AssetsView assets = GuoEditorPlugin.AssetsMain;
        ArtPanel art = assets.Panel<ArtPanel>();
        EditorTour.OpenAssetPanel(assets, art);
        art.Search("0x0E75");
        await Frames(40);
        await Snap("03_assets_offers_selection");
        chat.AttachSelection();
        chat.Composer.Text = "What is this item? Explain its flags,\nand what a shard would use it for.";
        chat.Composer.EmitSignal(TextEdit.SignalName.TextChanged);
        chat.Composer.GrabFocus();
        await Snap("04_context_chip");
        chat.SendText("What is this backpack? Explain its flags, and what a shard would use it for.");
        await Wait(() => !chat.Busy, 40, "the first answer");
        await Snap("05_answer_with_tool");
        Button tool = Nodes(chat).OfType<Button>().First(b => b.Text.StartsWith("search:", StringComparison.Ordinal));
        tool.ButtonPressed = true;
        chat.Scroll.ScrollVertical = 0;
        await Snap("06_tool_open");

        chat.SendText("Write a ModernUO item script for a locked treasure chest that refills every 30 minutes.");
        await Wait(() => Nodes(chat).OfType<RichTextLabel>().Any(l => l.GetParsedText().Contains("Movable")), 30, "the code");
        await Snap("07_streaming");
        chat.Scroll.ScrollVertical = 0;
        await Snap("08_scrolled_up_while_streaming");
        await Wait(() => !chat.Busy, 60, "the second answer");
        chat.JumpToLatest();
        await Snap("09_long_chat_end");
        chat.Scroll.ScrollVertical = (int)(chat.Scroll.GetVScrollBar().MaxValue * 0.45);
        await Snap("10_long_chat_code");

        chat.OllamaUrl = "http://127.0.0.1:1";
        chat.SendText("And a key that opens it?");
        await Wait(() => !chat.Busy, 20, "the failed answer");
        await Snap("11_error");
        chat.OllamaUrl = stub;

        foreach (var (name, tab) in new[] { ("12_mapgen_tab", MapGenView.TabName), ("13_world_tab", GuoEditorPlugin.WorldTabName) })
        {
            MainScreen(tab);
            await Frames(90);
            await Snap(name);
        }

        MainScreen(MapGenView.TabName);
        foreach (string page in AiPages)
        {
            Ai.ShowTab(page);
            await Frames(60);
            await Snap("20_page_" + Id(page));
        }

        Ai.ShowTab("Chat");
        MainScreen(MapGenView.TabName);
        SetAiWidth(320);
        await Frames(10);
        await Snap("30_narrow_320");
        chat.NewChat();
        await Snap("31_narrow_empty");
        Ai.ShowTab("Setup");
        await Snap("32_narrow_setup");
        Ai.ShowTab("Services");
        await Snap("33_narrow_services");
        Ai.ShowTab("Agents");
        await Snap("34_narrow_agents");
        Ai.ShowTab("Queue");
        await Snap("35_narrow_requests");
        Ai.ShowTab("Chat");
        Ai.HidePanel();
        await Snap("40_hidden_on_mapgen");
    }

    /// <summary>Drags the panel's column to a width at 100%, as the user would.</summary>
    private void SetAiWidth(float width)
    {
        SplitContainer split = null;
        for (Node n = Ai.GetParent(); n != null; n = n.GetParent())
            if (n is SplitContainer { Vertical: false } s) split = s;
        int[] offsets = split.SplitOffsets;
        offsets[^1] = -AiUi.Px(width);
        split.SplitOffsets = offsets;
    }
}
#endif
