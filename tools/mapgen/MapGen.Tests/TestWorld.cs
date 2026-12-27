using System.Security.Cryptography;
using System.Text.Json;
using GUO.MapGen.Data;
using GUO.MapGen.IR;
using GUO.MapGen.Pipeline;
using GUO.MapGen.World;

namespace GUO.MapGen.Tests;

/// <summary>A small hand-made world: an island with every kind of ground, a river, and two crossing roads.</summary>
internal static class TestWorld
{
    private static readonly List<string> Folders = new();

    static TestWorld() => AppDomain.CurrentDomain.ProcessExit += (_, _) =>
    {
        foreach (string dir in Folders)
            try { Directory.Delete(dir, true); } catch (IOException) { }
    };

    /// <summary>A new folder that goes when the tests end.</summary>
    public static string TempFolder(string prefix)
    {
        string dir = Directory.CreateTempSubdirectory(prefix).FullName;
        lock (Folders) Folders.Add(dir);
        return dir;
    }

    public const int Size = 128;

    public static BiomeId GroundAt(int x, int y)
    {
        double d = Math.Sqrt((x - 64) * (x - 64) + (y - 64) * (y - 64));
        if (d > 50) return d > 56 ? BiomeId.DeepWater : BiomeId.ShallowWater;
        if (x is >= 78 and <= 80) return BiomeId.River;
        if (d > 47) return BiomeId.Beach;
        if (x < 40) return BiomeId.Jungle;
        if (x < 58 && y < 50) return BiomeId.Snow;
        if (x < 58 && y > 80) return BiomeId.Swamp;
        if (x > 86 && y < 60) return BiomeId.Mountain;
        return y > 70 ? BiomeId.Forest : BiomeId.Grassland;
    }

    public static int HeightAt(int x, int y) => GroundAt(x, y) switch
    {
        BiomeId.DeepWater or BiomeId.ShallowWater or BiomeId.River => -5,
        BiomeId.Mountain => 24 + (x + y) % 5,
        BiomeId.Beach => 0,
        _ => 2 + x / 40,
    };

    public static List<RoadSegment> Roads()
    {
        var paved = new RoadSegment { Kind = RoadKind.Paved, Width = 3 };
        var trail = new RoadSegment { Kind = RoadKind.Dirt, Width = 1 };
        for (int x = 30; x <= 100; x += 10) paved.Path.Add(((ushort)x, 66));
        trail.Path.Add((64, 30));
        trail.Path.Add((64, 100));
        return new() { paved, trail };
    }

    public static GenIR Map(ulong seed = 7)
    {
        var ir = new GenIR(Size, Size, seed, TileCatalogue.Default) { SeaLevelZ = 0 };
        ir.EnsureField(IrFields.Height | IrFields.Biome);
        for (int i = 0; i < ir.TileCount; i++)
        {
            ir.Biome![i] = (byte)GroundAt(i % Size, i / Size);
            ir.Height_Z![i] = (sbyte)HeightAt(i % Size, i / Size);
        }
        ir.Roads.AddRange(Roads());
        return ir;
    }

    public static GenIR Finished(ulong seed = 7)
    {
        var ir = Map(seed);
        TilePipeline.Run(ir, TilePipeline.Build());
        return ir;
    }

    /// <summary>The same world as a guo.world/1 folder.</summary>
    public static string Folder(Action<Dictionary<string, object>>? change = null)
    {
        string dir = TempFolder("guo-world-");
        var names = BiomeNames.All.ToArray();
        int n = Size * Size;
        var height = new byte[n * 2];
        var ground = new byte[n];
        var water = new byte[n];
        for (int i = 0; i < n; i++)
        {
            var b = GroundAt(i % Size, i / Size);
            BitConverter.TryWriteBytes(height.AsSpan(i * 2), (short)HeightAt(i % Size, i / Size));
            ground[i] = (byte)Array.IndexOf(names, BiomeNames.Of(b));
            water[i] = b switch { BiomeId.DeepWater or BiomeId.ShallowWater => 1, BiomeId.River => 3, _ => 0 };
        }
        var layers = new Dictionary<string, object>();
        void Put(string layer, string file, byte[] data, string? dtype)
        {
            File.WriteAllBytes(Path.Combine(dir, file), data);
            string sha = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
            layers[layer] = dtype is null ? new { file, sha256 = sha } : new { file, sha256 = sha, dtype, shape = new[] { Size, Size } };
        }
        Put("rasters.height", "height.bin", height, "i2");
        Put("rasters.biome", "biome.bin", ground, "u1");
        Put("rasters.water", "water.bin", water, "u1");
        Put("networks", "networks.json", JsonSerializer.SerializeToUtf8Bytes(new
        {
            nodes = Array.Empty<object>(),
            edges = Roads().Select(r => new { @class = r.Kind == RoadKind.Dirt ? "trail" : "road", width = r.Width, path = r.Path.Select(p => new[] { (int)p.X, (int)p.Y }) }),
        }), null);
        var manifest = new Dictionary<string, object>
        {
            ["schema"] = WorldFolder.Schema, ["name"] = "test", ["seed"] = "7", ["size"] = new[] { Size, Size }, ["sea_level"] = 0,
            ["vocab"] = new { biome = names, water = new[] { "none", "ocean", "lake", "river", "shore" } }, ["layers"] = layers,
        };
        change?.Invoke(manifest);
        File.WriteAllText(Path.Combine(dir, WorldFolder.ManifestFile), JsonSerializer.Serialize(manifest));
        return dir;
    }
}
