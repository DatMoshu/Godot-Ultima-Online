using CentrED.MapGen.IR;
using CentrED.MapGen.Passes.Network;
using CentrED.MapGen.Pipeline;
using CentrED.Network;
namespace CentrED.MapGen.Tests;
public class RoadBridgeTests
{
    [Theory]
    [InlineData(4, 12)]
    [InlineData(12, 0)]
    public void ShortCrossingGetsBankHeightDeckWithoutReplacingWater(int span, int expected)
    {
        var ir = new GenIR(64, 64, new RectU16(0, 0, 63, 63), 1);
        ir.EnsureHeight(); ir.EnsureBiome(); ir.EnsureLandId();
        Array.Fill(ir.Height_Z!, (sbyte)5); Array.Fill(ir.Biome!, (byte)BiomeId.Grassland);
        Array.Fill(ir.LandId!, (ushort)3);
        for (int y = 0; y < 64; y++) for (int x = 30; x < 30 + span; x++)
        { int n = ir.Index(x, y); ir.Height_Z![n] = -5; ir.Biome![n] = (byte)BiomeId.River; ir.LandId![n] = 0xA8; }
        ir.HasImportedTerrain = true;
        var road = new RoadSegment { Kind = RoadKind.Cobble };
        road.Path.Add((10, 32)); road.Path.Add((55, 32)); ir.Roads.Add(road);
        var ctx = new GenContext { IR = ir, Rng = new Random(0), Report = new PassReport { PassName = "test" } };
        new RoadCenterlinePass().Run(ctx, new RoadCenterlineParams { Width = 3, FlattenRadius = 0, ProfileWindow = 0, PaintTransitions = false });
        Assert.Equal(expected, ir.StaticOps.Count);
        foreach (var s in ir.StaticOps) { Assert.Equal(0x7D0, s.Id); Assert.Equal(4, s.Z); }
        for (int x = 30; x < 30 + span; x++)
        { int n = ir.Index(x, 32); Assert.Equal(0xA8, ir.LandId![n]); Assert.Equal(-5, ir.Height_Z![n]); Assert.Equal((byte)BiomeId.River, ir.Biome![n]); }
    }
}
