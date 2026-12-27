using GUO.MapGen.IR;

namespace GUO.MapGen.Pipeline;

/// <summary>
/// Runs work over strips of 64 rows on up to eight threads. What the strips collect is joined from top to bottom, so
/// the result never depends on the threads. A strip may only write its own cells.
/// </summary>
internal static class Strips
{
    private const int Rows = 64, Threads = 8;

    /// <summary>Calls work(first row, row after the last) for every strip.</summary>
    public static void Each(int height, Action<int, int> work, CancellationToken cancel = default) =>
        Parallel.For(0, (height + Rows - 1) / Rows, new ParallelOptions { MaxDegreeOfParallelism = Threads, CancellationToken = cancel },
            k => work(k * Rows, Math.Min(height, (k + 1) * Rows)));

    /// <summary>Like <see cref="Each"/>; everything the strips add to their list, in order.</summary>
    public static List<T> Collect<T>(int height, Action<int, int, List<T>> work, CancellationToken cancel = default)
    {
        var parts = new List<T>[(height + Rows - 1) / Rows];
        Each(height, (y1, y2) => work(y1, y2, parts[y1 / Rows] = new List<T>()), cancel);
        var all = new List<T>(parts.Sum(p => p.Count));
        foreach (var part in parts) all.AddRange(part);
        return all;
    }

    /// <summary>Like <see cref="Collect{T}"/>, and each strip has its own random stream, fixed by the map seed and the name.</summary>
    public static List<T> Scatter<T>(GenIR ir, string name, CancellationToken cancel, Action<int, int, Random, List<T>> work) =>
        Collect<T>(ir.Height, (y1, y2, found) =>
        {
            ulong seed = ir.Seed ^ (ulong)(y1 / Rows + 1) * 0x9E3779B97F4A7C15UL ^ StableHash(name);
            work(y1, y2, new Random(unchecked((int)(seed ^ (seed >> 32)))), found);
        }, cancel);

    // FNV-1a: the same in every process, unlike string.GetHashCode.
    private static ulong StableHash(string text)
    {
        ulong h = 14695981039346656037UL;
        foreach (char ch in text) { h ^= ch; h *= 1099511628211UL; }
        return h;
    }
}
