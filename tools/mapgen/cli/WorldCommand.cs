using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using CentrED.MapGen.IR;
using CentrED.MapGen.World;

namespace GuoMapGen;

/// <summary>
/// <c>world</c>: write a run as a generic world folder (<c>uomap.world/1</c>, docs/data_formats.md section 1).
/// The map is regenerated exactly as export does (same code path, same hash check), then rasters, networks and
/// places are written. No UO land id, static id or hue appears in the folder.
/// </summary>
public static class WorldCommand
{
    private static readonly JsonSerializerOptions Pretty = new()
    {
        WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static int Execute(Args a, JsonEmitter json)
    {
        var runDir = a.Get("run") ?? throw new CliError("world needs --run DIR (a folder written by run)");
        var outDir = a.Get("out") ?? Path.Combine(runDir, "world");
        var runJsonPath = Path.Combine(runDir, "run.json");
        if (!File.Exists(runJsonPath)) throw new CliError($"not a run folder (no run.json): {runDir}");
        using var doc = JsonDocument.Parse(File.ReadAllText(runJsonPath));
        var r = doc.RootElement;
        int width = r.GetProperty("width").GetInt32(), height = r.GetProperty("height").GetInt32();
        long seed = r.GetProperty("seed").GetInt64();
        string expected = r.GetProperty("hash").GetString() ?? "";

        using var staged = new StagedFolder(outDir);
        var clock = Stopwatch.StartNew();
        var (ir, hash, preset, _, steps) = ExportCommand.Regenerate(runDir, r, width, height, seed, expected, json);
        json.Event("phase", new() { ["name"] = "Writing world folder" });

        var materials = MaterialMap.LoadDefault();
        var data = WorldBuilder.Build(ir, materials);
        string name = a.Get("name") ?? $"{preset.Name} {seed}";
        string settingsSha = Sha256(File.ReadAllBytes(Path.Combine(runDir, "preset.json")));

        var layers = new SortedDictionary<string, object?>();
        void Raster<T>(string layer, string dtype, T[] values, Func<T, byte[]> bytes, int itemSize)
        {
            var payload = new byte[values.Length * itemSize];
            for (int i = 0; i < values.Length; i++) bytes(values[i]).CopyTo(payload, i * itemSize);
            WriteLayer(layer, dtype, payload, new[] { data.Height, data.Width });
        }
        void WriteLayer(string layer, string? dtype, byte[] payload, int[]? shape)
        {
            string file = layer.StartsWith("rasters.") ? $"rasters/{layer[8..]}.bin" : $"{layer}.json";
            string path = Path.Combine(staged.WorkingPath, file.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, payload);
            var entry = new SortedDictionary<string, object?> { ["file"] = file, ["sha256"] = Sha256(payload), ["written_by"] = "engine" };
            if (dtype != null) { entry["dtype"] = dtype; entry["shape"] = shape; }
            layers[layer] = entry;
        }
        void Bytes(string layer, byte[] values) => WriteLayer(layer, "u1", values, new[] { data.Height, data.Width });

        Raster("rasters.height", "i2", data.RasterHeight, v => BitConverter.GetBytes(v), 2);
        Bytes("rasters.biome", data.RasterBiome);
        Bytes("rasters.water", data.RasterWater);
        Bytes("rasters.water_depth", data.RasterWaterDepth);
        Bytes("rasters.material", data.RasterMaterial);
        Bytes("rasters.slope", data.RasterSlope);
        Bytes("rasters.network", data.RasterNetwork);
        WriteLayer("networks", null, JsonBytes(data.Networks), null);
        WriteLayer("places", null, JsonBytes(data.Places), null);

        var stages = steps.Where(s => s.Enabled).Select(s => new SortedDictionary<string, object?>
        {
            ["name"] = s.Pass.Name, ["version"] = "1",
            ["reads"] = LayersOf(s.Pass.Reads), ["writes"] = LayersOf(s.Pass.Writes),
            ["ms"] = ir.Reports.TryGetValue(s.Pass.Name, out var rep) ? (long)rep.Elapsed.TotalMilliseconds : 0L,
        }).ToList();

        var manifest = new SortedDictionary<string, object?>
        {
            ["schema"] = "uomap.world/1",
            ["name"] = name,
            ["seed"] = seed.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["size"] = new[] { data.Width, data.Height },
            ["origin"] = new[] { 0, 0 },
            ["sea_level"] = data.SeaLevel,
            ["height_range"] = new[] { data.HeightMin, data.HeightMax },
            ["generator"] = new SortedDictionary<string, object?>
            {
                ["name"] = "guo-mapgen",
                ["version"] = GeneratorInfo.Describe()["assembly"]?.ToString() ?? "0",
                ["settings_sha256"] = settingsSha,
            },
            ["vocab"] = new SortedDictionary<string, object?>
            {
                ["water"] = WorldVocab.Water, ["biome"] = WorldVocab.Biome(), ["material"] = WorldVocab.Material,
                ["network_class"] = WorldVocab.NetworkClass, ["place_kind"] = WorldVocab.PlaceKind, ["parcel_use"] = WorldVocab.ParcelUse,
            },
            ["layers"] = layers,
            ["stages"] = stages,
        };
        File.WriteAllBytes(Path.Combine(staged.WorkingPath, "world.json"), JsonBytes(manifest));
        staged.Publish();

        json.Event("done", new()
        {
            ["ok"] = true, ["hash"] = hash, ["world"] = staged.Destination, ["layers"] = layers.Keys.ToList(),
            ["elapsed_ms"] = clock.ElapsedMilliseconds,
            ["edges"] = ((List<SortedDictionary<string, object?>>)data.Networks["edges"]!).Count,
            ["places"] = ((List<SortedDictionary<string, object?>>)data.Places["places"]!).Count,
            ["skipped_edges"] = data.SkippedEdges, ["dropped_gates"] = data.DroppedGates,
        });
        return 0;
    }

    /// <summary>Only fields that exist as world layers are named; engine-internal fields (land ids, statics) are not.</summary>
    private static List<string> LayersOf(IrFields f)
    {
        var l = new List<string>();
        if (f.HasFlag(IrFields.Height)) l.Add("rasters.height");
        if (f.HasFlag(IrFields.Slope)) l.Add("rasters.slope");
        if (f.HasFlag(IrFields.Biome)) l.Add("rasters.biome");
        if (f.HasFlag(IrFields.Rivers) || f.HasFlag(IrFields.Roads)) l.Add("networks");
        if (f.HasFlag(IrFields.Pois)) l.Add("places");
        return l;
    }

    private static byte[] JsonBytes(object value) => Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value, Pretty) + "\n");

    private static string Sha256(byte[] payload) => Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
}
