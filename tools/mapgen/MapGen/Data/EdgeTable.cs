using System.Text.Json.Nodes;

namespace GUO.MapGen.Data;

/// <summary>
/// Which tile draws the edge between two kinds of ground. A pair names the OWNER, whose cells beside the
/// OTHER ground are repainted, and gives the tiles for each edge shape (<see cref="EdgeShapes"/>), an optional
/// height offset, an optional ground to put between them (<c>via</c>), or <c>plain</c> when no edge is needed.
/// </summary>
public sealed class EdgeTable
{
    public sealed class Pair
    {
        public string Owner = "", Other = "";
        public Dictionary<string, List<(ushort Id, int Weight)>> Edges = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>Shape name (or "*") to the most an edge cell moves toward the other side's height.</summary>
        public Dictionary<string, int> Z = new(StringComparer.OrdinalIgnoreCase);
        public string? Via;
        public bool Plain;
        public string Key => Owner + ">" + Other;
        public int ZFor(string shape) => Z.TryGetValue(shape, out int v) ? v : Z.TryGetValue("*", out int all) ? all : 0;
    }

    public List<Pair> Pairs { get; } = new();
    public HashSet<string> Materials { get; } = new(StringComparer.OrdinalIgnoreCase);

    public static EdgeTable Parse(JsonObject doc, string where = "edges")
    {
        var t = new EdgeTable();
        foreach (var m in doc["materials"] as JsonArray ?? throw new InvalidDataException($"{where}: no materials")) t.Materials.Add((string)m!);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pn in doc["pairs"] as JsonArray ?? throw new InvalidDataException($"{where}: no pairs"))
        {
            if (pn is not JsonObject po) throw new InvalidDataException($"{where}: a pair is not an object");
            var p = new Pair
            {
                Owner = (string?)po["owner"] ?? throw new InvalidDataException($"{where}: a pair has no owner"),
                Other = (string?)po["other"] ?? throw new InvalidDataException($"{where}: a pair has no other"),
                Via = (string?)po["via"], Plain = (bool?)po["plain"] ?? false,
            };
            string at = $"{where}: {p.Key}";
            if (!seen.Add(p.Key)) throw new InvalidDataException($"{at}: listed twice");
            foreach (var m in new[] { p.Owner, p.Other, p.Via })
                if (m is not null && !t.Materials.Contains(m)) throw new InvalidDataException($"{at}: unknown material '{m}'");
            foreach (var (shape, list) in po["edges"] as JsonObject ?? new JsonObject())
            {
                if (!EdgeShapes.TryDirection(shape, out _)) throw new InvalidDataException($"{at}: unknown shape '{shape}'");
                p.Edges[shape] = (list as JsonArray ?? throw new InvalidDataException($"{at}.{shape}: not a list")).Select(e => Tile(e, $"{at}.{shape}")).ToList();
            }
            foreach (var (shape, v) in po["z"] as JsonObject ?? new JsonObject())
            {
                if (shape != "*" && !EdgeShapes.TryDirection(shape, out _)) throw new InvalidDataException($"{at}: z for unknown shape '{shape}'");
                int dz = (int?)v ?? 0;
                if (dz is < -40 or > 40) throw new InvalidDataException($"{at}: z {dz} for {shape} is out of range");
                p.Z[shape] = dz;
            }
            t.Pairs.Add(p);
            t._byKey[p.Key] = p;
        }
        return t;
    }

    private static (ushort, int) Tile(JsonNode? e, string at)
    {
        if (e is not JsonArray a) return (TileCatalogue.Id(e, at, GroundTiles.LandLimit), 1);
        int weight = a.Count == 2 ? (int?)a[1] ?? 0 : 0;
        if (weight is < 1 or > 1000) throw new InvalidDataException($"{at}: weight {weight} is out of range");
        return (TileCatalogue.Id(a[0], at, GroundTiles.LandLimit), weight);
    }

    private readonly Dictionary<string, Pair> _byKey = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ushort[]?[]?> _lookups = new(StringComparer.OrdinalIgnoreCase);

    public Pair? Find(string owner, string other) => _byKey.GetValueOrDefault(owner + ">" + other);

    /// <summary>
    /// Per pair, the tiles for each 8-neighbour mask: those of the smallest shape that covers the mask, each
    /// repeated by its weight. Null when the pair has no edge tiles.
    /// </summary>
    public ushort[]?[]? Lookup(string owner, string other)
    {
        string key = owner + ">" + other;
        lock (_lookups)
        {
            if (_lookups.TryGetValue(key, out var cached)) return cached;
            ushort[]?[]? lut = null;
            if (Find(owner, other) is { Edges.Count: > 0 } p)
            {
                lut = new ushort[]?[256];
                for (int mask = 1; mask < 256; mask++)
                {
                    int best = int.MaxValue;
                    var ids = new List<ushort>();
                    var weights = new List<int>();
                    foreach (var (shape, dir) in EdgeShapes.All)
                    {
                        if (!p.Edges.TryGetValue(shape, out var tiles) || (dir & mask) != mask) continue;
                        int size = System.Numerics.BitOperations.PopCount(dir);
                        if (size > best) continue;
                        if (size < best) { best = size; ids.Clear(); weights.Clear(); }
                        foreach (var (id, w) in tiles)
                        {
                            int at = ids.IndexOf(id);
                            if (at < 0) { ids.Add(id); weights.Add(w); }
                            else weights[at] = Math.Max(weights[at], w);
                        }
                    }
                    if (ids.Count > 0) lut[mask] = ids.SelectMany((id, k) => Enumerable.Repeat(id, weights[k])).ToArray();
                }
            }
            return _lookups[key] = lut;
        }
    }

    /// <summary>One edge tile chosen by a per-cell hash, or 0 when no shape covers the mask.</summary>
    public ushort Pick(string owner, string other, byte mask, uint hash) =>
        Lookup(owner, other)?[mask] is { Length: > 0 } c ? c[hash % (uint)c.Length] : (ushort)0;
}
