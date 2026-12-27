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
        var z = ir.Height_Z!;
        var paths = ir.Roads.Select(road => Cells(road.Path)).ToList();
        var heights = paths.Select(path => Profile(ir, path, p.Smoothing, Math.Max(1, p.MaxStep))).ToList();
        var laid = new Laid(ir);
        for (int r = 0; r < paths.Count; r++)
        {
            int width = Math.Clamp(ir.Roads[r].Width, 1, MaxWidth), lo = -(width - 1) / 2;
            for (int k = 0; k < paths[r].Count; k++)
            for (int y = paths[r][k].Y + lo; y < paths[r][k].Y + lo + width; y++)
            for (int x = paths[r][k].X + lo; x < paths[r][k].X + lo + width; x++)
            {
                if ((uint)x >= ir.Width || (uint)y >= ir.Height) continue;
                int i = ir.Index(x, y);
                if (ir.IsWater(i)) continue;
                if (!laid.Road[i]) z[i] = (sbyte)Math.Clamp(heights[r][k], sbyte.MinValue, sbyte.MaxValue);   // the first road through a crossing sets its height
                laid.Add(i, ir.Roads[r].Kind);
            }
        }
        Shoulders(ir, laid.Road, p.Shoulder);
        Absorb(ir, laid);
        int edges = Edges(ir, laid, RoadKind.Dirt, "dirt") + Edges(ir, laid, RoadKind.Paved, "paved"), paved = laid.Cells.Count(i => laid.Paved[i]);
        ctx.Report.TilesTouched = laid.Cells.Count + edges;
        ctx.Report.Notes.Add($"roads={ir.Roads.Count}, paved cells={paved}, dirt cells={laid.Cells.Count - paved}, edge tiles={edges}");
    }

    /// <summary>The cells that are road so far.</summary>
    private sealed class Laid(GenIR ir)
    {
        public readonly bool[] Road = new bool[ir.TileCount], Paved = new bool[ir.TileCount];
        public readonly List<int> Cells = new();

        /// <summary>Makes the cell road; paving wins over dirt.</summary>
        public void Add(int i, RoadKind kind)
        {
            if (!Road[i]) Cells.Add(i);
            Road[i] = true;
            Paved[i] |= kind == RoadKind.Paved;
            ir.Biome![i] = (byte)BiomeId.Road;
            ir.LandId![i] = LatticePick.Pick(Paved[i] ? ir.Tiles.Ground.Paved : ir.Tiles.Ground.Dirt, i % ir.Width, i / ir.Width, ir.Seed);
        }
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

    // Land up to `reach` tiles beside the road moves toward the height of its nearest road cell, the lowest of several.
    private static void Shoulders(GenIR ir, bool[] road, int reach)
    {
        var z = ir.Height_Z!;
        int w = ir.Width, h = ir.Height;
        var far = FieldOps.Distance(road, true, w, h, diagonal: true);
        Strips.Each(h, (y1, y2) =>
        {
            for (int j = y1 * w; j < y2 * w; j++)
            {
                int d = far[j], rz = int.MaxValue;
                if (d == 0 || d > reach || ir.IsWater(j)) continue;
                for (int y = Math.Max(0, j / w - d); y <= Math.Min(h - 1, j / w + d); y++)
                for (int x = Math.Max(0, j % w - d); x <= Math.Min(w - 1, j % w + d); x++)
                    if (road[y * w + x]) rz = Math.Min(rz, z[y * w + x]);
                int to = (int)Math.Round(z[j] + (rz - z[j]) * (1.0 - (double)d / (reach + 1)));
                if ((BiomeId)ir.Biome![j] is BiomeId.Mountain or BiomeId.HighMountain) to = Math.Max(to, z[j] - (z[j] - rz) / 2);   // cut only halfway into rock
                z[j] = (sbyte)Math.Clamp(to, sbyte.MinValue, sbyte.MaxValue);
            }
        });
    }

    // A cell squeezed between two roads, which no edge shape can draw, becomes part of the road.
    private static void Absorb(GenIR ir, Laid laid)
    {
        var dirt = EdgesToward(ir, "dirt");
        for (int round = 0; round < 3; round++)
        {
            var squeezed = Masks(ir, laid, null).Where(m => dirt[ir.Biome![m.Cell]] is { } table && table[m.Mask] is not { Length: > 0 }).ToList();
            if (squeezed.Count == 0) return;
            foreach (var (j, _) in squeezed) laid.Add(j, RoadKind.Dirt);
        }
    }

    // The ground beside the road owns the edge. Ground without an edge toward this surface uses the dirt edge, else keeps its tile.
    private static int Edges(GenIR ir, Laid laid, RoadKind kind, string surface)
    {
        ushort[]?[]?[] own = EdgesToward(ir, surface), dirt = EdgesToward(ir, "dirt");
        int painted = 0;
        foreach (var (j, mask) in Masks(ir, laid, kind))
        {
            byte ground = ir.Biome![j];
            if ((own[ground]?[mask] ?? dirt[ground]?[mask]) is not { Length: > 0 } tiles) continue;
            ir.LandId![j] = tiles[FieldOps.Hash(j % ir.Width, j / ir.Width, ir.Seed ^ 0x40ADUL) % (uint)tiles.Length];
            painted++;
        }
        return painted;
    }

    // Per ground number the edge tiles toward this surface, by mask.
    private static ushort[]?[]?[] EdgesToward(GenIR ir, string surface) =>
        Enumerable.Range(0, 256).Select(g => Material((BiomeId)g) is { } ground ? ir.Tiles.Edges.Lookup(ground, surface) : null).ToArray();

    // For each land cell beside a road (of one kind, or any): which of its neighbours are road.
    private static List<(int Cell, byte Mask)> Masks(GenIR ir, Laid laid, RoadKind? kind)
    {
        var masks = new byte[ir.TileCount];
        var beside = new List<int>();
        foreach (int i in laid.Cells)
        {
            if (kind is { } only && laid.Paved[i] != (only == RoadKind.Paved)) continue;
            foreach (var (j, bit) in ir.Around(i))
            {
                if (laid.Road[j] || ir.IsWater(j)) continue;
                if (masks[j] == 0) beside.Add(j);
                masks[j] |= (byte)(bit << 4 | bit >> 4);   // seen from j the road lies the other way
            }
        }
        return beside.Select(j => (j, masks[j])).ToList();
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
