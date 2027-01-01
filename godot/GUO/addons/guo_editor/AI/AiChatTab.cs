#if TOOLS
namespace GUO.Editor;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Godot;

/// <summary>
/// The AI panel's chat: the conversation, the composer under it, and the choice of who answers (Ollama,
/// the OpenAI-compatible servers the user added, agents over ACP). Nothing is sent anywhere until the
/// user presses Send; listing a server's models is the only other request it makes.
/// </summary>
[Tool]
public partial class AiChatTab : VBoxContainer
{
    private const string Meta = "guo_ai";
    private const float WidestColumn = 760;
    private const double RedrawSeconds = 1.0 / 15;

    /// <summary>A question being answered. It keeps its own chat, so a late word never lands in another one.</summary>
    private sealed class Run
    {
        public AiConversation Chat;
        public ChatTurn Answer;
        public AiTurnView View;
        public IChatProvider Provider;
        public CancellationTokenSource Cancel;
        public DateTime Started = DateTime.UtcNow, PartStarted = DateTime.UtcNow;
        public bool Dirty;
    }

    private AiHub _hub;
    private Control _body, _empty;
    private ScrollContainer _scroll;
    private MarginContainer _page, _foot;
    private VBoxContainer _turns;
    private Button _latest;
    private PanelContainer _notice;
    private AiComposer _composer;
    private PopupMenu _menu;
    private readonly List<Action> _menuActions = new();

    private readonly List<IChatProvider> _providers = new();
    private readonly List<IChatProvider> _retired = new();
    private readonly Dictionary<string, IReadOnlyList<string>> _models = new();
    private readonly HashSet<string> _down = new();
    private AiConversation _chat = new();
    private Run _run;
    private string _currentId = "ollama";
    private AgentPreset _wanted;
    private string _rememberedAgent, _rememberedModel;
    private string _configuredOllamaUrl;
    private bool _built, _chosen, _checked, _follow = true, _toolsOn, _thinkOn, _starting, _spritesMissing;
    private double _sinceDraw, _sincePoll;
    private string _emptyShown;

    /// <summary>True while an answer is streaming.</summary>
    public bool Busy => _run != null;

    internal TextEdit Composer => _composer?.Text;
    internal Button SendButton => _composer?.SendButton;
    internal AiComposer Box => _composer;
    internal ScrollContainer Scroll => _scroll;
    internal Button LatestButton => _latest;
    internal Control EmptyState => _empty;
    internal PopupMenu Menu => _menu;
    internal AiConversation Conversation => _chat;

    /// <summary>The title or the state changed: the panel's header redraws.</summary>
    internal event Action Changed;

    /// <summary>Opens one of the panel's pages ("Setup", "Services"); set by the dock.</summary>
    internal Action<string> OpenPage { get; set; }

    /// <summary>Starts an installed agent and says whether it is ready; set by the dock.</summary>
    internal Func<AgentPreset, Task<bool>> StartAgent { get; set; }

    /// <summary>The last error shown, or null.</summary>
    public string LastError { get; private set; }

    /// <summary>The conversation on screen as plain text, read from the controls that show it.</summary>
    public string Transcript
    {
        get
        {
            var sb = new StringBuilder();
            foreach (Node n in _turns == null ? Enumerable.Empty<Node>() : GodotUi.Walk(_turns))
            {
                if (n is RichTextLabel r) sb.AppendLine(r.GetParsedText());
                else if (n is Label l) sb.AppendLine(l.Text);
            }

            return sb.ToString();
        }
    }

    /// <summary>Whether the model may call the editor's tools (those that change something still ask each time). Off until the user turns it on: the list of tools goes with every question.</summary>
    public bool ToolsEnabled
    {
        get => _toolsOn;
        set
        {
            if (_toolsOn == value) return;
            _toolsOn = value;
            RebuildProviders();
        }
    }

    /// <summary>Ollama: let a reasoning model reason before it answers.</summary>
    internal bool Think
    {
        get => _thinkOn;
        set
        {
            _thinkOn = value;
            foreach (OllamaProvider o in _providers.OfType<OllamaProvider>()) o.Think = value;
        }
    }

    /// <summary>The one-line notice shown when client art was last sent, or null.</summary>
    public string ClientArtNotice { get; private set; }

    /// <summary>Why the last send was refused for client art, or null.</summary>
    public string LastRefusal { get; private set; }

    /// <summary>The picture that goes with the next message ("Statics 0x0E75"), or null.</summary>
    public string PendingAttachment => _composer?.Context.FirstOrDefault(c => c.Png != null)?.Label;

    /// <summary>The conversation so far, as a provider would be sent it.</summary>
    public IReadOnlyList<ChatMessage> History => _chat.Messages();

    public AiChatTab() : this(null)
    {
    }

    internal AiChatTab(AiHub hub)
    {
        Name = "Chat";
        _hub = hub;
        SizeFlagsVertical = SizeFlags.ExpandFill;
    }

    public override void _Ready()
    {
        if (_built || _hub == null) return;
        _built = true;
        EditorSettings settings = EditorInterface.Singleton.GetEditorSettings();
        bool own = AiChatStore.ScriptedOut == null;
        _toolsOn = own && settings.GetProjectMetadata(Meta, "tools", false).AsBool();
        _thinkOn = own && settings.GetProjectMetadata(Meta, "think", false).AsBool();
        AddThemeConstantOverride("separation", 0);

        _body = new Control { SizeFlagsVertical = SizeFlags.ExpandFill, SizeFlagsHorizontal = SizeFlags.ExpandFill, ClipContents = true };
        AddChild(_body);
        _scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        _scroll.SetAnchorsPreset(LayoutPreset.FullRect);
        _body.AddChild(_scroll);
        _page = AiUi.Margin(12, 10);
        _page.SizeFlagsVertical = SizeFlags.ExpandFill;
        _scroll.AddChild(_page);
        _turns = AiUi.Column(16);
        _page.AddChild(_turns);
        _latest = AiUi.TextButton("Jump to latest", JumpToLatest, "Follow the answer again (End)");
        _latest.Icon = AiUi.Icon("ArrowDown");
        _latest.Visible = false;
        _body.AddChild(_latest);
        _latest.SetAnchorsAndOffsetsPreset(LayoutPreset.CenterBottom, LayoutPresetMode.Minsize, AiUi.Px(10));
        _latest.GrowHorizontal = GrowDirection.Both;
        _latest.GrowVertical = GrowDirection.Begin;
        VScrollBar bar = _scroll.GetVScrollBar();
        bar.ValueChanged += _ => ReadFollow();
        bar.Changed += KeepUp;
        _body.Resized += FitColumn;

        _foot = AiUi.Margin(10, 8);
        AddChild(_foot);
        VBoxContainer foot = AiUi.Column(6);
        _foot.AddChild(foot);
        _notice = new PanelContainer { Visible = false };
        foot.AddChild(_notice);
        _composer = new AiComposer();
        foot.AddChild(_composer);
        _composer.Send += () => SendText(_composer.Text.Text);
        _composer.Stop += Stop;
        _composer.PickModel += OpenModelMenu;
        _composer.AddContext += OpenContextMenu;
        _composer.Offered += Take;
        _composer.Page += ScrollPage;
        _menu = new PopupMenu();
        _menu.IdPressed += id =>
        {
            if (id >= 0 && id < _menuActions.Count) _menuActions[(int)id]?.Invoke();
        };
        AddChild(_menu);

        RecallChoice();
        RebuildProviders();
        DrawChat();
        VisibilityChanged += FirstLook;
        FirstLook();
    }

    // Closing the dock or moving it takes the panel out of the tree and puts it back.
    public override void _EnterTree()
    {
        if (_hub == null) return;
        _hub.SessionsChanged += RebuildProviders;
        RebuildProviders();
    }

    public override void _ExitTree()
    {
        if (_hub != null) _hub.SessionsChanged -= RebuildProviders;
    }

    private void FirstLook()
    {
        if (!IsVisibleInTree() || _checked) return;
        _checked = true;
        _ = RefreshModelsAsync();
    }

    public override void _Process(double delta)
    {
        if (!_built) return;
        _sinceDraw += delta;
        if (_run != null && _sinceDraw >= RedrawSeconds)
        {
            _sinceDraw = 0;
            DrawRun();
        }

        _sincePoll += delta;
        if (_sincePoll < 0.3 || !IsVisibleInTree()) return;
        _sincePoll = 0;
        _composer.Suggest(_hub.Sources?.Invoke().FirstOrDefault(s => s.Front));
        if (_spritesMissing && _hub.Sprite?.Invoke(0x0E75) != null) DrawEmpty(force: true);
    }

    /// <summary>Colours changed (another editor theme): draw everything again.</summary>
    internal void Restyle()
    {
        if (!_built) return;
        _composer.Restyle();
        _composer.DrawChips();
        if (_run == null) DrawChat();
    }

    // --- who answers ---------------------------------------------------------------------------------

    private static string DefaultOllamaUrl()
    {
        // Ollama's own variable: "127.0.0.1:11434" or a full URL.
        string host = System.Environment.GetEnvironmentVariable("OLLAMA_HOST");
        if (string.IsNullOrWhiteSpace(host)) return OllamaProvider.DefaultUrl;
        host = host.Trim();
        return host.Contains("://", StringComparison.Ordinal) ? host : "http://" + host;
    }

    /// <summary>
    /// The Ollama server the chat talks to: one set here, else the one saved under Models and services,
    /// else Ollama's own variable or default. Setting it rebuilds the list of models.
    /// </summary>
    public string OllamaUrl
    {
        get => _configuredOllamaUrl ?? _hub?.Services?.Find(ServiceKind.Ollama)?.Url ?? DefaultOllamaUrl();
        set
        {
            // Godot restores this property before the controls exist, and after a reload while AI is off.
            _configuredOllamaUrl = value;
            if (_built && AiFeatures.Enabled) RebuildProviders();
        }
    }

    public IChatProvider Current => _providers.FirstOrDefault(p => p.Id == _currentId);

    public IReadOnlyList<IChatProvider> Providers => _providers;

    private void RebuildProviders()
    {
        if (!_built) return;
        var models = _providers.ToDictionary(p => p.Id, p => p.Model);
        foreach (IChatProvider p in _providers) Retire(p);
        _providers.Clear();
        var ollama = new OllamaProvider(OllamaUrl) { Think = _thinkOn, Tools = _toolsOn ? _hub.Tools : null };
        ollama.AllowClientArt = _hub.Services.List().Any(s => s.Kind == ServiceKind.Ollama && s.AllowClientArt && s.Url.TrimEnd('/') == ollama.BaseUrl);
        _providers.Add(ollama);
        foreach (EndpointBook.Entry e in _hub.Endpoints.Entries)
        {
            OpenAiCompatProvider provider = _hub.Endpoints.Provider(e);
            provider.Tools = _toolsOn ? _hub.Tools : null;
            _providers.Add(provider);
        }

        foreach (AgentSession s in _hub.Sessions)
        {
            if (s.Ready)
                _providers.Add(new AcpChatProvider(s) { Model = _rememberedAgent == s.Preset.Id ? _rememberedModel : "" });
        }

        foreach (IChatProvider p in _providers)
        {
            if (models.TryGetValue(p.Id, out string model) && !string.IsNullOrEmpty(model)) p.Model = model;
        }

        if (Current == null && _wanted == null) _currentId = "ollama";
        if (!_chosen) PickByItself();
        ShowModel();
        if (_checked && IsVisibleInTree()) _ = RefreshModelsAsync();
    }

    /// <summary>Lets go of a provider, but never while it is answering.</summary>
    private void Retire(IChatProvider p)
    {
        if (_run?.Provider == p) _retired.Add(p);
        else (p as IDisposable)?.Dispose();
    }

    /// <summary>Until the user chooses: a connected agent, then a local model, then a server they added.</summary>
    private void PickByItself()
    {
        if (_providers.FirstOrDefault(p => p is AcpChatProvider) is { } agent) _currentId = agent.Id;
        else if (_models.GetValueOrDefault("ollama") is { Count: > 0 }) _currentId = "ollama";
        else if (_down.Contains("ollama") && _providers.FirstOrDefault(p => p is OpenAiCompatProvider) is { } server) _currentId = server.Id;
    }

    /// <summary>Selects a provider by id ("ollama", "openai:NAME", "agent:NAME"). False if there is none.</summary>
    public bool SelectProvider(string id)
    {
        if (_providers.All(p => p.Id != id)) return false;
        _currentId = id;
        _chosen = true;
        _wanted = null;
        ShowModel();
        if (IsVisibleInTree()) _ = RefreshModelsAsync();
        return true;
    }

    /// <summary>
    /// Keeps the choice for the next time this project is opened. A scripted editor keeps and reads none: its
    /// pretend agents must not become what the user's next question starts.
    /// </summary>
    internal void Remember()
    {
        if (AiChatStore.ScriptedOut != null) return;
        EditorSettings s = EditorInterface.Singleton.GetEditorSettings();
        AgentPreset preset = _wanted ?? _hub.Sessions.FirstOrDefault(x => x.ProviderId == _currentId)?.Preset;
        s.SetProjectMetadata(Meta, "provider", preset is { IsCustom: false } ? "start:" + preset.Id : _currentId);
        string model = Current?.Model ?? (_wanted != null && _wanted.Id == _rememberedAgent ? _rememberedModel : "");
        if (preset is { IsCustom: false }) (_rememberedAgent, _rememberedModel) = (preset.Id, model);
        s.SetProjectMetadata(Meta, "model", model);
        s.SetProjectMetadata(Meta, "tools", _toolsOn);
        s.SetProjectMetadata(Meta, "think", _thinkOn);
    }

    private void RecallChoice()
    {
        if (AiChatStore.ScriptedOut != null) return;
        EditorSettings s = EditorInterface.Singleton.GetEditorSettings();
        string id = s.GetProjectMetadata(Meta, "provider", "").AsString();
        if (id.StartsWith("start:", StringComparison.Ordinal))
        {
            _wanted = AgentCatalog.Presets.FirstOrDefault(p => p.Id == id[6..]);
            _rememberedAgent = _wanted?.Id;
            _rememberedModel = s.GetProjectMetadata(Meta, "model", "").AsString();
            _currentId = _wanted != null ? "agent:" + _wanted.Name : "ollama";
            _chosen = _wanted != null;
        }
        else if (id.Length > 0 && (id == "ollama" || _hub.Endpoints.Entries.Any(e => "openai:" + e.Name == id)))
        {
            _currentId = id;
            _chosen = true;
            _models[id] = new[] { s.GetProjectMetadata(Meta, "model", "").AsString() }.Where(m => m.Length > 0).ToArray();
            RebuildProviders();
            if (Current != null && _models[id].Count > 0) Current.Model = _models[id][0];
        }
    }

    /// <summary>Lists the current provider's models (off the main thread, with a timeout). Empty when it does not answer.</summary>
    public Task<IReadOnlyList<string>> RefreshModelsAsync() => Current is { } p ? ListAsync(p) : Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());

    private async Task<IReadOnlyList<string>> ListAsync(IChatProvider p)
    {
        if (p is AcpChatProvider)
        {
            _hub.Post(() => { LastError = null; ShowModel(); });
            return Array.Empty<string>();
        }

        IReadOnlyList<string> models = Array.Empty<string>();
        string why = null;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            models = await Task.Run(() => p.ListModelsAsync(cts.Token));
        }
        catch (Exception ex)
        {
            why = Explain(p, ex);
        }

        _hub.Post(() =>
        {
            // A provider of the same name may have replaced this one meanwhile.
            if (!_providers.Contains(p)) return;
            _models[p.Id] = models;
            if (why != null) _down.Add(p.Id);
            else _down.Remove(p.Id);
            if (models.Count > 0 && !models.Contains(p.Model))
                p.Model = models.FirstOrDefault(m => !m.Contains("embed", StringComparison.OrdinalIgnoreCase)) ?? models[0];
            if (!_chosen)
            {
                string before = _currentId;
                PickByItself();
                if (_currentId != before) _ = RefreshModelsAsync();
            }

            if (Current == p) LastError = why;
            ShowModel();
        });
        return models;
    }

    /// <summary>Whether anything could answer: a model, a server the user added, or an agent.</summary>
    internal bool Configured => _wanted != null || _hub.Endpoints.Entries.Count > 0 || _models.Values.Any(m => m.Count > 0) || _providers.Any(p => p is AcpChatProvider);

    private void ShowModel()
    {
        IChatProvider p = Current;
        string text = p switch
        {
            null when _wanted != null => _wanted.Name,
            AcpChatProvider agent => agent.DisplayModel.Length > 0 ? agent.DisplayModel : p.Name,
            not null when p.Model.Length > 0 => p.Model,
            OpenAiCompatProvider => p.Name,
            _ => "Choose a model",
        };
        string tip = p == null ? _wanted != null ? $"{_wanted.Name} starts when you send" : "Choose who answers"
            : p.Model.Length > 0 ? $"{p.Model} from {p.Name}" : p.Name;
        _composer.SetModel(text, tip);
        DrawEmpty();
        Changed?.Invoke();
    }

    private void OpenModelMenu()
    {
        FillModelMenu();
        PopUpAbove(_composer.ModelButton);
        foreach (IChatProvider p in _providers.Where(p => p is HttpChatProvider && !_models.ContainsKey(p.Id)).ToArray()) _ = ListAsync(p);
    }

    /// <summary>The model picker: each server's models, the agents, and the way to add more.</summary>
    internal void FillModelMenu()
    {
        ClearMenu();
        foreach (IChatProvider p in _providers.Where(p => p is HttpChatProvider))
        {
            IReadOnlyList<string> models = _models.GetValueOrDefault(p.Id);
            if (p.Id == "ollama" && _down.Contains("ollama") && !_hub.Services.List().Any(s => s.Kind == ServiceKind.Ollama)) continue;
            _menu.AddSeparator(p.Name);
            if (models is not { Count: > 0 })
            {
                MenuItem(p.Model.Length > 0 ? p.Model : _down.Contains(p.Id) ? "Not answering" : "Models not listed yet", p.Model.Length > 0 ? () => Choose(p, p.Model) : null, _currentId == p.Id && p.Model.Length > 0);
                continue;
            }

            foreach (string m in models) MenuItem(m, () => Choose(p, m), _currentId == p.Id && p.Model == m);
        }

        AgentPreset[] installed = AgentCatalog.Presets.Where(a => !a.IsCustom && _hub.Sessions.All(s => s.Preset.Id != a.Id || !s.Ready) && a.Find() != null).ToArray();
        IChatProvider[] running = _providers.Where(p => p is AcpChatProvider).ToArray();
        if (installed.Length + running.Length > 0) _menu.AddSeparator("Agents");
        foreach (AcpChatProvider agent in running)
        {
            string agentLabel = agent.Name;
            if (running.OfType<AcpChatProvider>().Count(x => x.Name == agent.Name) > 1)
            {
                string leaf = Path.GetFileName((agent.WorkingDirectory ?? "").TrimEnd('/', '\\'));
                agentLabel = $"{agent.Name} ({(string.IsNullOrEmpty(leaf) ? agent.Id : leaf)})";
            }
            var models = agent.Models;
            if (models.Choices.Count == 0)
            {
                MenuItem(agentLabel + " (agent default)", () => Choose(agent, ""), _currentId == agent.Id);
                continue;
            }
            _menu.AddSeparator(agentLabel);
            foreach (var (id, name) in models.Choices)
                MenuItem(name == id ? id : $"{name} ({id})", () => Choose(agent, id),
                    _currentId == agent.Id && agent.DisplayModel == id);
        }
        foreach (AgentPreset a in installed) MenuItem("Start " + a.Name, () => StartWanted(a, null), Current == null && _wanted == a);
        _menu.AddSeparator();
        MenuItem("Check for models again", () =>
        {
            foreach (IChatProvider p in _providers.Where(p => p is HttpChatProvider)) _ = ListAsync(p);
        });
        MenuItem("Set up an assistant...", () => OpenPage?.Invoke("Setup"));
        MenuItem("Models and services...", () => OpenPage?.Invoke("Services"));
    }

    private void Choose(IChatProvider p, string model)
    {
        if (Busy) return;
        if (model != null) p.Model = model;
        SelectProvider(p.Id);
        Remember();
        HideNotice();
        _composer.Text.GrabFocus();
    }

    /// <summary>Starts an installed agent, then sends the question that waited for it, if any.</summary>
    private async void StartWanted(AgentPreset preset, string question)
    {
        if (_starting || StartAgent == null) return;
        _wanted = preset;
        _currentId = "agent:" + preset.Name;
        _chosen = true;
        ShowModel();
        if (!preset.IsCustom && AgentCatalog.HasBillingOverride(preset))
        {
            Notice(AgentCatalog.BillingOverrideMessage, true, ("Open setup", () => OpenPage?.Invoke("Setup")), ("Try again", () => StartWanted(preset, question)));
            return;
        }
        _starting = true;
        Notice($"Starting {preset.Name}...", false);
        bool ok = false;
        try
        {
            ok = await StartAgent(preset);
        }
        catch (Exception ex)
        {
            GD.PushWarning($"[GUO editor] AI panel: {preset.Name} did not start: {ex.Message}");
        }

        if (!IsInstanceValid(this) || !AiFeatures.Enabled) return;
        _starting = false;
        AgentSession started = ok ? _hub.Sessions.LastOrDefault(s => s.Preset.Id == preset.Id && s.Ready) : null;
        if (started == null || !SelectProvider(started.ProviderId))
        {
            string why = _hub.Sessions.LastOrDefault(s => s.Preset.Id == preset.Id)?.Error ?? $"{preset.Name} did not start.";
            Notice(why, true, ("Open setup", () => OpenPage?.Invoke("Setup")), ("Try again", () => StartWanted(preset, question)));
            return;
        }

        Remember();
        HideNotice();
        if (question != null) SendText(question);
    }

    // --- context ---------------------------------------------------------------------------------------

    /// <summary>Attaches a picture (PNG bytes) to the next message.</summary>
    public void Attach(string label, byte[] png) => _composer.Add(new ChatContext { Kind = "asset", Label = label, Png = png });

    /// <summary>Attaches what the UO Inspector shows: its details, and its picture nearest-scaled up if tiny. False when nothing is selected.</summary>
    public bool AttachSelection()
    {
        string label = _hub.SelectionLabel?.Invoke();
        Image img = _hub.SelectionImage?.Invoke();
        bool picture = img != null && !img.IsEmpty();
        if (label == null && !picture)
        {
            Notice("Select an asset in the Assets tab first.", true);
            return false;
        }

        _composer.Add(new ChatContext { Kind = "asset", Label = label ?? "Selected picture", Text = _hub.SelectionText?.Invoke() ?? "", Png = picture ? Png(img) : null });
        return true;
    }

    private static byte[] Png(Image source)
    {
        var img = (Image)source.Duplicate();
        if (img.GetFormat() != Image.Format.Rgba8) img.Convert(Image.Format.Rgba8);
        int k = Math.Clamp(128 / Math.Max(1, Math.Max(img.GetWidth(), img.GetHeight())), 1, 8);
        if (k > 1) img.Resize(img.GetWidth() * k, img.GetHeight() * k, Image.Interpolation.Nearest);
        return img.SavePngToBuffer();
    }

    /// <summary>Drops everything attached to the next message.</summary>
    public void Detach() => _composer?.ClearContext();

    private void Take(ContextSource source)
    {
        try
        {
            if (source.Kind == "asset") AttachSelection();
            else if (source.Take() is { } taken) _composer.Add(taken);
        }
        catch (Exception ex)
        {
            Notice($"{source.Label} could not be read: {ex.Message}", true);
        }

        _composer.Text.GrabFocus();
    }

    private void OpenContextMenu()
    {
        ClearMenu();
        IReadOnlyList<ContextSource> sources = _hub.Sources?.Invoke() ?? Array.Empty<ContextSource>();
        foreach (var (kind, title, none) in new[]
        {
            ("asset", "Selected asset", "Select something in the Assets tab first"),
            ("cell", "Map cell", "Open the World tab first"),
            ("scene", "Open scene", "Open a scene first"),
        })
        {
            ContextSource s = sources.FirstOrDefault(x => x.Kind == kind);
            MenuItem(s != null ? $"{title}: {s.Label}" : $"{title} ({none.ToLowerInvariant()})", s != null ? () => Take(s) : null);
        }

        PopUpAbove(_composer.AddButton);
    }

    private void ClearMenu()
    {
        _menu.Clear();
        _menu.ResetSize();
        _menuActions.Clear();
    }

    private void MenuItem(string text, Action run, bool current = false)
    {
        int id = _menuActions.Count;
        _menuActions.Add(run);
        if (current) _menu.AddRadioCheckItem(text, id);
        else _menu.AddItem(text, id);
        int at = _menu.ItemCount - 1;
        if (current) _menu.SetItemChecked(at, true);
        _menu.SetItemDisabled(at, run == null);
    }

    private void PopUpAbove(Control from)
    {
        _menu.ResetSize();
        Vector2 at = from.GetScreenPosition();
        Vector2I size = _menu.GetContentsMinimumSize() is var min ? new Vector2I((int)min.X, (int)Math.Min(min.Y, Math.Max(AiUi.Px(160), at.Y - AiUi.Px(20)))) : Vector2I.Zero;
        _menu.MaxSize = new Vector2I(int.MaxValue, Math.Max(size.Y, 1));
        _menu.Popup(new Rect2I(new Vector2I((int)at.X, (int)(at.Y - size.Y - AiUi.Px(4))), size));
    }

    // --- asking ------------------------------------------------------------------------------------------

    // The smoke calls this with a simulated composition flag.
    internal void HandleComposerInput(InputEvent input, bool composing) => _composer.HandleKey(input, composing);

    /// <summary>Sends one question to the current provider and streams the answer into the conversation.</summary>
    public void SendText(string text) => SendText(text, withPictures: true);

    private void SendText(string text, bool withPictures)
    {
        if (!AiFeatures.Enabled || _composer?.Text.HasImeText() == true || Busy || _starting) return;
        text = (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
        if (string.IsNullOrWhiteSpace(text)) return;
        IChatProvider p = Current;
        if (p == null)
        {
            if (_wanted != null) StartWanted(_wanted, text);
            else AskForModel();
            return;
        }

        if (string.IsNullOrEmpty(p.Model) && p is not AcpChatProvider)
        {
            AskForModel();
            return;
        }

        var question = new ChatTurn { Text = text, Context = _composer.Context.ToList() };
        ChatContext picture = question.Context.FirstOrDefault(c => c.Png != null);
        ClientArtNotice = null;
        if (picture != null && p is HttpChatProvider { ClientArtAllowed: false } && withPictures)
        {
            LastRefusal = $"{picture.Label} has a picture from your client files, and {p.Name} may not be sent client art.";
            Notice(LastRefusal, true, ("Send without the picture", () => SendText(text, withPictures: false)), ("Change permission", () => OpenPage?.Invoke("Services")));
            return;
        }

        if (picture != null && p is HttpChatProvider && withPictures)
        {
            question.Note = ClientArtNotice = $"Client art ({picture.Label}) sent to {p.Name}.";
        }
        else if (picture != null)
        {
            question.Note = "Sent the details without the picture.";
            question.Context = question.Context.Select(c => new ChatContext { Kind = c.Kind, Label = c.Label, Text = c.Text }).ToList();
        }

        HideNotice();
        _composer.Text.Text = "";
        _composer.Text.EmitSignal(TextEdit.SignalName.TextChanged);
        Detach();
        if (_chat.Turns.Count == 0) _chat.Title = AiConversation.TitleFrom(text);
        LastAnswerView()?.SetRetry(null);
        _chat.Turns.Add(question);
        AddView(AiTurnView.For(question));
        _follow = true;
        Answer(p);
    }

    private void AskForModel()
    {
        if (Configured) Notice("Choose a model first.", true, ("Choose a model", OpenModelMenu));
        else Notice("No assistant is set up yet.", true, ("Set up an assistant", () => OpenPage?.Invoke("Setup")));
    }

    /// <summary>Answers the newest question.</summary>
    private void Answer(IChatProvider p)
    {
        if (p is AcpChatProvider agent) agent.Conversation = _chat.Id;
        IReadOnlyList<ChatMessage> messages = _chat.Messages();
        // A picture sent earlier to a model that may have client art does not go along to one that may not.
        if (p is HttpChatProvider { ClientArtAllowed: false }) messages = messages.Select(m => m with { Images = null }).ToArray();
        var answer = new ChatTurn { Role = "assistant", Model = p is AcpChatProvider acp
            ? acp.DisplayModel.Length > 0 ? $"{p.Name} / {acp.DisplayModel}" : p.Name : p.Model };
        _chat.Turns.Add(answer);
        AiTurnView view = AiTurnView.For(answer, streaming: true);
        AddView(view);
        var run = _run = new Run { Chat = _chat, Answer = answer, View = view, Provider = p, Cancel = new CancellationTokenSource() };
        view.Waiting($"Waiting for {answer.Model}");
        _composer.SetBusy(true);
        DrawEmpty();
        Save(_chat);
        Changed?.Invoke();
        CancellationToken ct = run.Cancel.Token;
        _ = Task.Run(async () =>
        {
            string error = null;
            Exception failure = null;
            bool stopped = false;
            try
            {
                string stop = await p.StreamAsync(messages, (chunk, thinking) => _hub.Post(() => Say(run, thinking ? "thinking" : "text", chunk)), ct,
                    step => _hub.Post(() => Step(run, step))).ConfigureAwait(false);
                stopped = stop == "cancelled";
            }
            catch (OperationCanceledException)
            {
                stopped = true;
            }
            catch (Exception ex)
            {
                failure = ex;
                error = Explain(p, ex);
            }

            _hub.Post(() => End(run, stopped || ct.IsCancellationRequested, error, failure));
        });
    }

    private static void Say(Run run, string kind, string chunk)
    {
        ChatPart last = run.Answer.Parts.LastOrDefault();
        if (last?.Kind != kind)
        {
            Close(run);
            run.Answer.Parts.Add(last = new ChatPart { Kind = kind });
        }

        last.Text.Append(chunk);
        run.Dirty = true;
    }

    private static void Step(Run run, ToolStep step)
    {
        ChatPart part = run.Answer.Parts.FirstOrDefault(x => x.Tool?.Id == step.Id);
        if (part == null)
        {
            Close(run);
            run.Answer.Parts.Add(part = new ChatPart { Kind = "tool" });
        }

        // An agent's later updates often leave out what the first one said.
        part.Tool = part.Tool is { } old
            ? step with { Args = step.Args.Length > 0 ? step.Args : old.Args, Result = step.Result.Length > 0 ? step.Result : old.Result }
            : step;
        run.Dirty = true;
    }

    private static void Close(Run run)
    {
        if (run.Answer.Parts.LastOrDefault() is { } last) last.Seconds = (DateTime.UtcNow - run.PartStarted).TotalSeconds;
        run.PartStarted = DateTime.UtcNow;
    }

    private void DrawRun()
    {
        if (!IsInstanceValid(_run.View)) return;
        if (_run.Answer.Parts.Count == 0)
        {
            double s = (DateTime.UtcNow - _run.Started).TotalSeconds;
            _run.View.Waiting(s < 4 ? $"Waiting for {_run.Answer.Model}" : $"Waiting for {_run.Answer.Model}, {AiTurnView.Duration(s)}");
        }
        else if (_run.Dirty)
        {
            _run.Dirty = false;
            _run.View.Waiting(null);
            _run.View.Refresh(streaming: true);
        }
    }

    private void End(Run run, bool stopped, string error, Exception failure)
    {
        Close(run);
        run.Answer.Seconds = (DateTime.UtcNow - run.Started).TotalSeconds;
        run.Answer.Stopped = stopped;
        run.Answer.Error = stopped ? null : error ?? (run.Answer.Parts.Count == 0 ? $"{run.Answer.Model} ended without an answer." : null);
        Save(run.Chat);
        if (_run == run)
        {
            _run = null;
            LastError = run.Answer.Error;
            _composer.SetBusy(false);
        }

        if (IsInstanceValid(run.View) && _chat == run.Chat)
        {
            run.View.Fix = FixFor(run.Provider, failure);
            run.View.Refresh(streaming: false);
            run.View.SetRetry(RetryLast);
        }

        foreach (IChatProvider p in _retired) (p as IDisposable)?.Dispose();
        _retired.Clear();
        run.Cancel.Dispose();
        Changed?.Invoke();
    }

    /// <summary>Asks the newest question again, in place of its answer.</summary>
    internal void RetryLast()
    {
        if (Busy || _chat.Turns.LastOrDefault() is not { Role: "assistant" }) return;
        if (Current is not { } p || p.Model.Length == 0 && p is not AcpChatProvider)
        {
            AskForModel();
            return;
        }

        _chat.Turns.RemoveAt(_chat.Turns.Count - 1);
        Node last = _turns.GetChild(_turns.GetChildCount() - 1);
        _turns.RemoveChild(last);
        last.QueueFree();
        _follow = true;
        Answer(p);
    }

    /// <summary>What went wrong and what to do about it, without a stack of library words.</summary>
    private static string Explain(IChatProvider p, Exception ex)
    {
        string url = p is OllamaProvider o ? o.BaseUrl : p is OpenAiCompatProvider c ? c.BaseUrl : "";
        return ex switch
        {
            HttpRequestException when p is OllamaProvider => $"Ollama is not answering at {url}. Start Ollama, then try again.",
            HttpRequestException => $"{p.Name} is not answering at {url}. Check that the server is running and the address is right.",
            OperationCanceledException => $"{p.Name} did not answer in time.",
            TimeoutException when ex.Message.StartsWith("no data", StringComparison.Ordinal) => $"{p.Name} went quiet ({ex.Message}). A large model can take this long to load; try again.",
            TimeoutException when p is HttpChatProvider => $"{p.Name} did not answer in time at {url}.",
            IOException when ex.Message.StartsWith("HTTP 401", StringComparison.Ordinal) || ex.Message.StartsWith("HTTP 403", StringComparison.Ordinal) => $"{p.Name} refused the key. Check it under Models and services. ({ex.Message})",
            IOException when ex.Message.StartsWith("HTTP 429", StringComparison.Ordinal) => $"{p.Name} says its limit is reached. Wait, or choose another model. ({ex.Message})",
            _ when NoTools(ex) => $"{p.Model} cannot use editor tools.",
            _ => ex.Message,
        };
    }

    private static bool NoTools(Exception ex) => ex?.Message.Contains("does not support tools", StringComparison.OrdinalIgnoreCase) == true;

    private (string, Action)? FixFor(IChatProvider p, Exception ex)
    {
        if (ex == null) return null;
        if (p is AcpChatProvider agent && agent.Models.Choices.Count > 0 &&
            ex.Message.Contains("model", StringComparison.OrdinalIgnoreCase)) return ("Choose another model", OpenModelMenu);
        if (NoTools(ex)) return ("Answer without editor tools", () => { ToolsEnabled = false; Remember(); RetryLast(); });
        return p is AcpChatProvider ? ("Open setup", () => OpenPage?.Invoke("Setup")) : ("Choose another model", OpenModelMenu);
    }

    /// <summary>Stops the answer that is streaming; what arrived stays.</summary>
    public void Stop()
    {
        // For an agent the token also reaches session/cancel (AcpChatProvider.StreamAsync).
        _run?.Cancel.Cancel();
    }

    // --- chats ---------------------------------------------------------------------------------------------

    /// <summary>Leaves this chat (it stays in the history) and starts an empty one.</summary>
    public void NewChat() => Show(new AiConversation());

    /// <summary>Opens a chat from the history.</summary>
    internal bool OpenChat(string id)
    {
        if (id == _chat.Id) return true;
        if (_hub.Chats.Load(id) is not { } chat) return false;
        if (chat.Turns.LastOrDefault()?.Role == "user")
            chat.Turns.Add(new ChatTurn { Role = "assistant", Error = "This question was not answered: the editor closed first." });
        Show(chat);
        return true;
    }

    private void Show(AiConversation chat)
    {
        // The old answer ends on its own, in its own chat.
        Stop();
        _run = null;
        _chat = chat;
        LastError = null;
        LastRefusal = null;
        HideNotice();
        _composer.SetBusy(false);
        DrawChat();
        Changed?.Invoke();
        if (IsVisibleInTree()) _composer.Text.GrabFocus();
    }

    private void Save(AiConversation chat)
    {
        chat.Updated = DateTime.UtcNow;
        if (_hub.Chats?.Save(chat) is { } why) GD.PushWarning($"[GUO editor] this chat could not be kept: {why}");
    }

    // --- drawing -------------------------------------------------------------------------------------------

    private void DrawChat()
    {
        AiUi.Clear(_turns);
        foreach (ChatTurn t in _chat.Turns) AddView(AiTurnView.For(t));
        LastAnswerView()?.SetRetry(RetryLast);
        _follow = true;
        DrawEmpty(force: true);
    }

    private void AddView(AiTurnView view) => _turns.AddChild(view);

    private AiTurnView LastAnswerView() => _turns.GetChildCount() > 0 && _turns.GetChild(_turns.GetChildCount() - 1) is AiTurnView { Turn.Role: "assistant" } v ? v : null;

    /// <summary>What an empty chat says: how to begin, or that nothing can answer yet.</summary>
    private void DrawEmpty(bool force = false)
    {
        string want = _chat.Turns.Count > 0 ? "" : !_checked && !Configured ? "wait" : !Configured && !_models.ContainsKey("ollama") ? "wait"
            : !Configured ? "setup" : LastError != null && Current is HttpChatProvider ? "down " + LastError : "start";
        if (!force && want == _emptyShown) return;
        _emptyShown = want;
        _empty?.QueueFree();
        _empty = null;
        _spritesMissing = false;
        _composer.Visible = want != "setup";
        if (want is "" or "wait") return;

        var center = new VBoxContainer { Name = "Empty", SizeFlagsVertical = SizeFlags.ExpandFill, SizeFlagsHorizontal = SizeFlags.ExpandFill, Alignment = BoxContainer.AlignmentMode.Center };
        center.AddThemeConstantOverride("separation", AiUi.Px(8));
        _empty = center;
        _page.AddChild(center);
        if (want == "setup") DrawSetup(center);
        else if (want == "start") DrawStarters(center);
        else DrawDown(center);
    }

    private void DrawSetup(VBoxContainer into)
    {
        var sigil = new TextureRect
        {
            Texture = GD.Load<Texture2D>("res://icon.png"), CustomMinimumSize = new Vector2(AiUi.Px(56), AiUi.Px(56)), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, TextureFilter = TextureFilterEnum.LinearWithMipmaps, SizeFlagsHorizontal = SizeFlags.ShrinkBegin,
        };
        into.AddChild(sigil);
        AgentPreset found = AgentCatalog.Presets.FirstOrDefault(a => a.Id is "claude" or "codex" or "opencode" or "antigravity" && a.Find() != null);
        into.AddChild(AiUi.Heading("Ask about the map, an item or your code"));
        into.AddChild(AiUi.Words(found != null
            ? $"{found.Name} is installed. Connect it to use the plan you already have. Nothing is sent until you press Send."
            : "Use the Claude, ChatGPT, Google or OpenCode plan you already have, or a model on this computer. Nothing is sent until you press Send.", muted: true));
        var gap = new Control { CustomMinimumSize = new Vector2(0, AiUi.Px(2)) };
        into.AddChild(gap);
        Button main = AiUi.TextButton(found != null ? "Connect " + found.Name : "Set up an assistant", () => OpenPage?.Invoke(found != null ? "Setup:" + found.Id : "Setup"));
        AiUi.MakePrimary(main);
        main.SizeFlagsHorizontal = SizeFlags.ShrinkBegin;
        into.AddChild(main);
        var other = new LinkButton { Text = "Use my own server or API key", SizeFlagsHorizontal = SizeFlags.ShrinkBegin, FocusMode = FocusModeEnum.All };
        other.AddThemeFontSizeOverride("font_size", AiUi.SmallSize);
        other.Pressed += () => OpenPage?.Invoke("Services");
        into.AddChild(other);
    }

    private void DrawDown(VBoxContainer into)
    {
        into.AddChild(AiUi.Heading(LastError));
        HFlowContainer row = AiUi.Flow(6);
        into.AddChild(row);
        row.AddChild(AiUi.TextButton("Try again", () => _ = RefreshModelsAsync()));
        row.AddChild(AiUi.TextButton("Choose another model", OpenModelMenu));
    }

    private void DrawStarters(VBoxContainer into)
    {
        into.AddChild(AiUi.Heading("What are you building?"));
        into.AddChild(AiUi.Words("Pick a question to edit, or write your own.", muted: true));
        into.AddChild(new Control { CustomMinimumSize = new Vector2(0, AiUi.Px(2)) });
        foreach (var (item, title, detail, question, kind) in new[]
        {
            (0x0E75, "Explain the selected item", "Its flags, layer and size", "What is this item? Explain its tiledata flags, and what a shard would use it for.", "asset"),
            (0x14EC, "Check this map cell", "What stands here, and can you walk on it?", "What is on this cell? Can a player walk here, and if not, what blocks it?", "cell"),
            (0x0E41, "Script an item for the shard", "A ModernUO item in C#", "Write a ModernUO item script for a locked treasure chest that refills every 30 minutes. Keep it short and say where the file goes.", null),
            (0x0FF1, "Name a town and its shops", "Names and a line of lore each", "Suggest a name for a small mining town in the mountains, and names for its inn, smithy, bank and healer. Give each one line of lore in the style of Ultima.", null),
        })
        {
            Image art = _hub.Sprite?.Invoke(item);
            if (art == null) _spritesMissing = true;
            Control picture = art != null ? AiComposer.Sprite(art, 44) : new Control { CustomMinimumSize = new Vector2(AiUi.Px(44), AiUi.Px(44)) };
            into.AddChild(AiUi.Card(title, detail, picture, () => Begin(question, kind), quiet: false));
        }
    }

    /// <summary>Puts a starter question in the box with what it is about; the user still sends it.</summary>
    private void Begin(string question, string kind)
    {
        if (kind != null && _hub.Sources?.Invoke().FirstOrDefault(s => s.Kind == kind) is { } source) Take(source);
        else if (kind != null) Notice(kind == "asset" ? "Select an item in the Assets tab, then add it with +." : "Point at a cell in the World tab, then add it with +.", false);
        _composer.Text.Text = question;
        _composer.Text.EmitSignal(TextEdit.SignalName.TextChanged);
        _composer.Text.SetCaretLine(_composer.Text.GetLineCount() - 1);
        _composer.Text.SetCaretColumn(question.Length);
        _composer.Text.GrabFocus();
    }

    /// <summary>A line above the box about something that is not part of the conversation.</summary>
    private void Notice(string text, bool error, params (string Label, Action Run)[] actions)
    {
        if (error) LastError = text;
        AiUi.Clear(_notice);
        _notice.AddThemeStyleboxOverride("panel", AiUi.Box(error ? AiUi.Base.Lerp(AiUi.Warning, 0.14f) : AiUi.Raised(0.06f), 6, 10, 7));
        VBoxContainer column = AiUi.Column(6);
        _notice.AddChild(column);
        HBoxContainer top = AiUi.Row(4);
        column.AddChild(top);
        top.AddChild(AiUi.Words(text));
        Button close = AiUi.IconButton("GuiClose", "Dismiss", HideNotice);
        close.SizeFlagsVertical = SizeFlags.ShrinkBegin;
        top.AddChild(close);
        if (actions.Length > 0)
        {
            HFlowContainer row = AiUi.Flow(6);
            column.AddChild(row);
            foreach (var (label, run) in actions) row.AddChild(AiUi.TextButton(label, () => { HideNotice(); run(); }));
        }

        _notice.Visible = true;
    }

    private void HideNotice()
    {
        if (_notice != null) _notice.Visible = false;
    }

    /// <summary>Shows text that no model wrote, as an answer (the editor tour shows direct tool results this way).</summary>
    internal void ShowDirect(string title, string text)
    {
        AiUi.Clear(_turns);
        var turn = new ChatTurn { Role = "assistant", Model = title };
        turn.Parts.Add(new ChatPart());
        turn.Parts[0].Text.Append(text);
        AddView(AiTurnView.For(turn));
        _empty?.QueueFree();
        _empty = null;
        _emptyShown = null;
    }

    /// <summary>Shows a prepared conversation without asking anyone (screen captures).</summary>
    internal void ShowPrepared(AiConversation chat) => Show(chat);

    // --- scrolling -----------------------------------------------------------------------------------------

    private bool AtEnd => _scroll.GetVScrollBar() is var b && b.Value >= b.MaxValue - b.Page - AiUi.Px(12);

    /// <summary>The user moved: follow the answer only from the end.</summary>
    private void ReadFollow()
    {
        _follow = AtEnd;
        _latest.Visible = !_follow && _chat.Turns.Count > 0;
    }

    /// <summary>The conversation grew: stay at the end if the user was there, and never move them otherwise.</summary>
    private void KeepUp()
    {
        VScrollBar b = _scroll.GetVScrollBar();
        if (_follow) b.Value = b.MaxValue;
        _latest.Visible = !_follow && !AtEnd && _chat.Turns.Count > 0;
    }

    internal void JumpToLatest()
    {
        _follow = true;
        KeepUp();
        _composer.Text.GrabFocus();
    }

    private void ScrollPage(int direction)
    {
        VScrollBar b = _scroll.GetVScrollBar();
        b.Value += direction * b.Page * 0.85;
    }

    /// <summary>In a wide or floating panel the text keeps a readable width.</summary>
    private void FitColumn()
    {
        int side = Math.Max(AiUi.Px(12), (int)((_body.Size.X - AiUi.Px(WidestColumn)) / 2));
        AiUi.SetMargin(_page, side, AiUi.Px(10));
        AiUi.SetMargin(_foot, Math.Max(AiUi.Px(8), side - AiUi.Px(2)), AiUi.Px(8));
    }

    /// <summary>Releases what the chat holds: the stream, the HTTP clients.</summary>
    public void Shutdown()
    {
        _run?.Cancel.Cancel();
        if (_run != null) Save(_run.Chat);
        foreach (IChatProvider p in _providers.Concat(_retired)) (p as IDisposable)?.Dispose();
        _providers.Clear();
        _retired.Clear();
        _run = null;
    }
}
#endif
