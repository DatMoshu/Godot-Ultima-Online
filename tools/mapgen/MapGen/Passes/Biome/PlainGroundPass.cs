using GUO.MapGen.IR;
using GUO.MapGen.Passes.Network;
using GUO.MapGen.Pipeline;

namespace GUO.MapGen.Passes.Biome;

// Gives every cell a plain tile of its ground type; the later passes draw shores, edges and roads on top.
// Jungle and swamp have no edge toward a road, so a road through them first gets a grass verge; so does
// a road with only a thin strip of sand between it and grass.
public sealed class PlainGroundPass : IGenerationPass
{
    private const int Verge = 3;

    public string Name => "Plain Ground";
    public IrFields Reads => IrFields.Biome | IrFields.Roads;
    public IrFields Writes => IrFields.LandId | IrFields.Biome;
    public object CreateDefaultParams() => new();

    public void Run(GenContext ctx, object parameters)
    {
        var ir = ctx.IR;
        foreach (var road in ir.Roads)
        foreach (var (cx, cy) in RoadPass.Cells(road.Path))
        {
            Near(cx, cy, road.Width / 2 + Verge, i =>
            {
                if ((BiomeId)ir.Biome![i] is BiomeId.Jungle or BiomeId.Swamp or BiomeId.Wetland) ir.Biome[i] = (byte)BiomeId.Grassland;
            });
        }
        var strips = new List<int>();
        foreach (var road in ir.Roads)
        foreach (var (cx, cy) in RoadPass.Cells(road.Path))
            Near(cx, cy, road.Width / 2 + 1, i => { if (IsSand(i)) strips.Add(i); });
        strips.RemoveAll(i =>
        {
            bool grass = false, water = false;
            Near(i % ir.Width, i / ir.Width, 2, j =>
            {
                grass |= (BiomeId)ir.Biome![j] is BiomeId.Grassland or BiomeId.Savanna or BiomeId.Forest or BiomeId.DenseForest;
                water |= ir.IsWater(j);
            });
            return !grass || water;
        });
        foreach (int i in strips) ir.Biome![i] = (byte)BiomeId.Grassland;
        var plain = new ushort[]?[256];
        foreach (var (ground, tiles) in ir.Tiles.Ground.Land) plain[(byte)ground] = tiles;
        var missing = Strips.Collect<BiomeId>(ir.Height, (y1, y2, unknown) =>
        {
            for (int y = y1; y < y2; y++)
            for (int x = 0; x < ir.Width; x++)
            {
                byte ground = ir.Biome![ir.Index(x, y)];
                if (plain[ground] is null && (BiomeId)ground != BiomeId.Road && !unknown.Contains((BiomeId)ground)) unknown.Add((BiomeId)ground);
                ir.LandId![ir.Index(x, y)] = LatticePick.Pick(plain[ground] ?? plain[(byte)BiomeId.Grassland]!, x, y, ir.Seed);
            }
        }).Distinct().ToList();
        ctx.Report.TilesTouched = ir.TileCount;
        if (missing.Count > 0) ctx.Report.Warnings.Add($"no ground tiles for {string.Join(", ", missing.Select(BiomeNames.Of))}; drawn as grass");

        bool IsSand(int i) => (BiomeId)ir.Biome![i] is BiomeId.Beach or BiomeId.Desert;

        void Near(int cx, int cy, int reach, Action<int> visit)
        {
            for (int y = Math.Max(0, cy - reach); y <= Math.Min(ir.Height - 1, cy + reach); y++)
            for (int x = Math.Max(0, cx - reach); x <= Math.Min(ir.Width - 1, cx + reach); x++) visit(ir.Index(x, y));
        }
    }
}
