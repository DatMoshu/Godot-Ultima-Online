#if TOOLS
// SPDX-License-Identifier: BSD-2-Clause
namespace GUO.Editor;

using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using GUO.Workspace;

/// <summary>What the Admin tab shows until a server lets it in: what is missing, and the one button that does the next step.</summary>
[Tool]
internal sealed partial class AdminStart : CenterContainer
{
    private readonly AdminView _admin;
    private readonly Label _head, _text;
    private readonly VBoxContainer _choices;
    private readonly Button _go;
    private Action _next;
    private string _shown;

    /// <summary>Where the tab puts its address, port and Connect: for a server that is not in the run bar's list.</summary>
    public HBoxContainer AddressRow { get; } = new();

    public AdminStart() { }

    public AdminStart(AdminView admin)
    {
        _admin = admin;
        SizeFlagsVertical = SizeFlags.ExpandFill;
        float scale = EditorInterface.Singleton.GetEditorScale();
        var col = new VBoxContainer { CustomMinimumSize = new Vector2(520 * scale, 0) };
        col.AddThemeConstantOverride("separation", (int)(12 * scale));
        AddChild(col);
        _head = new Label { ThemeTypeVariation = "HeaderLarge", AutowrapMode = TextServer.AutowrapMode.WordSmart };
        col.AddChild(_head);
        _text = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        col.AddChild(_text);
        _go = new Button { CustomMinimumSize = new Vector2(0, 40 * scale), SizeFlagsHorizontal = SizeFlags.ShrinkBegin };
        _go.Pressed += () => _next?.Invoke();
        col.AddChild(_go);
        _choices = new VBoxContainer();
        col.AddChild(_choices);
        var other = new FoldableContainer { Title = "Connect to another address", Folded = true };
        other.AddChild(AddressRow);
        col.AddChild(other);
    }

    /// <summary>Says what the picked server needs now.</summary>
    public void Refresh()
    {
        if (_head == null || !Visible) return;
        RunBar run = _admin.Run;
        ServerProfile s = run?.SelectedServer;
        string where = s == null ? "" : $"{s.Name} ({s.Host}:{s.Port})";
        bool ready = s != null && !RunBar.FilesGone(s) && ShardSecrets.HasBridge(s.ServerDirectory);
        if (_admin.Connected) Say("This server did not let the editor in", _admin.AdminProblem ?? "Checking your access...");
        else if (ready && run.SelectedManaged) Say($"{s.Name} is starting", "It loads its world first, usually in under a minute. This page opens by itself when it is ready.");
        else if (ready && run.SelectedAnswers) Say($"{s.Name} is running", (_admin.AdminProblem ?? "Connecting...") + " It was started outside the editor, so Restart will be off.", "Connect", () => _admin.Connect());
        else if (ready) Say($"Start {s.Name}", $"{where} is ready but not running. Start it here, or with the play button at the top right.", "Start server", () => run.StartServerNow());
        else
        {
            var able = (run?.Servers ?? new List<ServerProfile>()).Where(o => !RunBar.FilesGone(o) && ShardSecrets.HasBridge(o.ServerDirectory)).ToList();
            string why = s == null ? "No server is picked."
                : RunBar.FilesGone(s) ? $"The program of {where} is not on this computer any more."
                : $"{where} has no admin connection, so this tab cannot run it. You can still play on it.";
            Say("Pick a server you can run from here", why + (able.Count > 0 ? "" : " Make a private one with tools/editor_shard: its setup command, then its bridge command."), null, null, able);
        }
    }

    private void Say(string head, string text, string button = null, Action next = null, List<ServerProfile> able = null)
    {
        string key = $"{head}|{text}|{button}|{string.Join(",", able?.Select(s => s.Id) ?? Array.Empty<string>())}";
        if (key == _shown) return;
        (_shown, _head.Text, _text.Text, _next) = (key, head, text, next);
        _go.Visible = button != null;
        _go.Text = button ?? "";
        foreach (Node n in _choices.GetChildren()) { _choices.RemoveChild(n); n.QueueFree(); }
        foreach (ServerProfile s in able ?? new List<ServerProfile>())
        {
            string id = s.Id;
            var pick = new Button { Text = $"Use {s.Name} ({s.Host}:{s.Port})", SizeFlagsHorizontal = SizeFlags.ShrinkBegin };
            pick.Pressed += () => _admin.Run.SelectServer(id);
            _choices.AddChild(pick);
        }
    }
}
#endif
