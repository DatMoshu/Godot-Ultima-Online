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
/// The map maker tab (ADR-0030). The settings stand on the left; the map fills the rest: zoom in, pick a place, walk there in the World
/// tab. The work is done by tools/mapgen/run.py; this only shows it.
/// </summary>
[Tool]
public partial class MapGenView : HBoxContainer
{
    public const string TabName = "MapGen";

    /// <summary>Opens a world project in the World tab and shows a cell there: (root, facet, x, y).</summary>
    public Action<string, int, int, int> OpenInWorld;

    /// <summary>Shows a finished map in the World tab without a project: (map folder, title, size, cell).</summary>
    public Action<string, string, Vector2I, Vector2I> WalkInWorld;

    private const string Drawing = "drawing";

    private static readonly (string Id, string Label, string Tip)[] Lands =
    {
        ("island", "Island", "One main island with bays, a second land mass and scattered islets."),
        ("continent", "Continent", "One large land mass that nearly fills the map, with a desert."),
        ("two_continents", "Two continents", "Two continents facing each other across a winding strait."),
        ("inland_sea", "Inland sea", "A broad land around a large sea with two ways out to the ocean."),
        ("peninsula", "Peninsula", "A mainland with a long hooked peninsula round a sheltered sound."),
        ("fjords", "Fjords", "High country cut by a long sea inlet with side arms."),
        ("archipelago", "Islands", "Several islands, island chains and islets in open sea."),
        (Drawing, "Draw your own", "Paint the land by hand, or start from a picture."),
    };

    private static readonly (string Id, string Label)[] Edges = { ("sea", "Sea all round"), ("open", "Land may run off the map") };

    private static readonly (string Id, string Label)[] Snows = { ("north", "Snow in the north"), ("south", "Snow in the south"), ("both", "Snow at both ends"), ("none", "Snow on high peaks only") };

    private static readonly (int W, int H, string Name, string Time)[] Sizes =
    {
        (512, 512, "Tiny", "10 seconds"), (1024, 1024, "Small", "25 seconds"), (1536, 1024, "Medium", "35 seconds"),
        (2048, 2048, "Large", "2 minutes"), (4096, 4096, "Huge", "7 minutes, 5 GB of memory"), (7168, 4096, "Britannia", "11 minutes, 7 GB of memory"),
    };

    private static readonly (string Id, string Label, string Low, string High, string Group)[] Sliders =
    {
        ("sea", "Sea", "little", "much", "Land"), ("coast", "Coast", "calm", "ragged", "Land"), ("mountains", "Mountains", "flat", "many", "Land"),
        ("rivers", "Rivers", "none", "many", "Nature"), ("forest", "Forest", "open", "wooded", "Nature"), ("warmth", "Climate", "cold", "hot", "Nature"), ("beaches", "Beaches", "none", "everywhere", "Nature"),
        ("roads", "Roads", "none", "many", "Towns and roads"), ("towns", "Towns", "none", "large", "Towns and roads"),
    };

    private readonly Dictionary<string, HSlider> _sliders = new();
    private readonly List<Button> _landButtons = new();
    private readonly List<string> _recentRuns = new();
    private readonly List<(Vector2I At, string What)> _problemCells = new();
    private readonly Random _random = new();
    private OptionButton _size, _edge, _snow;
    private LineEdit _seed;
    private Button _generate, _cancel, _roll, _reset, _walk, _placesToggle;
    private MenuButton _more;
    private MapGenCanvas _canvas;
    private MapGenDrawing _board;
    private Control _empty, _progressCard, _mapTools, _titleCard, _side;
    private TextureRect _example;
    private Label _exampleText;
    private SegmentedChoice _look, _stage;
    private Label _title, _cell, _status, _stale, _working, _zoomLabel;
    private ItemList _places, _problems;
    private FoldableContainer _problemFold;
    private ProgressBar _progress;
    private HBoxContainer _strip;
    private ScrollContainer _stripScroll;
    private readonly ButtonGroup _stripGroup = new();
    private List<MapPlace> _placeList = new();
    private CancellationTokenSource _cancelSource;
    private bool _busy, _placesWanted = true;
    private volatile bool _retired;
    private string _shownSettings;
    private int _land;
    private Vector2I _mapSize;

    /// <summary>The finished map being shown, its hash, and the world project its export wrote.</summary>
    public string LastRun { get; private set; }
    internal string ResultHash { get; private set; }
    internal string LastWorld { get; private set; }
    internal bool Busy => _busy;
    internal bool PreviewShown => _canvas.HasMap && _canvas.Visible;
    internal bool StaleShown => _stale.Visible;
    internal bool OpenWorldEnabled => LastWorld != null && OpenInWorld != null && !_busy;
    internal string StatusText => _status.Text;
    internal int SliderCount => _sliders.Count;
    internal int PlaceCount => _placeList.Count;
    internal MapGenCanvas Canvas => _canvas;
    internal MapPlace FirstPlace => _placeList.FirstOrDefault();
    internal MapGenDrawing Board => _board;

    private static float Scaled(float v) => v * EditorInterface.Singleton.GetEditorScale();

    public MapGenView()
    {
        Name = "MapGenView";
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        Visible = false;
        AddThemeConstantOverride("separation", 0);
        AddChild(BuildSettings());
        AddChild(BuildStage());
        PickLand(0);
        SetBusy(false, "");
        VisibilityChanged += () => { if (IsVisibleInTree() && _strip.GetChildCount() == 0) FillStrip(); };
    }

    // ---------------------------------------------------------------- the settings

    private Control BuildSettings()
    {
        var panel = new PanelContainer { CustomMinimumSize = new Vector2(Scaled(310), 0) };
        var outer = new VBoxContainer();
        panel.AddChild(Margin(outer, 12, 10));
        var scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true, SizeFlagsVertical = SizeFlags.ExpandFill };
        var col = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        col.AddThemeConstantOverride("separation", (int)Scaled(8));
        scroll.AddChild(Margin(col, 0, 0, right: 10));
        outer.AddChild(scroll);

        col.AddChild(Heading("Shape of the land"));
        var grid = new GridContainer { Columns = 2, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        var group = new ButtonGroup();
        for (int i = 0; i < Lands.Length; i++)
        {
            int index = i;
            var button = new Button
            {
                ToggleMode = true, ButtonGroup = group, Text = Lands[i].Label, TooltipText = Lands[i].Tip, Icon = Thumb(Lands[i].Id), ExpandIcon = true,
                IconAlignment = HorizontalAlignment.Center, VerticalIconAlignment = VerticalAlignment.Top, ClipText = true,
                CustomMinimumSize = new Vector2(0, Scaled(104)), SizeFlagsHorizontal = SizeFlags.ExpandFill,
            };
            PictureButton(button);
            button.Pressed += () => PickLand(index);
            _landButtons.Add(button);
            grid.AddChild(button);
        }
        col.AddChild(grid);

        _size = Choice("Map size", Sizes.Select(s => $"{s.Name}, {s.W} x {s.H}"));
        for (int i = 0; i < Sizes.Length; i++) _size.SetItemTooltip(i, $"About {Sizes[i].Time}");
        _size.Select(1);
        _size.ItemSelected += _ => _board.SetShape(ChosenSize);
        col.AddChild(Row("Size", _size));
        _seed = new LineEdit { Text = "1", SizeFlagsHorizontal = SizeFlags.ExpandFill, AccessibilityName = "Seed", TooltipText = "Any whole number. The same seed and settings always make the same map." };
        _seed.TextChanged += _ => UpdateStale();
        _roll = new Button { Text = "Roll", TooltipText = "A new random seed" };
        _roll.Pressed += () => { _seed.Text = _random.Next(1, 1_000_000).ToString(CultureInfo.InvariantCulture); UpdateStale(); };
        col.AddChild(Row("Seed", _seed, _roll));

        foreach (string name in Sliders.Select(s => s.Group).Distinct())
        {
            var fold = new FoldableContainer { Title = name, Folded = name != "Land", SizeFlagsHorizontal = SizeFlags.ExpandFill };
            var inside = new VBoxContainer();
            fold.AddChild(inside);
            foreach (var s in Sliders.Where(s => s.Group == name)) inside.AddChild(SliderRow(s.Id, s.Label, s.Low, s.High));
            if (name == "Land") inside.AddChild(_edge = Choice("Map border", Edges.Select(e => e.Label)));
            if (name == "Nature") inside.AddChild(_snow = Choice("Snow", Snows.Select(s => s.Label)));
            col.AddChild(fold);
        }
        _reset = new Button { Text = "Reset the sliders", Flat = true, SizeFlagsHorizontal = SizeFlags.ShrinkBegin };
        _reset.Pressed += () => { foreach (HSlider s in _sliders.Values) s.Value = 50; };
        col.AddChild(_reset);

        _stale = new Label { Text = "Settings changed since this map was made.", Visible = false, AutowrapMode = TextServer.AutowrapMode.WordSmart };
        _stale.AddThemeColorOverride("font_color", new Color("ffc861"));
        outer.AddChild(_stale);
        _generate = new Button { Text = "Generate", CustomMinimumSize = new Vector2(0, Scaled(42)), TooltipText = "Make a map from these settings (Ctrl+Enter)" };
        _generate.Pressed += () => _ = GenerateAsync();
        Accent(_generate);
        _cancel = new Button { Text = "Cancel", CustomMinimumSize = new Vector2(0, Scaled(42)), TooltipText = "Stop; nothing half made is kept" };
        _cancel.Pressed += () => _cancelSource?.Cancel();
        outer.AddChild(_generate);
        outer.AddChild(_cancel);
        return panel;
    }

    private Control SliderRow(string id, string label, string low, string high)
    {
        var box = new VBoxContainer();
        box.AddThemeConstantOverride("separation", 0);
        var head = new HBoxContainer();
        head.AddChild(new Label { Text = label, SizeFlagsHorizontal = SizeFlags.ExpandFill });
        var says = new Label { Text = "normal" };
        says.AddThemeColorOverride("font_color", new Color(1, 1, 1, 0.55f));
        head.AddChild(says);
        var slider = new HSlider { MinValue = 0, MaxValue = 100, Step = 1, Value = 50, SizeFlagsHorizontal = SizeFlags.ExpandFill, AccessibilityName = label,
            TooltipText = $"{label}: {low} to {high}. Double-click for normal." };
        slider.ValueChanged += v =>
        {
            says.Text = v switch { 0 => low, < 25 => $"nearly {low}", < 48 => "less", <= 52 => "normal", <= 75 => "more", < 100 => $"nearly {high}", _ => high };
            UpdateStale();
        };
        slider.GuiInput += e => { if (e is InputEventMouseButton { DoubleClick: true, ButtonIndex: MouseButton.Left }) { slider.Value = 50; slider.AcceptEvent(); } };
        _sliders[id] = slider;
        box.AddChild(head);
        box.AddChild(slider);
        return box;
    }

    private static Texture2D Thumb(string id)
    {
        string path = Path.Combine(ProjectSettings.GlobalizePath("res://addons/guo_editor/MapGen/thumbs"), id + ".png");
        if (!File.Exists(path)) return null;
        using Image image = Image.LoadFromFile(path);
        return ImageTexture.CreateFromImage(image);
    }

    private void PickLand(int index)
    {
        _land = index;
        for (int i = 0; i < _landButtons.Count; i++) _landButtons[i].SetPressedNoSignal(i == index);
        ShowExample();
        if (_stage != null)
        {
            _stage.Visible = LandId == Drawing;
            ShowBoard(LandId == Drawing);
        }
        UpdateStale();
    }

    private void ShowExample()
    {
        if (_example == null || LandId == Drawing) return;
        _example.Texture = _landButtons[_land].Icon;
        _exampleText.Text = Lands[_land].Tip;
    }

    private string LandId => Lands[_land].Id;
    private Vector2I ChosenSize => new(Sizes[_size.Selected].W, Sizes[_size.Selected].H);

    // ---------------------------------------------------------------- the map

    private Control BuildStage()
    {
        var col = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
        col.AddThemeConstantOverride("separation", 0);
        var middle = new HBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        middle.AddThemeConstantOverride("separation", 0);
        var stage = new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill, ClipContents = true };
        middle.AddChild(stage);
        middle.AddChild(_side = BuildPlaces());
        col.AddChild(middle);
        col.AddChild(BuildStrip());

        _canvas = new MapGenCanvas { Visible = false };
        _canvas.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _canvas.Hovered = cell => { Vector2I c = cell ?? _canvas.Centre; _cell.Text = $"{c.X}, {c.Y}"; };
        _canvas.PlacePicked = p => { _canvas.FlyTo(p.At); SelectPlace(p); };
        _canvas.Entered = WalkAt;
        _canvas.ViewChanged = () => { _zoomLabel.Text = $"{_canvas.Zoom * 100:0}%"; _cell.Text = $"{_canvas.Centre.X}, {_canvas.Centre.Y}"; };
        stage.AddChild(_canvas);

        _board = new MapGenDrawing { Visible = false };
        var boardBox = Margin(_board, 14, 58);
        boardBox.Name = "BoardBox";
        boardBox.MouseFilter = MouseFilterEnum.Ignore;
        boardBox.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _board.Changed = () => { _drawn++; if (_landButtons.Count > 0 && _board.HasLand) _landButtons[^1].Icon = _board.Picture; UpdateStale(); };
        stage.AddChild(boardBox);

        _empty = new CenterContainer { MouseFilter = MouseFilterEnum.Ignore };
        _empty.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var hello = new VBoxContainer { CustomMinimumSize = new Vector2(Scaled(560), 0) };
        hello.AddThemeConstantOverride("separation", (int)Scaled(10));
        _example = new TextureRect { ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, CustomMinimumSize = new Vector2(0, Scaled(373)) };
        hello.AddChild(_example);
        _exampleText = new Label { HorizontalAlignment = HorizontalAlignment.Center, AutowrapMode = TextServer.AutowrapMode.WordSmart };
        hello.AddChild(_exampleText);
        hello.AddChild(new Label { Text = "Every seed gives a different map. Press Generate to make yours; a small one takes about 25 seconds.", HorizontalAlignment = HorizontalAlignment.Center, AutowrapMode = TextServer.AutowrapMode.WordSmart });
        _empty.AddChild(hello);
        stage.AddChild(_empty);

        // Over the map: what it is, on the left; how it is shown, on the right.
        var left = new HBoxContainer();
        _stage = new SegmentedChoice { GroupName = "Drawing or map", Visible = false };
        _stage.AddItem("Drawing");
        _stage.AddItem("Map");
        _stage.Select(0);
        _stage.ItemSelected += i => ShowBoard(i == 0);
        left.AddChild(_stage);
        _title = new Label();
        _titleCard = Card(_title);
        left.AddChild(_titleCard);
        left.Position = new Vector2(Scaled(12), Scaled(12));
        stage.AddChild(left);

        var tools = new HBoxContainer();
        _cell = new Label { CustomMinimumSize = new Vector2(Scaled(86), 0), HorizontalAlignment = HorizontalAlignment.Right };
        tools.AddChild(_cell);
        _look = new SegmentedChoice { GroupName = "Picture", TooltipText = "Auto shows the shaded land from afar and the client's own map colours close up." };
        foreach (string look in new[] { "Auto", "Shaded", "Tile colours" }) _look.AddItem(look);
        _look.Select(0);
        _look.ItemSelected += i => _canvas.SetLook((MapGenCanvas.Look)i);
        tools.AddChild(_look);
        tools.AddChild(Small("-", "Zoom out", () => _canvas.ZoomBy(1 / 1.5f)));
        _zoomLabel = new Label { CustomMinimumSize = new Vector2(Scaled(48), 0), HorizontalAlignment = HorizontalAlignment.Center };
        tools.AddChild(_zoomLabel);
        tools.AddChild(Small("+", "Zoom in (mouse wheel)", () => _canvas.ZoomBy(1.5f)));
        tools.AddChild(Small("Fit", "Show the whole map (Home)", () => _canvas.Fit()));
        _placesToggle = Small("Places", "Show or hide the list of towns", null);
        _placesToggle.ToggleMode = true;
        _placesToggle.ButtonPressed = true;
        _placesToggle.Toggled += on => { _placesWanted = on; ShowBoard(_board.Visible); };
        tools.AddChild(_placesToggle);
        _mapTools = Card(tools);
        _mapTools.SetAnchorsAndOffsetsPreset(LayoutPreset.TopRight, LayoutPresetMode.KeepSize, (int)Scaled(12));
        _mapTools.GrowHorizontal = GrowDirection.Begin;
        stage.AddChild(_mapTools);

        var actions = new HBoxContainer();
        _walk = new Button { Text = "See it in game art", CustomMinimumSize = new Vector2(Scaled(160), Scaled(36)), TooltipText = "Open the middle of the view in the World tab, drawn as the game draws it. Double-clicking the map does the same." };
        _walk.Pressed += () => WalkAt(_canvas.Centre);
        Accent(_walk);
        actions.AddChild(_walk);
        _more = new MenuButton { Text = "Use this map", Flat = false, CustomMinimumSize = new Vector2(0, Scaled(36)) };
        PopupMenu menu = _more.GetPopup();
        menu.AddItem("Export for the client and a shard", 0);
        menu.AddItem("Edit in World", 1);
        menu.AddItem("Open its folder", 2);
        menu.SetItemTooltip(0, "Writes the map files, the doors, the townspeople and a World project");
        menu.SetItemTooltip(1, "Opens the exported project in the World tab, where you can change it by hand");
        menu.IdPressed += id =>
        {
            if (id == 0) _ = ExportAsync();
            else if (id == 1) _ = EditAsync();
            else OS.ShellOpen(LastRun);
        };
        actions.AddChild(_more);
        _status = new Label { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        actions.AddChild(_status);
        Control actionCard = Card(actions);
        actionCard.Name = "MapActions";
        actionCard.SetAnchorsAndOffsetsPreset(LayoutPreset.BottomLeft, LayoutPresetMode.KeepSize, (int)Scaled(12));
        actionCard.GrowVertical = GrowDirection.Begin;
        stage.AddChild(actionCard);
        _status.Resized += () => actionCard.ResetSize();

        var work = new VBoxContainer { CustomMinimumSize = new Vector2(Scaled(340), 0) };
        _working = new Label { HorizontalAlignment = HorizontalAlignment.Center };
        _progress = new ProgressBar { MaxValue = 1, ShowPercentage = false, CustomMinimumSize = new Vector2(0, Scaled(8)) };
        work.AddChild(_working);
        work.AddChild(_progress);
        _progressCard = Card(work);
        _progressCard.SetAnchorsAndOffsetsPreset(LayoutPreset.CenterBottom, LayoutPresetMode.KeepSize, (int)Scaled(24));
        _progressCard.GrowHorizontal = GrowDirection.Both;
        _progressCard.GrowVertical = GrowDirection.Begin;
        stage.AddChild(_progressCard);
        return col;
    }

    private Control BuildPlaces()
    {
        var panel = new PanelContainer { CustomMinimumSize = new Vector2(Scaled(250), 0), Visible = false };
        var col = new VBoxContainer();
        panel.AddChild(Margin(col, 10, 10));
        col.AddChild(Heading("Places"));
        _places = new ItemList { SizeFlagsVertical = SizeFlags.ExpandFill, AccessibilityName = "Places", TooltipText = "Click to fly there, double-click to see it in game art" };
        _places.ItemSelected += i => _canvas.FlyTo(_placeList[(int)i].At);
        _places.ItemActivated += i => WalkAt(_placeList[(int)i].At);
        col.AddChild(_places);
        _problemFold = new FoldableContainer { Title = "Small flaws", Folded = true, TooltipText = "Spots the checker would like you to look at. The map works with them." };
        _problems = new ItemList { CustomMinimumSize = new Vector2(0, Scaled(130)), AccessibilityName = "Small flaws" };
        _problems.ItemSelected += i => _canvas.FlyTo(_problemCells[(int)i].At, 10);
        _problemFold.AddChild(_problems);
        col.AddChild(_problemFold);
        return panel;
    }

    private Control BuildStrip()
    {
        var panel = new PanelContainer();
        _stripScroll = new ScrollContainer { VerticalScrollMode = ScrollContainer.ScrollMode.Disabled, CustomMinimumSize = new Vector2(0, Scaled(92)) };
        _strip = new HBoxContainer();
        _stripScroll.AddChild(_strip);
        panel.AddChild(Margin(_stripScroll, 8, 4));
        return panel;
    }

    /// <summary>The maps made before, newest first, as small pictures.</summary>
    private void FillStrip()
    {
        foreach (Node n in _strip.GetChildren()) { _strip.RemoveChild(n); n.QueueFree(); }
        _recentRuns.Clear();
        if (Directory.Exists(MapGenCli.RunsRoot))
            _recentRuns.AddRange(Directory.GetDirectories(MapGenCli.RunsRoot).Where(d => File.Exists(Path.Combine(d, "run.json")) && File.Exists(Path.Combine(d, "preview.png")))
                .OrderByDescending(Directory.GetCreationTimeUtc).Take(24));
        foreach (string run in _recentRuns)
        {
            // Maps from before the small pictures existed show their large one.
            string small = new[] { "thumb.png", "relief.png", "preview.png" }.Select(f => Path.Combine(run, f)).First(File.Exists);
            using Image image = Image.LoadFromFile(small);
            if (image == null || image.IsEmpty()) continue;
            float shrink = 256f / Math.Max(image.GetWidth(), image.GetHeight());
            if (shrink < 1) image.Resize(Math.Max(1, (int)(image.GetWidth() * shrink)), Math.Max(1, (int)(image.GetHeight() * shrink)), Image.Interpolation.Bilinear);
            var button = new Button
            {
                Icon = ImageTexture.CreateFromImage(image), ExpandIcon = true, ToggleMode = true, ButtonGroup = _stripGroup, IconAlignment = HorizontalAlignment.Center,
                CustomMinimumSize = new Vector2(Scaled(96), Scaled(78)), TooltipText = $"{Path.GetFileName(run)}\nRight-click to delete it", AccessibilityName = Path.GetFileName(run),
            };
            PictureButton(button);
            button.SetPressedNoSignal(SamePath(run, LastRun));
            button.Pressed += () => { if (!_busy) ShowRun(run); };
            button.GuiInput += e => { if (e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Right } && !_busy) AskDelete(run); };
            _strip.AddChild(button);
        }
        _stripScroll.GetParent().GetParent<Control>().Visible = _strip.GetChildCount() > 0;
    }

    private static bool SamePath(string a, string b) => a != null && b != null && string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    private void AskDelete(string run)
    {
        var ask = new ConfirmationDialog { Title = "Delete this map?", DialogText = $"{Path.GetFileName(run)} goes to the recycle bin.", OkButtonText = "Delete map" };
        ask.Confirmed += () =>
        {
            if (OS.MoveToTrash(run) != Error.Ok) _status.Text = "That map could not be moved to the recycle bin.";
            else if (SamePath(run, LastRun)) { LastRun = null; ShowBoard(false); SetBusy(false, ""); }
            FillStrip();
            ask.QueueFree();
        };
        ask.Canceled += ask.QueueFree;
        AddChild(ask);
        ask.PopupCentered();
    }

    private void ShowBoard(bool board)
    {
        _stage.Select(board ? 0 : 1);
        _board.Visible = board;
        bool map = !board && (LastRun != null || _busy && _canvas.HasMap);
        _canvas.Visible = map;
        _empty.Visible = !board && !map && !_busy;
        _mapTools.Visible = map;
        _titleCard.Visible = map && _title.Text.Length > 0;
        _side.Visible = map && !_busy && _placesWanted && (_placeList.Count > 0 || _problemCells.Count > 0);
        _walk.GetParent().GetParent().GetParent<Control>().Visible = map && !_busy;
    }

    // ---------------------------------------------------------------- small pieces

    private OptionButton Choice(string name, IEnumerable<string> labels)
    {
        var choice = new OptionButton { FitToLongestItem = false, SizeFlagsHorizontal = SizeFlags.ExpandFill, AccessibilityName = name, TooltipText = name };
        foreach (string label in labels) choice.AddItem(label);
        choice.Select(0);
        choice.ItemSelected += _ => UpdateStale();
        return choice;
    }

    private static Control Row(string label, params Control[] controls)
    {
        var row = new HBoxContainer();
        row.AddChild(new Label { Text = label, CustomMinimumSize = new Vector2(Scaled(44), 0) });
        foreach (Control c in controls) row.AddChild(c);
        return row;
    }

    private static Button Small(string text, string tip, Action pressed)
    {
        var button = new Button { Text = text, TooltipText = tip, AccessibilityName = tip, Flat = true };
        if (pressed != null) button.Pressed += pressed;
        return button;
    }

    private static MarginContainer Margin(Control child, float side, float top, float right = -1)
    {
        var box = new MarginContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
        foreach (var (name, v) in new[] { ("margin_left", side), ("margin_right", right < 0 ? side : right), ("margin_top", top), ("margin_bottom", top) }) box.AddThemeConstantOverride(name, (int)Scaled(v));
        box.AddChild(child);
        return box;
    }

    /// <summary>A plain dark plate, so text over the map stays readable.</summary>
    private static PanelContainer Card(Control child)
    {
        var card = new PanelContainer { MouseFilter = MouseFilterEnum.Stop };
        var plate = new StyleBoxFlat { BgColor = new Color(0.08f, 0.09f, 0.11f, 0.86f) };
        plate.SetCornerRadiusAll((int)Scaled(4));
        plate.SetContentMarginAll(Scaled(6));
        card.AddThemeStyleboxOverride("panel", plate);
        var box = new MarginContainer();
        box.AddChild(child);
        card.AddChild(box);
        return card;
    }

    private static void Accent(Button button)
    {
        Color accent = EditorInterface.Singleton.GetEditorTheme().GetColor("accent_color", "Editor");
        foreach (var (state, light) in new[] { ("normal", 0f), ("hover", 0.12f), ("pressed", -0.12f), ("focus", 0.12f) })
        {
            var fill = new StyleBoxFlat { BgColor = light < 0 ? accent.Darkened(-light) : accent.Lightened(light) };
            fill.SetCornerRadiusAll((int)Scaled(4));
            fill.SetContentMarginAll(Scaled(6));
            if (state == "focus") { fill.DrawCenter = false; fill.SetBorderWidthAll(2); fill.BorderColor = Colors.White; }
            button.AddThemeStyleboxOverride(state, fill);
        }
        Color text = accent.Luminance > 0.45f ? new Color(0.05f, 0.06f, 0.08f) : Colors.White;
        foreach (string name in new[] { "font_color", "font_hover_color", "font_pressed_color", "font_focus_color" }) button.AddThemeColorOverride(name, text);
    }

    /// <summary>A button that is a picture: its colours stay true, and a frame marks the chosen one.</summary>
    private static void PictureButton(Button button)
    {
        foreach (string name in new[] { "icon_normal_color", "icon_hover_color", "icon_pressed_color", "icon_hover_pressed_color", "icon_focus_color" }) button.AddThemeColorOverride(name, Colors.White);
        var frame = new StyleBoxFlat { BgColor = new Color(1, 1, 1, 0.12f), BorderColor = EditorInterface.Singleton.GetEditorTheme().GetColor("accent_color", "Editor") };
        frame.SetBorderWidthAll((int)Scaled(2));
        frame.SetCornerRadiusAll((int)Scaled(4));
        frame.SetContentMarginAll(Scaled(5));
        button.AddThemeStyleboxOverride("pressed", frame);
        button.AddThemeStyleboxOverride("hover_pressed", frame);
    }

    private static Label Heading(string text) => new() { Text = text, ThemeTypeVariation = "HeaderSmall" };

    // ---------------------------------------------------------------- the work

    /// <summary>The command line for the settings shown; without a folder it only names the settings.</summary>
    public List<string> BuildRunArgs(string outDir, string drawing = null)
    {
        var args = new List<string> { "generate" };
        args.AddRange(LandId == Drawing ? new[] { "--drawing", drawing ?? "" } : new[] { "--land", LandId });
        args.AddRange(new[] { "--edge", Edges[_edge.Selected].Id, "--snow", Snows[_snow.Selected].Id, "--size", $"{ChosenSize.X}x{ChosenSize.Y}", "--seed", _seed.Text.Trim() });
        foreach (var s in Sliders) args.AddRange(new[] { $"--{s.Id}", ((int)_sliders[s.Id].Value).ToString(CultureInfo.InvariantCulture) });
        if (outDir != null) args.AddRange(new[] { "--out", outDir });
        return args;
    }

    /// <summary>Sets the controls (for the smoke check and the tour).</summary>
    internal void Choose(string land, int width, long seed)
    {
        _size.Select(Array.FindIndex(Sizes, s => s.W == width));
        _board.SetShape(ChosenSize);
        PickLand(Array.FindIndex(Lands, l => l.Id == land));
        _seed.Text = seed.ToString(CultureInfo.InvariantCulture);
        UpdateStale();
    }

    internal void SetSlider(string id, int value) => _sliders[id].Value = value;

    private int _drawn;
    private string Settings() => string.Join(" ", BuildRunArgs(null)) + (LandId == Drawing ? $" #{_drawn}" : "");

    private void UpdateStale()
    {
        if (_stale != null) _stale.Visible = !_busy && LastRun != null && _shownSettings != null && Settings() != _shownSettings;
    }

    public override void _ShortcutInput(InputEvent e)
    {
        if (!IsVisibleInTree() || e is not InputEventKey { Pressed: true, Echo: false, Keycode: Key.Enter or Key.KpEnter } k || !k.IsCommandOrControlPressed()) return;
        _ = GenerateAsync();
        AcceptEvent();
    }

    internal async Task GenerateAsync()
    {
        if (_busy) return;
        if (!long.TryParse(_seed.Text.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long seed))
        {
            Say("The seed must be a whole number.");
            _seed.GrabFocus();
            return;
        }
        string drawing = null;
        if (LandId == Drawing)
        {
            if (!_board.HasLand) { ShowBoard(true); Say("Paint some land first, or open a picture."); return; }
            try { drawing = _board.Save(Path.Combine(EditorData.BuildDirectory, "mapgen")); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Say(ex.Message); return; }
        }
        string before = LastRun, run = MapGenCli.NewRunDir(LandId, seed), settings = Settings();
        var (done, error) = await RunAsync(BuildRunArgs(run, drawing), "Starting");
        if (_retired) return;
        SetBusy(false, error);
        if (done == null)
        {
            if (before != null) ShowRun(before, error); // the early picture of the stopped map goes away
            else ShowBoard(LandId == Drawing);
            if (error != "Cancelled.") Say(error);
            return;
        }
        if (!ShowRun(run)) return;
        _shownSettings = settings;
        UpdateStale();
        FillStrip();
    }

    /// <summary>Tells what went wrong where the person looks: on the map's action bar, or as a toast while that is hidden.</summary>
    private void Say(string text)
    {
        _status.Text = text ?? "";
        if (!_status.IsVisibleInTree() && !string.IsNullOrEmpty(text) && DisplayServer.GetName() != "headless") SearchContext.Toast(text, EditorToaster.Severity.Warning);
    }

    internal async Task ExportAsync()
    {
        if (_busy || LastRun == null || LastWorld != null) return;
        string run = LastRun, world = MapGenCli.NewWorldProjectDir(run), files = MapGenCli.Fresh(Path.Combine(run, "export"));
        var (done, error) = await RunAsync(new List<string> { "export", "--run", run, "--out", files, "--project", world }, "Exporting");
        if (_retired) return;
        if (done != null) LastWorld = world;
        SetBusy(false, done == null ? error : "Exported. \"Open its folder\" shows the files.");
    }

    private async Task EditAsync()
    {
        await ExportAsync();
        if (OpenWorldEnabled) OpenInWorld(LastWorld, 0, _canvas.Centre.X, _canvas.Centre.Y);
    }

    private void WalkAt(Vector2I cell)
    {
        if (!_busy && LastRun != null) WalkInWorld?.Invoke(Path.Combine(LastRun, "map"), _title.Text, _mapSize, cell);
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
            else if (kind == "progress")
            {
                string text = j.GetProperty("message").GetString(), picture = j.TryGetProperty("picture", out var p) ? p.GetString() : null;
                double part = j.TryGetProperty("part", out var at) ? at.GetDouble() : -1;
                OnUi(() => Progress(text, part, picture));
            }
        }, line => lastLine = line, _cancelSource.Token);
        _cancelSource.Dispose();
        _cancelSource = null;
        if (code == 0 && done != null) return (done, null);
        return (null, code == -1 ? "Cancelled." : error ?? $"It stopped with an error: {lastLine}");
    }

    private void Progress(string text, double part, string picture)
    {
        if (!_busy) return;
        _working.Text = text;
        if (part >= 0) _progress.Value = part;
        _progress.Indeterminate = part < 0 && _progress.Value <= 0;
        if (picture == null || !File.Exists(picture)) return;
        // The land is done long before the towns: show it while they are built.
        using Image image = Image.LoadFromFile(picture);
        if (image == null || image.IsEmpty()) return;
        _title.Text = "";
        _canvas.Show(Texture(image), null, image.GetSize(), Array.Empty<MapPlace>());
        ShowBoard(false);
    }

    private static ImageTexture Texture(Image image)
    {
        image.GenerateMipmaps();
        return ImageTexture.CreateFromImage(image);
    }

    /// <summary>Shows a finished map from its folder; false when the folder does not hold one.</summary>
    internal bool ShowRun(string run) => ShowRun(run, "");

    private bool ShowRun(string run, string say)
    {
        try
        {
            using var made = JsonDocument.Parse(File.ReadAllText(Path.Combine(run, "run.json")));
            using var check = JsonDocument.Parse(File.ReadAllText(Path.Combine(run, "check.json")));
            if (!File.Exists(Path.Combine(run, "preview.png"))) throw new IOException("preview.png is missing");
            using Image tiles = Image.LoadFromFile(Path.Combine(run, "preview.png"));
            string relief = Path.Combine(run, "relief.png");
            using Image shaded = File.Exists(relief) ? Image.LoadFromFile(relief) : null;
            if (tiles == null || tiles.IsEmpty()) throw new IOException("the map's picture could not be read");
            var r = made.RootElement;
            _mapSize = new Vector2I(r.GetProperty("size")[0].GetInt32(), r.GetProperty("size")[1].GetInt32());
            LastRun = run;
            ResultHash = r.GetProperty("hash").GetString();
            LastWorld = MapGenCli.FindWorldProject(run, ResultHash);
            _shownSettings = null;
            ReadPlaces(Path.Combine(run, "towns.json"));
            string land = Lands.FirstOrDefault(l => l.Id == r.GetProperty("land").GetString()).Label ?? "Map";
            if (land == Lands[^1].Label) land = "Your drawing";
            int Count(string name) => r.TryGetProperty(name, out var v) ? v.GetInt32() : 0;
            _title.Text = $"{land}, seed {r.GetProperty("seed").GetString()}: {Amount(Count("towns"), "town")}, {Amount(Count("buildings"), "building")}, {Amount(Count("roads"), "road")}";
            _canvas.Show(shaded == null ? null : Texture(shaded), Texture(tiles), _mapSize, _placeList, keepView: true);
            ShowProblems(check.RootElement);
            SetBusy(false, say);
            ShowBoard(false);
            for (int i = 0; i < _recentRuns.Count && i < _strip.GetChildCount(); i++) (_strip.GetChild(i) as Button)?.SetPressedNoSignal(SamePath(_recentRuns[i], run));
            UpdateStale();
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            SetBusy(false, "");
            Say($"That map could not be shown: {e.Message}");
            return false;
        }
    }

    private static string Amount(int n, string what) => n == 1 ? $"1 {what}" : $"{n} {what}s";

    private void ReadPlaces(string file)
    {
        _placeList = new List<MapPlace>();
        if (File.Exists(file))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            foreach (var t in doc.RootElement.GetProperty("towns").EnumerateArray())
                _placeList.Add(new MapPlace(t.TryGetProperty("name", out var n) ? n.GetString() : t.GetProperty("rank").GetString(), t.GetProperty("rank").GetString(),
                    new Vector2I(t.GetProperty("x").GetInt32(), t.GetProperty("y").GetInt32()), t.GetProperty("buildings").GetArrayLength()));
        }
        _placeList = _placeList.OrderBy(p => p.Order).ThenBy(p => p.Name, StringComparer.Ordinal).ToList();
        _places.Clear();
        foreach (MapPlace p in _placeList) _places.AddItem($"{p.Name}  ({p.Rank}, {p.Buildings})");
    }

    private void SelectPlace(MapPlace place)
    {
        int i = _placeList.IndexOf(place);
        if (i < 0) return;
        _places.Select(i);
        _places.EnsureCurrentIsVisible();
    }

    private void ShowProblems(JsonElement check)
    {
        _problems.Clear();
        _problemCells.Clear();
        foreach (var p in check.GetProperty("problems").EnumerateArray())
        {
            string what = p.GetProperty("check").GetString();
            int n = 0, count = p.GetProperty("count").GetInt32();
            foreach (var at in p.GetProperty("at").EnumerateArray())
            {
                _problemCells.Add((new Vector2I(at[0].GetInt32(), at[1].GetInt32()), what));
                _problems.AddItem($"{char.ToUpperInvariant(what[0])}{what[1..]} ({++n} of {count})");
                if (n == 5) break;
            }
        }
        _problemFold.Visible = _problemCells.Count > 0;
    }

    private void SetBusy(bool busy, string status)
    {
        _busy = busy;
        _generate.Visible = !busy;
        _cancel.Visible = busy;
        _roll.Disabled = _reset.Disabled = busy;
        foreach (Button b in _landButtons) b.Disabled = busy;
        _progressCard.Visible = busy;
        if (busy)
        {
            _working.Text = status;
            _progress.Value = 0;
            _progress.Indeterminate = true;
            _stale.Visible = false;
        }
        PopupMenu menu = _more.GetPopup();
        menu.SetItemDisabled(0, LastWorld != null);
        menu.SetItemText(0, LastWorld != null ? "Exported" : "Export for the client and a shard");
        _status.Text = busy ? "" : status ?? "";
        ShowBoard(_board.Visible && !busy);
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
