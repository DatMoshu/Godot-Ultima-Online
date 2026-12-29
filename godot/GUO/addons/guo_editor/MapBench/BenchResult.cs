#if TOOLS
namespace GUO.Editor;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Godot;
using GUO.Renderer;

/// <summary>result.json, schema guo-map-editor-bench/2. tools/map_editor_bench adds what only it knows.</summary>
public partial class EditorMapBench
{
    private void WriteResult()
    {
        _notes.Add("frame: ends in C#'s end-of-frame callback of a presented frame; interval is between two ends, cpu the main thread's time between two ends less the instrument's own (observer), cpu_inside from process_frame to the end");
        _notes.Add("x, y: the camera position the driver set before the frame drew; drawn: whether the map was drawn into that frame");
        _notes.Add("latency: Down and Up in turn, one cell each, sent from a thread into Godot's input queue, one at a time; a sample ends with the first presented frame whose map was drawn with that key's step; late: only after the route's end; missed: not within 2 s");
        _notes.Add("jumps: visible is the first presented frame in which every cell of the view (ground point at its own height inside the view) is loaded and drawn without fading; edits: the changed cells inside the view hold the right ids, heights, hues and number of statics");
        _notes.Add("gpu sums Godot's measured GPU time of the editor's root viewport, the view's viewport and the game's render targets; it lags a few frames");
        _notes.Add(_cpuPerMs <= 0 ? "cpu is null: the main thread's processor time cannot be read here"
            : OperatingSystem.IsWindows() ? $"cpu is the main thread's cycles over the base clock, {_baseMHz} MHz; drawing is on the main thread"
            : "cpu is the main thread's processor time, clock_gettime(CLOCK_THREAD_CPUTIME_ID); drawing is on the main thread");
        if (_paceFights > 0) _notes.Add($"the editor changed the pace settings {_paceFights} time(s); they were put back");

        string path = Path.Combine(_out, "result.json");
        using var stream = File.Create(path);
        using var w = new Utf8JsonWriter(stream);
        w.WriteStartObject();
        w.WriteString("schema", "guo-map-editor-bench/2");
        w.WriteString("program", "guo");
        w.WriteString("arm", _arm);
        w.WriteString("build", $"Debug configuration, JIT optimised: {(_view.TryGetValue("assembly_optimized", out object o) ? o : "unknown")}");
        w.WriteString("started_utc", DateTime.UtcNow.AddSeconds(-_clock.Elapsed.TotalSeconds).ToString("o"));
        w.WriteString("pace", _pace);
        w.WriteBoolean("draws_every_frame", _newer != null && (!_newer.SkipsDrawing || (_pace == "open" && _newer.CanDrawEveryFrame)));
        w.WriteString("vsync", _vsyncUsed);
        w.WriteNumber("frame_limit", _maxFpsUsed);
        w.WriteNumber("zoom", _zoom);
        w.WriteNumber("seed", _seed);
        w.WriteNumber("processes", 1);
        w.WriteBoolean("animated", _animated);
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
            WriteNumber(w, "first", j.First);
            WriteNumber(w, "visible", j.Visible);
            WriteNumber(w, "complete", j.Complete);
            WriteNumber(w, "cpu", j.Cpu);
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
            WriteNumber(w, "visible", e.Visible);
            WriteNumber(w, "done", e.Done);
            WriteNumber(w, "saved", e.Saved);
            WriteNumber(w, "cpu", e.Cpu);
            w.WriteBoolean("changed", e.Changed);
            w.WriteEndObject();
        }

        w.WriteEndArray();

        w.WriteStartArray("latency_check");
        foreach (Dictionary<string, object> c in _latencyCheck)
        {
            JsonSerializer.Serialize(w, c);
        }

        w.WriteEndArray();

        w.WriteStartArray("problems");
        foreach (string n in _problems) w.WriteStringValue(n);
        w.WriteEndArray();
        w.WriteStartArray("notes");
        foreach (string n in _notes) w.WriteStringValue(n);
        w.WriteEndArray();
        w.WriteBoolean("complete", _complete && _problems.Count == 0);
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
        w.WriteNumber("pass", r.Pass);
        w.WriteNumber("wall_s", Math.Round(r.Count == 0 ? 0 : Ms(r.LastPresent - r.Origin) / 1000, 3));
        WriteDoubles(w, "t", r.T, r.Count);
        WriteDoubles(w, "x", r.X, r.Count);
        WriteDoubles(w, "y", r.Y, r.Count);
        w.WriteStartArray("drawn");
        for (int i = 0; i < r.Count; i++) w.WriteBooleanValue(r.Drawn[i]);
        w.WriteEndArray();
        WriteCpu(w, "cpu", r.Cpu, r.Count);
        WriteCpu(w, "cpu_inside", r.CpuInside, r.Count);
        WriteCpu(w, "observer", r.Observer, r.Count);
        WriteDoubles(w, "interval", r.Interval, r.Count);
        WriteDoubles(w, "work", r.Work, r.Count);
        WriteDoubles(w, "process", r.Process, r.Count);
        WriteDoubles(w, "render", r.Render, r.Count);
        WriteDoubles(w, "gpu", r.Gpu, r.Count);
        WriteInts(w, "land", r.Land, r.Count);
        WriteInts(w, "statics", r.Statics, r.Count);
        WriteList(w, "latency", r.Latency);
        WriteList(w, "latency_drag", r.LatencyDrag);
        w.WriteNumber("latency_sent", r.Sent);
        w.WriteNumber("late", r.Late);
        w.WriteNumber("missed", r.Missed);
        w.WriteNumber("proc_cpu_s", Math.Round(r.ProcessCpuS, 3));
        w.WriteNull("server_cpu_s");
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

    private void WriteCpu(Utf8JsonWriter w, string name, long[] units, int count)
    {
        w.WriteStartArray(name);
        for (int i = 0; i < count; i++)
        {
            if (_cpuPerMs > 0) w.WriteNumberValue(Math.Round(units[i] / _cpuPerMs, 3));
            else w.WriteNullValue();
        }

        w.WriteEndArray();
    }

    private static void WriteNumber(Utf8JsonWriter w, string name, double value)
    {
        if (double.IsFinite(value)) w.WriteNumber(name, Math.Round(value, 3));
        else w.WriteNull(name);
    }

    private static void WriteList(Utf8JsonWriter w, string name, List<double> values)
    {
        w.WriteStartArray(name);
        foreach (double v in values) w.WriteNumberValue(Math.Round(v, 3));
        w.WriteEndArray();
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
