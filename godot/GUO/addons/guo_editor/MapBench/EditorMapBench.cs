#if TOOLS
namespace GUO.Editor;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime;
using System.Runtime.CompilerServices;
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
    private const string CellsFlag = "--guo-bench-cells";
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
    private Action<long> _animationCapture;
    private Func<string> _readiness;
    private string _waiting;
    private long _frames, _frameStart, _preDraw, _lastPresent, _allocAtStart, _postDrawAt;
    private int _framesDrawn;
    private bool _endPosted;
    private long _drawCountSeen;
    private readonly List<double> _afterPostDrawMs = new(65536), _pauseMs = new(65536);
    private PropertyInfo _viewPause;
    // Thread time, in BenchThreadTime.Stamp units: at this frame's start and at the last presented frame's end, and the
    // instrument's own, all of it so far and as of that end.
    private long _cpuStart, _cpuPrevEnd, _obsTotal, _obsAtPrevEnd;
    private double _previousProcess;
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
    // GoTo (the native arrow handler) moves the host by whole cells, snapping fractions and height.
    // Preserve only the actual cell delta across the next placement of the continuous route.
    private (int X, int Y) _placed;
    private (int X, int Y) _movement;
    // Where the camera is steered without that offset, at this frame; and where the last drawn picture shows it.
    private Func<double, (double X, double Y)> _path;
    private double _baseX = double.NaN, _baseY = double.NaN, _drawnX = double.NaN, _drawnY = double.NaN;
    // The vertical screen pixels the last drawn frame was off the route by, what the key in flight must show, and what
    // was shown when it was handled.
    private double _residualV, _wantV, _beforeV;
    private BenchCells _cells;
    private bool _claimed;
    private Dictionary<string, object> _suppression;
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
    private Action _restoreChrome, _restoreViewState;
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
        // Before the plugin or this run changes a window flag, so that all of them can be given back.
        if (outDir != null && DisplayServer.GetName() != "headless")
        {
            _savedMode = DisplayServer.WindowGetMode();
            _savedScreen = DisplayServer.WindowGetCurrentScreen();
            _savedNoFocus = DisplayServer.WindowGetFlag(DisplayServer.WindowFlags.NoFocus);
            _savedOnTop = DisplayServer.WindowGetFlag(DisplayServer.WindowFlags.AlwaysOnTop);
        }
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

    /// <summary>
    /// A commit without the pan cannot put a chosen point in the middle, so it cannot be judged by where the picture
    /// is (rules 3a, 9a, 10a): keys count when handled and drawn, and a view is ready when what it holds is. Such a run is
    /// reported, not scored.
    /// </summary>
    private bool Stepped => _newer?.PanBy == null;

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
        _commandedSample = _handledSample;

        TaskCompletionSource<bool> done = _tickDone;
        try
        {
            if (_tick != null && !_tick())
            {
                _tick = null;
                done.TrySetResult(true);
            }

            if (_steering && _path != null)
            {
                double t = _rec == null ? 0 : Math.Max(0, Ms(_frameStart - _rec.Origin) / 1000);
                (_baseX, _baseY) = _path(t);
                var host = _world.Host;
                _movement.X += host.X - _placed.X;
                _movement.Y += host.Y - _placed.Y;
                _obsTotal += Cpu() - _cpuStart;
                Steer(_baseX + _movement.X, _baseY + _movement.Y);
                _placed = (host.X, host.Y);
            }
        }
        catch (Exception ex)
        {
            _tick = null;
            done?.TrySetException(ex);
        }
    }

    private void OnPreDraw() => _preDraw = Stopwatch.GetTimestamp();

    private void OnPostDraw() => _postDrawAt = Stopwatch.GetTimestamp();

    private void OnFrameEnd()
    {
        long now = Stopwatch.GetTimestamp();
        long stamp = Cpu();
        _endPosted = false;
        if (!IsInstanceValid(this) || !_connected) return;
        int presented = Engine.GetFramesDrawn();
        BenchRoute rec = _rec;
        bool recording = rec != null && _recordFrames && _frameStart >= rec.Origin && Ms(_frameStart - rec.Origin) < rec.Duration * 1000;
        if (presented == _framesDrawn) // nothing was shown this round
        {
            _obsTotal += Cpu() - stamp;
            return;
        }

        _framesDrawn = presented;
        _previousProcess = BenchThreadTime.ProcessSeconds();

        long observerNow = _obsTotal;
        // Whether the map itself was drawn into this frame, or the view showed its last picture again.
        long drawCount = _newer?.DrawCount ?? -1;
        bool drawn = drawCount < 0 || drawCount != _drawCountSeen;
        _drawCountSeen = drawCount;
        if (drawn) ReadCamera();
        if (_postDrawAt != 0 && _afterPostDrawMs.Count < _afterPostDrawMs.Capacity) _afterPostDrawMs.Add(Ms(now - _postDrawAt));
        // The pause the World tab took after the last frame, where the commit under test has one.
        if (_rec != null && _viewPause?.GetValue(_world) is double pause && _pauseMs.Count < _pauseMs.Capacity) _pauseMs.Add(pause);

        int frame = -1;
        if (recording)
        {
            if (rec.Full) rec.Overflow = true;
            else
            {
                frame = rec.Count;
                Record(rec, Ms(_frameStart - rec.Origin), now, stamp, observerNow, drawn);
            }
        }

        if (drawn)
        {
            ResolveLatency(now, frame);
            _movement = default;
        }
        GiveUpLateSample(now);
        if (_checkFrames != null) _checkFrames.Add((now, ChangedPixels()));
        if (_readiness != null) _waiting = _readiness();
        if (_watch != null) Watch(_watch, now, stamp - observerNow, drawn);

        if (_stageRun) PerfStages.Take(_stageMs, _stageDrawn);
        if (_animationCapture != null)
        {
            try { _animationCapture(now); }
            catch (Exception ex)
            {
                _animationCapture = null;
                _problems.Add($"animation proof failed: {ex.Message}");
            }
        }
        _lastPresent = now;
        _cpuPrevEnd = stamp;
        _obsAtPrevEnd = observerNow;
        _obsTotal += Cpu() - stamp; // what this callback took is the instrument's, not the program's
    }

    // The end of the frame before a route's first recorded one: its wall time and processor times count from here.
    private void Baseline(BenchRoute rec)
    {
        rec.Start = _lastPresent;
        rec.CpuStartAt = _cpuPrevEnd;
        rec.ObserverStartAt = _obsAtPrevEnd;
        rec.ProcessStartS = _previousProcess;
    }

    private void ReadCamera()
    {
        if (_world.Host?.Scene is not { } scene) return;
        (_drawnX, _drawnY) = scene.MapBenchCamera();
        // Off the route's own position, on the screen: a cell along both axes is 44 pixels down.
        if (_steering) _residualV = 22 * ((_drawnX - _baseX) + (_drawnY - _baseY)) * _zoom;
    }

    private void Record(BenchRoute rec, double t, long now, long stamp, long observerNow, bool drawn)
    {
        int n = rec.Count++;
        if (n == 0 && rec.Start == 0) throw new InvalidOperationException("route has no preceding present");
        long observer = observerNow - (n == 0 ? rec.ObserverStartAt : _obsAtPrevEnd);
        rec.T[n] = t;
        rec.X[n] = _drawnX;
        rec.Y[n] = _drawnY;
        rec.Drawn[n] = drawn;
        rec.Cpu[n] = stamp - (n == 0 ? rec.CpuStartAt : _cpuPrevEnd) - observer;
        rec.ProcessEndS = _previousProcess;
        rec.CpuInside[n] = stamp - _cpuStart;
        rec.Observer[n] = observer;
        // The first interval starts at the last actual present, even if the resting view skipped updates.
        rec.Interval[n] = Ms(now - _lastPresent);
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

    // A sample ends with the present of the first frame drawn with its displacement in the camera: the drawn picture is
    // off the route by the key's cell, the right way, and was not before the key.
    private void ResolveLatency(long now, int frame)
    {
        BenchInjector injector = _injector;
        if (injector == null || _rec == null) return;
        int i = injector.Resolved;
        if (i >= injector.Sent || _commandedSample < i) return;
        if (!_drags && !Stepped && !(Math.Abs(_residualV - _wantV) <= 1 &&
            (_residualV - _beforeV) * Math.Sign(_wantV) >= 1)) return;
        double latency = Ms(now - Volatile.Read(ref injector.SentAt[i]));
        if (latency > MissedMs) return;
        if (_drags) _rec.LatencyDrag.Add(latency);
        else if (!_recordFrames) _rec.Latency.Add(latency);
        else if (frame < 0 || Ms(now - _rec.Origin) > _rec.Duration * 1000) _rec.Late++;
        else
        {
            _rec.Latency.Add(latency);
            _rec.SampleIds.Add(i);
            _rec.SampleFrames.Add(frame);
            _rec.Displacement.Add(_residualV);
        }

        injector.Resolve();
    }

    private void GiveUpLateSample(long now)
    {
        BenchInjector injector = _injector;
        if (injector == null || _rec == null) return;
        int i = injector.Resolved;
        if (i >= injector.Sent || Ms(now - Volatile.Read(ref injector.SentAt[i])) <= MissedMs) return;
        _rec.Missed++;
        injector.Resolve();
    }

    private void Watch(BenchWatch watch, long now, long cpu, bool drawn)
    {
        if (watch.First == 0) watch.First = now;
        _world.Host.Scene.MapBenchCount(out int land, out int statics);
        watch.Frames.Add((now, land, statics));
        if (watch.Visible != 0 || !drawn || watch.Pending == null) return;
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
        long begin = Cpu();
        if (e is InputEventKey { Pressed: true } key)
        {
            int cells = key.Keycode == Key.Down ? 1 : -1;
            _wantV = 44 * cells * _zoom;
            _beforeV = _residualV;
            _handledSample = i;
        }
        else if (e is InputEventMouseMotion)
        {
            _handledSample = i;
        }
        _obsTotal += Cpu() - begin;
    }

    // --- the camera ------------------------------------------------------

    /// <summary>A jump: the view's own go-to and, in the same step, the pan that puts the target in the middle.</summary>
    private void Place(double x, double y)
    {
        _movement = default;
        _world.GoTo(_course.Facet, (int)Math.Round(x), (int)Math.Round(y));
        (_baseX, _baseY) = (x, y);
        Steer(x, y);
        _placed = (_world.Host.X, _world.Host.Y);
    }

    /// <summary>
    /// Puts the map point (x, y) at height 0 in the middle of the view, as a drag does, so the height of the ground never
    /// moves the picture. A commit without that pan centres on the ground's height, or steps by cells.
    /// </summary>
    private void Steer(double x, double y)
    {
        if (_newer.PanBy != null)
        {
            (double px, double py) = ((x - y) * 22, (x + y) * 22 + 22);
            (double atX, double atY) = _newer.Look();
            if (Math.Abs(px - atX) > 1e-6 || Math.Abs(py - atY) > 1e-6) _newer.PanBy(px - atX, py - atY);
        }
        else if (_newer.MoveCamera != null)
        {
            _newer.MoveCamera(x, y);
        }
        else if (_world.Host.X != (int)Math.Round(x) || _world.Host.Y != (int)Math.Round(y))
        {
            _world.GoTo(_course.Facet, (int)Math.Round(x), (int)Math.Round(y));
        }
    }

    /// <summary>
    /// Waits until every cell of the view is loaded and shown, at most 10 s: the cells given, else those the game holds.
    /// </summary>
    private async Task ViewReady(string where, BenchCells.Set view = null, Func<string> state = null)
    {
        long until = Stopwatch.GetTimestamp() + 10 * Stopwatch.Frequency;
        _waiting = "no present";
        _readiness = state ?? (() => view == null ? _world.Host.Scene.MapBenchViewPending() : _world.Host.Scene.MapBenchCellsShown(view));
        await Ticks(() => _waiting != null && Stopwatch.GetTimestamp() < until);
        _readiness = null;
        if (_waiting != null) throw new TimeoutException($"{where}: the view was not complete after 10 s: {_waiting}");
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
            ReadArgs();
            // Nothing is touched or written until the folder and the project are known to be this run's own.
            if (OperatingSystem.IsWindows() && EditorSmoke.ArgValue(CoverFlag) == null)
                throw new InvalidOperationException($"refused: the window would cover the primary screen; {CoverFlag} says nobody is working there");
            BenchSafety.Fresh(_out, _project);
            BenchSafety.Claim(EditorData.Setting("UO_WORLD_PROJECT", ""), _project, _token);
            _claimed = true;
            if (EditorSmoke.ArgValue(CellsFlag) is { } cells) _cells = BenchCells.Load(cells, _course, _zoom);
            else if (_phases.Contains("jumps") || _phases.Contains("edits")) _problems.Add($"missing {CellsFlag}: the cells in view come from the map files");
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
        // What the window was is kept since the constructor.
        _windowSaved = true;
        DisplayServer.WindowSetMode(DisplayServer.WindowMode.Windowed);
        DisplayServer.WindowSetCurrentScreen(DisplayServer.GetPrimaryScreen());
        DisplayServer.WindowSetMode(DisplayServer.WindowMode.Maximized);
        DisplayServer.WindowSetFlag(DisplayServer.WindowFlags.NoFocus, true);
        DisplayServer.WindowSetFlag(DisplayServer.WindowFlags.AlwaysOnTop, true);
        await Frames(30);

        _newer = new BenchNewer(_world, _world.Host);
        _restoreViewState = KeepViewState();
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

    // What this run changes of the view and the editor keeps: the height range, cutaway, ghost roofs, layer and guide ticks.
    private Action KeepViewState()
    {
        WorldViewState state = _world.ViewState;
        int min = state.ZMin, max = state.ZMax;
        bool cutaway = state.Cutaway, ghost = state.GhostRoofs;
        var layers = new[] { "Land", "Statics", "Multis", "Roofs" }.Select(n => (Name: n, On: _world.GetToggle(n))).ToArray();
        (bool grid, bool altitude, bool blocks) = (_world.Guides.Grid, _world.Guides.Altitude, _world.Guides.Blocks);
        float zoom = _world.Host.Scene.Camera.Zoom;
        return () =>
        {
            foreach ((string name, bool? on) in layers)
            {
                if (on is { } was) _world.SetToggle(name, was);
            }

            state.SetRange(min, max);
            state.Cutaway = cutaway;
            state.GhostRoofs = ghost;
            (_world.Guides.Grid, _world.Guides.Altitude, _world.Guides.Blocks) = (grid, altitude, blocks);
            _world.Host.Scene.Camera.Zoom = zoom;
        };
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

        await Once(() =>
        {
            _movement = default;
            _handledSample = _commandedSample = -1;
            _residualV = _wantV = _beforeV = 0;
            _placed = (_world.Host.X, _world.Host.Y);
            _path = route.At;
            _steering = _recordFrames = true;
            Baseline(rec);
            rec.Origin = _frameStart;
            _injector = injector;
            _rec = rec;
            injector.Start(rec.Origin, route.Seconds * 1000);
        });
        await Ticks(() =>
        {
            double t = Math.Max(0, Ms(_frameStart - rec.Origin) / 1000);
            return t < route.Seconds;
        });
        injector.Stop();
        while (injector.Resolved < injector.Sent) { rec.Missed++; injector.Resolve(); }
        process.Refresh();
        rec.Planned = injector.Count;
        rec.Sent = injector.Sent;
        rec.Unresolved = injector.Sent - injector.Resolved;
        rec.Due = injector.DueMs.ToArray();
        rec.SentMs = rec.SampleIds.Select(i => Ms(Volatile.Read(ref injector.SentAt[i]) - rec.Origin)).ToArray();
        _rec = null;
        _injector = null;
        _steering = _recordFrames = false;
        _path = null;
        _movement = default;

        rec.WorkingSetMb[1] = process.WorkingSet64 / 1048576.0;
        for (int i = 0; i < 3; i++) rec.Gc[i] = GC.CollectionCount(i) - gc[i];
        _routes.Add(rec);
        CheckRoute(route, rec);
        await Frames(2);
        GD.Print($"[GUO bench] {route.Name} pass {pass}: {rec.Count} frames, {rec.Latency.Count} latency samples, {rec.Late} late, {rec.Missed} missed");
    }

    private void CheckRoute(BenchCourse.Route route, BenchRoute rec)
    {
        string tag = $"{rec.Name} {rec.Pass}";
        if (rec.Count == 0) _problems.Add($"{tag}: no frame was presented");
        if (rec.Overflow) _problems.Add($"{tag}: more frames than the arrays hold; its last ones are missing");
        if (rec.Latency.Count < _course.LatencySamples) _problems.Add($"{tag}: {rec.Latency.Count} latency samples, {_course.LatencySamples} wanted");
        if (rec.Planned - rec.Latency.Count > 0.02 * rec.Planned)
            _problems.Add($"{tag}: {rec.Latency.Count} of {rec.Planned} planned keys counted ({rec.Planned - rec.Sent} not sent, {rec.Late} late, {rec.Missed} missed)");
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

    // Down and Up in turn. Each native step lasts one drawn frame.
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
        _recordFrames = false;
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
        await Once(() =>
        {
            _movement = default;
            _residualV = 0;
            _placed = (_world.Host.X, _world.Host.Y);
            _path = _ => (still.FromX, still.FromY);
            _steering = true;
        });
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
            // A camera move changes most of the map; water and other small motion do not.
            int half = _checkRegion.Size.X * _checkRegion.Size.Y / 2;
            // Wait for the answer, the timed sample and the changed picture: at most 2 s, as the other driver does.
            await Ticks(() =>
            {
                long at = Volatile.Read(ref injector.SentAt[0]);
                bool answered = at > 0 && rec.Latency.Count > 0 && _checkFrames.Exists(f => f.At > at && f.Changed > half);
                return !answered && Stopwatch.GetTimestamp() < rec.Origin + 2 * Stopwatch.Frequency;
            });
            injector.Stop();
            _rec = null;
            _injector = null;
            List<(long At, int Changed)> frames = _checkFrames;
            _checkFrames = null;

            long sent = injector.SentAt[0];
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

        if (!Stepped) await CheckSuppression(all);
        _steering = false;
        _path = null;
        _movement = default;
        _checkBefore = null;
    }

    // A key whose movement is held back must not be counted: the proof that a sample is only credited when drawn.
    private async Task CheckSuppression(InputEvent[][] all)
    {
        // The last key was an Up, so the next to show a movement is a Down.
        foreach (InputEvent e in all[0]) e.Device = BenchInjector.DeviceBase;
        var injector = new BenchInjector(new[] { 40.0 }, new[] { all[0] }, _seed);
        var rec = new BenchRoute("suppression", 1, 1, false) { Duration = 60 };
        await Settle();
        await Once(() =>
        {
            _world.BenchNativeKeys(false);
            _handledSample = _commandedSample = -1;
            rec.Origin = Stopwatch.GetTimestamp();
            _injector = injector;
            _rec = rec;
            injector.Start(rec.Origin, 10_000);
        });
        await Seconds(0.3);
        injector.Stop();
        bool handled = _handledSample == 0;
        _rec = null;
        _injector = null;
        _world.BenchNativeKeys(true);
        _suppression = new Dictionary<string, object> { ["sent"] = injector.Sent, ["handled"] = handled, ["credited"] = rec.Latency.Count };
        if (injector.Sent != 1 || !handled) _problems.Add("suppression check: the key did not arrive");
        if (rec.Latency.Count != 0) _problems.Add("suppression check: a key whose movement was held back was counted");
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
            for (int j = 0; j < _course.Jumps.Count; j++)
            {
                (int x, int y) = _course.Jumps[j];
                BenchCells.Set view = _cells?.Jumps[j], judged = Stepped ? null : view;
                var watch = new BenchWatch
                {
                    Pending = view == null ? null
                        : () => judged == null ? _world.Host.Scene.MapBenchViewPending() : _world.Host.Scene.MapBenchCellsShown(judged),
                };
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
                if (watch.Visible == 0 || Since(watch, watch.Visible) > _course.JumpHoldSeconds * 1000) _problems.Add($"jump to {x},{y} pass {pass}: the view was not visible after {_course.JumpHoldSeconds} s: {watch.Why}");
                CheckCentre($"jump to {x},{y} pass {pass}", x, y);
                _jumps.Add(new BenchJump(x, y, pass, Ms(watch.First - watch.Issued), Since(watch, watch.Visible), Ms(watch.Frames[complete].At - watch.Issued),
                    watch.Visible == 0 ? double.NaN : CpuMs(watch.VisibleCpu - watch.IssuedCpu), last.Land, last.Statics,
                    view?.Cells.Length ?? 0, view?.Sha256, view?.NoDrawLand ?? 0));
            }
        }
    }

    // The last drawn picture has the target in its middle, within a pixel.
    private void CheckCentre(string where, int x, int y)
    {
        double u = 22 * ((_drawnX - x) - (_drawnY - y)) * _zoom, v = 22 * ((_drawnX - x) + (_drawnY - y)) * _zoom;
        if (!Stepped && !(Math.Abs(u) <= 1 && Math.Abs(v) <= 1))
            _problems.Add($"{where}: the picture's middle is {u:0.0},{v:0.0} pixels off the target");
    }

    private static double Since(BenchWatch watch, long at) => at == 0 ? double.NaN : Ms(at - watch.Issued);

    // --- edits -----------------------------------------------------------

    private async Task RunEdits()
    {
        WorldEditor editor = _world.Editor;
        VerifyProject();
        _notes.Add("edits went to this run's throwaway world project; taken is the return of the call that made the edit (handed to the operating system); durable is not proven, so null");
        if (_cells == null) return;

        await Once(PrepareEdits);
        foreach (BenchCourse.Edit edit in _course.Edits)
        {
            int cx = (edit.Cells.Min(c => c.X) + edit.Cells.Max(c => c.X)) / 2;
            int cy = (edit.Cells.Min(c => c.Y) + edit.Cells.Max(c => c.Y)) / 2;
            await Once(() => Place(cx, cy));

            Dictionary<(int X, int Y), MapBenchCell> before = null, after = null;
            foreach (string op in new[] { "do", "undo", "redo" })
            {
                BenchCells.Set view = _cells.Edits[(edit.Name, op)];
                // Before each: the view as it is now is all there, then 1.5 s. Undo's view is the one before the edit.
                var prior = _cells.Edits[(edit.Name, op == "undo" ? "do" : "undo")];
                var previous = op == "undo" ? after : before;
                await ViewReady($"edit {edit.Name} {op}", Stepped ? null : prior, previous == null || Stepped ? null
                    : () => _world.Host.Scene.MapBenchCellsPending(previous, edit.Cells, prior.Members, prior));
                await Seconds(1.5);

                var watch = new BenchWatch();
                long done = 0, jitMethods = 0;
                double jitMs = 0;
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
                    watch.Pending = () => _world.Host.Scene.MapBenchCellsPending(want, edit.Cells, view.Members, Stepped ? null : view);
                    long methods = JitInfo.GetCompiledMethodCount(currentThread: true);
                    TimeSpan compiling = JitInfo.GetCompilationTime(currentThread: true);
                    _obsTotal += Cpu() - observed;
                    watch.Issued = Stopwatch.GetTimestamp();
                    watch.IssuedCpu = Cpu() - _obsTotal;
                    changed = op switch { "undo" => editor.Undo(), "redo" => editor.Redo(), _ => Apply(editor, edit) };
                    done = Stopwatch.GetTimestamp();
                    observed = Cpu();
                    jitMethods = JitInfo.GetCompiledMethodCount(currentThread: true) - methods;
                    jitMs = (JitInfo.GetCompilationTime(currentThread: true) - compiling).TotalMilliseconds;
                    _obsTotal += Cpu() - observed;
                    _watch = watch;
                });
                long until = watch.Issued + 3 * Stopwatch.Frequency;
                await Ticks(() => watch.Visible == 0 && Stopwatch.GetTimestamp() < until);
                _watch = null;
                await Ticks(() => Stopwatch.GetTimestamp() < Math.Max(done, watch.Visible) + Stopwatch.Frequency / 2);
                if (!changed && op == "do" && _removed == 0)
                {
                    // Undo would take back the edit before this one, so there is nothing to time.
                    _problems.Add($"edit {edit.Name} changed nothing: its area holds no statics on this map");
                    break;
                }

                if (!changed) throw new InvalidOperationException($"{edit.Name} {op} changed nothing: {_world.Error}");
                if (watch.Visible == 0 || watch.Visible > until || done > until)
                    throw new TimeoutException($"edit {edit.Name} {op}: not visible and acknowledged within 3 s: {watch.Why}");
                CheckCentre($"edit {edit.Name} {op}", cx, cy);
                _edits.Add(new BenchEdit(edit.Name, op, Since(watch, watch.Visible), Ms(done - watch.Issued),
                    watch.Visible == 0 ? double.NaN : CpuMs(watch.VisibleCpu - watch.IssuedCpu), changed, view.Cells.Length, view.Sha256, view.NoDrawLand,
                    jitMethods, jitMs));
                GD.Print($"[GUO bench] edit {edit.Name} {op}: visible {Since(watch, watch.Visible):0.0} ms, done {Ms(done - watch.Issued):0.0} ms, "
                    + $"compiled in the call {jitMethods}");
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

        return editor.EditBatch(facet, BlockEdits(edit), edit.Name);
    }

    // Rules 2.2 item 17: compiling the driver's own translation is not part of an edit. Each course edit's block edits are
    // built and run once on a block of their own, with a static on every cell so that deleting runs too. The map is not touched.
    private void PrepareEdits()
    {
        RuntimeHelpers.PrepareMethod(typeof(EditorMapBench).GetMethod(nameof(Apply), BindingFlags.Instance | BindingFlags.NonPublic)!.MethodHandle);
        foreach (BenchCourse.Edit edit in _course.Edits)
        {
            foreach (Action<WorldBlock> change in BlockEdits(edit).Values)
            {
                var block = new WorldBlock();
                foreach ((int x, int y) in edit.Cells) block.Statics.Add(new WorldStatic { X = (byte)(x & 7), Y = (byte)(y & 7) });
                change(block);
            }
        }

        _removed = -1;
    }

    // What the edit does to each block it touches, as the editor takes it.
    private Dictionary<(int X, int Y), Action<WorldBlock>> BlockEdits(BenchCourse.Edit edit)
    {
        // Plain loops: what LINQ brings is compiled whenever the runtime likes, also after PrepareEdits.
        var cellsOf = new Dictionary<(int X, int Y), List<(int X, int Y)>>();
        foreach ((int x, int y) in edit.Cells)
        {
            if (!cellsOf.TryGetValue((x >> 3, y >> 3), out List<(int X, int Y)> list)) cellsOf[(x >> 3, y >> 3)] = list = new();
            list.Add((x, y));
        }

        var blocks = new Dictionary<(int X, int Y), Action<WorldBlock>>();
        foreach (((int X, int Y) key, List<(int X, int Y)> cells) in cellsOf)
        {
            blocks[key] = block =>
            {
                if (edit.Op == "delete_statics")
                {
                    var gone = new HashSet<(int, int)>();
                    foreach ((int x, int y) in cells) gone.Add((x & 7, y & 7));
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

        return blocks;
    }

    // --- pictures --------------------------------------------------------

    private async Task TakePictures()
    {
        string dir = Path.Combine(_out, "pictures");
        Directory.CreateDirectory(dir);
        // Proof that animated statics move: two pictures 0.6 s apart where the course says they can be seen.
        (int px, int py) = _course.AnimationProof ?? (_course.Routes[0].FromX, _course.Routes[0].FromY);
        byte[] first = null;
        long firstAt = 0;
        await Once(() =>
        {
            _world.ForcedMouse = new Vector2I(-1, -1);
            Place(px, py);
        });
        await ViewReady("animation proof");
        await Seconds(1.5);
        _animationCapture = now =>
        {
            if (firstAt != 0 && Ms(now - firstAt) < 590) return;
            using Image shot = _world.BenchViewport.GetTexture().GetImage();
            shot.Convert(Image.Format.Rgb8);
            bool before = firstAt == 0;
            if (shot.SavePng(Path.Combine(dir, before ? "animation-before.png" : "animation.png")) != Error.Ok)
                throw new IOException("could not keep the animation proof");
            if (before)
            {
                first = shot.GetData();
                firstAt = now;
                return;
            }
            double elapsed = Ms(now - firstAt);
            _view["animation_ms"] = elapsed;
            byte[] second = shot.GetData();
            int moving = Differences(first, second, _course.MovingRect), still = Differences(first, second, _course.StillRect);
            _view["animation_pixels"] = moving;
            _view["still_pixels"] = still;
            _animated = moving > 0 && still == 0 && elapsed is >= 550 and <= 650;
            if (!_animated)
                (_arm == "old" ? _notes : _problems).Add($"animation proof at {px},{py}: {moving} pixels of the moving rectangle and {still} of the still one differ after 0.6 s");
            _animationCapture = null;
        };
        long until = Stopwatch.GetTimestamp() + 10 * Stopwatch.Frequency;
        await Ticks(() => _animationCapture != null && Stopwatch.GetTimestamp() < until);
        if (_animationCapture != null) throw new TimeoutException("no pair of animation presents");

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

    // Pixels that differ within a rectangle of the course, given in unzoomed pixels from the middle of the view.
    private int Differences(byte[] a, byte[] b, (int X, int Y, int W, int H) r)
    {
        int width = _world.BenchViewport.Size.X, height = _world.BenchViewport.Size.Y, size = a.Length / (width * height), count = 0;
        int left = Math.Clamp((int)Math.Round(width / 2 + r.X * _zoom), 0, width), top = Math.Clamp((int)Math.Round(height / 2 + r.Y * _zoom), 0, height);
        int right = Math.Clamp((int)Math.Round(width / 2 + (r.X + r.W) * _zoom), 0, width);
        int bottom = Math.Clamp((int)Math.Round(height / 2 + (r.Y + r.H) * _zoom), 0, height);
        for (int y = top; y < bottom; y++)
        {
            for (int x = left; x < right; x++)
            {
                int at = (y * width + x) * size;
                if (!a.AsSpan(at, size).SequenceEqual(b.AsSpan(at, size))) count++;
            }
        }

        return count;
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
                if (_world.BenchContainer != null)
                {
                    _world.BenchContainer.GuiInput -= OnViewInput;
                    _world.BenchNativeKeys(true);
                }
                _world.ForcedMouse = null;
                _restoreChrome?.Invoke();
                _world.SetFixedSize(null);
                _world.BenchFocusWorkspace(false);
            });
            Try(() => _restoreViewState?.Invoke());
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
        if (!_claimed)
        {
            GD.Print($"[GUO bench] refused, nothing written: {string.Join("; ", _problems)}");
            GetTree().Quit(2);
            return;
        }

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

// The negative control leaves the benchmark listener connected to the real input queue.
public partial class WorldView
{
    private bool _benchDetached;

    internal void BenchNativeKeys(bool enabled)
    {
        if (enabled != _benchDetached) return;
        if (enabled) _container.GuiInput += OnInput;
        else _container.GuiInput -= OnInput;
        _benchDetached = !enabled;
    }
}
#endif
