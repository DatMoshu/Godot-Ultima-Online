#if TOOLS
namespace GUO.Editor;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Godot;

/// <summary>
/// One turn on screen. A question sits in a filled box set in from the left; an answer is plain text at
/// full width, its thinking and tool calls folded to one line each, and an error is a card with Retry.
/// </summary>
[Tool]
public partial class AiTurnView : MarginContainer
{
    private ChatTurn _turn;
    private VBoxContainer _column;
    private readonly List<Control> _parts = new();
    private Label _waiting;
    private Control _tail;

    /// <summary>Runs the question again; only the newest answer has it.</summary>
    internal Action Retry { get; private set; }

    /// <summary>A second way out of an error ("Open settings"), or null.</summary>
    internal (string Label, Action Run)? Fix { get; set; }

    internal ChatTurn Turn => _turn;

    public AiTurnView()
    {
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
    }

    internal static AiTurnView For(ChatTurn turn, bool streaming = false)
    {
        var view = new AiTurnView { _turn = turn };
        if (turn.Role == "user") view.BuildQuestion();
        else view.BuildAnswer(streaming);
        return view;
    }

    private void BuildQuestion()
    {
        AiUi.SetMargin(this, 0, 0);
        AddThemeConstantOverride("margin_left", AiUi.Px(28));
        var box = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        box.AddThemeStyleboxOverride("panel", AiUi.Box(AiUi.Raised(0.09f), 8, 11, 8));
        AddChild(box);
        _column = AiUi.Column(6);
        box.AddChild(_column);
        if (_turn.Context.Count > 0)
        {
            HFlowContainer chips = AiUi.Flow(4);
            foreach (ChatContext c in _turn.Context) chips.AddChild(AiComposer.Chip(c, null));
            _column.AddChild(chips);
        }

        _column.AddChild(AiAnswerText.ProseLabel(AiHub.Esc(_turn.Text)));
        if (_turn.Note != null) _column.AddChild(AiUi.Words(_turn.Note, muted: true, small: true));
    }

    private void BuildAnswer(bool streaming)
    {
        AiUi.SetMargin(this, 0, 0);
        _column = AiUi.Column(8);
        AddChild(_column);
        Refresh(streaming);
    }

    /// <summary>Gives the finished answer its Retry, or takes it away once another question follows.</summary>
    internal void SetRetry(Action retry)
    {
        Retry = retry;
        if (_turn.Role != "user" && _tail != null) Finish();
    }

    /// <summary>Draws what arrived since the last call.</summary>
    internal void Refresh(bool streaming)
    {
        for (int i = 0; i < _turn.Parts.Count; i++)
        {
            ChatPart part = _turn.Parts[i];
            bool live = streaming && i == _turn.Parts.Count - 1;
            if (i >= _parts.Count)
            {
                Control made = part.Kind == "text" ? new AiAnswerText() : Step(part);
                _column.AddChild(made);
                _column.MoveChild(made, i);
                _parts.Add(made);
            }

            if (_parts[i] is AiAnswerText text) text.SetMarkdown(part.Text.ToString());
            else UpdateStep((VBoxContainer)_parts[i], part, live);
        }

        if (streaming) return;
        Waiting(null);
        Finish();
    }

    /// <summary>The quiet line shown until the first words come, or null to take it away.</summary>
    internal void Waiting(string text)
    {
        if (text == null)
        {
            _waiting?.QueueFree();
            _waiting = null;
            return;
        }

        if (_waiting == null)
        {
            _waiting = AiUi.Words("", muted: true);
            _column.AddChild(_waiting);
        }

        _waiting.Text = text;
    }

    // --- thinking and tool calls -------------------------------------------------------------------

    private static VBoxContainer Step(ChatPart part)
    {
        VBoxContainer box = AiUi.Column(4);
        var head = new Button { Name = "Head", Flat = true, Alignment = HorizontalAlignment.Left, ToggleMode = true, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        AiUi.Clip(head);
        head.AddThemeColorOverride("font_color", AiUi.Muted);
        head.AddThemeFontSizeOverride("font_size", AiUi.SmallSize);
        foreach (string look in new[] { "normal", "hover", "pressed", "hover_pressed" })
            head.AddThemeStyleboxOverride(look, AiUi.Box(look is "normal" or "pressed" ? Colors.Transparent : AiUi.Raised(0.07f), 4, 0, 1));
        box.AddChild(head);
        var body = new PanelContainer { Name = "Body", Visible = false };
        body.AddThemeStyleboxOverride("panel", AiUi.Box(AiUi.Sunk(0.16f), 6, 10, 7));
        RichTextLabel text = AiAnswerText.ProseLabel("");
        text.Name = "Text";
        text.AddThemeColorOverride("default_color", AiUi.Muted);
        text.AddThemeFontSizeOverride("normal_font_size", AiUi.SmallSize);
        if (part.Tool != null) text.AddThemeFontOverride("normal_font", AiUi.Code);
        body.AddChild(text);
        box.AddChild(body);
        head.Toggled += open =>
        {
            body.Visible = open;
            head.Icon = AiUi.Icon(open ? "GuiTreeArrowDown" : "GuiTreeArrowRight");
        };
        head.Icon = AiUi.Icon("GuiTreeArrowRight");
        return box;
    }

    private static void UpdateStep(VBoxContainer box, ChatPart part, bool live)
    {
        var head = box.GetNode<Button>("Head");
        var text = box.GetNode<RichTextLabel>("Body/Text");
        if (part.Tool is not { } tool)
        {
            head.Text = live ? "Thinking" : part.Seconds >= 1 ? $"Thought for {Duration(part.Seconds)}" : "Thought";
            text.Text = AiHub.Esc(part.Text.ToString().Trim());
            return;
        }

        string summary = Summary(tool.Args);
        string state = tool.State switch { "running" => ", running", "failed" => ", failed", _ => "" };
        head.Text = (summary.Length > 0 ? $"{tool.Name}: {summary}" : tool.Name) + state;
        head.TooltipText = head.Text;
        head.AddThemeColorOverride("font_color", tool.State == "failed" ? AiUi.Warning : AiUi.Muted);
        var detail = new StringBuilder();
        if (tool.Args is { Length: > 2 }) detail.Append(Pretty(tool.Args)).Append("\n\n");
        detail.Append(string.IsNullOrEmpty(tool.Result) ? tool.State == "running" ? "Waiting for the result." : "No text came back." : Pretty(tool.Result));
        text.Text = AiHub.Esc(detail.Length > 6000 ? detail.ToString(0, 6000) + "\n(cut)" : detail.ToString());
    }

    /// <summary>The values a call was made with, on one line: "backpack", "1496, 1628".</summary>
    internal static string Summary(string args)
    {
        try
        {
            if (JsonNode.Parse(string.IsNullOrEmpty(args) ? "{}" : args) is not JsonObject o) return "";
            string line = string.Join(", ", o.Select(kv => kv.Value is JsonValue v ? v.ToString() : kv.Key).Where(v => v.Length > 0)).Replace('\n', ' ');
            return line.Length > 60 ? line[..60] + "..." : line;
        }
        catch (JsonException)
        {
            return "";
        }
    }

    private static string Pretty(string text)
    {
        if (text.TrimStart() is not { Length: > 0 } t || t[0] is not ('{' or '[')) return text;
        try
        {
            return JsonNode.Parse(t).ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        }
        catch (JsonException)
        {
            return text;
        }
    }

    // --- the end of an answer ----------------------------------------------------------------------

    private void Finish()
    {
        _tail?.QueueFree();
        _tail = AiUi.Column(6);
        _column.AddChild(_tail);
        if (_turn.Error != null)
        {
            _tail.AddChild(ErrorCard());
            return;
        }

        HBoxContainer row = AiUi.Row(2);
        _tail.AddChild(row);
        string took = _turn.Seconds >= 1 ? $", {Duration(_turn.Seconds)}" : "";
        Label who = AiUi.Words(_turn.Stopped ? $"Stopped. {_turn.Model}" : _turn.Model + took, muted: true, small: true);
        who.AutowrapMode = TextServer.AutowrapMode.Off;
        who.ClipText = true;
        who.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        who.VerticalAlignment = VerticalAlignment.Center;
        who.SizeFlagsVertical = SizeFlags.Fill;
        row.AddChild(who);
        if (_turn.AnswerText.Length > 0) row.AddChild(AiAnswerText.CopyButton("Copy answer", () => _turn.AnswerText));
        if (Retry != null) row.AddChild(AiUi.IconButton("Reload", "Try again", () => Retry?.Invoke()));
    }

    private Control ErrorCard()
    {
        var card = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        StyleBoxFlat box = AiUi.Box(AiUi.Base.Lerp(AiUi.Error, 0.13f), 6, 11, 9);
        box.BorderColor = AiUi.Error;
        box.BorderWidthLeft = AiUi.Px(3);
        card.AddThemeStyleboxOverride("panel", box);
        VBoxContainer column = AiUi.Column(8);
        card.AddChild(column);
        column.AddChild(AiAnswerText.ProseLabel(AiHub.Esc(_turn.Error)));
        if (Retry == null) return card;
        HFlowContainer actions = AiUi.Flow(6);
        column.AddChild(actions);
        actions.AddChild(AiUi.TextButton("Retry", () => Retry?.Invoke()));
        if (Fix is { } fix) actions.AddChild(AiUi.TextButton(fix.Label, fix.Run));
        return card;
    }

    internal static string Duration(double seconds) => seconds < 60 ? $"{seconds:0} s" : $"{(int)(seconds / 60)} min {seconds % 60:0} s";
}
#endif
