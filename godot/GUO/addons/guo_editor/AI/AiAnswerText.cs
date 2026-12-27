#if TOOLS
namespace GUO.Editor;

using System;
using System.Collections.Generic;
using Godot;

/// <summary>
/// An answer's text: prose in labels, code in blocks with a Copy button. While it streams only the
/// blocks that changed are drawn again, so a selection in an earlier block survives.
/// </summary>
[Tool]
public partial class AiAnswerText : VBoxContainer
{
    private readonly List<AiMarkdown.Block> _shown = new();

    public AiAnswerText()
    {
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
    }

    internal void SetMarkdown(string text)
    {
        AddThemeConstantOverride("separation", AiUi.Px(8));
        List<AiMarkdown.Block> blocks = AiMarkdown.Parse(text);
        for (int i = 0; i < blocks.Count; i++)
        {
            if (i < _shown.Count && _shown[i] == blocks[i]) continue;
            if (i < _shown.Count && _shown[i].Code == blocks[i].Code && _shown[i].Language == blocks[i].Language)
            {
                Label(i).Text = Markup(blocks[i]);
                GetChild(i).SetMeta("source", blocks[i].Text);
                _shown[i] = blocks[i];
                continue;
            }

            while (_shown.Count > i) DropLast();
            AddChild(blocks[i].Code ? CodeBlock(blocks[i]) : ProseLabel(Markup(blocks[i])));
            _shown.Add(blocks[i]);
        }

        while (_shown.Count > blocks.Count) DropLast();
    }

    private void DropLast()
    {
        Node last = GetChild(_shown.Count - 1);
        RemoveChild(last);
        last.QueueFree();
        _shown.RemoveAt(_shown.Count - 1);
    }

    private RichTextLabel Label(int i) => GetChild(i) as RichTextLabel ?? GetChild(i).GetNode<RichTextLabel>("%Code");

    private static string Markup(AiMarkdown.Block b) => b.Code ? AiMarkdown.Highlight(b.Text, b.Language) : b.Text;

    /// <summary>Text that wraps, can be selected and copied, and opens web links after showing where they go.</summary>
    internal static RichTextLabel ProseLabel(string bbcode)
    {
        var label = new RichTextLabel
        {
            BbcodeEnabled = true, FitContent = true, ScrollActive = false, SelectionEnabled = true, ContextMenuEnabled = true,
            FocusMode = FocusModeEnum.Click, SizeFlagsHorizontal = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(AiUi.Px(40), 0),
            AutowrapMode = TextServer.AutowrapMode.WordSmart, Text = bbcode,
        };
        label.AddThemeConstantOverride("line_separation", AiUi.Px(3));
        label.AddThemeConstantOverride("text_highlight_h_padding", AiUi.Px(1));
        label.AddThemeFontOverride("mono_font", AiUi.Code);
        label.AddThemeFontSizeOverride("mono_font_size", AiUi.SmallSize);
        label.AddThemeStyleboxOverride("normal", new StyleBoxEmpty());
        label.AddThemeStyleboxOverride("focus", new StyleBoxEmpty());
        label.AddThemeColorOverride("default_color", AiUi.Text);
        label.MetaClicked += meta =>
        {
            if (AiMarkdown.SafeLink(meta.AsString())) OS.ShellOpen(meta.AsString());
        };
        label.MetaHoverStarted += meta => label.TooltipText = meta.AsString();
        label.MetaHoverEnded += _ => label.TooltipText = "";
        return label;
    }

    private static Control CodeBlock(AiMarkdown.Block b)
    {
        var panel = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        panel.AddThemeStyleboxOverride("panel", AiUi.Box(AiUi.Sunk(0.3f), 6, 0, 0, AiUi.Raised(0.1f)));
        panel.SetMeta("source", b.Text);
        VBoxContainer column = AiUi.Column(0);
        panel.AddChild(column);
        MarginContainer head = AiUi.Margin(10, 3);
        column.AddChild(head);
        HBoxContainer row = AiUi.Row(4);
        head.AddChild(row);
        Label language = AiUi.Words(b.Language.Length > 0 ? b.Language : "text", muted: true, small: true);
        language.AutowrapMode = TextServer.AutowrapMode.Off;
        language.ClipText = true;
        row.AddChild(language);
        row.AddChild(CopyButton("Copy this code", () => panel.GetMeta("source").AsString()));
        var copy = row.GetChild<Button>(1);
        copy.Text = "Copy";
        copy.IconAlignment = HorizontalAlignment.Left;

        // The wheel scrolls the conversation, not the code: the bar moves the code sideways.
        var scroll = new ScrollContainer { VerticalScrollMode = ScrollContainer.ScrollMode.Disabled, MouseFilter = MouseFilterEnum.Ignore, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        column.AddChild(scroll);
        MarginContainer pad = AiUi.Margin(10, 0);
        pad.AddThemeConstantOverride("margin_bottom", AiUi.Px(10));
        pad.MouseFilter = MouseFilterEnum.Pass;
        scroll.AddChild(pad);
        RichTextLabel code = ProseLabel(Markup(b));
        code.Name = "Code";
        code.AutowrapMode = TextServer.AutowrapMode.Off;
        code.AddThemeFontOverride("normal_font", AiUi.Code);
        code.AddThemeFontSizeOverride("normal_font_size", AiUi.SmallSize);
        code.AddThemeConstantOverride("line_separation", AiUi.Px(2));
        pad.AddChild(code);
        code.Owner = panel;
        code.UniqueNameInOwner = true;
        return panel;
    }

    /// <summary>Copies text and says so on the button for a moment.</summary>
    internal static Button CopyButton(string says, Func<string> text)
    {
        Button b = null;
        b = AiUi.IconButton("ActionCopy", says, () =>
        {
            DisplayServer.ClipboardSet(text());
            Texture2D icon = b.Icon;
            b.Icon = AiUi.Icon("ImportCheck") ?? icon;
            b.TooltipText = "Copied";
            b.GetTree().CreateTimer(1.4).Timeout += () =>
            {
                if (!IsInstanceValid(b)) return;
                b.Icon = icon;
                b.TooltipText = says;
            };
        });
        b.AddThemeFontSizeOverride("font_size", AiUi.SmallSize);
        b.AddThemeColorOverride("font_color", AiUi.Muted);
        return b;
    }
}
#endif
