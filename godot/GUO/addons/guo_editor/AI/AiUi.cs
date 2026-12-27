#if TOOLS
namespace GUO.Editor;

using System;
using Godot;

/// <summary>
/// The AI panel's look, taken from the editor's own theme so it follows the user's colours, fonts and
/// display scale. Nothing is cached: a static Godot resource would keep the assembly from reloading.
/// </summary>
internal static class AiUi
{
    // Godot has no speech bubble and no send arrow; drawn at 16 px like the editor's own icons.
    private const string ChatSvg = "<path d='M3 2h10a2 2 0 0 1 2 2v6a2 2 0 0 1-2 2H8l-4 3v-3H3a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2z' fill='#fff'/>";
    private const string SendSvg = "<path d='M8 14V3M3.5 7.5 8 3l4.5 4.5' fill='none' stroke='#fff' stroke-width='2' stroke-linecap='round' stroke-linejoin='round'/>";
    private const string ClockSvg = "<circle cx='8' cy='8' r='6' fill='none' stroke='#fff' stroke-width='1.8'/><path d='M8 4.5V8l2.5 2' fill='none' stroke='#fff' stroke-width='1.8' stroke-linecap='round' stroke-linejoin='round'/>";
    private const string StopSvg = "<rect x='4' y='4' width='8' height='8' rx='1.5' fill='#fff'/>";
    private const string SlidersSvg = "<path d='M2 4.5h6M12 4.5h2M2 11.5h2M8 11.5h6' stroke='#fff' stroke-width='1.8' stroke-linecap='round'/><circle cx='10' cy='4.5' r='1.9' fill='none' stroke='#fff' stroke-width='1.6'/><circle cx='6' cy='11.5' r='1.9' fill='none' stroke='#fff' stroke-width='1.6'/>";

    internal static float Scale => EditorInterface.Singleton.GetEditorScale();

    /// <summary>Pixels at 100% in the editor's display scale.</summary>
    internal static int Px(float at100) => Mathf.RoundToInt(at100 * Scale);

    internal static Theme Theme => EditorInterface.Singleton.GetEditorTheme();

    private static Color EditorColour(string name) => Theme.GetColor(name, "Editor");

    internal static Color Base => EditorColour("base_color");
    internal static Color Accent => EditorColour("accent_color");
    internal static Color Error => EditorColour("error_color");
    internal static Color Warning => EditorColour("warning_color");
    internal static Color Success => EditorColour("success_color");
    /// <summary>The editor's strong text colour: an answer is read, not glanced at.</summary>
    internal static Color Text => EditorColour("font_hover_color");
    internal static bool Dark => Base.Luminance < 0.5f;

    /// <summary>Secondary text: readable on the panel, clearly quieter than the answer.</summary>
    internal static Color Muted => new(Text, Text.A * 0.72f);

    /// <summary>A step from the panel's colour toward the text (raised) or away from it (sunk).</summary>
    internal static Color Raised(float by) => Base.Lerp(Dark ? Colors.White : Colors.Black, by);

    internal static Color Sunk(float by) => Base.Lerp(Colors.Black, Dark ? by : by * 0.35f);

    internal static int FontSize => Theme.GetFontSize("main_size", "EditorFonts");
    internal static int SmallSize => Math.Max(Px(11), FontSize - Px(2));
    internal static Font Bold => Theme.GetFont("bold", "EditorFonts");
    internal static Font Code => Theme.GetFont("source", "EditorFonts");

    internal static StyleBoxFlat Box(Color fill, float radius, float padX, float padY, Color? border = null, float width = 1)
    {
        var box = new StyleBoxFlat { BgColor = fill };
        box.SetCornerRadiusAll(Px(radius));
        box.ContentMarginLeft = box.ContentMarginRight = Px(padX);
        box.ContentMarginTop = box.ContentMarginBottom = Px(padY);
        if (border is { } b)
        {
            box.BorderColor = b;
            box.SetBorderWidthAll(Math.Max(1, Px(width)));
        }

        return box;
    }

    internal static Texture2D Icon(string name)
    {
        string svg = name switch { "Chat" => ChatSvg, "Send" => SendSvg, "Clock" => ClockSvg, "StopSquare" => StopSvg, "Sliders" => SlidersSvg, _ => null };
        if (svg == null) return Theme.HasIcon(name, "EditorIcons") ? Theme.GetIcon(name, "EditorIcons") : null;
        var image = new Image();
        image.LoadSvgFromString($"<svg xmlns='http://www.w3.org/2000/svg' width='16' height='16'>{svg}</svg>", Scale);
        return ImageTexture.CreateFromImage(image);
    }

    /// <summary>A flat icon button with a tooltip that is also its accessible name.</summary>
    internal static Button IconButton(string icon, string says, Action pressed)
    {
        var b = new Button { Flat = true, Icon = Icon(icon), TooltipText = says, AccessibilityName = says, CustomMinimumSize = new Vector2(Px(26), Px(26)), IconAlignment = HorizontalAlignment.Center };
        if (b.Icon == null) b.Text = says;
        b.AddThemeColorOverride("icon_normal_color", Muted);
        b.AddThemeColorOverride("icon_hover_color", Text);
        b.AddThemeColorOverride("icon_focus_color", Text);
        b.Pressed += pressed;
        return b;
    }

    internal static Button TextButton(string text, Action pressed, string tip = "")
    {
        var b = new Button { Text = text, TooltipText = tip };
        b.Pressed += pressed;
        return b;
    }

    /// <summary>The one main action of a screen: filled with the editor's accent colour.</summary>
    internal static void MakePrimary(Button b)
    {
        Color accent = Accent;
        Color ink = accent.Luminance > 0.4f ? new Color(0.08f, 0.08f, 0.08f) : Colors.White;
        b.AddThemeStyleboxOverride("normal", Box(accent, 5, 12, 6));
        b.AddThemeStyleboxOverride("hover", Box(accent.Lightened(0.12f), 5, 12, 6));
        b.AddThemeStyleboxOverride("pressed", Box(accent.Darkened(0.12f), 5, 12, 6));
        b.AddThemeStyleboxOverride("focus", Box(Colors.Transparent, 5, 12, 6, Text, 2));
        foreach (string state in new[] { "font_color", "font_hover_color", "font_pressed_color", "font_focus_color", "font_hover_pressed_color",
            "icon_normal_color", "icon_hover_color", "icon_pressed_color", "icon_focus_color" })
            b.AddThemeColorOverride(state, ink);
    }

    internal static Label Words(string text, bool muted = false, bool small = false)
    {
        var l = new Label
        {
            Text = text, AutowrapMode = TextServer.AutowrapMode.WordSmart, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(Px(40), 0),
        };
        // The theme insets labels; here words line up with the pictures and buttons above and below them.
        l.AddThemeStyleboxOverride("normal", new StyleBoxEmpty());
        l.AddThemeColorOverride("font_color", muted ? Muted : Text);
        if (small) l.AddThemeFontSizeOverride("font_size", SmallSize);
        return l;
    }

    internal static Label Heading(string text)
    {
        Label l = Words(text);
        l.AddThemeFontOverride("font", Bold);
        return l;
    }

    internal static MarginContainer Margin(float x, float y)
    {
        var m = new MarginContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        SetMargin(m, Px(x), Px(y));
        return m;
    }

    internal static void SetMargin(MarginContainer m, int x, int y)
    {
        m.AddThemeConstantOverride("margin_left", x);
        m.AddThemeConstantOverride("margin_right", x);
        m.AddThemeConstantOverride("margin_top", y);
        m.AddThemeConstantOverride("margin_bottom", y);
    }

    internal static VBoxContainer Column(float gap)
    {
        var v = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        v.AddThemeConstantOverride("separation", Px(gap));
        return v;
    }

    internal static HBoxContainer Row(float gap)
    {
        var h = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        h.AddThemeConstantOverride("separation", Px(gap));
        return h;
    }

    internal static HFlowContainer Flow(float gap)
    {
        var f = new HFlowContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        f.AddThemeConstantOverride("h_separation", Px(gap));
        f.AddThemeConstantOverride("v_separation", Px(gap));
        return f;
    }

    /// <summary>A button with a title, a line of detail and a picture, as tall as its words need at the width it gets.</summary>
    internal static Button Card(string title, string detail, Control picture, Action pressed, bool quiet = true)
    {
        var b = new Button { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, AccessibilityName = title };
        foreach (string state in new[] { "normal", "hover", "pressed" })
            b.AddThemeStyleboxOverride(state, Box(state == "normal" ? quiet ? Colors.Transparent : Raised(0.05f) : Raised(state == "hover" ? 0.1f : 0.15f), 6, 0, 0, quiet ? null : Raised(0.13f)));
        MarginContainer pad = Margin(10, 7);
        pad.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        b.AddChild(pad);
        HBoxContainer row = Row(10);
        pad.AddChild(row);
        if (picture != null) row.AddChild(picture);
        VBoxContainer words = Column(1);
        words.Alignment = BoxContainer.AlignmentMode.Center;
        row.AddChild(words);
        words.AddChild(Words(title));
        if (!string.IsNullOrEmpty(detail)) words.AddChild(Words(detail, muted: true, small: true));
        PassMouse(pad);
        void Fit() => b.CustomMinimumSize = new Vector2(0, pad.GetCombinedMinimumSize().Y);
        pad.MinimumSizeChanged += Fit;
        Fit();
        b.Pressed += pressed;
        return b;
    }

    /// <summary>An editor icon for the front of a card.</summary>
    internal static Control Picture(string icon) => new TextureRect
    {
        Texture = Icon(icon), StretchMode = TextureRect.StretchModeEnum.KeepCentered, CustomMinimumSize = new Vector2(Px(20), Px(20)), Modulate = Muted,
        SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
    };

    private static void PassMouse(Control c)
    {
        c.MouseFilter = Control.MouseFilterEnum.Ignore;
        foreach (Node child in c.GetChildren())
            if (child is Control inner) PassMouse(inner);
    }

    /// <summary>A line that clips instead of widening the panel, for a name the user or a server chose.</summary>
    internal static void Clip(Button b)
    {
        b.ClipText = true;
        if (b is OptionButton o) o.FitToLongestItem = false;
        b.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        b.CustomMinimumSize = new Vector2(Px(48), b.CustomMinimumSize.Y);
    }

    internal static void Status(Label label, string text, bool error)
    {
        if (label == null) return;
        label.Text = text;
        label.Visible = text.Length > 0;
        label.AddThemeColorOverride("font_color", error ? Warning : Muted);
    }

    internal static void Clear(Node parent)
    {
        foreach (Node child in parent.GetChildren())
        {
            parent.RemoveChild(child);
            child.QueueFree();
        }
    }
}
#endif
