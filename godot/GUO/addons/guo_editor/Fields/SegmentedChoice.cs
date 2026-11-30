#if TOOLS
namespace GUO.Editor;

using System;
using System.Collections.Generic;
using Godot;

/// <summary>
/// A row of toggle buttons for two to four stable choices, one of which is
/// always selected. Mirrors the part of <see cref="OptionButton"/> the editor
/// uses (AddItem, Selected, Select, ItemSelected, GetItemText, ...). One tab
/// stop: Left and Right move the selection, Space and Enter select. When the
/// row is given less width than it needs it shows an OptionButton with the
/// same items instead, so no label is ever clipped.
/// </summary>
internal sealed partial class SegmentedChoice : Container
{
    private readonly ButtonGroup _group = new();
    private readonly List<Button> _buttons = new();
    private readonly List<int> _ids = new();
    private readonly OptionButton _fallback = new() { Visible = false, FitToLongestItem = true };
    private readonly HBoxContainer _row = new();
    private int _selected = -1;
    private bool _disabled;
    private string _name = "";

    /// <summary>Raised with the new index when the user changes the choice (not on <see cref="Select"/>).</summary>
    public event Action<long> ItemSelected;

    public SegmentedChoice()
    {
        _row.AddThemeConstantOverride("separation", 0);
        AddChild(_row);
        AddChild(_fallback);
        _fallback.ItemSelected += i => Choose((int)i, true);
        FocusMode = FocusModeEnum.None;
    }

    /// <summary>
    /// When true the control may be laid out narrower than its buttons (give
    /// it ExpandFill) and then shows the drop-down. When false (the default)
    /// its minimum width is the row of buttons, like any other control.
    /// </summary>
    public bool AllowCollapse
    {
        get => _allowCollapse;
        set { _allowCollapse = value; UpdateMinimumSize(); QueueSort(); }
    }

    private bool _allowCollapse;

    public override void _Notification(int what)
    {
        if (what == NotificationSortChildren)
        {
            Fit();
            var rect = new Rect2(Vector2.Zero, Size);
            FitChildInRect(_fallback.Visible ? _fallback : _row, rect);
        }
    }

    /// <summary>What a screen reader announces for the group ("Art source").</summary>
    public string GroupName
    {
        get => _name;
        set
        {
            _name = value;
            AccessibilityName = value;
            _fallback.AccessibilityName = value;
            for (int i = 0; i < _buttons.Count; i++) Name(i);
        }
    }

    public int ItemCount => _buttons.Count;

    /// <summary>The selected index; setting it selects quietly, as <see cref="Select"/> does.</summary>
    public int Selected { get => _selected; set => Choose(value, false); }

    public bool Disabled
    {
        get => _disabled;
        set
        {
            _disabled = value;
            _fallback.Disabled = value;
            foreach (Button b in _buttons) b.Disabled = value || b.HasMeta("guo_disabled");
        }
    }

    public void AddItem(string text, int id = -1)
    {
        int index = _buttons.Count;
        var button = new Button
        {
            Text = text,
            ToggleMode = true,
            ButtonGroup = _group,
            Flat = false,
            FocusMode = index == 0 ? FocusModeEnum.All : FocusModeEnum.None,
            ActionMode = BaseButton.ActionModeEnum.Press,
        };
        button.Pressed += () => Choose(index, true);
        button.GuiInput += e => OnKey(e);
        _row.AddChild(button);
        _buttons.Add(button);
        _ids.Add(id < 0 ? index : id);
        _fallback.AddItem(text, id < 0 ? index : id);
        Name(index);
        if (_selected < 0) Choose(0, false);
        UpdateMinimumSize();
        QueueSort();
    }

    public int GetItemId(int index) => _ids[index];

    public int GetItemIndex(int id) => _ids.IndexOf(id);

    public string GetItemText(int index) => _buttons[index].Text;

    public void SetItemText(int index, string text)
    {
        _buttons[index].Text = text;
        _fallback.SetItemText(index, text);
        Name(index);
        UpdateMinimumSize();
        QueueSort();
    }

    public void SetItemTooltip(int index, string tooltip)
    {
        _buttons[index].TooltipText = tooltip;
        _fallback.SetItemTooltip(index, tooltip);
    }

    public void SetItemDisabled(int index, bool disabled)
    {
        Button b = _buttons[index];
        if (disabled) b.SetMeta("guo_disabled", true); else b.RemoveMeta("guo_disabled");
        b.Disabled = disabled || _disabled;
        _fallback.SetItemDisabled(index, disabled);
    }

    public bool IsItemDisabled(int index) => _buttons[index].HasMeta("guo_disabled");

    /// <summary>Selects without raising <see cref="ItemSelected"/>, as OptionButton.Select does.</summary>
    public void Select(int index) => Choose(index, false);

    /// <summary>Chooses an item as a click on it would, raising <see cref="ItemSelected"/> (tests and the tour).</summary>
    public void PressItem(int index) => Choose(index, true);

    /// <summary>The button for an item, for tests and the tour.</summary>
    internal Button ButtonAt(int index) => _buttons[index];

    /// <summary>True while the row is too narrow and the drop-down stands in.</summary>
    internal bool Collapsed => _fallback.Visible;

    private void Name(int index)
    {
        string text = _buttons[index].Text;
        _buttons[index].AccessibilityName = _name.Length > 0 ? $"{_name}: {text}" : text;
    }

    private void Choose(int index, bool user)
    {
        if (index < 0 || index >= _buttons.Count || (user && IsItemDisabled(index)))
        {
            Sync();
            return;
        }

        bool changed = index != _selected;
        _selected = index;
        Sync();
        if (user && changed)
        {
            ItemSelected?.Invoke(index);
        }
    }

    private void Sync()
    {
        for (int i = 0; i < _buttons.Count; i++)
        {
            _buttons[i].SetPressedNoSignal(i == _selected);
            // One tab stop: the selected button holds it.
            _buttons[i].FocusMode = i == Math.Max(0, _selected) ? FocusModeEnum.All : FocusModeEnum.None;
        }

        if (_selected >= 0 && _fallback.Selected != _selected) _fallback.Select(_selected);
    }

    private void OnKey(InputEvent e)
    {
        if (e is not InputEventKey { Pressed: true } key || _disabled) return;
        int step = key.Keycode switch { Key.Left => -1, Key.Right => 1, _ => 0 };
        if (step == 0) return;
        int i = _selected;
        for (int n = 0; n < _buttons.Count; n++)
        {
            i = (i + step + _buttons.Count) % _buttons.Count;
            if (!IsItemDisabled(i)) break;
        }

        Choose(i, true);
        _buttons[_selected].GrabFocus();
        GetViewport()?.SetInputAsHandled();
    }

    private float RowWidth()
    {
        float w = 0;
        foreach (Button b in _buttons) w += b.GetCombinedMinimumSize().X;
        return w;
    }

    private void Fit()
    {
        if (_buttons.Count == 0) return;
        bool narrow = Size.X > 0 && Size.X + 0.5f < RowWidth();
        if (narrow == _fallback.Visible) return;
        bool hadFocus = _fallback.HasFocus() || _buttons.Exists(b => b.HasFocus());
        _fallback.Visible = narrow;
        _row.Visible = !narrow;
        if (hadFocus)
        {
            if (narrow) _fallback.GrabFocus(); else _buttons[Math.Max(0, _selected)].GrabFocus();
        }
    }

    public override Vector2 _GetMinimumSize()
    {
        Vector2 row = _row.GetCombinedMinimumSize(), drop = _fallback.GetCombinedMinimumSize();
        float h = Math.Max(row.Y, drop.Y);
        foreach (Button b in _buttons) h = Math.Max(h, b.GetCombinedMinimumSize().Y);
        return new Vector2(_allowCollapse ? drop.X : Math.Max(RowWidth(), 0), h);
    }
}
#endif
