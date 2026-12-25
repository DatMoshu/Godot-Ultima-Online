// SPDX-License-Identifier: BSD-2-Clause
using System;

namespace GUO.Renderer.Uohd.Skeletal
{
    using Vector3 = System.Numerics.Vector3;
    // A small light-space depth map per posed mesh. Built only on a pose-cache miss.
    // Camera-space positions are independent of perspective, screen zoom and the world floor.
    internal sealed class MobileSelfShadow
    {
        private const int Size = 72;
        private readonly float[] _depth = new float[Size * Size];
        private Vector3[] _points = Array.Empty<Vector3>();

        internal void Build(Vector3[] positions, int count, int[] indices, Vector3 light)
        {
            if (_points.Length < count) _points = new Vector3[count];
            Array.Fill(_depth, float.NegativeInfinity);
            var axis = MathF.Abs(light.Y) > .95f ? Vector3.UnitX : Vector3.UnitY;
            var u = Vector3.Normalize(Vector3.Cross(axis, light));
            var v = Vector3.Cross(light, u);
            Vector3 lo = new(float.PositiveInfinity), hi = new(float.NegativeInfinity);
            for (int i = 0; i < count; i++)
            {
                Vector3 p = positions[i];
                var q = new Vector3(Vector3.Dot(p, u), Vector3.Dot(p, v), Vector3.Dot(p, light));
                lo = Vector3.Min(lo, q);
                hi = Vector3.Max(hi, q);
                _points[i] = q;
            }

            float scale = (Size - 4) / MathF.Max(.001f, MathF.Max(hi.X - lo.X, hi.Y - lo.Y));
            for (int i = 0; i < count; i++)
                _points[i] = (_points[i] - lo) * scale + Vector3.One;

            for (int i = 0; i + 2 < indices.Length; i += 3)
            {
                Vector3 a = _points[indices[i]], b = _points[indices[i + 1]], c = _points[indices[i + 2]];
                Vector3 ab = b - a, ac = c - a;
                float det = ab.X * ac.Y - ac.X * ab.Y;
                if (MathF.Abs(det) < .01f) continue;
                Vector3 min = Vector3.Min(a, Vector3.Min(b, c)), max = Vector3.Max(a, Vector3.Max(b, c));
                int x0 = (int)MathF.Ceiling(min.X), x1 = (int)max.X;
                int y0 = (int)MathF.Ceiling(min.Y), y1 = (int)max.Y;
                if (x0 > x1 || y0 > y1) continue;
                float inv = 1f / det;
                for (int y = y0; y <= y1; y++)
                {
                    float s = ((x0 - a.X) * ac.Y - (y - a.Y) * ac.X) * inv;
                    float t = ((y - a.Y) * ab.X - (x0 - a.X) * ab.Y) * inv;
                    for (int x = x0; x <= x1; x++, s += ac.Y * inv, t -= ab.Y * inv)
                    {
                        if (s < 0 || t < 0 || s + t > 1) continue;
                        int k = y * Size + x;
                        _depth[k] = MathF.Max(_depth[k], a.Z + s * ab.Z + t * ac.Z);
                    }
                }
            }
        }

        // Bilinear percentage-closer filtering. Bias grows at grazing angles to
        // suppress self-intersections on the receiving face.
        internal float Coverage(int index, float cosine)
        {
            Vector3 q = _points[index];
            int x = (int)q.X, y = (int)q.Y, k = y * Size + x;
            float dx = q.X - x, dy = q.Y - y;
            float z = q.Z + .62f + 1.65f * (1 - MathF.Abs(cosine));
            float Tap(int i) => Math.Clamp((_depth[i] - z) * .66f, 0f, 1f);
            return (1 - dy) * ((1 - dx) * Tap(k) + dx * Tap(k + 1))
                + dy * ((1 - dx) * Tap(k + Size) + dx * Tap(k + Size + 1));
        }
    }
}
