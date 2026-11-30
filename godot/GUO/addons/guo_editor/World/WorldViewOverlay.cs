#if TOOLS
namespace GUO.Editor;

using System;
using System.Collections.Generic;
using Godot;
using GUO.Game.GameObjects;

/// <summary>
/// The controls that sit on the World view itself (ADR-0027 amendment): the
/// view-mode slot, All heights, the visible Z range, Floor down and up, the
/// game's cutaway and ghost roofs. Bottom-left of the stage, above the map.
/// It swallows every mouse button and wheel event that reaches it, so a click
/// on the panel never paints, pans or zooms the map underneath.
/// </summary>
internal sealed partial class WorldViewOverlay : PanelContainer
{
    public const int Storey = 20;
    private const float CollapseBelow = 520f;

    private readonly WorldView _view;
    private readonly HBoxContainer _row = new();
    private readonly HBoxContainer _range = new();
    private readonly SegmentedChoice _modes = new() { Visible = false };
    private readonly Button _all, _down, _up, _cutaway, _ghost, _collapsed;
    private readonly PopupPanel _popup = new();
    private readonly VBoxContainer _popupBox = new();
    private readonly List<IWorldViewMode> _modeItems = new();
    private bool _isCollapsed;
    private float _expandedWidth;

    public WorldViewOverlay(WorldView view, Control zMinRow, Control zMaxRow)
    {
        _view = view;
        Name = "ViewOverlay";
        MouseFilter = MouseFilterEnum.Stop;
        AddThemeStyleboxOverride("panel", Backdrop());
        float scale = (float)EditorInterface.Singleton.GetEditorScale();
        AddChild(_row);
        _row.AddThemeConstantOverride("separation", (int)(4 * scale));

        _modes.GroupName = "View";
        _modes.TooltipText = "How the World view draws the map";
        _modes.ItemSelected += i => _view.EnterViewMode(i == 0 ? null : _modeItems[(int)i - 1]);
        _row.AddChild(_modes);

        _all = Toggle("All heights", "All heights: on shows every height (Home).\nClick again to go back to your last slice.", "Show all heights");
        _all.Pressed += AllHeights;
        _row.AddChild(_all);

        _row.AddChild(_range);
        foreach (Control zRow in new[] { zMinRow, zMaxRow })
        {
            zRow.Reparent(_range, false);
            zRow.SizeFlagsHorizontal = SizeFlags.ShrinkBegin;
            foreach (Node n in zRow.GetChildren())
            {
                if (n is SpinBox spin) PrepareSpin(spin);
            }
        }

        _down = Icon("MoveDown", "Floor down", "Floor down: one storey lower (Page Down).\nFrom all heights, the storey at the view centre. One storey is 20.");
        _down.Pressed += () => _view.StepFloor(-1);
        _range.AddChild(_down);
        _up = Icon("MoveUp", "Floor up", "Floor up: one storey higher (Page Up).\nFrom all heights, the storey at the view centre. One storey is 20.");
        _up.Pressed += () => _view.StepFloor(1);
        _range.AddChild(_up);

        _collapsed = new Button { Text = "Z", TooltipText = "The visible height range and floor steps", AccessibilityName = "Visible heights", Visible = false };
        _collapsed.Pressed += OpenPopup;
        _row.AddChild(_collapsed);
        _popup.AddChild(_popupBox);
        AddChild(_popup);

        _cutaway = Toggle("Cutaway", "Cut away above the view centre, as the game does indoors.\nOff by default: the view keeps every storey while you pan.", "Cut away above the view centre");
        _cutaway.Toggled += on => _view.ViewState.Cutaway = on;
        _row.AddChild(_cutaway);
        _ghost = Toggle("Ghost roofs", "Draw roofs inside the visible range as outlines over the map", "Ghost roofs");
        _ghost.Toggled += on => _view.ViewState.GhostRoofs = on;
        _row.AddChild(_ghost);

        foreach (Control c in FocusOrder()) c.GuiInput += e => EscapeToMap(e, c);
        GuiInput += Swallow;
        Resized += () => QueueCollapseCheck();
    }

    /// <summary>The editor's base colour, mostly opaque, so the controls read over any art.</summary>
    internal static StyleBoxFlat Backdrop()
    {
        Color c = EditorInterface.Singleton.GetBaseControl().GetThemeColor("base_color", "Editor");
        float m = 4 * (float)EditorInterface.Singleton.GetEditorScale();
        return new StyleBoxFlat
        {
            BgColor = new Color(c, 0.86f),
            CornerRadiusTopLeft = 3, CornerRadiusTopRight = 3, CornerRadiusBottomLeft = 3, CornerRadiusBottomRight = 3,
            ContentMarginLeft = m, ContentMarginRight = m, ContentMarginTop = m, ContentMarginBottom = m,
        };
    }

    private IEnumerable<Control> FocusOrder()
    {
        yield return _all;
        foreach (Node row in _range.GetChildren())
        {
            if (row is SpinBox s) yield return s.GetLineEdit();
            foreach (Node n in row.GetChildren()) if (n is SpinBox spin) yield return spin.GetLineEdit();
        }
        yield return _down;
        yield return _up;
        yield return _collapsed;
        yield return _cutaway;
        yield return _ghost;
    }

    private static Button Toggle(string text, string tip, string name) => new()
    {
        Text = text, ToggleMode = true, TooltipText = tip, AccessibilityName = name, FocusMode = FocusModeEnum.All,
    };

    private static Button Icon(string icon, string fallback, string tip)
    {
        Texture2D t = EditorInterface.Singleton.GetBaseControl().HasThemeIcon(icon, "EditorIcons")
            ? EditorInterface.Singleton.GetBaseControl().GetThemeIcon(icon, "EditorIcons") : null;
        return new Button { Icon = t, Text = t == null ? fallback : "", TooltipText = tip, AccessibilityName = fallback, FocusMode = FocusModeEnum.All };
    }

    private void PrepareSpin(SpinBox spin)
    {
        LineEdit edit = spin.GetLineEdit();
        edit.SelectAllOnFocus = true;
        edit.TextSubmitted += _ => Callable.From(_view.FocusMap).CallDeferred();
        spin.CustomMinimumSize = new Vector2(64 * (float)EditorInterface.Singleton.GetEditorScale(), 0);
    }

    // Every press, release and wheel the panel receives stops here: the map
    // below never sees it (the buttons on the panel take theirs first).
    private void Swallow(InputEvent e)
    {
        if (e is InputEventMouseButton or InputEventMouseMotion { ButtonMask: not 0 })
        {
            AcceptEvent();
        }
    }

    private void EscapeToMap(InputEvent e, Control from)
    {
        if (e is InputEventKey { Pressed: true, Keycode: Key.Escape })
        {
            from.AcceptEvent();
            _popup.Hide();
            _view.FocusMap();
        }
    }

    private void AllHeights()
    {
        WorldViewState s = _view.ViewState;
        if (s.IsFullRange && s.LastCustom is (int a, int b)) s.SetRange(a, b);
        else { s.ShowAll(); s.Cutaway = false; }
        Sync();
    }

    /// <summary>Brings every control in line with the state (no signals).</summary>
    public void Sync()
    {
        WorldViewState s = _view.ViewState;
        _all.SetPressedNoSignal(s.IsFullRange);
        _all.TooltipText = s.IsFullRange
            ? "All heights are shown (Home).\nClick to go back to your last slice" + (s.LastCustom is (int a, int b) ? $", Z {a}..{b}." : ".")
            : $"Showing Z {s.ZMin}..{s.ZMax}. Click to show all heights (Home).";
        _cutaway.SetPressedNoSignal(_view.Host.CutawayAtCentre);
        _cutaway.Disabled = !_view.Host.DepthPinAvailable;
        _ghost.SetPressedNoSignal(s.GhostRoofs);
        _collapsed.Text = s.IsFullRange ? "Z all" : $"Z {s.ZMin}..{s.ZMax}";
    }

    /// <summary>Shows the slot when a provider is registered; the first item is always 2D.</summary>
    public void SyncModes()
    {
        IReadOnlyList<IWorldViewMode> modes = WorldView.RegisteredViewModes;
        bool same = modes.Count == _modeItems.Count;
        for (int i = 0; same && i < modes.Count; i++) same = modes[i] == _modeItems[i];
        if (!same)
        {
            SegmentedChoice old = ModeChoice;
            _row.RemoveChild(old);
            old.QueueFree();
            var fresh = new SegmentedChoice { GroupName = "View", TooltipText = "How the World view draws the map" };
            fresh.AddItem("2D");
            fresh.SetItemTooltip(0, "The game's own renderer, with every editing tool");
            _modeItems.Clear();
            foreach (IWorldViewMode m in modes)
            {
                _modeItems.Add(m);
                fresh.AddItem(m.Name);
                fresh.SetItemTooltip(_modeItems.Count, m.Tooltip);
            }
            fresh.ItemSelected += i => _view.EnterViewMode(i == 0 ? null : _modeItems[(int)i - 1]);
            _row.AddChild(fresh);
            _row.MoveChild(fresh, 0);
            ModeChoice = fresh;
        }

        ModeChoice.Visible = _modeItems.Count > 0;
        int active = _view.ActiveViewMode == null ? 0 : _modeItems.IndexOf(_view.ActiveViewMode) + 1;
        if (ModeChoice.ItemCount > 0) ModeChoice.Select(Math.Max(0, active));
    }

    private SegmentedChoice _modeChoice;

    /// <summary>The view-mode slot (hidden while no provider is registered).</summary>
    internal SegmentedChoice ModeChoice { get => _modeChoice ?? _modes; private set => _modeChoice = value; }

    internal Button AllHeightsButton => _all;
    internal Button FloorDownButton => _down;
    internal Button FloorUpButton => _up;
    internal Button CutawayButton => _cutaway;
    internal Button GhostRoofsButton => _ghost;
    internal Button CollapsedButton => _collapsed;
    internal bool IsCollapsed => _isCollapsed;

    private void QueueCollapseCheck() => Callable.From(CheckCollapse).CallDeferred();

    /// <summary>Folds the range and floor steps into one button below 520 scaled px of view width.</summary>
    internal void CheckCollapse()
    {
        if (!IsInsideTree()) return;
        float width = GetParentControl()?.Size.X ?? 0;
        float scale = (float)EditorInterface.Singleton.GetEditorScale();
        if (!_isCollapsed) _expandedWidth = GetCombinedMinimumSize().X;
        // Below 520 scaled px, or whenever the full row would not fit beside its margins.
        bool narrow = width > 0 && (width / scale < CollapseBelow || _expandedWidth + 20 * scale > width);
        if (narrow == _isCollapsed) return;
        _isCollapsed = narrow;
        _popup.Hide();
        if (narrow)
        {
            _range.Reparent(_popupBox, false);
        }
        else
        {
            _range.Reparent(_row, false);
            _row.MoveChild(_range, _all.GetIndex() + 1);
        }

        _collapsed.Visible = narrow;
        Sync();
        ResetSize();
    }

    private void OpenPopup()
    {
        Sync();
        Rect2 r = _collapsed.GetGlobalRect();
        _popup.Popup(new Rect2I((int)r.Position.X, (int)(r.Position.Y - _popupBox.GetCombinedMinimumSize().Y - 12), 0, 0));
    }

    /// <summary>The control's rect in the stage, for the smoke's layout check.</summary>
    internal IEnumerable<Control> VisibleControls()
    {
        foreach (Control c in FocusOrder())
        {
            Control owner = c is LineEdit && c.GetParent() is SpinBox sp ? sp : c;
            if (owner.IsVisibleInTree()) yield return owner;
        }
    }
}

/// <summary>What is under the pointer, bottom-right of the stage. Never takes the mouse.</summary>
internal sealed partial class WorldViewReadout : PanelContainer
{
    private readonly Label _label = new();

    public WorldViewReadout()
    {
        Name = "ViewReadout";
        MouseFilter = MouseFilterEnum.Ignore;
        AddThemeStyleboxOverride("panel", WorldViewOverlay.Backdrop());
        _label.MouseFilter = MouseFilterEnum.Ignore;
        AddChild(_label);
        Visible = false;
    }

    public string Text => _label.Text;

    public void Show(string text)
    {
        if (_label.Text == text) return;
        _label.Text = text;
        Visible = text.Length > 0;
        ResetSize();
    }
}
#endif
