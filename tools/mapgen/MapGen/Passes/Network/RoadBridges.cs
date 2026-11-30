using CentrED.MapGen.IR;
namespace CentrED.MapGen.Passes.Network;

internal static class RoadBridges
{
    // Replace river-bed samples with bank-to-bank deck heights before smoothing. This
    // keeps the approach from dipping into the river while leaving water terrain intact.
    public static bool[] Prepare(GenIR ir, IReadOnlyList<(ushort X, ushort Y)> path, int[] heights, int maxSpan)
    {
        var deck = new bool[path.Count];
        for (int i = 0; i < path.Count; i++)
        {
            if (!RoadPaint.IsWater(ir, ir.Index(path[i].X, path[i].Y))) continue;
            int start = i;
            while (i + 1 < path.Count && RoadPaint.IsWater(ir, ir.Index(path[i + 1].X, path[i + 1].Y))) i++;
            int end = i;
            if (start == 0 || end + 1 == path.Count || end - start + 1 > maxSpan) continue;
            int left = heights[start - 1], right = heights[end + 1];
            for (int k = start; k <= end; k++)
            {
                heights[k] = (int)Math.Round(left + (right - left) * (double)(k - start + 1) / (end - start + 2));
                deck[k] = true;
            }
        }
        return deck;
    }
}
