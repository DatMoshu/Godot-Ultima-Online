using System.Globalization;
using System.Text.Json.Nodes;
using GUO.MapGen.IR;

namespace GUO.MapGen.Data;

/// <summary>
/// The one file that ties plain names ("grass", "shore corner", "boulder") to the client's tile numbers:
/// <c>uo-tiles.json</c>, format <c>guo.mapgen.tiles/1</c> (docs/data_formats.md §26). Everything before the
/// tile step works on names only, so another tile set is another copy of this file.
/// </summary>
public sealed class TileCatalogue
{
    public const string Format = "guo.mapgen.tiles/1";
    public const string FileName = "uo-tiles.json";

    public required GroundTiles Ground { get; init; }
    public required EdgeTable Edges { get; init; }
    public required PlantTable Plants { get; init; }
    public required WaterTiles Water { get; init; }
    public required RockTiles Rock { get; init; }

    private static readonly Lazy<TileCatalogue> Shared = new(() => Load(Path.Combine(AppContext.BaseDirectory, FileName)));

    /// <summary>The committed table, copied beside the program by the build.</summary>
    public static TileCatalogue Default => Shared.Value;

    public static TileCatalogue Load(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException($"tile table not found: {path}", path);
        return Parse(JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? throw new InvalidDataException($"{path}: not a JSON object"), path);
    }

    public static TileCatalogue Parse(JsonObject doc, string where = FileName)
    {
        if ((string?)doc["format"] != Format) throw new InvalidDataException($"{where}: format is not {Format}");
        JsonObject Section(string name) => doc[name] as JsonObject ?? throw new InvalidDataException($"{where}: no '{name}' section");
        return new TileCatalogue
        {
            Ground = GroundTiles.Parse(Section("ground"), $"{where}: ground"),
            Edges = EdgeTable.Parse(Section("edges"), $"{where}: edges"),
            Plants = PlantTable.Parse(Section("plants"), $"{where}: plants"),
            Water = WaterTiles.Parse(Section("water"), $"{where}: water"),
            Rock = RockTiles.Parse(Section("rock"), $"{where}: rock"),
        };
    }

    internal static ushort Id(JsonNode? e, string at, int limit = 0xFFFF)
    {
        if (e is JsonValue v && v.TryGetValue(out string? text) && text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            && ushort.TryParse(text.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var id) && id > 0 && id <= limit)
            return id;
        throw new InvalidDataException($"{at}: '{e?.ToJsonString()}' is not a tile number 0x0001-0x{limit:X4}");
    }

    internal static ushort[] Ids(JsonNode? e, string at, int limit = 0xFFFF) =>
        e is JsonArray a && a.Count > 0 ? a.Select(x => Id(x, at, limit)).ToArray() : throw new InvalidDataException($"{at}: not a list of tile numbers");

    /// <summary>True for each of these numbers, false for every other.</summary>
    internal static bool[] Table(IEnumerable<ushort> ids)
    {
        var table = new bool[0x10000];
        foreach (ushort id in ids) table[id] = true;
        return table;
    }

    internal static BiomeId Biome(string? name, string at) =>
        BiomeNames.TryParse(name, out var id) ? id : throw new InvalidDataException($"{at}: unknown ground name '{name}'");
}

/// <summary>Plain land tiles per ground type, and the two road surfaces.</summary>
public sealed class GroundTiles
{
    public const int LandLimit = 0x3FFF;
    public Dictionary<BiomeId, ushort[]> Land { get; } = new();
    public ushort[] Water { get; private set; } = Array.Empty<ushort>();
    /// <summary>For every tile number: is it one of <see cref="Water"/>?</summary>
    public bool[] IsWater { get; private set; } = Array.Empty<bool>();
    public ushort[] Dirt { get; private set; } = Array.Empty<ushort>();
    public ushort[] Paved { get; private set; } = Array.Empty<ushort>();

    internal static GroundTiles Parse(JsonObject o, string at)
    {
        var t = new GroundTiles
        {
            Water = TileCatalogue.Ids(o["open_water"], $"{at}.open_water", LandLimit),
            Dirt = TileCatalogue.Ids(o["dirt_road"], $"{at}.dirt_road", LandLimit),
            Paved = TileCatalogue.Ids(o["paved_road"], $"{at}.paved_road", LandLimit),
        };
        t.IsWater = TileCatalogue.Table(t.Water);
        foreach (var (name, ids) in o["land"] as JsonObject ?? throw new InvalidDataException($"{at}: no land"))
            t.Land[TileCatalogue.Biome(name, $"{at}.land")] = TileCatalogue.Ids(ids, $"{at}.land.{name}", LandLimit);
        foreach (var b in new[] { BiomeId.DeepWater, BiomeId.ShallowWater, BiomeId.River }) t.Land.TryAdd(b, t.Water);
        return t;
    }
}

/// <summary>The dug bed under the shore, the water surface laid over it, and the foam along the water's edge.</summary>
public sealed class WaterTiles
{
    public ushort[][] Bed { get; private set; } = Array.Empty<ushort[]>();
    public ushort DeepBed { get; private set; }
    public ushort[] Surface { get; private set; } = Array.Empty<ushort>();
    public ushort[] BedDecor { get; private set; } = Array.Empty<ushort>();
    /// <summary>Foam piece per edge shape name (EdgeShapes).</summary>
    public Dictionary<string, ushort[]> Foam { get; } = new(StringComparer.OrdinalIgnoreCase);

    internal static WaterTiles Parse(JsonObject o, string at)
    {
        var t = new WaterTiles
        {
            Bed = (o["bed_rings"] as JsonArray ?? throw new InvalidDataException($"{at}: no bed_rings")).Select(r => TileCatalogue.Ids(r, $"{at}.bed_rings", GroundTiles.LandLimit)).ToArray(),
            DeepBed = TileCatalogue.Id(o["deep_bed"], $"{at}.deep_bed", GroundTiles.LandLimit),
            Surface = TileCatalogue.Ids(o["surface"], $"{at}.surface"),
            BedDecor = TileCatalogue.Ids(o["bed_decor"], $"{at}.bed_decor"),
        };
        if (t.Bed.Length != 2) throw new InvalidDataException($"{at}: bed_rings needs two lists");
        foreach (var (shape, ids) in o["foam"] as JsonObject ?? throw new InvalidDataException($"{at}: no foam"))
        {
            if (!EdgeShapes.TryDirection(shape, out _)) throw new InvalidDataException($"{at}.foam: unknown shape '{shape}'");
            t.Foam[shape] = TileCatalogue.Ids(ids, $"{at}.foam.{shape}");
        }
        return t;
    }
}

/// <summary>Boulders and cave mouths.</summary>
public sealed class RockTiles
{
    public ushort[] Boulders { get; private set; } = Array.Empty<ushort>();
    public ushort CaveMouth { get; private set; }
    /// <summary>Five land tiles each: the two strips of a cave face open to the east, then to the south.</summary>
    public ushort[] CaveEastOuter { get; private set; } = Array.Empty<ushort>();
    public ushort[] CaveEastInner { get; private set; } = Array.Empty<ushort>();
    public ushort[] CaveSouthOuter { get; private set; } = Array.Empty<ushort>();
    public ushort[] CaveSouthInner { get; private set; } = Array.Empty<ushort>();

    internal static RockTiles Parse(JsonObject o, string at)
    {
        ushort[] Exactly(string key, int count)
        {
            var ids = TileCatalogue.Ids(o[key], $"{at}.{key}", GroundTiles.LandLimit);
            return ids.Length == count ? ids : throw new InvalidDataException($"{at}.{key}: needs {count} tiles");
        }
        return new RockTiles
        {
            Boulders = TileCatalogue.Ids(o["boulders"], $"{at}.boulders"),
            CaveMouth = TileCatalogue.Id(o["cave_mouth"], $"{at}.cave_mouth"),
            CaveEastOuter = Exactly("cave_east_outer", 5), CaveEastInner = Exactly("cave_east_inner", 5),
            CaveSouthOuter = Exactly("cave_south_outer", 5), CaveSouthInner = Exactly("cave_south_inner", 5),
        };
    }
}
