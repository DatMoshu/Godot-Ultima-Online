using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using GUO.MapGen.Data;
using GUO.MapGen.IR;

namespace GUO.MapGen.World;

/// <summary>A world folder cannot be used: the message names the file, layer or value that is wrong.</summary>
public sealed class WorldException(string message) : Exception(message);

/// <summary>
/// Reads a <c>guo.world/1</c> folder (docs/data_formats.md §26): plain rasters and road lines with names, no tile
/// numbers. Every file is checked against the digest world.json records for it.
/// </summary>
public sealed class WorldFolder
{
    public const string Schema = "guo.world/1", ManifestFile = "world.json";
    public const int MaxWidth = 7168, MaxHeight = 4096;

    public required string Name { get; init; }
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required long Seed { get; init; }
    public required int SeaLevel { get; init; }
    public required sbyte[] HeightZ { get; init; }
    public required byte[] Biome { get; init; }
    public required List<RoadSegment> Roads { get; init; }
    public List<string> Notes { get; } = new();

    public GenIR ToMap(TileCatalogue tiles)
    {
        var ir = new GenIR((ushort)Width, (ushort)Height, unchecked((ulong)Seed), tiles) { SeaLevelZ = SeaLevel, Height_Z = HeightZ, Biome = Biome };
        ir.Roads.AddRange(Roads);
        return ir;
    }

    public static WorldFolder Load(string dir)
    {
        string manifest = Path.Combine(dir, ManifestFile);
        if (!File.Exists(manifest)) throw new WorldException($"not a world folder (no {ManifestFile}): {dir}");
        JsonDocument doc;
        try { doc = JsonDocument.Parse(File.ReadAllBytes(manifest)); }
        catch (JsonException e) { throw new WorldException($"{ManifestFile} is not valid JSON ({e.Message})"); }
        using (doc)
        {
            try { return Read(dir, doc.RootElement); }
            catch (Exception e) when (e is KeyNotFoundException or InvalidOperationException or FormatException) { throw new WorldException($"{ManifestFile} is incomplete: {e.Message}"); }
        }
    }

    private static WorldFolder Read(string dir, JsonElement m)
    {
        if (!m.TryGetProperty("schema", out var schema) || schema.GetString() != Schema) throw new WorldException($"{ManifestFile}: expected schema {Schema}");
        int w = m.GetProperty("size")[0].GetInt32(), h = m.GetProperty("size")[1].GetInt32(), n = w * h;
        if (w % 8 != 0 || h % 8 != 0 || w < 64 || h < 64 || w > MaxWidth || h > MaxHeight)
            throw new WorldException($"size {w}x{h}: both sides must be multiples of 8, from 64x64 to {MaxWidth}x{MaxHeight}");
        int sea = m.GetProperty("sea_level").GetInt32();
        var layers = m.GetProperty("layers");

        byte[] File_(string name, string? dtype)
        {
            if (!layers.TryGetProperty(name, out var layer)) throw new WorldException($"the world has no layer {name}");
            string file = layer.GetProperty("file").GetString()!, path = Path.GetFullPath(Path.Combine(dir, file));
            if (!path.StartsWith(Path.GetFullPath(dir) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new WorldException($"layer {name}: file is outside the world folder");
            if (!File.Exists(path)) throw new WorldException($"layer {name}: file missing: {file}");
            var bytes = File.ReadAllBytes(path);
            if (!Convert.ToHexString(SHA256.HashData(bytes)).Equals(layer.GetProperty("sha256").GetString(), StringComparison.OrdinalIgnoreCase))
                throw new WorldException($"layer {name}: {file} was changed after the world was written (digest mismatch)");
            if (dtype is null) return bytes;
            var shape = layer.GetProperty("shape");
            if (layer.GetProperty("dtype").GetString() != dtype || shape.GetArrayLength() != 2 || shape[0].GetInt32() != h || shape[1].GetInt32() != w || bytes.Length != n * (dtype == "i2" ? 2 : 1))
                throw new WorldException($"layer {name}: expected {dtype} [{h},{w}]");
            return bytes;
        }

        var rawHeight = File_("rasters.height", "i2");
        var z = new sbyte[n];
        int clamped = 0;
        for (int i = 0; i < n; i++)
        {
            int v = BitConverter.ToInt16(rawHeight, i * 2), c = Math.Clamp(v, (int)sbyte.MinValue, sbyte.MaxValue);
            if (v != c) clamped++;
            z[i] = (sbyte)c;
        }

        var ground = File_("rasters.biome", "u1");
        var names = m.GetProperty("vocab").GetProperty("biome").EnumerateArray().Select(e => e.GetString()!).ToArray();
        var ids = names.Select(name => BiomeNames.TryParse(name, out var id) ? (int)id : -1).ToArray();
        var biome = new byte[n];
        for (int i = 0; i < n; i++)
        {
            if (ground[i] >= names.Length) throw new WorldException($"rasters.biome holds {ground[i]}, but vocab.biome has only {names.Length} names");
            int id = ids[ground[i]];
            if (id < 0) throw new WorldException($"rasters.biome uses '{names[ground[i]]}', which is not one of: {string.Join(", ", BiomeNames.All)}");
            biome[i] = (byte)id;
        }

        // The water layer decides what is water. The sea keeps its two depths; rivers and lakes are fresh water.
        var water = File_("rasters.water", "u1");
        var wet = m.GetProperty("vocab").GetProperty("water").EnumerateArray().Select(e => e.GetString()!).ToArray();
        int ocean = Array.IndexOf(wet, "ocean"), lake = Array.IndexOf(wet, "lake"), river = Array.IndexOf(wet, "river");
        for (int i = 0; i < n; i++)
        {
            bool isWater = (BiomeId)biome[i] is BiomeId.DeepWater or BiomeId.ShallowWater or BiomeId.River;
            if (water[i] == ocean && !isWater) biome[i] = (byte)BiomeId.ShallowWater;
            else if (water[i] == lake || water[i] == river) biome[i] = (byte)BiomeId.River;
        }

        var world = new WorldFolder
        {
            Name = m.GetProperty("name").GetString()!, Width = w, Height = h, SeaLevel = sea, HeightZ = z, Biome = biome, Roads = new(),
            Seed = long.Parse(m.GetProperty("seed").ToString(), CultureInfo.InvariantCulture),
        };
        if (clamped > 0) world.Notes.Add($"{clamped} heights outside -128..127 were clamped");
        if (!layers.TryGetProperty("networks", out _)) return world;
        using var net = JsonDocument.Parse(File_("networks", null));
        foreach (var e in net.RootElement.GetProperty("edges").EnumerateArray())
        {
            string cls = e.GetProperty("class").GetString()!;
            if (cls is not ("road" or "trail" or "yard")) continue;
            var road = new RoadSegment { Kind = cls == "road" ? RoadKind.Paved : RoadKind.Dirt, Width = e.TryGetProperty("width", out var width) ? (int)Math.Round(width.GetDouble()) : 3 };
            foreach (var p in e.GetProperty("path").EnumerateArray())
            {
                int x = (int)Math.Round(p[0].GetDouble()), y = (int)Math.Round(p[1].GetDouble());
                if ((uint)x >= (uint)w || (uint)y >= (uint)h) throw new WorldException($"networks: a {cls} leaves the map at {x},{y}");
                if (road.Path.Count == 0 || road.Path[^1] != ((ushort)x, (ushort)y)) road.Path.Add(((ushort)x, (ushort)y));
            }
            if (road.Path.Count > 1) world.Roads.Add(road);
        }
        return world;
    }
}
