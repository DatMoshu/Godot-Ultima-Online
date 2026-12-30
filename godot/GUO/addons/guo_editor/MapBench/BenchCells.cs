#if TOOLS
namespace GUO.Editor;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

/// <summary>
/// Which cells each jump and edit has in view, as tools/map_editor_bench/judge/cells.py works them out from the map files
/// alone (rule 10a). The driver never decides membership from what is loaded.
/// </summary>
internal sealed class BenchCells
{
    /// <summary>NoDrawLand: how many of the cells hold void land (ids 0 to 2), by the map file.</summary>
    internal sealed record Set((int X, int Y)[] Cells, string Sha256, int X, int Y,
        Dictionary<(int, int), int> Void, int[] StaticCounts)
    {
        public int NoDrawLand => Void.Count;
        public HashSet<(int X, int Y)> Members { get; } = Cells.ToHashSet();
    }

    public List<Set> Jumps { get; } = new();
    public Dictionary<(string Name, string Op), Set> Edits { get; } = new();

    public static BenchCells Load(string path, BenchCourse course, double zoom)
    {
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
        JsonElement root = doc.RootElement;
        if (root.GetProperty("schema").GetString() != "guo-map-editor-cells/1") throw new InvalidDataException("unknown cells schema");
        if (Math.Abs(root.GetProperty("zoom").GetDouble() - zoom) > 1e-9) throw new InvalidDataException("the cells are for another zoom");
        var all = new BenchCells();
        foreach (JsonElement jump in root.GetProperty("jumps").EnumerateArray()) all.Jumps.Add(Read(jump));
        foreach (JsonElement edit in root.GetProperty("edits").EnumerateArray())
            all.Edits.Add((edit.GetProperty("name").GetString(), edit.GetProperty("op").GetString()), Read(edit));
        if (all.Jumps.Count != course.Jumps.Count || course.Edits.Any(e => new[] { "do", "undo", "redo" }.Any(op => !all.Edits.ContainsKey((e.Name, op)))))
            throw new InvalidDataException("the cells are for another course");
        return all;
    }

    private static Set Read(JsonElement e)
    {
        var cells = e.GetProperty("cells").EnumerateArray().Select(c => (X: c[0].GetInt32(), Y: c[1].GetInt32())).ToArray();
        string sha = Sha256(cells);
        if (cells.Length == 0 || sha != e.GetProperty("cells_sha256").GetString()) throw new InvalidDataException("a cell list does not match its checksum");
        var target = e.GetProperty("target");
        var exceptions = e.GetProperty("void_cells").EnumerateArray()
            .ToDictionary(c => (c[0].GetInt32(), c[1].GetInt32()), c => c[2].GetInt32());
        var counts = e.GetProperty("static_counts").EnumerateArray().Select(v => v.GetInt32()).ToArray();
        if (counts.Length != cells.Length) throw new InvalidDataException("missing static counts");
        var set = new Set(cells, sha, target[0].GetInt32(), target[1].GetInt32(), exceptions, counts);
        if (set.NoDrawLand != e.GetProperty("no_draw_land").GetInt32() || set.Members.Count != cells.Length ||
            exceptions.Any(v => !set.Members.Contains(v.Key) || v.Value is < 0 or > 2))
            throw new InvalidDataException("invalid void cells");
        return set;
    }

    /// <summary>SHA-256 of the cells sorted by x, then y, written "x,y" and joined with "\n".</summary>
    public static string Sha256(IEnumerable<(int X, int Y)> cells)
    {
        string lines = string.Join("\n", cells.OrderBy(c => c.X).ThenBy(c => c.Y).Select(c => $"{c.X},{c.Y}"));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(lines))).ToLowerInvariant();
    }
}
#endif
