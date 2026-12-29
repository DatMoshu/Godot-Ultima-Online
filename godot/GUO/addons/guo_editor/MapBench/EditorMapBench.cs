#if TOOLS
namespace GUO.Editor;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using GUO.Game.Scenes;
using GUO.Renderer;

/// <summary>
/// The World tab's speed measurement, driven by tools/map_editor_bench. Present
/// only when the editor was started with <c>-- --guo-editor-map-bench DIR</c>.
/// It walks the shared course (routes, jumps, edits) through the same calls
/// the mouse and keys use, pushes synthetic input through Godot's input queue
/// for latency, writes <c>result.json</c> (guo-map-editor-bench/2) and quits.
/// It only measures: nothing here makes the view faster or slower on purpose.
/// </summary>
/// <remarks>
/// <para>
/// It saves edits, so before it changes a window or a cell it checks that the
/// world project is the fresh one its launcher made for this run (BenchSafety).
/// </para>
/// <para>
/// A frame ends in C#'s end-of-frame callback of a frame that was drawn: the
/// first thing after the draw and its swap, and before the next input is read.
/// It is posted from process_frame, so it runs before anything a node posts
/// later (the World tab's pause). Processor time counts from one such end to
/// the next, less the thread time this instrument itself takes.
/// </para>
/// </remarks>
[Tool]
public partial class EditorMapBench : Node
{
    public const string Flag = "--guo-editor-map-bench";
    private const string CourseFlag = "--guo-bench-course";
    private const string ProjectFlag = "--guo-bench-project";
    private const string TokenFlag = "--guo-bench-token";
    private const string CoverFlag = "--guo-bench-cover-screen";
    private const string ArmFlag = "--guo-bench-arm";
    private const string PaceFlag = "--guo-bench-pace";
    private const string ZoomFlag = "--guo-bench-zoom";
    private const string PassesFlag = "--guo-bench-passes";
    private const string RoutesFlag = "--guo-bench-routes";
    private const string PhasesFlag = "--guo-bench-phases";
    private const string SeedFlag = "--guo-bench-seed";
    private const string SleepSetting = "interface/editor/timers/low_processor_mode_sleep_usec";
    private const double WatchdogSeconds = 900;
    /// <summary>A key or drag not shown after this long is given up.</summary>
    private const double MissedMs = 2000;
    private const int DragSamples = 40;

    private readonly string _out;
    private readonly EditorData _data;
    private readonly WorldView _world;

    private BenchCourse _course;
    private BenchNewer _newer;
    private string _arm = "shipped", _pace = "shipped", _project, _token;
    private double _zoom = 1.0;
    private int _passes = 2, _seed = 20261228;
    private HashSet<string> _routeFilter;
    private HashSet<string> _phases = new() { "routes", "latency-check", "jumps", "edits", "pictures" };
    private bool _stageRun;

    private readonly List<string> _notes = new(), _problems = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private bool _connected, _complete, _quitting, _restored, _animated;

    // Per frame.
    private long _frames, _frameStart, _preDraw, _lastPresent, _allocAtStart, _postDrawAt;
    private int _framesDrawn;
    private bool _endPosted;
    private long _drawCountSeen;
    private readonly List<double> _afterPostDrawMs = new(65536), _pauseMs = new(65536);
    private PropertyInfo _viewPause;
    // Thread time, in BenchThreadTime.Stamp units: at this frame's start and at the last presented frame's end, and the
    // instrument's own, all of it so far and as of that end.
    private long _cpuStart, _cpuPrevEnd, _obsTotal, _obsAtPrevEnd;
    private readonly double _baseMHz = BenchThreadTime.BaseClockMHz();
    private readonly double _cpuPerMs = BenchThreadTime.UnitsPerMs();
    private int _land, _statics;
    private readonly double[] _stageMs = new double[(int)PerfStages.Stage.Count];
    private readonly int[] _stageDrawn = new int[(int)PerfStages.Stage.Count];
    private long _viewStart, _viewEnd;
    private Func<bool> _tick;
    private TaskCompletionSource<bool> _tickDone;

    // Route recording, the camera and latency.
    private readonly List<BenchRoute> _routes = new();
    private BenchRoute _rec;
    private bool _recordFrames, _steering, _drags;
    private BenchInjector _injector;
    private int _handledSample = -1, _commandedSample = -1;
    private int _keyOffset; // cells the arrow keys have moved the camera off the route
    private double _camX = double.NaN, _camY = double.NaN;
    private Random _rng, _otherRng;

    // Edits and jumps.
    private BenchWatch _watch;
    private readonly List<BenchJump> _jumps = new();
    private readonly List<BenchEdit> _edits = new();
    private int _removed = -1; // statics the last delete took out; -1 when the edit was not a delete

    // The latency check reads pixels back: the frame each sample's effect first shows in.
    private List<(long At, int Changed)> _checkFrames;
    private byte[] _checkBefore;
    private Rect2I _checkRegion;
    private readonly List<Dictionary<string, object>> _latencyCheck = new();

    private readonly List<Rid> _viewports = new();
    private readonly Dictionary<string, object> _machine = new();
    private readonly Dictionary<string, object> _view = new();
    private readonly Dictionary<string, object> _paceSettings = new();
    private Action _restoreChrome;
    private bool _windowSaved, _viewChanged, _paceApplied, _savedLowProcessor, _savedNoFocus, _savedOnTop;
    private DisplayServer.WindowMode _savedMode;
    private int _savedScreen;
    private DisplayServer.VSyncMode _savedVsync;
    private int _savedMaxFps, _savedSleep, _maxFpsUsed;
    private string _vsyncUsed = "unknown";
    private int _paceFights;
    private Node _viewBefore, _viewAfter;
    private int _savedViewPriority;

    public EditorMapBench() : this(null, null, null)
    {
    }

    public EditorMapBench(string outDir, EditorData data, WorldView world)
    {
        _out = outDir;
        _data = data;
        _world = world;
        Name = "GuoEditorMapBench";
    }

    public override void _Ready()
    {
        if (_out == null || _connected)
        {
            return;
        }

        _connected = true;
        _viewPause = typeof(WorldView).GetProperty("PauseMs", BindingFlags.Instance | BindingFlags.NonPublic);
        GetTree().ProcessFrame += OnProcessFrame;
        RenderingServer.FramePreDraw += OnPreDraw;
        RenderingServer.FramePostDraw += OnPostDraw;
        _ = RunAsync();
    }

    // Also when the plugin is reloaded or the editor closes half-way through a run.
    public override void _ExitTree()
    {
        if (!_connected)
        {
            return;
        }

        _connected = false;
        GetTree().ProcessFrame -= OnProcessFrame;
        RenderingServer.FramePreDraw -= OnPreDraw;
        RenderingServer.FramePostDraw -= OnPostDraw;
        _tick = null;
        Restore();
    }

    // --- the frame -------------------------------------------------------

    private static long Cpu() => (long)BenchThreadTime.Stamp();

    private void OnProcessFrame()
    {
        _frameStart = Stopwatch.GetTimestamp();
        _cpuStart = Cpu();
        _frames++;
        _viewStart = _viewEnd = 0;
        if (!_endPosted && !_quitting)
        {
            _endPosted = true;
            Dispatcher.SynchronizationContext.Post(static bench => ((EditorMapBench)bench).OnFrameEnd(), this);
        }

        if (_stageRun) _allocAtStart = GC.GetAllocatedBytesForCurrentThread();

        if (_clock.Elapsed.TotalSeconds > WatchdogSeconds && !_quitting)
        {
            _problems.Add($"stopped by the watchdog after {WatchdogSeconds} s");
            Finish();
            return;
        }

        HoldPace();
        if (!_steering) _commandedSample = _handledSample;
        GiveUpLateSample();

        if (_tick == null) return;
        TaskCompletionSource<bool> done = _tickDone;
        try
        {
            if (_tick()) return;
            _tick = null;
            done.TrySetResult(true);
        }
        catch (Exception ex)
        {
            _tick = null;
            done.TrySetException(ex);
        }
    }

    private void OnPreDraw() => _preDraw = Stopwatch.GetTimestamp();

    private void OnPostDraw() => _postDrawAt = Stopwatch.GetTimestamp();

    private void OnFrameEnd()
    {
        _endPosted = false;
        if (!IsInstanceValid(this) || !_connected) return;
        int presented = Engine.GetFramesDrawn();
        if (presented == _framesDrawn) return; // nothing was shown this round
        _framesDrawn = presented;

        long stamp = Cpu();
        long now = Stopwatch.GetTimestamp();
        long observerNow = _obsTotal;
        // Whether the map itself was drawn into this frame, or the view showed its last picture again.
        long drawCount = _newer?.DrawCount ?? -1;
        bool drawn = drawCount < 0 || drawCount != _drawCountSeen;
        _drawCountSeen = drawCount;
        if (_postDrawAt != 0 && _afterPostDrawMs.Count < _afterPostDrawMs.Capacity) _afterPostDrawMs.Add(Ms(now - _postDrawAt));
        // The pause the World tab took after the last frame, where the commit under test has one.
        if (_rec != null && _viewPause?.GetValue(_world) is double pause && _pauseMs.Count < _pauseMs.Capacity) _pauseMs.Add(pause);

        if (drawn) ResolveLatency(now);
        if (_checkFrames != null) _checkFrames.Add((now, ChangedPixels()));
        if (_watch != null) Watch(_watch, now, stamp - observerNow, drawn);

        BenchRoute rec = _rec;
        if (rec != null && _recordFrames && _frameStart >= rec.Origin)
        {
            double t = Ms(_frameStart - rec.Origin);
            if (t < rec.Duration * 1000)
            {
                if (rec.Full)
                {
                    rec.Overflow = true;
                }
                else
                {
                    Record(rec, t, now, stamp, observerNow - _obsAtPrevEnd, drawn);
                }
            }
        }

        if (_stageRun) PerfStages.Take(_stageMs, _stageDrawn);
        _lastPresent = now;
        _cpuPrevEnd = stamp;
        _obsAtPrevEnd = observerNow;
        _obsTotal += Cpu() - stamp; // what this callback took is the instrument's, not the program's
    }

    private void Record(BenchRoute rec, double t, long now, long stamp, long observer, bool drawn)
    {
        int n = rec.Count++;
        rec.T[n] = t;
        rec.X[n] = _camX;
        rec.Y[n] = _camY;
        rec.Drawn[n] = drawn;
        rec.Cpu[n] = stamp - _cpuPrevEnd - observer;
        rec.CpuInside[n] = stamp - _cpuStart;
        rec.Observer[n] = observer;
        // The first frame counts from the route's start: a view that draws nothing at rest showed its last frame before it.
        rec.Interval[n] = Ms(now - Math.Max(_lastPresent, rec.Origin));
        rec.LastPresent = now;
        rec.Work[n] = Ms(now - _frameStart);
        rec.Process[n] = _preDraw > _frameStart ? Ms(_preDraw - _frameStart) : 0;
        rec.Render[n] = _preDraw > _frameStart ? Ms(now - _preDraw) : 0;
        double gpu = 0;
        foreach (Rid vp in _viewports) gpu += RenderingServer.ViewportGetMeasuredRenderTimeGpu(vp);
        rec.Gpu[n] = gpu;
        _world.Host?.Scene?.MapBenchCount(out _land, out _statics);
        rec.Land[n] = _land;
        rec.Statics[n] = _statics;
        if (rec.Stages != null)
        {
            PerfStages.Take(_stageMs, _stageDrawn);
            for (int s = 0; s < rec.Stages.Length; s++) rec.Stages[s][n] = _stageMs[s];
            rec.View[n] = _viewEnd > _viewStart && _viewStart > 0 ? Ms(_viewEnd - _viewStart) : 0;
            rec.AllocKb[n] = (GC.GetAllocatedBytesForCurrentThread() - _allocAtStart) / 1024.0;
        }
    }

    // A sample ends with the present of the first frame drawn with its displacement in the camera.
    private void ResolveLatency(long now)
    {
        BenchInjector injector = _injector;
        if (injector == null || _rec == null) return;
        int i = injector.Resolved;
        if (i >= injector.Sent || _commandedSample < i) return;
        long sent = Volatile.Read(ref injector.SentAt[i]);
        if (_drags) _rec.LatencyDrag.Add(Ms(now - sent));
        else if (Ms(now - _rec.Origin) <= _rec.Duration * 1000) _rec.Latency.Add(Ms(now - sent));
        else _rec.Late++;
        injector.Resolve();
    }

    private void GiveUpLateSample()
    {
        BenchInjector injector = _injector;
        if (injector == null || _rec == null) return;
        int i = injector.Resolved;
        if (i >= injector.Sent || Ms(Stopwatch.GetTimestamp() - Volatile.Read(ref injector.SentAt[i])) <= MissedMs) return;
        _rec.Missed++;
        injector.Resolve();
    }

    private void Watch(BenchWatch watch, long now, long cpu, bool drawn)
    {
        if (watch.First == 0) watch.First = now;
        _world.Host.Scene.MapBenchCount(out int land, out int statics);
        watch.Frames.Add((now, land, statics));
        if (watch.Visible != 0 || !drawn) return;
        watch.Why = watch.Pending();
        if (watch.Why != null) return;
        watch.Visible = now;
        watch.VisibleCpu = cpu;
    }

    // Runs after the view's own handler, on the same event: the camera has moved by the time the next frame draws.
    private void OnViewInput(InputEvent e)
    {
        BenchInjector injector = _injector;
        if (injector == null) return;
        int i = e.Device - BenchInjector.DeviceBase;
        if (i < 0 || i >= injector.Count) return;
        if (e is InputEventKey { Pressed: true } key)
        {
            _keyOffset += key.Keycode == Key.Down ? 1 : -1;
            _handledSample = i;
        }
        else if (e is InputEventMouseMotion)
        {
            _handledSample = i;
        }
    }

    // --- the camera ------------------------------------------------------

    /// <summary>A jump: the view's own go-to, and the camera exactly there.</summary>
    private void Place(double x, double y)
    {
        _world.GoTo(_course.Facet, (int)Math.Round(x), (int)Math.Round(y));
        _newer.MoveCamera?.Invoke(x, y);
        (_camX, _camY) = (x, y);
    }

    /// <summary>The camera along a route: between cells where the view can, else cell by cell.</summary>
    private void Steer(double x, double y)
    {
        if (_newer.MoveCamera == null) (x, y) = (Math.Round(x), Math.Round(y));
        if (x == _camX && y == _camY) return;
        if (_newer.MoveCamera != null) _newer.MoveCamera(x, y);
        else _world.GoTo(_course.Facet, (int)x, (int)y);
        (_camX, _camY) = (x, y);
    }

    /// <summary>Waits until every cell of the view is loaded and shown, at most 10 s.</summary>
    private async Task ViewReady(string where)
    {
        int ticks = 0;
        long until = Stopwatch.GetTimestamp() + 10 * Stopwatch.Frequency;
        string why = null;
        await Ticks(() => ++ticks < 5 || ((why = _world.Host.Scene.MapBenchViewPending()) != null && Stopwatch.GetTimestamp() < until));
        if (why != null) _problems.Add($"{where}: the view was not complete after 10 s: {why}");
    }

    // --- the driver ------------------------------------------------------

    private static double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

    private double CpuMs(long units) => _cpuPerMs > 0 && units >= 0 ? units / _cpuPerMs : double.NaN;

    /// <summary>Runs <paramref name="tick"/> once a frame, before the view draws, until it returns false.</summary>
    private Task Ticks(Func<bool> tick)
    {
        _tickDone = new TaskCompletionSource<bool>();
        _tick = tick;
        return _tickDone.Task;
    }

    private Task Once(Action action) => Ticks(() => { action(); return false; });

    private Task Frames(int count) => Ticks(() => count-- > 0);

    private Task Seconds(double seconds)
    {
        long until = Stopwatch.GetTimestamp() + (long)(seconds * Stopwatch.Frequency);
        return Ticks(() => Stopwatch.GetTimestamp() < until);
    }

    private async Task RunAsync()
    {
        try
        {
            Directory.CreateDirectory(_out);
            ReadArgs();
            // Nothing is touched until the project is known to be this run's own.
            if (OperatingSystem.IsWindows() && EditorSmoke.ArgValue(CoverFlag) == null)
                throw new InvalidOperationException($"refused: the window would cover the primary screen; {CoverFlag} says nobody is working there");
            BenchSafety.Claim(EditorData.Setting("UO_WORLD_PROJECT", ""), _project, _token);
            // Before the client data is in: the first boot is at open sea, so the course starts with nothing loaded.
            _world.GoTo(0, 100, 100);
            long dataBy = Stopwatch.GetTimestamp() + 300 * Stopwatch.Frequency;
            await Ticks(() => !_data.IsLoaded && _data.Error == null && Stopwatch.GetTimestamp() < dataBy);
            if (!_data.IsLoaded) throw new InvalidOperationException($"the client data did not load: {_data.Error ?? "timed out"}");

            await Setup();
            if (_phases.Contains("routes")) await RunRoutes();
            if (_phases.Contains("latency-check"))
            {
                await CheckLatency();
                await RunDrags();
            }

            if (_phases.Contains("jumps")) await RunJumps();
            if (_phases.Contains("edits")) await RunEdits();
            if (_phases.Contains("pictures")) await TakePictures();
            _complete = true;
        }
        catch (Exception ex)
        {
            _problems.Add($"failed: {ex.GetType().Name}: {ex.Message}");
            GD.PrintErr($"[GUO bench] {ex}");
        }
        finally
        {
            Finish();
        }
    }

    private void ReadArgs()
    {
        string course = EditorSmoke.ArgValue(CourseFlag) ?? throw new InvalidOperationException($"missing {CourseFlag}");
        _course = BenchCourse.Load(course);
        _project = EditorSmoke.ArgValue(ProjectFlag);
        _token = EditorSmoke.ArgValue(TokenFlag);
        _arm = EditorSmoke.ArgValue(ArmFlag) ?? _arm;
        _pace = EditorSmoke.ArgValue(PaceFlag) ?? _pace;
        if (_pace is not ("shipped" or "open")) throw new InvalidOperationException($"unknown pace {_pace}");
        if (EditorSmoke.ArgValue(ZoomFlag) is { } z) _zoom = double.Parse(z, System.Globalization.CultureInfo.InvariantCulture);
        if (EditorSmoke.ArgValue(PassesFlag) is { } p) _passes = int.Parse(p, System.Globalization.CultureInfo.InvariantCulture);
        if (EditorSmoke.ArgValue(SeedFlag) is { } s) _seed = int.Parse(s, System.Globalization.CultureInfo.InvariantCulture);
        if (EditorSmoke.ArgValue(RoutesFlag) is { } r) _routeFilter = r.Split(',').ToHashSet();
        if (EditorSmoke.ArgValue(PhasesFlag) is { } ph) _phases = ph.Split(',').ToHashSet();
        _stageRun = _phases.Contains("stages");
        // The routes' key moments come from one generator in course order, as the other driver draws them.
        _rng = new Random(_seed);
        _otherRng = new Random(_seed + 1);
    }

    // --- set up ----------------------------------------------------------

    private void VerifyProject() => BenchSafety.Match(_world.Host?.Project?.Root, _project, _token);

    private async Task Setup()
    {
        EditorInterface.Singleton.SetMainScreenEditor(GuoEditorPlugin.WorldTabName);
        _world.Visible = true;
        if (!_world.EnsureBooted()) throw new InvalidOperationException($"the World tab did not start: {_world.Error}");
        VerifyProject();

        // In front and nothing over it, on the primary screen, without taking the keyboard from whoever is there.
        _savedMode = DisplayServer.WindowGetMode();
        _savedScreen = DisplayServer.WindowGetCurrentScreen();
        _savedNoFocus = DisplayServer.WindowGetFlag(DisplayServer.WindowFlags.NoFocus);
        _savedOnTop = DisplayServer.WindowGetFlag(DisplayServer.WindowFlags.AlwaysOnTop);
        _windowSaved = true;
        DisplayServer.WindowSetMode(DisplayServer.WindowMode.Windowed);
        DisplayServer.WindowSetCurrentScreen(DisplayServer.GetPrimaryScreen());
        DisplayServer.WindowSetMode(DisplayServer.WindowMode.Maximized);
        DisplayServer.WindowSetFlag(DisplayServer.WindowFlags.NoFocus, true);
        DisplayServer.WindowSetFlag(DisplayServer.WindowFlags.AlwaysOnTop, true);
        await Frames(30);

        _newer = new BenchNewer(_world, _world.Host);
        _viewChanged = true;
        _world.BenchFocusWorkspace(true);
        await Frames(10);
        _world.ViewState.ShowAll();
        _world.ViewState.Cutaway = false;
        _world.ViewState.GhostRoofs = false;
        foreach (string layer in new[] { "Land", "Statics", "Multis", "Roofs" }) _world.SetToggle(layer, true);
        _restoreChrome = _world.BenchHideChrome();
        _world.Guides.Grid = false;
        _world.Guides.Altitude = false;
        _world.Guides.Blocks = false;
        var view = new Vector2I(_course.ViewWidth, _course.ViewHeight);
        _world.SetFixedSize(view);
        await Frames(30);
        _world.Host.Scene.Camera.Zoom = (float)(1.0 / _zoom);
        _newer.Animate = true;
        // The pointer rests in the middle of the map, as it does while a user works there.
        _world.ForcedMouse = view / 2;
        _world.BenchContainer.GuiInput += OnViewInput;
        await Frames(60);

        Vector2I size = _world.BenchViewport.Size;
        if (size != view) throw new InvalidOperationException($"the map area is {size}, not {view.X}x{view.Y}");
        if (Math.Abs(_world.Host.Scene.Camera.Zoom - 1.0 / _zoom) > 0.001)
            throw new InvalidOperationException($"the camera zoom is {_world.Host.Scene.Camera.Zoom}, not {1.0 / _zoom}");

        Rect2 rect = MapRect();
        double share = VisibleShare(rect);
        _view["width"] = view.X;
        _view["height"] = view.Y;
        _view["visible_share"] = Math.Floor(share * 10000) / 10000;
        if (share < 0.9999) _problems.Add($"only {share:P1} of the map area is on screen");

        FindViewports();
        RecordMachine(rect);
        ApplyPace();
        if (_pace == "open") _newer.DrawEveryFrame = true;
        foreach (string missing in _newer.Missing)
        {
            // The old arm is reported, not scored, and has none of these. Frames left undrawn at pace open can't be compared.
            bool matters = _arm != "old" && (!missing.StartsWith("DrawEveryFrame", StringComparison.Ordinal)
                                             || (_pace == "open" && _newer.SkipsDrawing));
            (matters ? _problems : _notes).Add($"this commit has no {missing}");
        }

        if (_stageRun) StartStageMarkers();
        await Seconds(2);
    }

    private double VisibleShare(Rect2 rect)
    {
        Rect2 map = GetTree().Root.GetFinalTransform() * rect;
        var window = new Rect2(Vector2.Zero, GetTree().Root.Size);
        int screen = DisplayServer.WindowGetCurrentScreen();
        var onScreen = new Rect2(DisplayServer.ScreenGetPosition(screen) - DisplayServer.WindowGetPosition(), DisplayServer.ScreenGetSize(screen));
        return window.Intersection(onScreen).Intersection(map).Area / map.Area;
    }

    /// <summary>Where the map is drawn: the container does not stretch, so its viewport shows 1:1 at its top left.</summary>
    private Rect2 MapRect() => new(_world.BenchContainer.GetGlobalRect().Position, _world.BenchViewport.Size);

    private void FindViewports()
    {
        _viewports.Clear();
        _viewports.Add(GetTree().Root.GetViewportRid());
        void Walk(Node node)
        {
            if (node is SubViewport vp) _viewports.Add(vp.GetViewportRid());
            foreach (Node child in node.GetChildren(true)) Walk(child);
        }

        Walk(_world.BenchViewport);
        foreach (Rid vp in _viewports) RenderingServer.ViewportSetMeasureRenderTime(vp, true);
    }

    private void RecordMachine(Rect2 rect)
    {
        int screen = DisplayServer.WindowGetCurrentScreen();
        string[] driver = OS.GetVideoAdapterDriverInfo();
        _machine["cpu"] = OS.GetProcessorName();
        _machine["cpu_base_mhz"] = _baseMHz > 0 ? _baseMHz : null;
        _machine["display_server"] = DisplayServer.GetName();
        _machine["gpu"] = RenderingServer.GetVideoAdapterName();
        _machine["driver"] = driver is { Length: > 1 } ? $"{driver[0]} {driver[1]}" : string.Join(" ", driver ?? Array.Empty<string>());
        _machine["screen_hz"] = Math.Round(DisplayServer.ScreenGetRefreshRate(screen), 3);
        _machine["screen_size"] = $"{DisplayServer.ScreenGetSize(screen)}";
        _machine["os_scale"] = DisplayServer.ScreenGetScale(screen);
        _machine["screen_dpi"] = DisplayServer.ScreenGetDpi(screen);
        _machine["editor_scale"] = EditorInterface.Singleton.GetEditorScale();
        _machine["godot"] = (string)Engine.GetVersionInfo()["string"];
        _machine["rendering_method"] = RenderingServer.GetCurrentRenderingMethod();
        _machine["rendering_driver"] = RenderingServer.GetCurrentRenderingDriverName();
        _machine["thread_model"] = (int)ProjectSettings.GetSetting("rendering/driver/threads/thread_model");

        _view["viewport"] = $"{_world.BenchViewport.Size}";
        _view["map_rect_in_window"] = $"{rect}";
        _view["container_rect_in_window"] = $"{_world.BenchContainer.GetGlobalRect()}";
        _view["root_final_transform"] = $"{GetTree().Root.GetFinalTransform()}";
        _view["window"] = $"{GetTree().Root.Size}";
        _view["content_scale"] = GetTree().Root.ContentScaleFactor;
        _view["viewports_timed"] = _viewports.Count;
        _view["focused"] = DisplayServer.WindowIsFocused();
        _view["always_on_top"] = true;
        _view["daylight"] = !_world.Host.Scene.UseLights && !_world.Host.Scene.UseAltLights;
        _view["camera_zoom"] = _world.Host.Scene.Camera.Zoom;
        var debuggable = typeof(EditorMapBench).Assembly.GetCustomAttribute<DebuggableAttribute>();
        _view["assembly_optimized"] = !(debuggable?.IsJITOptimizerDisabled ?? false);
    }

    // --- pace ------------------------------------------------------------

    private void ApplyPace()
    {
        EditorSettings settings = EditorInterface.Singleton.GetEditorSettings();
        _savedVsync = DisplayServer.WindowGetVsyncMode();
        _savedMaxFps = Engine.MaxFps;
        _savedSleep = OS.LowProcessorUsageModeSleepUsec;
        _savedLowProcessor = OS.LowProcessorUsageMode;
        int focusedSleep = (int)settings.GetSetting(SleepSetting);
        _paceSettings["found"] = $"vsync {_savedVsync}, max_fps {_savedMaxFps}, low_processor {_savedLowProcessor}, sleep {_savedSleep} us, focused {DisplayServer.WindowIsFocused()}";
        _paceSettings["editor_setting_focused_sleep_usec"] = focusedSleep;
        _paceSettings["editor_setting_unfocused_sleep_usec"] = settings.GetSetting("interface/editor/timers/unfocused_low_processor_mode_sleep_usec").AsInt32();
        _paceSettings["editor_setting_vsync_mode"] = settings.GetSetting("interface/editor/display/vsync_mode").AsInt32();

        if (_pace == "open")
        {
            OS.LowProcessorUsageMode = false;
            Engine.MaxFps = 0;
            DisplayServer.WindowSetVsyncMode(DisplayServer.VSyncMode.Disabled);
        }
        else
        {
            // As a user gets it: the window of someone working in the editor has the keyboard, so the editor sleeps
            // the focused time between frames. This window must not take the keyboard, so set that value.
            OS.LowProcessorUsageModeSleepUsec = focusedSleep;
        }

        _vsyncUsed = DisplayServer.WindowGetVsyncMode().ToString();
        _maxFpsUsed = Engine.MaxFps;
        _paceSettings["used"] = $"vsync {_vsyncUsed}, max_fps {_maxFpsUsed}, low_processor {OS.LowProcessorUsageMode}, sleep {OS.LowProcessorUsageModeSleepUsec} us";
        _paceApplied = true;
    }

    // The editor changes these on focus changes and settings changes; keep the run's pace.
    private void HoldPace()
    {
        if (!_paceApplied) return;
        if (_pace == "open")
        {
            if (OS.LowProcessorUsageMode || Engine.MaxFps != 0 || DisplayServer.WindowGetVsyncMode() != DisplayServer.VSyncMode.Disabled)
            {
                _paceFights++;
                OS.LowProcessorUsageMode = false;
                Engine.MaxFps = 0;
                DisplayServer.WindowSetVsyncMode(DisplayServer.VSyncMode.Disabled);
            }
        }
        else
        {
            // A commit that lifts the editor's sleep while the map moves does so itself; only undo the focus change.
            int want = (int)_paceSettings["editor_setting_focused_sleep_usec"];
            if (OS.LowProcessorUsageModeSleepUsec == (int)_paceSettings["editor_setting_unfocused_sleep_usec"] && OS.LowProcessorUsageModeSleepUsec != want)
            {
                _paceFights++;
                OS.LowProcessorUsageModeSleepUsec = want;
            }
        }
    }

    // --- routes ----------------------------------------------------------

    private async Task RunRoutes()
    {
        for (int pass = 1; pass <= _passes; pass++)
        {
            foreach (BenchCourse.Route route in _course.Routes)
            {
                if (_routeFilter != null && !_routeFilter.Contains(route.Name)) continue;
                await RunRoute(route, pass);
            }
        }
    }

    private async Task RunRoute(BenchCourse.Route route, int pass)
    {
        await Once(() =>
        {
            Place(route.FromX, route.FromY);
            _world.BenchContainer.GrabFocus();
        });
        await ViewReady($"{route.Name} {pass}");
        await Seconds(1);

        var rec = new BenchRoute(route.Name, pass, (int)(route.Seconds * 2000) + 600, _stageRun) { Duration = route.Seconds };
        var injector = new BenchInjector(Offsets(route.Seconds, _course.LatencySamples + 20), KeySamples(_course.LatencySamples + 20), _seed + _routes.Count);
        var process = System.Diagnostics.Process.GetCurrentProcess();
        process.Refresh();
        int[] gc = { GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2) };
        rec.WorkingSetMb[0] = process.WorkingSet64 / 1048576.0;

        TimeSpan processCpu = default;
        await Once(() =>
        {
            processCpu = process.TotalProcessorTime;
            _keyOffset = 0;
            _handledSample = _commandedSample = -1;
            _steering = _recordFrames = true;
            rec.Origin = Stopwatch.GetTimestamp();
            _cpuPrevEnd = Cpu();
            _obsAtPrevEnd = _obsTotal;
            _injector = injector;
            _rec = rec;
            injector.Start(rec.Origin, route.Seconds * 1000);
        });
        await Ticks(() =>
        {
            double t = Math.Max(0, Ms(_frameStart - rec.Origin) / 1000);
            // At the end the camera holds the end point until the last key has shown.
            (double x, double y) = route.At(Math.Min(t, route.Seconds));
            Steer(x + _keyOffset, y + _keyOffset);
            _commandedSample = _handledSample;
            return t < route.Seconds || (injector.Resolved < injector.Sent && t < route.Seconds + MissedMs / 1000);
        });
        injector.Stop();
        await Frames(10); // the last frames
        process.Refresh();
        rec.Sent = injector.Sent;
        _rec = null;
        _injector = null;
        _steering = _recordFrames = false;

        rec.ProcessCpuS = (process.TotalProcessorTime - processCpu).TotalSeconds;
        rec.WorkingSetMb[1] = process.WorkingSet64 / 1048576.0;
        for (int i = 0; i < 3; i++) rec.Gc[i] = GC.CollectionCount(i) - gc[i];
        _routes.Add(rec);
        CheckRoute(route, rec);
        GD.Print($"[GUO bench] {route.Name} pass {pass}: {rec.Count} frames, {rec.Latency.Count} latency samples, {rec.Late} late, {rec.Missed} missed");
    }

    private void CheckRoute(BenchCourse.Route route, BenchRoute rec)
    {
        string tag = $"{rec.Name} {rec.Pass}";
        if (rec.Count == 0) _problems.Add($"{tag}: no frame was presented");
        if (rec.Overflow) _problems.Add($"{tag}: more frames than the arrays hold; its last ones are missing");
        if (rec.Latency.Count < _course.LatencySamples) _problems.Add($"{tag}: {rec.Latency.Count} latency samples, {_course.LatencySamples} wanted");
        if (rec.Late + rec.Missed > 0.02 * rec.Sent) _problems.Add($"{tag}: {rec.Late} late and {rec.Missed} missed of {rec.Sent} keys");
        double repeated = rec.RepeatedShare();
        if (route.CellsPerSecond > 0 && repeated > 0.05)
            (_arm == "old" ? _notes : _problems).Add($"{tag}: {repeated:P1} of the drawn frames repeat the camera position before");
        int undrawn = rec.Drawn.Take(rec.Count).Count(d => !d);
        if (_pace == "open" && undrawn > 0)
            (_arm == "old" ? _notes : _problems).Add($"{tag}: the map was not drawn in {undrawn} of {rec.Count} frames at pace open");
    }

    /// <summary>One random moment in every slot of the route, milliseconds from its start.</summary>
    private double[] Offsets(double seconds, int count, Random rng = null)
    {
        double slot = Math.Max(41, (seconds * 1000 - 500) / count);
        var offsets = new double[count];
        for (int i = 0; i < count; i++) offsets[i] = 250 + i * slot + (rng ?? _rng).NextDouble() * (slot - 40);
        return offsets;
    }

    // Down and Up in turn, one cell each: the camera is on the route or one cell below it.
    private static InputEvent[][] KeySamples(int count) => Enumerable.Range(0, count).Select(i =>
    {
        Key key = i % 2 == 0 ? Key.Down : Key.Up;
        int device = BenchInjector.DeviceBase + i;
        return new InputEvent[] { KeyEvent(key, true, device), KeyEvent(key, false, device) };
    }).ToArray();

    private static InputEventKey KeyEvent(Key key, bool pressed, int device) =>
        new() { Keycode = key, PhysicalKeycode = key, Pressed = pressed, Device = device };

    private static InputEventMouseButton MiddleButton(Vector2 at, bool pressed, int device) =>
        new()
        {
            ButtonIndex = MouseButton.Middle, Pressed = pressed, Position = at, GlobalPosition = at,
            ButtonMask = pressed ? MouseButtonMask.Middle : 0, Device = device,
        };

    // --- middle drags ----------------------------------------------------

    // Reported apart and not scored: the other driver sends keys only, so drags stay out of the timed routes.
    private async Task RunDrags()
    {
        BenchRoute still = _routes.FirstOrDefault(r => _course.Routes[0].Name == r.Name);
        if (still == null) return;
        await Once(() => Place(_course.Routes[0].FromX, _course.Routes[0].FromY));
        await ViewReady("drags");
        Control container = _world.BenchContainer;
        Vector2 centre = container.GetViewport().GetFinalTransform() * MapRect().GetCenter();
        float zoom = _world.Host.Scene.Camera.Zoom;
        InputEvent[][] events = Enumerable.Range(0, DragSamples).Select(i =>
        {
            int device = BenchInjector.DeviceBase + i;
            // A cell is 44 world pixels high; a drag down the screen moves the camera up (WorldView.Pan).
            var relative = new Vector2(0, (i % 2 == 0 ? -1 : 1) * 44.5f / zoom);
            return new InputEvent[]
            {
                MiddleButton(centre, true, device),
                new InputEventMouseMotion
                {
                    Device = device, Position = centre + relative, GlobalPosition = centre + relative,
                    Relative = relative, ButtonMask = MouseButtonMask.Middle,
                },
                MiddleButton(centre + relative, false, device),
            };
        }).ToArray();
        var rec = new BenchRoute("drags", 1, 1, false) { Duration = 60 };
        var injector = new BenchInjector(Offsets(4, DragSamples, _otherRng), events, _seed);
        await Once(() =>
        {
            _handledSample = _commandedSample = -1;
            _drags = true;
            rec.Origin = Stopwatch.GetTimestamp();
            _injector = injector;
            _rec = rec;
            injector.Start(rec.Origin, 20_000);
        });
        long until = Stopwatch.GetTimestamp() + 25 * Stopwatch.Frequency;
        await Ticks(() => injector.Resolved < DragSamples && Stopwatch.GetTimestamp() < until);
        injector.Stop();
        _rec = null;
        _injector = null;
        _drags = false;
        _camX = _camY = double.NaN;
        still.LatencyDrag.AddRange(rec.LatencyDrag);
    }

    // --- latency check ---------------------------------------------------

    /// <summary>
    /// Proves the latency numbers: for a few keys on the still route, reads the
    /// window's pixels back every frame and finds the first frame whose map
    /// area changed. It must be the frame the measurement timed.
    /// </summary>
    private async Task CheckLatency()
    {
        BenchCourse.Route still = _course.Routes[0];
        await Once(() =>
        {
            Place(still.FromX, still.FromY);
            _world.BenchContainer.GrabFocus();
        });
        await ViewReady("latency check");
        await Seconds(1);
        InputEvent[][] all = KeySamples(12);
        Rect2 rect = _world.BenchContainer.GetViewport().GetFinalTransform() * MapRect();
        _checkRegion = new Rect2I((Vector2I)rect.Position.Round(), (Vector2I)rect.Size.Round())
            .Intersection(new Rect2I(Vector2I.Zero, GetTree().Root.Size));

        for (int i = 0; i < all.Length; i++)
        {
            // The device id carries the sample number; this injector has only sample 0.
            foreach (InputEvent e in all[i]) e.Device = BenchInjector.DeviceBase;
            var injector = new BenchInjector(new[] { 30 + _otherRng.NextDouble() * 30 }, new[] { all[i] }, _seed + i);
            var rec = new BenchRoute("latency-check", 1, 1, false) { Duration = 60 };
            bool settled = await Settle();
            await Once(() =>
            {
                _checkFrames = new List<(long, int)>(64);
                _handledSample = _commandedSample = -1;
                rec.Origin = Stopwatch.GetTimestamp();
                _injector = injector;
                _rec = rec;
                injector.Start(rec.Origin, 10_000);
            });
            await Seconds(0.3);
            injector.Stop();
            _rec = null;
            _injector = null;
            List<(long At, int Changed)> frames = _checkFrames;
            _checkFrames = null;

            long sent = injector.SentAt[0];
            // A camera move changes most of the map; water and other small motion do not.
            int half = _checkRegion.Size.X * _checkRegion.Size.Y / 2;
            int firstAfter = frames.FindIndex(f => f.At > sent && f.Changed > half);
            double seen = firstAfter < 0 ? -1 : Ms(frames[firstAfter].At - sent);
            double measured = rec.Latency.Count > 0 ? rec.Latency[0] : -1;
            bool same = measured >= 0 && seen >= 0 && Math.Abs(measured - seen) < 0.001;
            if (!same) _problems.Add($"latency check {i}: timed {measured:0.000} ms, the pixels changed at {seen:0.000} ms");
            _latencyCheck.Add(new Dictionary<string, object>
            {
                ["measured_ms"] = Math.Round(measured, 3),
                ["pixels_changed_ms"] = Math.Round(seen, 3),
                ["changed_pixels"] = firstAfter < 0 ? 0 : frames[firstAfter].Changed,
                ["settled"] = settled,
                ["same_frame"] = same,
            });
        }

        _camX = _camY = double.NaN;
        _checkBefore = null;
    }

    /// <summary>Waits until three frames in a row look alike (under a tenth of the map changing), at most 10 s.</summary>
    private async Task<bool> Settle()
    {
        int alike = 0;
        long until = Stopwatch.GetTimestamp() + 10 * Stopwatch.Frequency;
        _checkBefore = null;
        await Ticks(() =>
        {
            byte[] now = ReadRegion();
            int tenth = _checkRegion.Size.X * _checkRegion.Size.Y / 10;
            alike = _checkBefore != null && ChangedPixels(now) < tenth ? alike + 1 : 0;
            _checkBefore = now;
            return alike < 3 && Stopwatch.GetTimestamp() < until;
        });
        return alike >= 3;
    }

    private byte[] ReadRegion()
    {
        using Image all = GetTree().Root.GetTexture().GetImage();
        using Image region = all.GetRegion(_checkRegion);
        return region.GetData();
    }

    private int ChangedPixels() => ChangedPixels(ReadRegion());

    private int ChangedPixels(byte[] now)
    {
        if (_checkBefore == null || now.Length != _checkBefore.Length) return -1;
        int pixels = now.Length / (_checkRegion.Size.X * _checkRegion.Size.Y);
        int changed = 0;
        for (int i = 0; i + pixels <= now.Length; i += pixels)
        {
            if (!now.AsSpan(i, pixels).SequenceEqual(_checkBefore.AsSpan(i, pixels))) changed++;
        }

        return changed;
    }

    // --- jumps -----------------------------------------------------------

    private async Task RunJumps()
    {
        for (int pass = 1; pass <= _course.JumpPasses; pass++)
        {
            foreach ((int x, int y) in _course.Jumps)
            {
                var watch = new BenchWatch { Pending = () => _world.Host.Scene.MapBenchViewPending() };
                await Once(() =>
                {
                    watch.Issued = Stopwatch.GetTimestamp();
                    watch.IssuedCpu = Cpu() - _obsTotal;
                    _watch = watch;
                    Place(x, y);
                });
                await Seconds(_course.JumpHoldSeconds);
                _watch = null;
                if (watch.Frames.Count == 0) throw new InvalidOperationException($"no frame after the jump to {x},{y}");

                // Complete: the first frame from which every later one drew what the last one drew.
                (long At, int Land, int Statics) last = watch.Frames[^1];
                int complete = watch.Frames.Count - 1;
                while (complete > 0 && watch.Frames[complete - 1].Land == last.Land && watch.Frames[complete - 1].Statics == last.Statics) complete--;
                if (watch.Visible == 0) _problems.Add($"jump to {x},{y} pass {pass}: the view was not visible after {_course.JumpHoldSeconds} s: {watch.Why}");
                _jumps.Add(new BenchJump(x, y, pass, Ms(watch.First - watch.Issued), Since(watch, watch.Visible), Ms(watch.Frames[complete].At - watch.Issued),
                    watch.Visible == 0 ? double.NaN : CpuMs(watch.VisibleCpu - watch.IssuedCpu), last.Land, last.Statics));
            }
        }
    }

    private static double Since(BenchWatch watch, long at) => at == 0 ? double.NaN : Ms(at - watch.Issued);

    // --- edits -----------------------------------------------------------

    private async Task RunEdits()
    {
        WorldEditor editor = _world.Editor;
        VerifyProject();
        _notes.Add("edits went to this run's throwaway world project; GUO has saved an edit when the call that makes it returns, so done and saved are one moment");

        foreach (BenchCourse.Edit edit in _course.Edits)
        {
            int cx = (edit.Cells.Min(c => c.X) + edit.Cells.Max(c => c.X)) / 2;
            int cy = (edit.Cells.Min(c => c.Y) + edit.Cells.Max(c => c.Y)) / 2;
            await Once(() => Place(cx, cy));
            await ViewReady($"edit {edit.Name}");
            await Seconds(0.5);

            Dictionary<(int X, int Y), MapBenchCell> before = null, after = null;
            foreach (string op in new[] { "do", "undo", "redo" })
            {
                var watch = new BenchWatch();
                long done = 0;
                bool changed = false;
                _removed = -1;
                await Once(() =>
                {
                    VerifyProject();
                    long observed = Cpu();
                    if (before == null)
                    {
                        before = Snapshot(edit);
                        after = Expected(before, edit);
                    }

                    Dictionary<(int X, int Y), MapBenchCell> want = op == "undo" ? before : after;
                    watch.Pending = () => _world.Host.Scene.MapBenchCellsPending(want, out int inView)
                                          ?? (inView == 0 ? "no changed cell is inside the view" : null);
                    _obsTotal += Cpu() - observed;
                    watch.Issued = Stopwatch.GetTimestamp();
                    watch.IssuedCpu = Cpu() - _obsTotal;
                    changed = op switch { "undo" => editor.Undo(), "redo" => editor.Redo(), _ => Apply(editor, edit) };
                    done = Stopwatch.GetTimestamp();
                    _watch = watch;
                });
                long until = Stopwatch.GetTimestamp() + 3 * Stopwatch.Frequency;
                await Ticks(() => watch.Visible == 0 && Stopwatch.GetTimestamp() < until);
                _watch = null;
                await Seconds(0.5);
                if (!changed && op == "do" && _removed == 0)
                {
                    // Undo would take back the edit before this one, so there is nothing to time.
                    _problems.Add($"edit {edit.Name} changed nothing: its area holds no statics on this map");
                    break;
                }

                if (!changed) throw new InvalidOperationException($"{edit.Name} {op} changed nothing: {_world.Error}");
                if (watch.Visible == 0) _problems.Add($"edit {edit.Name} {op}: not visible after 3 s: {watch.Why}");
                _edits.Add(new BenchEdit(edit.Name, op, Since(watch, watch.Visible), Ms(done - watch.Issued), Ms(done - watch.Issued),
                    watch.Visible == 0 ? double.NaN : CpuMs(watch.VisibleCpu - watch.IssuedCpu), changed));
                GD.Print($"[GUO bench] edit {edit.Name} {op}: visible {Since(watch, watch.Visible):0.0} ms, done {Ms(done - watch.Issued):0.0} ms");
            }
        }
    }

    // The edit's cells as the program holds them now; a cell whose block is not loaded is outside the view and left out.
    private Dictionary<(int X, int Y), MapBenchCell> Snapshot(BenchCourse.Edit edit)
    {
        var cells = new Dictionary<(int X, int Y), MapBenchCell>();
        foreach ((int x, int y) in edit.Cells)
        {
            if (_world.Host.Scene.MapBenchReadCell(x, y) is { } cell) cells[(x, y)] = cell;
        }

        return cells;
    }

    // What the cells hold after the edit, by the rules the correctness judge applies.
    private static Dictionary<(int X, int Y), MapBenchCell> Expected(Dictionary<(int X, int Y), MapBenchCell> before, BenchCourse.Edit edit)
    {
        var after = before.ToDictionary(c => c.Key, c => c.Value.Copy());
        foreach (MapBenchCell cell in after.Values)
        {
            switch (edit.Op)
            {
                case "add_static":
                    cell.Statics.Add(((ushort)edit.Id, cell.LandZ, (ushort)edit.Hue));
                    cell.Statics.Sort();
                    break;
                case "land_z":
                    cell.LandZ = (sbyte)Math.Clamp(cell.LandZ + edit.Delta, sbyte.MinValue, sbyte.MaxValue);
                    break;
                case "land_id":
                    cell.LandId = (ushort)edit.Id;
                    break;
                case "delete_statics":
                    cell.Statics.Clear();
                    break;
            }
        }

        return after;
    }

    private bool Apply(WorldEditor editor, BenchCourse.Edit edit)
    {
        int facet = _course.Facet;
        if (edit.Op == "add_static" && edit.Cells.Count == 1)
        {
            (int x, int y) = edit.Cells[0];
            return editor.Stamp(facet, x, y, _world.Host.World.Map.GetTileZ(x, y), (ushort)edit.Id, (ushort)edit.Hue);
        }

        var blocks = new Dictionary<(int X, int Y), Action<WorldBlock>>();
        foreach (IGrouping<(int, int), (int X, int Y)> group in edit.Cells.GroupBy(c => (c.X >> 3, c.Y >> 3)))
        {
            var cells = group.ToList();
            blocks[group.Key] = block =>
            {
                if (edit.Op == "delete_statics")
                {
                    var gone = cells.Select(c => (c.X & 7, c.Y & 7)).ToHashSet();
                    _removed = Math.Max(_removed, 0) + block.Statics.RemoveAll(s => gone.Contains((s.X, s.Y)));
                    return;
                }

                foreach ((int x, int y) in cells)
                {
                    int at = (y & 7) * 8 + (x & 7);
                    switch (edit.Op)
                    {
                        case "add_static":
                            block.Statics.Add(new WorldStatic { Id = (ushort)edit.Id, X = (byte)(x & 7), Y = (byte)(y & 7), Z = block.LandZ[at], Hue = (ushort)edit.Hue });
                            break;
                        case "land_z":
                            block.LandZ[at] = (sbyte)Math.Clamp(block.LandZ[at] + edit.Delta, sbyte.MinValue, sbyte.MaxValue);
                            break;
                        case "land_id":
                            block.LandId[at] = (ushort)edit.Id;
                            break;
                        default:
                            throw new InvalidDataException($"unknown edit op {edit.Op}");
                    }
                }
            };
        }

        return editor.EditBatch(facet, blocks, edit.Name);
    }

    // --- pictures --------------------------------------------------------

    private async Task TakePictures()
    {
        string dir = Path.Combine(_out, "pictures");
        Directory.CreateDirectory(dir);
        // Proof that animated statics move: two pictures 0.6 s apart where the course says they can be seen.
        (int px, int py) = _course.AnimationProof ?? (_course.Routes[0].FromX, _course.Routes[0].FromY);
        byte[] first = null;
        await Once(() =>
        {
            _world.ForcedMouse = new Vector2I(-1, -1);
            Place(px, py);
        });
        await ViewReady("animation proof");
        await Seconds(1);
        await Once(() => first = ViewPixels());
        await Seconds(0.6);
        await Once(() => _animated = !ViewPixels().AsSpan().SequenceEqual(first));
        if (!_animated) (_arm == "old" ? _notes : _problems).Add($"two pictures at {px},{py} 0.6 s apart are alike: animated statics do not move");

        // Animated art still, so that runs compare pixel for pixel.
        await Once(() => _newer.Animate = false);
        foreach ((int x, int y) in new[] { (1496, 1628), (1240, 1040), (5400, 600) })
        {
            await Once(() => Place(x, y));
            await ViewReady($"picture {x},{y}");
            await Seconds(1);
            using Image shot = _world.BenchViewport.GetTexture().GetImage();
            shot.SavePng(Path.Combine(dir, $"view_{x}_{y}.png"));
        }
    }

    private byte[] ViewPixels()
    {
        using Image shot = _world.BenchViewport.GetTexture().GetImage();
        return shot.GetData();
    }

    // --- stage split -----------------------------------------------------

    // Two nodes either side of the view's _Process, so the view's own time per frame can be read apart.
    private void StartStageMarkers()
    {
        _savedViewPriority = _world.ProcessPriority;
        _world.ProcessPriority = 500;
        _viewBefore = new BenchMarker { OnTick = () => _viewStart = Stopwatch.GetTimestamp(), ProcessPriority = 499 };
        _viewAfter = new BenchMarker { OnTick = () => _viewEnd = Stopwatch.GetTimestamp(), ProcessPriority = 501 };
        AddChild(_viewBefore);
        AddChild(_viewAfter);
        PerfStages.Enabled = true;
    }

    // --- end -------------------------------------------------------------

    /// <summary>Puts the window, the pace and the view back, once, whichever way the run ends.</summary>
    private void Restore()
    {
        if (_restored) return;
        _restored = true;
        _injector?.Stop();
        _rec = null;
        _injector = null;
        _watch = null;
        _checkFrames = null;

        void Try(Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                _problems.Add($"restoring the editor failed: {ex.GetType().Name}: {ex.Message}");
            }
        }

        if (_stageRun && _viewBefore != null)
        {
            Try(() =>
            {
                PerfStages.Enabled = false;
                _world.ProcessPriority = _savedViewPriority;
            });
        }

        if (_paceApplied)
        {
            _paceApplied = false;
            Try(() =>
            {
                DisplayServer.WindowSetVsyncMode(_savedVsync);
                Engine.MaxFps = _savedMaxFps;
                OS.LowProcessorUsageMode = _savedLowProcessor;
                OS.LowProcessorUsageModeSleepUsec = _savedSleep;
            });
        }

        if (_viewChanged && _world != null && IsInstanceValid(_world))
        {
            Try(() => _newer?.Restore());
            Try(() =>
            {
                if (_world.BenchContainer != null) _world.BenchContainer.GuiInput -= OnViewInput;
                _world.ForcedMouse = null;
                _restoreChrome?.Invoke();
                _world.SetFixedSize(null);
                _world.BenchFocusWorkspace(false);
            });
        }

        if (_windowSaved)
        {
            Try(() =>
            {
                DisplayServer.WindowSetFlag(DisplayServer.WindowFlags.AlwaysOnTop, _savedOnTop);
                DisplayServer.WindowSetFlag(DisplayServer.WindowFlags.NoFocus, _savedNoFocus);
                DisplayServer.WindowSetMode(DisplayServer.WindowMode.Windowed);
                DisplayServer.WindowSetCurrentScreen(_savedScreen);
                DisplayServer.WindowSetMode(_savedMode);
            });
        }
    }

    private void NoteFrameEnds()
    {
        static string Spread(List<double> ms)
        {
            if (ms.Count == 0) return "none";
            ms.Sort();
            return $"median {ms[ms.Count / 2]:0.00} ms, p95 {ms[ms.Count * 95 / 100]:0.00}, max {ms[^1]:0.00} over {ms.Count}";
        }

        _notes.Add($"a frame ends in C#'s end-of-frame callback, which came after that frame's frame_post_draw by: {Spread(_afterPostDrawMs)}");
        if (_viewPause != null) _notes.Add($"the World tab's pause during the routes: {Spread(_pauseMs)}");
    }

    private void Finish()
    {
        if (_quitting) return;
        _quitting = true;
        _tick = null;
        Restore();
        NoteFrameEnds();
        WriteResult();
        GD.Print($"[GUO bench] {(_complete && _problems.Count == 0 ? "complete" : "NOT complete")}: {string.Join("; ", _problems)}");
        GetTree().Quit(_complete && _problems.Count == 0 ? 0 : 1);
    }
}

/// <summary>A node whose only job is to say when its turn in _Process came (the stage-split run).</summary>
[Tool]
public partial class BenchMarker : Node
{
    internal Action OnTick;

    public override void _Process(double delta) => OnTick?.Invoke();
}
#endif
