using CentrED.MapGen.Data;
using CentrED.MapGen.IR;
using CentrED.MapGen.Pipeline;
using CentrED.MapGen.World;

namespace CentrED.MapGen.Passes.Terrain;

public sealed class WorldImportParams
{
    [TunableDisplay("World folder", Tooltip = "A uomap.world/1 folder (docs/data_formats.md section 1)")]
    public string WorldPath { get; set; } = "";

    [TunableDisplay("Biome aliases (optional)", Tooltip = "guo.mapgen.biome-aliases/1 file; empty = the repo's tools/mapgen/MapGen/presets/biome-aliases.json")]
    public string AliasesPath { get; set; } = "";
}

// The UO compiler's front door: loads a generic world folder's rasters and networks into the IR in place of the
// passes that invent terrain. It takes the slot of Noise Height (index 0) so every later pass keeps its step
// index, and with it its RNG stream (PipelineRunner.CreateStepRng).
//
// Reads:  None.
// Writes: Height + Biome + Moisture + Temperature + Slope (when the world has it) + Rivers + Roads + Pois.
// Land ids are NOT written: Land ID Resolve and every later pass run on top.
public sealed class WorldImportPass : IGenerationPass
{
    public const string PassName = "World Import";
    public string Name => PassName;
    public string Category => "Terrain";

    public IrFields Reads => IrFields.None;
    public IrFields Writes => IrFields.Height | IrFields.Biome | IrFields.Moisture | IrFields.Temperature | IrFields.Slope
        | IrFields.Rivers | IrFields.Roads | IrFields.Pois;

    public object CreateDefaultParams() => new WorldImportParams();

    public void Run(GenContext ctx, object parameters)
    {
        var p = (WorldImportParams)parameters;
        var ir = ctx.IR;
        if (string.IsNullOrWhiteSpace(p.WorldPath)) throw new WorldImportException("World Import has no world folder");
        var aliases = string.IsNullOrWhiteSpace(p.AliasesPath) ? BiomeAliases.LoadDefault() : BiomeAliases.Parse(File.ReadAllText(p.AliasesPath));
        var world = WorldImporter.Load(RepoRootResolver.Resolve(p.WorldPath), aliases);
        if (world.Width != ir.Width || world.Height != ir.Height)
            throw new WorldImportException($"world is {world.Width}x{world.Height} but the map is {ir.Width}x{ir.Height}");

        ir.EnsureField(Writes);
        world.HeightZ.CopyTo(ir.Height_Z!, 0);
        world.Biome.CopyTo(ir.Biome!, 0);
        world.Moisture.CopyTo(ir.Moisture!, 0);
        world.Temperature.CopyTo(ir.Temperature!, 0);
        if (world.Slope is { } slope) slope.CopyTo(ir.Slope!, 0);
        ir.SeaLevelZ = world.SeaLevel;
        ir.HasImportedTerrain = true;
        ir.Rivers.AddRange(world.Rivers);
        ir.Roads.AddRange(world.Roads);
        ir.Pois.AddRange(world.Pois);

        ctx.Report.TilesTouched = ir.TileCount;
        ctx.Report.Notes.AddRange(world.Notes);
        foreach (var (name, target) in world.AliasesUsed) ctx.Report.Notes.Add($"biome alias: {name} -> {target}");
        ctx.Report.Warnings.AddRange(world.Warnings);
    }

    /// <summary>Passes that always give way to the import: each one's job is to write Height, Moisture, Temperature, Biome or Rivers from scratch.</summary>
    public static readonly IReadOnlyList<(string Pass, string Why)> AlwaysSkipped = new[]
    {
        ("Hydraulic Erosion", "reshapes Height; the world's height is final"),
        ("Moisture & Climate", "writes Moisture and Temperature; the import supplies them"),
        ("Biome Assign", "classifies Biome from Height, Moisture and Temperature and rebases Z; the world's biome and sea level are final"),
        ("Mountain Shape", "raises Mountain biome cells into ranges; the world's height and biome are final"),
        ("Biome Altitude Jitter", "adds per-biome noise to Height; the world's height is final"),
        ("River Carve", "invents rivers and lakes; networks.json and rasters.water supply them"),
    };

    /// <summary>
    /// Replaces the Noise Height step with the import and switches off the passes that invent what the world supplies.
    /// Returns the skipped pass names with the reason, in pipeline order.
    /// </summary>
    public static List<(string Pass, string Why)> Apply(List<PipelineStep> steps, string worldPath, string? aliasesPath,
        bool hasSlope, bool hasRoads, bool hasPlaces)
    {
        var skipped = new List<(string, string)>();
        int at = steps.FindIndex(s => s.Pass is CentrED.MapGen.Passes.Terrain.NoiseHeightPass);
        if (at < 0) throw new InvalidOperationException("pipeline has no Noise Height step to replace");
        var pass = new WorldImportPass();
        var prm = (WorldImportParams)pass.CreateDefaultParams();
        prm.WorldPath = worldPath;
        prm.AliasesPath = aliasesPath ?? "";
        steps[at] = new PipelineStep { Pass = pass, Parameters = prm, Enabled = true, DefaultEnabled = true };
        skipped.Add(("Noise Height", "replaced by World Import in the same slot, so later steps keep their RNG streams"));

        void Skip(string name, string why)
        {
            foreach (var s in steps)
                if (PipelineFactory.NormalizePassName(s.Pass.Name) == PipelineFactory.NormalizePassName(name) && s.Pass is not WorldImportPass)
                { s.Enabled = false; skipped.Add((s.Pass.Name, why)); }
        }
        foreach (var (name, why) in AlwaysSkipped) Skip(name, why);
        if (hasSlope) Skip("Slope Derive", "rasters.slope supplies Slope");
        string routeSource = hasRoads ? "networks.json supplies the routes" : "the imported world has no routes";
        Skip("Road Graph", routeSource);
        Skip("Town Roads", routeSource);
        Skip("Mountain Path", routeSource);
        string placeSource = hasPlaces ? "places.json supplies the POIs" : "the imported world has no places";
        Skip("Town Sites", placeSource);
        Skip("POI Stamps", placeSource);
        if (!hasPlaces) Skip("Town Stamps", placeSource);
        return skipped.OrderBy(t => steps.FindIndex(s => s.Pass.Name == t.Item1 || t.Item1 == "Noise Height" && s.Pass is WorldImportPass)).ToList();
    }
}
