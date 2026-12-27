using GUO.MapGen.Data;
using GUO.MapGen.IR;
using GUO.MapGen.Pipeline;

namespace GUO.MapGen.Passes.Scatter;

public sealed class ForestParams
{
    /// <summary>Smallest distance between two trunks, in tiles.</summary>
    public int MinDistance { get; set; } = 2;
    /// <summary>Multiplies every wood's density.</summary>
    public double Density { get; set; } = 1.0;
    public int MaxSlope { get; set; } = 18;
    /// <summary>No tree within this many tiles of water or sand.</summary>
    public int ShoreBuffer { get; set; } = 1;
    /// <summary>0 = groves of one kind, 1 = every tree picked on its own.</summary>
    public double Mix { get; set; } = 0.5;
}

// Trees at least MinDistance apart (Poisson-disc sampling), kept with the wood's density for the ground they
// stand on. Trunk and leaves are separate objects on one cell. Which trees grow where: uo-tiles.json, plants.woods.
public sealed class ForestPass : IGenerationPass
{
    private const int Tries = 12, Grove = 32;

    public string Name => "Forest";
    public IrFields Reads => IrFields.Biome | IrFields.Height | IrFields.Slope | IrFields.LandId;
    public IrFields Writes => IrFields.StaticOps;
    public object CreateDefaultParams() => new ForestParams();

    public void Run(GenContext ctx, object parameters)
    {
        var p = (ForestParams)parameters;
        var ir = ctx.IR;
        var z = ir.Height_Z!;
        int w = ir.Width, r = Math.Max(2, p.MinDistance);
        var shore = NearShore(ir, p.ShoreBuffer);

        var trees = Chunks.Run<StaticOp[]>(ir, Name, ctx.Cancellation, (y1, y2, rng, add) =>
        {
            foreach (var (x, y) in Sample(rng, w, y1, y2, r, ctx.Cancellation))
            {
                int i = ir.Index(x, y);
                var ground = (BiomeId)ir.Biome![i];
                if (!ir.Tiles.Plants.Woods.TryGetValue(ground, out var wood)) continue;
                if (z[i] < ir.SeaLevelZ || shore[i] || ir.IsWater(i) || ir.Slope![i] > p.MaxSlope) continue;
                if (rng.NextDouble() > wood.Density * p.Density) continue;
                uint grove = unchecked((uint)(x / Grove * 73856093) ^ (uint)(y / Grove * 19349663) ^ (uint)ground);
                var tree = wood.Trees[rng.NextDouble() < p.Mix ? rng.Next(wood.Trees.Length) : grove % (uint)wood.Trees.Length];
                var trunk = new StaticOp((ushort)x, (ushort)y, z[i], tree.Trunk, 0);
                add(tree.Leaves == 0 ? new[] { trunk } : new[] { trunk, trunk with { Id = tree.Leaves } });
            }
        });

        int planted = 0;
        foreach (var t in trees)
            if (ir.Occupancy.TryPlace(t)) { planted++; ctx.Report.StaticsAdded += t.Length; }
        ctx.Report.Notes.Add($"trees={planted}");
    }

    private static bool[] NearShore(GenIR ir, int buffer)
    {
        var near = new bool[ir.TileCount];
        for (int y = 0; y < ir.Height; y++)
        for (int x = 0; x < ir.Width; x++)
        {
            int i = ir.Index(x, y);
            if (!ir.IsWater(i) && (BiomeId)ir.Biome![i] != BiomeId.Beach) continue;
            for (int ny = Math.Max(0, y - buffer); ny <= Math.Min(ir.Height - 1, y + buffer); ny++)
            for (int nx = Math.Max(0, x - buffer); nx <= Math.Min(ir.Width - 1, x + buffer); nx++)
                near[ir.Index(nx, ny)] = true;
        }
        return near;
    }

    // Bridson's Poisson-disc sampling over the chunk's rows.
    private static List<(int X, int Y)> Sample(Random rng, int w, int y1, int y2, int r, CancellationToken cancel)
    {
        double cell = r / Math.Sqrt(2);
        int cw = (int)Math.Ceiling(w / cell) + 1, ch = (int)Math.Ceiling((y2 - y1 + 1) / cell) + 1;
        var grid = new int[cw * ch];
        var samples = new List<(int X, int Y)>();
        var active = new List<int>();
        for (int y = y1; y <= y2; y += r * 4)
        for (int x = 0; x < w; x += r * 4)
            TryAdd(Math.Min(w - 1, x + rng.Next(r * 4)), Math.Min(y2, y + rng.Next(r * 4)));
        while (active.Count > 0)
        {
            cancel.ThrowIfCancellationRequested();
            int k = rng.Next(active.Count);
            var (px, py) = samples[active[k]];
            bool found = false;
            for (int t = 0; t < Tries && !found; t++)
            {
                double angle = rng.NextDouble() * Math.PI * 2, dist = r * (1 + rng.NextDouble());
                found = TryAdd((int)Math.Round(px + Math.Cos(angle) * dist), (int)Math.Round(py + Math.Sin(angle) * dist));
            }
            if (found) continue;
            active[k] = active[^1];
            active.RemoveAt(active.Count - 1);
        }
        return samples;

        bool TryAdd(int x, int y)
        {
            if (x < 0 || x >= w || y < y1 || y > y2) return false;
            int cx = (int)(x / cell), cy = (int)((y - y1) / cell);
            for (int gy = Math.Max(0, cy - 2); gy <= Math.Min(ch - 1, cy + 2); gy++)
            for (int gx = Math.Max(0, cx - 2); gx <= Math.Min(cw - 1, cx + 2); gx++)
            {
                int at = grid[gy * cw + gx];
                if (at == 0) continue;
                int dx = samples[at - 1].X - x, dy = samples[at - 1].Y - y;
                if (dx * dx + dy * dy < r * r) return false;
            }
            samples.Add((x, y));
            grid[cy * cw + cx] = samples.Count;
            active.Add(samples.Count - 1);
            return true;
        }
    }
}
