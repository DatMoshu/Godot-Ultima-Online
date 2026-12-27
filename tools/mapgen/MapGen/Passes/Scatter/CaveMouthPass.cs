using GUO.MapGen.IR;
using GUO.MapGen.Pipeline;

namespace GUO.MapGen.Passes.Scatter;

public sealed class CaveMouthParams
{
    /// <summary>Cave mouths per 1000 rock-edge cells that could hold one; at least three when there is room.</summary>
    public double PerThousand { get; set; } = 12;
    public int Spacing { get; set; } = 70;
    /// <summary>The rock must stand at least this high for the mouth to read as a face.</summary>
    public int MinFace { get; set; } = 10;
}

// Cave mouths at the foot of a rock face, open to the east or to the south (the two sides the camera sees). A
// mouth is five cells long and two deep: the outer strip of land tiles on the rock side, the inner strip on the
// open side, and dark objects across the middle three. The tiles are in uo-tiles.json, rock.cave_*.
public sealed class CaveMouthPass : IGenerationPass
{
    private const int Length = 5, Margin = 6, InnerZ = 19, OuterZ = 26, MaxOpenZ = 16, MaxAbove = 14;

    public string Name => "Cave Mouths";
    public IrFields Reads => IrFields.Biome | IrFields.Height | IrFields.LandId;
    public IrFields Writes => IrFields.StaticOps | IrFields.LandId | IrFields.Height;
    public object CreateDefaultParams() => new CaveMouthParams();

    public void Run(GenContext ctx, object parameters)
    {
        var p = (CaveMouthParams)parameters;
        var ir = ctx.IR;
        var rock = ir.Tiles.Rock;
        var places = Strips.Collect<(int X, int Y, bool East)>(ir.Height, (y1, y2, found) =>
        {
            for (int y = Math.Max(y1, Margin); y < Math.Min(y2, ir.Height - Margin); y++)
            for (int x = Margin; x < ir.Width - Margin; x++)
            {
                if (!Rock(ir, x, y)) continue;
                if (Fits(ir, x, y, true, p.MinFace)) found.Add((x, y, true));
                else if (Fits(ir, x, y, false, p.MinFace)) found.Add((x, y, false));
            }
        });
        int want = p.PerThousand <= 0 ? 0 : Math.Max(3, (int)Math.Round(places.Count * p.PerThousand / 1000));
        for (int k = places.Count - 1; k > 0; k--)
        {
            int j = ctx.Rng.Next(k + 1);
            (places[k], places[j]) = (places[j], places[k]);
        }
        var made = new List<(int X, int Y)>();
        foreach (var (x, y, east) in places)
        {
            if (made.Count >= want) break;
            if (made.Any(o => Math.Max(Math.Abs(o.X - x), Math.Abs(o.Y - y)) < p.Spacing)) continue;
            var (inner, outer) = east ? (rock.CaveEastInner, rock.CaveEastOuter) : (rock.CaveSouthInner, rock.CaveSouthOuter);
            for (int k = 0; k < Length; k++)
            {
                var (ix, iy) = At(x, y, k, 0, east);
                var (ox, oy) = At(x, y, k, 1, east);
                Set(ir, ix, iy, inner[k], InnerZ);
                Set(ir, ox, oy, outer[k], OuterZ);
                if (k is > 0 and < Length - 1) ir.StaticOps.Add(new StaticOp((ushort)ix, (ushort)iy, (sbyte)ir.SeaLevelZ, rock.CaveMouth, 0));
            }
            made.Add((x, y));
        }
        ctx.Report.StaticsAdded = made.Count * (Length - 2);
        ctx.Report.Notes.Add($"cave mouths={made.Count} of {places.Count} places that could hold one");
    }

    // Cell k along the mouth, `depth` cells into the rock (negative = out on the open side).
    private static (int X, int Y) At(int x, int y, int k, int depth, bool east) => east ? (x - depth, y + k) : (x + k, y - depth);

    private static bool Rock(GenIR ir, int x, int y) => (BiomeId)ir.Biome![ir.Index(x, y)] is BiomeId.Mountain or BiomeId.HighMountain;

    private static bool Open(BiomeId b) => b is BiomeId.Grassland or BiomeId.Forest or BiomeId.DenseForest or BiomeId.Road or BiomeId.Savanna or BiomeId.Jungle or BiomeId.Desert or BiomeId.Tundra;

    private static bool Fits(GenIR ir, int x, int y, bool east, int minFace)
    {
        for (int k = 0; k < Length; k++)
        {
            var (ix, iy) = At(x, y, k, 0, east);
            var (ox, oy) = At(x, y, k, 1, east);
            var (bx, by) = At(x, y, k, 2, east);
            var (fx, fy) = At(x, y, k, -1, east);
            int front = ir.Index(fx, fy);
            if (!Rock(ir, ix, iy) || !Rock(ir, ox, oy) || !Rock(ir, bx, by)) return false;
            if (!Open((BiomeId)ir.Biome![front]) || ir.Height_Z![front] > MaxOpenZ || ir.Height_Z[ir.Index(bx, by)] < minFace) return false;
        }
        return true;
    }

    private static void Set(GenIR ir, int x, int y, ushort tile, int at)
    {
        int i = ir.Index(x, y);
        ir.LandId![i] = tile;
        if (ir.Height_Z![i] < at || ir.Height_Z[i] > at + MaxAbove) ir.Height_Z[i] = (sbyte)at;
    }
}
