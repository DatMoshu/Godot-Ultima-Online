// SPDX-License-Identifier: BSD-2-Clause

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Godot;
using GUO.Configuration;
using GUO.Game;
using GUO.Game.Managers;
using GUO.Game.Scenes;
using GUO.Renderer;
using GUO.Renderer.Lights;
using GUO.Renderer.SpeedMode;

namespace GUO.Host;

/// <summary>
/// The zoom probe's replay mode: the same place, night, light count and camera path every run, so two builds can
/// be compared frame for frame. Only runs when GUO_ZOOM_PROBE_OUT is set; without it the probe is unchanged.
/// </summary>
/// <remarks>
/// GUO_ZOOM_PROBE_OUT (absolute folder), _LABEL, _PLACE (a [go command), _STEPS (comma list; all when empty),
/// _NIGHT (light level 0 bright .. 30 dark), _FRAMES (warm frames per view), _CROWD (extra synthetic lights),
/// _FULLSCREEN=1, _SHOTS=1. Needs the probe account to be a GM. Lighting speed mode is measured; the wide-zoom
/// overview is on so the farthest native view and the whole facet can be reached. Weather is off and speech is
/// dropped (PerfFixture.Quiet); mobiles keep moving, as they would for a player.
/// </remarks>
internal static partial class ZoomProbe
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private sealed record View(string Name, float Zoom, bool Night, int Crowd = 0, bool Walk = false, bool Fit = false);

    private static readonly View[] Views =
    {
        new("z1-day", 1f, false),
        new("z1-night", 1f, true),
        new("z2.5-night", 2.5f, true),
        new("z5-night", 5f, true),
        new("fit-night", 0f, true, Fit: true),
        new("z1-night-crowd", 1f, true, Crowd: 90),
        new("z2.5-night-crowd", 2.5f, true, Crowd: 90),
        new("walk-z1-night", 1f, true, Walk: true),
        new("walk-z2.5-night", 2.5f, true, Walk: true),
    };

    private static int _nightLevel = 26, _warmFrames = 300;
    private static string _out, _label;
    private static bool _shots;

    private static string Env(string name, string fallback = "") =>
        System.Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : fallback;

    private static async Task RunReplay(Node host, string outDir)
    {
        _out = Path.GetFullPath(outDir);
        _label = Env("GUO_ZOOM_PROBE_LABEL", "run");
        _nightLevel = int.Parse(Env("GUO_ZOOM_PROBE_NIGHT", "26"));
        _warmFrames = int.Parse(Env("GUO_ZOOM_PROBE_FRAMES", "300"));
        _shots = Env("GUO_ZOOM_PROBE_SHOTS") == "1";
        Directory.CreateDirectory(_out);

        World world = Client.Game.UO.World;
        var scene = Client.Game.GetScene<GameScene>();
        if (!world.InGame || scene == null)
        {
            GD.PrintErr("[GUO] zoom probe: not in the world; nothing measured.");
            return;
        }

        if (Env("GUO_ZOOM_PROBE_FULLSCREEN") == "1")
        {
            DisplayServer.WindowSetMode(DisplayServer.WindowMode.Fullscreen);
            await InputProbe.Wait(host, 90);
        }

        var profile = ProfileManager.CurrentProfile;
        PerfProfilePreset.Apply("lighting-speed", world);
        profile.ExperimentalWorldOverview = true;
        profile.EnableMousewheelScaleZoom = true;
        profile.RestoreScaleAfterUnpressCtrl = false;
        profile.ReduceFPSWhenInactive = false;
        profile.UseCustomLightLevel = true;
        profile.LightLevelType = 0;
        PerfFixture.Quiet = true;
        world.Weather.Reset();

        await InputProbe.Say(host, Env("GUO_ZOOM_PROBE_PLACE", "[go 1434 1699 0"));
        await InputProbe.Wait(host, 120);
        FillWindow();
        CloseGumps();
        Pin(true);
        await InputProbe.Wait(host, 240);

        Rid viewport = host.GetViewport().GetViewportRid();
        RenderingServer.ViewportSetMeasureRenderTime(viewport, true);
        bool profiling = GUO.Utility.Profiler.Enabled;
        GUO.Utility.Profiler.Enabled = true;
        using var measurement = new PerfProbe.MeasurementState();
        measurement.Uncap();
        await InputProbe.Wait(host, 60);

        var steps = Env("GUO_ZOOM_PROBE_STEPS").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        bool Wanted(string name) => steps.Length == 0 || steps.Contains(name);
        var results = new List<Dictionary<string, object>>();
        bool failed = false;

        foreach (View view in Views)
        {
            if (!Wanted(view.Name)) continue;
            try
            {
                results.Add(await MeasureView(host, viewport, view));
            }
            catch (Exception error)
            {
                GD.PrintErr($"[GUO] zoom probe: {view.Name} failed: {error}");
                failed = true;
            }
        }

        foreach (var sweep in new[] { "sweep-std", "sweep-reversal", "sweep-ext" })
        {
            if (!Wanted(sweep)) continue;
            try
            {
                results.Add(await MeasureSweep(host, viewport, sweep));
            }
            catch (Exception error)
            {
                GD.PrintErr($"[GUO] zoom probe: {sweep} failed: {error}");
                failed = true;
            }
        }

        if (Wanted("film") && steps.Contains("film"))
        {
            await Film(host);
        }

        GUO.Utility.Profiler.Enabled = profiling;
        Write(results);
        Passed = !failed && results.Count > 0;
    }

    private static void Pin(bool night)
    {
        var profile = ProfileManager.CurrentProfile;
        var world = Client.Game.UO.World;
        int level = night ? _nightLevel : 0;
        profile.LightLevel = (byte)level;
        world.Light.Overall = (byte)level;
        world.Light.Personal = 0;
    }

    private static void FillWindow()
    {
        var gump = UIManager.GetGump<GUO.Game.UI.Gumps.WorldViewportGump>();
        if (gump == null) return;
        Vector2I size = DisplayServer.WindowGetSize();
        gump.ResizeGameWindow(new GUO.Compat.Point(size.X, size.Y));
        gump.SetGameWindowPosition(new GUO.Compat.Point(-5, -5));
    }

    private static void CloseGumps()
    {
        // Server welcome and paperdoll gumps would cover the pointer and add their own draw cost.
        foreach (var gump in UIManager.Gumps.ToArray())
        {
            if (gump is GUO.Game.UI.Gumps.WorldViewportGump || gump.IsDisposed) continue;
            gump.Dispose();
        }
    }

    private static void EnsureRange()
    {
        var scene = Client.Game.GetScene<GameScene>();
        typeof(GameScene).GetMethod("EnsureOverviewZoomRange", Any)?.Invoke(scene, null);
    }

    private static List<RealtimeLightField.Source> Crowd(int count)
    {
        var world = Client.Game.UO.World;
        var player = world.Player;
        var list = new List<RealtimeLightField.Source>(count);
        var colors = new[]
        {
            new Color(1f, 0.62f, 0.25f), new Color(1f, 0.82f, 0.5f), new Color(0.55f, 0.7f, 1f),
            new Color(1f, 0.45f, 0.2f), new Color(0.9f, 0.95f, 0.85f),
        };
        int columns = (int)Math.Ceiling(Math.Sqrt(count));
        for (int i = 0; i < count; i++)
        {
            int x = player.X + (i % columns - columns / 2) * 4;
            int y = player.Y + (i / columns - columns / 2) * 4;
            list.Add(new RealtimeLightField.Source(x, y, player.Z, 5, colors[i % colors.Length], 0f, 0f, LightCurve.C, 2.2f));
        }

        return list;
    }

    private sealed class Meter
    {
        public readonly List<double> Frames = new();
        public readonly List<double> Zooms = new();
        public readonly double[] StageMs = new double[(int)PerfStages.Stage.Count];
        public readonly double[] WorstStageMs = new double[(int)PerfStages.Stage.Count];
        public readonly List<double[]> Stages = new();
        private readonly double[] _stage = new double[(int)PerfStages.Stage.Count];
        private readonly int[] _drawn = new int[(int)PerfStages.Stage.Count];
        private long _last, _allocated, _allocatedStart;
        private int _gc0, _gc1, _gc2;
        private TimeSpan _paused;
        private long _grid, _reach, _loop, _lightIn, _shadowIn, _shGrid, _shPhysical, _shWindows, _shStatics, _shMobiles, _builds, _computed, _deferred, _uploads, _drawn0, _fallback0;
        public double Prepare, World, RenderFrame, Update, Ui, Cpu, Gpu, Process, DrawCalls, Lights, Chunks, Offers, Sources;
        public long PeakWorkingSet;

        public void Start()
        {
            PerfStages.Enabled = true;
            PerfStages.Take(_stage, _drawn);
            _last = Stopwatch.GetTimestamp();
            _allocatedStart = _allocated = GC.GetTotalAllocatedBytes(false);
            _gc0 = GC.CollectionCount(0);
            _gc1 = GC.CollectionCount(1);
            _gc2 = GC.CollectionCount(2);
            _paused = GC.GetTotalPauseDuration();
            _grid = SpeedLightFrame.GridTicks;
            _reach = SpeedLightFrame.ReachTicks;
            _loop = SpeedLightFrame.ReachLoopTicks;
            _lightIn = SpeedLightFrame.LightInputTicks;
            _shadowIn = SpeedLightFrame.ShadowInputTicks;
            _shGrid = SpeedLightFrame.ShadowGridTicks;
            _shPhysical = SpeedLightFrame.ShadowPhysicalTicks;
            _shWindows = SpeedLightFrame.ShadowWindowTicks;
            _shStatics = SpeedLightFrame.ShadowStaticTicks;
            _shMobiles = SpeedLightFrame.ShadowMobileTicks;
            _builds = GameScene.SpeedGridBuilds;
            _computed = RealtimeLightField.ReachComputedTotal;
            _deferred = RealtimeLightField.ReachDeferredTotal;
            _uploads = Renderer.DepthWorld.OrderedWorldDevice.SpeedReachUploads;
            _drawn0 = Renderer.DepthWorld.OrderedWorldCapture.FramesDrawn;
            _fallback0 = Renderer.DepthWorld.OrderedWorldCapture.FramesFallback;
        }

        public void Sample(Rid viewport, float zoom)
        {
            long now = Stopwatch.GetTimestamp();
            Frames.Add((now - _last) * 1000.0 / Stopwatch.Frequency);
            _last = now;
            Zooms.Add(zoom);
            PerfStages.Take(_stage, _drawn);
            Stages.Add((double[])_stage.Clone());
            for (int s = 0; s < _stage.Length; s++)
            {
                StageMs[s] += _stage[s];
                WorstStageMs[s] = Math.Max(WorstStageMs[s], _stage[s]);
            }

            var profiler = GUO.Utility.Profiler.GetContext(GUO.Utility.Profiler.ProfilerContext.RENDER_FRAME_WORLD_PREPARE);
            Prepare += profiler.LastTime;
            World += GUO.Utility.Profiler.GetContext(GUO.Utility.Profiler.ProfilerContext.RENDER_FRAME_WORLD).LastTime;
            RenderFrame += GUO.Utility.Profiler.GetContext(GUO.Utility.Profiler.ProfilerContext.RENDER_FRAME).LastTime;
            Update += GUO.Utility.Profiler.GetContext(GUO.Utility.Profiler.ProfilerContext.UPDATE_WORLD).LastTime;
            Ui += GUO.Utility.Profiler.GetContext(GUO.Utility.Profiler.ProfilerContext.RENDER_FRAME_UI).LastTime;
            Cpu += RenderingServer.ViewportGetMeasuredRenderTimeCpu(viewport);
            Gpu += RenderingServer.ViewportGetMeasuredRenderTimeGpu(viewport);
            Process += Performance.GetMonitor(Performance.Monitor.TimeProcess) * 1000.0;
            DrawCalls += Performance.GetMonitor(Performance.Monitor.RenderTotalDrawCallsInFrame);
            var scene = Client.Game.GetScene<GameScene>();
            Lights += scene?.SpeedLightOfferCount ?? 0;
            Offers += typeof(GameScene).GetField("_lightCount", Any)?.GetValue(scene) is int n ? n : 0;
            Sources += typeof(GameScene).GetProperty("SpeedSourceOffers", Any)?.GetValue(scene) is int m ? m : 0;
            Chunks += (typeof(GameScene).GetField("_visibleChunks", Any)?.GetValue(scene) as System.Collections.ICollection)?.Count ?? 0;
            using var current = System.Diagnostics.Process.GetCurrentProcess();
            if ((Frames.Count & 15) == 0) PeakWorkingSet = Math.Max(PeakWorkingSet, current.WorkingSet64);
        }

        private static double Percentile(double[] sorted, double q) =>
            sorted.Length == 0 ? 0 : sorted[Math.Min(sorted.Length - 1, Math.Max(0, (int)Math.Ceiling(q * sorted.Length) - 1))];

        public Dictionary<string, object> Result(string name)
        {
            double ToMs(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;
            int n = Math.Max(1, Frames.Count);
            double[] sorted = Frames.OrderBy(v => v).ToArray();
            var stages = new Dictionary<string, object>();
            var worst = new Dictionary<string, object>();
            for (int s = 0; s < StageMs.Length; s++)
            {
                if (StageMs[s] <= 0) continue;
                stages[((PerfStages.Stage)s).ToString()] = Math.Round(StageMs[s] / n, 3);
                worst[((PerfStages.Stage)s).ToString()] = Math.Round(WorstStageMs[s], 3);
            }

            return new Dictionary<string, object>
            {
                ["name"] = name,
                ["frames"] = Frames.Count,
                ["mean_ms"] = Math.Round(Frames.Count == 0 ? 0 : Frames.Average(), 3),
                ["fps"] = Math.Round(Frames.Count == 0 ? 0 : 1000.0 / Frames.Average(), 1),
                ["p50_ms"] = Math.Round(Percentile(sorted, 0.50), 3),
                ["p95_ms"] = Math.Round(Percentile(sorted, 0.95), 3),
                ["p99_ms"] = Math.Round(Percentile(sorted, 0.99), 3),
                ["max_ms"] = Math.Round(sorted.Length == 0 ? 0 : sorted[^1], 3),
                ["over_16ms"] = Frames.Count(v => v > 16.7),
                ["over_33ms"] = Frames.Count(v => v > 33.4),
                ["over_50ms"] = Frames.Count(v => v > 50),
                ["over_100ms"] = Frames.Count(v => v > 100),
                ["alloc_kb_per_frame"] = Math.Round((GC.GetTotalAllocatedBytes(false) - _allocatedStart) / 1024.0 / n, 1),
                ["gc0"] = GC.CollectionCount(0) - _gc0,
                ["gc1"] = GC.CollectionCount(1) - _gc1,
                ["gc2"] = GC.CollectionCount(2) - _gc2,
                ["gc_pause_ms"] = Math.Round((GC.GetTotalPauseDuration() - _paused).TotalMilliseconds, 2),
                ["prepare_ms"] = Math.Round(Prepare / n, 3),
                ["world_draw_ms"] = Math.Round(World / n, 3),
                ["render_frame_ms"] = Math.Round(RenderFrame / n, 3),
                ["update_world_ms"] = Math.Round(Update / n, 3),
                ["ui_ms"] = Math.Round(Ui / n, 3),
                ["viewport_cpu_ms"] = Math.Round(Cpu / n, 3),
                ["viewport_gpu_ms"] = Math.Round(Gpu / n, 3),
                ["process_ms"] = Math.Round(Process / n, 3),
                ["draw_calls"] = Math.Round(DrawCalls / n, 1),
                ["speed_lights"] = Math.Round(Lights / n, 1),
                ["light_offers"] = Math.Round(Offers / n, 1),
                ["speed_sources"] = Math.Round(Sources / n, 1),
                ["visible_chunks"] = Math.Round(Chunks / n, 1),
                ["speed_grid_ms"] = Math.Round(ToMs(SpeedLightFrame.GridTicks - _grid) / n, 3),
                ["speed_reach_ms"] = Math.Round(ToMs(SpeedLightFrame.ReachTicks - _reach) / n, 3),
                ["speed_reach_loop_ms"] = Math.Round(ToMs(SpeedLightFrame.ReachLoopTicks - _loop) / n, 3),
                ["speed_light_inputs_ms"] = Math.Round(ToMs(SpeedLightFrame.LightInputTicks - _lightIn) / n, 3),
                ["speed_shadow_inputs_ms"] = Math.Round(ToMs(SpeedLightFrame.ShadowInputTicks - _shadowIn) / n, 3),
                ["shadow_grid_ms"] = Math.Round(ToMs(SpeedLightFrame.ShadowGridTicks - _shGrid) / n, 3),
                ["shadow_physical_ms"] = Math.Round(ToMs(SpeedLightFrame.ShadowPhysicalTicks - _shPhysical) / n, 3),
                ["shadow_window_ms"] = Math.Round(ToMs(SpeedLightFrame.ShadowWindowTicks - _shWindows) / n, 3),
                ["shadow_static_ms"] = Math.Round(ToMs(SpeedLightFrame.ShadowStaticTicks - _shStatics) / n, 3),
                ["shadow_mobile_ms"] = Math.Round(ToMs(SpeedLightFrame.ShadowMobileTicks - _shMobiles) / n, 3),
                ["speed_grid_builds"] = GameScene.SpeedGridBuilds - _builds,
                ["reach_computed"] = RealtimeLightField.ReachComputedTotal - _computed,
                ["reach_deferred"] = RealtimeLightField.ReachDeferredTotal - _deferred,
                ["reach_uploads"] = Renderer.DepthWorld.OrderedWorldDevice.SpeedReachUploads - _uploads,
                ["dw_frames_drawn"] = Renderer.DepthWorld.OrderedWorldCapture.FramesDrawn - _drawn0,
                ["dw_frames_fallback"] = Renderer.DepthWorld.OrderedWorldCapture.FramesFallback - _fallback0,
                ["peak_working_set_mb"] = Math.Round(PeakWorkingSet / 1048576.0, 0),
                ["video_mem_mb"] = Math.Round(Performance.GetMonitor(Performance.Monitor.RenderVideoMemUsed) / 1048576.0, 0),
                ["stage_mean_ms"] = stages,
                ["stage_worst_ms"] = worst,
                ["raw_ms"] = Frames.Select(v => Math.Round(v, 3)).ToArray(),
            };
        }

        public void Stop() => PerfStages.Enabled = false;
    }

    private static async Task Frame(Node host) => await host.ToSignal(host.GetTree(), SceneTree.SignalName.ProcessFrame);

    private static void SetZoom(View view)
    {
        var camera = Client.Game.Scene.Camera;
        EnsureRange();
        camera.Zoom = view.Fit ? camera.ZoomMax : view.Zoom;
    }

    private static async Task<Dictionary<string, object>> MeasureView(Node host, Rid viewport, View view)
    {
        var camera = Client.Game.Scene.Camera;
        var world = Client.Game.UO.World;
        // Every view starts from the same place at zoom 1, so what is loaded does not depend on the run order.
        camera.Zoom = 1f;
        await InputProbe.Say(host, Env("GUO_ZOOM_PROBE_PLACE", "[go 1434 1699 0"));
        await InputProbe.Wait(host, 120);
        CloseGumps();
        Pin(view.Night);
        ShotDump.ShowcaseLights.Clear();
        await InputProbe.Wait(host, 60);

        var cold = new Meter();
        SetZoom(view);
        if (view.Crowd > 0) ShotDump.ShowcaseLights.AddRange(Crowd(view.Crowd));
        cold.Start();
        for (int i = 0; i < 90; i++)
        {
            await Frame(host);
            Pin(view.Night);
            cold.Sample(viewport, camera.Zoom);
        }

        var coldResult = cold.Result(view.Name + "-cold");
        cold.Stop();
        for (int i = 0; i < 240; i++)
        {
            await Frame(host);
            Pin(view.Night);
        }

        var warm = new Meter();
        int heading = 0, x = -1, y = -1;
        ulong moved = Godot.Time.GetTicksMsec();
        var headings = new[]
        {
            Game.Data.Direction.West, Game.Data.Direction.Left, Game.Data.Direction.Up,
            Game.Data.Direction.South, Game.Data.Direction.North, Game.Data.Direction.East,
        };
        ulong until = Godot.Time.GetTicksMsec() + 10000;
        warm.Start();
        for (int i = 0; view.Walk ? Godot.Time.GetTicksMsec() < until : i < _warmFrames; i++)
        {
            if (view.Walk && world.Player != null)
            {
                ulong now = Godot.Time.GetTicksMsec();
                if (x != world.Player.X || y != world.Player.Y) moved = now;
                else if (now - moved > 1000) { heading = (heading + 1) % headings.Length; moved = now; }
                x = world.Player.X;
                y = world.Player.Y;
                world.Player.Walk(headings[heading], true);
            }

            await Frame(host);
            Pin(view.Night);
            warm.Sample(viewport, camera.Zoom);
        }

        var result = warm.Result(view.Name);
        warm.Stop();
        result["cold"] = coldResult;
        result["zoom"] = Math.Round(camera.Zoom, 2);
        result["player"] = $"{world.Player?.X},{world.Player?.Y},{world.Player?.Z}";
        result["window"] = $"{DisplayServer.WindowGetSize().X}x{DisplayServer.WindowGetSize().Y}";
        result["game_view"] = $"{camera.Bounds.Width}x{camera.Bounds.Height}";
        result["crowd"] = view.Crowd;
        if (_shots) await Shot(host, view.Name);
        ShotDump.ShowcaseLights.Clear();
        camera.Zoom = 1f;
        GD.Print($"[GUO] zoom probe: {view.Name}: p50 {result["p50_ms"]} p95 {result["p95_ms"]} p99 {result["p99_ms"]} ms, "
                 + $"{result["fps"]} fps; cold max {coldResult["max_ms"]} ms; lights {result["speed_lights"]}");
        return result;
    }

    private static async Task Shot(Node host, string name)
    {
        await host.ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        host.GetViewport().GetTexture().GetImage().SavePng(Path.Combine(_out, $"{_label}_{name}.png"));
    }

    private static Vector2 Centre()
    {
        Vector2I size = DisplayServer.WindowGetSize();
        return new Vector2(size.X * 0.5f, size.Y * 0.5f);
    }

    private static void Ctrl(bool down) =>
        Godot.Input.ParseInputEvent(new InputEventKey { Keycode = Key.Ctrl, PhysicalKeycode = Key.Ctrl, Pressed = down, CtrlPressed = down });

    private static void Wheel(bool up)
    {
        var at = Centre();
        var button = up ? MouseButton.WheelUp : MouseButton.WheelDown;
        Godot.Input.ParseInputEvent(new InputEventMouseButton { ButtonIndex = button, Position = at, Pressed = true, CtrlPressed = true });
        Godot.Input.ParseInputEvent(new InputEventMouseButton { ButtonIndex = button, Position = at, Pressed = false, CtrlPressed = true });
    }

    /// <summary>The wheel script of a sweep: (notch is up, milliseconds until the next one).</summary>
    private static List<(bool Up, int Ms)> Script(string name)
    {
        var script = new List<(bool, int)>();
        void Notches(bool up, int count, int ms) { for (int i = 0; i < count; i++) script.Add((up, ms)); }
        switch (name)
        {
            case "sweep-std": // 1.0 out to 2.5, back to 0.5, then to 1.0
                Notches(false, 15, 50);
                Notches(true, 20, 50);
                Notches(false, 5, 50);
                break;
            case "sweep-reversal": // around 2.0, changing direction every few notches
                for (int i = 0; i < 10; i++)
                {
                    Notches(false, 4, 30);
                    Notches(true, 4, 30);
                }
                break;
            case "sweep-ext": // 1.0 out to the whole facet and back
                Notches(false, 60, 50);
                Notches(true, 60, 50);
                break;
        }

        return script;
    }

    private static async Task<Dictionary<string, object>> MeasureSweep(Node host, Rid viewport, string name)
    {
        var camera = Client.Game.Scene.Camera;
        camera.Zoom = 1f;
        await InputProbe.Say(host, Env("GUO_ZOOM_PROBE_PLACE", "[go 1434 1699 0"));
        await InputProbe.Wait(host, 120);
        CloseGumps();
        Pin(true);
        ShotDump.ShowcaseLights.Clear();
        await InputProbe.Wait(host, 120);

        float start = name == "sweep-reversal" ? 2f : 1f;
        EnsureRange();
        camera.Zoom = start;
        await InputProbe.Wait(host, 120);
        Godot.Input.ParseInputEvent(new InputEventMouseMotion { Position = Centre() });
        Ctrl(true);
        await InputProbe.Wait(host, 4);

        var script = Script(name);
        var meter = new Meter();
        meter.Start();
        ulong next = Godot.Time.GetTicksMsec();
        int sent = 0, tail = 90;
        float minZoom = camera.Zoom, maxZoom = camera.Zoom;
        while (tail > 0)
        {
            if (sent < script.Count && Godot.Time.GetTicksMsec() >= next)
            {
                Wheel(script[sent].Up);
                next = Godot.Time.GetTicksMsec() + (ulong)script[sent].Ms;
                sent++;
            }

            await Frame(host);
            Pin(true);
            meter.Sample(viewport, camera.Zoom);
            minZoom = Math.Min(minZoom, camera.Zoom);
            maxZoom = Math.Max(maxZoom, camera.Zoom);
            if (sent >= script.Count) tail--;
        }

        Ctrl(false);
        var result = meter.Result(name);
        meter.Stop();
        result["notches"] = sent;
        result["min_zoom"] = Math.Round(minZoom, 2);
        result["max_zoom"] = Math.Round(maxZoom, 2);
        result["end_zoom"] = Math.Round(camera.Zoom, 2);
        result["zoom_per_frame"] = meter.Zooms.Select(v => Math.Round(v, 3)).ToArray();
        var hitches = new List<object>();
        for (int i = 0; i < meter.Frames.Count; i++)
        {
            if (meter.Frames[i] <= 33.4) continue;
            var stages = new Dictionary<string, object>();
            for (int s = 0; s < meter.Stages[i].Length; s++)
                if (meter.Stages[i][s] > 1.0) stages[((PerfStages.Stage)s).ToString()] = Math.Round(meter.Stages[i][s], 1);
            hitches.Add(new Dictionary<string, object>
            {
                ["frame"] = i, ["ms"] = Math.Round(meter.Frames[i], 1), ["zoom"] = Math.Round(meter.Zooms[i], 2), ["stages"] = stages,
            });
        }

        result["hitches"] = hitches;
        camera.Zoom = 1f;
        GD.Print($"[GUO] zoom probe: {name}: {result["notches"]} notches, p95 {result["p95_ms"]} p99 {result["p99_ms"]} max {result["max_ms"]} ms, "
                 + $"{result["over_33ms"]} frames over 33 ms; zoom {result["min_zoom"]}..{result["max_zoom"]}");
        return result;
    }

    /// <summary>The standard sweep once more, slow enough to film: a frame every other notch step, downscaled.</summary>
    private static async Task Film(Node host)
    {
        var camera = Client.Game.Scene.Camera;
        camera.Zoom = 1f;
        await InputProbe.Say(host, Env("GUO_ZOOM_PROBE_PLACE", "[go 1434 1699 0"));
        await InputProbe.Wait(host, 120);
        CloseGumps();
        Pin(true);
        await InputProbe.Wait(host, 120);
        string dir = Path.Combine(_out, $"{_label}_film");
        Directory.CreateDirectory(dir);
        var zooms = new List<float>();
        float z = 1f;
        while (z < 2.5f - 0.001f) { zooms.Add(z); z += 0.1f; }
        while (z > 0.5f + 0.001f) { zooms.Add(z); z -= 0.1f; }
        while (z < 5f - 0.001f) { zooms.Add(z); z = z < 1f ? z + 0.1f : z * 1.15f; }
        zooms.Add(5f);
        for (int i = zooms.Count - 2; i >= 0; i--) zooms.Add(zooms[i]);
        int index = 0;
        foreach (float zoom in zooms)
        {
            EnsureRange();
            camera.Zoom = zoom;
            for (int hold = 0; hold < 3; hold++)
            {
                await Frame(host);
                Pin(true);
            }

            await host.ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            var image = host.GetViewport().GetTexture().GetImage();
            image.Resize(1280, 1280 * image.GetHeight() / image.GetWidth(), Image.Interpolation.Bilinear);
            image.SaveJpg(Path.Combine(dir, $"{index++:0000}.jpg"), 0.9f);
        }

        camera.Zoom = 1f;
    }

    private static void Write(List<Dictionary<string, object>> results)
    {
        var header = new Dictionary<string, object>
        {
            ["label"] = _label,
            ["taken_utc"] = DateTime.UtcNow.ToString("o"),
            ["renderer"] = RenderingServer.GetCurrentRenderingMethod(),
            ["gpu"] = RenderingServer.GetVideoAdapterName(),
            ["window"] = $"{DisplayServer.WindowGetSize().X}x{DisplayServer.WindowGetSize().Y}",
            ["window_mode"] = DisplayServer.WindowGetMode().ToString(),
            ["debug_build"] = OS.IsDebugBuild(),
            ["night_level"] = _nightLevel,
            ["warm_frames"] = _warmFrames,
            ["results"] = results,
        };
        File.WriteAllText(Path.Combine(_out, $"zoomprobe_{_label}.json"),
            JsonSerializer.Serialize(header, new JsonSerializerOptions { WriteIndented = false }));

        var md = new StringBuilder();
        md.AppendLine($"# Zoom probe replay: {_label}");
        md.AppendLine();
        md.AppendLine($"{header["gpu"]}, {header["renderer"]}, window {header["window"]} {header["window_mode"]}, "
                      + $"debug build {header["debug_build"]}, night level {_nightLevel}, vsync off, no frame cap, {_warmFrames} warm frames.");
        md.AppendLine();
        md.AppendLine("| View | zoom | frames | mean ms | p50 | p95 | p99 | max | FPS | >16.7 | >33 | >100 | alloc KB/f | prepare ms | grid ms | reach ms | GPU ms | draw calls | lights | chunks | peak WS MB | video MB |");
        md.AppendLine("|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|");
        foreach (var r in results)
        {
            foreach (var row in new[] { r.GetValueOrDefault("cold") as Dictionary<string, object>, r })
            {
                if (row == null) continue;
                md.AppendLine($"| {row["name"]} | {row.GetValueOrDefault("zoom", "")} | {row["frames"]} | {row["mean_ms"]} | {row["p50_ms"]} | {row["p95_ms"]} | "
                              + $"{row["p99_ms"]} | {row["max_ms"]} | {row["fps"]} | {row["over_16ms"]} | {row["over_33ms"]} | {row["over_100ms"]} | "
                              + $"{row["alloc_kb_per_frame"]} | {row["prepare_ms"]} | {row["speed_grid_ms"]} | {row["speed_reach_ms"]} | {row["viewport_gpu_ms"]} | "
                              + $"{row["draw_calls"]} | {row["speed_lights"]} | {row["visible_chunks"]} | {row["peak_working_set_mb"]} | {row["video_mem_mb"]} |");
            }
        }

        File.WriteAllText(Path.Combine(_out, $"zoomprobe_{_label}.md"), md.ToString());
    }
}
