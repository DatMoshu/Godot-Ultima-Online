using GUO.MapGen.Data;
using GUO.MapGen.IR;
using GUO.MapGen.Noise;
using GUO.MapGen.Pipeline;

namespace GUO.MapGen.Passes.Biome;

public sealed class DigShoreParams
{
    /// <summary>Rings of water outward from land that get a dug bed under a water surface; at least 8.</summary>
    public int DigBandWidth { get; set; } = 12;
    /// <summary>Dry tiles kept at sea level before the land may rise inland.</summary>
    public int FlatBankWidth { get; set; } = 8;
    public bool BedDecor { get; set; } = true;
}

// Every body of water (sea, straits, rivers, lakes) gets the same shore: a dug bed near land at ShoreDigZ, the
// water surface over it as objects at OceanZ, and foam pieces along the first ring. Farther out the water is
// plain water tiles at OceanZ. The land beside it starts flat and then rises by at most two per tile.
public sealed class DigShorePass : IGenerationPass
{
    private const int BeachFlat = 4;

    public string Name => "Dig Shore";
    public string Category => "Shore";
    public IrFields Reads => IrFields.LandId | IrFields.Height | IrFields.Biome;
    public IrFields Writes => IrFields.LandId | IrFields.Height | IrFields.Biome | IrFields.StaticOps;
    public object CreateDefaultParams() => new DigShoreParams();

    public void Run(GenContext ctx, object parameters)
    {
        var p = (DigShoreParams)parameters;
        var ir = ctx.IR;
        var tiles = ir.Tiles.Water;
        var l = ir.LandId!; var z = ir.Height_Z!; var bio = ir.Biome!;
        int w = ir.Width, h = ir.Height, sea = ir.SeaLevelZ;
        int waterZ = ir.OceanZ, bedZ = ir.ShoreDigZ, band = Math.Max(8, p.DigBandWidth);

        var wet = new bool[ir.TileCount];
        Strips.Each(h, (y1, y2) => { for (int i = y1 * w; i < y2 * w; i++) wet[i] = ir.IsWater(i); });
        ushort[] fromLand = null!, fromWater = null!;
        Parallel.Invoke(() => fromLand = FieldOps.Distance(wet, false, w, h, diagonal: true), () => fromWater = FieldOps.Distance(wet, true, w, h, diagonal: true));

        int dug = 0, open = 0, foam = 0, decor = 0;
        var objects = Strips.Collect<StaticOp>(h, (y1, y2, found) =>
        {
            int levelled = 0, bed = 0, lying = 0;
            for (int y = y1; y < y2; y++)
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x, ring = fromLand[i];
                if (!wet[i]) { Bank(i); continue; }
                if (ring > band)
                {
                    if (z[i] != waterZ) { z[i] = (sbyte)waterZ; levelled++; }
                    continue;
                }
                l[i] = ring <= tiles.Bed.Length ? LatticePick.Pick(tiles.Bed[ring - 1], x, y, ir.Seed) : tiles.DeepBed;
                z[i] = (sbyte)bedZ;
                bed++;
                Add(waterZ, LatticePick.Pick(tiles.Surface, x, y, ir.Seed ^ 0xC0A571DEUL));
                uint sample = FieldOps.Hash(x, y, ir.Seed ^ 0x5EABEDUL);
                if (p.BedDecor && ring >= 2 && sample % 64 == 0) { Add(bedZ, tiles.BedDecor[(sample >> 6) % (uint)tiles.BedDecor.Length]); lying++; }
                if (ring == 1)
                    foreach (ushort id in Foam(tiles, LandAround(wet, i, w, h), FieldOps.Hash(x, y, ir.Seed ^ 0x51DEUL))) Add(waterZ, id);

                void Add(int at, ushort id) => found.Add(new StaticOp((ushort)x, (ushort)y, (sbyte)at, id, 0));
            }
            Interlocked.Add(ref open, levelled);
            Interlocked.Add(ref dug, bed);
            Interlocked.Add(ref decor, lying);
            Interlocked.Add(ref foam, found.Count - bed - lying);
        });
        ir.StaticOps.AddRange(objects);
        foreach (var op in objects)
            if (op.Z == bedZ) ir.WaterPlacements.Add(op);

        ctx.Report.StaticsAdded = dug + foam + decor;
        ctx.Report.Notes.Add($"dug shore cells={dug}, foam pieces={foam}, bed decor={decor}, open water levelled={open}");

        // The dry side: flat for FlatBankWidth tiles, then a ceiling that rises by two per tile. Sand stays at sea level.
        void Bank(int i)
        {
            int flat = Math.Max(p.FlatBankWidth, BeachFlat);
            if (fromWater[i] > flat + 128) return;
            if (p.FlatBankWidth > 0) z[i] = (sbyte)Math.Min(z[i], sea + 2 * Math.Max(0, fromWater[i] - p.FlatBankWidth));
            if ((BiomeId)bio[i] == BiomeId.Beach && fromWater[i] <= flat && z[i] > sea) z[i] = (sbyte)sea;
            // Dry land at or below the water surface would show through it.
            if (z[i] <= waterZ) z[i] = (sbyte)(waterZ + 1);
        }
    }

    private static byte LandAround(bool[] wet, int i, int w, int h)
    {
        byte mask = 0;
        foreach (var (j, bit) in new Neighbours(i, w, h))
            if (!wet[j]) mask |= bit;
        return mask;
    }

    /// <summary>The foam pieces for a water cell with land on the sides in <paramref name="land"/>.</summary>
    internal static IEnumerable<ushort> Foam(WaterTiles tiles, byte land, uint hash)
    {
        const byte Straight = EdgeShapes.N | EdgeShapes.E | EdgeShapes.S | EdgeShapes.W;
        if (land == 0) yield break;
        bool narrow = (land & (EdgeShapes.N | EdgeShapes.S)) == (EdgeShapes.N | EdgeShapes.S) || (land & (EdgeShapes.E | EdgeShapes.W)) == (EdgeShapes.E | EdgeShapes.W);
        if (!narrow && (land & Straight) != 0 && EdgeShapes.ShapeOf(land) is { } shape) { yield return Of(shape); yield break; }
        // Land on opposite banks: one piece per bank. Land only at corners: the first corner's piece.
        foreach (var (name, bit) in new[] { ("N", EdgeShapes.N), ("E", EdgeShapes.E), ("S", EdgeShapes.S), ("W", EdgeShapes.W) })
            if ((land & bit) != 0) yield return Of(name);
        if ((land & Straight) != 0) yield break;
        foreach (var (name, bit) in new[] { ("in_NE", EdgeShapes.NE), ("in_SE", EdgeShapes.SE), ("in_SW", EdgeShapes.SW), ("in_NW", EdgeShapes.NW) })
            if ((land & bit) != 0) { yield return Of(name); yield break; }

        ushort Of(string s) => tiles.Foam[s][hash % (uint)tiles.Foam[s].Length];
    }
}
