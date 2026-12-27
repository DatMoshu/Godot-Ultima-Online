using GUO.MapGen.IR;

namespace GUO.MapGen.Validation.Rules;

/// <summary>No step between neighbouring land cells is higher than MaxStep: the higher cell is lowered until none is left. Water never moves.</summary>
public sealed class StepRule : IMapRule
{
    private const int Sweeps = 16;

    public string Name => "steep steps";

    public void Check(GenIR ir, MapCheckParams p, PassReport report)
    {
        var z = ir.Height_Z!;
        int w = ir.Width, n = ir.TileCount, fixedSteps = 0;
        for (int sweep = 0; sweep < Sweeps; sweep++)
        {
            int changed = 0;
            for (int i = 0; i < n; i++)
            {
                if (i % w + 1 < w) changed += Fix(i, i + 1);
                if (i + w < n) changed += Fix(i, i + w);
            }
            fixedSteps += changed;
            if (changed == 0) break;
        }
        if (fixedSteps > 0) report.Notes.Add($"{Name}: {fixedSteps} lowered to {p.MaxStep}");

        int Fix(int a, int b)
        {
            if (Math.Abs(z[a] - z[b]) <= p.MaxStep) return 0;
            var (hi, lo) = z[a] > z[b] ? (a, b) : (b, a);
            if (!ir.IsWater(hi)) z[hi] = (sbyte)(z[lo] + p.MaxStep);
            else if (!ir.IsWater(lo)) z[lo] = (sbyte)(z[hi] - p.MaxStep);
            else return 0;
            return 1;
        }
    }
}

/// <summary>Reports the share of each ground on dry land, and warns when one of them covers almost everything.</summary>
public sealed class GroundMixRule : IMapRule
{
    private const double TooMuch = 92;

    public string Name => "ground mix";

    public void Check(GenIR ir, MapCheckParams p, PassReport report)
    {
        var land = Enumerable.Range(0, ir.TileCount).Where(i => !ir.IsWater(i)).GroupBy(i => (BiomeId)ir.Biome![i])
            .Select(g => (Ground: BiomeNames.Of(g.Key), Count: g.Count())).OrderByDescending(g => g.Count).ToList();
        int total = land.Sum(g => g.Count);
        if (total == 0) { report.Warnings.Add($"{Name}: the map has no land"); return; }
        report.Notes.Add($"{Name}: " + string.Join(", ", land.Select(g => $"{g.Ground} {100.0 * g.Count / total:F1}%")));
        if (100.0 * land[0].Count / total > TooMuch) report.Warnings.Add($"{Name}: {land[0].Ground} covers {100.0 * land[0].Count / total:F0}% of the land");
    }
}
