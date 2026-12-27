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
        for (int y = 0; y < ir.Height; y++)
        for (int x = 0; x < ir.Width; x++)
        {
            if (!Rock(ir, x, y) || Ground(ir, x, y) is not { } at || ctx.Rng.NextDouble() > p.Density) continue;
            if (Near(at.X, at.Y)) continue;
            int i = ir.Index(at.X, at.Y);
            if (!ir.Occupancy.TryPlace(new StaticOp((ushort)at.X, (ushort)at.Y, ir.Height_Z![i], boulders[ctx.Rng.Next(boulders.Length)], 0))) continue;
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

    private static bool Rock(GenIR ir, int x, int y) => (BiomeId)ir.Biome![ir.Index(x, y)] is BiomeId.Mountain or BiomeId.HighMountain;

    // The first dry neighbour that is neither rock nor road.
    private static (int X, int Y)? Ground(GenIR ir, int x, int y)
    {
        foreach (var (dx, dy, _) in Data.EdgeShapes.Around)
        {
            int nx = x + dx, ny = y + dy;
            if ((uint)nx >= ir.Width || (uint)ny >= ir.Height || Rock(ir, nx, ny)) continue;
            int i = ir.Index(nx, ny);
            if (!ir.IsWater(i) && (BiomeId)ir.Biome![i] != BiomeId.Road) return (nx, ny);
        }
        return null;
    }
}
