#if TOOLS
namespace GUO.Editor;

using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Godot;

/// <summary>What the plugin does for the AI panel: its toolbar button and shortcut, and what a question can take along.</summary>
public partial class GuoEditorPlugin
{
    internal const string AiShortcutPath = "guo_editor/ai_panel";
    private Button _aiButton;

    internal Button AiButton => _aiButton;

    /// <summary>The panel's button beside the run bar. It is there on every tab, and gone while AI is off.</summary>
    private void AddAiButton()
    {
        EditorSettings settings = EditorInterface.Singleton.GetEditorSettings();
        if (!settings.HasShortcut(AiShortcutPath))
        {
            // Copilot's chat key in VS Code; Godot 4.7 leaves it free. Editor Settings > Shortcuts changes it.
            var key = new InputEventKey { Keycode = Key.I, CtrlPressed = !OnMac, MetaPressed = OnMac, AltPressed = true };
            settings.AddShortcut(AiShortcutPath, new Shortcut { ResourceName = "Show or hide the AI panel", Events = new Godot.Collections.Array { key } });
        }

        _aiButton = new Button
        {
            Name = "GuoAiPanel", Flat = true, ToggleMode = true, Icon = AiUi.Icon("Chat"), TooltipText = "Show or hide the AI panel", AccessibilityName = "AI panel",
            Shortcut = settings.GetShortcut(AiShortcutPath), ShortcutInTooltip = true, FocusMode = Control.FocusModeEnum.None,
        };
        _aiButton.Pressed += () => _ai?.Toggle();
        AddControlToContainer(CustomControlContainer.Toolbar, _aiButton);
        _ai.ShownChanged += ShowAiButton;
        ShowAiButton();
    }

    private static bool OnMac => System.OperatingSystem.IsMacOS();

    private void ShowAiButton()
    {
        if (IsInstanceValid(_aiButton) && IsInstanceValid(_ai)) _aiButton.SetPressedNoSignal(_ai.Shown);
    }

    private void RemoveAiButton()
    {
        if (_aiButton == null) return;
        RemoveControlFromContainer(CustomControlContainer.Toolbar, _aiButton);
        _aiButton.QueueFree();
        _aiButton = null;
    }

    /// <summary>Tells the panel what is selected, and lends it the client's item sprites.</summary>
    private void ConnectAiContext()
    {
        _ai.Hub.SelectionText = () => PlainText(_inspector?.Current);
        _ai.Hub.Sprite = id => _data?.IsLoaded == true ? _data.ArtImage((uint)(EditorData.LandCount + id)) : null;
        _ai.Hub.Sources = AiSources;
    }

    private IReadOnlyList<ContextSource> AiSources()
    {
        var list = new List<ContextSource>();
        if (_inspector?.Current is { } asset && !string.IsNullOrEmpty(asset.Id))
            list.Add(new ContextSource("asset", AssetLabel(asset), _assets?.IsVisibleInTree() == true, null));
        if (_world?.IsBooted == true)
        {
            var (x, y) = _world.Modes?.Hover ?? (_world.Host.X, _world.Host.Y);
            // While the pointer is on the panel the view keeps its last cell or its centre: the one the chip names.
            list.Add(new ContextSource("cell", $"Map {_world.Host.Facet} at {x}, {y}", _world.IsVisibleInTree(), () => TakeCell(x, y)));
        }

        if (EditorInterface.Singleton.GetEditedSceneRoot() is { } root)
        {
            string path = root.SceneFilePath, name = path.Length > 0 ? path.GetFile() : root.Name;
            bool front = _assets?.IsVisibleInTree() != true && _world?.IsVisibleInTree() != true && !_uoLayoutActive;
            list.Add(new ContextSource("scene", name, front, () => TakeScene(root, name)));
        }

        return list;
    }

    /// <summary>"backpack 0x0E75", or "Gumps 0x0064" for what has no name.</summary>
    private static string AssetLabel(Inspection i) => i == null ? null : $"{(string.IsNullOrWhiteSpace(i.Title) ? i.Source : i.Title.Trim())} {i.Id}";

    private ChatContext TakeCell(int x, int y)
    {
        int facet = _world.Host.Facet;
        var args = new JsonObject { ["facet"] = facet, ["x"] = x, ["y"] = y };
        return new ChatContext
        {
            Kind = "cell", Label = $"Map {facet} at {x}, {y}",
            Text = "Cell: " + AiWorldTools.Describe(_searchContext, args) + "\nWalking: " + AiWorldTools.Walkable(_searchContext, args),
        };
    }

    /// <summary>The scene's node tree, cut at 80 nodes, and what is selected in it.</summary>
    private static ChatContext TakeScene(Node root, string name)
    {
        const int most = 80;
        var text = new StringBuilder($"Scene {(root.SceneFilePath.Length > 0 ? root.SceneFilePath : "(not saved)")}\n");
        int left = most;
        void Write(Node n, int depth)
        {
            if (left-- <= 0) return;
            text.Append(' ', depth * 2).Append(n.Name).Append(" (").Append(n.GetClass()).Append(")\n");
            if (n != root && n.SceneFilePath.Length > 0) return;
            foreach (Node c in n.GetChildren()) Write(c, depth + 1);
        }

        Write(root, 0);
        if (left < 0) text.Append("(more nodes not listed)\n");
        var selected = EditorInterface.Singleton.GetSelection().GetSelectedNodes();
        if (selected.Count > 0) text.Append("Selected: ").Append(string.Join(", ", selected.Select(n => root == n ? n.Name.ToString() : root.GetPathTo(n).ToString())));
        return new ChatContext { Kind = "scene", Label = name, Text = text.ToString() };
    }

    private static string PlainText(Inspection i)
    {
        if (i == null) return null;
        string text = Regex.Replace(i.Text ?? "", @"\[/?[a-z_]+(?:=[^\]]*)?\]", "").Replace("[lb]", "[");
        string fields = string.Join("\n", i.Fields.Select(f => $"{f.Name}: {f.Value}"));
        return string.Join("\n", new[] { i.Title, fields, text }.Where(s => !string.IsNullOrWhiteSpace(s)));
    }
}
#endif
