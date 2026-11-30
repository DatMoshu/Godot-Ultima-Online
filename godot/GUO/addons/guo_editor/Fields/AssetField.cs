#if TOOLS
namespace GUO.Editor;

using System;
using Godot;

/// <summary>
/// A text box for a UO id, like Unity's object field. A round finder button
/// at the right end opens a browse window locked to the field's kind. Typing suggests matches as F3 does: by hex ("0x0E75", "e75"),
/// decimal ("3701") or name ("torch"), with a picture of each. The art or
/// hue swatch sits beside the value; clicking it shows the asset in UO Assets.
/// A matching asset dragged from UO Assets drops on the field; while a drag is
/// under way the field lights up for one it takes and says why it refuses one
/// it does not ("takes a hue, not a static").
/// </summary>
/// <remarks>
/// <see cref="Committed"/> fires once per choice: Enter, a click on a
/// suggestion, a pick in the browse window, a drop, or leaving the box with a
/// changed value. A value the install does not have is refused, and the box
/// says so. Down or Ctrl+Space shows the recent picks before anything is
/// typed; Ctrl+Enter opens the browse window.
/// </remarks>
[Tool]
public partial class AssetField : PanelContainer
{
    /// <summary>Shows an id in the UO Assets dock. The plugin sets it; a click on the picture calls it.</summary>
    public static Action<AssetPickKind, int> Reveal { get; set; }

    private readonly EditorData _data;
    private AssetPickKind _kind;
    private int _value;
    private Button _browse, _clear;
    private bool _dragOk;
    private string _dragRefusal;
    private TextureRect _thumb;
    private LineEdit _edit;
    private Label _name;
    private AssetSuggest _suggest;
    private bool _ready;
    private bool _theming;

    public AssetField() : this(null, AssetPickKind.Static)
    {
    }

    public AssetField(EditorData data, AssetPickKind kind, int value = 0)
    {
        _data = data;
        _kind = kind;
        _value = value;
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        MouseFilter = MouseFilterEnum.Stop;
    }

    /// <summary>A choice was made: the new id.</summary>
    public event Action<int> Committed;

    /// <summary>0 is a value (a hue field's "no hue"), not an empty field.</summary>
    public bool AllowZero { get; set; }

    /// <summary>
    /// The box empties after each choice and keeps the focus, for typing one
    /// id after another (Gump Studio's "Add gump art" box). The value is not kept.
    /// </summary>
    public bool QuickAdd { get; set; }

    /// <summary>Enter raises <see cref="Committed"/> even when the value did not change (an "open this id" box).</summary>
    public bool AlwaysCommit { get; set; }

    /// <summary>Shown when the box is empty.</summary>
    public string Placeholder { get; set; } = "";

    /// <summary>
    /// The kinds a drop or a pick may bring (default: just <see cref="Kind"/>).
    /// A field that takes Static and Land switches <see cref="Kind"/> when the
    /// other one arrives, and raises <see cref="Committed"/>.
    /// </summary>
    public AssetPickKind[] AcceptKinds { get; set; }

    private AssetPickKind[] Accepted => AcceptKinds is { Length: > 0 } k ? k : new[] { _kind };

    public AssetPickKind Kind
    {
        get => _kind;
        set
        {
            _kind = value;
            Display();
        }
    }

    public int Value
    {
        get => _value;
        set => SetValue(value, false);
    }

    internal LineEdit Edit => _edit;

    internal AssetSuggest Suggest => _suggest;

    internal EditorData DataSource => _data;

    private AssetCatalog Catalog => AssetCatalog.Of(_data);

    private static float UiScale => EditorInterface.Singleton.GetEditorScale();

    public override void _Ready()
    {
        if (_ready)
        {
            return;
        }

        _ready = true;
        TextureFilter = TextureFilterEnum.Nearest;
        var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Pass };
        row.AddThemeConstantOverride("separation", (int)(4 * UiScale));
        AddChild(row);

        _browse = new Button
        {
            Flat = true,
            FocusMode = FocusModeEnum.All,
            MouseDefaultCursorShape = CursorShape.PointingHand,
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
        };
        _browse.Pressed += OpenBrowser;

        _clear = new Button
        {
            Flat = true,
            FocusMode = FocusModeEnum.All,
            Visible = false,
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
        };
        _clear.Pressed += () => Choose(0, false);

        _thumb = new TextureRect
        {
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            // Art is never filtered (AGENTS.md rule 7).
            TextureFilter = TextureFilterEnum.Nearest,
            MouseFilter = MouseFilterEnum.Stop,
            MouseDefaultCursorShape = CursorShape.PointingHand,
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
        };
        _thumb.GuiInput += e =>
        {
            if (e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } && HasValue)
            {
                Reveal?.Invoke(_kind, _value);
            }
        };
        row.AddChild(_thumb);

        _edit = new LineEdit
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(64 * UiScale, 0),
            SelectAllOnFocus = true,
            ContextMenuEnabled = true,
        };
        foreach (string style in new[] { "normal", "focus", "read_only" })
        {
            _edit.AddThemeStyleboxOverride(style, new StyleBoxEmpty());
        }

        _edit.TextChanged += OnTyped;
        _edit.GuiInput += OnKey;
        _edit.FocusEntered += () =>
        {
            _name.Visible = false;
            QueueRedraw();
        };
        _edit.FocusExited += OnFocusLost;
        row.AddChild(_edit);

        _name = new Label
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsStretchRatio = 1.6f,
            ClipText = true,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        row.AddChild(_name);
        // After the text, so Tab reaches them in reading order.
        row.AddChild(_clear);
        row.AddChild(_browse);

        // A drag over the text or the picture lands on the field, not on the LineEdit's own text drop.
        var canDrop = Callable.From<Vector2, Variant, bool>(_CanDropData);
        var drop = Callable.From<Vector2, Variant>(_DropData);
        _edit.SetDragForwarding(default, canDrop, drop);
        _thumb.SetDragForwarding(default, canDrop, drop);

        _suggest = new AssetSuggest(this);
        _suggest.Picked += id => Choose(id, true);

        if (_data != null)
        {
            _data.Loaded += OnDataLoaded;
        }

        ApplyTheme();
        Display();
    }

    public override void _ExitTree()
    {
        _suggest?.Close();
    }

    public override void _Notification(int what)
    {
        if (what == NotificationThemeChanged && _ready)
        {
            ApplyTheme();
        }
        else if (what == NotificationDragBegin && _ready)
        {
            DragFeedback(GetViewport().GuiGetDragData());
        }
        else if (what == NotificationDragEnd && _ready)
        {
            DragEnded();
        }
        else if (what == NotificationPredelete)
        {
            if (_data != null)
            {
                _data.Loaded -= OnDataLoaded;
            }

            _suggest?.Discard();
        }
    }

    private void OnDataLoaded() => Display();

    /// <summary>The box draws as a LineEdit: the editor's own field frame, and its focus ring while typing.</summary>
    private void ApplyTheme()
    {
        // An override on this control raises its own theme-changed notification.
        if (_theming)
        {
            return;
        }

        _theming = true;
        AddThemeStyleboxOverride("panel", GetThemeStylebox("normal", "LineEdit"));
        Theme editor = EditorInterface.Singleton.GetEditorTheme();
        // A circle with a dot, as Unity's object picker: "find one of these".
        _browse.Icon = editor.HasIcon("GuiRadioChecked", "EditorIcons") ? editor.GetIcon("GuiRadioChecked", "EditorIcons") : editor.GetIcon("Search", "EditorIcons");
        _clear.Icon = editor.GetIcon("Close", "EditorIcons");
        _name.AddThemeColorOverride("font_color", GetThemeColor("font_placeholder_color", "LineEdit"));
        _edit.PlaceholderText = Placeholder;
        _theming = false;
    }

    public override void _Draw()
    {
        if (_edit != null && (_edit.HasFocus() || _dragOk))
        {
            DrawStyleBox(GetThemeStylebox("focus", "LineEdit"), new Rect2(Vector2.Zero, Size));
        }
    }

    /// <summary>True while a drag this field would take is under way (the whole body is lit).</summary>
    internal bool DragHighlighted => _dragOk;

    /// <summary>The name line's text (the reason a drop is refused shows here).</summary>
    internal string NameText => _name?.Text ?? "";

    /// <summary>True when the clear button is offered.</summary>
    internal bool ClearOffered => _clear?.Visible == true;

    internal Button FinderButton => _browse;

    /// <summary>
    /// A drag began or ended anywhere in the editor: light up for a payload
    /// this field takes, explain a typed payload it does not.
    /// </summary>
    internal void DragFeedback(Variant data)
    {
        if (!_ready) return;
        AssetPickKind? kind = PayloadKind(data);
        _dragOk = kind is AssetPickKind k && Array.IndexOf(Accepted, k) >= 0;
        _dragRefusal = kind is AssetPickKind other && !_dragOk
            ? $"takes a {AssetCatalog.Noun(_kind)}, not a {AssetCatalog.Noun(other)}"
            : null;
        if (_dragRefusal != null)
        {
            _name.Text = _dragRefusal;
            _name.TooltipText = _dragRefusal;
            _name.Visible = true;
            _name.AddThemeColorOverride("font_color", GetThemeColor("error_color", "Editor") * new Color(1, 1, 1, 0.8f));
        }

        QueueRedraw();
    }

    internal void DragEnded()
    {
        bool had = _dragOk || _dragRefusal != null;
        _dragOk = false;
        _dragRefusal = null;
        if (had) Display();
        QueueRedraw();
    }

    private bool HasValue => _value > 0 || (AllowZero && _value == 0 && _kind == AssetPickKind.Hue);

    /// <summary>Sets the value without raising <see cref="Committed"/> (or with it, when <paramref name="raise"/>).</summary>
    public void SetValue(int id, bool raise)
    {
        _value = id;
        Display();
        if (raise)
        {
            Committed?.Invoke(id);
        }
    }

    /// <summary>Writes the value, its name and its picture into the box.</summary>
    private void Display(string problem = null)
    {
        if (!_ready)
        {
            return;
        }

        bool quiet = QuickAdd || (_value == 0 && !AllowZero);
        _edit.Text = quiet ? "" : AssetCatalog.Format(_kind, _value);
        _edit.PlaceholderText = Placeholder;
        string noun = AssetCatalog.Noun(_kind);
        _browse.TooltipText = $"Find a {noun} (Ctrl+Enter)";
        _browse.AccessibilityName = $"Find {noun}";
        _clear.TooltipText = AllowZero && _kind == AssetPickKind.Hue ? "No hue" : "Clear";
        _clear.AccessibilityName = $"Clear {noun}";
        _clear.Visible = AllowZero && !QuickAdd && _value != 0;

        AssetCatalog cat = Catalog;
        string name = problem ?? "";
        Texture2D thumb = null;
        if (problem == null && !quiet && cat != null && cat.Ready)
        {
            if (_kind == AssetPickKind.Hue && _value == 0)
            {
                name = "no hue";
            }
            else if (AllowZero && _value == 0)
            {
                name = "none";
            }
            else if (cat.Exists(_kind, _value))
            {
                name = cat.Name(_kind, _value);
                thumb = cat.Thumb(_kind, _value);
            }
            else
            {
                name = $"no {AssetCatalog.Noun(_kind)} {AssetCatalog.Format(_kind, _value)}";
            }
        }

        _name.Text = name;
        _name.TooltipText = name;
        _name.Visible = !_edit.HasFocus() && name.Length > 0;
        _name.RemoveThemeColorOverride("font_color");
        _name.AddThemeColorOverride("font_color", problem != null
            ? GetThemeColor("error_color", "Editor")
            : GetThemeColor("font_placeholder_color", "LineEdit"));

        _thumb.Texture = thumb;
        _thumb.Visible = thumb != null;
        float s = UiScale;
        _thumb.CustomMinimumSize = _kind == AssetPickKind.Hue ? new Vector2(32, 10) * s : new Vector2(20, 20) * s;
        _thumb.TooltipText = thumb != null ? $"{name}\nClick to show it in UO Assets" : "";
    }

    private void OnTyped(string text)
    {
        if (_edit.HasFocus())
        {
            _suggest.Open(text);
        }
    }

    private void OnKey(InputEvent e)
    {
        if (e is not InputEventKey { Pressed: true } k)
        {
            return;
        }

        bool handled = true;
        switch (k.Keycode)
        {
            case Key.Enter or Key.KpEnter when k.CtrlPressed:
                OpenBrowser();
                break;
            case Key.Enter or Key.KpEnter:
                CommitTyped();
                break;
            case Key.Space when k.CtrlPressed:
                _suggest.Open(_edit.Text, true);
                break;
            case Key.Down:
                if (_suggest.IsOpen)
                {
                    _suggest.Move(1);
                }
                else
                {
                    _suggest.Open(_edit.Text, true);
                }

                break;
            case Key.Up when _suggest.IsOpen:
                _suggest.Move(-1);
                break;
            case Key.Pagedown when _suggest.IsOpen:
                _suggest.Move(8);
                break;
            case Key.Pageup when _suggest.IsOpen:
                _suggest.Move(-8);
                break;
            case Key.Escape:
                if (_suggest.IsOpen)
                {
                    _suggest.Close();
                }
                else
                {
                    Display();
                    _edit.ReleaseFocus();
                }

                break;
            default:
                handled = false;
                break;
        }

        if (handled)
        {
            _edit.AcceptEvent();
        }
    }

    /// <summary>Enter: the highlighted suggestion, else what was typed if it is an id the install has, else the best name match.</summary>
    public void CommitTyped()
    {
        if (_suggest.IsOpen && _suggest.Current is int highlighted)
        {
            Choose(highlighted, true);
            return;
        }

        string text = _edit.Text.Trim();
        if (text.Length == 0)
        {
            _suggest.Close();
            if (!QuickAdd && AllowZero)
            {
                Choose(0, true);
            }
            else
            {
                Display();
            }

            return;
        }

        AssetCatalog cat = Catalog;
        if (cat == null || !cat.Ready)
        {
            Display("the client data is still loading");
            return;
        }

        if (AssetCatalog.ParseNumber(text) is int id)
        {
            if (cat.Exists(_kind, id) || (AllowZero && id == 0))
            {
                Choose(id, true);
            }
            else
            {
                Refuse($"no {AssetCatalog.Noun(_kind)} {AssetCatalog.Format(_kind, id)} in this install");
            }

            return;
        }

        var best = cat.Query(_kind, text, 1);
        if (best.Count > 0)
        {
            Choose(best[0].Id, true);
        }
        else
        {
            Refuse($"no {AssetCatalog.Noun(_kind)} matches \"{text}\"");
        }
    }

    private void Refuse(string why)
    {
        _suggest.Close();
        _name.Text = why;
        _name.TooltipText = why;
        _name.Visible = true;
        _name.AddThemeColorOverride("font_color", GetThemeColor("error_color", "Editor"));
    }

    /// <summary>A choice from any route: remember it, show it, tell the owner.</summary>
    private void Choose(int id, bool keepFocus, bool force = false)
    {
        _suggest.Close();
        if (id > 0 || !AllowZero)
        {
            AssetCatalog.Remember(_kind, id);
        }

        bool changed = force || id != _value || QuickAdd || (AlwaysCommit && keepFocus);
        _value = id;
        Display();
        if (QuickAdd && keepFocus)
        {
            _edit.GrabFocus();
        }

        if (changed)
        {
            Committed?.Invoke(id);
        }
    }

    private void OnFocusLost()
    {
        QueueRedraw();

        // Tab (or a click away) takes the highlighted suggestion, as Unity's field does.
        int? highlighted = _suggest.IsOpen ? _suggest.Current : null;

        // Deferred: a click on a suggestion is handled first, whatever the focus did.
        Callable.From(() =>
        {
            if (!GodotObject.IsInstanceValid(this) || _edit.HasFocus())
            {
                return;
            }

            _suggest.Close();
            string text = _edit.Text.Trim();
            string shown = (QuickAdd || (_value == 0 && !AllowZero)) ? "" : AssetCatalog.Format(_kind, _value);
            if (QuickAdd || text.Length == 0 || text == shown || Catalog?.Ready != true)
            {
                Display();
                return;
            }

            if (AssetCatalog.ParseNumber(text) is int id && (Catalog.Exists(_kind, id) || (AllowZero && id == 0)))
            {
                Choose(id, false);
            }
            else if (highlighted is int pick)
            {
                Choose(pick, false);
            }
            else
            {
                Display();
            }
        }).CallDeferred();
    }

    /// <summary>Opens the browse window on the current value.</summary>
    public void OpenBrowser()
    {
        _suggest.Close();
        AcceptDialog dialog = AssetPicker.Open(this, _kind, Accepted, _data, _value, (kind, id) =>
        {
            bool switched = kind != _kind;
            _kind = kind;
            Choose(id, QuickAdd, switched);
        });
        // Picked or cancelled, the keyboard comes back to the field.
        dialog.TreeExiting += () =>
        {
            if (IsInstanceValid(this) && IsInsideTree()) _edit.CallDeferred(Control.MethodName.GrabFocus);
        };
    }

    /// <summary>What each kind's drag carries; every UO Assets panel uses these keys.</summary>
    public static string DropKey(AssetPickKind kind) => kind switch
    {
        AssetPickKind.Gump => "guo_gump",
        AssetPickKind.Static => "guo_static",
        AssetPickKind.Land => "guo_land",
        AssetPickKind.Hue => "guo_hue",
        AssetPickKind.Sound => "guo_sound",
        AssetPickKind.Music => "guo_music",
        AssetPickKind.Cliloc => "guo_cliloc",
        _ => "guo_multi",
    };

    /// <summary>The kind a typed payload carries, or null for anything else.</summary>
    public static AssetPickKind? PayloadKind(Variant data)
    {
        if (data.VariantType != Variant.Type.Dictionary) return null;
        Godot.Collections.Dictionary d = data.AsGodotDictionary();
        foreach (AssetPickKind k in Enum.GetValues<AssetPickKind>())
        {
            if (d.ContainsKey(DropKey(k))) return k;
        }

        return null;
    }

    public override bool _CanDropData(Vector2 atPosition, Variant data)
    {
        AssetPickKind? kind = PayloadKind(data);
        bool ok = kind is AssetPickKind k && Array.IndexOf(Accepted, k) >= 0;
        if (!ok && kind != null && _ready && _dragRefusal == null) DragFeedback(data);
        return ok;
    }

    public override void _DropData(Vector2 atPosition, Variant data)
    {
        if (!_CanDropData(atPosition, data) || PayloadKind(data) is not AssetPickKind kind)
        {
            return;
        }

        int id = data.AsGodotDictionary()[DropKey(kind)].AsInt32();
        _dragOk = false;
        _dragRefusal = null;
        QueueRedraw();
        AssetCatalog cat = Catalog;
        if (cat != null && cat.Ready && !cat.Exists(kind, id) && !(AllowZero && id == 0))
        {
            Refuse($"no {AssetCatalog.Noun(kind)} {AssetCatalog.Format(kind, id)} in this install");
            return;
        }

        bool switched = kind != _kind;
        _kind = kind;
        Choose(id, false, switched);
    }
}
#endif
