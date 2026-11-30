#if TOOLS
namespace GUO.Editor;

using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

/// <summary>
/// The World tab's top bar, made one click deep (ADR-0027): icon toggles for
/// the six layers and four guides beside their menus, which stay the state
/// owners and the overflow; View and Map layers say what is on; Undo and Redo
/// say what they would do. The icon groups drop out as the bar narrows: from
/// 1500 scaled px both, from 1150 the layers only, below that none.
/// </summary>
public partial class WorldView
{
    public const float BothGroupsFrom = 1500f, LayerGroupFrom = 1150f;

    // Item label, icon candidates (the first the editor theme has wins), two-letter fallback, what it does.
    private static readonly (string Label, string[] Icons, string Short, string Tip)[] LayerIcons =
    {
        ("Land", new[] { "TileMapLayer", "TileMap" }, "La", "the ground tiles"),
        ("Statics", new[] { "Sprite2D", "MeshInstance2D" }, "St", "the map's statics: walls, trees, furniture"),
        ("Multis", new[] { "MultiMeshInstance2D", "MultiMeshInstance3D" }, "Mu", "houses, boats and other multis"),
        ("Roofs", new[] { "ArrowUp", "MoveUp" }, "Ro", "roof tiles"),
        ("Objects", new[] { "Node3D", "Object" }, "Ob", "the project's world objects: items and spawners"),
        ("Realtime water", new[] { "Environment", "WorldEnvironment" }, "Wa", "the realtime water style instead of the classic tiles"),
    };

    private static readonly (string Label, string[] Icons, string Short, string Tip)[] GuideIcons =
    {
        ("Grid", new[] { "Grid", "GridToggle" }, "Gr", "the cell grid"),
        ("Altitude", new[] { "Ruler", "CurveTexture" }, "Al", "each cell's height number"),
        ("Blocks", new[] { "TileSet", "Rectangle" }, "Bl", "8x8 map block boundaries"),
        ("Minimap", new[] { "Camera2D", "MiniMap" }, "Mm", "the radar in the corner"),
    };

    // Live and its two filters moved to Map layers; old callers still name them
    // as Layers items, so they answer here and read and write the map layer.
    private readonly Dictionary<string, (Func<bool> Get, Action<bool> Set)> _virtualToggles = new();

    private readonly Dictionary<string, Button> _iconToggles = new();
    private HBoxContainer _layerIconGroup, _guideIconGroup;
    private Button _undoButton, _redoButton, _viewQuick;
    private string _lastViewMode = "Height";

    /// <summary>The icon button for a layer or guide label, or null (smoke).</summary>
    internal Button IconToggle(string label) => _iconToggles.TryGetValue(label, out Button b) ? b : null;

    internal bool LayerIconsShown => _layerIconGroup?.Visible == true;
    internal bool GuideIconsShown => _guideIconGroup?.Visible == true;
    internal Button UndoButton => _undoButton;
    internal float CommandBarWidth => GetViewport()?.GetVisibleRect().Size.X ?? 0;
    internal Button RedoButton => _redoButton;
    internal Button ViewQuickToggle => _viewQuick;

    /// <summary>The icon names actually used, label to icon (or the text fallback), for the record.</summary>
    internal Dictionary<string, string> IconChoices { get; } = new();

    private void RegisterLiveToggles()
    {
        _virtualToggles["Live"] = (() => _mapLayers.Live.On, v => SetLayer("Live", v));
        _virtualToggles["Live players"] = (() => _mapLayers.Live.Players, v => SetLiveKinds(v, _mapLayers.Live.Mobiles));
        _virtualToggles["Live mobiles"] = (() => _mapLayers.Live.Mobiles, v => SetLiveKinds(_mapLayers.Live.Players, v));
    }

    private void BuildQuickBar(HBoxContainer bar, int at)
    {
        float scale = (float)EditorInterface.Singleton.GetEditorScale();
        _layerIconGroup = IconGroup(LayerIcons, "Show");
        _guideIconGroup = IconGroup(GuideIcons, "Show");
        bar.AddChild(_layerIconGroup);
        bar.MoveChild(_layerIconGroup, at);
        bar.AddChild(_guideIconGroup);
        bar.MoveChild(_guideIconGroup, at + 1);
        _layerIconGroup.AccessibilityName = "Layers";
        _guideIconGroup.AccessibilityName = "Guides";
        bar.Resized += UpdateQuickTiers;
        Viewport viewport = GetViewport();
        viewport.SizeChanged += UpdateQuickTiers;
        TreeExiting += () => { if (IsInstanceValid(viewport)) viewport.SizeChanged -= UpdateQuickTiers; };
        SyncIconToggles();
    }

    private HBoxContainer IconGroup((string Label, string[] Icons, string Short, string Tip)[] items, string verb)
    {
        var group = new HBoxContainer();
        group.AddThemeConstantOverride("separation", 0);
        group.AddChild(new VSeparator());
        Control theme = EditorInterface.Singleton.GetBaseControl();
        foreach (var item in items)
        {
            string icon = item.Icons.FirstOrDefault(n => theme.HasThemeIcon(n, "EditorIcons"));
            IconChoices[item.Label] = icon ?? "text:" + item.Short;
            string label = item.Label;
            var b = new Button
            {
                Icon = icon == null ? null : theme.GetThemeIcon(icon, "EditorIcons"),
                Text = icon == null ? item.Short : "",
                ToggleMode = true,
                Flat = true,
                FocusMode = FocusModeEnum.All,
                TooltipText = $"{label}: show or hide {item.Tip}",
                AccessibilityName = $"{verb} {label.ToLowerInvariant()}",
            };
            b.Toggled += on => SetToggle(label, on);
            group.AddChild(b);
            _iconToggles[label] = b;
        }

        return group;
    }

    /// <summary>Brings every icon in line with its menu item.</summary>
    private void SyncIconToggles()
    {
        foreach (var (label, b) in _iconToggles)
        {
            b.SetPressedNoSignal(GetToggle(label) ?? false);
        }
    }

    private void UpdateQuickTiers()
    {
        if (_commandBar == null || _layerIconGroup == null) return;
        // The window's width, not the bar's: the bar grows with the icons it shows.
        float width = (GetViewport()?.GetVisibleRect().Size.X ?? 0) / (float)EditorInterface.Singleton.GetEditorScale();
        if (width <= 0) return;
        _layerIconGroup.Visible = width >= LayerGroupFrom;
        _guideIconGroup.Visible = width >= BothGroupsFrom;
        SetCompact(width < BothGroupsFrom);
    }

    private bool _compact;
    private Button _reloadButton;

    /// <summary>Below 1500 px the row shortens: icon-only Reload, Undo and Redo, a narrower position box, "Map (3)".</summary>
    private void SetCompact(bool compact)
    {
        if (compact == _compact) return;
        _compact = compact;
        Control theme = EditorInterface.Singleton.GetBaseControl();
        _reloadButton ??= _commandBar.GetChildren().OfType<Button>().FirstOrDefault(b => b.Text == "Reload project" || b.TooltipText.StartsWith("Re-read the world project"));
        void Iconise(Button b, string icons, string text)
        {
            if (b == null) return;
            string icon = icons.Split('|').FirstOrDefault(n => theme.HasThemeIcon(n, "EditorIcons")) ?? "";
            bool has = icon.Length > 0;
            b.Icon = compact && has ? theme.GetThemeIcon(icon, "EditorIcons") : null;
            b.Text = compact && has ? "" : text;
            b.AccessibilityName = text;
        }

        Iconise(_reloadButton, "Reload", "Reload project");
        Iconise(_undoButton, "Undo|UndoRedo", "Undo");
        Iconise(_redoButton, "Redo|UndoRedo", "Redo");
        if (_coords != null) _coords.CustomMinimumSize = new Vector2(compact ? 96 : 140, 0);
        HoldWidths();
        RefreshViewLabels();
    }

    /// <summary>Tier check for the smoke: lays the bar out at a given width first.</summary>
    internal void UpdateQuickTiersForSmoke() => UpdateQuickTiers();

    private Button BuildViewQuick(HBoxContainer bar)
    {
        Control theme = EditorInterface.Singleton.GetBaseControl();
        _viewQuick = new Button
        {
            ToggleMode = true,
            Flat = true,
            Icon = theme.HasThemeIcon("GuiVisibilityVisible", "EditorIcons") ? theme.GetThemeIcon("GuiVisibilityVisible", "EditorIcons") : null,
            FocusMode = FocusModeEnum.All,
            AccessibilityName = "Last view on or off",
        };
        if (_viewQuick.Icon == null) _viewQuick.Text = "On";
        _viewQuick.Toggled += on => SetViewMode(on ? _lastViewMode : "Off");
        bar.AddChild(_viewQuick);
        bar.MoveChild(_viewQuick, _viewMenu.GetIndex() + 1);
        HoldWidths();
        RefreshViewLabels();
        return _viewQuick;
    }

    /// <summary>
    /// View and Map layers keep one width whatever they say, so the bar does
    /// not shift under the pointer when a mode or a layer changes.
    /// </summary>
    private void HoldWidths()
    {
        float Widest(MenuButton m, IEnumerable<string> texts)
        {
            string was = m.Text;
            m.CustomMinimumSize = Vector2.Zero;
            float w = 0;
            foreach (string t in texts) { m.Text = t; w = Math.Max(w, m.GetCombinedMinimumSize().X); }
            m.Text = was;
            return w;
        }

        if (_viewMenu != null)
        {
            var names = new List<string> { "View: Off" };
            PopupMenu vp = _viewMenu.GetPopup();
            for (int i = 0; i < vp.ItemCount; i++) if (!vp.IsItemSeparator(i)) names.Add("View: " + vp.GetItemText(i));
            _viewMenu.CustomMinimumSize = new Vector2(Widest(_viewMenu, names), 0);
        }

        if (_layerMenu != null)
        {
            string name = _compact ? "Map" : "Map layers";
            _layerMenu.CustomMinimumSize = new Vector2(Widest(_layerMenu, new[] { name, $"{name} ({_mapLayers.All.Count})" }), 0);
        }
    }

    /// <summary>View: Height, Map layers (3), and the quick toggle's state and tooltip.</summary>
    private void RefreshViewLabels()
    {
        string mode = _modeNode?.ModeName ?? "";
        if (mode.Length > 0) _lastViewMode = mode;
        if (_viewMenu != null) _viewMenu.Text = "View: " + (mode.Length > 0 ? mode : "Off");
        if (_viewQuick != null)
        {
            _viewQuick.SetPressedNoSignal(mode.Length > 0);
            _viewQuick.TooltipText = mode.Length > 0 ? $"Turn the {mode} view off" : $"Turn the {_lastViewMode} view back on";
        }

        if (_layerMenu != null)
        {
            int on = _mapLayers.All.Count(l => l.On);
            string name = _compact ? "Map" : "Map layers";
            _layerMenu.Text = on > 0 ? $"{name} ({on})" : name;
        }
    }

    /// <summary>Undo and Redo: off when there is nothing to do; the tooltip names what Undo would undo.</summary>
    private void RefreshHistoryButtons()
    {
        if (_undoButton == null) return;
        _undoButton.Disabled = _editor.UndoCount == 0;
        _redoButton.Disabled = _editor.RedoCount == 0;
        string what = _editor.LastWhat;
        _undoButton.TooltipText = _editor.UndoCount == 0 ? "Nothing to undo (Ctrl+Z)"
            : string.IsNullOrEmpty(what) ? "Undo (Ctrl+Z)" : $"Undo: {what} (Ctrl+Z)";
        _redoButton.TooltipText = _editor.RedoCount == 0 ? "Nothing to redo (Ctrl+Y)" : "Redo (Ctrl+Y)";
    }

    internal void RefreshHistoryButtonsForSmoke() => RefreshHistoryButtons();
}
#endif
