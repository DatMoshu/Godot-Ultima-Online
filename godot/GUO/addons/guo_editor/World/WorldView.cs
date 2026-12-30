#if TOOLS
namespace GUO.Editor;

using System;
using System.Linq;
using System.Globalization;
using System.Text;
using Godot;
using GUO.Game.GameObjects;

/// <summary>
/// The UO World main-screen tab (docs/editor_plan.md §4.4): the game's own
/// renderer in a viewport, read only. Go to a facet and cell, pan with the
/// arrow keys or a right/middle drag, zoom with the wheel, click to inspect
/// what the game's picking finds under the pointer. The Maps panel's radar
/// jumps here.
/// </summary>
[Tool]
public partial class WorldView : VBoxContainer
{
    private readonly EditorData _data;
    private readonly WorldHost _host = new();
    private readonly WorldViewState _viewState = new();

    /// <summary>The view's height state (range, cutaway, ghost roofs); session only.</summary>
    internal WorldViewState ViewState => _viewState;
    private WorldViewOverlay _overlay;
    private WorldViewReadout _readout;
    private string _seenStatus = "", _autoStatus = "";
    private string _projectError;
    private ulong _seenStatusAt;

    /// <summary>The controls on the view (depth, mode slot); null before the tab is built.</summary>
    internal WorldViewOverlay ViewOverlay => _overlay;

    /// <summary>The pointer readout, bottom-right of the view.</summary>
    internal WorldViewReadout Readout => _readout;
    private readonly WorldEditor _editor;
    private WorldGuides _guides;
    private WorldModes _modeNode;
    private LegendChip _chip;
    private MenuButton _viewMenu, _layerMenu;
    private Label _cursor;
    private readonly MapLayers _mapLayers;
    private OptionButton _tool;
    private AssetField _hue;
    private AssetField _brush;
    private OptionButton _season;

    /// <summary>The world's season (the game's own seasonal graphics).</summary>
    internal GUO.Game.Managers.Season Season
    {
        get => _host.Season;
        set
        {
            _host.Season = value;
            _season?.Select((int)value);
        }
    }

    private OptionButton _facet;
    private LineEdit _coords;
    private Label _status;
    private SubViewportContainer _container;
    private Control _stage;
    private MiniMap _minimap;
    private MenuButton _layers, _guideMenu;

    /// <summary>Where the minimap gets a facet's radar image; set by the plugin (the Maps tab renders it).</summary>
    public Func<int, Image> RadarSource { get; set; }

    /// <summary>The minimap, for the smoke check and the tour.</summary>
    internal MiniMap Minimap => _minimap;

    /// <summary>The Layers and Guides menus' buttons.</summary>
    public MenuButton LayersMenu => _layers;
    public MenuButton GuidesMenu => _guideMenu;

    /// <summary>Sets a layer or guide item (by its label) in the Layers or Guides menu, as a click on it would. False if there is none.</summary>
    public bool SetMenuItem(string label, bool on)
    {
        foreach (MenuButton m in new[] { _layers, _guideMenu })
        {
            PopupMenu pm = m?.GetPopup();
            for (int i = 0; pm != null && i < pm.ItemCount; i++)
            {
                if (pm.GetItemText(i) == label)
                {
                    if (pm.IsItemChecked(i) != on)
                    {
                        pm.EmitSignal(PopupMenu.SignalName.IdPressed, pm.GetItemId(i));
                    }

                    return true;
                }
            }
        }

        return _virtualToggles.ContainsKey(label) && SetToggle(label, on);
    }

    /// <summary>Whether a Layers or Guides item is checked.</summary>
    public bool MenuItemChecked(string label)
    {
        foreach (MenuButton m in new[] { _layers, _guideMenu })
        {
            PopupMenu pm = m?.GetPopup();
            for (int i = 0; pm != null && i < pm.ItemCount; i++)
            {
                if (pm.GetItemText(i) == label)
                {
                    return pm.IsItemChecked(i);
                }
            }
        }

        return _virtualToggles.TryGetValue(label, out var v) && v.Get();
    }
    private SubViewport _viewport;
    private Node2D _canvas;

    // Where the pointer is over the map, in the map's own coordinates, from its mouse events; null when it is elsewhere.
    // Asking for it (GetLocalMousePosition) asks the display server and waits for the answer, in every frame.
    private Vector2? _pointerAt;
    private string _containerTip = "";
    private ulong _statusReadAt;
    private MouseButton _pointerButton;
    private bool _pointerPan, _pointerDragged;
    private Vector2 _pointerTravel;
    private (int X, int Y)? _selectionStart;
    private Vector2I? _lastDrawMouse;
    private (int facet, int x, int y) _pending = (0, 1496, 1628);

    /// <summary>Raised with what a click picked.</summary>
    public event Action<Inspection> Inspect;

    public bool IsBooted => _host.IsBooted;
    public string Error => _host.Error ?? _data?.Error;
    internal WorldHost Host => _host;
    internal WorldEditor Editor => _editor;

    /// <summary>The world-objects layer (ADR-0014): spawners and placed items.</summary>
    internal ObjectLayer Objects => _objects;

    private readonly ObjectLayer _objects;
    private LineEdit _spawnEntry;

    /// <summary>The object MoveObject picked up and will put down on the next click.</summary>
    private Guid? _moving;
    public WorldGuides Guides => _guides;

    /// <summary>The render modes' host (ADR-0027), for the smoke check, the tour and F3.</summary>
    internal WorldModes Modes => _modeNode;



    /// <summary>The map layers drawn on this view and on the minimap.</summary>
    internal MapLayers Layers => _mapLayers;

    internal LegendChip Chip => _chip;
    internal MenuButton ViewMenu => _viewMenu;
    internal MenuButton MapLayersMenu => _layerMenu;

    /// <summary>The tool a left click uses.</summary>
    public WorldTool Tool
    {
        get => _activeTool;
        set
        {
            if (_activeTool != value)
            {
                CancelPointer();
                _moving = null;
                if (_areaB == null) ClearArea();
                if (_mapLayers != null)
                {
                    _mapLayers.Route.Start = null;
                    if (_mapLayers.Measure.B == null) _mapLayers.Measure.Clear();
                }
            }
            bool changed = _activeTool != value;
            _activeTool = value;
            if (changed) UpdateBoundaryTool();
            if (_tool != null)
            {
                _tool.Selected = (int)value;
            }
            SyncToolButtons();
        }
    }

    /// <summary>The hue the Stamp and Hue tools apply.</summary>
    public ushort BrushHue
    {
        get => (ushort)(_hue?.Value ?? 0);
        set
        {
            if (_hue != null)
            {
                _hue.Value = value;
            }
        }
    }

    /// <summary>When set, the pointer position the game's picking uses, instead of the real one (smoke check).</summary>
    public Vector2I? ForcedMouse { get; set; }
    internal Vector2I CanvasSize => _viewport?.Size ?? Vector2I.Zero;

    public WorldView() : this(null)
    {
    }

    public WorldView(EditorData data)
    {
        _data = data;
        if (_data != null)
        {
            _data.AssetsApplied += OnAssetsApplied;
            _data.Loaded += OnEditorDataLoaded;
        }

        _objects = new ObjectLayer(_host);
        _objects.Changed += what =>
        {
            UpdateStatus();
            _status.Text = what;
        };
        _mapLayers = new MapLayers(_host)
        {
            ProjectRoot = () => _host.Project?.Root,
            Objects = () => _objects.Objects,
        };
        RegisterLiveToggles();
        _editor = new WorldEditor(_host);
        _host.OverlayChanged += (_, _) => _minimapStale = true;   // the radar took the change
        _editor.Changed += what =>
        {
            _modeNode?.Invalidate();
            UpdateStatus();
            _status.Text = $"{what}   (undo {_editor.UndoCount}, redo {_editor.RedoCount})";
        };
        Name = "UOWorld";
        SizeFlagsVertical = SizeFlags.ExpandFill;
        SizeFlagsHorizontal = SizeFlags.ExpandFill;

        // Not Visible = false here: an assembly reload recreates this object
        // through the parameterless constructor, and a visibility change then
        // fires handlers the old assembly connected. The plugin hides it.
    }

    public override void _Ready()
    {
        if (_viewport != null)
        {
            return;
        }

        var bar = new HBoxContainer();
        AddChild(bar);
        _facet = new OptionButton();
        for (int f = 0; f < 6; f++)
        {
            _facet.AddItem($"map{f}", f);
        }

        _facet.ItemSelected += _ => GoTo(_facet.GetItemId(_facet.Selected), _host.X, _host.Y);
        bar.AddChild(_facet);

        _coords = new LineEdit { PlaceholderText = "x,y", CustomMinimumSize = new Vector2(140, 0) };
        _coords.TextSubmitted += OnCoords;
        bar.AddChild(_coords);
        var go = new Button { Text = "Go" };
        go.Pressed += () => OnCoords(_coords.Text);
        bar.AddChild(go);

        var overlay = new Button
        {
            Text = "Reload project",
            TooltipText = "Re-read the world project's blocks from disk and lay them over the map again",
        };
        overlay.Pressed += () => ReloadOverlay();
        bar.AddChild(overlay);

        _status = new Label
        {
            Text = "the world starts the first time this tab is shown",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            ClipText = true,
        };
        bar.AddChild(_status);

        // Second row: tools, brush, history, layers.
        var tools = new HBoxContainer();
        AddChild(tools);
        _legacyTools = tools;
        _tool = new OptionButton { TooltipText = "What a left click does" };
        foreach (string t in Enum.GetNames<WorldTool>())
        {
            _tool.AddItem(t);
        }

        tools.AddChild(_tool);
        _tool.ItemSelected += i => Tool = (WorldTool)(int)i;
        tools.AddChild(new Label { Text = "static" });
        _brush = new AssetField(_data, AssetPickKind.Static)
        {
            SizeFlagsHorizontal = SizeFlags.Fill,
            CustomMinimumSize = new Vector2(190 * EditorInterface.Singleton.GetEditorScale(), 0),
            Placeholder = "name or id",
            TooltipText = "What Stamp and the brush place: type a name (torch) or an id (0x0A0F), pick in UO Assets, or drag a static or a land tile here",
            AcceptKinds = new[] { AssetPickKind.Static, AssetPickKind.Land },
        };
        _brush.Committed += id =>
        {
            if (_data != null)
            {
                _data.CurrentArt = _brush.Kind == AssetPickKind.Land ? (uint)id : EditorData.LandCount + (uint)id;
            }
        };
        tools.AddChild(_brush);
        tools.AddChild(new Label { Text = "hue" });
        _hue = new AssetField(_data, AssetPickKind.Hue)
        {
            AllowZero = true,
            SizeFlagsHorizontal = SizeFlags.Fill,
            CustomMinimumSize = new Vector2(150 * EditorInterface.Singleton.GetEditorScale(), 0),
            Placeholder = "0",
            TooltipText = "Hue for Stamp and Hue: a name or an id; 0 for none",
        };
        tools.AddChild(_hue);
        var undo = new Button { Text = "Undo", TooltipText = "Ctrl+Z" };
        undo.Pressed += () => _editor.Undo();
        tools.AddChild(undo);
        var redo = new Button { Text = "Redo", TooltipText = "Ctrl+Y" };
        redo.Pressed += () => _editor.Redo();
        tools.AddChild(redo);
        var areaToMulti = new Button { Text = "Area to multi", TooltipText = "Tool Area: click two corners, then take the statics inside into a new multi in the Multi Editor" };
        areaToMulti.Pressed += () => SaveAreaAsMulti();
        tools.AddChild(areaToMulti);
        tools.AddChild(new VSeparator());
        // One menu for the layers and one for the guides: the toolbar must fit
        // at 2560 px and below without pushing the inspector off screen.
        _layers = Menu(tools, "Layers", "What the world draws: land, statics, multis, roofs, world objects");
        MenuToggle(_layers, "Land", true, v => _host.ShowLand = v);
        MenuToggle(_layers, "Statics", true, v => _host.ShowStatics = v);
        MenuToggle(_layers, "Multis", true, v => _host.ShowMultis = v);
        MenuToggle(_layers, "Roofs", true, v => _host.ShowRoofs = v);
        // ADR-0037: the realtime water style, as the client's Options offer it.
        MenuToggle(_layers, "Realtime water", false, v => _host.WaterStyle = v ? "uo" : GUO.Renderer.Water.WaterRender.Classic);
        // Water, fire and other animated art move at the game's pace; off, they stand still and the view rests.
        MenuToggle(_layers, "Animation", true, v => _host.Animate = v);
        MenuToggle(_layers, "Objects", true, v => _objects.Visible = v);
        // Live, Live players and Live mobiles are in Map layers (RegisterLiveToggles).
        tools.AddChild(new Label { Text = "spawns" });
        _spawnEntry = new LineEdit
        {
            Text = "Horse",
            CustomMinimumSize = new Vector2(110, 0),
            TooltipText = "What PlaceSpawner spawns: a creature or vendor class name on the shard (Horse, Tanner, ...)",
        };
        tools.AddChild(_spawnEntry);
        _season = new OptionButton { TooltipText = "Season: a shard sends one per map; pick the one it uses" };
        foreach (string s in Enum.GetNames<GUO.Game.Managers.Season>())
        {
            _season.AddItem(s);
        }

        _season.Selected = (int)GUO.Game.Managers.Season.Summer;
        _season.ItemSelected += i => _host.Season = (GUO.Game.Managers.Season)(int)i;
        tools.AddChild(_season);
        tools.AddChild(new VSeparator());
        _guideMenu = Menu(tools, "Guides", "Editor-only guides: cell grid, altitude numbers, block boundaries, the minimap");
        MenuToggle(_guideMenu, "Grid", false, v => _guides.Grid = v);
        MenuToggle(_guideMenu, "Altitude", false, v => _guides.Altitude = v);
        MenuToggle(_guideMenu, "Blocks", false, v => _guides.Blocks = v);
        MenuToggle(_guideMenu, "Minimap", true, v => { _minimap.Visible = v; _minimapStale = true; });

        BuildModeRow();

        _stage = new Control
        {
            SizeFlagsVertical = SizeFlags.ExpandFill,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        AddChild(_stage);

        _container = new SubViewportContainer
        {
            Stretch = true,
            FocusMode = FocusModeEnum.All,
            // Pixel art is never filtered (AGENTS.md rule 7).
            TextureFilter = TextureFilterEnum.Nearest,
        };
        _container.GuiInput += OnInput;
        _container.FocusExited += CancelPointer;
        _container.MouseEntered += ReadPointer;
        _container.MouseExited += ForgetPointer;
        _stage.AddChild(_container);
        _container.SetAnchorsPreset(LayoutPreset.FullRect);

        // The minimap: a radar around the camera in a corner of the view.
        _minimap = new MiniMap { Name = "MiniMap" };
        _minimap.Jump += (x, y) => GoTo(_host.Facet, x, y);
        _minimap.Layers = _mapLayers;
        _stage.AddChild(_minimap);

        _viewport = new SubViewport
        {
            CanvasItemDefaultTextureFilter = Viewport.DefaultCanvasItemTextureFilter.Nearest,
            RenderTargetUpdateMode = SubViewport.UpdateMode.WhenVisible,
            HandleInputLocally = false,
            TransparentBg = false,
        };
        _container.AddChild(_viewport);

        _canvas = new Node2D { Name = "WorldCanvas", TextureFilter = TextureFilterEnum.Nearest };
        _viewport.AddChild(_canvas);

        // After the canvas, so the guides draw over the game's frame.
        _guides = new WorldGuides { Name = "Guides" };
        _guides.Attach(_host);
        _viewport.AddChild(_guides);

        // After the guides: the active render mode and the map layers (ADR-0027).
        _modeNode = new WorldModes { Name = "Modes" };
        _modeNode.Attach(_host);
        _modeNode.Layers = _mapLayers;
        _viewport.AddChild(_modeNode);

        _chip = new LegendChip { Name = "Legend", Visible = false, Position = new Vector2(10, 10) };
        _stage.AddChild(_chip);

        BuildWorkspace(bar, tools);
        RestoreLayerTicks();
        BuildViewOverlay();
        _viewState.Changed += ApplyViewState;
        _viewState.Load();
        ApplyViewState();
        ViewModesChanged += OnViewModesChanged;
        TreeExiting += () => ViewModesChanged -= OnViewModesChanged;
        _overlay.SyncModes();

        VisibilityChanged += OnVisibilityChanged;
    }

    /// <summary>
    /// Puts the view state into the host and the panel's controls. The
    /// controls write through the state, so setting them here is quiet.
    /// </summary>
    private void ApplyViewState()
    {
        _host.MinVisibleZ = _viewState.ZMin;
        _host.MaxVisibleZ = _viewState.ZMax;
        _host.GhostRoofs = _viewState.GhostRoofs;
        _host.CutawayAtCentre = _viewState.Cutaway;
        if (_numbers.TryGetValue("Visible Z min", out SpinBox min)) min.SetValueNoSignal(_viewState.ZMin);
        if (_numbers.TryGetValue("Visible Z max", out SpinBox max)) max.SetValueNoSignal(_viewState.ZMax);
        if (_checks.TryGetValue("Ghost roofs", out CheckBox ghost)) ghost.SetPressedNoSignal(_viewState.GhostRoofs);
        _overlay?.Sync();
        _nearbyRangeDirty = true;
    }

    private void BuildViewOverlay()
    {
        float scale = (float)EditorInterface.Singleton.GetEditorScale();
        _overlay = new WorldViewOverlay(this, _numbers["Visible Z min"].GetParent<Control>(), _numbers["Visible Z max"].GetParent<Control>());
        _stage.AddChild(_overlay);
        _overlay.SetAnchorsAndOffsetsPreset(LayoutPreset.BottomLeft, LayoutPresetMode.Minsize, (int)(10 * scale));
        _overlay.GrowVertical = GrowDirection.Begin;
        _readout = new WorldViewReadout();
        _stage.AddChild(_readout);
        _readout.SetAnchorsAndOffsetsPreset(LayoutPreset.BottomRight, LayoutPresetMode.Minsize, (int)(10 * scale));
        _readout.GrowHorizontal = GrowDirection.Begin;
        _readout.GrowVertical = GrowDirection.Begin;
        if (_checks.TryGetValue("Ghost roofs", out CheckBox ghost)) ghost.Visible = false;
        _container.MouseEntered += FocusMapUnlessTyping;
        _stage.Resized += () => _overlay.CheckCollapse();
    }

    /// <summary>Gives the map the keyboard (Escape in the overlay, Enter in a Z box).</summary>
    internal void FocusMap()
    {
        if (_container != null && _container.IsVisibleInTree()) _container.GrabFocus();
    }

    // Pointing at the map takes the keyboard, except from a field being typed in.
    private void FocusMapUnlessTyping()
    {
        Control owner = GetViewport()?.GuiGetFocusOwner();
        if (owner is LineEdit or TextEdit) return;
        FocusMap();
    }

    /// <summary>
    /// Floor down / up: from all heights, the 20-high storey standing on the
    /// land at the view centre; otherwise the slice moves by one storey.
    /// </summary>
    internal void StepFloor(int direction)
    {
        if (_viewState.IsFullRange)
        {
            int land = _host.IsBooted ? _host.World.Map.GetTileZ(_host.X, _host.Y) : 0;
            _viewState.SetRange(land, land + WorldViewOverlay.Storey - 1);
        }
        else
        {
            int step = direction * WorldViewOverlay.Storey;
            int min = Math.Clamp(_viewState.ZMin + step, WorldViewState.Bottom, WorldViewState.Top);
            int max = Math.Clamp(_viewState.ZMax + step, WorldViewState.Bottom, WorldViewState.Top);
            if (min != _viewState.ZMin + step) max = min + (_viewState.ZMax - _viewState.ZMin);
            if (max != _viewState.ZMax + step) min = max - (_viewState.ZMax - _viewState.ZMin);
            _viewState.SetRange(min, max);
        }

        _status.Text = $"Showing Z {_viewState.ZMin}..{_viewState.ZMax}";
    }

    /// <summary>All heights: full range and no cutaway; again, back to the last slice.</summary>
    internal void ToggleAllHeights() => _overlay?.AllHeightsButton.EmitSignal(BaseButton.SignalName.Pressed);

    /// <summary>The hint line's view part: range, cutaway, placement outside the range.</summary>
    private string ViewHint()
    {
        string hint = "";
        if (!_viewState.IsFullRange) hint += $" · showing Z {_viewState.ZMin}..{_viewState.ZMax} · Erase and Hue act inside it";
        if (_host.CutawayAtCentre) hint += " · cut away above the view centre";
        int? place = Tool switch
        {
            WorldTool.Brush or WorldTool.Stamp when _recipe.FixedHeight => _recipe.Height,
            WorldTool.PlaceItem => _itemPlacementZ,
            _ => null,
        };
        if (Tool == WorldTool.PlaceItem && _itemPlacementZ is sbyte items) hint += $" · items at Z {items} (Esc: automatic)";
        if (place is int z && (z < _viewState.ZMin || z > _viewState.ZMax)) hint += $" · placing at Z {z}, outside the visible range";
        return hint;
    }

    private string ReadoutText(Vector2I? mouse)
    {
        if (mouse == null || _host.Picked is not GameObject o) return "";
        string what = o switch
        {
            Land => $"{_data?.NameOf(o.Graphic) ?? "land"} 0x{o.Graphic:X4}",
            Static or Multi => $"{_data?.NameOf(EditorData.LandCount + (uint)o.Graphic) ?? "static"} 0x{o.Graphic:X4}",
            _ => o.GetType().Name,
        };
        return $"map{_host.Facet} {o.X},{o.Y} · Z {o.Z} · {what}";
    }

    private void OnVisibilityChanged()
    {
        if (!IsVisibleInTree()) CancelPointer();
        ForgetPointer(); // the next event says where it is
        if (Visible)
        {
            TakeBack();
            EnsureBooted();
            _host.Invalidate();
        }
    }

    /// <summary>
    /// The world view's own pixels (its SubViewport): what the camera draws,
    /// in the camera's coordinates. Null when the view is not up. The Layers
    /// dock's area capture reads this, never the editor window: the window
    /// also holds UI, and its coordinates do not match the camera's.
    /// </summary>
    public Image CaptureView()
    {
        if (_viewport == null || !IsVisibleInTree())
        {
            return null;
        }

        FinishView(); // a view still loading ahead is finished first (WorldView.Ahead.cs)
        return _viewport.GetTexture().GetImage();
    }

    /// <summary>Starts the world if it has not started. False, with <see cref="Error"/>, if it cannot.</summary>
    public bool EnsureBooted()
    {
        if (_host.IsBooted)
        {
            return true;
        }

        if (_viewport == null)
        {
            _Ready();
        }

        if (_data == null || !_data.IsLoaded)
        {
            _status.Text = _data?.Error ?? "waiting for editor data...";
            return false;
        }

        _status.Text = "starting the world...";
        if (!_host.Boot(_canvas, _pending.facet, _pending.x, _pending.y, _data))
        {
            _status.Text = $"could not start: {_host.Error}";
            return false;
        }

        // Roofs is the profile's DrawRoofs, and Boot loads the profile with
        // roofs on: put the tick back.
        _host.ShowRoofs = GetToggle("Roofs") ?? true;
        _host.WaterStyle = GetToggle("Realtime water") == true ? "uo" : GUO.Renderer.Water.WaterRender.Classic;
        _host.Animate = GetToggle("Animation") ?? true;
        ApplyViewState();
        if (!_host.DepthPinAvailable)
        {
            _status.Text = "Stable view depth is unavailable in this build; the view cuts away at its centre";
        }

        // The world project (ADR-0011): whole replaced blocks over the
        // install, from UO_WORLD_PROJECT.
        try
        {
            string root = EditorData.Setting("UO_WORLD_PROJECT", "");
            if (root.Length == 0)
            {
                root = System.IO.Path.Combine(EditorData.RepoRoot, "build", "world", "default");
            }

            OpenProject(root);
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[GUO editor] world project: {ex.GetType().Name}: {ex.Message}");
        }

        // The project's replaced art, gumps and hues (ADR-0020), on the
        // world's own loaders, after editor data has loaded. OnAssetsApplied
        // also catches later imports and reverts.
        if (_data?.Assets != null)
        {
            _host.ApplyAssets(_data.Assets);
        }

        UpdateStatus();
        return true;
    }

    private void OnEditorDataLoaded()
    {
        if (IsInstanceValid(this) && Visible)
        {
            EnsureBooted();
        }
    }

    private void OnAssetsApplied()
    {
        _ghostTextures.Clear(); _previewArt = uint.MaxValue;
        if (IsInstanceValid(this) && _host.World != null && _data?.Assets != null)
        {
            _host.ApplyAssets(_data.Assets);
        }
    }

    /// <summary>Opens a world project (creating it if needed) and forgets the old one's undo history.</summary>
    public WorldProject OpenProject(string root)
    {
        EndGenerated();
        ResetMapContext();
        _editor.Clear();
        _projectError = null;
        WorldProject project;
        try
        {
            project = _host.OpenProject(root);
        }
        catch (Exception ex)
        {
            _projectError = $"world project not open: {ex.Message}";
            _status.Text = _projectError;
            throw;
        }

        RefreshBoundaries();
        _mapLayers.ProjectChanged();
        _modeNode?.Invalidate();
        _objects.Open(project?.Root);
        LoadBrushPresets();
        UpdateStatus();
        if (_host.CloseWarning is { } warning) _status.Text = warning;
        return project;
    }

    /// <summary>Re-reads the world project from disk and lays it over the map again.</summary>
    public int ReloadOverlay()
    {
        CancelPointer();
        bool recovered;
        try
        {
            recovered = _host.Project?.RecoverBlockTransaction() == true;
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            GD.PushError($"World project recovery: {ex.Message}");
            _status.Text = $"Could not recover an interrupted edit. {ex.Message}";
            return 0;
        }
        int n = _host.ApplyOverlay();
        UpdateStatus();
        if (recovered) _status.Text = "Recovered an interrupted block edit and reloaded the project.";
        return n;
    }

    /// <summary>Moves the view; starts the world first if needed.</summary>
    public bool GoTo(int facet, int x, int y)
    {
        _stackIndex = -1;
        _lastDrawMouse = null;
        _pending = (facet, x, y);
        if (!EnsureBooted())
        {
            return false;
        }

        int before = _host.Facet;
        if (facet != before) ResetMapContext();
        bool ok = _host.GoTo(facet, x, y);
        if (facet != before) RefreshBoundaries();
        if (_host.Facet != before)
        {
            _objects.Redraw();
        }

        UpdateStatus();
        return ok;
    }

    private void OnCoords(string text)
    {
        string[] p = (text ?? "").Split(',', ' ', StringSplitOptions.RemoveEmptyEntries);
        if (p.Length >= 2
            && int.TryParse(p[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int x)
            && int.TryParse(p[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int y))
        {
            GoTo(_host.IsBooted ? _host.Facet : _pending.facet, x, y);
        }
    }

    private void UpdateStatus()
    {
        if (!_host.IsBooted)
        {
            return;
        }

        _facet.Select(_facet.GetItemIndex(_host.Facet));
        _coords.Text = $"{_host.X},{_host.Y}";
        // A result someone else wrote stays readable for four seconds.
        if (_status.Text != _autoStatus && _status.Text.Length > 0 && Godot.Time.GetTicksMsec() - _seenStatusAt < 4000)
        {
            return;
        }

        string project = _host.Project != null ? $"project {_host.Project.Name} ({_host.Project.BlockCount(_host.Facet)} blocks here)   " : "";
        _autoStatus = _host.Project?.SaveFailure ?? (_host.Project == null && _projectError != null ? _projectError
            : $"{project}zoom {_host.Scene.Camera.Zoom:0.0}   {_host.Scene.RenderedObjectsCount} objects   (arrows / right-drag pan, wheel zoom, click inspects)");
        _status.Text = _autoStatus;
        _seenStatus = _autoStatus;
    }

    public override void _Process(double delta)
    {
        // The writer works on its own thread: the status line hears of its failure here, whichever view is in front.
        if (_host?.Project?.TakeSaveFailure() is { } failure)
        {
            _status.Text = failure;
            GD.PushError($"[GUO editor] {failure}");
        }

        if (Lent)
        {
            _wasLent = true;
            return;
        }

        if (!_host.IsBooted || _viewport == null)
        {
            return;
        }

        if (!Visible)
        {
            _host.Rest();
            return;
        }

        PostAfterFrame(); // loading ahead, freeing blocks and the pause, after this frame's draw (WorldView.Pace.cs)

        // Reading a label's text copies it out of the engine: ten times a second is enough for a four second hold.
        ulong now = Godot.Time.GetTicksMsec();
        if (now - _statusReadAt >= 100)
        {
            _statusReadAt = now;
            string status = _status.Text;
            if (status != _seenStatus)
            {
                _seenStatus = status;
                _seenStatusAt = now;
            }
        }

        NoticeHandBack();
        NoticeWindow(DisplayServer.WindowCanDraw(GetWindow().GetWindowId()));
        // Another view mode is in front: it draws and picks for itself.
        if (_activeMode != null)
        {
            _readout?.Show("");
            _host.Rest();
            return;
        }

        Vector2I size = _viewport.Size;
        if (_data != null && _brush != null && _brush.Edit?.HasFocus() != true)
        {
            // Follow a pick made in UO Assets or the brush library, ground included, but never under the user's typing.
            bool land = _data.CurrentArt < EditorData.LandCount;
            int id = (int)(land ? _data.CurrentArt : _data.CurrentArt - EditorData.LandCount);
            AssetPickKind kind = land ? AssetPickKind.Land : AssetPickKind.Static;
            if (_brush.Kind != kind || _brush.Value != id)
            {
                _brush.Kind = kind;
                _brush.Value = id;
            }
        }

        _guides.Hover = _host.Picked is GameObject hover ? (hover.X, hover.Y) : null;
        UpdateWorkspace(delta);
        UpdateModeUi();
        Vector2I? mouse = ForcedMouse ?? (_pointerAt is { } local && new Rect2(Vector2.Zero, _container.Size).HasPoint(local) && !OverOverlay(local)
            ? new Vector2I((int)local.X, (int)local.Y)
            : null);
        CellGeometry liveGeo = _mapLayers.Live.On && mouse != null ? CellGeometry.From(_host) : null;
        string tip = liveGeo != null ? _mapLayers.Live.Hover(liveGeo.Facet, mouse.Value, liveGeo.Project) : "";
        if (tip != _containerTip) _container.TooltipText = _containerTip = tip;

        try
        {
            long drawn = _host.DrawCount;
            DrawIfChanged(size, mouse);
            _readout?.Show(ReadoutText(mouse));
            if (_painting && mouse != null) ExtendStroke();
            _guides.MoveSource = _moving is Guid source ? _objects.Objects?.Find(source) switch
            {
                ShardItem item => (item.X, item.Y),
                ShardSpawner spawner => (spawner.X, spawner.Y),
                _ => null,
            } : null;
            if (BoundaryTool) UpdateBoundaryPointer(mouse);
            if (_pointerDragged && _selectionStart is { } start && _host.Picked is GameObject end && mouse != null)
                PreviewArea(start, (end.X, end.Y));
            RefreshGuides(_host.DrawCount != drawn);
            HoldDragPace();
        }
        catch (Exception ex)
        {
            RestoreDragPace();
            _status.Text = $"draw failed: {ex.GetType().Name}: {ex.Message}";
            GD.PrintErr($"[GUO editor] world draw: {ex}");
            SetProcess(false);
        }
    }

    // The overlay sits on the map; the pointer over it is not over the map.
    private bool OverOverlay(Vector2 local)
    {
        if (_overlay == null || !_overlay.Visible) return false;
        return _overlay.GetGlobalRect().HasPoint(_container.GetGlobalTransform() * local);
    }

    /// <summary>The pointer's place over the map as the view knows it (the checks).</summary>
    internal Vector2? PointerAt => _pointerAt;

    // The pointer came over the map, perhaps without moving (a tab or a popup changed under it): ask once.
    private void ReadPointer() => _pointerAt = _container.GetLocalMousePosition();

    private void ForgetPointer() => _pointerAt = null;

    private void OnInput(InputEvent e)
    {
        if (e is InputEventMouse at) _pointerAt = at.Position;
        if (!_host.IsBooted)
        {
            return;
        }

        if (WorkspaceInput(e)) { _container.AcceptEvent(); return; }
        if (_pointerButton != MouseButton.None &&
            (e is InputEventKey || e is InputEventMouseButton { ButtonIndex: MouseButton.WheelUp or MouseButton.WheelDown }))
        {
            _container.AcceptEvent();
            return;
        }

        switch (e)
        {
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelUp }:
                _lastDrawMouse = null;
                _host.Scene.Camera.ZoomIn();
                UpdateStatus();
                break;
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelDown }:
                _lastDrawMouse = null;
                _host.Scene.Camera.ZoomOut();
                UpdateStatus();
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.Left or MouseButton.Right or MouseButton.Middle } button:
                HandlePointerButton(button);
                HoldDragPace();
                _container.AcceptEvent();
                break;
            case InputEventMouseMotion motion when _pointerButton != MouseButton.None:
                _pointerTravel += motion.Relative;
                _pointerDragged |= _pointerTravel.LengthSquared() >= 64;
                if (_pointerPan && (_pointerDragged || _pointerButton != MouseButton.Right))
                {
                    Pan(_pointerTravel);
                    _pointerTravel = Vector2.Zero;
                }
                else if (_painting && ForcedMouse != null)
                {
                    // The tour drives the same handler without the OS pointer.
                    ExtendStroke();
                }
                HoldDragPace();
                _container.AcceptEvent();
                break;
            case InputEventKey { Pressed: true, CtrlPressed: true, Keycode: Key.Z } z:
                if (z.ShiftPressed)
                {
                    _editor.Redo();
                }
                else
                {
                    _editor.Undo();
                }

                _container.AcceptEvent();
                break;
            case InputEventKey { Pressed: true, CtrlPressed: true, Keycode: Key.Y }:
                _editor.Redo();
                _container.AcceptEvent();
                break;
            case InputEventKey { Pressed: true } k:
                int dx = 0, dy = 0;
                switch (k.Keycode)
                {
                    case Key.Up: dx = -1; dy = -1; break;
                    case Key.Down: dx = 1; dy = 1; break;
                    case Key.Left: dx = -1; dy = 1; break;
                    case Key.Right: dx = 1; dy = -1; break;
                }

                if (dx != 0 || dy != 0)
                {
                    int step = k.ShiftPressed ? 8 : 1;
                    GoTo(_host.Facet, _host.X + dx * step, _host.Y + dy * step);
                    _container.AcceptEvent();
                }

                break;
        }
    }

    private void RefreshPointerPick(Vector2 position)
    {
        var mouse = ForcedMouse ?? new Vector2I((int)position.X, (int)position.Y);
        bool loaded = _host.FinishLoading(); // a pick needs every block of the view
        if (!loaded && _lastDrawMouse == mouse && !_host.PickStale(_viewport.Size, mouse)) return;
        _host.Draw(_canvas, _viewport.Size, mouse);
        _lastDrawMouse = mouse;
    }

    private void HandlePointerButton(InputEventMouseButton button)
    {
        if (button.Pressed)
        {
            if (_pointerButton != MouseButton.None) return;
            _container.GrabFocus();
            _pointerButton = button.ButtonIndex;
            _pointerPan = button.ButtonIndex != MouseButton.Left || _spacePan;
            _pointerTravel = Vector2.Zero;
            if (_pointerPan) return;

            RefreshPointerPick(button.Position);
            if (_host.Picked is GameObject clicked && _stackCell != ((int)clicked.X, (int)clicked.Y))
                _stackIndex = -1;

            if (BoundaryTool)
            {
                BeginBoundaryPointer(button.Position);
            }
            else if (Tool == WorldTool.Brush)
            {
                BeginStroke();
            }
            else if (Tool is WorldTool.Select or WorldTool.Area)
            {
                if (_host.Picked is GameObject at) _selectionStart = (at.X, at.Y);
            }
            else
            {
                ApplyTool(button.ShiftPressed);
            }
            return;
        }

        if (button.ButtonIndex != _pointerButton) return;
        var start = _selectionStart;
        bool dragged = _pointerDragged;
        bool pan = _pointerPan;
        _pointerButton = MouseButton.None;
        _pointerDragged = _pointerPan = false;
        _selectionStart = null;
        if (pan)
        {
            if (button.ButtonIndex == MouseButton.Right && !dragged)
            {
                RefreshPointerPick(button.Position);
                ShowMapMenu();
            }
            return;
        }

        if (BoundaryTool)
        {
            RefreshPointerPick(button.Position);
            FinishBoundaryPointer(dragged);
        }
        else if (_painting)
        {
            RefreshPointerPick(button.Position);
            ExtendStroke();
            _painting = false;
            CommitStroke();
        }
        else if (Tool is WorldTool.Select or WorldTool.Area)
        {
            RefreshPointerPick(button.Position);
            _guides.Area = Area;
            if (dragged && start is { } corner && _host.Picked is GameObject end)
            {
                SetArea(corner.X, corner.Y, end.X, end.Y);
                ShowAreaSize();
            }
            else if (!dragged && Tool == WorldTool.Area)
            {
                ApplyTool();
            }
            else if (!dragged)
            {
                if (_host.Picked is GameObject at)
                {
                    SetArea(at.X, at.Y, at.X, at.Y);
                    if (_modeNode.ModeName == "Reachability") _modeNode.SetOrigin(at.X, at.Y, StandZ(at));
                }
                else ClearArea();
                InspectPicked();
            }
        }
    }

    private void CancelPointer()
    {
        RestoreDragPace();
        _pointerButton = MouseButton.None;
        _pointerPan = _pointerDragged = _spacePan = _painting = false;
        _selectionStart = _lastStroke = null;
        _strokeRecipe = null;
        _strokeCapped = false;
        CancelBoundaryPointer();
        _stroke.Clear();
        if (_guides != null) _guides.Area = BoundaryTool ? null : Area;
    }

    private void ResetMapContext()
    {
        CancelPointer();
        ClearBoundary();
        _itemPlacementZ = null;
        ClearArea();
        _moving = null;
        _stackCell = _nearbyCenter = null;
        _pinNearby?.SetPressedNoSignal(false);
        _stackIndex = -1;
        _stackEntries.Clear();
        _stack?.Clear();
        _mapLayers.Route.Clear();
        _mapLayers.Measure.Clear();
        _lastDrawMouse = null;
    }

    /// <summary>
    /// A drag moves the world with the pointer, pixel by pixel (WorldHost.Camera.cs).
    /// </summary>
    private void Pan(Vector2 relative)
    {
        (int x, int y) = (_host.X, _host.Y);
        float zoom = _host.Scene.Camera.Zoom;
        _host.PanBy(-relative.X * zoom, -relative.Y * zoom);
        _stackIndex = -1;
        _lastDrawMouse = null;
        _pending = (_host.Facet, _host.X, _host.Y);
        if (_host.X != x || _host.Y != y)
        {
            UpdateStatus();
        }
    }

    private static MenuButton Menu(HBoxContainer bar, string text, string tip)
    {
        // The editor theme draws a MenuButton flat, as a label; the Button
        // variation and OptionButton's arrow make it read as the dropdown
        // button it is, beside Pick and Set Z / hue.
        var m = new MenuButton
        {
            Text = text,
            TooltipText = tip,
            Flat = false,
            ThemeTypeVariation = "Button",
            Icon = EditorInterface.Singleton.GetEditorTheme()?.GetIcon("GuiOptionArrow", "EditorIcons"),
            IconAlignment = HorizontalAlignment.Right,
        };
        bar.AddChild(m);
        // Stay open while ticking several items.
        m.GetPopup().HideOnCheckableItemSelection = false;
        return m;
    }

    private readonly System.Collections.Generic.Dictionary<string, (PopupMenu Menu, int Id, Action<bool> Set)> _toggles = new();

    private void MenuToggle(MenuButton menu, string text, bool on, Action<bool> set)
    {
        PopupMenu pm = menu.GetPopup();
        int id = pm.ItemCount;
        pm.AddCheckItem(text, id);
        pm.SetItemChecked(id, on);
        _toggles[text] = (pm, id, set);
        pm.IdPressed += i =>
        {
            if (i != id)
            {
                return;
            }

            bool now = !pm.IsItemChecked(id);
            pm.SetItemChecked(id, now);
            set(now);
            RememberLayerTicks();
        };
    }

    // The Layers ticks for this editor session, kept on the editor rather than on
    // this object: an assembly reload or a plugin re-enable builds a new
    // World tab, and the ticks come back with it. Never written to disk.
    private const string LayerTicksMeta = "guo_world_layer_ticks";

    private void RememberLayerTicks()
    {
        PopupMenu pm = _layers?.GetPopup();
        if (pm == null)
        {
            return;
        }

        var ticks = new Godot.Collections.Dictionary<string, bool>();
        for (int i = 0; i < pm.ItemCount; i++)
        {
            ticks[pm.GetItemText(i)] = pm.IsItemChecked(i);
        }

        foreach (var (label, v) in _virtualToggles)
        {
            ticks[label] = v.Get();
        }

        EditorInterface.Singleton.SetMeta(LayerTicksMeta, ticks);
        SyncIconToggles();
    }

    /// <summary>The session's Layers ticks by label; empty until one is changed.</summary>
    internal static System.Collections.Generic.IReadOnlyDictionary<string, bool> SessionLayerTicks =>
        EditorInterface.Singleton.HasMeta(LayerTicksMeta)
            ? new System.Collections.Generic.Dictionary<string, bool>(EditorInterface.Singleton.GetMeta(LayerTicksMeta).AsGodotDictionary<string, bool>())
            : new System.Collections.Generic.Dictionary<string, bool>();

    private void RestoreLayerTicks()
    {
        PopupMenu pm = _layers.GetPopup();
        foreach (var (label, on) in SessionLayerTicks)
        {
            if (_toggles.TryGetValue(label, out var t) && t.Menu == pm && t.Menu.IsItemChecked(t.Id) != on)
            {
                SetToggle(label, on);
            }
            else if (_virtualToggles.TryGetValue(label, out var v) && v.Get() != on)
            {
                SetToggle(label, on);
            }
        }
    }

    /// <summary>The Layers and Guides menu items by name (Land, Statics, Multis, Roofs, Objects, Grid, Altitude, Blocks, ...), for F3.</summary>
    internal System.Collections.Generic.IReadOnlyList<string> ToggleNames => _toggles.Keys.Concat(_virtualToggles.Keys).ToList();

    /// <summary>A layer or guide's state; null when there is no such toggle (or the tab has not been built).</summary>
    internal bool? GetToggle(string name) => _toggles.TryGetValue(name, out var t) ? t.Menu.IsItemChecked(t.Id)
        : _virtualToggles.TryGetValue(name, out var v) ? v.Get() : null;

    /// <summary>Sets a layer or guide through its menu item, so the menu and the world agree.</summary>
    internal bool SetToggle(string name, bool on)
    {
        if (_virtualToggles.TryGetValue(name, out var v))
        {
            v.Set(on);
            RememberLayerTicks();
            return true;
        }

        if (!_toggles.TryGetValue(name, out var t))
        {
            return false;
        }

        t.Menu.SetItemChecked(t.Id, on);
        t.Set(on);
        RememberLayerTicks();
        return true;
    }

    /// <summary>Fired by the PickRegion tool: facet and cell that was clicked.</summary>
    public Action<int, int, int> RegionClick;

    /// <summary>
    /// The current tool on what the game's picking found under the pointer.
    /// Returns a line saying what happened.
    /// </summary>
    public string ApplyTool(bool big = false)
    {
        if ((Tool is WorldTool.Erase or WorldTool.Hue) && _stackIndex >= 0 &&
            _stackIndex < _stackEntries.Count && _stackEntries[_stackIndex] is { Land: false } entry)
        {
            bool erase = Tool == WorldTool.Erase;
            EditStackRow(entry, $"{Tool}: 0x{entry.Id:X4} at {entry.X},{entry.Y} Z {entry.Z}", item =>
            {
                if (erase) return null;
                item.Hue = BrushHue;
                return item;
            });
            return _status.Text;
        }
        if (EffectivePicked() is not GameObject o)
        {
            return _status.Text = "nothing under the pointer";
        }

        int facet = _host.Facet;
        bool done;
        switch (Tool)
        {
            case WorldTool.Stamp:
            {
                uint art = _data?.CurrentArt ?? 0;
                if (art < EditorData.LandCount)
                {
                    return _status.Text = "Stamp needs an item: choose one in the brush library or UO Assets > Art (Statics)";
                }

                // On top of what was clicked: a static's top, or the land.
                sbyte z = _recipe.FixedHeight ? (sbyte)_recipe.Height : o is Static st ? (sbyte)Math.Min(127, st.Z + st.ItemData.Height) : o.Z;
                var stampCell = BrushCell(o);
                done = _editor.Stamp(facet, stampCell.X, stampCell.Y, z, (ushort)(art - EditorData.LandCount), BrushHue);
                break;
            }

            case WorldTool.Erase:
                if (o is not Static es)
                {
                    return _status.Text = $"Erase takes an item; that is {Plain(o)}";
                }

                done = _editor.Erase(facet, es.X, es.Y, es.Z, es.Graphic, es.Hue);
                break;

            case WorldTool.Raise:
            case WorldTool.Lower:
                if (_lockTerrain?.ButtonPressed == true) return _status.Text = "Terrain is locked";
                int step = (big ? 5 : 1) * (Tool == WorldTool.Raise ? 1 : -1);
                done = _editor.Altitude(facet, o.X, o.Y, step);
                break;

            case WorldTool.Hue:
                if (o is not Static hs)
                {
                    return _status.Text = $"Hue takes an item; that is {Plain(o)}";
                }

                done = _editor.SetHue(facet, hs.X, hs.Y, hs.Z, hs.Graphic, BrushHue, hs.Hue);
                break;

            case WorldTool.PlaceItem:
            case WorldTool.PlaceSpawner:
            case WorldTool.MoveObject:
            case WorldTool.DeleteObject:
                return ApplyObjectTool(o);

            case WorldTool.Area:
                SetAreaCorner(o.X, o.Y);
                return _status.Text;

            case WorldTool.PickRegion:
                RegionClick?.Invoke(facet, o.X, o.Y);
                return _status.Text;

            case WorldTool.Measure:
            case WorldTool.Route:
            case WorldTool.Pin:
                return _status.Text = ApplyMapTool(o.X, o.Y, StandZ(o));

            default:
                InspectPicked();
                return "inspected";
        }

        if (!done)
        {
            if (_host.Project != null && _editor.LastFailure is { } failure) return _status.Text = failure;
            string why = _host.Project == null ? "no world project is open" : "nothing changed";
            _status.Text = $"{ToolName(Tool)}: {why}";
            return why;
        }

        return _editor.LastWhat;
    }

    /// <summary>What a clicked object is, in words, for a refusal ("the ground", "a creature").</summary>
    private static string Plain(GameObject o) => o switch
    {
        Land => "the ground",
        Mobile => "a creature or player",
        Item => "an object from the shard",
        _ => "not an item",
    };

    private (int X, int Y)? _areaA, _areaB;

    /// <summary>The rectangle the Area tool selected, corners in either order, or null.</summary>
    public (int X0, int Y0, int X1, int Y1)? Area =>
        _areaA is { } a && _areaB is { } b ? (Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y)) : null;

    /// <summary>Raised with a name and the parts when the area is taken into a multi (the plugin opens the Multi Editor).</summary>
    internal Action<string, System.Collections.Generic.List<MultiPart>> AreaToMulti { get; set; }

    /// <summary>The Area tool's click: the first sets a corner, the second the other, a third starts again.</summary>
    public void SetAreaCorner(int x, int y)
    {
        if (_areaA == null || _areaB != null)
        {
            _areaA = (x, y);
            _areaB = null;
            _status.Text = $"Area: corner {x},{y}; click the other corner";
        }
        else
        {
            _areaB = (x, y);
            ShowAreaSize();
        }

        _guides.Area = Area ?? (_areaA is { } c ? (c.X, c.Y, c.X, c.Y) : null);
    }

    private void ShowAreaSize()
    {
        if (Area is { } a)
            _status.Text = $"Selection: {a.X1 - a.X0 + 1} × {a.Y1 - a.Y0 + 1} cells · right-click for actions";
    }

    private void PreviewArea((int X, int Y) a, (int X, int Y) b)
    {
        _guides.Area = (Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));
        _status.Text = $"Area: {Math.Abs(a.X - b.X) + 1} × {Math.Abs(a.Y - b.Y) + 1} cells · release to select";
    }

    private void ClearArea()
    {
        _areaA = _areaB = null;
        if (_guides != null) _guides.Area = null;
    }

    /// <summary>Sets both corners at once (the smoke check, F3).</summary>
    public void SetArea(int x0, int y0, int x1, int y1)
    {
        _areaA = (x0, y0);
        _areaB = (x1, y1);
        _guides.Area = Area;
    }

    /// <summary>
    /// The statics inside the area (the project's blocks first, else the map's), centred on the area and
    /// re-based on the land's z at its middle, as a multi's parts. The land itself is not taken.
    /// </summary>
    public System.Collections.Generic.List<MultiPart> AreaParts(out string name)
    {
        name = null;
        if (Area is not { } a || !_host.IsBooted)
        {
            return null;
        }

        int cx = (a.X0 + a.X1) / 2, cy = (a.Y0 + a.Y1) / 2;
        int baseZ = _host.World.Map.GetTileZ(cx, cy);
        name = $"world_{_host.Facet}_{a.X0}_{a.Y0}";
        return _editor.StaticsInRect(_host.Facet, a.X0, a.Y0, a.X1, a.Y1)
            .OrderBy(t => t.X).ThenBy(t => t.Y).ThenBy(t => t.S.Z)
            .Select(t => new MultiPart { Id = t.S.Id, X = (short)(t.X - cx), Y = (short)(t.Y - cy), Z = (short)(t.S.Z - baseZ), Shown = true, Hue = t.S.Hue })
            .ToList();
    }

    /// <summary>Takes the area's statics into a new multi in the Multi Editor (ADR-0031). Returns how many.</summary>
    public int SaveAreaAsMulti()
    {
        var parts = AreaParts(out string name);
        if (parts == null)
        {
            _status.Text = "Area to multi: pick two corners with the Area tool first";
            return 0;
        }

        if (parts.Count == 0)
        {
            _status.Text = "Area to multi: there are no items in that rectangle";
            return 0;
        }

        AreaToMulti?.Invoke(name, parts);
        _status.Text = $"Area to multi: {parts.Count} items opened in the Multis tab as a new building; its Back to World button returns here";
        return parts.Count;
    }

    private const uint PreviewSerial = 0x4000_F001;

    /// <summary>
    /// Goes to a cell and draws one frame synchronously, then reports what the
    /// live scene hook drew for a staged splat. The smoke check: _Process only
    /// runs while this tab is visible, so a hidden world would never draw.
    /// </summary>
    internal (int Level, int Drawn) ProbeSplat(string name, int facet, int x, int y)
    {
        if (!EnsureBooted() || _canvas == null)
        {
            return (-2, 0);
        }

        GoTo(facet, x, y);
        _host.FinishLoading(); // the splat's block must be loaded for this one frame
        Vector2I size = _viewport?.Size ?? new Vector2I(800, 600);
        _host.Draw(_canvas, size, null);
        return _host.Scene == null ? (-2, 0) : _host.Scene.SplatDrawn(name);
    }

    /// <summary>Places a multi (one the Multi Editor wrote to a stage, say) beside the view centre. False when the world is not up.</summary>
    public bool PreviewMulti(int id)
    {
        if (!_host.IsBooted)
        {
            return false;
        }

        _host.RemoveServerObject(PreviewSerial);
        int x = _host.X + 4, y = _host.Y;
        return _host.PlaceServerMulti(PreviewSerial, (ushort)id, (ushort)x, (ushort)y, _host.World.Map.GetTileZ(x, y)) != null;
    }

    /// <summary>The world-object tools (ADR-0014) on the picked object or cell.</summary>
    private string ApplyObjectTool(GameObject o)
    {
        if (_objects.Objects == null)
        {
            return _status.Text = "no world project is open";
        }

        int facet = _host.Facet;
        Guid? picked = _objects.IdOf(o);

        // On top of what was clicked, as Stamp does.
        sbyte z = o is Static st ? (sbyte)Math.Min(127, st.Z + st.ItemData.Height) : o.Z;
        switch (Tool)
        {
            case WorldTool.PlaceItem:
            {
                uint art = _data?.CurrentArt ?? 0;
                if (art < EditorData.LandCount)
                {
                    return _status.Text = "Place item needs an item: choose one in the brush library or UO Assets > Art (Statics)";
                }

                _objects.PlaceItem(facet, o.X, o.Y, _itemPlacementZ ?? z, (ushort)(art - EditorData.LandCount), BrushHue);
                break;
            }

            case WorldTool.PlaceSpawner:
                if (_objects.PlaceSpawner(facet, o.X, o.Y, z, _spawnEntry?.Text) == null)
                {
                    return _status.Text = "Place spawner needs a creature name in the spawns box";
                }

                break;

            case WorldTool.MoveObject:
                if (_moving == null)
                {
                    if (picked == null)
                    {
                        return _status.Text = "Move object: click one of the project's objects first";
                    }

                    _moving = picked;
                    return _status.Text = "Move object: now click where it goes";
                }

                _objects.Move(_moving.Value, facet, o.X, o.Y, o is Item ? o.Z : z);
                _moving = null;
                break;

            case WorldTool.DeleteObject:
                if (picked == null || !_objects.Delete(picked.Value))
                {
                    return _status.Text = "Delete object takes one of the project's objects";
                }

                break;
        }

        return _status.Text;
    }

    /// <summary>Inspects what the game's picking found under the pointer on the last frame.</summary>
    public Inspection InspectPicked()
    {
        if (EffectivePicked() is not GameObject o)
        {
            _status.Text = "Nothing under the pointer";
            Inspect?.Invoke(new Inspection { Source = "World", Title = "No tile selected", Text = "Click a visible tile to inspect it." });
            return null;
        }

        bool land = o is Land;
        uint index = land ? o.Graphic : EditorData.LandCount + o.Graphic;
        var sb = new StringBuilder();
        sb.Append($"[b]{o.GetType().Name} 0x{o.Graphic:X4}[/b] at map{_host.Facet} {o.X},{o.Y} z {o.Z}\n");
        sb.Append($"block {o.X >> 3},{o.Y >> 3}   cell {o.X & 7},{o.Y & 7}\n");
        if (o.Hue != 0)
        {
            sb.Append($"hue 0x{o.Hue:X4}\n");
        }

        if (_data != null && _data.IsLoaded)
        {
            sb.Append($"name {_data.NameOf(index)}\n");
        }

        sb.Append("(picked by the game's own PixelPicker)\n");
        var inspection = Inspection.Still("World", $"{o.X},{o.Y}", _data?.ArtImage(index), sb.ToString());
        // Items hang their pixels in the static archive under the same
        // LandCount + graphic index, so they bind like statics. Mobiles do
        // not: their graphic is a body id, not static art.
        if (_data?.IsLoaded == true && o is Land or Static or Item)
        {
            AssetActions.Add(inspection, _data, land ? AssetKind.Land : AssetKind.Static, o.Graphic, inspection.Image);
        }
        Inspect?.Invoke(inspection);
        return inspection;
    }

    /// <summary>
    /// Pins the world viewport to an exact size (a parity shot matching the
    /// client's 600x480 world view), or back to filling the tab with null.
    /// </summary>
    public void SetFixedSize(Vector2I? size)
    {
        if (_container == null)
        {
            return;
        }

        _container.Stretch = size == null;
        if (size is { } s)
        {
            _container.SetAnchorsPreset(LayoutPreset.TopLeft);
            _container.CustomMinimumSize = new Vector2(s.X, s.Y);
            _container.Size = new Vector2(s.X, s.Y);
            _stage.CustomMinimumSize = new Vector2(s.X, s.Y);
            _stage.SizeFlagsHorizontal = SizeFlags.ShrinkBegin;
            _stage.SizeFlagsVertical = SizeFlags.ShrinkBegin;
            _viewport.Size = s;
        }
        else
        {
            _container.CustomMinimumSize = Vector2.Zero;
            _container.SetAnchorsPreset(LayoutPreset.FullRect);
            _stage.CustomMinimumSize = Vector2.Zero;
            _stage.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            _stage.SizeFlagsVertical = SizeFlags.ExpandFill;
        }
    }

    /// <summary>The viewport's last frame, for the smoke check. Null headless.</summary>
    public Image Capture()
    {
        if (DisplayServer.GetName() == "headless")
        {
            return null;
        }

        FinishView();
        return _viewport?.GetTexture()?.GetImage();
    }

    public void Shutdown()
    {
        _water?.Shutdown();
        _brushArt?.Shutdown();
        if (_data != null) _data.Loaded -= OnBrushDataLoaded;
        SetProcess(false);
        RestoreDragPace();
        VisibilityChanged -= OnVisibilityChanged;
        if (_container != null)
        {
            _container.GuiInput -= OnInput;
            _container.FocusExited -= CancelPointer;
            _container.MouseEntered -= ReadPointer;
            _container.MouseExited -= ForgetPointer;
        }

        if (_data != null)
        {
            _data.AssetsApplied -= OnAssetsApplied;
            _data.Loaded -= OnEditorDataLoaded;
        }

        _modeNode?.Detach();
        _host.Dispose();
    }
}
#endif
