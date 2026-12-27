using GUO.MapGen.Data;

namespace GUO.MapGen.Tests;

public class TileTableTests
{
    [Fact]
    public void EveryPairDrawsStraightEdgesAndCorners()
    {
        var edges = TileCatalogue.Default.Edges;
        var pairs = edges.Pairs.Where(p => p.Edges.Count > 0).ToList();
        Assert.NotEmpty(pairs);
        foreach (var pair in pairs)
        {
            var table = edges.Lookup(pair.Owner, pair.Other)!;
            foreach (byte side in new[] { EdgeShapes.N, EdgeShapes.E, EdgeShapes.S, EdgeShapes.W, EdgeShapes.NE, EdgeShapes.SE, EdgeShapes.SW, EdgeShapes.NW })
                Assert.True(table[side] is { Length: > 0 }, $"{pair.Owner} > {pair.Other}: no tile for {side:X2}");
            foreach (var tile in table.Where(t => t is not null).SelectMany(t => t!)) Assert.InRange(tile, 1, 0x3FFF);
        }
    }

    [Fact]
    public void AShapeOnlyDrawsNeighboursItCovers()
    {
        // A strip with the other ground on both sides has no shape.
        var table = TileCatalogue.Default.Edges.Lookup("grassland", "forest")!;
        Assert.True(table[EdgeShapes.N | EdgeShapes.S] is null or { Length: 0 });
    }

    [Fact]
    public void AroundListsEachNeighbourOnce()
    {
        Assert.Equal(8, EdgeShapes.Around.Select(a => (a.Dx, a.Dy)).Distinct().Count());
        Assert.Equal(0xFF, EdgeShapes.Around.Aggregate(0, (all, a) => all | a.Bit));
    }
}
