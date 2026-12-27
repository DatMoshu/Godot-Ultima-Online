using GUO.MapGen.Data;
using GUO.MapGen.IR;
using GUO.MapGen.Noise;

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
        var cells = Enumerable.Range(0, ir.TileCount).Where(i => Border(i % ir.Width, i / ir.Width)).ToList();
        int land = cells.Count(i => !ir.IsWater(i));
        if (land > cells.Count * MaxLand)
        {
            report.Notes.Add($"{Name}: land runs to the border ({100.0 * land / cells.Count:F0}%), left as it is");
            return;
        }
        var water = ir.Tiles.Ground.Water;
        foreach (int i in cells)
        {
            if (Array.IndexOf(water, ir.LandId![i]) < 0) ir.LandId[i] = Pipeline.LatticePick.Pick(water, i % ir.Width, i / ir.Width, ir.Seed);
            ir.Height_Z![i] = (sbyte)ir.OceanZ;
            if ((BiomeId)ir.Biome![i] is not (BiomeId.DeepWater or BiomeId.ShallowWater)) ir.Biome[i] = (byte)BiomeId.DeepWater;
        }
        int dropped = ir.StaticOps.RemoveAll(op => Border(op.X, op.Y));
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
        for (int i = 0; i < river.Length; i++) river[i] = (BiomeId)ir.Biome![i] == BiomeId.River;
        var dist = FieldOps.Distance4(river, ir.Width, ir.Height, cap);
        for (int i = 0; i < river.Length; i++)
        {
            if (dist[i] == 0 || dist[i] >= cap || ir.IsWater(i)) continue;
            int most = ir.OceanZ + step * dist[i];
            if (ir.Height_Z![i] <= most) continue;
            ir.Height_Z[i] = (sbyte)most;
            lowered++;
        }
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
        int w = ir.Width, h = ir.Height, levelled = 0;
        var seen = new bool[ir.TileCount];
        var body = new List<int>();
        for (int s = 0; s < seen.Length; s++)
        {
            if (seen[s] || !Water(s)) continue;
            body.Clear();
            Visit(s);
            for (int k = 0; k < body.Count; k++)
            {
                int c = body[k];
                if (c % w > 0) Visit(c - 1);
                if (c % w < w - 1) Visit(c + 1);
                if (c >= w) Visit(c - w);
                if (c < seen.Length - w) Visit(c + w);
            }
            bool sea = body.Any(c => (BiomeId)ir.Biome![c] is BiomeId.DeepWater or BiomeId.ShallowWater);
            int level = sea ? ir.OceanZ : body.GroupBy(c => z[c]).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).First().Key;
            foreach (int c in body)
                if (z[c] != level) { z[c] = (sbyte)level; levelled++; }
        }
        if (levelled > 0) report.Notes.Add($"{Name}: {levelled} cells levelled");

        bool Water(int i) => Array.IndexOf(ir.Tiles.Ground.Water, ir.LandId![i]) >= 0;
        void Visit(int c)
        {
            if (seen[c] || !Water(c)) return;
            seen[c] = true;
            body.Add(c);
        }
    }
}

/// <summary>The water surface and foam lie on the water plane, and go where the cell has since become dry land.</summary>
public sealed class WaterSurfaceRule : IMapRule
{
    public string Name => "water surface";

    public void Check(GenIR ir, MapCheckParams p, PassReport report)
    {
        var surface = ir.Tiles.Water.Surface.ToHashSet();
        var foam = ir.Tiles.Water.Foam.Values.SelectMany(v => v).ToHashSet();
        var z = ir.Height_Z!;
        int plane = ir.OceanZ;

        bool Dry(StaticOp op)
        {
            int i = ir.Index(op.X, op.Y);
            if (ir.IsWater(i)) return false;
            // Foam may lie at the low corner of a sloping land tile.
            if (foam.Contains(op.Id))
                for (int y = op.Y; y <= Math.Min(op.Y + 1, ir.Height - 1); y++)
                for (int x = op.X; x <= Math.Min(op.X + 1, ir.Width - 1); x++)
                    if (z[ir.Index(x, y)] <= plane) return false;
            return z[i] > plane;
        }

        int dropped = ir.StaticOps.RemoveAll(op => (surface.Contains(op.Id) || foam.Contains(op.Id)) && Dry(op));
        if (dropped > 0) report.Notes.Add($"{Name}: {dropped} pieces on dry land removed");
    }
}

/// <summary>Plants and rocks never stand in water; a group with one piece in water goes whole (Static Resnap).</summary>
public sealed class DryObjectsRule : IMapRule
{
    public string Name => "objects in water";

    public void Check(GenIR ir, MapCheckParams p, PassReport report)
    {
        var allowed = ir.Tiles.Water.Surface.Concat(ir.Tiles.Water.Foam.Values.SelectMany(v => v)).ToHashSet();
        int dropped = ir.StaticOps.RemoveAll(op => ir.IsWater(ir.Index(op.X, op.Y)) && !allowed.Contains(op.Id) && !ir.WaterPlacements.Contains(op));
        if (dropped > 0) report.Notes.Add($"{Name}: {dropped} removed");
    }
}
