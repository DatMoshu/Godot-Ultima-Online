#if TOOLS
namespace GUO.Editor;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Godot;

/// <summary>
/// The AI panel (ADR-0028, docs/editor_plan.md): one conversation in its own dock column at the right,
/// with chats and other sessions behind the clock, and setup, services, agents and requests behind the
/// sliders. It owns every child process it starts and kills them in <see cref="Shutdown"/>, which the
/// plugin calls when the dock closes and before an assembly reload.
/// </summary>
/// <remarks>
/// World, Assets, Store, MapGen and Multis hide the side docks (distraction-free mode). The panel is a
/// tool for exactly those tabs, so while it is open it keeps its own dock column on screen there. World's
/// toolbar alone fills a small window; where the column does not fit, the panel lies over the view's right
/// edge as a drawer instead of pushing the editor out of the window.
/// </remarks>
[Tool]
public partial class AiDock : EditorDock
{
    private readonly AiHub _hub = new();
    private AiChatTab _chat;
    private AiAgentsTab _agents;
    private AiQueueTab _queue;
    private AiSessionsTab _sessions;
    private AiServicesTab _services;
    private AiSetupTab _setup;
    private AiHistoryPage _history;
    private AiSettingsPage _settings;
    private Label _title;
    private Button _back, _new, _clock, _sliders, _hide;
    private readonly List<Control> _pages = new();
    private readonly List<string> _trail = new();
    private string _page = "Chat";
    private VBoxContainer _root;
    private PanelContainer _drawer;
    private double _age;
    private bool _sized;
    private bool _wasDistractionFree;
    private ulong _nextLook;
    private ulong _drawnColours;
    private readonly Queue<(AgentSession Session, JsonNode Params, TaskCompletionSource<JsonNode> Result)> _asks = new();
    private AcceptDialog _dialog;
    private TaskCompletionSource<JsonNode> _dialogResult;
    private readonly Dictionary<ConfirmationDialog, TaskCompletionSource<bool>> _toolApprovals = new();
    private bool _ready;

    public AiChatTab Chat => _chat;
    public AiAgentsTab Agents => _agents;
    public AiQueueTab Queue => _queue;
    public AiSessionsTab Sessions => _sessions;
    public AiServicesTab Services => _services;
    internal AiSetupTab Setup => _setup;
    internal AiHistoryPage HistoryPage => _history;
    internal AiSettingsPage SettingsPage => _settings;
    internal AiHub Hub => _hub;

    /// <summary>The page on screen: "Chat", "History", "Settings", "Setup", "Agents", "Services", "Queue" or "Sessions".</summary>
    internal string Page => _page;

    /// <summary>The panel was shown or hidden, by the button, the shortcut or Godot's own dock menu.</summary>
    internal event Action ShownChanged;

    /// <summary>The permission dialog on screen, or null (the smoke answers it).</summary>
    public AcceptDialog PermissionDialog => _dialog;

    public AiDock()
    {
        Name = "UOAI";
        Title = "AI";
        // A new key: a layout saved while this was a bottom tab would put the panel back there.
        LayoutKey = "guo_ai_panel";
        DefaultSlot = DockSlot.RightUr;
        AvailableLayouts = DockLayout.Vertical | DockLayout.Floating;
        IconName = "Script";
    }

    public override void _Ready()
    {
        if (!AiFeatures.Enabled) { Hide(); SetProcess(false); return; }
        if (_ready)
        {
            return;
        }

        _ready = true;
        DockIcon = AiUi.Icon("Chat");
        VBoxContainer root = _root = AiUi.Column(0);
        root.SetAnchorsPreset(LayoutPreset.FullRect);
        root.CustomMinimumSize = new Vector2(AiUi.Px(280), AiUi.Px(200));
        AddChild(root);

        MarginContainer top = AiUi.Margin(8, 5);
        root.AddChild(top);
        HBoxContainer bar = AiUi.Row(2);
        top.AddChild(bar);
        _back = AiUi.IconButton("Back", "Back", GoBack);
        bar.AddChild(_back);
        _title = new Label
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill, ClipText = true, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            MouseFilter = MouseFilterEnum.Pass, CustomMinimumSize = new Vector2(AiUi.Px(40), 0),
        };
        _title.AddThemeFontOverride("font", AiUi.Bold);
        bar.AddChild(_title);
        _new = AiUi.IconButton("Add", "New chat", NewChat);
        _clock = AiUi.IconButton("Clock", "Chat history", () => ShowTab("History"));
        _sliders = AiUi.IconButton("Sliders", "AI settings: setup, services, agents, requests", () => ShowTab("Settings"));
        // A dock column has its own tab and menu; the drawer has only this.
        _hide = AiUi.IconButton("Close", "Hide the AI panel", HidePanel);
        _hide.Visible = false;
        foreach (Button b in new[] { _new, _clock, _sliders, _hide }) bar.AddChild(b);

        _chat = new AiChatTab(_hub) { OpenPage = ShowTab, StartAgent = preset => _agents.StartPresetAsync(preset) };
        _agents = new AiAgentsTab(_hub);
        _queue = new AiQueueTab(_hub);
        _sessions = new AiSessionsTab(_hub, () => _queue);
        _services = new AiServicesTab(_hub);
        _setup = new AiSetupTab(this);
        _history = new AiHistoryPage(_hub, _chat, ShowTab);
        _settings = new AiSettingsPage(_hub, _chat, ShowTab);
        foreach (Control page in new Control[] { _chat, _history, _settings, _setup, _agents, _services, _queue, _sessions })
        {
            page.SizeFlagsVertical = SizeFlags.ExpandFill;
            page.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            Control host = page;
            if (page is VBoxContainer && page != _chat)
            {
                MarginContainer pad = AiUi.Margin(12, 8);
                pad.SizeFlagsVertical = SizeFlags.ExpandFill;
                pad.AddChild(page);
                host = pad;
            }

            host.SetMeta("page", page.Name);
            host.Visible = page == _chat;
            _pages.Add(host);
            root.AddChild(host);
        }

        _chat.Changed += DrawHeader;
        _setup.Completed += () => _chat.Remember();
        _hub.Permission = AskPermission;
        root.VisibilityChanged += () => ShownChanged?.Invoke();
        DrawHeader();
        _drawnColours = Colours();
        if (Array.Exists(OS.GetCmdlineUserArgs(), arg => arg == "--guo-ai-setup"))
            Callable.From(() => ShowTab("Setup")).CallDeferred();
    }

    public override void _Process(double delta)
    {
        _hub.Drain();
        if (!_ready) return;
        // In distraction-free mode this asks every dock column for its least size, too much for every frame. A change of
        // mode is followed at once, a change of room within a fifth of a second.
        bool distractionFree = EditorInterface.Singleton.DistractionFreeMode;
        ulong now = Time.GetTicksMsec();
        if (distractionFree != _wasDistractionFree || now >= _nextLook)
        {
            _wasDistractionFree = distractionFree;
            _nextLook = now + 200;
            KeepOnScreen();
        }

        // Godot restores its own layout some time after the start and a width set before that is lost, so it is
        // looked at again later. The frame that loads the client data takes seconds: each frame counts for little.
        if (_sized || (_age += Math.Min(delta, 0.05)) < 1.5) return;
        _age = 0;
        _sized = StartWidth();
    }

    public override void _Notification(int what)
    {
        if (what != NotificationThemeChanged || !_ready || Colours() == _drawnColours) return;
        _drawnColours = Colours();
        Callable.From(() => { if (IsInstanceValid(this)) _chat.Restyle(); }).CallDeferred();
    }

    private static ulong Colours() => ((ulong)AiUi.Base.ToRgba32() << 32 | AiUi.Accent.ToRgba32()) ^ AiUi.Text.ToRgba32();

    // --- where the panel is ----------------------------------------------------------------------------

    /// <summary>Whether the panel is on screen now, in its column or as a drawer.</summary>
    internal bool Shown => _root != null && _root.IsInsideTree() && _root.IsVisibleInTree();

    /// <summary>Whether it lies over the view because its column does not fit beside it.</summary>
    internal bool InDrawer => _drawer != null;

    /// <summary>Everything the panel shows, wherever it is.</summary>
    internal Control Content => _root;

    /// <summary>Shows or hides the panel on the current tab (the toolbar button and the shortcut).</summary>
    internal void Toggle()
    {
        if (Shown) HidePanel();
        else ShowPanel(focus: true);
    }

    internal void ShowPanel(bool focus = false)
    {
        MakeVisible();
        KeepOnScreen();
        if (focus && _page == "Chat" && Shown && _chat.Composer.IsVisibleInTree()) _chat.Composer.GrabFocus();
    }

    internal void HidePanel()
    {
        Control column = GetParentControl();
        LeaveDrawer();
        Close();
        // The column was held open for this panel only.
        if (column is TabContainer && EditorInterface.Singleton.DistractionFreeMode) column.Visible = false;
        ShownChanged?.Invoke();
    }

    /// <summary>
    /// In distraction-free mode, while this panel is its column's open tab: shows the column if it fits beside
    /// the view, else the drawer. Outside that mode Godot shows the docks itself.
    /// </summary>
    private void KeepOnScreen()
    {
        if (!AiFeatures.Enabled || !EditorInterface.Singleton.DistractionFreeMode || GetParent() is not TabContainer column || column.GetCurrentTabControl() != this)
        {
            LeaveDrawer();
            return;
        }

        bool fits = RoomFor(280);
        if (fits) LeaveDrawer();
        if (column.Visible != fits) column.Visible = fits;
        if (!fits) PlaceDrawer();
    }

    /// <summary>The split that holds every dock column and the view between them.</summary>
    private SplitContainer MainSplit()
    {
        SplitContainer split = null;
        for (Node n = GetParent(); n != null; n = n.GetParent())
        {
            if (n is SplitContainer { Vertical: false } s) split = s;
        }

        return split;
    }

    /// <summary>Whether a column this wide (at 100%) fits beside the least the view and the other columns need.</summary>
    private bool RoomFor(float width)
    {
        if (MainSplit() is not { } split) return true;
        float need = AiUi.Px(width + 24);
        foreach (Node child in split.GetChildren())
        {
            if (child is Control { Visible: true } c && !c.IsAncestorOf(this)) need += c.GetCombinedMinimumSize().X;
        }

        return need <= GetViewport().GetVisibleRect().Size.X;
    }

    private void PlaceDrawer()
    {
        if (_drawer == null)
        {
            _drawer = new PanelContainer { Name = "GuoAiDrawer" };
            StyleBoxFlat box = AiUi.Box(AiUi.Base, 4, 0, 0, AiUi.Raised(0.2f));
            box.ShadowColor = new Color(0, 0, 0, 0.45f);
            box.ShadowSize = AiUi.Px(8);
            _drawer.AddThemeStyleboxOverride("panel", box);
            EditorInterface.Singleton.GetBaseControl().AddChild(_drawer);
            _root.Reparent(_drawer, false);
            _hide.Visible = true;
        }

        Rect2 view = EditorInterface.Singleton.GetEditorMainScreen().GetGlobalRect();
        // In a very small window the view itself runs past the edge; the drawer must not, or its composer is lost.
        Vector2 window = GetViewport().GetVisibleRect().End;
        float edge = Math.Min(view.End.X, window.X - AiUi.Px(4)), bottom = Math.Min(view.End.Y, window.Y - AiUi.Px(4));
        var size = new Vector2(Math.Min(AiUi.Px(380), edge), bottom - view.Position.Y);
        _drawer.Size = size;
        _drawer.GlobalPosition = new Vector2(edge - size.X, view.Position.Y);
    }

    private void LeaveDrawer()
    {
        if (_drawer == null) return;
        PanelContainer drawer = _drawer;
        _drawer = null;
        if (!IsInstanceValid(drawer)) return;
        _root.Reparent(this, false);
        _hide.Visible = false;
        _root.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        drawer.GetParent()?.RemoveChild(drawer);
        drawer.QueueFree();
    }

    /// <summary>The columns and their offsets in words, for a capture that finds the panel too narrow.</summary>
    internal string WidthReport() => MainSplit() is not { } split ? "no split" : $"{split.Name} offsets {string.Join(",", split.SplitOffsets)}; "
        + string.Join(", ", split.GetChildren().OfType<Control>().Select(c => $"{c.Name} {(c.Visible ? c.Size.X : 0):0}{(c.IsAncestorOf(this) ? " (AI)" : "")}")) + $"; room {RoomFor(390)}";

    /// <summary>The first time only, a width a conversation needs; from then on Godot keeps the user's.</summary>
    /// <returns>False until the width is seen to have held, to look again later.</returns>
    private bool StartWidth()
    {
        EditorSettings settings = EditorInterface.Singleton.GetEditorSettings();
        bool scripted = AiChatStore.ScriptedOut != null;
        if (!scripted && settings.GetProjectMetadata("guo_ai", "column_sized", false).AsBool()) return true;
        SplitContainer split = MainSplit();
        int[] offsets = split?.SplitOffsets;
        if (offsets is not { Length: > 0 } || split.GetChildren().OfType<Control>().LastOrDefault(c => c.Visible) is not { } last || !last.IsAncestorOf(this)) return false;
        if (last.Size.X < AiUi.Px(360))
        {
            // Beside a full 2D tab there may be no room. The first tab with room gets the width; until then
            // the other columns are left as they are.
            if (!RoomFor(390)) return false;
            offsets[^1] = -AiUi.Px(390);
            split.SplitOffsets = offsets;
            return false;
        }

        if (!scripted) settings.SetProjectMetadata("guo_ai", "column_sized", true);
        return true;
    }

    // --- pages -------------------------------------------------------------------------------------------

    /// <summary>Shows a page of the panel, opening the panel if needed. "Setup:claude" also picks the assistant.</summary>
    public void ShowTab(string name)
    {
        if (!AiFeatures.Enabled) return;
        ShowPanel();
        string choice = null;
        if (name.StartsWith("Setup:", StringComparison.Ordinal)) (name, choice) = ("Setup", name[6..]);
        if (name == "Chat") _trail.Clear();
        else if (name != _page) _trail.Add(_page);
        GoTo(name);
        if (choice != null) _setup.Choose(choice);
    }

    private void GoBack()
    {
        string to = _trail.Count > 0 ? _trail[^1] : "Chat";
        if (_trail.Count > 0) _trail.RemoveAt(_trail.Count - 1);
        GoTo(to);
    }

    private void GoTo(string name)
    {
        _page = name;
        foreach (Control page in _pages) page.Visible = page.GetMeta("page").AsString() == name;
        DrawHeader();
        if (name != "Chat") _back.GrabFocus(true);
        else if (Shown && _chat.Composer.IsVisibleInTree()) _chat.Composer.GrabFocus();
    }

    public override void _ShortcutInput(InputEvent @event)
    {
        if (_page == "Chat" || !Shown || @event is not InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape }) return;
        if (GetViewport().GuiGetFocusOwner() is not { } focus || !_root.IsAncestorOf(focus)) return;
        GetViewport().SetInputAsHandled();
        GoBack();
    }

    private void DrawHeader()
    {
        bool chat = _page == "Chat";
        _back.Visible = !chat;
        _new.Visible = _clock.Visible = _sliders.Visible = chat;
        _new.Disabled = _chat.Conversation.Turns.Count == 0;
        _title.Text = _page switch
        {
            "Chat" => _chat.Conversation.Title.Length > 0 ? _chat.Conversation.Title : "New chat",
            "History" => "Chat history", "Settings" => "AI settings", "Setup" => "Set up an assistant", "Agents" => "Agents",
            "Services" => "Models and services", "Queue" => "Requests", "Sessions" => "Sessions on this computer", _ => _page,
        };
        _title.TooltipText = _title.Text;
    }

    /// <summary>The F3 command "AI: start agent X": shows the Agents page and starts it (the CLI's own login pays).</summary>
    public void StartAgent(AgentPreset preset)
    {
        if (!AiFeatures.Enabled) return;
        ShowTab("Agents");
        _ = _agents.StartPresetAsync(preset);
    }

    /// <summary>The header's + and the F3 command "AI: new chat".</summary>
    public void NewChat()
    {
        if (!AiFeatures.Enabled) return;
        ShowTab("Chat");
        _chat.NewChat();
    }

    /// <summary>
    /// Gives the chat models their read-only editor tools (search, inspect, jump). A tool that changes
    /// anything asks the user in a dialog first (<see cref="AskApproval"/>); today none does.
    /// </summary>
    internal void UseTools(SearchContext ctx, Func<SearchIndex> index)
    {
        _hub.Tools = AiToolHost.For(ctx, index, _hub.Post);
        _hub.Tools.Approve = AskApproval;
    }

    /// <summary>A yes/no dialog for an action a model wants to take that changes something.</summary>
    private Task<bool> AskApproval(string what)
    {
        if (!AiFeatures.Enabled) return Task.FromResult(false);
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _hub.Post(() =>
        {
            if (!AiFeatures.Enabled) { tcs.TrySetResult(false); return; }
            var dlg = AiToolApprovalDialog.Create(what);
            _toolApprovals[dlg] = tcs;
            dlg.Confirmed += () => tcs.TrySetResult(true);
            dlg.Canceled += () => tcs.TrySetResult(false);
            dlg.Confirmed += () => _toolApprovals.Remove(dlg);
            dlg.Canceled += () => _toolApprovals.Remove(dlg);
            dlg.Confirmed += dlg.QueueFree;
            dlg.Canceled += dlg.QueueFree;
            EditorInterface.Singleton.GetBaseControl().AddChild(dlg);
            AiToolApprovalDialog.Popup(dlg, EditorInterface.Singleton.GetEditorScale());
        });
        return tcs.Task;
    }

    // --- permission requests from agents -------------------------------------------------------

    private Task<JsonNode> AskPermission(AgentSession session, JsonNode request)
    {
        var tcs = new TaskCompletionSource<JsonNode>(TaskCreationOptions.RunContinuationsAsynchronously);
        _hub.Post(() =>
        {
            _asks.Enqueue((session, request, tcs));
            ShowNextAsk();
        });
        return tcs.Task;
    }

    private void ShowNextAsk()
    {
        if (_dialog != null || _asks.Count == 0)
        {
            return;
        }

        var (session, p, result) = _asks.Dequeue();
        string title = (string)p?["toolCall"]?["title"] ?? "an action";
        string kind = (string)p?["toolCall"]?["kind"] ?? "";
        var text = new StringBuilder($"{session.Name} wants to do this:\n\n{title}");
        if (kind.Length > 0)
        {
            text.Append($"\n(kind: {kind})");
        }

        string raw = p?["toolCall"]?["rawInput"]?.ToJsonString();
        if (!string.IsNullOrEmpty(raw))
        {
            text.Append("\n\n").Append(raw.Length > 700 ? raw[..700] + "..." : raw);
        }

        text.Append("\n\nEach action is approved on its own: there is no \"always\" here.");

        _dialog = new AcceptDialog { Title = $"{session.Name} asks permission", DialogText = text.ToString(), DialogAutowrap = true, Exclusive = true };
        _dialog.GetOkButton().Visible = false;
        _dialogResult = result;
        if (p?["options"] is JsonArray options)
        {
            foreach (JsonNode o in options)
            {
                string k = (string)o?["kind"] ?? "";
                if (k.EndsWith("_always", StringComparison.Ordinal))
                {
                    continue;
                }

                _dialog.AddButton((string)o?["name"] ?? k, k.StartsWith("reject", StringComparison.Ordinal), (string)o?["optionId"] ?? "");
            }
        }

        AcceptDialog dlg = _dialog;
        dlg.CustomAction += action => FinishAsk(dlg, AiHub.Selected(action.ToString()));
        dlg.Canceled += () => FinishAsk(dlg, AiHub.Cancelled());
        dlg.Confirmed += () => FinishAsk(dlg, AiHub.Cancelled());
        EditorInterface.Singleton.GetBaseControl().AddChild(dlg);
        dlg.PopupCentered(new Vector2I(AiUi.Px(520), AiUi.Px(240)));
    }

    private void FinishAsk(AcceptDialog dlg, JsonNode answer)
    {
        if (dlg != _dialog)
        {
            return;
        }

        _dialogResult?.TrySetResult(answer);
        _dialog = null;
        _dialogResult = null;
        dlg.Hide();
        dlg.QueueFree();
        ShowNextAsk();
    }

    /// <summary>Releases everything: declines open permission requests, kills agent processes, stops streams.</summary>
    public void Shutdown()
    {
        LeaveDrawer();
        foreach (var entry in _toolApprovals)
        {
            entry.Value.TrySetResult(false);
            if (IsInstanceValid(entry.Key)) entry.Key.QueueFree();
        }
        _toolApprovals.Clear();
        _hub.Permission = null;
        _dialogResult?.TrySetResult(AiHub.Cancelled());
        while (_asks.Count > 0)
        {
            _asks.Dequeue().Result.TrySetResult(AiHub.Cancelled());
        }

        if (_dialog != null && IsInstanceValid(_dialog))
        {
            _dialog.Hide();
            _dialog.QueueFree();
        }

        _dialog = null;
        _chat?.Shutdown();
        _queue?.Shutdown();
        _sessions?.Shutdown();
        SetProcess(false);
        _hub.Shutdown();
    }
}
#endif
