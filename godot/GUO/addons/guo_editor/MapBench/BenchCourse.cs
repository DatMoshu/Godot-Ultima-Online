#if TOOLS
namespace GUO.Editor;

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

/// <summary>
/// The shared course (schema guo-map-editor-course/1): routes, jumps and edits that both editors walk. Every number
/// comes from the file.
/// </summary>
internal sealed class BenchCourse
{
    internal sealed record Route(string Name, int FromX, int FromY, int ToX, int ToY, double CellsPerSecond, double Seconds)
    {
        /// <summary>Where the camera is t seconds into the route, between cells too: speed counts along the longer axis.</summary>
        public (double X, double Y) At(double t)
        {
            int dx = ToX - FromX, dy = ToY - FromY;
            int length = Math.Max(Math.Abs(dx), Math.Abs(dy));
            double s = length == 0 || Seconds <= 0 ? 0 : Math.Min(1.0, Math.Max(0, t) * CellsPerSecond / length);
            return (FromX + dx * s, FromY + dy * s);
        }
    }

    internal sealed record Edit(string Name, string Op, int Id, int Hue, int Delta, List<(int X, int Y)> Cells);

    public string Schema { get; private set; }
    public int Facet { get; private set; }
    /// <summary>The map area in pixels.</summary>
    public int ViewWidth { get; private set; }
    public int ViewHeight { get; private set; }
    public List<double> Zooms { get; } = new();
    public List<Route> Routes { get; } = new();
    public List<Edit> Edits { get; } = new();
    public List<(int X, int Y)> Jumps { get; } = new();
    public double JumpHoldSeconds { get; private set; }
    public int JumpPasses { get; private set; }
    public int LatencySamples { get; private set; }
    /// <summary>Where moving statics are in plain sight, for the proof that they move; a course without one uses its first route.</summary>
    public (int X, int Y)? AnimationProof { get; private set; }
    /// <summary>In unzoomed pixels from the middle of that view: what must differ between the two pictures, and what must not.</summary>
    public (int X, int Y, int W, int H) MovingRect { get; private set; }
    public (int X, int Y, int W, int H) StillRect { get; private set; }

    public static BenchCourse Load(string path)
    {
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
        JsonElement root = doc.RootElement;
        var c = new BenchCourse
        {
            Schema = root.GetProperty("schema").GetString(),
            Facet = root.GetProperty("facet").GetInt32(),
            LatencySamples = root.GetProperty("latency_samples_per_route").GetInt32(),
        };
        if (c.Schema != "guo-map-editor-course/1") throw new InvalidDataException($"unknown course schema {c.Schema}");
        JsonElement view = root.GetProperty("view");
        c.ViewWidth = view.GetProperty("width").GetInt32();
        c.ViewHeight = view.GetProperty("height").GetInt32();
        foreach (JsonElement z in root.GetProperty("zooms").EnumerateArray()) c.Zooms.Add(z.GetDouble());

        foreach (JsonElement r in root.GetProperty("routes").EnumerateArray())
        {
            int[] from = Pair(r.GetProperty("from")), to = Pair(r.GetProperty("to"));
            double speed = r.GetProperty("cells_per_second").GetDouble();
            int length = Math.Max(Math.Abs(to[0] - from[0]), Math.Abs(to[1] - from[1]));
            double seconds = r.TryGetProperty("seconds", out JsonElement s) ? s.GetDouble() : length / speed;
            c.Routes.Add(new Route(r.GetProperty("name").GetString(), from[0], from[1], to[0], to[1], speed, seconds));
        }

        if (root.TryGetProperty("animation_proof", out JsonElement proof))
        {
            int[] p = Pair(proof);
            c.AnimationProof = (p[0], p[1]);
        }

        if (root.TryGetProperty("animation_rects", out JsonElement rects))
        {
            (int, int, int, int) Rect(string name)
            {
                JsonElement r = rects.GetProperty(name);
                return (r[0].GetInt32(), r[1].GetInt32(), r[2].GetInt32(), r[3].GetInt32());
            }

            (c.MovingRect, c.StillRect) = (Rect("moving"), Rect("still"));
        }

        JsonElement jumps = root.GetProperty("jumps");
        c.JumpHoldSeconds = jumps.GetProperty("hold_seconds").GetDouble();
        c.JumpPasses = jumps.GetProperty("passes").GetInt32();
        foreach (JsonElement cell in jumps.GetProperty("cells").EnumerateArray())
        {
            int[] p = Pair(cell);
            c.Jumps.Add((p[0], p[1]));
        }

        foreach (JsonElement e in root.GetProperty("edits").EnumerateArray())
        {
            string op = e.GetProperty("op").GetString();
            var cells = new List<(int, int)>();
            if (e.TryGetProperty("cells", out JsonElement list))
            {
                foreach (JsonElement cell in list.EnumerateArray())
                {
                    int[] p = Pair(cell);
                    cells.Add((p[0], p[1]));
                }
            }
            else if (e.TryGetProperty("line", out JsonElement line))
            {
                int[] a = Pair(line.GetProperty("from")), b = Pair(line.GetProperty("to"));
                int n = Math.Max(Math.Abs(b[0] - a[0]), Math.Abs(b[1] - a[1]));
                for (int i = 0; i <= n; i++)
                {
                    cells.Add((a[0] + (int)Math.Round((b[0] - a[0]) * (double)i / Math.Max(1, n)),
                               a[1] + (int)Math.Round((b[1] - a[1]) * (double)i / Math.Max(1, n))));
                }
            }
            else
            {
                JsonElement rect = e.GetProperty("rect");
                int x = rect[0].GetInt32(), y = rect[1].GetInt32(), w = rect[2].GetInt32(), h = rect[3].GetInt32();
                for (int i = 0; i < w; i++)
                {
                    for (int j = 0; j < h; j++) cells.Add((x + i, y + j));
                }
            }

            if (op == "add_static" && e.GetProperty("z").ToString() != "land")
                throw new InvalidDataException("only z \"land\" (the cell's stored land height) is understood");
            int Int(string name) => e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;
            c.Edits.Add(new Edit(e.GetProperty("name").GetString(), op, Int("id"), Int("hue"), Int("delta"), cells));
        }

        return c;
    }

    private static int[] Pair(JsonElement e) => new[] { e[0].GetInt32(), e[1].GetInt32() };
}
#endif
