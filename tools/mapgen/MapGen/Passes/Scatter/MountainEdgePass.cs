using GUO.MapGen.IR;
using GUO.MapGen.Pipeline;

namespace GUO.MapGen.Passes.Scatter;

public sealed class MountainEdgeParams
{
    /// <summary>Chance that a rock cell at the edge of a mountain drops a boulder on the ground beside it.</summary>
    public double Density { get; set; } = 0.15;
    /// <summary>No two boulders closer than this many tiles.</summary>
    public int Spacing { get; set; } = 4;
}

// Boulders on the ground at the foot of the mountains; the rock itself stays clean.
public sealed class MountainEdgePass : IGenerationPass
{
    public string Name => "Mountain Edge";
    public IrFields Reads => IrFields.Biome | IrFields.LandId | IrFields.Height;
    public IrFields Writes => IrFields.StaticOps;
    public object CreateDefaultParams() => new MountainEdgeParams();

    public void Run(GenContext ctx, object parameters)
    {
        var p = (MountainEdgeParams)parameters;
        var ir = ctx.IR;
        var boulders = ir.Tiles.Rock.Boulders;
        var placed = new bool[ir.TileCount];
        int count = 0;
        var feet = Strips.Collect<int>(ir.Height, (y1, y2, found) =>
        {
            for (int i = y1 * ir.Width; i < y2 * ir.Width; i++)
                if (Rock(ir, i) && Ground(ir, i) is { } at) found.Add(at);
        });
        foreach (int i in feet)
        {
            int x = i % ir.Width, y = i / ir.Width;
            if (ctx.Rng.NextDouble() > p.Density || Near(x, y)) continue;
            if (!ir.Occupancy.TryPlace(new StaticOp((ushort)x, (ushort)y, ir.Height_Z![i], boulders[ctx.Rng.Next(boulders.Length)], 0))) continue;
            placed[i] = true;
            count++;
        }
        ctx.Report.StaticsAdded = count;
        ctx.Report.Notes.Add($"boulders={count}");

        bool Near(int cx, int cy)
        {
            for (int y = Math.Max(0, cy - p.Spacing); y <= Math.Min(ir.Height - 1, cy + p.Spacing); y++)
            for (int x = Math.Max(0, cx - p.Spacing); x <= Math.Min(ir.Width - 1, cx + p.Spacing); x++)
                if (placed[ir.Index(x, y)]) return true;
            return false;
        }
    }

    private static bool Rock(GenIR ir, int i) => (BiomeId)ir.Biome![i] is BiomeId.Mountain or BiomeId.HighMountain;

    // The first dry neighbour that is neither rock nor road.
    private static int? Ground(GenIR ir, int i)
    {
        foreach (var (j, _) in ir.Around(i))
            if (!Rock(ir, j) && !ir.IsWater(j) && (BiomeId)ir.Biome![j] != BiomeId.Road) return j;
        return null;
    }
}
