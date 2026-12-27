using System.Collections.Concurrent;
using GUO.MapGen.IR;

namespace GUO.MapGen.Passes.Scatter;

/// <summary>Runs work over 64-row chunks in parallel, each with its own seeded random stream, and joins the results in chunk order.</summary>
internal static class Chunks
{
    private const int Rows = 64;

    public static List<T> Run<T>(GenIR ir, string salt, CancellationToken cancel, Action<int, int, Random, Action<T>> work)
    {
        int count = (ir.Height + Rows - 1) / Rows;
        var results = new List<T>[count];
        Parallel.For(0, count, new ParallelOptions { CancellationToken = cancel }, c =>
        {
            ulong seed = ir.Seed ^ (ulong)(c + 1) * 0x9E3779B97F4A7C15UL ^ StableHash(salt);
            var list = results[c] = new List<T>();
            work(c * Rows, Math.Min(ir.Height, (c + 1) * Rows) - 1, new Random(unchecked((int)(seed ^ (seed >> 32)))), list.Add);
        });
        return results.SelectMany(r => r).ToList();
    }

    // FNV-1a: the same in every process, unlike string.GetHashCode.
    private static ulong StableHash(string text)
    {
        ulong h = 14695981039346656037UL;
        foreach (char ch in text) { h ^= ch; h *= 1099511628211UL; }
        return h;
    }
}
