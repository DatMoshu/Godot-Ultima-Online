#if TOOLS
namespace GUO.Editor;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Godot;

/// <summary>
/// The map maker tab (ADR-0030): land shape or drawing, size, seed and sliders on the left; the map, what the checker
/// found, and Export on the right. The work is done by tools/mapgen/run.py; this only shows it.
/// </summary>
[Tool]
public partial class MapGenView : VBoxContainer
{
    public const string TabName = "MapGen";

    /// <summary>Opens a world project in the World tab and shows a cell there: (root, facet, x, y).</summary>
    public Action<string, int, int, int> OpenInWorld;

    private static readonly (string Id, string Label, string Tip)[] Lands =
    {
        ("island", "Island", "One main island with bays, a second land mass and scattered islets."),
        ("continent", "Continent", "One large land mass that nearly fills the map, with a desert."),
        ("two_continents", "Two continents", "Two continents facing each other across a winding strait."),
        ("inland_sea", "Inland sea", "A broad land around a large sea with two ways out to the ocean."),
        ("peninsula", "Peninsula", "A mainland with a long hooked peninsula round a sheltered sound."),
        ("fjords", "Fjords", "High country cut by a long sea inlet with side arms."),
        ("archipelago", "Islands", "Several islands, island chains and islets in open sea."),
        (Drawing, "From a drawing", "Your own picture: light is land, dark is sea."),
    };

    private const string Drawing = "drawing";

    private static readonly (string Id, string Label)[] Edges = { ("sea", "Sea all round"), ("open", "Land may run off the map") };

    private static readonly (string Id, string Label)[] Snows = { ("north", "Snow in the north"), ("south", "Snow in the south"), ("both", "Snow at both ends"), ("none", "Snow on high peaks only") };

    private static readonly (int W, int H, string Note)[] Sizes =
    {
        (512, 512, "about 10 seconds"), (1024, 1024, "about 30 seconds"), (1536, 1024, "about 45 seconds"),
        (2048, 2048, "about 2 minutes"), (4096, 4096, "about 7 minutes, needs 5 GB of memory"), (7168, 4096, "about 11 minutes, needs 7 GB of memory"),
    };

    private static readonly (string Id, string Label, string Low, string High)[] Sliders =
    {
        ("sea", "Sea", "little", "much"), ("coast", "Coast", "calm", "ragged"), ("mountains", "Mountains", "flat", "many"), ("rivers", "Rivers", "none", "many"), ("forest", "Forest", "open", "wooded"),
        ("warmth", "Climate", "cold", "hot"), ("beaches", "Beaches", "none", "everywhere"), ("roads", "Roads", "none", "many"), ("towns", "Towns", "none", "large"),
    };

    private readonly Dictionary<string, HSlider> _sliders = new();
    private readonly List<string> _recentRuns = new();
    private readonly Random _random = new();
    private OptionButton _size, _land, _edge, _snow;
    private SegmentedChoice _look;
    private Button _pickDrawing;
    private EditorFileDialog _drawingDialog;
    private string _drawing = "";
    private LineEdit _seed;
    private Button _generate, _cancel, _export, _openWorld, _openFolder, _roll, _reset;
    private MenuButton _recent;
    private TextureRect _preview;
    private Label _title, _cell, _empty, _status, _stale;
    private ItemList _problems;
    private ProgressBar _progress;
    private CancellationTokenSource _cancelSource;
    private readonly List<Vector2I> _problemCells = new();
    private bool _busy;
    private volatile bool _retired;
    private string _shownSettings;
    private Vector2I _mapSize;

    /// <summary>The finished map being shown, its hash, and the world project its export wrote.</summary>
    public string LastRun { get; private set; }
    internal string ResultHash { get; private set; }
    internal string LastWorld { get; private set; }
    internal bool Busy => _busy;
    internal bool PreviewShown => _preview.Texture != null;
    internal bool StaleShown => _stale.Visible;
    internal bool OpenWorldEnabled => !_openWorld.Disabled;
    internal string StatusText => _status.Text;
    internal int SliderCount => _sliders.Count;

    public MapGenView()
    {
        Name = "MapGenView";
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;
        Visible = false;
        AddChild(new Label { Text = "Map maker", ThemeTypeVariation = "HeaderLarge" });
        var split = new HSplitContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        split.AddChild(BuildSettings());
        split.AddChild(BuildResult());
        AddChild(split);
        SetBusy(false, "Choose a land shape and press Generate.");
    }

    private Control BuildSettings()
    {
        var scroll = new ScrollContainer { CustomMinimumSize = new Vector2(280, 0), HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true };
        var col = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        scroll.AddChild(col);

        col.AddChild(Heading("Land"));
        _land = Choice("Land shape", Lands.Select(l => l.Label));
        for (int i = 0; i < Lands.Length; i++) _land.SetItemTooltip(i, Lands[i].Tip);
        _land.ItemSelected += _ => { _pickDrawing.Visible = LandId == Drawing; UpdateStale(); };
        col.AddChild(_land);
        _pickDrawing = new Button { Text = "Choose a picture...", Visible = false, ClipText = true, TooltipText = "Light is land, dark is sea. The picture is stretched to the map size." };
        _pickDrawing.Pressed += PickDrawing;
        col.AddChild(_pickDrawing);
        _edge = Choice("Map border", Edges.Select(e => e.Label));
        col.AddChild(_edge);
        _snow = Choice("Snow", Snows.Select(s => s.Label));
        col.AddChild(_snow);

        col.AddChild(Heading("Size"));
        _size = new OptionButton { FitToLongestItem = false, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis, TooltipText = "In tiles. Start small to find a seed you like." };
        foreach (var (w, h, note) in Sizes) _size.AddItem($"{w} x {h}  ({note})");
        _size.Select(1);
        _size.ItemSelected += _ => UpdateStale();
        col.AddChild(_size);

        col.AddChild(Heading("Seed"));
        var row = new HBoxContainer();
        _seed = new LineEdit { Text = "1", SizeFlagsHorizontal = SizeFlags.ExpandFill, AccessibilityName = "Seed", TooltipText = "Any whole number. The same seed and settings always make the same map." };
        _seed.TextChanged += _ => UpdateStale();
        _roll = new Button { Text = "Roll", TooltipText = "A new random seed" };
        _roll.Pressed += () => { _seed.Text = _random.Next(1, int.MaxValue).ToString(CultureInfo.InvariantCulture); UpdateStale(); };
        row.AddChild(_seed);
        row.AddChild(_roll);
        col.AddChild(row);

        foreach (var (id, label, low, high) in Sliders)
        {
            col.AddChild(Heading(label));
            var line = new HBoxContainer();
            var slider = new HSlider { MinValue = 0, MaxValue = 100, Step = 1, Value = 50, SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ShrinkCenter,
                AccessibilityName = label, TooltipText = $"{label}: {low} to {high}. The middle is normal." };
            slider.ValueChanged += _ => UpdateStale();
            _sliders[id] = slider;
            line.AddChild(new Label { Text = low, CustomMinimumSize = new Vector2(48, 0) });
            line.AddChild(slider);
            line.AddChild(new Label { Text = high, CustomMinimumSize = new Vector2(76, 0) });
            col.AddChild(line);
        }
        _reset = new Button { Text = "All sliders to the middle", SizeFlagsHorizontal = SizeFlags.ShrinkBegin };
        _reset.Pressed += () => { foreach (HSlider s in _sliders.Values) s.Value = 50; };
        col.AddChild(_reset);
        return scroll;
    }

    private OptionButton Choice(string name, IEnumerable<string> labels)
    {
        var choice = new OptionButton { FitToLongestItem = false, SizeFlagsHorizontal = SizeFlags.ExpandFill, AccessibilityName = name, TooltipText = name };
        foreach (string label in labels) choice.AddItem(label);
        choice.Select(0);
        choice.ItemSelected += _ => UpdateStale();
        return choice;
    }

    private string LandId => Lands[_land.Selected].Id;

    private void PickDrawing()
    {
        if (_drawingDialog == null)
        {
            _drawingDialog = new EditorFileDialog { FileMode = EditorFileDialog.FileModeEnum.OpenFile, Access = EditorFileDialog.AccessEnum.Filesystem, Title = "Choose a picture of the land" };
            _drawingDialog.AddFilter("*.png, *.jpg, *.jpeg, *.bmp, *.webp", "Pictures");
            _drawingDialog.FileSelected += SetDrawing;
            AddChild(_drawingDialog);
        }
        _drawingDialog.PopupCenteredRatio(0.6f);
    }

    internal void SetDrawing(string path)
    {
        _drawing = path;
        _pickDrawing.Text = Path.GetFileName(path);
        UpdateStale();
    }

    private Control BuildResult()
    {
        var col = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        var actions = new HFlowContainer();
        _generate = Action("Generate", "Make a map from these settings", () => _ = GenerateAsync());
        _cancel = Action("Cancel", "Stop; nothing half made is kept", () => _cancelSource?.Cancel());
        _export = Action("Export", "Write the client's map files and a world project for the World tab", () => _ = ExportAsync());
        _openWorld = Action("Open in UO World", "Show the exported map in the World tab", () => OpenAt(_mapSize / 2));
        _openFolder = Action("Open folder", "The map's folder: preview, checks, map files and exports", () => OS.ShellOpen(LastRun));
        _recent = new MenuButton { Text = "Earlier maps", Flat = false, TooltipText = "Show a map you made before" };
        _recent.AboutToPopup += FillRecent;
        _recent.GetPopup().IdPressed += id => { if (id >= 0 && id < _recentRuns.Count) ShowRun(_recentRuns[(int)id]); };
        foreach (Control c in new Control[] { _generate, _cancel, _export, _openWorld, _openFolder, _recent }) actions.AddChild(c);
        col.AddChild(actions);

        _status = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        _progress = new ProgressBar { ShowPercentage = false, Indeterminate = true, CustomMinimumSize = new Vector2(0, 5) };
        _stale = new Label { Text = "The settings have changed since this map was made.", Visible = false };
        _stale.AddThemeColorOverride("font_color", new Color(1f, 0.75f, 0.3f));
        var head = new HBoxContainer();
        _title = new Label { SizeFlagsHorizontal = SizeFlags.ExpandFill, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis };
        _cell = new Label();
        head.AddChild(_title);
        _look = new SegmentedChoice { GroupName = "Picture", Visible = false, TooltipText = "Shaded shows the shape of the land. Tile colours are the client's own map colours." };
        _look.AddItem("Shaded");
        _look.AddItem("Tile colours");
        _look.Select(0);
        _look.ItemSelected += _ => { if (LastRun != null) ShowPicture(); };
        head.AddChild(_look);
        head.AddChild(_cell);
        _empty = new Label { Text = "No map yet.", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, SizeFlagsVertical = SizeFlags.ExpandFill };
        _preview = new TextureRect
        {
            Visible = false, SizeFlagsVertical = SizeFlags.ExpandFill, SizeFlagsHorizontal = SizeFlags.ExpandFill,
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            TextureFilter = TextureFilterEnum.Nearest, MouseFilter = MouseFilterEnum.Stop, // rule 7: never filter pixel art
            TooltipText = "After Export, click a spot to see it in the World tab.",
        };
        _preview.GuiInput += OnPreviewInput;
        _preview.MouseExited += () => _cell.Text = "";
        _problems = new ItemList { Visible = false, CustomMinimumSize = new Vector2(0, 90), AccessibilityName = "What the checker found", TooltipText = "After Export, double-click a line to see the first spot in the World tab." };
        _problems.ItemActivated += i => OpenAt(_problemCells[(int)i]);
        foreach (Control c in new Control[] { _status, _progress, _stale, head, _empty, _preview, _problems }) col.AddChild(c);
        return col;
    }

    private static Button Action(string text, string tip, Action pressed)
    {
        var button = new Button { Text = text, TooltipText = tip };
        button.Pressed += pressed;
        return button;
    }

    private static Label Heading(string text) => new() { Text = text, ThemeTypeVariation = "HeaderSmall" };

    /// <summary>The command line for the settings shown; without a folder it only names the settings.</summary>
    public List<string> BuildRunArgs(string outDir)
    {
        var (w, h, _) = Sizes[_size.Selected];
        var args = new List<string> { "generate" };
        args.AddRange(LandId == Drawing ? new[] { "--drawing", _drawing } : new[] { "--land", LandId });
        args.AddRange(new[] { "--edge", Edges[_edge.Selected].Id, "--snow", Snows[_snow.Selected].Id, "--size", $"{w}x{h}", "--seed", _seed.Text.Trim() });
        foreach (var (id, _, _, _) in Sliders) args.AddRange(new[] { $"--{id}", ((int)_sliders[id].Value).ToString(CultureInfo.InvariantCulture) });
        if (outDir != null) args.AddRange(new[] { "--out", outDir });
        return args;
    }

    /// <summary>Sets the controls (for the smoke check and the tour).</summary>
    internal void Choose(string land, int width, long seed)
    {
        _land.Select(Array.FindIndex(Lands, l => l.Id == land));
        _pickDrawing.Visible = LandId == Drawing;
        _size.Select(Array.FindIndex(Sizes, s => s.W == width));
        _seed.Text = seed.ToString(CultureInfo.InvariantCulture);
        UpdateStale();
    }

    internal void SetSlider(string id, int value) => _sliders[id].Value = value;

    private string Settings() => string.Join(" ", BuildRunArgs(null));

    private void UpdateStale()
    {
        if (_stale != null) _stale.Visible = _shownSettings != null && Settings() != _shownSettings;
    }

    internal async Task GenerateAsync()
    {
        if (_busy) return;
        if (!long.TryParse(_seed.Text.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long seed))
        {
            _status.Text = "The seed must be a whole number.";
            _seed.GrabFocus();
            return;
        }
        if (LandId == Drawing && !File.Exists(_drawing))
        {
            _status.Text = "Choose a picture first.";
            _pickDrawing.GrabFocus();
            return;
        }
        string run = MapGenCli.NewRunDir(LandId, seed), settings = Settings();
        var (done, error) = await RunAsync(BuildRunArgs(run), "Starting…");
        SetBusy(false, error);
        if (done == null || !ShowRun(run)) return;
        _shownSettings = settings;
        UpdateStale();
    }

    internal async Task ExportAsync()
    {
        if (_busy || LastRun == null) return;
        string run = LastRun, world = MapGenCli.NewWorldProjectDir(run), files = MapGenCli.Fresh(Path.Combine(run, "export"));
        var (done, error) = await RunAsync(new List<string> { "export", "--run", run, "--out", files, "--project", world }, "Exporting…");
        if (done != null) LastWorld = world;
        SetBusy(false, done == null ? error : $"Exported to {files}. Open it in UO World, or point a client at its files_override.txt.");
    }

    private async Task<(JsonElement? Done, string Error)> RunAsync(List<string> args, string first)
    {
        _cancelSource = new CancellationTokenSource();
        SetBusy(true, first);
        JsonElement? done = null;
        string error = null, lastLine = "";
        int code = await MapGenCli.RunAsync(args, j =>
        {
            string kind = j.ValueKind == JsonValueKind.Object && j.TryGetProperty("event", out var e) ? e.GetString() : "";
            if (kind == "done") done = j;
            else if (kind == "error") error = j.GetProperty("message").GetString();
            else if (kind == "progress") { string text = j.GetProperty("message").GetString(); OnUi(() => { if (_busy) _status.Text = text + "…"; }); }
        }, line => lastLine = line, _cancelSource.Token);
        _cancelSource.Dispose();
        _cancelSource = null;
        if (code == 0 && done != null) return (done, null);
        return (null, code == -1 ? "Cancelled." : error ?? $"It stopped with an error: {lastLine}");
    }

    /// <summary>Shows a finished map from its folder; false when the folder does not hold one.</summary>
    internal bool ShowRun(string run)
    {
        try
        {
            using var made = JsonDocument.Parse(File.ReadAllText(Path.Combine(run, "run.json")));
            using var check = JsonDocument.Parse(File.ReadAllText(Path.Combine(run, "check.json")));
            if (!File.Exists(Path.Combine(run, "preview.png"))) throw new IOException("preview.png is missing");
            var r = made.RootElement;
            _mapSize = new Vector2I(r.GetProperty("size")[0].GetInt32(), r.GetProperty("size")[1].GetInt32());
            LastRun = run;
            ResultHash = r.GetProperty("hash").GetString();
            LastWorld = MapGenCli.FindWorldProject(run, ResultHash);
            _shownSettings = null;
            ShowPicture();
            _preview.Show();
            _empty.Hide();
            _title.Text = $"{Lands.First(l => l.Id == r.GetProperty("land").GetString()).Label}, {_mapSize.X} x {_mapSize.Y}, seed {r.GetProperty("seed").GetString()}: "
                + $"{r.GetProperty("roads").GetInt32()} roads, {r.GetProperty("bridges").GetInt32()} bridges" + (r.TryGetProperty("buildings", out var b) ? $", {r.GetProperty("towns").GetInt32()} towns, {b.GetInt32()} buildings" : "");
            ShowProblems(check.RootElement);
            UpdateStale();
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            SetBusy(false, $"That map could not be shown: {e.Message}");
            return false;
        }
    }

    /// <summary>The shaded picture or the tile colours; maps made before the shaded one existed only have the second.</summary>
    private void ShowPicture()
    {
        string shaded = Path.Combine(LastRun, "relief.png");
        bool both = File.Exists(shaded);
        _look.Visible = both;
        using Image image = Image.LoadFromFile(both && _look.Selected == 0 ? shaded : Path.Combine(LastRun, "preview.png"));
        if (image == null || image.IsEmpty()) throw new IOException("the map's picture could not be read");
        _preview.Texture = ImageTexture.CreateFromImage(image);
    }

    private void ShowProblems(JsonElement check)
    {
        _problems.Clear();
        _problemCells.Clear();
        int spots = 0;
        foreach (var p in check.GetProperty("problems").EnumerateArray())
        {
            int count = p.GetProperty("count").GetInt32();
            var at = p.GetProperty("at")[0];
            _problemCells.Add(new Vector2I(at[0].GetInt32(), at[1].GetInt32()));
            _problems.AddItem($"{count} x {p.GetProperty("check").GetString()}, first at {_problemCells[^1].X}, {_problemCells[^1].Y}");
            spots += count;
        }
        _problems.Visible = spots > 0;
        SetBusy(false, spots == 0 ? "Done. The checker found nothing wrong." : $"Done. The checker found {spots} spots to look at.");
    }

    private void FillRecent()
    {
        PopupMenu menu = _recent.GetPopup();
        menu.Clear();
        _recentRuns.Clear();
        if (Directory.Exists(MapGenCli.RunsRoot))
            _recentRuns.AddRange(Directory.GetDirectories(MapGenCli.RunsRoot).Where(d => File.Exists(Path.Combine(d, "run.json")))
                .OrderByDescending(Directory.GetCreationTimeUtc).Take(15));
        for (int i = 0; i < _recentRuns.Count; i++) menu.AddItem(Path.GetFileName(_recentRuns[i]), i);
        if (_recentRuns.Count > 0) return;
        menu.AddItem("None yet", 0);
        menu.SetItemDisabled(0, true);
    }

    private void OpenAt(Vector2I cell)
    {
        if (!_busy && LastWorld != null) OpenInWorld?.Invoke(LastWorld, 0, cell.X, cell.Y);
        else if (!_busy) _status.Text = "Press Export first; then the World tab can show it.";
    }

    private void OnPreviewInput(InputEvent e)
    {
        if (_preview.Texture == null || e is not InputEventMouse m) return;
        // The picture is centred and scaled to fit, one pixel per tile.
        float scale = Math.Min(_preview.Size.X / _mapSize.X, _preview.Size.Y / _mapSize.Y);
        Vector2 at = (m.Position - (_preview.Size - (Vector2)_mapSize * scale) / 2) / scale;
        bool inside = at.X >= 0 && at.Y >= 0 && at.X < _mapSize.X && at.Y < _mapSize.Y;
        _cell.Text = inside ? $"{(int)at.X}, {(int)at.Y}" : "";
        if (inside && e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left }) OpenAt((Vector2I)at);
    }

    private void SetBusy(bool busy, string status)
    {
        _busy = busy;
        _generate.Disabled = _roll.Disabled = _reset.Disabled = _recent.Disabled = busy;
        _cancel.Disabled = !busy;
        _export.Disabled = busy || LastRun == null || LastWorld != null;
        _openWorld.Disabled = busy || LastWorld == null || OpenInWorld == null;
        _openFolder.Disabled = LastRun == null;
        _progress.Visible = busy;
        _status.Text = status ?? "";
    }

    private void OnUi(Action action) => Callable.From(() => { if (!_retired) action(); }).CallDeferred();

    /// <summary>The plugin is going away: stop a running map and touch no control again.</summary>
    public void Shutdown()
    {
        _retired = true;
        _cancelSource?.Cancel();
    }
}
#endif
