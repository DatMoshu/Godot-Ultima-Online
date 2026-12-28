#if TOOLS
namespace GUO.Editor;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Godot;
using GUO.Renderer;

/// <summary>result.json, schema guo-map-editor-bench/1. tools/map_editor_bench adds what only it knows.</summary>
public partial class EditorMapBench
{
    private void WriteResult()
    {
        _notes.Add("frame: SceneTree process_frame to RenderingServer frame_post_draw (swap done); work is that span, interval is between two post_draws");
        _notes.Add("process is the part before frame_pre_draw (scripts, including the view's draw), render the rest (engine draw, swap and any wait)");
        _notes.Add("gpu sums Godot's measured GPU time of the editor's root viewport, the view's viewport and the game's render targets; it lags a few frames");
        _notes.Add("the camera moves in whole cells, as a drag or key press does; t is from the route start after 1 s at its first cell");
        _notes.Add("statics are not animated: the World tab never runs GameScene.Update, which animates them");
        _notes.Add("latency: a key press or a one-cell middle drag, alternating, sent from a thread into Godot's input queue; the pointer is held at the map centre for picking");
        _notes.Add(_cpuPerMs <= 0 ? "cpu is null: the main thread's processor time cannot be read here"
            : OperatingSystem.IsWindows() ? $"cpu is the main thread's cycles over the base clock, {_baseMHz} MHz; drawing is on the main thread"
            : "cpu is the main thread's processor time, clock_gettime(CLOCK_THREAD_CPUTIME_ID); drawing is on the main thread");
        _notes.Add("jumps and edits: cpu is the main thread's time from the request to the end of the completing frame, less the benchmark's own counting after each frame; first_cpu to the end of a jump's first frame, settled_cpu the middle one of its last frames");
        if (_paceFights > 0) _notes.Add($"the editor changed the pace settings {_paceFights} time(s); they were put back");
        if (_routes.Any(r => r.Overflow)) _notes.Add("a route had more frames than its arrays hold: its last frames are missing");
        double counted = _routes.Sum(r => r.CountMsTotal), frames = _routes.Sum(r => r.Count);
        if (frames > 0) _notes.Add($"counting land and statics cost {counted / frames:0.000} ms a frame, after the frame's end");

        string path = Path.Combine(_out, "result.json");
        using var stream = File.Create(path);
        using var w = new Utf8JsonWriter(stream);
        w.WriteStartObject();
        w.WriteString("schema", "guo-map-editor-bench/1");
        w.WriteString("program", "guo");
        w.WriteString("arm", _arm);
        w.WriteString("build", $"Debug configuration, JIT optimised: {(_view.TryGetValue("assembly_optimized", out object o) ? o : "unknown")}");
        w.WriteString("started_utc", DateTime.UtcNow.AddSeconds(-_clock.Elapsed.TotalSeconds).ToString("o"));
        w.WriteString("pace", _pace);
        w.WriteString("vsync", _vsyncUsed);
        w.WriteNumber("frame_limit", _maxFpsUsed);
        w.WriteNumber("zoom", _zoom);
        w.WriteNumber("seed", _seed);
        WriteMap(w, "machine", _machine);
        WriteMap(w, "view", _view);
        WriteMap(w, "pace_settings", _paceSettings);

        w.WriteStartArray("routes");
        foreach (BenchRoute r in _routes) WriteRoute(w, r);
        w.WriteEndArray();

        w.WriteStartArray("jumps");
        foreach (BenchJump j in _jumps)
        {
            w.WriteStartObject();
            w.WriteStartArray("to");
            w.WriteNumberValue(j.X);
            w.WriteNumberValue(j.Y);
            w.WriteEndArray();
            w.WriteNumber("pass", j.Pass);
            w.WriteNumber("first_frame", Math.Round(j.FirstFrameMs, 3));
            w.WriteNumber("complete", Math.Round(j.CompleteMs, 3));
            WriteCpu(w, j.CpuMs);
            WriteCpu(w, j.FirstCpuMs, "first_cpu");
            WriteCpu(w, j.SettledCpuMs, "settled_cpu");
            w.WriteNumber("land", j.Land);
            w.WriteNumber("statics", j.Statics);
            w.WriteEndObject();
        }

        w.WriteEndArray();

        w.WriteStartArray("edits");
        foreach (BenchEdit e in _edits)
        {
            w.WriteStartObject();
            w.WriteString("name", e.Name);
            w.WriteString("op", e.Op);
            w.WriteNumber("ms", Math.Round(e.Ms, 3));
            WriteCpu(w, e.CpuMs);
            w.WriteBoolean("changed", e.Changed);
            if (!e.Changed && e.Op == "do") w.WriteBoolean("noop", true);
            w.WriteNumber("land_before", e.LandBefore);
            w.WriteNumber("land_after", e.LandAfter);
            w.WriteNumber("statics_before", e.StaticsBefore);
            w.WriteNumber("statics_after", e.StaticsAfter);
            w.WriteEndObject();
        }

        w.WriteEndArray();

        w.WriteStartArray("latency_check");
        foreach (Dictionary<string, object> c in _latencyCheck)
        {
            JsonSerializer.Serialize(w, c);
        }

        w.WriteEndArray();

        w.WriteStartArray("notes");
        foreach (string n in _notes) w.WriteStringValue(n);
        w.WriteEndArray();
        w.WriteBoolean("complete", _complete);
        w.WriteEndObject();
    }

    private static void WriteMap(Utf8JsonWriter w, string name, Dictionary<string, object> map)
    {
        w.WritePropertyName(name);
        JsonSerializer.Serialize(w, map);
    }

    private void WriteRoute(Utf8JsonWriter w, BenchRoute r)
    {
        w.WriteStartObject();
        w.WriteString("name", r.Name);
        w.WriteBoolean("warm", r.Warm);
        WriteDoubles(w, "t", r.T, r.Count);
        WriteDoubles(w, "work", r.Work, r.Count);
        WriteDoubles(w, "interval", r.Interval, r.Count);
        WriteDoubles(w, "process", r.Process, r.Count);
        WriteDoubles(w, "render", r.Render, r.Count);
        WriteDoubles(w, "gpu", r.Gpu, r.Count);
        // Main-thread processor time per frame, over the same span as work (the contract).
        w.WriteStartArray("cpu");
        for (int i = 0; i < r.Count; i++)
        {
            if (_cpuPerMs > 0) w.WriteNumberValue(Math.Round(r.Cpu[i] / _cpuPerMs, 3));
            else w.WriteNullValue();
        }

        w.WriteEndArray();
        w.WriteNumber("main_cpu_ms", Math.Round(r.MainCpuMs, 1));
        w.WriteNumber("process_cpu_ms", Math.Round(r.ProcessCpuMs, 1));
        WriteInts(w, "land", r.Land, r.Count);
        WriteInts(w, "statics", r.Statics, r.Count);
        WriteInts(w, "x", r.X, r.Count);
        WriteInts(w, "y", r.Y, r.Count);
        w.WriteStartArray("latency");
        foreach (double l in r.Latency) w.WriteNumberValue(Math.Round(l, 3));
        w.WriteEndArray();
        w.WriteStartArray("latency_kind");
        foreach (string k in r.LatencyKind) w.WriteStringValue(k);
        w.WriteEndArray();
        w.WriteNumber("latency_missed", r.LatencyMissed);
        w.WriteStartArray("gc");
        foreach (int g in r.Gc) w.WriteNumberValue(g);
        w.WriteEndArray();
        w.WriteStartArray("ws_mb");
        foreach (double mb in r.WorkingSetMb) w.WriteNumberValue(Math.Round(mb, 1));
        w.WriteEndArray();
        if (r.Stages != null)
        {
            w.WriteStartObject("stages");
            for (int s = 0; s < r.Stages.Length; s++) WriteDoubles(w, ((PerfStages.Stage)s).ToString(), r.Stages[s], r.Count);
            WriteDoubles(w, "view_process", r.View, r.Count);
            WriteDoubles(w, "alloc_kb", r.AllocKb, r.Count);
            w.WriteEndObject();
        }

        w.WriteEndObject();
    }

    private static void WriteCpu(Utf8JsonWriter w, double ms, string name = "cpu")
    {
        if (double.IsFinite(ms)) w.WriteNumber(name, Math.Round(ms, 3));
        else w.WriteNull(name);
    }

    private static void WriteDoubles(Utf8JsonWriter w, string name, double[] values, int count)
    {
        w.WriteStartArray(name);
        for (int i = 0; i < count; i++) w.WriteNumberValue(Math.Round(values[i], 3));
        w.WriteEndArray();
    }

    private static void WriteInts(Utf8JsonWriter w, string name, int[] values, int count)
    {
        w.WriteStartArray(name);
        for (int i = 0; i < count; i++) w.WriteNumberValue(values[i]);
        w.WriteEndArray();
    }
}
#endif
