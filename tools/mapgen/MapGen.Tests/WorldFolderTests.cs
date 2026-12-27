using GUO.MapGen.IR;
using GUO.MapGen.World;

namespace GUO.MapGen.Tests;

public class WorldFolderTests
{
    [Fact]
    public void LoadsGroundHeightAndRoads()
    {
        var world = WorldFolder.Load(TestWorld.Folder());
        Assert.Equal((TestWorld.Size, TestWorld.Size, 7L), (world.Width, world.Height, world.Seed));
        Assert.Equal((byte)BiomeId.River, world.Biome[64 * TestWorld.Size + 79]);
        Assert.Equal((byte)BiomeId.Snow, world.Biome[45 * TestWorld.Size + 50]);
        Assert.Equal(-5, world.HeightZ[0]);
        Assert.Equal(new[] { (RoadKind.Paved, 3), (RoadKind.Dirt, 1) }, world.Roads.Select(r => (r.Kind, r.Width)));
    }

    [Fact]
    public void AChangedLayerIsRefused()
    {
        string dir = TestWorld.Folder();
        var bytes = File.ReadAllBytes(Path.Combine(dir, "biome.bin"));
        bytes[0] ^= 1;
        File.WriteAllBytes(Path.Combine(dir, "biome.bin"), bytes);
        Assert.Contains("digest", Assert.Throws<WorldException>(() => WorldFolder.Load(dir)).Message);
    }

    [Theory]
    [InlineData("schema", "other/1", "schema")]
    [InlineData("size", null, "size")]
    [InlineData("vocab", null, "incomplete")]
    public void ABadManifestIsRefused(string key, string? value, string says)
    {
        string dir = TestWorld.Folder(m =>
        {
            if (value is not null) m[key] = value;
            else if (key == "size") m[key] = new[] { 100, 100 };
            else m.Remove(key);
        });
        Assert.Contains(says, Assert.Throws<WorldException>(() => WorldFolder.Load(dir)).Message);
    }

    [Fact]
    public void AnUnknownGroundIsRefused()
    {
        string dir = TestWorld.Folder(m => m["vocab"] = new { biome = BiomeNames.All.Select(n => n == "forest" ? "wood" : n), water = new[] { "none", "ocean", "lake", "river", "shore" } });
        Assert.Contains("wood", Assert.Throws<WorldException>(() => WorldFolder.Load(dir)).Message);
    }

    [Fact]
    public void NotAWorldFolder() => Assert.Throws<WorldException>(() => WorldFolder.Load(Path.GetTempPath()));
}
