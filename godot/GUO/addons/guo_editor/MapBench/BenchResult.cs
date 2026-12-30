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
        _notes.Add("x, y: read back from the offset the last drawn frame was drawn with: the map point shown in the middle at height 0, the south corner of the cell's flat ground; drawn: whether the map was drawn into that frame");
        _notes.Add("latency: Down and Up in turn, sent from a thread into Godot's input queue, one at a time; the native cell step is carried for one drawn frame; a sample ends with the first presented frame drawn that far off the route that way; late: only after the route's end; missed: still pending at route end or over 2 s");
        _notes.Add("jumps and edits: visible is the first presented frame that submitted, at full strength, the land and every shown static of each cell in view, the cells worked out from the map files (cells.py); not shown: native CanBeDrawn exclusions and the file-listed void land (ids 0 to 2 verified in place) and statics whose 44 px box starts outside the view's margin; edits also: the changed cells in view hold the right ids, heights, hues and number of statics");
        _notes.Add("gpu sums Godot's measured GPU time of the editor's root viewport, the view's viewport and the game's render targets; it lags a few frames");
        _notes.Add(_cpuPerMs <= 0 ? "cpu is null: the main thread's processor time cannot be read here"
            : OperatingSystem.IsWindows() ? $"cpu is the main thread's cycles over the base clock, {_baseMHz} MHz; drawing is on the main thread"
            : "cpu is the main thread's processor time, clock_gettime(CLOCK_THREAD_CPUTIME_ID); drawing is on the main thread");
        if (_paceFights > 0) _notes.Add($"the editor changed the pace settings {_paceFights} time(s); they were put back");

        string path = Path.Combine(_out, "result.json");
        using var stream = new FileStream(path, FileMode.CreateNew);
        using var w = new Utf8JsonWriter(stream);
        w.WriteStartObject();
        w.WriteString("schema", "guo-map-editor-bench/2");
        w.WriteString("rules", "2.2");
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
            w.WriteNumber("cells", j.Cells);
            w.WriteString("cells_sha256", j.CellsSha256);
            w.WriteNumber("no_draw_land", j.NoDrawLand);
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
            WriteNumber(w, "taken", e.Done);
            w.WriteNull("durable");
            WriteNumber(w, "cpu", e.Cpu);
            w.WriteBoolean("changed", e.Changed);
            w.WriteNumber("cells", e.Cells);
            w.WriteString("cells_sha256", e.CellsSha256);
            w.WriteNumber("no_draw_land", e.NoDrawLand);
            w.WriteNumber("jit_methods", e.JitMethods);
            WriteNumber(w, "jit_ms", e.JitMs);
            w.WriteEndObject();
        }

        w.WriteEndArray();

        w.WriteStartArray("latency_check");
        foreach (Dictionary<string, object> c in _latencyCheck)
        {
            JsonSerializer.Serialize(w, c);
        }

        w.WriteEndArray();

        if (_suppression != null) WriteMap(w, "suppression", _suppression);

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
        w.WriteNumber("wall_s", Math.Round(r.Count == 0 ? 0 : Ms(r.LastPresent - r.Start) / 1000, 3));
        w.WriteNumber("start_ms", Math.Round(Ms(r.Start - r.Origin), 3));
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
        w.WriteNumber("planned", r.Planned);
        w.WriteNumber("sent", r.Sent);
        w.WriteNumber("skipped", r.Planned - r.Sent);
        w.WriteNumber("late", r.Late);
        w.WriteNumber("missed", r.Missed);
        w.WriteNumber("pending", r.Unresolved);
        WriteInts(w, "sample_ids", r.SampleIds.ToArray(), r.SampleIds.Count);
        WriteInts(w, "frames", r.SampleFrames.ToArray(), r.SampleFrames.Count);
        WriteList(w, "displacement", r.Displacement);
        WriteDoubles(w, "due", r.Due, r.Due.Length);
        WriteDoubles(w, "sent_ms", r.SentMs, r.SentMs.Length);
        w.WriteNumber("proc_cpu_s", Math.Round(r.ProcessEndS - r.ProcessStartS, 3));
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
