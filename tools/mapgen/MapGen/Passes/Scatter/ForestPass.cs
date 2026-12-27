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

        var trees = Strips.Scatter<StaticOp[]>(ir, Name, ctx.Cancellation, (y1, y2, rng, found) =>
        {
            foreach (var (x, y) in Sample(rng, w, y1, y2, r, ctx.Cancellation))
            {
                int i = ir.Index(x, y);
                var ground = (BiomeId)ir.Biome![i];
                if (!ir.Tiles.Plants.Woods.TryGetValue(ground, out var wood)) continue;
                if (z[i] < ir.SeaLevelZ || ir.Slope![i] > p.MaxSlope || NearShore(ir, x, y, p.ShoreBuffer)) continue;
                if (rng.NextDouble() > wood.Density * p.Density) continue;
                uint grove = unchecked((uint)(x / Grove * 73856093) ^ (uint)(y / Grove * 19349663) ^ (uint)ground);
                var tree = wood.Trees[rng.NextDouble() < p.Mix ? rng.Next(wood.Trees.Length) : grove % (uint)wood.Trees.Length];
                var trunk = new StaticOp((ushort)x, (ushort)y, z[i], tree.Trunk, 0);
                found.Add(tree.Leaves == 0 ? new[] { trunk } : new[] { trunk, trunk with { Id = tree.Leaves } });
            }
        });

        int planted = 0;
        foreach (var t in trees)
            if (ir.Occupancy.TryPlace(t)) { planted++; ctx.Report.StaticsAdded += t.Length; }
        ctx.Report.Notes.Add($"trees={planted}");
    }

    private static bool NearShore(GenIR ir, int x, int y, int buffer)
    {
        for (int ny = Math.Max(0, y - buffer); ny <= Math.Min(ir.Height - 1, y + buffer); ny++)
        for (int nx = Math.Max(0, x - buffer); nx <= Math.Min(ir.Width - 1, x + buffer); nx++)
            if (ir.IsWater(ir.Index(nx, ny)) || (BiomeId)ir.Biome![ir.Index(nx, ny)] == BiomeId.Beach) return true;
        return false;
    }

    // Bridson's Poisson-disc sampling over the strip's rows y1 to y2 - 1.
    private static List<(int X, int Y)> Sample(Random rng, int w, int y1, int y2, int r, CancellationToken cancel)
    {
        var near = new bool[w * (y2 - y1)];   // cells closer than r to a sample
        var samples = new List<(int X, int Y)>();
        var active = new List<int>();
        for (int y = y1; y < y2; y += r * 4)
        for (int x = 0; x < w; x += r * 4)
            TryAdd(Math.Min(w - 1, x + rng.Next(r * 4)), Math.Min(y2 - 1, y + rng.Next(r * 4)));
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
            if (x < 0 || x >= w || y < y1 || y >= y2 || near[(y - y1) * w + x]) return false;
            for (int ny = Math.Max(y1, y - r + 1); ny <= Math.Min(y2 - 1, y + r - 1); ny++)
            for (int nx = Math.Max(0, x - r + 1); nx <= Math.Min(w - 1, x + r - 1); nx++)
                if ((nx - x) * (nx - x) + (ny - y) * (ny - y) < r * r) near[(ny - y1) * w + nx] = true;
            active.Add(samples.Count);
            samples.Add((x, y));
            return true;
        }
    }
}
