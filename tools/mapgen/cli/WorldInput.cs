using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using CentrED.MapGen.Data;
using CentrED.MapGen.World;

namespace GuoMapGen;

// A run made with --from-world owns a byte copy of the world's manifest and layer files, like a painted
// draft owns its PNG pair. Export replays the run from that copy and refuses when a digest changed.
public sealed record WorldInput(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("source_path")] string SourcePath,
    [property: JsonPropertyName("width")] int Width,
    [property: JsonPropertyName("height")] int Height,
    [property: JsonPropertyName("seed")] string Seed,
    [property: JsonPropertyName("manifest_sha256")] string ManifestSha256,
    [property: JsonPropertyName("layers_sha256")] SortedDictionary<string, string> LayersSha256,
    [property: JsonPropertyName("aliases_sha256")] string? AliasesSha256,
    [property: JsonPropertyName("has_slope")] bool HasSlope,
    [property: JsonPropertyName("has_roads")] bool HasRoads,
    [property: JsonPropertyName("has_places")] bool HasPlaces)
{
    public const string FolderName = "world-input";
    public const string AliasesFile = "biome-aliases.json";

    /// <summary>The run's copy of the world folder (set on a captured or verified input).</summary>
    [JsonIgnore] public string InputPath { get; private init; } = "";
    [JsonIgnore] public string? AliasesPath { get; private init; }

    private static string Hash(string path)
    {
        using var s = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant();
    }

    private static string LayerFile(string worldDir, string layer)
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(worldDir, WorldImporter.ManifestFile)));
        return doc.RootElement.GetProperty("layers").GetProperty(layer).GetProperty("file").GetString()!;
    }

    internal static WorldInput Capture(string source, StagedFolder run)
    {
        string src = Path.GetFullPath(source);
        WorldSummary summary;
        try
        {
            summary = WorldImporter.Probe(src);
            RunCommand.CheckSize(summary.Width, summary.Height);
            // Validate digests, vocabulary and rasters before copying input.
            WorldImporter.Load(src, BiomeAliases.LoadDefault());
        }
        catch (Exception e) when (e is WorldImportException or InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException)
        { throw new CliError($"--from-world {source}: {e.Message}"); }

        string dest = Path.Combine(run.WorkingPath, FolderName);
        Directory.CreateDirectory(dest);
        string retainedManifest = Path.Combine(dest, WorldImporter.ManifestFile);
        File.Copy(Path.Combine(src, WorldImporter.ManifestFile), retainedManifest);
        if (Hash(retainedManifest) != summary.ManifestSha256)
            throw new CliError("The world manifest changed during import. Select the source again.");
        foreach (var (layer, sha) in summary.LayerSha256)
        {
            string rel = LayerFile(dest, layer).Replace('/', Path.DirectorySeparatorChar);
            string to = Path.Combine(dest, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(Path.Combine(src, rel), to);
            if (Hash(to) != sha)
                throw new CliError($"World layer {layer} failed its integrity check. Check the source and retry.");
        }

        string? aliasesSha = null;
        string aliasSource = RepoRootResolver.Resolve(BiomeAliases.DefaultRelativePath);
        if (File.Exists(aliasSource))
        {
            File.Copy(aliasSource, Path.Combine(run.WorkingPath, AliasesFile));
            aliasesSha = Hash(aliasSource);
        }
        return new WorldInput(summary.Name, src, summary.Width, summary.Height, summary.Seed, summary.ManifestSha256,
            new SortedDictionary<string, string>(summary.LayerSha256.ToDictionary(p => p.Key, p => p.Value)), aliasesSha,
            summary.HasSlope, summary.HasRoads, summary.HasPlaces)
        {
            InputPath = dest,
            AliasesPath = aliasesSha is null ? null : Path.Combine(run.WorkingPath, AliasesFile),
        };
    }

    public static WorldInput? Verify(JsonElement manifest, string run)
    {
        if (!manifest.TryGetProperty("world_import", out var value)) return null;
        var input = value.GetProperty("input").Deserialize<WorldInput>() ?? throw new CliError("Invalid world_import manifest in run.json.");
        if (input.Width != manifest.GetProperty("width").GetInt32() || input.Height != manifest.GetProperty("height").GetInt32())
            throw new CliError("Invalid world_import size in run.json.");
        string dir = Path.GetFullPath(Path.Combine(run, FolderName));
        string manifestPath = Path.Combine(dir, WorldImporter.ManifestFile);
        if (!File.Exists(manifestPath)) throw new CliError($"Missing retained world copy {FolderName}/world.json. Run from the world again.");
        if (Hash(manifestPath) != input.ManifestSha256)
            throw new CliError($"Retained world {FolderName}/world.json changed. Run from the world again.");
        WorldSummary now;
        try { now = WorldImporter.Probe(dir); }
        catch (WorldImportException e) { throw new CliError($"Retained world copy is unusable: {e.Message}"); }
        foreach (var (layer, sha) in input.LayersSha256)
        {
            if (!now.LayerSha256.TryGetValue(layer, out var recorded) || recorded != sha)
                throw new CliError($"Retained world layer {layer} no longer matches the run. Run from the world again.");
            string file = Path.Combine(dir, LayerFile(dir, layer).Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(file)) throw new CliError($"Missing retained world layer {layer}. Run from the world again.");
            if (Hash(file) != sha) throw new CliError($"Retained world layer {layer} changed. Run from the world again.");
        }
        string? aliases = null;
        if (input.AliasesSha256 is { } want)
        {
            aliases = Path.Combine(Path.GetFullPath(run), AliasesFile);
            if (!File.Exists(aliases) || Hash(aliases) != want)
                throw new CliError($"Retained {AliasesFile} is missing or changed. Run from the world again.");
        }
        return input with { InputPath = dir, AliasesPath = aliases };
    }
}
