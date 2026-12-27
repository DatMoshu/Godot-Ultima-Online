#if TOOLS
namespace GUO.Editor;

using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using Godot;

/// <summary>
/// The Markdown models write, turned into BBCode for a <see cref="RichTextLabel"/>. Everything from the
/// model is escaped first, so its text can never act as BBCode; only http(s) links become links.
/// </summary>
internal static class AiMarkdown
{
    /// <summary>Prose (BBCode), or a code block with its language.</summary>
    internal readonly record struct Block(bool Code, string Text, string Language);

    private static readonly Regex Rule = new(@"^\s*([-*_])(\s*\1){2,}\s*$");
    private static readonly Regex Item = new(@"^(\s*)([-*+]|\d{1,3}[.)])\s+(.*)$");
    private static readonly Regex Head = new(@"^(#{1,6})\s+(.*?)\s*#*\s*$");
    private static readonly Regex Fence = new(@"^(\s*)(`{3,}|~{3,})\s*([\w+#.-]*)");
    private static readonly Regex TableRule = new(@"^\s*\|?\s*:?-{2,}:?\s*(\|\s*:?-{2,}:?\s*)*\|?\s*$");

    /// <summary>Splits an answer into prose and code. An unclosed fence (still streaming) is a code block already.</summary>
    internal static List<Block> Parse(string text)
    {
        var blocks = new List<Block>();
        var prose = new List<string>();
        string[] lines = (text ?? "").Replace("\r\n", "\n").Split('\n');
        void Flush()
        {
            string bb = Prose(prose);
            prose.Clear();
            if (bb.Length > 0) blocks.Add(new Block(false, bb, ""));
        }

        for (int i = 0; i < lines.Length; i++)
        {
            Match open = Fence.Match(lines[i]);
            if (!open.Success)
            {
                prose.Add(lines[i]);
                continue;
            }

            Flush();
            string mark = open.Groups[2].Value;
            int indent = open.Groups[1].Length;
            var code = new List<string>();
            for (i++; i < lines.Length; i++)
            {
                string t = lines[i].Trim();
                if (t.Length >= mark.Length && t.Trim(mark[0]).Length == 0) break;
                int drop = 0;
                while (drop < indent && drop < lines[i].Length && lines[i][drop] == ' ') drop++;
                code.Add(lines[i][drop..]);
            }

            blocks.Add(new Block(true, string.Join("\n", code), open.Groups[3].Value));
        }

        Flush();
        return blocks;
    }

    private static string Prose(List<string> lines)
    {
        var parts = new List<string>();
        var para = new List<string>();
        void Flush()
        {
            if (para.Count > 0) parts.Add(Inline(string.Join("\n", para)));
            para.Clear();
        }

        for (int i = 0; i < lines.Count; i++)
        {
            string line = lines[i];
            if (line.Trim().Length == 0)
            {
                Flush();
            }
            else if (Head.Match(line) is { Success: true } h)
            {
                Flush();
                int size = AiUi.FontSize + AiUi.Px(h.Groups[1].Length switch { 1 => 5, 2 => 3, _ => 1 });
                parts.Add($"[font_size={size}][b]{Inline(h.Groups[2].Value)}[/b][/font_size]");
            }
            else if (Rule.IsMatch(line))
            {
                Flush();
                parts.Add($"[color=#{AiUi.Raised(0.25f).ToHtml(false)}]\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500[/color]");
            }
            else if (line.TrimStart().StartsWith('>'))
            {
                Flush();
                var quote = new List<string>();
                for (; i < lines.Count && lines[i].TrimStart().StartsWith('>'); i++) quote.Add(lines[i].TrimStart()[1..].TrimStart());
                i--;
                parts.Add($"[indent][color=#{AiUi.Muted.ToHtml()}]{Inline(string.Join("\n", quote))}[/color][/indent]");
            }
            else if (line.Contains('|') && i + 1 < lines.Count && lines[i + 1].Contains('-') && TableRule.IsMatch(lines[i + 1]))
            {
                Flush();
                var rows = new List<string[]> { Cells(line) };
                for (i += 2; i < lines.Count && lines[i].Contains('|'); i++) rows.Add(Cells(lines[i]));
                i--;
                parts.Add(Table(rows));
            }
            else if (Item.IsMatch(line))
            {
                Flush();
                var items = new List<(int Indent, string Mark, string Text)>();
                for (; i < lines.Count; i++)
                {
                    if (Item.Match(lines[i]) is { Success: true } m) items.Add((m.Groups[1].Length, m.Groups[2].Value, m.Groups[3].Value));
                    else if (lines[i].Trim().Length > 0 && lines[i].StartsWith(' ')) items[^1] = items[^1] with { Text = items[^1].Text + " " + lines[i].Trim() };
                    else if (lines[i].Trim().Length == 0 && i + 1 < lines.Count && Item.IsMatch(lines[i + 1])) continue;
                    else break;
                }

                i--;
                parts.Add(List(items));
            }
            else
            {
                para.Add(line.TrimEnd());
            }
        }

        Flush();
        // A short empty line between paragraphs: a full one pulls a chat apart.
        return string.Join($"\n[font_size={AiUi.Px(6)}] [/font_size]\n", parts);
    }

    // The label's own [ol] always counts from 1 and starts again after a code block, so numbers are written out.
    private static string List(List<(int Indent, string Mark, string Text)> items)
    {
        var sb = new StringBuilder();
        var levels = new List<int>();
        foreach (var (indent, mark, text) in items)
        {
            while (levels.Count > 0 && indent < levels[^1]) levels.RemoveAt(levels.Count - 1);
            if (levels.Count == 0 || indent > levels[^1] + 1) levels.Add(indent);
            if (sb.Length > 0) sb.Append('\n');
            string shown = char.IsDigit(mark[0]) ? mark : "\u2022";
            string body = text.StartsWith("[ ] ", StringComparison.Ordinal) ? "\u2610 " + Inline(text[4..])
                : text.StartsWith("[x] ", StringComparison.OrdinalIgnoreCase) ? "\u2611 " + Inline(text[4..]) : Inline(text);
            int depth = levels.Count - 1;
            for (int k = 0; k < depth; k++) sb.Append("[indent]");
            sb.Append($"[table=2][cell padding=0,1,{AiUi.Px(7)},1][color=#{AiUi.Muted.ToHtml()}]{shown}[/color][/cell][cell expand=1 padding=0,1,0,1]{body}[/cell][/table]");
            for (int k = 0; k < depth; k++) sb.Append("[/indent]");
        }

        return sb.ToString();
    }

    private static string[] Cells(string line)
    {
        string t = line.Trim();
        if (t.StartsWith('|')) t = t[1..];
        if (t.EndsWith('|')) t = t[..^1];
        string[] cells = t.Split('|');
        for (int i = 0; i < cells.Length; i++) cells[i] = cells[i].Trim();
        return cells;
    }

    private static string Table(List<string[]> rows)
    {
        int columns = rows[0].Length;
        string line = AiUi.Raised(0.22f).ToHtml(false);
        var sb = new StringBuilder($"[table={columns}]");
        for (int r = 0; r < rows.Count; r++)
        {
            for (int c = 0; c < columns; c++)
            {
                string cell = Inline(c < rows[r].Length ? rows[r][c] : "");
                sb.Append($"[cell expand=1 border=#{line} padding={AiUi.Px(6)},{AiUi.Px(3)},{AiUi.Px(6)},{AiUi.Px(3)}]{(r == 0 ? $"[b]{cell}[/b]" : cell)}[/cell]");
            }
        }

        return sb.Append("[/table]").ToString();
    }

    private static readonly Regex Token = new(@"(?<code>`+)(?<c>.+?)\k<code>|\[(?<label>[^\]\n]+)\]\((?<url>[^)\s]+)(?:\s+""[^""]*"")?\)|(?<bare>https?://[^\s<>\)\]""]+)");

    /// <summary>Bold, italics, strike, inline code and links. Code and addresses are set aside first so their marks stay as typed.</summary>
    internal static string Inline(string s)
    {
        var sb = new StringBuilder();
        int at = 0;
        foreach (Match m in Token.Matches(s))
        {
            sb.Append(Emphasis(AiHub.Esc(s[at..m.Index])));
            at = m.Index + m.Length;
            if (m.Groups["c"].Success)
            {
                sb.Append($"[bgcolor=#{AiUi.Sunk(0.28f).ToHtml(false)}][code]{AiHub.Esc(m.Groups["c"].Value.Trim())}[/code][/bgcolor]");
                continue;
            }

            string url = m.Groups["bare"].Success ? m.Groups["bare"].Value.TrimEnd('.', ',', ';', ':', '!', '?') : m.Groups["url"].Value;
            string label = m.Groups["bare"].Success ? AiHub.Esc(url) : Emphasis(AiHub.Esc(m.Groups["label"].Value));
            sb.Append(SafeLink(url) ? $"[url=\"{url}\"][color=#{AiUi.Accent.ToHtml(false)}]{label}[/color][/url]" : AiHub.Esc(m.Value));
            if (m.Groups["bare"].Success) sb.Append(AiHub.Esc(m.Value[url.Length..]));
        }

        return sb.Append(Emphasis(AiHub.Esc(s[at..]))).ToString();
    }

    /// <summary>Only a plain web address opens; anything that could close the tag or reach a file does not.</summary>
    internal static bool SafeLink(string url) => url.IndexOfAny(new[] { '[', ']', '"', '\\' }) < 0
        && Uri.TryCreate(url, UriKind.Absolute, out Uri u) && u.Scheme is "http" or "https" && u.UserInfo.Length == 0;

    private static string Emphasis(string s)
    {
        s = Regex.Replace(s, @"\*\*(?=\S)(.+?)(?<=\S)\*\*", "[b]$1[/b]", RegexOptions.Singleline);
        s = Regex.Replace(s, @"(?<!\w)__(?=\S)(.+?)(?<=\S)__(?!\w)", "[b]$1[/b]", RegexOptions.Singleline);
        s = Regex.Replace(s, @"(?<![\*\w])\*(?=[^\s\*])(.+?)(?<=[^\s\*])\*(?![\*\w])", "[i]$1[/i]");
        s = Regex.Replace(s, @"(?<![\w_])_(?=[^\s_])(.+?)(?<=[^\s_])_(?![\w_])", "[i]$1[/i]");
        return Regex.Replace(s, @"~~(?=\S)(.+?)(?<=\S)~~", "[s]$1[/s]");
    }

    private static readonly Regex Words = new(
        "(?<s>\"\"\"[\\s\\S]*?(?:\"\"\"|$)|\"(?:\\\\.|[^\"\\\\\\n])*\"?|'(?:\\\\.|[^'\\\\\\n])*'?)|(?<n>\\b(?:0x[0-9A-Fa-f]+|\\d+(?:\\.\\d+)?)\\b)|(?<w>\\b[A-Za-z_]\\w*\\b)");

    private const string Keywords = " abstract and as assert async await base bool break byte case catch class const continue def default del do double elif else enum "
        + "except export extends extern false finally float for foreach from func function get global if implements import in int interface internal is lambda let long match "
        + "namespace new nil None not null object onready or out override params pass private protected public readonly record ref return sbyte sealed self set short signal static "
        + "string struct super switch this throw true True False try typeof uint ulong union until ushort using var virtual void volatile when while with yield ";

    /// <summary>Light colouring in the script editor's own colours; enough to read a snippet, not a parser.</summary>
    internal static string Highlight(string code, string language)
    {
        string lang = (language ?? "").ToLowerInvariant();
        if (lang is "" or "text" or "txt" or "plain" or "console" or "output" or "markdown" or "md") return AiHub.Esc(code);
        EditorSettings settings = EditorInterface.Singleton.GetEditorSettings();
        string Colour(string name, Color fallback)
        {
            string path = "text_editor/theme/highlighting/" + name;
            return (settings.HasSetting(path) ? settings.GetSetting(path).AsColor() : fallback).ToHtml();
        }

        string text = Colour("string_color", new Color("ffeca1ff")), number = Colour("number_color", new Color("a1ffe0"));
        string word = Colour("keyword_color", new Color("ff7085")), comment = Colour("comment_color", new Color("cdcfd280"));
        bool hash = lang is "py" or "python" or "gd" or "gdscript" or "sh" or "bash" or "shell" or "yaml" or "yml" or "toml" or "ini" or "cfg" or "powershell" or "ps1";
        string marker = hash ? "#" : lang is "sql" or "lua" ? "--" : lang is "json" or "xml" or "html" ? null : "//";
        var sb = new StringBuilder();
        string[] lines = code.Split('\n');
        for (int row = 0; row < lines.Length; row++)
        {
            string line = lines[row];
            if (row > 0) sb.Append('\n');
            int cut = marker == null ? -1 : CommentAt(line, marker), at = 0;
            string body = cut >= 0 ? line[..cut] : line;
            foreach (Match m in Words.Matches(body))
            {
                sb.Append(AiHub.Esc(body[at..m.Index]));
                at = m.Index + m.Length;
                string colour = m.Groups["s"].Success ? text : m.Groups["n"].Success ? number : Keywords.Contains(" " + m.Value + " ", StringComparison.Ordinal) ? word : null;
                sb.Append(colour == null ? AiHub.Esc(m.Value) : $"[color=#{colour}]{AiHub.Esc(m.Value)}[/color]");
            }

            sb.Append(AiHub.Esc(body[at..]));
            if (cut >= 0) sb.Append($"[color=#{comment}]{AiHub.Esc(line[cut..])}[/color]");
        }

        return sb.ToString();
    }

    private static int CommentAt(string line, string marker)
    {
        char quote = '\0';
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (quote != '\0')
            {
                if (c == '\\') i++;
                else if (c == quote) quote = '\0';
            }
            else if (c is '"' or '\'')
            {
                quote = c;
            }
            else if (string.CompareOrdinal(line, i, marker, 0, marker.Length) == 0)
            {
                return i;
            }
        }

        return -1;
    }
}
#endif
