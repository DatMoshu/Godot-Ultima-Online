// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Numerics;
using System.Text.Json.Nodes;

namespace GUO.Renderer.Uohd.Skeletal
{
    using Vector3 = System.Numerics.Vector3;
    using Vector2 = System.Numerics.Vector2;
    // Explicitly opt-in UV texture. RGB8 bytes / 128 are LINEAR multipliers;
    // they are not sRGB colors. Mips and bilinear filtering remain linear.
    internal sealed class CpuSurfaceDetail
    {
        private readonly Vector3[][] _levels;
        private readonly int[] _widths, _heights;
        internal (int Width, int Height, Vector3[][] Levels) GpuTexture => (_widths[0], _heights[0], _levels);
        public readonly Vector2 Scale;
        public readonly Vector2[] Uv;
        public readonly float[] Mask;
        public readonly bool Achromatic = true;
        public readonly bool WrapU, WrapV;

        public CpuSurfaceDetail(JsonNode node, Vector2[] uv, float[] mask, int count)
        {
            if (node is not JsonObject obj || obj.Count != 7 ||
                obj["version"]?.GetValue<int>() != 1 || obj["encoding"]?.GetValue<string>() != "linear-rgb8-gain128" ||
                obj["width"] == null || obj["height"] == null || obj["pixels"] == null || obj["uv_scale"] == null || obj["wrap_axes"] == null)
                throw new ArgumentException("surface_detail_v1: unsupported schema or color encoding");
            int width = obj["width"].GetValue<int>(), height = obj["height"].GetValue<int>();
            if (!Dimension(width) || !Dimension(height))
                throw new ArgumentException("surface_detail_v1: tile dimensions must be powers of two in 2..256");
            var scale = obj["uv_scale"].AsArray();
            if (scale.Count != 2) throw new ArgumentException("surface_detail_v1: invalid UV scale");
            Scale = new Vector2(scale[0].GetValue<float>(), scale[1].GetValue<float>());
            if (!Finite(Scale) || Scale.X <= 0 || Scale.Y <= 0 || Scale.X > 4096 || Scale.Y > 4096)
                throw new ArgumentException("surface_detail_v1: invalid UV scale");
            var wrap = obj["wrap_axes"].AsArray();
            if (wrap.Count != 2) throw new ArgumentException("surface_detail_v1: invalid wrap axes");
            WrapU = wrap[0].GetValue<bool>(); WrapV = wrap[1].GetValue<bool>();
            if ((WrapU && Scale.X != MathF.Round(Scale.X)) || (WrapV && Scale.Y != MathF.Round(Scale.Y)))
                throw new ArgumentException("surface_detail_v1: periodic UV axes require integer repeats");
            string encoded = obj["pixels"].GetValue<string>();
            // Convert.FromBase64String ignores whitespace; disallow it to match the exporter.
            foreach (char c in encoded)
                if (char.IsWhiteSpace(c)) throw new ArgumentException("surface_detail_v1: invalid base64 pixels");
            byte[] bytes = Convert.FromBase64String(encoded);
            if (bytes.Length != width * height * 3)
                throw new ArgumentException("surface_detail_v1: pixel count does not match dimensions");
            if (uv == null || mask == null || uv.Length != count || mask.Length != count)
                throw new ArgumentException("surface_detail_v1: explicit UVs and material mask required");
            for (int i = 0; i < count; i++)
                if (!Finite(uv[i]) || !float.IsFinite(mask[i]) || mask[i] < 0 || mask[i] > 1)
                    throw new ArgumentException("surface_detail_v1: invalid UV or material mask");
            Uv = uv; Mask = mask;
            int levels = 1 + (int)MathF.Log2(Math.Max(width, height));
            _levels = new Vector3[levels][]; _widths = new int[levels]; _heights = new int[levels];
            _levels[0] = new Vector3[width * height]; _widths[0] = width; _heights[0] = height;
            for (int i = 0; i < width * height; i++)
            {
                _levels[0][i] = new Vector3(bytes[i * 3], bytes[i * 3 + 1], bytes[i * 3 + 2]) / 128f;
                if (bytes[i * 3] != bytes[i * 3 + 1] || bytes[i * 3] != bytes[i * 3 + 2]) Achromatic = false;
            }
            for (int l = 1; l < levels; l++)
            {
                int pw = _widths[l - 1], ph = _heights[l - 1];
                int w = _widths[l] = Math.Max(1, pw / 2), h = _heights[l] = Math.Max(1, ph / 2);
                var previous = _levels[l - 1]; var current = _levels[l] = new Vector3[w * h];
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        int x0 = pw > 1 ? x * 2 : 0, x1 = pw > 1 ? x0 + 1 : 0;
                        int y0 = ph > 1 ? y * 2 : 0, y1 = ph > 1 ? y0 + 1 : 0;
                        current[y * w + x] = (previous[y0 * pw + x0] + previous[y1 * pw + x0] +
                                              previous[y0 * pw + x1] + previous[y1 * pw + x1]) * .25f;
                    }
            }
        }

        private static bool Dimension(int n) => n >= 2 && n <= 256 && (n & (n - 1)) == 0;
        private static bool Finite(Vector2 v) => float.IsFinite(v.X) && float.IsFinite(v.Y);

        public Vector2 Unwrap(Vector2 reference, Vector2 other)
        {
            if (WrapU) other.X -= MathF.Floor(other.X - reference.X + .5f);
            if (WrapV) other.Y -= MathF.Floor(other.Y - reference.Y + .5f);
            return other;
        }

        public float Lod(Vector2 dx, Vector2 dy)
        {
            Vector2 texels = Scale * new Vector2(_widths[0], _heights[0]);
            float footprint = MathF.Max((dx * texels).Length(), (dy * texels).Length());
            return Math.Clamp(MathF.Log2(MathF.Max(1, footprint)), 0, _levels.Length - 1);
        }

        private Vector3 Bilinear(int level, Vector2 uv)
        {
            int w = _widths[level], h = _heights[level];
            float x = (uv.X - MathF.Floor(uv.X)) * w - .5f, y = (uv.Y - MathF.Floor(uv.Y)) * h - .5f;
            int ix = (int)MathF.Floor(x), iy = (int)MathF.Floor(y);
            float fx = x - ix, fy = y - iy;
            int x0 = ix & (w - 1), x1 = (ix + 1) & (w - 1), y0 = iy & (h - 1), y1 = (iy + 1) & (h - 1);
            var a = _levels[level];
            return Vector3.Lerp(Vector3.Lerp(a[y0 * w + x0], a[y0 * w + x1], fx),
                                Vector3.Lerp(a[y1 * w + x0], a[y1 * w + x1], fx), fy);
        }

        public Vector3 Sample(Vector2 uv, float lod)
        {
            uv *= Scale;
            lod = Math.Clamp(lod, 0, _levels.Length - 1);
            int lo = (int)lod;
            return Vector3.Lerp(Bilinear(lo, uv), Bilinear(Math.Min(lo + 1, _levels.Length - 1), uv), lod - lo);
        }

        private static float Modulate(float display, float gain)
        {
            display = Math.Clamp(display, 0, 1);
            float linear = display <= .04045f ? display / 12.92f : MathF.Pow((display + .055f) / 1.055f, 2.4f);
            linear = Math.Clamp(linear * gain, 0, 1);
            return linear <= .0031308f ? linear * 12.92f : 1.055f * MathF.Pow(linear, 1 / 2.4f) - .055f;
        }

        public Vector3 Apply(Vector3 display, Vector2 uv, float mask, float lod)
        {
            if (mask <= 0) return display;
            Vector3 gain = Vector3.One + Math.Clamp(mask, 0, 1) * (Sample(uv, lod) - Vector3.One);
            return new Vector3(Modulate(display.X, gain.X), Modulate(display.Y, gain.Y), Modulate(display.Z, gain.Z));
        }
    }
}
