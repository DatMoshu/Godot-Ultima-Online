using System.Diagnostics;
using GUO.MapGen.IR;
using GUO.MapGen.Passes;
using GUO.MapGen.Passes.Biome;
using GUO.MapGen.Passes.Network;
using GUO.MapGen.Passes.Scatter;
using GUO.MapGen.Validation;

namespace GUO.MapGen.Pipeline;

/// <summary>One step of turning a finished world into tiles.</summary>
public interface IGenerationPass
{
    string Name { get; }
    IrFields Reads { get; }
    IrFields Writes { get; }
    /// <summary>A fresh settings object whose values are the defaults every map uses.</summary>
    object CreateDefaultParams();
    void Run(GenContext ctx, object parameters);
}

public sealed class GenContext
{
    public required GenIR IR { get; init; }
    /// <summary>The pass's own random stream, fixed by the map seed and the pass name.</summary>
    public required Random Rng { get; init; }
    public required PassReport Report { get; init; }
    public CancellationToken Cancellation { get; init; }
}

public sealed record PipelineStep(IGenerationPass Pass, object Parameters);

/// <summary>The tile step's passes in order, and the runner. The world (heights, ground, water, roads) is already final.</summary>
public static class TilePipeline
{
    public static List<PipelineStep> Build() => new IGenerationPass[]
    {
        new PlainGroundPass(),
        new DigShorePass(),
        new LandEdgesPass(),
        new RoadPass(),
        new CliffEdgePass(),
        new CaveMouthPass(),
        new SlopePass(),
        new ForestPass(),
        new GroundCoverPass(),
        new MountainEdgePass(),
        new MapCheckPass(),
        new StaticResnapPass(),   // last: the checker may have moved land under objects
    }.Select(p => new PipelineStep(p, p.CreateDefaultParams())).ToList();

    /// <summary>Runs every step; a world has written Height, Biome and Roads before the first one.</summary>
    public static void Run(GenIR ir, IReadOnlyList<PipelineStep> steps, Action<int, PipelineStep>? before = null, CancellationToken cancel = default)
    {
        Validate(steps);
        for (int i = 0; i < steps.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            var step = steps[i];
            before?.Invoke(i, step);
            ir.EnsureField(step.Pass.Writes);
            var report = ir.Reports[step.Pass.Name] = new PassReport { PassName = step.Pass.Name };
            var clock = Stopwatch.StartNew();
            step.Pass.Run(new GenContext { IR = ir, Rng = Stream(ir.Seed, step.Pass.Name), Report = report, Cancellation = cancel }, step.Parameters);
            report.Elapsed = clock.Elapsed;
        }
    }

    public static void Validate(IReadOnlyList<PipelineStep> steps)
    {
        var written = IrFields.Height | IrFields.Biome | IrFields.Roads | IrFields.StaticOps;
        foreach (var step in steps)
        {
            var missing = step.Pass.Reads & ~written;
            if (missing != IrFields.None) throw new InvalidOperationException($"'{step.Pass.Name}' reads {missing}, which no earlier step writes");
            written |= step.Pass.Writes;
        }
    }

    private static Random Stream(ulong seed, string name)
    {
        ulong h = seed ^ 14695981039346656037UL;
        foreach (char c in name) { h ^= c; h *= 1099511628211UL; }
        return new Random(unchecked((int)(h ^ (h >> 32))));
    }
}
