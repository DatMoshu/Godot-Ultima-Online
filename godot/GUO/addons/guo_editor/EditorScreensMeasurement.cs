#if TOOLS
namespace GUO.Editor;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Godot;

public partial class EditorScreens
{
    private sealed record PixelRect(int x, int y, int w, int h);
    private sealed record ControlRef(string region, string path);

    private static readonly Regex LocalPath = new(@"(?:[A-Za-z]:[/\\]|\\\\)[^\s""'<>|]*");

    private void SetPrivateNames()
    {
        string profile = System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile);
        string[] settings = { "UO_EDITOR_NAME", "UO_SHARD_GM_ACCOUNT", "UO_SHARD_GM_ACCOUNTS", "UO_ANDROID_ACCOUNT", "UO_DECK_ACCOUNT", "UO_ACCOUNT" };
        string[] names = settings.SelectMany(key => EditorData.Setting(key, "").Split(',', StringSplitOptions.TrimEntries))
            .Append(System.Environment.UserName).Append(Path.GetFileName(profile.TrimEnd('/', '\\')))
            .Where(name => !string.IsNullOrWhiteSpace(name) && !name.Contains('%'))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(name => name.Length)
            .Select(Regex.Escape).ToArray();
        if (names.Length > 0) _privateNames = new Regex(string.Join("|", names), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    private string Clean(string text)
    {
        string clean = LocalPath.Replace(text ?? "", "[path]");
        return _privateNames?.Replace(clean, "[redacted]") ?? clean;
    }

    private async Task Shot(string name, Node subject)
    {
        Reserve(name);
        await Frames(4);
        Window editor = EditorInterface.Singleton.GetBaseControl().GetWindow();
        using Image image = editor.GetTexture()?.GetImage();
        if (image == null || image.IsEmpty()) throw new InvalidOperationException("The editor viewport returned no image.");
        int width = image.GetWidth(), height = image.GetHeight();
        var bounds = new Rect2(0, 0, width, height);
        if (!IsShown(subject) || VisibleRect(subject, editor, bounds) == null)
        {
            SkipReserved(name, "The selected screen is outside the editor viewport or hidden in this layout.");
            return;
        }

        var regions = new List<object>();
        var controls = new List<object>();
        var layout = new List<object>();
        var colours = new Dictionary<(string Hex, string Role), HashSet<ControlRef>>();
        var fonts = new Dictionary<(string Family, int Size), HashSet<ControlRef>>();
        foreach (Region region in _regions)
        {
            if (!GodotObject.IsInstanceValid(region.Root) || !IsShown(region.Root)
                || VisibleRect(region.FrameArea ?? region.Root, editor, bounds) is not { } rect) continue;
            regions.Add(new { name = region.Name, rect, role = region.Role });
            foreach (Control control in VisibleControls(region.Root))
            {
                if (VisibleRect(control, editor, bounds) is not { } visible) continue;
                var reference = new ControlRef(region.Name, Clean(region.Root.GetPathTo(control).ToString()));
                string key = Clean(StableKey(region, control));
                var state = new Dictionary<string, bool> { ["visible"] = true, ["focused"] = control.HasFocus() };
                if (control is BaseButton button)
                {
                    state["disabled"] = button.Disabled;
                    state["pressed"] = button.ButtonPressed;
                }
                controls.Add(new
                {
                    reference.region, reference.path, key, @class = control.GetType().Name,
                    text = Clean(ControlText(control)), tooltip = Clean(control.TooltipText), rect = visible, state,
                });
                if (control is Container container) layout.Add(MeasureLayout(container, reference, key));
                MeasureTheme(control, reference, colours, fonts);
            }
        }

        string png = Path.Combine(_out, name + ".png");
        if (image.SavePng(png) != Error.Ok) throw new IOException($"Could not save {name}.png.");
        WriteJson(name + ".measured.json", new
        {
            schema = Schema, name, window_size = new[] { width, height },
            captured_utc = DateTime.UtcNow, godot_version = Engine.GetVersionInfo()["string"].AsString(),
            regions, controls, layout,
            colours = colours.Select(entry => new { hex = entry.Key.Hex, role = entry.Key.Role, controls = entry.Value }),
            fonts = fonts.Select(entry => new { family = entry.Key.Family, size = entry.Key.Size, controls = entry.Value }),
        });
        _written.Add(name);
        GD.Print($"[GUO editor screens] captured {name} ({controls.Count} controls)");
    }

    private void SkipReserved(string name, string reason) => _skipped.Add(new(name, reason));

    private static string StableKey(Region region, Control control)
    {
        var segments = new Stack<string>();
        for (Node node = control; node != region.Root; node = node.GetParent())
        {
            string name = node.Name;
            if (name.StartsWith('@'))
            {
                Type type = node.GetType();
                int index = 0;
                foreach (Node sibling in node.GetParent().GetChildren(includeInternal: true))
                {
                    if (sibling == node) break;
                    if (sibling.GetType() == type) index++;
                }
                name = $"{type.Name}[{index}]";
            }
            segments.Push(name);
        }
        return region.Name + "/" + (segments.Count == 0 ? "." : string.Join("/", segments));
    }

    private static IEnumerable<Control> VisibleControls(Node node)
    {
        if (!IsShown(node)) yield break;
        if (node is Control control) yield return control;
        foreach (Node child in node.GetChildren(includeInternal: true))
        {
            // Dialogs are measured as separate regions with their own viewport coordinates.
            if (child is Window) continue;
            foreach (Control descendant in VisibleControls(child)) yield return descendant;
        }
    }

    private static string ControlText(Control control) => control switch
    {
        OptionButton option when option.Selected >= 0 => option.GetItemText(option.Selected),
        Button button => button.Text.Length == 0 ? button.AccessibilityName : button.Text,
        TabBar tabs => string.Join(" | ", Enumerable.Range(0, tabs.TabCount)
            .Where(index => !tabs.IsTabHidden(index)).Select(index => tabs.GetTabTitle(index))),
        Label label => label.Text,
        RichTextLabel rich => rich.GetParsedText(),
        LineEdit { Secret: true } => "",
        LineEdit line => line.Text.Length == 0 ? line.PlaceholderText : line.Text,
        TextEdit edit => edit.Text.Length == 0 ? edit.PlaceholderText : edit.Text,
        _ => "",
    };

    private static PixelRect VisibleRect(Node node, Window editor, Rect2 bounds)
    {
        if (node is Window window)
            return ToPixels(new Rect2(window.Position, window.Size).Intersection(bounds));
        if (node is not Control control || control.GetViewport() is not Window viewport) return null;
        Rect2 rect = FrameRect(control, viewport, editor).Intersection(bounds);
        for (Node parent = control.GetParent(); parent != null && parent != viewport; parent = parent.GetParent())
        {
            if (parent is Control { ClipContents: true } clip)
                rect = rect.Intersection(FrameRect(clip, viewport, editor));
        }
        if (viewport != editor) rect = rect.Intersection(new Rect2(viewport.Position, viewport.Size));
        return ToPixels(rect);
    }

    private static Rect2 FrameRect(Control control, Window viewport, Window editor)
    {
        Transform2D transform = viewport.GetFinalTransform() * control.GetGlobalTransformWithCanvas();
        Rect2 rect = transform * new Rect2(Vector2.Zero, control.Size);
        return viewport == editor ? rect : new Rect2(rect.Position + (Vector2)viewport.Position, rect.Size);
    }

    private static PixelRect ToPixels(Rect2 rect)
    {
        if (!rect.HasArea()) return null;
        Vector2 pos = rect.Position.Floor(), end = rect.End.Ceil();
        return new PixelRect((int)pos.X, (int)pos.Y, (int)(end.X - pos.X), (int)(end.Y - pos.Y));
    }

    private static object MeasureLayout(Container container, ControlRef reference, string key)
    {
        var margins = new Dictionary<string, float>();
        if (container is MarginContainer)
        {
            foreach (string side in new[] { "left", "top", "right", "bottom" })
                margins[side] = container.GetThemeConstant("margin_" + side);
        }
        else if (container is PanelContainer)
        {
            StyleBox panel = container.GetThemeStylebox("panel");
            margins["left"] = panel.GetMargin(Side.Left);
            margins["top"] = panel.GetMargin(Side.Top);
            margins["right"] = panel.GetMargin(Side.Right);
            margins["bottom"] = panel.GetMargin(Side.Bottom);
        }
        return new
        {
            reference.region, reference.path, key, type = container.GetType().Name,
            separation = container.HasThemeConstant("separation") ? (int?)container.GetThemeConstant("separation") : null,
            margins, alignment = container is BoxContainer box ? box.Alignment.ToString() : null,
            size_flags = new { horizontal = container.SizeFlagsHorizontal.ToString(), vertical = container.SizeFlagsVertical.ToString() },
            custom_minimum_size = new[] { container.CustomMinimumSize.X, container.CustomMinimumSize.Y },
        };
    }

    private readonly Dictionary<(Theme Theme, string Type, Theme.DataType Kind), string[]> _themeNames = new();

    private IEnumerable<string> ThemeNames(Control control, Theme.DataType kind, string overrides)
    {
        var names = new HashSet<string>();
        foreach (var property in control.GetPropertyList())
        {
            string name = property["name"].AsString();
            if (name.StartsWith(overrides, StringComparison.Ordinal))
                names.Add(name[overrides.Length..]);
        }
        var themes = new HashSet<Theme> { EditorInterface.Singleton.GetEditorTheme(), ThemeDB.GetDefaultTheme() };
        for (Node node = control; node != null; node = node.GetParent())
        {
            if (node is Control { Theme: { } theme }) themes.Add(theme);
            else if (node is Window { Theme: { } windowTheme }) themes.Add(windowTheme);
        }
        foreach (Theme theme in themes)
        {
            if (theme == null) continue;
            foreach (string type in ThemeTypes(control, theme))
            {
                var key = (theme, type, kind);
                if (!_themeNames.TryGetValue(key, out string[] items))
                    _themeNames[key] = items = theme.GetThemeItemList(kind, type);
                names.UnionWith(items);
            }
        }
        return names.OrderBy(name => name, StringComparer.Ordinal);
    }

    private static IEnumerable<string> ThemeTypes(Control control, Theme theme)
    {
        for (string type = control.ThemeTypeVariation; !string.IsNullOrEmpty(type); type = theme.GetTypeVariationBase(type))
            yield return type;
        for (StringName type = control.GetClass(); !type.IsEmpty; type = ClassDB.GetParentClass(type))
            yield return type;
    }

    private void MeasureTheme(Control control, ControlRef reference,
        Dictionary<(string Hex, string Role), HashSet<ControlRef>> colours,
        Dictionary<(string Family, int Size), HashSet<ControlRef>> fonts)
    {
        void Colour(Color value, string role) => AddUse(colours, ("#" + value.ToHtml(), Clean(role)), reference);
        foreach (string key in ThemeNames(control, Theme.DataType.Color, "theme_override_colors/"))
        {
            if (control.HasThemeColor(key)) Colour(control.GetThemeColor(key), key);
        }
        foreach (string key in ThemeNames(control, Theme.DataType.Stylebox, "theme_override_styles/"))
        {
            if (!control.HasThemeStylebox(key) || control.GetThemeStylebox(key) is not StyleBoxFlat flat) continue;
            if (flat.DrawCenter) Colour(flat.BgColor, key + ".bg");
            if (flat.BorderWidthBottom > 0 || flat.BorderWidthTop > 0 || flat.BorderWidthLeft > 0 || flat.BorderWidthRight > 0)
                Colour(flat.BorderColor, key + ".border");
        }
        if (control is ColorRect swatch) Colour(swatch.Color, "color");

        foreach (string key in ThemeNames(control, Theme.DataType.Font, "theme_override_fonts/"))
        {
            if (!control.HasThemeFont(key)) continue;
            Font font = control.GetThemeFont(key);
            if (font == null) continue;
            string family = string.IsNullOrWhiteSpace(font.ResourceName) ? font.GetFontName() : font.ResourceName;
            string sizeKey = key == "font" ? "font_size" : key + "_size";
            int size = control.HasThemeFontSize(sizeKey) ? control.GetThemeFontSize(sizeKey) : control.GetThemeDefaultFontSize();
            AddUse(fonts, (Clean(family), size), reference);
        }
    }

    private static void AddUse<TKey>(Dictionary<TKey, HashSet<ControlRef>> items, TKey key, ControlRef reference)
    {
        if (!items.TryGetValue(key, out HashSet<ControlRef> uses)) items[key] = uses = new();
        uses.Add(reference);
    }
}
#endif
