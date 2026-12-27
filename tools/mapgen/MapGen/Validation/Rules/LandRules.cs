using GUO.MapGen.IR;
using GUO.MapGen.Pipeline;

namespace GUO.MapGen.Validation.Rules;

/// <summary>No step between neighbouring land cells is higher than MaxStep: the higher cell is lowered until none is left. Water never moves.</summary>
public sealed class StepRule : IMapRule
{
    private const int Sweeps = 16;

    public string Name => "steep steps";

    public void Check(GenIR ir, MapCheckParams p, PassReport report)
    {
        var z = ir.Height_Z!;
        int w = ir.Width, h = ir.Height, fixedSteps = 0;
        // Rows with a step that is too high, to the right or down. A moved cell can spoil a step of its own row and of the row above.
        bool[] rows = new bool[h], again = new bool[h];
        Strips.Each(h, (y1, y2) => { for (int y = y1; y < y2; y++) rows[y] = Spoiled(y); });
        for (int sweep = 0; sweep < Sweeps && rows.Contains(true); sweep++)
        {
            for (int y = 0; y < h; y++)
            {
                if (!rows[y]) continue;
                for (int i = y * w, end = i + w; i < end; i++)
                {
                    if (i + 1 < end) Fix(i, i + 1);
                    if (y + 1 < h) Fix(i, i + w);
                }
            }
            rows = again;
            again = new bool[h];
        }
        if (fixedSteps > 0) report.Notes.Add($"{Name}: {fixedSteps} lowered to {p.MaxStep}");

        bool Spoiled(int y)
        {
            for (int i = y * w, end = i + w; i < end; i++)
                if (i + 1 < end && Math.Abs(z[i] - z[i + 1]) > p.MaxStep || y + 1 < h && Math.Abs(z[i] - z[i + w]) > p.MaxStep) return true;
            return false;
        }

        void Fix(int a, int b)
        {
            if (Math.Abs(z[a] - z[b]) <= p.MaxStep) return;
            var (hi, lo) = z[a] > z[b] ? (a, b) : (b, a);
            if (!ir.IsWater(hi)) Move(hi, z[lo] + p.MaxStep);
            else if (!ir.IsWater(lo)) Move(lo, z[hi] - p.MaxStep);
        }

        void Move(int i, int to)
        {
            z[i] = (sbyte)to;
            int y = i / w;
            rows[y] = again[y] = again[Math.Max(0, y - 1)] = true;
            fixedSteps++;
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
        var land = Strips.Collect<(BiomeId Ground, int Count)>(ir.Height, (y1, y2, found) =>
        {
            var count = new int[256];
            for (int i = y1 * ir.Width; i < y2 * ir.Width; i++)
                if (!ir.IsWater(i) && count[ir.Biome![i]]++ == 0) found.Add(((BiomeId)ir.Biome[i], 0));
            for (int k = 0; k < found.Count; k++) found[k] = (found[k].Ground, count[(byte)found[k].Ground]);
        }).GroupBy(g => g.Ground, g => g.Count).Select(g => (Ground: BiomeNames.Of(g.Key), Count: g.Sum())).OrderByDescending(g => g.Count).ToList();
        int total = land.Sum(g => g.Count);
        if (total == 0) { report.Warnings.Add($"{Name}: the map has no land"); return; }
        report.Notes.Add($"{Name}: " + string.Join(", ", land.Select(g => $"{g.Ground} {100.0 * g.Count / total:F1}%")));
        if (100.0 * land[0].Count / total > TooMuch) report.Warnings.Add($"{Name}: {land[0].Ground} covers {100.0 * land[0].Count / total:F0}% of the land");
    }
}
