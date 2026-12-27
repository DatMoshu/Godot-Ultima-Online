using GUO.MapGen.Data;
using GUO.MapGen.IR;
using GUO.MapGen.Noise;
using GUO.MapGen.Pipeline;

namespace GUO.MapGen.Passes.Network;

public sealed class RoadParams
{
    /// <summary>Tiles beside the road whose height is blended toward it.</summary>
    public int Shoulder { get; set; } = 3;
    /// <summary>Half-window of the moving average over the road's height along its length.</summary>
    public int Smoothing { get; set; } = 6;
    /// <summary>Largest height step from one road tile to the next.</summary>
    public int MaxStep { get; set; } = 2;
}

// Lays every road of the world: its surface, a smooth height along its length, shoulders that blend into the
// land, and the edge tiles on the ground beside it. Water cells under a road are left alone; the bridges are
// built afterwards (tools/mapgen/worldgen/bridges), so the height runs level from bank to bank.
public sealed class RoadPass : IGenerationPass
{
    private const int MaxWidth = 5;

    public string Name => "Roads";
    public IrFields Reads => IrFields.Roads | IrFields.Height | IrFields.LandId | IrFields.Biome;
    public IrFields Writes => IrFields.LandId | IrFields.Height | IrFields.Biome;
    public object CreateDefaultParams() => new RoadParams();

    public void Run(GenContext ctx, object parameters)
    {
        var p = (RoadParams)parameters;
        var ir = ctx.IR;
        var z = ir.Height_Z!; var l = ir.LandId!; var b = ir.Biome!;
        var roadZ = new Dictionary<int, int>();
        var kind = new Dictionary<int, RoadKind>();
        foreach (var road in ir.Roads)
        {
            var path = Cells(road.Path);
            if (path.Count == 0) continue;
            var heights = Profile(ir, path, p.Smoothing, Math.Max(1, p.MaxStep));
            int width = Math.Clamp(road.Width, 1, MaxWidth), lo = -(width - 1) / 2;
            for (int k = 0; k < path.Count; k++)
            for (int y = path[k].Y + lo; y < path[k].Y + lo + width; y++)
            for (int x = path[k].X + lo; x < path[k].X + lo + width; x++)
            {
                if ((uint)x >= ir.Width || (uint)y >= ir.Height) continue;
                int i = ir.Index(x, y);
                if (ir.IsWater(i)) continue;
                roadZ.TryAdd(i, heights[k]);   // the first road through a crossing sets its height
                if (road.Kind == RoadKind.Paved || !kind.ContainsKey(i)) kind[i] = road.Kind;
            }
        }
        foreach (var (i, k) in kind)
        {
            l[i] = LatticePick.Pick(k == RoadKind.Paved ? ir.Tiles.Ground.Paved : ir.Tiles.Ground.Dirt, i % ir.Width, i / ir.Width, ir.Seed);
            b[i] = (byte)BiomeId.Road;
            z[i] = (sbyte)Math.Clamp(roadZ[i], sbyte.MinValue, sbyte.MaxValue);
        }
        Shoulders(ir, roadZ, p.Shoulder);
        Absorb(ir, kind);
        int edges = Edges(ir, kind, RoadKind.Dirt, "dirt") + Edges(ir, kind, RoadKind.Paved, "paved");
        ctx.Report.TilesTouched = kind.Count + edges;
        ctx.Report.Notes.Add($"roads={ir.Roads.Count}, paved cells={kind.Values.Count(k => k == RoadKind.Paved)}, dirt cells={kind.Values.Count(k => k == RoadKind.Dirt)}, edge tiles={edges}");
    }

    /// <summary>Every cell along the supplied points, in order; the points themselves are kept.</summary>
    internal static List<(ushort X, ushort Y)> Cells(IReadOnlyList<(ushort X, ushort Y)> points)
    {
        var cells = new List<(ushort X, ushort Y)>();
        if (points.Count > 0) cells.Add(points[0]);
        for (int k = 1; k < points.Count; k++)
        {
            var (a, c) = (points[k - 1], points[k]);
            int dx = c.X - a.X, dy = c.Y - a.Y, steps = Math.Max(Math.Abs(dx), Math.Abs(dy));
            for (int s = 1; s <= steps; s++)
            {
                var at = ((ushort)Math.Round(a.X + dx * (double)s / steps), (ushort)Math.Round(a.Y + dy * (double)s / steps));
                if (cells[^1] != at) cells.Add(at);
            }
        }
        return cells;
    }

    /// <summary>The road's height per cell: water runs level from bank to bank, then a moving average, then no step over <paramref name="maxStep"/>.</summary>
    internal static int[] Profile(GenIR ir, IReadOnlyList<(ushort X, ushort Y)> path, int window, int maxStep)
    {
        int n = path.Count;
        var raw = path.Select(c => (int)ir.Height_Z![ir.Index(c.X, c.Y)]).ToArray();
        bool Wet(int k) => ir.IsWater(ir.Index(path[k].X, path[k].Y));
        for (int k = 0; k < n; k++)
        {
            if (!Wet(k)) continue;
            int start = k;
            while (k + 1 < n && Wet(k + 1)) k++;
            int left = start > 0 ? raw[start - 1] : k + 1 < n ? raw[k + 1] : ir.SeaLevelZ, right = k + 1 < n ? raw[k + 1] : left;
            for (int j = start; j <= k; j++) raw[j] = (int)Math.Round(left + (right - left) * (double)(j - start + 1) / (k - start + 2));
        }
        var sums = new long[n + 1];
        for (int k = 0; k < n; k++) sums[k + 1] = sums[k] + raw[k];
        var z = new int[n];
        for (int k = 0; k < n; k++)
        {
            int lo = Math.Max(0, k - window), hi = Math.Min(n - 1, k + window);
            z[k] = (int)Math.Round((double)(sums[hi + 1] - sums[lo]) / (hi - lo + 1));
        }
        for (int k = 1; k < n; k++) z[k] = Math.Clamp(z[k], z[k - 1] - maxStep, z[k - 1] + maxStep);
        for (int k = n - 2; k >= 0; k--) z[k] = Math.Clamp(z[k], z[k + 1] - maxStep, z[k + 1] + maxStep);
        return z;
    }

    private static void Shoulders(GenIR ir, Dictionary<int, int> roadZ, int reach)
    {
        var z = ir.Height_Z!;
        var nearest = new Dictionary<int, (int Dist, int Z)>();
        foreach (var (i, rz) in roadZ)
            for (int dy = -reach; dy <= reach; dy++)
            for (int dx = -reach; dx <= reach; dx++)
            {
                int x = i % ir.Width + dx, y = i / ir.Width + dy;
                if ((uint)x >= ir.Width || (uint)y >= ir.Height) continue;
                int j = ir.Index(x, y), d = Math.Max(Math.Abs(dx), Math.Abs(dy));
                if (roadZ.ContainsKey(j) || ir.IsWater(j)) continue;
                if (!nearest.TryGetValue(j, out var cur) || d < cur.Dist || d == cur.Dist && rz < cur.Z) nearest[j] = (d, rz);
            }
        foreach (var (j, (d, rz)) in nearest)
        {
            int to = (int)Math.Round(z[j] + (rz - z[j]) * (1.0 - (double)d / (reach + 1)));
            if ((BiomeId)ir.Biome![j] is BiomeId.Mountain or BiomeId.HighMountain) to = Math.Max(to, z[j] - (z[j] - rz) / 2);   // cut only halfway into rock
            z[j] = (sbyte)Math.Clamp(to, sbyte.MinValue, sbyte.MaxValue);
        }
    }

    // A cell squeezed between two roads, which no edge shape can draw, becomes part of the road.
    private static void Absorb(GenIR ir, Dictionary<int, RoadKind> road)
    {
        for (int round = 0; round < 3; round++)
        {
            var masks = Masks(ir, road, null);
            var squeezed = masks.Where(m => Material((BiomeId)ir.Biome![m.Key]) is { } ground && ir.Tiles.Edges.Lookup(ground, "dirt") is { } table && table[m.Value] is not { Length: > 0 })
                .Select(m => m.Key).ToList();
            if (squeezed.Count == 0) return;
            foreach (int j in squeezed)
            {
                road[j] = RoadKind.Dirt;
                ir.Biome![j] = (byte)BiomeId.Road;
                ir.LandId![j] = LatticePick.Pick(ir.Tiles.Ground.Dirt, j % ir.Width, j / ir.Width, ir.Seed);
            }
        }
    }

    // The ground beside the road owns the edge. Ground without an edge toward this surface uses the dirt edge, else keeps its tile.
    private static int Edges(GenIR ir, Dictionary<int, RoadKind> road, RoadKind kind, string surface)
    {
        int painted = 0;
        foreach (var (j, mask) in Masks(ir, road, kind))
        {
            if (Material((BiomeId)ir.Biome![j]) is not { } ground) continue;
            uint hash = FieldOps.Hash(j % ir.Width, j / ir.Width, ir.Seed ^ 0x40ADUL);
            ushort id = ir.Tiles.Edges.Pick(ground, surface, mask, hash);
            if (id == 0) id = ir.Tiles.Edges.Pick(ground, "dirt", mask, hash);
            if (id == 0) continue;
            ir.LandId![j] = id;
            painted++;
        }
        return painted;
    }

    // For each land cell beside a road (of one kind, or any): which of its neighbours are road.
    private static Dictionary<int, byte> Masks(GenIR ir, Dictionary<int, RoadKind> road, RoadKind? kind)
    {
        var masks = new Dictionary<int, byte>();
        foreach (var (i, k) in road)
        {
            if (kind is { } only && k != only) continue;
            foreach (var (dx, dy, _) in EdgeShapes.Around)
            {
                int x = i % ir.Width + dx, y = i / ir.Width + dy;
                if ((uint)x >= ir.Width || (uint)y >= ir.Height) continue;
                int j = ir.Index(x, y);
                if (road.ContainsKey(j) || ir.IsWater(j)) continue;
                foreach (var (ox, oy, bit) in EdgeShapes.Around)
                    if (ox == -dx && oy == -dy) masks[j] = (byte)(masks.GetValueOrDefault(j) | bit);
            }
        }
        return masks;
    }

    private static string? Material(BiomeId b) => b switch
    {
        BiomeId.Grassland or BiomeId.Savanna => "grassland",
        BiomeId.Forest or BiomeId.DenseForest => "forest",
        BiomeId.Jungle => "jungle",
        BiomeId.Snow or BiomeId.Tundra => "snow",
        BiomeId.Beach or BiomeId.Desert => "beach",
        _ => null,
    };
}
