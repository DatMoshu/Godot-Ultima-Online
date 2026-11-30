namespace CentrED.MapGen.Passes.Network;

/// <summary>Rasterise supplied line segments without moving their vertices or rerouting them.</summary>
public static class RoadGeometry
{
    public static List<(ushort X, ushort Y)> Densify(IReadOnlyList<(ushort X, ushort Y)> points)
    {
        var result = new List<(ushort X, ushort Y)>();
        if (points.Count == 0) return result;
        result.Add(points[0]);
        for (int i = 1; i < points.Count; i++)
        {
            var a = points[i - 1];
            var b = points[i];
            int dx = b.X - a.X, dy = b.Y - a.Y;
            int steps = Math.Max(Math.Abs(dx), Math.Abs(dy));
            for (int k = 1; k <= steps; k++)
            {
                var p = ((ushort)Math.Round(a.X + dx * (double)k / steps),
                         (ushort)Math.Round(a.Y + dy * (double)k / steps));
                if (result[^1] != p) result.Add(p);
            }
        }
        return result;
    }
}
