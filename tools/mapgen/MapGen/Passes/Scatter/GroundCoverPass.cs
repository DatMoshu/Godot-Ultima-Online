using GUO.MapGen.Data;
using GUO.MapGen.IR;
using GUO.MapGen.Pipeline;
using GUO.MapGen.Placement;

namespace GUO.MapGen.Passes.Scatter;

public sealed class GroundCoverParams
{
    /// <summary>Multiplies every ground's chance.</summary>
    public double Density { get; set; } = 1.0;
    public int MaxSlope { get; set; } = 18;
    /// <summary>A group of several tiles needs land this level under all of them, so its pieces line up.</summary>
    public int MaxGroupZSpread { get; set; } = 3;
}

// Grass tufts, flowers, ferns, logs, reeds, small rocks: each ground type has a chance per cell and weighted
// groups (uo-tiles.json, plants.ground_cover). A group is placed whole or not at all, never on water, a road or
// a cell that already holds something. Rows run in parallel chunks with their own random stream and are merged
// in order, so one seed gives one result.
public sealed class GroundCoverPass : IGenerationPass
{
    public string Name => "Ground Cover";
    public IrFields Reads => IrFields.Biome | IrFields.Height | IrFields.Slope | IrFields.LandId;
    public IrFields Writes => IrFields.StaticOps;
    public object CreateDefaultParams() => new GroundCoverParams();

    public void Run(GenContext ctx, object parameters)
    {
        var p = (GroundCoverParams)parameters;
        var ir = ctx.IR;
        var z = ir.Height_Z!;
        var cover = new PlantTable.Cover?[256];
        foreach (var (ground, c) in ir.Tiles.Plants.GroundCover) cover[(byte)ground] = c;
        var groups = Strips.Scatter<StaticOp[]>(ir, Name, ctx.Cancellation, (y1, y2, rng, found) =>
        {
            for (int y = y1; y < y2; y++)
            for (int x = 0; x < ir.Width; x++)
            {
                int i = ir.Index(x, y);
                if (cover[ir.Biome![i]] is not { ChancePercent: > 0 } c) continue;
                if (z[i] < ir.SeaLevelZ || ir.Slope![i] > p.MaxSlope || ir.IsWater(i)) continue;
                if (rng.NextDouble() * 100 > c.ChancePercent * p.Density) continue;
                if (c.Pick(rng) is { } group && Build(ir, group, x, y, p.MaxGroupZSpread) is { } ops) found.Add(ops);
            }
        });

        var occ = ir.Occupancy;
        int blocked = 0;
        foreach (var g in groups)
        {
            if (!occ.TryPlace(g)) { blocked++; continue; }
            ctx.Report.StaticsAdded += g.Length;
        }
        ctx.Report.Notes.Add($"ground cover pieces={ctx.Report.StaticsAdded}, skipped on taken cells={blocked}");
    }

    /// <summary>A group's objects at (x, y), or null when a piece would leave the map, stand on water or not line up.</summary>
    internal static StaticOp[]? Build(GenIR ir, PlantTable.Group group, int x, int y, int maxSpread)
    {
        var z = ir.Height_Z!;
        int originZ = z[ir.Index(x, y)];
        bool wide = group.Pieces.Any(t => t.X != 0 || t.Y != 0);
        var ops = new StaticOp[group.Pieces.Length];
        for (int k = 0; k < ops.Length; k++)
        {
            var t = group.Pieces[k];
            int gx = x + t.X, gy = y + t.Y;
            if ((uint)gx >= ir.Width || (uint)gy >= ir.Height) return null;
            int i = ir.Index(gx, gy);
            if (ir.IsWater(i) || (BiomeId)ir.Biome![i] == BiomeId.Road) return null;
            if (wide && Math.Abs(z[i] - originZ) > maxSpread) return null;
            ops[k] = new StaticOp((ushort)gx, (ushort)gy, (sbyte)Math.Clamp(originZ + t.Z, sbyte.MinValue, sbyte.MaxValue), t.Id, t.Hue);
        }
        return ops;
    }
}
