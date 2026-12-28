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
using GUO.Renderer;

/// <summary>
/// The World tab's speed measurement, driven by tools/map_editor_bench. Present
/// only when the editor was started with <c>-- --guo-editor-map-bench DIR</c>.
/// It walks the shared course (routes, jumps, edits) through the same calls
/// the mouse and keys use, pushes synthetic input through Godot's input queue
/// for latency, writes <c>result.json</c> (guo-map-editor-bench/1) and quits.
/// It only measures: nothing here makes the view faster or slower on purpose.
/// </summary>
/// <remarks>
/// A frame is measured from the SceneTree's process_frame signal (before any
/// node's _Process) to C#'s end-of-frame callback of a frame that was drawn:
/// the first thing after the draw and its swap, and before the next input is
/// read. It is posted from process_frame, so it runs before anything a node
/// posts later (the World tab's pause). How long after RenderingServer's
/// frame_post_draw it comes is noted. All times are Stopwatch ticks, recorded
/// into arrays made before the route starts.
/// </remarks>
[Tool]
public partial class EditorMapBench : Node
{
    public const string Flag = "--guo-editor-map-bench";
    private const string CourseFlag = "--guo-bench-course";
    private const string ArmFlag = "--guo-bench-arm";
    private const string PaceFlag = "--guo-bench-pace";
    private const string ZoomFlag = "--guo-bench-zoom";
    private const string PassesFlag = "--guo-bench-passes";
    private const string RoutesFlag = "--guo-bench-routes";
    private const string PhasesFlag = "--guo-bench-phases";
    private const string SeedFlag = "--guo-bench-seed";
    private const string SleepSetting = "interface/editor/timers/low_processor_mode_sleep_usec";
    private const double WatchdogSeconds = 900;

    private readonly string _out;
    private readonly EditorData _data;
    private readonly WorldView _world;

    private BenchCourse _course;
    private string _arm = "shipped", _pace = "shipped";
    private double _zoom = 1.0;
    private int _passes = 2, _seed = 20261228;
    private HashSet<string> _routeFilter;
    private HashSet<string> _phases = new() { "routes", "latency-check", "jumps", "edits", "pictures" };
    private bool _stageRun;

    private readonly List<string> _notes = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private bool _connected, _complete, _quitting;

    // Per frame.
    private long _frames, _frameStart, _preDraw, _lastPresent, _allocAtStart;
    private long _postDrawAt;
    private int _framesDrawn;
    private bool _endPosted;
    private readonly List<double> _afterPostDrawMs = new(65536), _pauseMs = new(65536);
    private PropertyInfo _viewPause;
    private ulong _cpuStart, _cpuEnd;
    // The benchmark's own work after each frame's end (counting, recording), left out of jump and edit processor time.
    private ulong _cpuOwn, _shownCpu;
    private readonly double _baseMHz = BenchThreadTime.BaseClockMHz();
    private readonly double _cpuPerMs = BenchThreadTime.UnitsPerMs();
    private int _land, _statics;
    private readonly double[] _stageMs = new double[(int)PerfStages.Stage.Count];
    private readonly int[] _stageDrawn = new int[(int)PerfStages.Stage.Count];
    private long _viewStart, _viewEnd;
    private Func<bool> _tick;
    private TaskCompletionSource<bool> _tickDone;

    // Route recording and latency.
    private readonly List<BenchRoute> _routes = new();
    private BenchRoute _rec;
    private BenchInjector _injector;
    private string[] _kinds;
    private readonly List<(int Sample, long Frame)> _pending = new(16);
    private Random _rng;

    // Edits and jumps.
    private bool _awaitShow;
    private long _shownAt;
    private List<(long At, ulong Cpu, int Land, int Statics)> _jumpFrames;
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
    private DisplayServer.VSyncMode _savedVsync;
    private int _savedMaxFps, _savedSleep, _maxFpsUsed;
    private string _vsyncUsed = "unknown";
    private bool _savedLowProcessor, _paceApplied;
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
        // Before the client data is in: the first boot is at open sea, so the course starts with nothing loaded.
        _world.GoTo(0, 100, 100);
        _ = RunAsync();
    }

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
        _injector?.Stop();
    }

    // --- the frame -------------------------------------------------------

    private void OnProcessFrame()
    {
        _frameStart = Stopwatch.GetTimestamp();
        _cpuStart = BenchThreadTime.Stamp();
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
            _notes.Add($"stopped by the watchdog after {WatchdogSeconds} s");
            Finish();
            return;
        }

        HoldPace();

        if (_tick != null && !_tick())
        {
            _tick = null;
            TaskCompletionSource<bool> done = _tickDone;
            _tickDone = null;
            done.TrySetResult(true);
        }
    }

    private void OnPreDraw() => _preDraw = Stopwatch.GetTimestamp();

    private void OnPostDraw() => _postDrawAt = Stopwatch.GetTimestamp();

    private void OnFrameEnd()
    {
        _endPosted = false;
        if (!IsInstanceValid(this) || !_connected) return;
        int drawn = Engine.GetFramesDrawn();
        if (drawn == _framesDrawn) return; // nothing was shown this round
        _framesDrawn = drawn;

        long now = Stopwatch.GetTimestamp();
        if (_postDrawAt != 0 && _afterPostDrawMs.Count < _afterPostDrawMs.Capacity) _afterPostDrawMs.Add(Ms(now - _postDrawAt));
        // The pause the World tab took after the last frame, where the commit under test has one.
        if (_rec != null && _viewPause?.GetValue(_world) is double pause && _pauseMs.Count < _pauseMs.Capacity) _pauseMs.Add(pause);
        _cpuEnd = BenchThreadTime.Stamp();
        ulong work = _cpuEnd - _cpuOwn; // this thread's time so far, without the benchmark's own after-frame work
        if (_awaitShow)
        {
            _shownAt = now;
            _shownCpu = work;
            _awaitShow = false;
        }

        ResolveLatency(now);

        long countFrom = Stopwatch.GetTimestamp();
        var scene = _world?.Host?.Scene;
        if (scene != null)
        {
            scene.MapBenchCount(out _land, out _statics);
        }

        double countMs = Ms(Stopwatch.GetTimestamp() - countFrom);
        _jumpFrames?.Add((now, work, _land, _statics));

        if (_checkFrames != null)
        {
            _checkFrames.Add((now, ChangedPixels()));
        }

        BenchRoute rec = _rec;
        if (rec != null && _frameStart >= rec.Origin)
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
                    Record(rec, t, now, countMs);
                }
            }
        }

        if (_stageRun) PerfStages.Take(_stageMs, _stageDrawn);
        _lastPresent = now;
        _cpuOwn += BenchThreadTime.Stamp() - _cpuEnd;
    }

    private void Record(BenchRoute rec, double t, long now, double countMs)
    {
        int n = rec.Count++;
        rec.Cpu[n] = _cpuEnd - _cpuStart;
        rec.T[n] = t;
        rec.Work[n] = Ms(now - _frameStart);
        // The first frame counts from the route's start: a view that draws nothing at rest showed its last frame before it.
        rec.Interval[n] = _lastPresent == 0 ? 0 : Ms(now - Math.Max(_lastPresent, rec.Origin));
        rec.Process[n] = _preDraw > _frameStart ? Ms(_preDraw - _frameStart) : 0;
        rec.Render[n] = _preDraw > _frameStart ? Ms(now - _preDraw) : 0;
        double gpu = 0;
        foreach (Rid vp in _viewports) gpu += RenderingServer.ViewportGetMeasuredRenderTimeGpu(vp);
        rec.Gpu[n] = gpu;
        rec.Land[n] = _land;
        rec.Statics[n] = _statics;
        rec.X[n] = _world.Host.X;
        rec.Y[n] = _world.Host.Y;
        rec.CountMsTotal += countMs;
        if (rec.Stages != null)
        {
            PerfStages.Take(_stageMs, _stageDrawn);
            for (int s = 0; s < rec.Stages.Length; s++) rec.Stages[s][n] = _stageMs[s];
            rec.View[n] = _viewEnd > _viewStart && _viewStart > 0 ? Ms(_viewEnd - _viewStart) : 0;
            rec.AllocKb[n] = (GC.GetAllocatedBytesForCurrentThread() - _allocAtStart) / 1024.0;
        }
    }

    private void ResolveLatency(long now)
    {
        BenchInjector injector = _injector;
        if (injector == null)
        {
            return;
        }

        for (int k = _pending.Count - 1; k >= 0; k--)
        {
            (int sample, long frame) = _pending[k];
            if (_frames <= frame) continue; // the handler ran after this frame's draw
            long sent = Volatile.Read(ref injector.SentAt[sample]);
            if (sent > 0 && _rec != null)
            {
                _rec.Latency.Add(Ms(now - sent));
                _rec.LatencyKind.Add(_kinds[sample]);
            }

            _pending.RemoveAt(k);
        }
    }

    // Runs after the view's own handler, on the same event: the camera has moved by the time the next frame draws.
    private void OnViewInput(InputEvent e)
    {
        BenchInjector injector = _injector;
        if (injector == null) return;
        int i = e.Device - BenchInjector.DeviceBase;
        if (i < 0 || i >= injector.Count) return;
        if (e is InputEventKey { Pressed: true } or InputEventMouseMotion) _pending.Add((i, _frames));
    }

    // --- the driver ------------------------------------------------------

    private static double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

    private double CpuMs(ulong end, ulong start) => _cpuPerMs > 0 && end >= start ? (end - start) / _cpuPerMs : double.NaN;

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
            long dataBy = Stopwatch.GetTimestamp() + 300 * Stopwatch.Frequency;
            await Ticks(() => !_data.IsLoaded && _data.Error == null && Stopwatch.GetTimestamp() < dataBy);
            if (!_data.IsLoaded) throw new InvalidOperationException($"the client data did not load: {_data.Error ?? "timed out"}");

            await Setup();
            if (_phases.Contains("routes")) await RunRoutes();
            if (_phases.Contains("latency-check")) await CheckLatency();
            if (_phases.Contains("jumps")) await RunJumps();
            if (_phases.Contains("edits")) await RunEdits();
            if (_phases.Contains("pictures")) await TakePictures();
            _complete = true;
        }
        catch (Exception ex)
        {
            _notes.Add($"failed: {ex.GetType().Name}: {ex.Message}");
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
        _arm = EditorSmoke.ArgValue(ArmFlag) ?? _arm;
        _pace = EditorSmoke.ArgValue(PaceFlag) ?? _pace;
        if (_pace is not ("shipped" or "open")) throw new InvalidOperationException($"unknown pace {_pace}");
        if (EditorSmoke.ArgValue(ZoomFlag) is { } z) _zoom = double.Parse(z, System.Globalization.CultureInfo.InvariantCulture);
        if (EditorSmoke.ArgValue(PassesFlag) is { } p) _passes = int.Parse(p, System.Globalization.CultureInfo.InvariantCulture);
        if (EditorSmoke.ArgValue(SeedFlag) is { } s) _seed = int.Parse(s, System.Globalization.CultureInfo.InvariantCulture);
        if (EditorSmoke.ArgValue(RoutesFlag) is { } r) _routeFilter = r.Split(',').ToHashSet();
        if (EditorSmoke.ArgValue(PhasesFlag) is { } ph) _phases = ph.Split(',').ToHashSet();
        _stageRun = _phases.Contains("stages");
        _rng = new Random(_seed);
    }

    // --- set up ----------------------------------------------------------

    private async Task Setup()
    {
        EditorInterface.Singleton.SetMainScreenEditor(GuoEditorPlugin.WorldTabName);
        _world.Visible = true;

        // In front and nothing over it, on the primary screen, without taking the keyboard from whoever is there.
        DisplayServer.WindowSetMode(DisplayServer.WindowMode.Windowed);
        DisplayServer.WindowSetCurrentScreen(DisplayServer.GetPrimaryScreen());
        DisplayServer.WindowSetMode(DisplayServer.WindowMode.Maximized);
        DisplayServer.WindowSetFlag(DisplayServer.WindowFlags.NoFocus, true);
        DisplayServer.WindowSetFlag(DisplayServer.WindowFlags.AlwaysOnTop, true);
        await Frames(30);

        if (!_world.EnsureBooted()) throw new InvalidOperationException($"the World tab did not start: {_world.Error}");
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
        // The pointer rests in the middle of the map, as it does while a user works there.
        _world.ForcedMouse = view / 2;
        _world.BenchContainer.GuiInput += OnViewInput;
        await Frames(60);

        Vector2I size = _world.BenchViewport.Size;
        if (size != view) throw new InvalidOperationException($"the map area is {size}, not {view.X}x{view.Y}");
        if (Math.Abs(_world.Host.Scene.Camera.Zoom - 1.0 / _zoom) > 0.001)
            throw new InvalidOperationException($"the camera zoom is {_world.Host.Scene.Camera.Zoom}, not {1.0 / _zoom}");

        Rect2 rect = MapRect();
        var window = new Rect2(Vector2.Zero, GetTree().Root.Size);
        if (!window.Encloses(rect))
        {
            double shown = 100 * window.Intersection(rect).Area / rect.Area;
            string clipped = $"the map area {rect} is not all inside the window {window.Size}: {shown:0}% of it is on screen";
            // On the PC the whole area must show. A smaller screen (the Steam Deck) still draws the whole area.
            if (OperatingSystem.IsWindows()) throw new InvalidOperationException(clipped);
            _notes.Add($"{clipped}; it is still drawn in full");
        }

        FindViewports();
        RecordMachine(rect);
        ApplyPace();
        if (_stageRun) StartStageMarkers();
        await Seconds(2);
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
            int want = (int)_paceSettings["editor_setting_focused_sleep_usec"];
            if (OS.LowProcessorUsageModeSleepUsec != want)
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
                await RunRoute(route, warm: pass > 1);
            }
        }
    }

    private async Task RunRoute(BenchCourse.Route route, bool warm)
    {
        int facet = _course.Facet;
        await Once(() =>
        {
            _world.GoTo(facet, route.FromX, route.FromY);
            _world.BenchContainer.GrabFocus();
        });
        await Seconds(1);

        var rec = new BenchRoute(route.Name, warm, (int)(route.Seconds * 1500) + 600, _stageRun) { Duration = route.Seconds };
        InputEvent[][] events = MakeSamples(route.Seconds, _course.LatencySamples + 20, out double[] offsets, out string[] kinds);
        var injector = new BenchInjector(offsets, events);
        var process = System.Diagnostics.Process.GetCurrentProcess();
        process.Refresh();
        int[] gc = { GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2) };
        rec.WorkingSetMb[0] = process.WorkingSet64 / 1048576.0;

        int px = route.FromX, py = route.FromY;
        double mainCpu = 0;
        TimeSpan processCpu = default;
        await Once(() =>
        {
            mainCpu = BenchThreadTime.Milliseconds();
            processCpu = process.TotalProcessorTime;
            rec.Origin = Stopwatch.GetTimestamp();
            _kinds = kinds;
            _pending.Clear();
            _injector = injector;
            _rec = rec;
            injector.Start(rec.Origin);
        });
        await Ticks(() =>
        {
            double t = Ms(Stopwatch.GetTimestamp() - rec.Origin) / 1000;
            if (t >= route.Seconds) return false;
            (int tx, int ty) = route.At(t);
            if (tx != px || ty != py)
            {
                // Relative, so a latency sample's own step stays on top of the route.
                _world.GoTo(facet, _world.Host.X + tx - px, _world.Host.Y + ty - py);
                (px, py) = (tx, ty);
            }

            return true;
        });
        injector.Stop();
        await Frames(10); // the last samples' frames
        _rec = null;
        _injector = null;

        process.Refresh();
        rec.MainCpuMs = BenchThreadTime.Milliseconds() - mainCpu;
        rec.ProcessCpuMs = (process.TotalProcessorTime - processCpu).TotalMilliseconds;
        rec.WorkingSetMb[1] = process.WorkingSet64 / 1048576.0;
        for (int i = 0; i < 3; i++) rec.Gc[i] = GC.CollectionCount(i) - gc[i];
        rec.LatencyMissed = injector.SentAt.Count(s => s != 0) - rec.Latency.Count;
        _routes.Add(rec);
        GD.Print($"[GUO bench] {route.Name} {(warm ? "warm" : "cold")}: {rec.Count} frames, {rec.Latency.Count} latency samples, {rec.LatencyMissed} missed");
    }

    /// <summary>
    /// Prepared input for one route: an arrow key press (one cell) or a middle
    /// drag of one cell, two by two, each pair there and back so the camera
    /// stays on the route. At least 40 ms apart, at random moments.
    /// </summary>
    private InputEvent[][] MakeSamples(double seconds, int count, out double[] offsets, out string[] kinds)
    {
        double slot = Math.Max(41, (seconds * 1000 - 500) / count);
        offsets = new double[count];
        kinds = new string[count];
        var events = new InputEvent[count][];
        Control container = _world.BenchContainer;
        Vector2 centre = container.GetViewport().GetFinalTransform() * MapRect().GetCenter();
        float zoom = _world.Host.Scene.Camera.Zoom;
        for (int i = 0; i < count; i++)
        {
            offsets[i] = 250 + i * slot + _rng.NextDouble() * (slot - 40);
            int dir = i % 2 == 0 ? 1 : -1;
            int device = BenchInjector.DeviceBase + i;
            if (i / 2 % 2 == 0)
            {
                Key key = dir > 0 ? Key.Down : Key.Up;
                events[i] = new InputEvent[] { KeyEvent(key, true, device), KeyEvent(key, false, device) };
                kinds[i] = "key";
            }
            else
            {
                // A cell is 44 world pixels high; a drag down the screen moves the camera up (WorldView.Pan).
                var relative = new Vector2(0, -dir * 44.5f / zoom);
                events[i] = new InputEvent[]
                {
                    MiddleButton(centre, true, device),
                    new InputEventMouseMotion
                    {
                        Device = device, Position = centre + relative, GlobalPosition = centre + relative,
                        Relative = relative, ButtonMask = MouseButtonMask.Middle,
                    },
                    MiddleButton(centre + relative, false, device),
                };
                kinds[i] = "drag";
            }
        }

        return events;
    }

    private static InputEventKey KeyEvent(Key key, bool pressed, int device) =>
        new() { Keycode = key, PhysicalKeycode = key, Pressed = pressed, Device = device };

    private static InputEventMouseButton MiddleButton(Vector2 at, bool pressed, int device) =>
        new()
        {
            ButtonIndex = MouseButton.Middle, Pressed = pressed, Position = at, GlobalPosition = at,
            ButtonMask = pressed ? MouseButtonMask.Middle : 0, Device = device,
        };

    // --- latency check ---------------------------------------------------

    /// <summary>
    /// Proves the latency numbers: for a few samples on the still route, reads
    /// the window's pixels back every frame and finds the first frame whose map
    /// area changed. It must be the frame the measurement timed.
    /// </summary>
    private async Task CheckLatency()
    {
        BenchCourse.Route still = _course.Routes[0];
        await Once(() =>
        {
            _world.GoTo(_course.Facet, still.FromX, still.FromY);
            _world.BenchContainer.GrabFocus();
        });
        await Seconds(1);
        InputEvent[][] all = MakeSamples(10, 12, out _, out string[] kinds);
        Rect2 rect = _world.BenchContainer.GetViewport().GetFinalTransform() * MapRect();
        // Only what is on screen can be read back; on a small screen part of the map is not.
        _checkRegion = new Rect2I((Vector2I)rect.Position.Round(), (Vector2I)rect.Size.Round())
            .Intersection(new Rect2I(Vector2I.Zero, GetTree().Root.Size));

        for (int i = 0; i < all.Length; i++)
        {
            var injector = new BenchInjector(new[] { 30 + _rng.NextDouble() * 30 }, new[] { all[i] });
            // The device id carries the sample number; this injector has only sample 0.
            foreach (InputEvent e in all[i]) e.Device = BenchInjector.DeviceBase;
            var rec = new BenchRoute("latency-check", true, 64, false) { Duration = 0 };
            bool settled = await Settle();
            await Once(() =>
            {
                _checkFrames = new List<(long, int)>(64);
                _kinds = new[] { kinds[i] };
                _pending.Clear();
                _injector = injector;
                _rec = rec;
                injector.Start(Stopwatch.GetTimestamp());
            });
            await Frames(12);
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
            _latencyCheck.Add(new Dictionary<string, object>
            {
                ["kind"] = kinds[i],
                ["measured_ms"] = Math.Round(measured, 3),
                ["pixels_changed_ms"] = Math.Round(seen, 3),
                ["changed_pixels"] = firstAfter < 0 ? 0 : frames[firstAfter].Changed,
                ["settled"] = settled,
                ["same_frame"] = measured >= 0 && seen >= 0 && Math.Abs(measured - seen) < 0.001,
            });
        }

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
                var frames = new List<(long At, ulong Cpu, int Land, int Statics)>(4096);
                long issued = 0;
                ulong issuedCpu = 0;
                await Once(() =>
                {
                    issued = Stopwatch.GetTimestamp();
                    issuedCpu = BenchThreadTime.Stamp() - _cpuOwn;
                    _jumpFrames = frames;
                    _world.GoTo(_course.Facet, x, y);
                });
                await Seconds(_course.JumpHoldSeconds);
                _jumpFrames = null;
                if (frames.Count == 0) throw new InvalidOperationException($"no frame after the jump to {x},{y}");

                // Complete: the first frame from which every later one drew what the last one drew.
                (long At, ulong Cpu, int Land, int Statics) last = frames[^1];
                int complete = frames.Count - 1;
                while (complete > 0 && frames[complete - 1].Land == last.Land && frames[complete - 1].Statics == last.Statics) complete--;
                // A normal frame at that place: the middle one of the hold's last frames after completion.
                var settled = new List<double>();
                for (int i = Math.Max(complete + 1, frames.Count - 30); i < frames.Count; i++) settled.Add(CpuMs(frames[i].Cpu, frames[i - 1].Cpu));
                settled.Sort();
                _jumps.Add(new BenchJump(x, y, pass, Ms(frames[0].At - issued), Ms(frames[complete].At - issued), last.Land, last.Statics,
                    CpuMs(frames[complete].Cpu, issuedCpu), CpuMs(frames[0].Cpu, issuedCpu), settled.Count > 0 ? settled[settled.Count / 2] : double.NaN));
            }
        }
    }

    // --- edits -----------------------------------------------------------

    private async Task RunEdits()
    {
        WorldEditor editor = _world.Editor;
        if (_world.Host.Project == null) throw new InvalidOperationException("no world project is open: the edits need a throwaway one");
        _notes.Add($"edits went to the world project {Path.GetFileName(_world.Host.Project.Root)}; GUO saves each block file as it is edited");

        foreach (BenchCourse.Edit edit in _course.Edits)
        {
            int cx = (edit.Cells.Min(c => c.X) + edit.Cells.Max(c => c.X)) / 2;
            int cy = (edit.Cells.Min(c => c.Y) + edit.Cells.Max(c => c.Y)) / 2;
            await Once(() => _world.GoTo(_course.Facet, cx, cy));
            await Seconds(1.5);

            foreach (string op in new[] { "do", "undo", "redo" })
            {
                int landBefore = _land, staticsBefore = _statics;
                long issued = 0;
                ulong issuedCpu = 0;
                bool changed = false;
                _removed = -1;
                await Once(() =>
                {
                    issued = Stopwatch.GetTimestamp();
                    issuedCpu = BenchThreadTime.Stamp() - _cpuOwn;
                    changed = op switch { "undo" => editor.Undo(), "redo" => editor.Redo(), _ => Apply(editor, edit) };
                    _awaitShow = true;
                });
                await Ticks(() => _awaitShow);
                double ms = Ms(_shownAt - issued);
                double cpu = CpuMs(_shownCpu, issuedCpu);
                await Seconds(0.5);
                _edits.Add(new BenchEdit(edit.Name, op, ms, changed, landBefore, _land, staticsBefore, _statics, cpu));
                GD.Print($"[GUO bench] edit {edit.Name} {op}: {ms:0.0} ms, changed {changed}, statics {staticsBefore} -> {_statics}");
                if (!changed && op == "do" && _removed == 0)
                {
                    // Undo would take back the edit before this one, so there is nothing to time.
                    _notes.Add($"edit {edit.Name} changed nothing: its area holds no statics on this map; no undo or redo");
                    break;
                }

                if (!changed) throw new InvalidOperationException($"{edit.Name} {op} changed nothing: {_world.Error}");
            }
        }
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
        // Animated art still, so that runs compare pixel for pixel.
        await Once(() => _world.SetToggle("Animation", false));
        foreach ((int x, int y) in new[] { (1496, 1628), (1240, 1040), (5400, 600) })
        {
            await Once(() =>
            {
                _world.ForcedMouse = new Vector2I(-1, -1);
                _world.GoTo(_course.Facet, x, y);
            });
            await Seconds(1.5);
            using Image shot = _world.BenchViewport.GetTexture().GetImage();
            shot.SavePng(Path.Combine(dir, $"view_{x}_{y}.png"));
        }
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

    private void Restore()
    {
        _injector?.Stop();
        _rec = null;
        _injector = null;
        _checkFrames = null;
        if (_stageRun && _viewBefore != null)
        {
            PerfStages.Enabled = false;
            _world.ProcessPriority = _savedViewPriority;
        }

        if (_paceApplied)
        {
            _paceApplied = false;
            DisplayServer.WindowSetVsyncMode(_savedVsync);
            Engine.MaxFps = _savedMaxFps;
            OS.LowProcessorUsageMode = _savedLowProcessor;
            OS.LowProcessorUsageModeSleepUsec = _savedSleep;
        }

        if (_world != null && IsInstanceValid(_world))
        {
            if (_world.BenchContainer != null) _world.BenchContainer.GuiInput -= OnViewInput;
            _world.ForcedMouse = null;
            _restoreChrome?.Invoke();
            _world.SetFixedSize(null);
            _world.BenchFocusWorkspace(false);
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
        try
        {
            Restore();
        }
        catch (Exception ex)
        {
            _notes.Add($"restoring the editor failed: {ex.GetType().Name}: {ex.Message}");
        }

        NoteFrameEnds();
        WriteResult();
        GD.Print($"[GUO bench] {(_complete ? "complete" : "INCOMPLETE")}: {string.Join("; ", _notes)}");
        GetTree().Quit(_complete ? 0 : 1);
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
