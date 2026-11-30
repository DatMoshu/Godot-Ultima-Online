using CentrED.MapGen.Passes.Network;
namespace CentrED.MapGen.Tests;

public class RoadGeometryTests
{
    [Fact]
    public void SparsePolylineKeepsVerticesAndFillsEverySegment()
    {
        var input = new List<(ushort X, ushort Y)> { (10, 10), (30, 17), (30, 17), (25, 40) };
        var result = RoadGeometry.Densify(input);
        Assert.Equal(input[0], result[0]);
        Assert.Equal(input[^1], result[^1]);
        Assert.Contains(input[1], result);
        Assert.Equal(44, result.Count);
        for (int i = 1; i < result.Count; i++)
        {
            Assert.InRange(Math.Abs(result[i].X - result[i - 1].X), 0, 1);
            Assert.InRange(Math.Abs(result[i].Y - result[i - 1].Y), 0, 1);
            Assert.NotEqual(result[i - 1], result[i]);
        }
    }

    [Fact]
    public void EmptyAndSingletonRemainUnchanged()
    {
        Assert.Empty(RoadGeometry.Densify(Array.Empty<(ushort, ushort)>()));
        Assert.Equal(new[] { ((ushort)8, (ushort)9) }, RoadGeometry.Densify(new[] { ((ushort)8, (ushort)9) }));
    }
}
