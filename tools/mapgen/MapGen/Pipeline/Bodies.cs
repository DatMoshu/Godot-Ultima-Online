namespace GUO.MapGen.Pipeline;

/// <summary>The connected bodies of a kind of cell (straight neighbours), kept as runs along the rows: a sea is thousands of runs, not millions of cells.</summary>
internal static class Bodies
{
    /// <summary>Cells <paramref name="From"/> up to, but not with, <paramref name="To"/>; they lie in one row.</summary>
    public readonly record struct Run(int From, int To);

    public static List<List<Run>> Find(int width, int height, Func<int, bool> isPart)
    {
        var runs = Strips.Collect<Run>(height, (y1, y2, found) =>
        {
            for (int y = y1; y < y2; y++)
            for (int i = y * width, end = i + width; i < end; i++)
            {
                if (!isPart(i)) continue;
                int from = i++;
                while (i < end && isPart(i)) i++;
                found.Add(new Run(from, i));
            }
        });

        // A run belongs to the body of every run it touches in the row above.
        var parent = new int[runs.Count];
        for (int k = 0, above = 0; k < runs.Count; k++)
        {
            parent[k] = k;
            int from = runs[k].From - width, to = runs[k].To - width;
            while (runs[above].To <= from) above++;
            for (int a = above; a < k && runs[a].From < to; a++)
            {
                int one = Root(a), two = Root(k);
                parent[Math.Max(one, two)] = Math.Min(one, two);
            }
        }

        var bodies = new List<List<Run>>();
        var number = new int[runs.Count];
        for (int k = 0; k < runs.Count; k++)
        {
            int root = Root(k);
            if (root == k) { number[k] = bodies.Count; bodies.Add(new()); }
            bodies[number[root]].Add(runs[k]);
        }
        return bodies;

        int Root(int k)
        {
            while (parent[k] != k) k = parent[k] = parent[parent[k]];
            return k;
        }
    }
}
