// SPDX-License-Identifier: BSD-2-Clause

using System;
using System.Buffers.Binary;
using System.IO;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace GUO.Renderer.Uohd.Skeletal
{
    using Vector2 = System.Numerics.Vector2;
    using Vector4 = System.Numerics.Vector4;
    // The body hash binds the atlas to an exact mesh and its original index and vertex order.
    // Version 2 modulates the legacy surface. Version 3 supplies painted diffuse color.
    internal sealed class BodySkinDetail
    {

        internal static void Load(GltfModel model)
        {
            if (Path.GetFileName(model.Path) is not ("body_400.glb" or "body_401.glb") ||
                Path.GetFileName(Path.GetDirectoryName(model.Path)) != "bodies")
                return;

            string path = Path.ChangeExtension(model.Path, ".skin-detail.json");
            if (!File.Exists(path))
                return;

            try
            {
                if (model.Meshes.Count != 1)
                    throw new InvalidDataException("Expected one body mesh.");
                CpuSkinnedMesh mesh = model.Meshes[0];
                if (!mesh.Shading.Gouraud16 || mesh.Unlit || mesh.Albedo == null ||
                    mesh.BaseColorTexture != null || mesh.SurfaceDetail != null)
                    throw new InvalidDataException("Expected a lit Gouraud16 body with vertex albedo.");
                using FileStream stream = File.OpenRead(path);
                if (stream.Length > 2 * 1024 * 1024)
                    throw new InvalidDataException("Skin detail file exceeds 2 MiB.");
                var detail = Parse(JsonNode.Parse(stream), model.SourceDigest.Value, mesh.Positions.Length, mesh.Indices);
                if (detail.Painted && mesh.Shading.Material)
                    throw new InvalidDataException("Painted bodies require the standard Gouraud16 light profile.");
                mesh.SkinDetail = detail;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or
                InvalidOperationException or FormatException or ArgumentException)
            {
                GltfAssetManager.Warn($"Skin detail {path} ignored: {ex.Message}");
            }
        }

        internal static BodySkinDetail Parse(JsonNode node, string bodyDigest, int vertices, ReadOnlySpan<int> indices)
        {
            if (node is not JsonObject obj || obj["version"]?.GetValue<int>() is not (2 or 3) ||
                !string.Equals(obj["body_sha256"]?.GetValue<string>(), bodyDigest, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Unsupported schema or body SHA-256 mismatch.");

            int width = obj["width"]?.GetValue<int>() ?? 0, height = obj["height"]?.GetValue<int>() ?? 0;
            bool painted = obj["version"].GetValue<int>() == 3;
            int maxSize = painted ? 512 : 256;
            if (!ValidDimension(width, maxSize) || !ValidDimension(height, maxSize))
                throw new InvalidDataException($"Texture dimensions must be powers of two from 2 to {maxSize}.");
            byte[] pixels = ReadBytes(obj, painted ? "rgba8" : "linear_gain8"), uvBytes = ReadBytes(obj, "uv16_le");
            if (pixels.Length != width * height * (painted ? 4 : 1) ||
                (uvBytes.Length != vertices * 4 && uvBytes.Length != indices.Length * 4))
                throw new InvalidDataException("Atlas pixels or UV count disagree with the declared dimensions or mesh.");

            var uv = new Vector2[uvBytes.Length / 4];
            for (int i = 0; i < uv.Length; i++)
            {
                ReadOnlySpan<byte> pair = uvBytes.AsSpan(i * 4, 4);
                uv[i] = new Vector2(BinaryPrimitives.ReadUInt16LittleEndian(pair),
                    BinaryPrimitives.ReadUInt16LittleEndian(pair[2..])) / ushort.MaxValue;
            }
            return new BodySkinDetail(width, height, pixels, uv, uv.Length != vertices, indices, painted);
        }

        private static bool ValidDimension(int size, int maxSize) => size >= 2 && size <= maxSize && (size & (size - 1)) == 0;

        private static byte[] ReadBytes(JsonObject obj, string name)
        {
            string encoded = obj[name]?.GetValue<string>() ?? throw new InvalidDataException($"Missing {name}.");
            return Convert.FromBase64String(encoded);
        }

        private BodySkinDetail(int width, int height, byte[] pixels, Vector2[] uv, bool perCorner,
            ReadOnlySpan<int> indices, bool painted)
        {
            Width = width;
            Height = height;
            _texels = new Vector4[width * height];
            for (int i = 0; i < _texels.Length; i++)
            {
                if (!painted)
                {
                    _texels[i].X = pixels[i] / 128f;
                    continue;
                }
                // BodyPaint in MobileMesh.fx filters premultiplied linear
                // colour, so unpainted padding cannot bleed into the face.
                int p = i * 4;
                float alpha = pixels[p + 3] / 255f;
                if (alpha == 0) continue;
                var c = Godot.Color.Color8(pixels[p], pixels[p + 1], pixels[p + 2]).SrgbToLinear();
                _texels[i] = new Vector4(c.R, c.G, c.B, 1) * alpha;
            }
            Painted = painted;
            // A skin UV seam can split a body vertex. Retain the original face
            // order so clothing masks and morph weights still address the rig.
            Indices = new int[indices.Length];
            var map = new System.Collections.Generic.Dictionary<(int, Vector2), int>();
            for (int i = 0; i < indices.Length; i++)
            {
                int vertex = indices[i];
                var key = (vertex, uv[perCorner ? i : vertex]);
                if (!map.TryGetValue(key, out int index))
                {
                    index = map.Count;
                    map.Add(key, index);
                }
                Indices[i] = index;
            }
            Vertices = new (int, Vector2)[map.Count];
            foreach (var (key, index) in map) Vertices[index] = key;
        }

        // The rasterizer calls this at each visible subsample. Tabulate
        // the transfer functions once, outside the hot loop.
        private static readonly float[] Display = Transfer(true), Gain = Transfer(false);
        private static float[] Transfer(bool display)
        {
            var values = new float[4097];
            for (int i = 0; i < values.Length; i++)
            {
                float x = i / 4096f;
                values[i] = display ? x <= .0031308f ? 12.92f * x : 1.055f * MathF.Pow(x, 1 / 2.4f) - .055f
                    : MathF.Pow(x * 2, 1 / 2.4f);
            }
            return values;
        }

        internal Godot.Color Shade(Godot.Vector2 uv, Godot.Color tint, ref bool painted)
        {
            float x = Math.Clamp(uv.X * Width - .5f, 0, Width - 1);
            float y = Math.Clamp(uv.Y * Height - .5f, 0, Height - 1);
            int left = (int)x, right = Math.Min(left + 1, Width - 1);
            int top = (int)y * Width, bottom = Math.Min((int)y + 1, Height - 1) * Width;
            var texel = Vector4.Lerp(
                Vector4.Lerp(_texels[top + left], _texels[top + right], x - left),
                Vector4.Lerp(_texels[bottom + left], _texels[bottom + right], x - left), y - (int)y);
            if (!Painted)
                return (tint * Gain[(int)(texel.X * 2048 + .5f)]).Clamp();
            if (texel.W <= 0) return tint;
            painted = true;
            float k = 4096 / texel.W;
            static float Encode(float index) => Display[Math.Clamp((int)(index + .5f), 0, 4096)];
            var color = new Godot.Color(Encode(texel.X * k), Encode(texel.Y * k), Encode(texel.Z * k));
            return tint.Lerp(color * tint.A, texel.W).Clamp();
        }

        private readonly int Width, Height;
        internal readonly bool Painted;
        private readonly Vector4[] _texels;
        internal readonly (int Vertex, Vector2 Uv)[] Vertices;
        internal readonly int[] Indices;
    }
}
