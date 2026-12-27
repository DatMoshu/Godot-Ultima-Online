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
        int w = ir.Width, h = ir.Height, n = ir.TileCount;
        int waterZ = ir.OceanZ, bedZ = ir.ShoreDigZ, band = Math.Max(8, p.DigBandWidth);

        var wet = new bool[n];
        var dry = new bool[n];
        var fromLand = new int[n];
        var q = new Queue<int>();
        for (int i = 0; i < n; i++)
        {
            wet[i] = ir.IsWater(i);
            dry[i] = !wet[i];
            fromLand[i] = wet[i] ? int.MaxValue : 0;
            if (dry[i]) q.Enqueue(i);
        }
        Spread(q, fromLand, wet, w, h, int.MaxValue);

        // The dry side: flat for FlatBankWidth tiles, then a ceiling that rises by two per tile. Sand stays at sea level.
        var fromWater = new int[n];
        Array.Fill(fromWater, int.MaxValue);
        for (int i = 0; i < n; i++)
            if (wet[i] && fromLand[i] == 1) { fromWater[i] = 0; q.Enqueue(i); }
        Spread(q, fromWater, dry, w, h, Math.Max(p.FlatBankWidth, BeachFlat) + 128);
        for (int i = 0; i < n; i++)
        {
            if (!dry[i] || fromWater[i] == int.MaxValue) continue;
            if (p.FlatBankWidth > 0)
                z[i] = (sbyte)Math.Min(z[i], ir.SeaLevelZ + 2 * Math.Max(0, fromWater[i] - p.FlatBankWidth));
            if ((BiomeId)bio[i] == BiomeId.Beach && fromWater[i] <= Math.Max(p.FlatBankWidth, BeachFlat) && z[i] > ir.SeaLevelZ)
                z[i] = (sbyte)ir.SeaLevelZ;
            // Dry land at or below the water surface would show through it.
            if (z[i] <= waterZ) z[i] = (sbyte)(waterZ + 1);
        }

        int dug = 0, open = 0, foam = 0, decor = 0;
        for (int i = 0; i < n; i++)
        {
            if (!wet[i]) continue;
            int x = i % w, y = i / w, ring = fromLand[i];
            if (ring > band)
            {
                if (z[i] != waterZ) { z[i] = (sbyte)waterZ; open++; }
                continue;
            }
            l[i] = ring <= tiles.Bed.Length ? LatticePick.Pick(tiles.Bed[ring - 1], x, y, ir.Seed) : tiles.DeepBed;
            z[i] = (sbyte)bedZ;
            Add(x, y, waterZ, LatticePick.Pick(tiles.Surface, x, y, ir.Seed ^ 0xC0A571DEUL));
            dug++;
            uint sample = FieldOps.Hash(x, y, ir.Seed ^ 0x5EABEDUL);
            if (p.BedDecor && ring >= 2 && sample % 64 == 0)
            {
                ir.AddWaterPlacement(new StaticOp((ushort)x, (ushort)y, (sbyte)bedZ, tiles.BedDecor[(sample >> 6) % (uint)tiles.BedDecor.Length], 0));
                decor++;
            }
            if (ring == 1)
                foreach (ushort id in Foam(tiles, LandAround(dry, x, y, w, h), FieldOps.Hash(x, y, ir.Seed ^ 0x51DEUL)))
                { Add(x, y, waterZ, id); foam++; }
        }

        ctx.Report.StaticsAdded = dug + foam + decor;
        ctx.Report.Notes.Add($"dug shore cells={dug}, foam pieces={foam}, bed decor={decor}, open water levelled={open}");

        void Add(int x, int y, int at, ushort id) => ir.StaticOps.Add(new StaticOp((ushort)x, (ushort)y, (sbyte)at, id, 0));
    }

    private static byte LandAround(bool[] dry, int x, int y, int w, int h)
    {
        byte mask = 0;
        foreach (var (dx, dy, bit) in EdgeShapes.Around)
        {
            int nx = x + dx, ny = y + dy;
            if ((uint)nx < (uint)w && (uint)ny < (uint)h && dry[ny * w + nx]) mask |= bit;
        }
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

    // 8-neighbour distance from the queued cells through `passable`, up to `cap`.
    private static void Spread(Queue<int> q, int[] dist, bool[] passable, int w, int h, int cap)
    {
        while (q.Count > 0)
        {
            int c = q.Dequeue(), d = dist[c];
            if (d >= cap) continue;
            int cx = c % w, cy = c / w;
            foreach (var (dx, dy, _) in EdgeShapes.Around)
            {
                int nx = cx + dx, ny = cy + dy;
                if ((uint)nx >= (uint)w || (uint)ny >= (uint)h) continue;
                int j = ny * w + nx;
                if (!passable[j] || dist[j] <= d + 1) continue;
                dist[j] = d + 1;
                q.Enqueue(j);
            }
        }
    }
}
