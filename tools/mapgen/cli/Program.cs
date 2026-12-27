// guo-mapgen: the tile step of tools/mapgen/run.py. Contract: docs/data_formats.md section 26.
//
//   guo-mapgen tiles   --world DIR --out DIR [--facet N] [--set "Pass.Key=value"]...
//       a guo.world/1 folder in, the three map files and tiles.json out
//   guo-mapgen project --map DIR --size WxH --out DIR --hash H [--facet N] [--as-facet N] [--origin X,Y] [--run DIR]
//       the same map as a world project for the editor's World tab
//
// Every stdout line is one JSON value; an error is {"event":"error","message":...} and exit code 2.

using System.Globalization;
using System.Text.Json;
using GUO.MapGen.Data;
using GUO.MapGen.Output;
using GUO.MapGen.Pipeline;
using GUO.MapGen.World;

namespace GuoMapGen;

public sealed class CliError(string message) : Exception(message);

public static class Program
{
    private static void Emit(string name, Dictionary<string, object?> fields)
    {
        var line = new Dictionary<string, object?> { ["event"] = name };
        foreach (var (k, v) in fields) line[k] = v;
        Console.Out.WriteLine(JsonSerializer.Serialize(line));
        Console.Out.Flush();
    }

    public static int Main(string[] argv)
    {
        try
        {
            var a = new Args(argv);
            switch (a.Command)
            {
                case "tiles": Tiles(a); return 0;
                case "project": Project(a); return 0;
                default: throw new CliError($"unknown command '{a.Command}'; use tiles or project");
            }
        }
        catch (Exception e) when (e is CliError or WorldException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            Emit("error", new() { ["message"] = e.Message });
            return 2;
        }
    }

    private static void Tiles(Args a)
    {
        string outDir = Fresh(a.Need("out"));
        int facet = a.Facet("facet");
        var world = WorldFolder.Load(a.Need("world"));
        var steps = TilePipeline.Build();
        foreach (string set in a.All("set")) Apply(steps, set);
        var ir = world.ToMap(TileCatalogue.Default);
        TilePipeline.Run(ir, steps, (i, step) => Emit("step", new() { ["index"] = i, ["count"] = steps.Count, ["name"] = step.Pass.Name }));

        var map = MapFiles.Of(ir);
        map.Write(outDir, facet);
        if (!map.Same(MapFiles.Read(outDir, facet, map.Width, map.Height))) throw new InvalidDataException("the written map does not read back the same");
        var passes = steps.Select(s => ir.Reports[s.Pass.Name]).ToList();
        var result = new Dictionary<string, object?>
        {
            ["schema"] = "guo.mapgen.tiles-run/1", ["world"] = world.Name, ["seed"] = world.Seed, ["size"] = new[] { map.Width, map.Height }, ["facet"] = facet,
            ["objects"] = map.Statics.Count, ["hash"] = MapFiles.Hash(outDir, facet), ["notes"] = world.Notes,
            ["passes"] = passes.Select(r => new { name = r.PassName, ms = (long)r.Elapsed.TotalMilliseconds, notes = r.Notes, warnings = r.Warnings }),
        };
        File.WriteAllText(Path.Combine(outDir, "tiles.json"), JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
        Emit("done", new() { ["hash"] = result["hash"], ["objects"] = map.Statics.Count, ["warnings"] = passes.SelectMany(r => r.Warnings.Select(w => $"{r.PassName}: {w}")) });
    }

    private static void Project(Args a)
    {
        var size = a.Pair("size", 'x') ?? throw new CliError("--size WxH is needed");
        var (x, y) = a.Pair("origin", ',') ?? (0, 0);
        var map = MapFiles.Read(a.Need("map"), a.Facet("facet"), size.A, size.B);
        var marker = WorldProjectWriter.Write(map, Fresh(a.Need("out")), a.Facet("as-facet"), x, y, a.Need("hash"), a.Get("run") ?? "");
        Emit("done", new() { ["world"] = marker });
    }

    private static string Fresh(string dir)
    {
        dir = Path.GetFullPath(dir);
        var client = Environment.GetEnvironmentVariable("UO_CLIENT_DATA");
        if (!string.IsNullOrWhiteSpace(client) && (dir + Path.DirectorySeparatorChar).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(client)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new CliError("the output folder is inside the client's data folder; choose another one");
        if (Directory.Exists(dir) && Directory.EnumerateFileSystemEntries(dir).Any()) throw new CliError($"the output folder is not empty: {dir}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>"Pass Name.Key=value" changes one number or switch of a pass; used by run.py's sliders and by tests.</summary>
    private static void Apply(List<PipelineStep> steps, string set)
    {
        int eq = set.IndexOf('='), dot = eq < 0 ? -1 : set.LastIndexOf('.', eq);
        if (dot < 0) throw new CliError($"--set '{set}': expected \"Pass Name.Key=value\"");
        var step = steps.FirstOrDefault(s => s.Pass.Name.Equals(set[..dot], StringComparison.OrdinalIgnoreCase)) ?? throw new CliError($"--set '{set}': there is no pass '{set[..dot]}'");
        var prop = step.Parameters.GetType().GetProperty(set[(dot + 1)..eq]) ?? throw new CliError($"--set '{set}': {step.Pass.Name} has no setting '{set[(dot + 1)..eq]}'");
        try { prop.SetValue(step.Parameters, Convert.ChangeType(set[(eq + 1)..], prop.PropertyType, CultureInfo.InvariantCulture)); }
        catch (Exception e) when (e is FormatException or OverflowException) { throw new CliError($"--set '{set}': not a valid {prop.PropertyType.Name}"); }
    }
}

/// <summary>"command --key value --key value"; a repeated key keeps every value.</summary>
public sealed class Args
{
    private readonly List<(string Key, string Value)> _values = new();
    public string Command { get; }

    public Args(string[] argv)
    {
        if (argv.Length == 0 || argv.Length % 2 == 0) throw new CliError("use: tiles or project, then --name value pairs");
        Command = argv[0];
        for (int i = 1; i < argv.Length; i += 2)
            _values.Add((argv[i].StartsWith("--") ? argv[i][2..] : throw new CliError($"unexpected '{argv[i]}'"), argv[i + 1]));
    }

    public string? Get(string key) => _values.LastOrDefault(v => v.Key == key).Value;
    public string Need(string key) => Get(key) ?? throw new CliError($"--{key} is needed");
    public IEnumerable<string> All(string key) => _values.Where(v => v.Key == key).Select(v => v.Value);
    public int Facet(string key) => int.TryParse(Get(key) ?? "0", out int f) && f is >= 0 and <= 5 ? f : throw new CliError($"--{key} must be 0 to 5");

    public (int A, int B)? Pair(string key, char split)
    {
        if (Get(key) is not { } text) return null;
        var parts = text.Split(split);
        return parts.Length == 2 && int.TryParse(parts[0], out int x) && int.TryParse(parts[1], out int y) ? (x, y) : throw new CliError($"--{key} must be two whole numbers");
    }
}
