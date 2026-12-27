#if TOOLS
namespace GUO.Editor;

using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

/// <summary>The AI panel's history: the chats kept on this computer, newest first, and the way to the sessions other tools left here.</summary>
[Tool]
public partial class AiHistoryPage : ScrollContainer
{
    private AiHub _hub;
    private AiChatTab _chat;
    private Action<string> _open;
    private LineEdit _search;
    private VBoxContainer _list;
    private List<AiChatStore.Entry> _entries = new();
    private bool _built;

    public AiHistoryPage()
    {
        Name = "History";
    }

    internal AiHistoryPage(AiHub hub, AiChatTab chat, Action<string> open) : this()
    {
        _hub = hub;
        _chat = chat;
        _open = open;
    }

    /// <summary>The rows on screen, by title.</summary>
    internal string ListText => _list == null ? "" : string.Join("\n", GodotUi.All<Label>(_list).Select(l => l.Text));

    public override void _Ready()
    {
        if (_built || _hub == null) return;
        _built = true;
        HorizontalScrollMode = ScrollMode.Disabled;
        MarginContainer pad = AiUi.Margin(12, 8);
        AddChild(pad);
        VBoxContainer column = AiUi.Column(6);
        pad.AddChild(column);
        _search = new LineEdit { PlaceholderText = "Search chats", ClearButtonEnabled = true, RightIcon = AiUi.Icon("Search"), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _search.TextChanged += _ => Draw();
        column.AddChild(_search);
        _list = AiUi.Column(2);
        column.AddChild(_list);
        column.AddChild(new HSeparator());
        column.AddChild(AiUi.Card("Sessions on this computer", "Claude Code, Codex and Cursor sessions, read only", AiUi.Picture("Script"), () => _open("Sessions")));
        VisibilityChanged += () =>
        {
            if (IsVisibleInTree()) Reload();
        };
    }

    /// <summary>Reads the stored chats again.</summary>
    internal void Reload()
    {
        _entries = _hub.Chats?.List() ?? new List<AiChatStore.Entry>();
        Draw();
    }

    private void Draw()
    {
        AiUi.Clear(_list);
        string want = _search.Text.Trim();
        var shown = _entries.Where(e => want.Length == 0 || e.Title.Contains(want, StringComparison.OrdinalIgnoreCase)).ToList();
        _search.Visible = _entries.Count > 0;
        if (shown.Count == 0) _list.AddChild(AiUi.Words(_entries.Count == 0 ? "No chats yet. They are kept here, on this computer, once you ask something." : "No chat has that in its title.", muted: true));
        string group = null;
        foreach (AiChatStore.Entry e in shown)
        {
            DateTime at = e.Updated.ToLocalTime();
            int days = (DateTime.Now.Date - at.Date).Days;
            string when = days <= 0 ? "Today" : days == 1 ? "Yesterday" : days < 7 ? "This week" : "Earlier";
            if (when != group) _list.AddChild(AiUi.Words(group = when, muted: true, small: true));
            HBoxContainer row = AiUi.Row(2);
            string id = e.Id;
            Button open = AiUi.Card(e.Title.Length > 0 ? e.Title : "Untitled chat", days <= 1 ? at.ToString("HH:mm") : at.ToString("d MMM yyyy"), null, () =>
            {
                if (_chat.OpenChat(id)) _open("Chat");
                else Reload();
            });
            row.AddChild(open);
            Button remove = AiUi.IconButton("Remove", "Delete this chat", () => AskDelete(row, e));
            remove.SizeFlagsVertical = SizeFlags.ShrinkCenter;
            row.AddChild(remove);
            _list.AddChild(row);
        }
    }

    // Asked in the row itself: a chat is one file and there is no undo.
    private void AskDelete(HBoxContainer row, AiChatStore.Entry e)
    {
        AiUi.Clear(row);
        row.AddChild(AiUi.Words("Delete this chat for good?"));
        Button yes = AiUi.TextButton("Delete", () =>
        {
            _hub.Chats.Delete(e.Id);
            if (_chat.Conversation.Id == e.Id) _chat.NewChat();
            Reload();
        });
        row.AddChild(yes);
        row.AddChild(AiUi.TextButton("Keep", Draw));
        yes.GrabFocus();
    }
}
#endif
