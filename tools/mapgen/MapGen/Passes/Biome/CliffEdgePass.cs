using GUO.MapGen.Data;
using GUO.MapGen.IR;
using GUO.MapGen.Noise;
using GUO.MapGen.Pipeline;

namespace GUO.MapGen.Passes.Biome;

// Where a road runs through rock, the rock beside it becomes an earth shoulder halfway down, and the shoulder gets
// the rock edge from the edge table (dirt > mountain). A strip of other ground one cell wide between road and rock has
// no room for two edges and becomes shoulder too. Rock edges cannot be walked on, so the road's own cells never carry
// one. Last, bare earth beside paving gets its edge.
public sealed class CliffEdgePass : IGenerationPass
{
    public string Name => "Cliff Edge";
    public IrFields Reads => IrFields.Biome | IrFields.LandId | IrFields.Height;
    public IrFields Writes => IrFields.LandId | IrFields.Height | IrFields.Biome;
    public object CreateDefaultParams() => new();

    public void Run(GenContext ctx, object parameters)
    {
        var ir = ctx.IR;
        var z = ir.Height_Z!;
        var shoulder = new Dictionary<int, int>();   // cell: lowest road beside it
        for (int i = 0; i < ir.TileCount; i++)
        {
            if ((BiomeId)ir.Biome![i] != BiomeId.Road) continue;
            foreach (int j in Around(i))
                if (Rock(j) || Verge(j) && Around(j).Any(Rock)) shoulder[j] = Math.Min(shoulder.GetValueOrDefault(j, int.MaxValue), z[i]);
        }
        foreach (var (i, road) in shoulder)
        {
            ir.Biome![i] = (byte)BiomeId.Road;
            ir.LandId![i] = LatticePick.Pick(ir.Tiles.Ground.Dirt, i % ir.Width, i / ir.Width, ir.Seed);
            z[i] = (sbyte)(z[i] + (road - z[i]) / 2);
        }
        int edges = 0;
        foreach (int i in shoulder.Keys)
        {
            byte mask = 0;
            foreach (var (dx, dy, bit) in EdgeShapes.Around)
            {
                int x = i % ir.Width + dx, y = i / ir.Width + dy;
                if ((uint)x < ir.Width && (uint)y < ir.Height && Rock(ir.Index(x, y))) mask |= bit;
            }
            ushort tile = mask == 0 ? (ushort)0 : ir.Tiles.Edges.Pick("dirt", "mountain", mask, FieldOps.Hash(i % ir.Width, i / ir.Width, ir.Seed ^ 0x524F434BUL));
            if (tile == 0) continue;
            ir.LandId![i] = tile;
            edges++;
        }
        int paved = EarthToPaving(ir);
        ctx.Report.TilesTouched = shoulder.Count + paved;
        ctx.Report.Notes.Add($"shoulder cells in rock={shoulder.Count}, edged with rock={edges}, earth edged to paving={paved}");

        bool Verge(int i) => (BiomeId)ir.Biome![i] is not BiomeId.Road && !ir.IsWater(i);

        bool Rock(int i) => (BiomeId)ir.Biome![i] is BiomeId.Mountain or BiomeId.HighMountain;

        IEnumerable<int> Around(int i)
        {
            foreach (var (dx, dy, _) in EdgeShapes.Around)
            {
                int x = i % ir.Width + dx, y = i / ir.Width + dy;
                if ((uint)x < ir.Width && (uint)y < ir.Height) yield return ir.Index(x, y);
            }
        }
    }

    // Plain earth that touches paving: an edge tile where one fits; a cell no shape can draw is paved.
    private static int EarthToPaving(GenIR ir)
    {
        var land = ir.LandId!;
        HashSet<ushort> earth = ir.Tiles.Ground.Dirt.ToHashSet(), paving = ir.Tiles.Ground.Paved.ToHashSet();
        var masks = new Dictionary<int, byte>();
        for (bool again = true; again;)
        {
            again = false;
            masks.Clear();
            for (int i = 0; i < ir.TileCount; i++)
            {
                if (!earth.Contains(land[i])) continue;
                byte mask = 0;
                foreach (var (dx, dy, bit) in EdgeShapes.Around)
                {
                    int x = i % ir.Width + dx, y = i / ir.Width + dy;
                    if ((uint)x < ir.Width && (uint)y < ir.Height && paving.Contains(land[ir.Index(x, y)])) mask |= bit;
                }
                if (mask != 0) masks[i] = mask;
            }
            foreach (var (i, mask) in masks)
            {
                if (ir.Tiles.Edges.Pick("dirt", "paved", mask, 0) != 0) continue;
                land[i] = LatticePick.Pick(ir.Tiles.Ground.Paved, i % ir.Width, i / ir.Width, ir.Seed);
                again = true;
            }
        }
        foreach (var (i, mask) in masks)
            land[i] = ir.Tiles.Edges.Pick("dirt", "paved", mask, FieldOps.Hash(i % ir.Width, i / ir.Width, ir.Seed ^ 0x50415645UL));
        return masks.Count;
    }
}
