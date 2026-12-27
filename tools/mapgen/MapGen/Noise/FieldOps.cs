using System.Numerics;

namespace GUO.MapGen.Noise;

// Small dense-field helpers shared by the terrain/climate/hydrology passes. All work on
// scope-local float or int arrays (index = ly * w + lx) so a pass can allocate scope-sized
// buffers instead of full-IR ones.
public static class FieldOps
{
    /// <summary>fBm of OpenSimplex2 octaves, normalised to roughly [-1, 1].</summary>
    public static double Fbm(OpenSimplex2[] octaves, double x, double y, double frequency, double gain = 0.5, double lacunarity = 2.0)
    {
        double sum = 0, amp = 1, norm = 0, f = frequency;
        foreach (var n in octaves)
        {
            sum += amp * n.Eval(x * f, y * f);
            norm += amp;
            amp *= gain;
            f *= lacunarity;
        }
        return sum / Math.Max(norm, 1e-9);
    }

    /// <summary>Builds <paramref name="count"/> deterministic noise generators from a seed and a salt.</summary>
    public static OpenSimplex2[] Octaves(ulong seed, ulong salt, int count)
    {
        var arr = new OpenSimplex2[Math.Max(1, count)];
        for (int o = 0; o < arr.Length; o++)
            arr[o] = new OpenSimplex2(unchecked((long)(seed ^ (salt * (ulong)(o + 1)))));
        return arr;
    }

    /// <summary>Separable box blur (radius r) in place, edge-clamped. O(w*h) per pass regardless of r.</summary>
    public static void BoxBlur(float[] f, int w, int h, int r, int passes = 1)
    {
        if (r <= 0 || passes <= 0) return;
        var tmp = new float[f.Length];
        for (int p = 0; p < passes; p++)
        {
            // Horizontal: f -> tmp
            for (int y = 0; y < h; y++)
            {
                int row = y * w;
                double acc = 0;
                for (int k = -r; k <= r; k++) acc += f[row + Math.Clamp(k, 0, w - 1)];
                for (int x = 0; x < w; x++)
                {
                    tmp[row + x] = (float)(acc / (2 * r + 1));
                    acc += f[row + Math.Min(x + r + 1, w - 1)] - f[row + Math.Max(x - r, 0)];
                }
            }
            // Vertical: tmp -> f
            for (int x = 0; x < w; x++)
            {
                double acc = 0;
                for (int k = -r; k <= r; k++) acc += tmp[Math.Clamp(k, 0, h - 1) * w + x];
                for (int y = 0; y < h; y++)
                {
                    f[y * w + x] = (float)(acc / (2 * r + 1));
                    acc += tmp[Math.Min(y + r + 1, h - 1) * w + x] - tmp[Math.Max(y - r, 0) * w + x];
                }
            }
        }
    }

    /// <summary>
    /// Steps from the nearest cell whose mark is <paramref name="from"/>, by straight steps only or by diagonal ones
    /// too; <see cref="Far"/> when there is no such cell. Two sweeps over the rows, then two along each row.
    /// </summary>
    public static ushort[] Distance(bool[] mark, bool from, int w, int h, bool diagonal)
    {
        var d = new ushort[w * h];
        Pipeline.Strips.Each(h, (y1, y2) => { for (int i = y1 * w; i < y2 * w; i++) d[i] = mark[i] == from ? (ushort)0 : Far; });
        for (int y = 1; y < h; y++) Step(d.AsSpan((y - 1) * w, w), d.AsSpan(y * w, w), diagonal);
        for (int y = h - 2; y >= 0; y--) Step(d.AsSpan((y + 1) * w, w), d.AsSpan(y * w, w), diagonal);
        Pipeline.Strips.Each(h, (y1, y2) =>
        {
            for (int y = y1; y < y2; y++)
            {
                var row = d.AsSpan(y * w, w);
                for (int x = 1; x < w; x++) row[x] = (ushort)Math.Min(row[x], row[x - 1] + 1);
                for (int x = w - 2; x >= 0; x--) row[x] = (ushort)Math.Min(row[x], row[x + 1] + 1);
            }
        });
        return d;
    }

    public const ushort Far = ushort.MaxValue;

    // One step from the row beside this one.
    private static void Step(ReadOnlySpan<ushort> beside, Span<ushort> row, bool diagonal)
    {
        int w = row.Length, x = 1;
        Vector<ushort> last = new(Far - 1), one = Vector<ushort>.One;
        for (; x + Vector<ushort>.Count < w; x += Vector<ushort>.Count)
        {
            var near = new Vector<ushort>(beside[x..]);
            if (diagonal) near = Vector.Min(near, Vector.Min(new Vector<ushort>(beside[(x - 1)..]), new Vector<ushort>(beside[(x + 1)..])));
            Vector.Min(new Vector<ushort>(row[x..]), Vector.Min(near, last) + one).CopyTo(row[x..]);
        }
        One(row, beside, 0);
        for (; x < w; x++) One(row, beside, x);

        void One(Span<ushort> row, ReadOnlySpan<ushort> beside, int x)
        {
            int near = beside[x];
            if (diagonal && x > 0) near = Math.Min(near, beside[x - 1]);
            if (diagonal && x < w - 1) near = Math.Min(near, beside[x + 1]);
            row[x] = (ushort)Math.Min(row[x], near + 1);
        }
    }

    /// <summary>
    /// Chamfer (3-4) distance transform of a mask, in units of 1/3 cell: 0 outside the mask,
    /// growing inward from the mask boundary. One forward + one backward sweep, no per-region work.
    /// </summary>
    public static int[] ChamferInside(bool[] mask, int w, int h)
    {
        const int Inf = int.MaxValue / 4;
        var d = new int[mask.Length];
        for (int i = 0; i < d.Length; i++) d[i] = mask[i] ? Inf : 0;
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            int i = y * w + x;
            if (d[i] == 0) continue;
            int b = d[i];
            b = Math.Min(b, x > 0 ? d[i - 1] + 3 : 3);
            b = Math.Min(b, y > 0 ? d[i - w] + 3 : 3);
            b = Math.Min(b, x > 0 && y > 0 ? d[i - w - 1] + 4 : 4);
            b = Math.Min(b, x < w - 1 && y > 0 ? d[i - w + 1] + 4 : 4);
            d[i] = b;
        }
        for (int y = h - 1; y >= 0; y--)
        for (int x = w - 1; x >= 0; x--)
        {
            int i = y * w + x;
            if (d[i] == 0) continue;
            int b = d[i];
            b = Math.Min(b, x < w - 1 ? d[i + 1] + 3 : 3);
            b = Math.Min(b, y < h - 1 ? d[i + w] + 3 : 3);
            b = Math.Min(b, x < w - 1 && y < h - 1 ? d[i + w + 1] + 4 : 4);
            b = Math.Min(b, x > 0 && y < h - 1 ? d[i + w - 1] + 4 : 4);
            d[i] = b;
        }
        return d;
    }

    /// <summary>Deterministic per-cell hash in [0, 2^32).</summary>
    public static uint Hash(int x, int y, ulong seed)
    {
        uint h = unchecked((uint)(x * 73856093) ^ (uint)(y * 19349663) ^ (uint)seed ^ (uint)(seed >> 32));
        h ^= h >> 16; h *= 0x7feb352dU;
        h ^= h >> 15; h *= 0x846ca68bU;
        h ^= h >> 16;
        return h;
    }
}
