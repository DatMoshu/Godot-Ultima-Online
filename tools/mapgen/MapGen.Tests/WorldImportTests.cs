using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CentrED.MapGen.Data;
using CentrED.MapGen.IR;
using CentrED.MapGen.Passes.Terrain;
using CentrED.MapGen.Pipeline;
using CentrED.MapGen.World;
using CentrED.Network;

namespace CentrED.MapGen.Tests;

public class WorldImportTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "guo-world-import-tests", Guid.NewGuid().ToString("N"));
    public WorldImportTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, recursive: true); } catch (IOException) { } }

    private static string Sha(byte[] b) => Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant();

    /// <summary>Writes a small world folder: a w x h grid, every raster given as bytes, optional records.</summary>
    private string WriteWorld(int w, int h, string[] biomeVocab, byte[] biome, short[] height,
        byte[]? water = null, byte[]? depth = null, string? networks = null, string? places = null,
        Action<SortedDictionary<string, object?>>? tweak = null)
    {
        string dir = Path.Combine(_root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, "rasters"));
        var layers = new SortedDictionary<string, object?>();
        void Raster(string name, string dtype, byte[] payload)
        {
            string file = $"rasters/{name}.bin";
            File.WriteAllBytes(Path.Combine(dir, file), payload);
            layers[$"rasters.{name}"] = new SortedDictionary<string, object?>
                { ["file"] = file, ["dtype"] = dtype, ["shape"] = new[] { h, w }, ["sha256"] = Sha(payload), ["written_by"] = "test" };
        }
        void Record(string name, string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            File.WriteAllBytes(Path.Combine(dir, name + ".json"), bytes);
            layers[name] = new SortedDictionary<string, object?> { ["file"] = name + ".json", ["sha256"] = Sha(bytes), ["written_by"] = "test" };
        }
        var hb = new byte[height.Length * 2];
        for (int i = 0; i < height.Length; i++) BitConverter.GetBytes(height[i]).CopyTo(hb, i * 2);
        Raster("height", "i2", hb);
        Raster("biome", "u1", biome);
        if (water != null) Raster("water", "u1", water);
        if (depth != null) Raster("water_depth", "u1", depth);
        if (networks != null) Record("networks", networks);
        if (places != null) Record("places", places);
        var manifest = new SortedDictionary<string, object?>
        {
            ["schema"] = "uomap.world/1", ["name"] = "Test", ["seed"] = "99", ["size"] = new[] { w, h }, ["origin"] = new[] { 0, 0 },
            ["sea_level"] = 0,
            ["vocab"] = new SortedDictionary<string, object?>
            {
                ["biome"] = biomeVocab, ["water"] = WorldVocab.Water, ["network_class"] = WorldVocab.NetworkClass,
            },
            ["layers"] = layers,
        };
        tweak?.Invoke(manifest);
        File.WriteAllText(Path.Combine(dir, "world.json"), JsonSerializer.Serialize(manifest));
        return dir;
    }

    private static T[] Fill<T>(int n, T v) { var a = new T[n]; Array.Fill(a, v); return a; }

    [Fact]
    public void BiomeNamesMapBySnakeCaseReverseAndAlias()
    {
        var vocab = new[] { "grassland", "deep_water", "woodland", "highland", "high_mountain" };
        var biome = new byte[] { 0, 1, 2, 3, 4, 0, 0, 0, 0 };
        var dir = WriteWorld(3, 3, vocab, biome, Fill<short>(9, 5));
        var aliases = BiomeAliases.Parse("{\"schema\":\"guo.mapgen.biome-aliases/1\",\"aliases\":{\"woodland\":\"forest\",\"highland\":\"mountain\"}}");
        var w = WorldImporter.Load(dir, aliases);
        Assert.Equal((byte)BiomeId.Grassland, w.Biome[0]);
        Assert.Equal((byte)BiomeId.DeepWater, w.Biome[1]);
        Assert.Equal((byte)BiomeId.Forest, w.Biome[2]);
        Assert.Equal((byte)BiomeId.Mountain, w.Biome[3]);
        Assert.Equal((byte)BiomeId.HighMountain, w.Biome[4]);
        Assert.Equal("forest", w.AliasesUsed["woodland"]);
        Assert.Equal("mountain", w.AliasesUsed["highland"]);
        Assert.Equal(2, w.AliasesUsed.Count);
    }

    [Fact]
    public void RepoAliasTableCoversTheTinyWorldVocabulary()
    {
        var aliases = BiomeAliases.LoadDefault();
        Assert.True(aliases.TryGet("woodland", out var f)); Assert.Equal("forest", f);
        Assert.True(aliases.TryGet("highland", out var m)); Assert.Equal("mountain", m);
        Assert.Throws<InvalidDataException>(() =>
            BiomeAliases.Parse("{\"schema\":\"guo.mapgen.biome-aliases/1\",\"aliases\":{\"x\":\"not_a_biome\"}}"));
    }

    [Fact]
    public void UnknownBiomeNamesAreAnErrorThatListsThem()
    {
        var dir = WriteWorld(2, 2, new[] { "grassland", "moonscape", "glitter" }, new byte[] { 0, 1, 2, 1 }, Fill<short>(4, 0));
        var ex = Assert.Throws<WorldImportException>(() => WorldImporter.Load(dir, BiomeAliases.Empty));
        Assert.Contains("moonscape (2 cells)", ex.Message);
        Assert.Contains("glitter (1 cells)", ex.Message);
        Assert.DoesNotContain("grassland (", ex.Message);
    }

    [Fact]
    public void UnknownButUnusedBiomeNameOnlyWarns()
    {
        var dir = WriteWorld(2, 2, new[] { "grassland", "moonscape" }, new byte[] { 0, 0, 0, 0 }, Fill<short>(4, 0));
        var w = WorldImporter.Load(dir, BiomeAliases.Empty);
        Assert.Contains(w.Warnings, s => s.Contains("moonscape"));
    }

    [Fact]
    public void HeightOutsideSbyteIsClampedWithAWarning()
    {
        var height = new short[] { -300, -128, 0, 127, 128, 500, 5, 6, 7 };
        var dir = WriteWorld(3, 3, new[] { "grassland" }, new byte[9], height);
        var w = WorldImporter.Load(dir);
        Assert.Equal(3, w.HeightClamped);
        Assert.Equal(new sbyte[] { -128, -128, 0, 127, 127, 127, 5, 6, 7 }, w.HeightZ);
        Assert.Contains(w.Warnings, s => s.Contains("3 of 9") && s.Contains("-300..500"));
    }

    [Fact]
    public void ChangedLayerFileIsADigestMismatch()
    {
        var dir = WriteWorld(2, 2, new[] { "grassland", "forest" }, new byte[4], Fill<short>(4, 1));
        Assert.NotNull(WorldImporter.Load(dir));
        File.WriteAllBytes(Path.Combine(dir, "rasters", "biome.bin"), new byte[] { 0, 0, 0, 1 });
        var ex = Assert.Throws<WorldImportException>(() => WorldImporter.Load(dir));
        Assert.Contains("rasters.biome", ex.Message);
        Assert.Contains("digest mismatch", ex.Message);
    }

    [Fact]
    public void MissingHeightAndWrongShapeAreErrors()
    {
        var dir = WriteWorld(2, 2, new[] { "grassland" }, new byte[4], Fill<short>(4, 1), tweak: m =>
            ((SortedDictionary<string, object?>)((SortedDictionary<string, object?>)m["layers"]!)["rasters.biome"]!)["shape"] = new[] { 3, 3 });
        var ex = Assert.Throws<WorldImportException>(() => WorldImporter.Load(dir));
        Assert.Contains("rasters.biome", ex.Message);
        Assert.Contains("shape", ex.Message);

        var noHeight = WriteWorld(2, 2, new[] { "grassland" }, new byte[4], Fill<short>(4, 1), tweak: m =>
            ((SortedDictionary<string, object?>)m["layers"]!).Remove("rasters.height"));
        Assert.Contains("rasters.height", Assert.Throws<WorldImportException>(() => WorldImporter.Load(noHeight)).Message);
    }

    [Fact]
    public void WaterRasterMakesWaterBiomes()
    {
        // grassland everywhere; water: ocean deep, ocean shallow, lake, river, shore, none
        var water = new byte[] { 1, 1, 2, 3, 4, 0 };
        var depth = new byte[] { 20, 3, 4, 2, 0, 0 };
        var dir = WriteWorld(3, 2, new[] { "grassland" }, new byte[6], new short[] { -20, -3, -4, -2, 0, 5 }, water, depth);
        var w = WorldImporter.Load(dir);
        Assert.Equal(new[] { BiomeId.DeepWater, BiomeId.ShallowWater, BiomeId.River, BiomeId.River, BiomeId.Beach, BiomeId.Grassland },
            w.Biome.Select(b => (BiomeId)b).ToArray());
        Assert.Equal(5, w.WaterBiomesAssigned);
    }

    [Fact]
    public void WaterBiomeAlreadyInRasterIsKept()
    {
        var dir = WriteWorld(2, 1, new[] { "grassland", "shallow_water" }, new byte[] { 1, 0 }, new short[] { -2, 2 },
            water: new byte[] { 1, 0 }, depth: new byte[] { 20, 0 });
        var w = WorldImporter.Load(dir);
        Assert.Equal((byte)BiomeId.ShallowWater, w.Biome[0]); // not promoted to DeepWater: the biome already says water
        Assert.Equal(0, w.WaterBiomesAssigned);
    }

    [Fact]
    public void NetworksAndPlacesBecomeRiversRoadsAndPois()
    {
        string net = "{\"schema\":\"uomap.networks/1\",\"nodes\":[],\"edges\":[" +
            "{\"id\":\"river:0\",\"class\":\"river\",\"from\":\"a\",\"to\":\"b\",\"width\":1,\"flow\":2.5,\"path\":[[0,0],[1,1],[2,2]]}," +
            "{\"id\":\"road:0\",\"class\":\"trail\",\"from\":\"a\",\"to\":\"b\",\"width\":1,\"path\":[[0,3],[3,3]]}," +
            "{\"id\":\"road:1\",\"class\":\"road\",\"from\":\"a\",\"to\":\"b\",\"width\":1,\"path\":[[0,0],[40,40]]}]}";
        string places = "{\"schema\":\"uomap.places/1\",\"places\":[" +
            "{\"id\":\"place:7\",\"kind\":\"settlement\",\"x\":2,\"y\":2,\"tags\":[\"port\"],\"boundary\":[[1,1],[3,1],[3,3],[1,3],[1,1]],\"gates\":[{\"x\":3,\"y\":2,\"edge\":\"road:0\"}]}," +
            "{\"id\":\"place:8\",\"kind\":\"shrine\",\"x\":0,\"y\":1}]}";
        var dir = WriteWorld(4, 4, new[] { "grassland" }, new byte[16], Fill<short>(16, 4), networks: net, places: places);
        var w = WorldImporter.Load(dir);
        Assert.Single(w.Rivers);
        Assert.Equal(3, w.Rivers[0].Path.Count);
        Assert.All(w.Rivers[0].Flow, f => Assert.Equal(2.5f, f));
        Assert.Single(w.Roads);                       // the road leaving the world was dropped
        Assert.Equal(RoadKind.Dirt, w.Roads[0].Kind);
        Assert.Equal(1, w.Roads[0].Width);
        Assert.Contains(w.Warnings, s => s.Contains("1 edges dropped"));
        Assert.Equal(2, w.Pois.Count);
        var town = w.Pois[0];
        Assert.Equal(7, town.Id);
        Assert.Equal(PoiKind.Town, town.Kind);
        Assert.Equal("port", town.Tag);
        Assert.Equal(new RectU16(1, 1, 3, 3), town.Footprint);
        Assert.Equal(((ushort)3, (ushort)2), Assert.Single(town.Gates!));
        Assert.Equal(PoiKind.Shrine, w.Pois[1].Kind);
        Assert.Equal(4, town.Z);

        var summary = WorldImporter.Probe(dir);
        Assert.True(summary.HasRoads);
        Assert.True(summary.HasPlaces);
        Assert.False(summary.HasSlope);
    }

    [Fact]
    public void ClimateIsSynthesisedFromBiomeUnlessTheWorldHasRasters()
    {
        var dir = WriteWorld(2, 1, new[] { "desert", "swamp" }, new byte[] { 0, 1 }, Fill<short>(2, 1));
        var w = WorldImporter.Load(dir);
        Assert.True(w.Moisture[0] < w.Moisture[1]);
        Assert.True(w.Temperature[0] > w.Temperature[1]);
        Assert.False(w.ClimateFromWorld);
        Assert.Contains(w.Notes, s => s.Contains("synthesised"));
    }

    [Fact]
    public void ApplyReplacesNoiseHeightInPlaceAndSkipsTheInventingPasses()
    {
        var steps = DefaultPipeline.Build();
        int noise = steps.FindIndex(s => s.Pass.Name == "Noise Height");
        int count = steps.Count;
        var skipped = WorldImportPass.Apply(steps, "w", null, hasSlope: false, hasRoads: false, hasPlaces: false);

        Assert.Equal(WorldImportPass.PassName, steps[noise].Pass.Name);                    // same slot, so RNG streams do not move
        Assert.Equal(count, steps.Count);
        foreach (var n in new[] { "Hydraulic Erosion", "Moisture & Climate", "Biome Assign", "Mountain Shape", "Biome Altitude Jitter", "River Carve" })
            Assert.False(steps.First(s => s.Pass.Name == n).Enabled, n);
        foreach (var n in new[] { "Slope Derive", "Land ID Resolve", "Auto Coast", "Dig Shore", "Land Transitions", "Slope Re-derive", "Map Validator" })
            Assert.True(steps.First(s => s.Pass.Name == n).Enabled, n);
        foreach (var roadlessPass in new[] { "Road Graph", "Town Roads", "Mountain Path", "Town Sites", "POI Stamps", "Town Stamps" })
            Assert.Contains(skipped, item => item.Pass == roadlessPass);
        Assert.Equal(13, skipped.Count);
        PipelineRunner.Validate(steps);

        // With slope, roads and places in the world, the passes that would invent them also give way.
        steps = DefaultPipeline.Build();
        var more = WorldImportPass.Apply(steps, "w", null, hasSlope: true, hasRoads: true, hasPlaces: true);
        Assert.False(steps.First(s => s.Pass.Name == "Slope Derive").Enabled);
        Assert.False(steps.First(s => s.Pass.Name == "Road Graph").Enabled);
        Assert.False(steps.First(s => s.Pass.Name == "POI Stamps").Enabled);
        Assert.False(steps.First(s => s.Pass.Name == "Mountain Path").Enabled);
        Assert.False(steps.First(s => s.Pass.Name == "Town Roads").Enabled);
        Assert.Equal(7 + 6, more.Count);
        PipelineRunner.Validate(steps);
    }

    [Fact]
    public void PipelineRunsOnAnImportedWorldAndWaterStaysWater()
    {
        // 64x64: a lake in grassland with a forest strip, from a world that has no UO ids at all.
        const int n = 64;
        var biome = new byte[n * n];
        var height = new short[n * n];
        var water = new byte[n * n];
        var depth = new byte[n * n];
        for (int y = 0; y < n; y++)
        for (int x = 0; x < n; x++)
        {
            int i = y * n + x;
            bool lake = x is >= 20 and < 36 && y is >= 20 and < 36;
            bool ocean = x < 6;
            height[i] = (short)(ocean ? -12 : lake ? -3 : 4);
            water[i] = (byte)(ocean ? 1 : lake ? 2 : 0);
            depth[i] = (byte)(ocean ? 12 : lake ? 3 : 0);
            biome[i] = (byte)(x >= 44 ? 1 : 0); // grassland / woodland
        }
        var dir = WriteWorld(n, n, new[] { "grassland", "woodland" }, biome, height, water, depth);
        var warnings = new List<string>();
        var steps = DefaultPipeline.Build();
        string aliases = Path.Combine(_root, "aliases.json");
        File.WriteAllText(aliases, File.ReadAllText(TestRepo.Path(BiomeAliases.DefaultRelativePath)));
        WorldImportPass.Apply(steps, dir, aliases, false, false, false);
        var ir = PipelineFactory.CreateIR(n, n, PipelineFactory.FullScope(n, n), 5, new PipelineDataOptions { BrushesPath = TestRepo.BrushTable }, warnings);
        new PipelineRunner().Run(ir, steps);

        Assert.NotNull(ir.LandId);
        // Water is a water tile, or (stock shores) dug bed at ShoreDigZ under a water static.
        bool Wet(int i) => TileFlags.IsWaterLandId(ir.LandId![i]) || ir.Height_Z![i] == ir.ShoreDigZ;
        Assert.True(Wet(10 * n), $"ocean cell must be a water tile (id {ir.LandId[10 * n]:X}, biome {ir.Biome![10 * n]}, z {ir.Height_Z![10 * n]})");
        Assert.True(Wet(28 * n + 28), "lake centre must be water");
        Assert.False(TileFlags.IsWaterLandId(ir.LandId[50 * n + 50]), "dry land must not be water");
        Assert.Equal((byte)BiomeId.Forest, ir.Biome![50 * n + 50]);
    }
}
