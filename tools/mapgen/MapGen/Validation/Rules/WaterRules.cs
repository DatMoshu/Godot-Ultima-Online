using GUO.MapGen.Data;
using GUO.MapGen.IR;
using GUO.MapGen.Noise;
using GUO.MapGen.Pipeline;

namespace GUO.MapGen.Validation.Rules;

/// <summary>A map that ends in the sea ends in plain sea: no land and no objects in the outermost tiles. A map whose land runs to the border is left alone.</summary>
public sealed class EdgeBandRule : IMapRule
{
    public const int Width = 8;
    private const double MaxLand = 0.25;

    public string Name => "map border";

    public void Check(GenIR ir, MapCheckParams p, PassReport report)
    {
        bool Border(int x, int y) => x < Width || y < Width || x >= ir.Width - Width || y >= ir.Height - Width;
        var cells = new List<int>();
        for (int y = 0; y < ir.Height; y++)
        for (int x = 0; x < ir.Width; x++)
        {
            if (!Border(x, y)) x = ir.Width - Width;   // over the middle of the map
            cells.Add(ir.Index(x, y));
        }
        int land = cells.Count(i => !ir.IsWater(i));
        if (land > cells.Count * MaxLand)
        {
            report.Notes.Add($"{Name}: land runs to the border ({100.0 * land / cells.Count:F0}%), left as it is");
            return;
        }
        var water = ir.Tiles.Ground.Water;
        foreach (int i in cells)
        {
            if (!ir.Tiles.Ground.IsWater[ir.LandId![i]]) ir.LandId[i] = LatticePick.Pick(water, i % ir.Width, i / ir.Width, ir.Seed);
            ir.Height_Z![i] = (sbyte)ir.OceanZ;
            if ((BiomeId)ir.Biome![i] is not (BiomeId.DeepWater or BiomeId.ShallowWater)) ir.Biome[i] = (byte)BiomeId.DeepWater;
        }
        int dropped = ir.RemoveObjects(op => Border(op.X, op.Y));
        report.Notes.Add($"{Name}: {land} land cells turned to sea, {dropped} objects removed");
    }
}

/// <summary>Banks beside rivers and lakes rise by at most BankStep per tile. Only lowers land.</summary>
public sealed class RiverBankRule : IMapRule
{
    public string Name => "river banks";

    public void Check(GenIR ir, MapCheckParams p, PassReport report)
    {
        int step = Math.Max(1, p.BankStep), cap = (sbyte.MaxValue - ir.OceanZ) / step + 2, lowered = 0;
        var river = new bool[ir.TileCount];
        Strips.Each(ir.Height, (y1, y2) => { for (int i = y1 * ir.Width; i < y2 * ir.Width; i++) river[i] = (BiomeId)ir.Biome![i] == BiomeId.River; });
        var dist = FieldOps.Distance(river, true, ir.Width, ir.Height, diagonal: false);
        Strips.Each(ir.Height, (y1, y2) =>
        {
            int here = 0;
            for (int i = y1 * ir.Width; i < y2 * ir.Width; i++)
            {
                if (dist[i] == 0 || dist[i] >= cap || ir.IsWater(i)) continue;
                int most = ir.OceanZ + step * dist[i];
                if (ir.Height_Z![i] <= most) continue;
                ir.Height_Z[i] = (sbyte)most;
                here++;
            }
            Interlocked.Add(ref lowered, here);
        });
        if (lowered > 0) report.Notes.Add($"{Name}: {lowered} cells lowered");
    }
}

/// <summary>Plain water tiles of one body lie at one height: the sea at the sea plane, a lake at its own most common height.</summary>
public sealed class FlatWaterRule : IMapRule
{
    public string Name => "flat water";

    public void Check(GenIR ir, MapCheckParams p, PassReport report)
    {
        var z = ir.Height_Z!;
        int levelled = 0;
        foreach (var body in Bodies.Find(ir.Width, ir.Height, i => ir.Tiles.Ground.IsWater[ir.LandId![i]]))
        {
            var cells = body.SelectMany(r => Enumerable.Range(r.From, r.To - r.From));
            bool sea = cells.Any(c => (BiomeId)ir.Biome![c] is BiomeId.DeepWater or BiomeId.ShallowWater);
            sbyte level = sea ? (sbyte)ir.OceanZ : cells.GroupBy(c => z[c]).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).First().Key;
            foreach (var run in body)
            {
                var row = z.AsSpan(run.From, run.To - run.From);
                levelled += row.Length - row.Count(level);
                row.Fill(level);
            }
        }
        if (levelled > 0) report.Notes.Add($"{Name}: {levelled} cells levelled");
    }
}

/// <summary>The water surface and foam lie on the water plane, and go where the cell has since become dry land.</summary>
public sealed class WaterSurfaceRule : IMapRule
{
    public string Name => "water surface";

    public void Check(GenIR ir, MapCheckParams p, PassReport report)
    {
        bool[] surface = TileCatalogue.Table(ir.Tiles.Water.Surface), foam = TileCatalogue.Table(ir.Tiles.Water.Foam.Values.SelectMany(v => v));
        var z = ir.Height_Z!;
        int plane = ir.OceanZ;

        bool Dry(StaticOp op)
        {
            int i = ir.Index(op.X, op.Y);
            if (ir.IsWater(i)) return false;
            // Foam may lie at the low corner of a sloping land tile.
            if (foam[op.Id])
                for (int y = op.Y; y <= Math.Min(op.Y + 1, ir.Height - 1); y++)
                for (int x = op.X; x <= Math.Min(op.X + 1, ir.Width - 1); x++)
                    if (z[ir.Index(x, y)] <= plane) return false;
            return z[i] > plane;
        }

        int dropped = ir.RemoveObjects(op => (surface[op.Id] || foam[op.Id]) && Dry(op));
        if (dropped > 0) report.Notes.Add($"{Name}: {dropped} pieces on dry land removed");
    }
}

/// <summary>Plants and rocks never stand in water; a group with one piece in water goes whole (Static Resnap).</summary>
public sealed class DryObjectsRule : IMapRule
{
    public string Name => "objects in water";

    public void Check(GenIR ir, MapCheckParams p, PassReport report)
    {
        bool[] allowed = TileCatalogue.Table(ir.Tiles.Water.Surface.Concat(ir.Tiles.Water.Foam.Values.SelectMany(v => v)));
        int dropped = ir.RemoveObjects(op => !allowed[op.Id] && ir.IsWater(ir.Index(op.X, op.Y)) && !ir.WaterPlacements.Contains(op));
        if (dropped > 0) report.Notes.Add($"{Name}: {dropped} removed");
    }
}
