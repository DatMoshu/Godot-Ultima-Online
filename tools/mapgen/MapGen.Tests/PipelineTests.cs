using GUO.MapGen.Data;
using GUO.MapGen.IR;
using GUO.MapGen.Passes.Network;
using GUO.MapGen.Pipeline;

namespace GUO.MapGen.Tests;

public class PipelineTests
{
    private static readonly GenIR Map = TestWorld.Finished();

    private static IEnumerable<int> Inside(GenIR ir) => Enumerable.Range(0, ir.TileCount).Where(i => Math.Min(Math.Min(i % ir.Width, i / ir.Width), Math.Min(ir.Width - 1 - i % ir.Width, ir.Height - 1 - i / ir.Width)) >= 10);

    [Fact]
    public void TheSameSeedMakesTheSameMap()
    {
        var again = TestWorld.Finished();
        Assert.Equal(Map.LandId, again.LandId);
        Assert.Equal(Map.Height_Z, again.Height_Z);
        Assert.Equal(Map.StaticOps, again.StaticOps);
        Assert.NotEqual(Map.StaticOps, TestWorld.Finished(8).StaticOps);
    }

    [Fact]
    public void AStepThatReadsWhatNothingWroteIsRefused()
    {
        var steps = TilePipeline.Build();
        Assert.Throws<InvalidOperationException>(() => TilePipeline.Validate(steps.Skip(1).ToList()));
    }

    [Fact]
    public void EverySingleWaterCellHasItsSurface()
    {
        var surface = Map.Tiles.Water.Surface.ToHashSet();
        var covered = Map.StaticOps.Where(o => surface.Contains(o.Id)).Select(o => Map.Index(o.X, o.Y)).ToHashSet();
        var plain = Map.Tiles.Ground.Water;
        Assert.All(Inside(Map).Where(i => Map.IsWater(i)), i => Assert.True(covered.Contains(i) || plain.Contains(Map.LandId![i]), $"{i % Map.Width},{i / Map.Width}"));
    }

    [Fact]
    public void NoPlantOrRockStandsInWaterOrOnARoad()
    {
        var wet = Map.Tiles.Water.Surface.Concat(Map.Tiles.Water.Foam.Values.SelectMany(v => v)).ToHashSet();
        foreach (var op in Map.StaticOps.Where(o => !wet.Contains(o.Id) && !Map.WaterPlacements.Contains(o)))
        {
            int i = Map.Index(op.X, op.Y);
            Assert.False(Map.IsWater(i), $"0x{op.Id:X4} in water at {op.X},{op.Y}");
            Assert.NotEqual((byte)BiomeId.Road, Map.Biome![i]);
        }
    }

    [Fact]
    public void TheMapEndsInPlainSea()
    {
        for (int k = 0; k < Map.Width; k++) Assert.Contains(Map.LandId![Map.Index(k, 0)], Map.Tiles.Ground.Water);
        Assert.DoesNotContain(Map.StaticOps, o => o.X < 8 || o.Y < 8 || o.X >= Map.Width - 8 || o.Y >= Map.Height - 8);
    }

    [Fact]
    public void NoStepOnLandIsTooHighToWalk()
    {
        for (int i = 0; i < Map.TileCount - 1; i++)
            if (i % Map.Width + 1 < Map.Width && !Map.IsWater(i) && !Map.IsWater(i + 1))
                Assert.InRange(Math.Abs(Map.Height_Z![i] - Map.Height_Z[i + 1]), 0, 16);
    }

    [Fact]
    public void RoadsAreLaidOnBothSidesOfTheRiverAndNotInIt()
    {
        Assert.Contains(Map.LandId![Map.Index(70, 66)], Map.Tiles.Ground.Paved);
        Assert.Contains(Map.LandId[Map.Index(90, 66)], Map.Tiles.Ground.Paved);
        Assert.Contains(Map.LandId[Map.Index(64, 90)], Map.Tiles.Ground.Dirt);
        Assert.True(Map.IsWater(Map.Index(79, 66)));
    }

    [Fact]
    public void ARoadThroughJungleGetsAGrassVerge() => Assert.NotEqual((byte)BiomeId.Jungle, Map.Biome![Map.Index(34, 68)]);

    [Fact]
    public void GroundsThatMeetHaveAnEdgeOrAStripBetween()
    {
        var plain = Map.Tiles.Ground.Land;
        var forest = plain[BiomeId.Forest].ToHashSet();
        var other = plain[BiomeId.Grassland].Concat(plain[BiomeId.Beach]).Concat(plain[BiomeId.Swamp]).ToHashSet();
        foreach (int i in Inside(Map).Where(i => forest.Contains(Map.LandId![i])))
            Assert.False(other.Contains(Map.LandId![i + 1]) || other.Contains(Map.LandId[i + Map.Width]), $"bare edge at {i % Map.Width},{i / Map.Width}");
    }

    [Fact]
    public void RoadHeightRunsLevelOverWaterAndNeverJumps()
    {
        var ir = TestWorld.Map();
        var cells = RoadPass.Cells(TestWorld.Roads()[0].Path);
        Assert.Equal(71, cells.Count);
        var z = RoadPass.Profile(ir, cells, 6, 2);
        Assert.All(z, v => Assert.InRange(v, 0, 6));
        Assert.All(z.Zip(z.Skip(1)), p => Assert.InRange(Math.Abs(p.First - p.Second), 0, 2));
    }

    [Fact]
    public void TheCheckerLowersACliffNobodyCanWalk()
    {
        var ir = TestWorld.Map();
        ir.EnsureField(IrFields.LandId);
        int peak = ir.Index(64, 64);
        ir.Height_Z![peak] = 100;
        new Validation.Rules.StepRule().Check(ir, new Validation.MapCheckParams(), new PassReport { PassName = "test" });
        Assert.InRange(ir.Height_Z[peak], 0, 20);
    }

    [Fact]
    public void BanksRiseGentlyFromARiver()
    {
        var ir = TestWorld.Map();
        int bank = ir.Index(82, 66);
        ir.Height_Z![bank] = 60;
        new Validation.Rules.RiverBankRule().Check(ir, new Validation.MapCheckParams { BankStep = 4 }, new PassReport { PassName = "test" });
        Assert.InRange(ir.Height_Z[bank], ir.OceanZ, ir.OceanZ + 8);
    }
}
