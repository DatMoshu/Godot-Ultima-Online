using System.Text.Json;
using CentrED.MapGen.Data;
using CentrED.MapGen.IR;
using CentrED.MapGen.World;
using CentrED.Network;

namespace CentrED.MapGen.Tests;

public class WorldExportTests
{
    private static MaterialMap Table() => MaterialMap.LoadFile(TestRepo.Path(MaterialMap.DefaultRelativePath));

    [Fact]
    public void BiomeVocabularyIsSnakeCaseWithUnassignedFirst()
    {
        var vocab = WorldVocab.Biome();
        Assert.Equal("unassigned", vocab[0]);
        Assert.Equal("deep_water", vocab[(int)BiomeId.DeepWater]);
        Assert.Equal("high_mountain", vocab[(int)BiomeId.HighMountain]);
        Assert.Equal("cave_wall", vocab[(int)BiomeId.CaveWall]);
        Assert.Equal(vocab.Length, vocab.Distinct().Count());
        Assert.All(vocab, n => Assert.Matches("^[a-z][a-z_]*$", n));
        foreach (var b in Enum.GetValues<BiomeId>())
            Assert.Equal(WorldVocab.SnakeCase(b.ToString()), vocab[WorldVocab.BiomeIndex((byte)b)]);
    }

    [Fact]
    public void MaterialTableCoversEveryBiomeWithWorldMaterials()
    {
        var map = Table();
        string Name(BiomeId b) => WorldVocab.Material[map.ForBiome((byte)b)];
        Assert.Equal("sand", Name(BiomeId.Beach));
        Assert.Equal("sand", Name(BiomeId.Desert));
        Assert.Equal("rock", Name(BiomeId.Mountain));
        Assert.Equal("rock", Name(BiomeId.CaveWall));
        Assert.Equal("swamp", Name(BiomeId.Wetland));
        Assert.Equal("snow", Name(BiomeId.Tundra));
        Assert.Equal("forest_floor", Name(BiomeId.DenseForest));
        Assert.Equal("jungle_floor", Name(BiomeId.Jungle));
        Assert.Equal("water_bed", Name(BiomeId.River));
        Assert.Equal("cave_floor", Name(BiomeId.Cave));
        Assert.Equal("lava", Name(BiomeId.Lava));
        Assert.Equal("dirt", WorldVocab.Material[map.ForRoad(RoadKind.Dirt)]);
        Assert.Equal("paved", WorldVocab.Material[map.ForRoad(RoadKind.Cobble)]);
    }

    [Fact]
    public void MaterialTableRejectsMissingBiomeAndUnknownMaterial()
    {
        string Json(string biome, string material) =>
            "{\"schema\":\"guo.mapgen.material-map/1\",\"biome\":{" + biome + "},\"road_kind\":{\"Dirt\":\"dirt\",\"Cobble\":\"paved\",\"Stone\":\"" + material + "\"}}";
        var all = string.Join(",", Enum.GetNames<BiomeId>().Select(n => $"\"{n}\":\"grass\""));
        Assert.Throws<InvalidDataException>(() => MaterialMap.Parse(Json("\"Beach\":\"sand\"", "paved")));
        Assert.Throws<InvalidDataException>(() => MaterialMap.Parse(Json(all, "marble")));
        Assert.Throws<InvalidDataException>(() => MaterialMap.Parse(Json(all + ",\"Nowhere\":\"grass\"", "paved")));
        Assert.NotNull(MaterialMap.Parse(Json(all, "paved")));
    }

    private static GenIR Tiny()
    {
        var ir = new GenIR(16, 16, new RectU16(0, 0, 15, 15), 1);
        ir.EnsureHeight(); ir.EnsureBiome(); ir.EnsureLandId();
        for (int i = 0; i < 256; i++) { ir.Biome![i] = (byte)BiomeId.Grassland; ir.LandId![i] = 0x03; ir.Height_Z![i] = 10; }
        for (int y = 0; y < 16; y++)
        {
            int i = y * 16;           // column x = 0: deep ocean
            ir.Biome![i] = (byte)BiomeId.DeepWater; ir.LandId![i] = 0xA8; ir.Height_Z![i] = -5;
            ir.Biome![i + 1] = (byte)BiomeId.Beach; ir.LandId![i + 1] = 0x16;       // shore candidate
        }
        ir.LandId![5 * 16 + 8] = 0xA9;                                              // pond: land biome, water tile
        ir.Height_Z![5 * 16 + 8] = -3;
        ir.Rivers.Add(MakeRiver((8, 2), (8, 3), (8, 4)));
        foreach (var (x, y) in new[] { (8, 2), (8, 3), (8, 4) }) { ir.Biome![y * 16 + x] = (byte)BiomeId.River; ir.LandId![y * 16 + x] = 0xA8; }
        var road = new RoadSegment { Kind = RoadKind.Cobble };
        road.Path.AddRange(new (ushort, ushort)[] { (3, 10), (6, 10), (6, 13) });
        ir.Roads.Add(road);
        ir.Biome![10 * 16 + 4] = (byte)BiomeId.Road;
        ir.Pois.Add(new PoiStamp(7, PoiKind.Town, 4, 11, 0, Footprint: new RectU16(3, 10, 6, 13), Gates: new (ushort, ushort)[] { (3, 10), (9, 9) }));
        ir.Pois.Add(new PoiStamp(8, PoiKind.ControlPoint, 12, 12, 0));
        return ir;
    }

    private static RiverSegment MakeRiver(params (ushort, ushort)[] path)
    {
        var s = new RiverSegment { SourceId = 1 };
        s.Path.AddRange(path);
        s.Flow.AddRange(new[] { 1f, 4f, 2f });
        return s;
    }

    [Fact]
    public void WaterRasterFollowsBiomeThenLandIdThenShore()
    {
        var d = WorldBuilder.Build(Tiny(), Table());
        Assert.Equal(WorldVocab.WaterOcean, d.RasterWater[0]);
        Assert.Equal(WorldVocab.WaterShore, d.RasterWater[1]);
        Assert.Equal(WorldVocab.WaterLake, d.RasterWater[5 * 16 + 8]);
        Assert.Equal(WorldVocab.WaterRiver, d.RasterWater[3 * 16 + 8]);
        Assert.Equal(WorldVocab.WaterNone, d.RasterWater[10 * 16 + 10]);
        Assert.Equal(5, d.RasterWaterDepth[0]);
        Assert.Equal(0, d.RasterWaterDepth[1]);
        Assert.Equal((byte)Array.IndexOf(WorldVocab.Material, "water_bed"), d.RasterMaterial[0]);
        Assert.Equal((short)-5, d.RasterHeight[0]);
        Assert.Equal(-5, d.HeightMin);
        Assert.Equal(10, d.HeightMax);
        Assert.Equal(15, d.RasterSlope[1]); // computed: |10 - (-5)| to the west neighbour
    }

    [Fact]
    public void NetworksAndPlacesUseStableIdsAndMatchingEndpoints()
    {
        var d = WorldBuilder.Build(Tiny(), Table());
        var text = JsonSerializer.Serialize(d.Networks);
        using var net = JsonDocument.Parse(text);
        var edges = net.RootElement.GetProperty("edges").EnumerateArray().ToList();
        Assert.Equal(new[] { "river:0", "road:0" }, edges.Select(e => e.GetProperty("id").GetString()).ToArray());
        Assert.Equal(4.0, edges[0].GetProperty("flow").GetDouble());
        Assert.Equal("road", edges[1].GetProperty("class").GetString());
        Assert.Equal(WorldVocab.NetRiver, d.RasterNetwork[3 * 16 + 8]);
        Assert.Equal(WorldVocab.NetRoad, d.RasterNetwork[10 * 16 + 5]);
        Assert.Equal((byte)Array.IndexOf(WorldVocab.Material, "paved"), d.RasterMaterial[10 * 16 + 4]);

        using var pl = JsonDocument.Parse(JsonSerializer.Serialize(d.Places));
        var places = pl.RootElement.GetProperty("places").EnumerateArray().ToList();
        Assert.Equal("settlement", places[0].GetProperty("kind").GetString());
        Assert.Equal("landmark", places[1].GetProperty("kind").GetString());
        Assert.Equal(5, places[0].GetProperty("boundary").GetArrayLength());
        var gates = places[0].GetProperty("gates").EnumerateArray().ToList();
        Assert.Single(gates);                       // (9,9) has no road edge and is dropped
        Assert.Equal("road:0", gates[0].GetProperty("edge").GetString());
        Assert.Equal(1, d.DroppedGates);
    }

    [Fact]
    public void ExportContainsNoLandIdsOrStaticIds()
    {
        var d = WorldBuilder.Build(Tiny(), Table());
        // Rasters only reach vocabulary indexes (biome up to 20, material up to 12, water up to 4, network up to 5).
        Assert.True(d.RasterBiome.Max() <= 20 && d.RasterMaterial.Max() <= 12 && d.RasterWater.Max() <= 4 && d.RasterNetwork.Max() <= 5);
    }
}
