using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using CentrED.MapGen.Data;
using CentrED.MapGen.IR;
using CentrED.Network;

namespace CentrED.MapGen.World;

/// <summary>A world folder cannot be imported: the message names the file, layer or value that is wrong.</summary>
public sealed class WorldImportException(string message) : Exception(message);

/// <summary>
/// Optional synonym table: a world's biome name the engine does not have (<c>woodland</c>) to one it does
/// (<c>forest</c>). Data, not code: <c>tools/mapgen/MapGen/presets/biome-aliases.json</c>.
/// </summary>
public sealed class BiomeAliases
{
    public const string DefaultRelativePath = "tools/mapgen/MapGen/presets/biome-aliases.json";
    public static readonly BiomeAliases Empty = new(new Dictionary<string, string>());

    private readonly Dictionary<string, string> _map;
    private BiomeAliases(Dictionary<string, string> map) { _map = map; }

    public bool TryGet(string name, out string target) => _map.TryGetValue(name, out target!);

    /// <summary>The repo's table; an absent file is an empty table.</summary>
    public static BiomeAliases LoadDefault()
    {
        var path = RepoRootResolver.Resolve(DefaultRelativePath);
        return File.Exists(path) ? Parse(File.ReadAllText(path)) : Empty;
    }

    public static BiomeAliases Parse(string jsonText)
    {
        using var doc = JsonDocument.Parse(jsonText);
        var root = doc.RootElement;
        if (!root.TryGetProperty("schema", out var schema) || schema.GetString() != "guo.mapgen.biome-aliases/1")
            throw new InvalidDataException("biome aliases: expected schema guo.mapgen.biome-aliases/1");
        var known = Enum.GetValues<BiomeId>().Select(b => WorldVocab.SnakeCase(b.ToString())).ToHashSet();
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in root.GetProperty("aliases").EnumerateObject())
        {
            string target = p.Value.GetString() ?? "";
            if (!known.Contains(target))
                throw new InvalidDataException($"biome aliases: '{p.Name}' maps to '{target}', which is not an engine biome");
            map[p.Name] = target;
        }
        return new BiomeAliases(map);
    }
}

/// <summary>What a world folder is, read from world.json and the two record files without touching the rasters.</summary>
public sealed record WorldSummary(string Name, int Width, int Height, string Seed, int SeaLevel,
    bool HasSlope, bool HasRoads, bool HasPlaces, string ManifestSha256, IReadOnlyDictionary<string, string> LayerSha256);

/// <summary>A world folder translated into engine IR fields. Pure data: no GenIR, no tile ids.</summary>
public sealed class ImportedWorld
{
    public required string Name { get; init; }
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required string Seed { get; init; }
    public required int SeaLevel { get; init; }
    public required sbyte[] HeightZ { get; init; }
    public required byte[] Biome { get; init; }
    public byte[]? Slope { get; set; }
    public required byte[] Moisture { get; init; }
    public required byte[] Temperature { get; init; }
    public required List<RiverSegment> Rivers { get; init; }
    public required List<RoadSegment> Roads { get; init; }
    public required List<PoiStamp> Pois { get; init; }

    /// <summary>Notes and warnings for the run report, in the order found.</summary>
    public List<string> Warnings { get; } = new();
    public List<string> Notes { get; } = new();
    /// <summary>World biome name to engine biome name, for every alias the table supplied.</summary>
    public SortedDictionary<string, string> AliasesUsed { get; } = new();
    public int HeightClamped { get; set; }
    public int WaterBiomesAssigned { get; set; }
    public bool ClimateFromWorld { get; set; }
}

/// <summary>Reads a <c>uomap.world/1</c> folder into <see cref="ImportedWorld"/>. See docs/data_formats.md, "Engine import".</summary>
public static class WorldImporter
{
    public const string ManifestFile = "world.json";

    private static string Sha256(byte[] payload) => Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();

    private static JsonDocument ReadJson(string path, string what)
    {
        if (!File.Exists(path)) throw new WorldImportException($"{what} not found: {path}");
        try { return JsonDocument.Parse(File.ReadAllBytes(path)); }
        catch (JsonException e) { throw new WorldImportException($"{what} is not valid JSON ({e.Message}): {path}"); }
    }

    private sealed record Layer(string Name, string Path, string? Dtype, int[]? Shape, string Sha256);

    private static Dictionary<string, Layer> ReadLayers(string dir, JsonElement manifest)
    {
        var layers = new Dictionary<string, Layer>();
        if (!manifest.TryGetProperty("layers", out var l) || l.ValueKind != JsonValueKind.Object) return layers;
        foreach (var p in l.EnumerateObject())
        {
            string file = p.Value.TryGetProperty("file", out var f) ? f.GetString() ?? "" : "";
            string sha = p.Value.TryGetProperty("sha256", out var s) ? s.GetString() ?? "" : "";
            if (file.Length == 0 || sha.Length == 0)
                throw new WorldImportException($"world.json layer '{p.Name}' needs file and sha256");
            if (file.Contains("..") || System.IO.Path.IsPathRooted(file))
                throw new WorldImportException($"world.json layer '{p.Name}' has an unsafe file path '{file}'");
            string? dtype = p.Value.TryGetProperty("dtype", out var d) ? d.GetString() : null;
            int[]? shape = p.Value.TryGetProperty("shape", out var sh) && sh.ValueKind == JsonValueKind.Array
                ? sh.EnumerateArray().Select(e => e.GetInt32()).ToArray() : null;
            layers[p.Name] = new Layer(p.Name, System.IO.Path.Combine(dir, file.Replace('/', System.IO.Path.DirectorySeparatorChar)),
                dtype, shape, sha);
        }
        return layers;
    }

    private static byte[] ReadLayerBytes(Layer layer)
    {
        if (!File.Exists(layer.Path)) throw new WorldImportException($"layer {layer.Name}: file missing: {layer.Path}");
        var bytes = File.ReadAllBytes(layer.Path);
        string actual = Sha256(bytes);
        if (!actual.Equals(layer.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new WorldImportException(
                $"layer {layer.Name}: digest mismatch (world.json says {layer.Sha256[..Math.Min(12, layer.Sha256.Length)]}, file is {actual[..12]}): {layer.Path}");
        return bytes;
    }

    private static (int Width, int Height) ReadSize(JsonElement manifest)
    {
        if (!manifest.TryGetProperty("size", out var s) || s.ValueKind != JsonValueKind.Array || s.GetArrayLength() != 2)
            throw new WorldImportException("world.json needs size [width, height]");
        return (s[0].GetInt32(), s[1].GetInt32());
    }

    /// <summary>Reads world.json (and the record files' contents for presence) without loading rasters.</summary>
    public static WorldSummary Probe(string dir)
    {
        string manifestPath = System.IO.Path.Combine(dir, ManifestFile);
        if (!File.Exists(manifestPath)) throw new WorldImportException($"not a world folder (no world.json): {dir}");
        using var doc = ReadJson(manifestPath, "world.json");
        var m = doc.RootElement;
        if (!m.TryGetProperty("schema", out var schema) || schema.GetString() != "uomap.world/1")
            throw new WorldImportException("world.json: expected schema uomap.world/1");
        var (w, h) = ReadSize(m);
        var layers = ReadLayers(dir, m);
        string seed = m.TryGetProperty("seed", out var sd) ? sd.ToString() : "";
        int sea = m.TryGetProperty("sea_level", out var sl) ? (int)Math.Round(sl.GetDouble()) : 0;
        string name = m.TryGetProperty("name", out var nm) ? nm.GetString() ?? "world" : "world";

        bool hasRoads = false, hasPlaces = false;
        if (layers.TryGetValue("networks", out var net) && File.Exists(net.Path))
        {
            using var nd = ReadJson(net.Path, "networks.json");
            if (nd.RootElement.TryGetProperty("edges", out var edges))
                foreach (var e in edges.EnumerateArray())
                    if (e.TryGetProperty("class", out var c) && c.GetString() is "road" or "street" or "trail") { hasRoads = true; break; }
        }
        if (layers.TryGetValue("places", out var pl) && File.Exists(pl.Path))
        {
            using var pd = ReadJson(pl.Path, "places.json");
            hasPlaces = pd.RootElement.TryGetProperty("places", out var places) && places.GetArrayLength() > 0;
        }
        return new WorldSummary(name, w, h, seed, sea, layers.ContainsKey("rasters.slope"), hasRoads, hasPlaces,
            Sha256(File.ReadAllBytes(manifestPath)), layers.ToDictionary(p => p.Key, p => p.Value.Sha256.ToLowerInvariant()));
    }

    /// <summary>Parses the world's seed into the engine's signed 64-bit seed; null when absent or not a whole number.</summary>
    public static long? ParseSeed(string seed)
    {
        if (long.TryParse(seed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)) return n;
        if (ulong.TryParse(seed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var u)) return unchecked((long)u);
        return null;
    }

    /// <summary>Loads and translates a world. Every layer file is checked against its recorded digest first.</summary>
    public static ImportedWorld Load(string dir, BiomeAliases? aliases = null)
    {
        aliases ??= BiomeAliases.Empty;
        string manifestPath = System.IO.Path.Combine(dir, ManifestFile);
        if (!File.Exists(manifestPath)) throw new WorldImportException($"not a world folder (no world.json): {dir}");
        using var doc = ReadJson(manifestPath, "world.json");
        var m = doc.RootElement;
        if (!m.TryGetProperty("schema", out var schema) || schema.GetString() != "uomap.world/1")
            throw new WorldImportException("world.json: expected schema uomap.world/1");
        var (w, h) = ReadSize(m);
        if (w <= 0 || h <= 0 || (long)w * h > int.MaxValue) throw new WorldImportException($"world.json: unusable size {w}x{h}");
        int n = w * h;
        var layers = ReadLayers(dir, m);

        byte[] Raster(string name, string dtype, int itemSize, bool required)
        {
            if (!layers.TryGetValue(name, out var layer))
            {
                if (required) throw new WorldImportException($"world has no {name}; the engine import needs it");
                return Array.Empty<byte>();
            }
            if (layer.Dtype != dtype) throw new WorldImportException($"layer {name}: expected dtype {dtype}, world.json says {layer.Dtype ?? "none"}");
            if (layer.Shape is null || layer.Shape.Length != 2 || layer.Shape[0] != h || layer.Shape[1] != w)
                throw new WorldImportException($"layer {name}: shape {(layer.Shape is null ? "missing" : "[" + string.Join(",", layer.Shape) + "]")} does not match size {w}x{h} ([{h},{w}] expected)");
            var bytes = ReadLayerBytes(layer);
            if (bytes.Length != n * itemSize) throw new WorldImportException($"layer {name}: {bytes.Length} bytes, expected {n * itemSize}");
            return bytes;
        }

        string[] Vocab(string key, string[] fallback) =>
            m.TryGetProperty("vocab", out var v) && v.TryGetProperty(key, out var a) && a.ValueKind == JsonValueKind.Array
                ? a.EnumerateArray().Select(e => e.GetString() ?? "").ToArray() : fallback;

        int sea = m.TryGetProperty("sea_level", out var sl) ? (int)Math.Round(sl.GetDouble()) : 0;
        string name = m.TryGetProperty("name", out var nm) ? nm.GetString() ?? "world" : "world";
        string seed = m.TryGetProperty("seed", out var sd) ? sd.ToString() : "";

        // ---- height
        var rawHeight = Raster("rasters.height", "i2", 2, required: true);
        var z = new sbyte[n];
        int clamped = 0, minRaw = int.MaxValue, maxRaw = int.MinValue;
        for (int i = 0; i < n; i++)
        {
            int v = BitConverter.ToInt16(rawHeight, i * 2);
            if (v < minRaw) minRaw = v;
            if (v > maxRaw) maxRaw = v;
            if (v < sbyte.MinValue) { v = sbyte.MinValue; clamped++; }
            else if (v > sbyte.MaxValue) { v = sbyte.MaxValue; clamped++; }
            z[i] = (sbyte)v;
        }
        if (sea < sbyte.MinValue || sea > sbyte.MaxValue) throw new WorldImportException($"sea_level {sea} is outside the UO height range -128..127");

        // ---- biome: world names to BiomeId
        var biomeRaw = Raster("rasters.biome", "u1", 1, required: true);
        var vocab = Vocab("biome", Array.Empty<string>());
        if (vocab.Length == 0) throw new WorldImportException("world.json vocab.biome is missing; the biome raster cannot be read");
        var byName = new Dictionary<string, BiomeId>(StringComparer.OrdinalIgnoreCase);
        foreach (var b in Enum.GetValues<BiomeId>()) byName[WorldVocab.SnakeCase(b.ToString())] = b;
        var counts = new long[256];
        foreach (var v in biomeRaw) counts[v]++;
        var map = new byte[256];
        var unknown = new List<string>();
        var result = new ImportedWorld
        {
            Name = name, Width = w, Height = h, Seed = seed, SeaLevel = sea, HeightZ = z, Biome = new byte[n],
            Moisture = new byte[n], Temperature = new byte[n], Rivers = new(), Roads = new(), Pois = new(), HeightClamped = clamped,
        };
        for (int i = 0; i < vocab.Length && i < 256; i++)
        {
            string vn = vocab[i];
            if (byName.TryGetValue(vn, out var id)) map[i] = (byte)id;
            else if (aliases.TryGet(vn, out var target) && byName.TryGetValue(target, out id))
            {
                map[i] = (byte)id;
                if (counts[i] > 0) result.AliasesUsed[vn] = target;
            }
            else if (counts[i] > 0) unknown.Add($"{vn} ({counts[i]} cells)");
            else result.Warnings.Add($"biome name '{vn}' is unknown to the engine and unused; ignored");
        }
        for (int v = vocab.Length; v < 256; v++)
            if (counts[v] > 0) throw new WorldImportException($"rasters.biome holds value {v}, but vocab.biome has only {vocab.Length} names");
        if (unknown.Count > 0)
            throw new WorldImportException("rasters.biome uses biome names the engine does not know: " + string.Join(", ", unknown) +
                ". Engine names are the snake_case BiomeId names (" + string.Join(", ", byName.Keys.Order()) +
                "); add synonyms to tools/mapgen/MapGen/presets/biome-aliases.json.");
        for (int i = 0; i < n; i++) result.Biome[i] = map[biomeRaw[i]];

        if (clamped > 0)
            result.Warnings.Add($"rasters.height: {clamped} of {n} cells are outside -128..127 (raw {minRaw}..{maxRaw}) and were clamped");

        // ---- water: the water raster makes ocean, lake and river cells come out as water biomes
        var waterRaw = Raster("rasters.water", "u1", 1, required: false);
        var depthRaw = Raster("rasters.water_depth", "u1", 1, required: false);
        if (waterRaw.Length > 0)
        {
            var waterVocab = Vocab("water", WorldVocab.Water);
            int Idx(string nameInVocab) => Array.IndexOf(waterVocab, nameInVocab);
            int ocean = Idx("ocean"), lake = Idx("lake"), river = Idx("river"), shore = Idx("shore");
            int assigned = 0, aboveSea = 0;
            for (int i = 0; i < n; i++)
            {
                int wv = waterRaw[i];
                if (wv == 0) continue;
                var cur = (BiomeId)result.Biome[i];
                bool curWater = cur is BiomeId.DeepWater or BiomeId.ShallowWater or BiomeId.River;
                if (wv == shore)
                {
                    if (!curWater && cur != BiomeId.Beach) { result.Biome[i] = (byte)BiomeId.Beach; assigned++; }
                    continue;
                }
                bool isOcean = wv == ocean, isStill = wv == lake, isRiver = wv == river;
                if (!isOcean && !isStill && !isRiver) continue;
                if (z[i] > sea) aboveSea++;
                if (curWater) continue;
                if (isOcean)
                {
                    int depth = depthRaw.Length > 0 ? depthRaw[i] : Math.Max(0, sea - z[i]);
                    result.Biome[i] = (byte)(depth > 8 ? BiomeId.DeepWater : BiomeId.ShallowWater);
                }
                else result.Biome[i] = (byte)BiomeId.River; // the engine draws lakes and rivers with the River biome's water tiles
                assigned++;
            }
            result.WaterBiomesAssigned = assigned;
            if (assigned > 0)
                result.Notes.Add($"rasters.water: {assigned} cells whose biome was not water were set to a water biome (ocean by depth, lake and river as River) or Beach (shore)");
            if (aboveSea > 0)
                result.Warnings.Add($"rasters.water: {aboveSea} water cells have height above sea level {sea}");
        }
        else result.Notes.Add("no rasters.water: water comes from the biome raster only");

        // ---- Road biome cells that no network edge covers are not roads in the world model (the engine's own
        // export paints them where Mountain Path cuts a trail, after land ids were chosen). Give them the land biome
        // around them so Land ID Resolve and Mountain Path see what they saw the first time.
        var netRaw = Raster("rasters.network", "u1", 1, required: false);
        if (netRaw.Length > 0)
        {
            var netVocab = Vocab("network_class", WorldVocab.NetworkClass);
            var roadClasses = new[] { "road", "street", "trail" }.Select(c => Array.IndexOf(netVocab, c)).Where(i => i > 0).ToHashSet();
            int restored = RestoreUncoveredRoadBiome(result.Biome, netRaw, roadClasses, w, h);
            if (restored > 0)
                result.Notes.Add($"rasters.biome: {restored} Road-biome cells not covered by a road, street or trail edge in rasters.network took the biome around them");
        }

        // ---- slope (optional)
        byte[]? slope = null;
        var slopeRaw = Raster("rasters.slope", "u1", 1, required: false);
        if (slopeRaw.Length > 0) slope = slopeRaw;

        // ---- climate
        var rain = Raster("rasters.rainfall", "u1", 1, required: false);
        var temp = Raster("rasters.temperature", "u1", 1, required: false);
        result.ClimateFromWorld = rain.Length > 0 && temp.Length > 0;
        for (int i = 0; i < n; i++)
        {
            var (mo, te) = NeutralClimate((BiomeId)result.Biome[i]);
            result.Moisture[i] = rain.Length > 0 ? rain[i] : mo;
            result.Temperature[i] = temp.Length > 0 ? temp[i] : te;
        }
        result.Notes.Add(rain.Length > 0 && temp.Length > 0
            ? "moisture and temperature taken from rasters.rainfall and rasters.temperature"
            : rain.Length > 0 || temp.Length > 0
                ? $"only {(rain.Length > 0 ? "rasters.rainfall" : "rasters.temperature")} present; the other was synthesised from the biome"
                : "no rasters.rainfall or rasters.temperature: moisture and temperature synthesised from the biome (Biome Assign, the only reader, is skipped)");

        result.Slope = slope;

        // ---- networks and places
        if (layers.TryGetValue("networks", out var netLayer)) LoadNetworks(netLayer, result);
        if (layers.TryGetValue("places", out var placeLayer)) LoadPlaces(placeLayer, result);
        return result;
    }

    private static int RestoreUncoveredRoadBiome(byte[] biome, byte[] network, HashSet<int> roadClasses, int w, int h)
    {
        byte road = (byte)BiomeId.Road;
        var pending = new List<int>();
        for (int i = 0; i < biome.Length; i++)
            if (biome[i] == road && !roadClasses.Contains(network[i])) pending.Add(i);
        int total = pending.Count;
        var counts = new int[256];
        for (int round = 0; round < 16 && pending.Count > 0; round++)
        {
            var fixes = new List<(int, byte)>();
            var still = new List<int>();
            foreach (int i in pending)
            {
                int x = i % w, y = i / w;
                Array.Clear(counts);
                bool any = false;
                for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    int nx = x + dx, ny = y + dy;
                    if ((dx == 0 && dy == 0) || nx < 0 || ny < 0 || nx >= w || ny >= h) continue;
                    int j = ny * w + nx;
                    if (biome[j] == road) continue;
                    counts[biome[j]]++; any = true;
                }
                if (!any) { still.Add(i); continue; }
                int best = 0;
                for (int k = 1; k < 256; k++) if (counts[k] > counts[best]) best = k;
                fixes.Add((i, (byte)best));
            }
            foreach (var (i, v) in fixes) biome[i] = v;
            pending = still;
        }
        foreach (int i in pending) biome[i] = (byte)BiomeId.Grassland;
        return total;
    }

    /// <summary>Moisture and temperature (0..255) typical of a biome, for worlds that carry no climate rasters.</summary>
    internal static (byte Moisture, byte Temperature) NeutralClimate(BiomeId b) => b switch
    {
        BiomeId.DeepWater or BiomeId.ShallowWater or BiomeId.River => (255, 128),
        BiomeId.Beach => (110, 160),
        BiomeId.Grassland => (120, 128),
        BiomeId.Forest => (160, 120),
        BiomeId.DenseForest => (190, 115),
        BiomeId.Jungle => (230, 200),
        BiomeId.Savanna => (80, 190),
        BiomeId.Desert => (15, 230),
        BiomeId.Tundra => (70, 40),
        BiomeId.Snow => (90, 10),
        BiomeId.Mountain => (100, 80),
        BiomeId.HighMountain => (90, 50),
        BiomeId.Swamp or BiomeId.Wetland => (215, 150),
        BiomeId.Lava => (10, 255),
        BiomeId.Cave or BiomeId.CaveWall => (60, 100),
        _ => (128, 128),
    };

    private static void LoadNetworks(Layer layer, ImportedWorld world)
    {
        var bytes = ReadLayerBytes(layer);
        using var doc = JsonDocument.Parse(bytes);
        if (!doc.RootElement.TryGetProperty("edges", out var edges)) return;
        int dropped = 0, riverIndex = 0;
        foreach (var e in edges.EnumerateArray())
        {
            string cls = e.TryGetProperty("class", out var c) ? c.GetString() ?? "" : "";
            var path = new List<(ushort X, ushort Y)>();
            bool inside = true;
            foreach (var pt in e.GetProperty("path").EnumerateArray())
            {
                int x = (int)Math.Round(pt[0].GetDouble()), y = (int)Math.Round(pt[1].GetDouble());
                if (x < 0 || y < 0 || x >= world.Width || y >= world.Height) { inside = false; break; }
                if (path.Count == 0 || path[^1] != ((ushort)x, (ushort)y)) path.Add(((ushort)x, (ushort)y));
            }
            if (!inside || path.Count < 2) { dropped++; continue; }
            if (cls is "river" or "stream")
            {
                var seg = new RiverSegment { SourceId = riverIndex++ };
                float flow = e.TryGetProperty("flow", out var f) && f.ValueKind == JsonValueKind.Number ? (float)f.GetDouble() : 0f;
                foreach (var p in path) { seg.Path.Add(p); seg.Flow.Add(flow); }
                world.Rivers.Add(seg);
            }
            else if (cls is "road" or "street" or "trail")
            {
                var seg = new RoadSegment
                {
                    Kind = cls == "trail" ? RoadKind.Dirt : RoadKind.Cobble,
                    IsStreet = cls == "street",
                    Width = e.TryGetProperty("width", out var width) && width.ValueKind == JsonValueKind.Number
                        && width.TryGetInt32(out int tiles) && tiles > 0 ? tiles : null,
                };
                seg.Path.AddRange(path);
                world.Roads.Add(seg);
            }
        }
        if (dropped > 0) world.Warnings.Add($"networks.json: {dropped} edges dropped (a vertex outside the world, or fewer than two distinct vertices)");
        world.Notes.Add($"networks.json: {world.Rivers.Count} river edges, {world.Roads.Count} road edges imported");
    }

    private static void LoadPlaces(Layer layer, ImportedWorld world)
    {
        var bytes = ReadLayerBytes(layer);
        using var doc = JsonDocument.Parse(bytes);
        if (!doc.RootElement.TryGetProperty("places", out var places)) return;
        int next = 1;
        foreach (var p in places.EnumerateArray())
        {
            int x = p.GetProperty("x").GetInt32(), y = p.GetProperty("y").GetInt32();
            if (x < 0 || y < 0 || x >= world.Width || y >= world.Height)
            {
                world.Warnings.Add($"places.json: place at {x},{y} is outside the world; dropped");
                continue;
            }
            string idText = p.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "";
            int id = idText.StartsWith("place:") && int.TryParse(idText.AsSpan(6), out var parsed) ? parsed : next;
            next = Math.Max(next, id) + 1;
            string kindName = p.TryGetProperty("kind", out var k) ? k.GetString() ?? "" : "";
            var kind = kindName switch
            {
                "settlement" => PoiKind.Town,
                "dungeon_entrance" => PoiKind.DungeonEntrance,
                "ruin" => PoiKind.Ruin,
                "camp" => PoiKind.Camp,
                "shrine" => PoiKind.Shrine,
                _ => PoiKind.ControlPoint,
            };
            string? tag = p.TryGetProperty("tags", out var tags) && tags.ValueKind == JsonValueKind.Array && tags.GetArrayLength() > 0
                ? tags[0].GetString() : null;
            RectU16? footprint = null;
            if (p.TryGetProperty("boundary", out var bd) && bd.ValueKind == JsonValueKind.Array && bd.GetArrayLength() >= 3)
            {
                var xs = bd.EnumerateArray().Select(q => (int)Math.Round(q[0].GetDouble())).ToList();
                var ys = bd.EnumerateArray().Select(q => (int)Math.Round(q[1].GetDouble())).ToList();
                int x1 = Math.Clamp(xs.Min(), 0, world.Width - 1), x2 = Math.Clamp(xs.Max(), 0, world.Width - 1);
                int y1 = Math.Clamp(ys.Min(), 0, world.Height - 1), y2 = Math.Clamp(ys.Max(), 0, world.Height - 1);
                footprint = new RectU16((ushort)x1, (ushort)y1, (ushort)x2, (ushort)y2);
            }
            List<(ushort X, ushort Y)>? gates = null;
            if (p.TryGetProperty("gates", out var gs) && gs.ValueKind == JsonValueKind.Array)
            {
                gates = new();
                foreach (var g in gs.EnumerateArray())
                {
                    int gx = g.GetProperty("x").GetInt32(), gy = g.GetProperty("y").GetInt32();
                    if (gx >= 0 && gy >= 0 && gx < world.Width && gy < world.Height) gates.Add(((ushort)gx, (ushort)gy));
                }
                if (gates.Count == 0) gates = null;
            }
            world.Pois.Add(new PoiStamp(id, kind, (ushort)x, (ushort)y, world.HeightZ[y * world.Width + x],
                null, tag, footprint, gates));
        }
        world.Notes.Add($"places.json: {world.Pois.Count} places imported as POIs");
    }
}
