#if TOOLS
namespace GUO.Editor;

using System;
using System.Linq;
using Godot;

/// <summary>What the gear opens: the pages behind the chat, and the two choices about how models answer.</summary>
[Tool]
public partial class AiSettingsPage : ScrollContainer
{
    private AiHub _hub;
    private AiChatTab _chat;
    private Action<string> _open;
    private VBoxContainer _column;

    public AiSettingsPage()
    {
        Name = "Settings";
    }

    internal AiSettingsPage(AiHub hub, AiChatTab chat, Action<string> open) : this()
    {
        _hub = hub;
        _chat = chat;
        _open = open;
    }

    public override void _Ready()
    {
        if (_column != null || _hub == null) return;
        HorizontalScrollMode = ScrollMode.Disabled;
        MarginContainer pad = AiUi.Margin(12, 8);
        AddChild(pad);
        _column = AiUi.Column(3);
        pad.AddChild(_column);
        VisibilityChanged += () =>
        {
            if (IsVisibleInTree()) Draw();
        };
        Draw();
    }

    private void Draw()
    {
        AiUi.Clear(_column);
        int running = _hub.Sessions.Count(s => s.Ready), services = _hub.Services?.List().Count ?? 0;
        _column.AddChild(AiUi.Card("Set up an assistant", "Connect the Claude, ChatGPT, Google or OpenCode plan you have", AiUi.Picture("Add"), () => _open("Setup")));
        _column.AddChild(AiUi.Card("Models and services", services == 0 ? "Your own servers and API keys" : $"{services} saved: servers and API keys", AiUi.Picture("Key"), () => _open("Services")));
        _column.AddChild(AiUi.Card("Agents", running == 0 ? "Start and stop agents, read their logs" : $"{running} running: stop them, read their logs", AiUi.Picture("Script"), () => _open("Agents")));
        _column.AddChild(AiUi.Card("Requests", "Post work to agent sessions running outside the editor", AiUi.Picture("Send"), () => _open("Queue")));
        _column.AddChild(new HSeparator());
        _column.AddChild(Choice("Let models use the editor", "They can search assets, read the map and open tabs. Every change still asks you first. It makes each question several thousand tokens longer, so a local model needs a large context.", _chat.ToolsEnabled, on => _chat.ToolsEnabled = on));
        _column.AddChild(Choice("Let local models think first", "Ollama reasoning models answer more carefully, and more slowly.", _chat.Think, on => _chat.Think = on));
    }

    private Control Choice(string title, string detail, bool on, Action<bool> set)
    {
        MarginContainer pad = AiUi.Margin(10, 5);
        VBoxContainer box = AiUi.Column(1);
        pad.AddChild(box);
        var check = new CheckBox { Text = title, ButtonPressed = on, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        AiUi.Clip(check);
        check.Toggled += now =>
        {
            set(now);
            _chat.Remember();
        };
        box.AddChild(check);
        box.AddChild(AiUi.Words(detail, muted: true, small: true));
        return pad;
    }
}
#endif
