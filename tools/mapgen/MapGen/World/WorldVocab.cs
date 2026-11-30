using System.Text;
using System.Text.Json;
using CentrED.MapGen.Data;
using CentrED.MapGen.IR;

namespace CentrED.MapGen.World;

/// <summary>
/// The name tables of a <c>uomap.world/1</c> folder (docs/data_formats.md, section 1). Arrays store indexes
/// into these lists; no engine tile id ever reaches them.
/// </summary>
public static class WorldVocab
{
    public static readonly string[] Water = { "none", "ocean", "lake", "river", "shore" };
    public static readonly string[] Material =
        { "grass", "sand", "rock", "forest_floor", "swamp", "snow", "paved", "dirt", "jungle_floor", "water_bed", "cave_floor", "lava", "void" };
    public static readonly string[] NetworkClass = { "none", "river", "stream", "road", "street", "trail" };
    public static readonly string[] PlaceKind = { "settlement", "harbour", "ruin", "camp", "shrine", "dungeon_entrance", "landmark" };
    public static readonly string[] ParcelUse = { "house", "shop", "civic", "park", "yard", "quay" };

    public const byte WaterNone = 0, WaterOcean = 1, WaterLake = 2, WaterRiver = 3, WaterShore = 4;
    public const byte NetRiver = 1, NetRoad = 3, NetStreet = 4, NetTrail = 5;

    /// <summary>Lowercase snake_case of an enum name: DeepWater becomes deep_water.</summary>
    public static string SnakeCase(string name)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i];
            if (char.IsUpper(c) && i > 0) sb.Append('_');
            sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString();
    }

    /// <summary>The biome vocabulary, indexed by BiomeId value (Unassigned first). Gaps would be named biome_N.</summary>
    public static string[] Biome()
    {
        int max = Enum.GetValues<BiomeId>().Max(b => (int)b);
        var names = new string[max + 1];
        for (int i = 0; i <= max; i++) names[i] = $"biome_{i}";
        foreach (var b in Enum.GetValues<BiomeId>()) names[(int)b] = SnakeCase(b.ToString());
        return names;
    }

    /// <summary>The index into <see cref="Biome"/> of an engine biome byte (identity today; kept as the one place that maps).</summary>
    public static byte BiomeIndex(byte engineBiome) => engineBiome;

    public static string PlaceKindName(PoiKind kind) => kind switch
    {
        PoiKind.Town => "settlement",
        PoiKind.DungeonEntrance => "dungeon_entrance",
        PoiKind.Ruin => "ruin",
        PoiKind.Camp => "camp",
        PoiKind.Shrine => "shrine",
        PoiKind.ControlPoint => "landmark",
        _ => "landmark",
    };
}

/// <summary>
/// Biome name to base material, read from tools/mapgen/MapGen/presets/material-map.json so the mapping is data,
/// not code. Every BiomeId must be listed and every material must be in <see cref="WorldVocab.Material"/>.
/// </summary>
public sealed class MaterialMap
{
    public const string DefaultRelativePath = "tools/mapgen/MapGen/presets/material-map.json";

    private readonly byte[] _byBiome;   // BiomeId value -> material index
    private readonly byte[] _byRoadKind; // RoadKind value -> material index

    private MaterialMap(byte[] byBiome, byte[] byRoadKind) { _byBiome = byBiome; _byRoadKind = byRoadKind; }

    public byte ForBiome(byte biome) => biome < _byBiome.Length ? _byBiome[biome] : _byBiome[(int)BiomeId.Unassigned];
    public byte ForRoad(RoadKind kind) => (int)kind < _byRoadKind.Length ? _byRoadKind[(int)kind] : _byBiome[(int)BiomeId.Road];

    public static MaterialMap LoadDefault() => LoadFile(RepoRootResolver.Resolve(DefaultRelativePath));

    public static MaterialMap LoadFile(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException($"material map not found: {path}");
        return Parse(File.ReadAllText(path));
    }

    public static MaterialMap Parse(string jsonText)
    {
        using var doc = JsonDocument.Parse(jsonText);
        var root = doc.RootElement;
        if (!root.TryGetProperty("schema", out var schema) || schema.GetString() != "guo.mapgen.material-map/1")
            throw new InvalidDataException("material map: expected schema guo.mapgen.material-map/1");
        int Material(string name, string where)
        {
            int i = Array.IndexOf(WorldVocab.Material, name);
            if (i < 0) throw new InvalidDataException($"material map: '{name}' ({where}) is not a world material");
            return i;
        }
        var biomes = root.GetProperty("biome");
        var byBiome = new byte[Enum.GetValues<BiomeId>().Max(b => (int)b) + 1];
        int fallback = root.TryGetProperty("default_material", out var d) ? Material(d.GetString() ?? "", "default_material") : Material("grass", "default");
        Array.Fill(byBiome, (byte)fallback);
        foreach (var b in Enum.GetValues<BiomeId>())
        {
            if (!biomes.TryGetProperty(b.ToString(), out var m))
                throw new InvalidDataException($"material map: biome {b} has no entry");
            byBiome[(int)b] = (byte)Material(m.GetString() ?? "", $"biome {b}");
        }
        foreach (var prop in biomes.EnumerateObject())
            if (!Enum.TryParse<BiomeId>(prop.Name, out _))
                throw new InvalidDataException($"material map: unknown biome '{prop.Name}'");
        var roads = root.GetProperty("road_kind");
        var byRoad = new byte[Enum.GetValues<RoadKind>().Max(k => (int)k) + 1];
        foreach (var k in Enum.GetValues<RoadKind>())
        {
            if (!roads.TryGetProperty(k.ToString(), out var m))
                throw new InvalidDataException($"material map: road kind {k} has no entry");
            byRoad[(int)k] = (byte)Material(m.GetString() ?? "", $"road kind {k}");
        }
        return new MaterialMap(byBiome, byRoad);
    }
}
