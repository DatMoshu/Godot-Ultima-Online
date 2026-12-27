#if TOOLS
namespace GUO.Editor;

using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

/// <summary>
/// The box at the bottom of the chat: context chips, the text, and one row with Add context, the model
/// picker and Send. It grows with the text up to a third of the panel. Enter sends, Shift+Enter adds a
/// line, and while an answer streams Send is Stop.
/// </summary>
[Tool]
public partial class AiComposer : PanelContainer
{
    private const int MaxLines = 14;

    private HFlowContainer _chips;
    private TextEdit _text;
    private Button _add, _model, _send;
    private bool _busy, _focused, _built;
    private readonly List<ChatContext> _context = new();
    private ContextSource _suggested;

    internal event Action Send, Stop, PickModel, AddContext;

    /// <summary>The offered chip was pressed.</summary>
    internal event Action<ContextSource> Offered;

    /// <summary>The user scrolls the conversation from the text box: -1 a page up, 1 a page down.</summary>
    internal event Action<int> Page;

    internal TextEdit Text => _text;
    internal Button SendButton => _send;
    internal Button ModelButton => _model;
    internal Button AddButton => _add;

    /// <summary>What goes with the next question.</summary>
    internal IReadOnlyList<ChatContext> Context => _context;

    /// <summary>The selection offered as a chip the user can add with one click, or null.</summary>
    internal ContextSource Suggested => _suggested;

    public override void _Ready()
    {
        if (_built) return;
        _built = true;
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        VBoxContainer column = AiUi.Column(6);
        AddChild(column);
        _chips = AiUi.Flow(4);
        _chips.Visible = false;
        column.AddChild(_chips);

        _text = new TextEdit
        {
            PlaceholderText = "Ask about this map, item or scene", SizeFlagsHorizontal = SizeFlags.ExpandFill,
            WrapMode = TextEdit.LineWrappingMode.Boundary, AccessibilityName = "Message", ContextMenuEnabled = true,
        };
        _text.AddThemeStyleboxOverride("normal", new StyleBoxEmpty { ContentMarginLeft = AiUi.Px(2), ContentMarginRight = AiUi.Px(2) });
        _text.AddThemeStyleboxOverride("focus", new StyleBoxEmpty());
        _text.AddThemeConstantOverride("line_spacing", AiUi.Px(3));
        _text.TextChanged += Fit;
        _text.Resized += Fit;
        _text.FocusEntered += () => { _focused = true; Restyle(); };
        _text.FocusExited += () => { _focused = false; Restyle(); };
        // HasImeText is the composer's own composition buffer. DisplayServer.ImeGetText looks up the focused
        // or popup window with no membership check and fatals (rb_map "!e") when a tool opens the windowed
        // editor before it has focus.
        _text.GuiInput += input => HandleKey(input, _text.HasImeText());
        column.AddChild(_text);

        HBoxContainer row = AiUi.Row(4);
        column.AddChild(row);
        _add = AiUi.IconButton("Add", "Add context: the selected asset, a map cell or the open scene", () => AddContext?.Invoke());
        row.AddChild(_add);
        _model = new Button { Flat = true, Alignment = HorizontalAlignment.Left, SizeFlagsHorizontal = SizeFlags.ExpandFill, IconAlignment = HorizontalAlignment.Right };
        AiUi.Clip(_model);
        _model.AddThemeColorOverride("font_color", AiUi.Muted);
        _model.AddThemeFontSizeOverride("font_size", AiUi.SmallSize);
        _model.Pressed += () => PickModel?.Invoke();
        row.AddChild(_model);
        _send = new Button { IconAlignment = HorizontalAlignment.Center, CustomMinimumSize = new Vector2(AiUi.Px(30), AiUi.Px(28)) };
        _send.Pressed += () =>
        {
            if (_busy) Stop?.Invoke();
            else Send?.Invoke();
        };
        row.AddChild(_send);
        SetBusy(false);
        Restyle();
        Fit();
    }

    internal void Restyle()
    {
        AddThemeStyleboxOverride("panel", AiUi.Box(AiUi.Sunk(0.2f), 8, 9, 8, _focused ? AiUi.Accent : AiUi.Raised(0.2f)));
        AiUi.MakePrimary(_send);
        foreach (string state in new[] { "normal", "hover", "pressed", "focus" })
        {
            var box = (StyleBoxFlat)_send.GetThemeStylebox(state).Duplicate();
            box.ContentMarginLeft = box.ContentMarginRight = AiUi.Px(6);
            box.ContentMarginTop = box.ContentMarginBottom = AiUi.Px(5);
            _send.AddThemeStyleboxOverride(state, box);
        }
    }

    internal void SetBusy(bool busy)
    {
        _busy = busy;
        _send.Icon = AiUi.Icon(busy ? "StopSquare" : "Send");
        _send.TooltipText = busy ? "Stop this answer (Esc)" : "Send (Enter)";
        _send.AccessibilityName = busy ? "Stop" : "Send";
    }

    internal void SetModel(string text, string tip)
    {
        _model.Text = text + "  \u25be";
        _model.TooltipText = tip;
        _model.AccessibilityName = "Model: " + text;
    }

    /// <summary>Two lines at rest, then as tall as the text, up to a third of the panel; after that it scrolls.</summary>
    private void Fit()
    {
        int lines = 0;
        for (int i = 0; i < _text.GetLineCount() && lines <= MaxLines; i++) lines += _text.GetLineWrapCount(i) + 1;
        float line = _text.GetLineHeight();
        float room = GetParentControl() is { } panel ? Math.Max(line * 3, panel.Size.Y * 0.33f) : line * MaxLines;
        float height = Math.Min(Math.Clamp(lines, 2, MaxLines) * line, room) + AiUi.Px(2);
        if (!Mathf.IsEqualApprox(_text.CustomMinimumSize.Y, height)) _text.CustomMinimumSize = new Vector2(AiUi.Px(40), height);
    }

    // Returning without accepting a composing Enter lets TextEdit commit its IME candidate.
    // The smoke calls this with a simulated composition flag; the real path passes HasImeText.
    internal void HandleKey(InputEvent input, bool composing)
    {
        if (input is not InputEventKey { Pressed: true } key || key.CtrlPressed || key.AltPressed || key.MetaPressed || composing) return;
        switch (key.Keycode)
        {
            case Key.Enter or Key.KpEnter:
                _text.AcceptEvent();
                if (key.Echo) return;
                if (key.ShiftPressed) _text.InsertTextAtCaret("\n");
                else if (!_busy) Send?.Invoke();
                break;
            case Key.Tab:
                // A tab character is no use in a question, and trapping the key would lock out the keyboard.
                _text.AcceptEvent();
                (key.ShiftPressed ? _text.FindPrevValidFocus() : _text.FindNextValidFocus())?.GrabFocus();
                break;
            case Key.Escape when _busy:
                _text.AcceptEvent();
                Stop?.Invoke();
                break;
            case Key.Pageup or Key.Pagedown:
                _text.AcceptEvent();
                Page?.Invoke(key.Keycode == Key.Pageup ? -1 : 1);
                break;
        }
    }

    internal void Add(ChatContext c)
    {
        _context.RemoveAll(x => x.Kind == c.Kind && x.Label == c.Label);
        _context.Add(c);
        DrawChips();
    }

    internal void Remove(ChatContext c)
    {
        _context.Remove(c);
        DrawChips();
    }

    internal void ClearContext()
    {
        _context.Clear();
        DrawChips();
    }

    internal void Suggest(ContextSource s)
    {
        if (s != null && Has(s)) s = null;
        bool same = s?.Label == _suggested?.Label && s?.Kind == _suggested?.Kind;
        _suggested = s;
        if (!same) DrawChips();
    }

    private bool Has(ContextSource s) => _context.Any(x => x.Kind == s.Kind && x.Label == s.Label);

    internal void DrawChips()
    {
        AiUi.Clear(_chips);
        foreach (ChatContext c in _context) _chips.AddChild(Chip(c, () => Remove(c)));
        if (_suggested is { } s && !Has(s))
        {
            var offer = new Button { Text = Short(s.Label), Icon = AiUi.Icon("Add"), TooltipText = "Send this with your question:\n" + s.Label, AccessibilityName = "Add context " + s.Label };
            offer.AddThemeFontSizeOverride("font_size", AiUi.SmallSize);
            offer.AddThemeColorOverride("font_color", AiUi.Muted);
            offer.AddThemeColorOverride("icon_normal_color", AiUi.Muted);
            foreach (string state in new[] { "normal", "hover", "pressed" })
                offer.AddThemeStyleboxOverride(state, AiUi.Box(state == "normal" ? Colors.Transparent : AiUi.Raised(0.1f), 5, 6, 2, AiUi.Raised(0.18f)));
            offer.Pressed += () => Offered?.Invoke(s);
            _chips.AddChild(offer);
        }

        _chips.Visible = _chips.GetChildCount() > 0;
    }

    private static string Short(string label) => label.Length > 34 ? label[..33] + "\u2026" : label;

    /// <summary>A context chip: the asset's own sprite, unfiltered, its name, and a cross when it can be taken off.</summary>
    internal static Control Chip(ChatContext c, Action remove)
    {
        var box = new PanelContainer { TooltipText = c.Text.Length > 0 ? (c.Text.Length > 400 ? c.Text[..400] + "..." : c.Text) : c.Label };
        box.AddThemeStyleboxOverride("panel", AiUi.Box(AiUi.Raised(0.17f), 5, 6, 2));
        HBoxContainer row = AiUi.Row(4);
        row.MouseFilter = MouseFilterEnum.Pass;
        box.AddChild(row);
        if (c.Png != null)
        {
            var image = new Image();
            if (image.LoadPngFromBuffer(c.Png) == Error.Ok) row.AddChild(Sprite(image, 18));
        }
        else if (AiUi.Icon(c.Kind switch { "cell" => "GridMap", "scene" => "PackedScene", _ => "Image" }) is { } icon)
        {
            row.AddChild(new TextureRect { Texture = icon, StretchMode = TextureRect.StretchModeEnum.KeepCentered, MouseFilter = MouseFilterEnum.Pass, Modulate = AiUi.Muted });
        }

        var name = new Label { Text = Short(c.Label), MouseFilter = MouseFilterEnum.Pass };
        name.AddThemeFontSizeOverride("font_size", AiUi.SmallSize);
        row.AddChild(name);
        if (remove != null)
        {
            Button cross = AiUi.IconButton("GuiClose", "Remove " + c.Label, remove);
            cross.CustomMinimumSize = new Vector2(AiUi.Px(18), AiUi.Px(18));
            row.AddChild(cross);
        }

        return box;
    }

    /// <summary>A UO sprite at a whole-number scale inside a square, never filtered.</summary>
    internal static TextureRect Sprite(Image image, float side)
    {
        // UO art carries empty margins: cut them, so the item sits in the middle at the largest whole scale.
        Rect2I used = image.GetUsedRect();
        if (used.Size.X > 0 && used.Size.Y > 0) image = image.GetRegion(used);
        int box = AiUi.Px(side), longest = Math.Max(1, Math.Max(image.GetWidth(), image.GetHeight())), k = box / longest;
        if (k > 1) image.Resize(image.GetWidth() * k, image.GetHeight() * k, Image.Interpolation.Nearest);
        return new TextureRect
        {
            Texture = ImageTexture.CreateFromImage(image), TextureFilter = TextureFilterEnum.Nearest, MouseFilter = MouseFilterEnum.Pass,
            CustomMinimumSize = new Vector2(box, box), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, SizeFlagsVertical = SizeFlags.ShrinkCenter,
            StretchMode = k >= 1 ? TextureRect.StretchModeEnum.KeepCentered : TextureRect.StretchModeEnum.KeepAspectCentered,
        };
    }
}
#endif
