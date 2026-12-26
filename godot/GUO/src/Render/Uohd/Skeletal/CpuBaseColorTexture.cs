// SPDX-License-Identifier: BSD-2-Clause

using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Numerics;
using SharpGLTF.Schema2;
namespace GUO.Renderer.Uohd.Skeletal
{
    using Vector4 = System.Numerics.Vector4;
    using Vector3 = System.Numerics.Vector3;
    using Vector2 = System.Numerics.Vector2;
    internal sealed class CpuBaseColorTexture
    {
        internal byte[] Bytes;
        internal Vector3 Factor;
        internal byte[] Specular;
        internal float SpecularFactor;
        private string[] _regions;
        private Vector3[] _gains;

        internal Vector2[] Uv;
        internal static CpuBaseColorTexture FromPrimitive(MeshPrimitive primitive, int count, JsonArray regions)
        {
            var channel = primitive.Material?.FindChannel("BaseColor");
            if (primitive.Material?.Alpha != AlphaMode.OPAQUE || channel?.Texture == null)
                throw new ArgumentException("base_color_texture requires an opaque glTF base color texture");

            Vector4 color = channel.Value.Color;
            var texture = FromChannel(primitive, count, channel.Value, new Vector3(color.X, color.Y, color.Z));
            if (regions != null) texture.ReadRegions(regions);
            if (primitive.Material.FindChannel("SpecularFactor") is { Texture: not null } spec)
            {
                var finish = FromChannel(primitive, count, spec, Vector3.One);
                // The world surface emits a single UV per resolved pixel. Ignore
                // unrelated detail maps instead of sampling the wrong atlas.
                if (texture.Uv.AsSpan().SequenceEqual(finish.Uv))
                {
                    texture.Specular = finish.Bytes;
                    texture.SpecularFactor = spec.GetFactor("SpecularFactor");
                }
            }
            return texture;
        }

        internal void ReadRegions(JsonArray regions)
        {
            if (regions.Count is < 1 or > 255) throw new ArgumentException("Invalid palette size");
            _regions = new string[regions.Count];
            for (int i = 0; i < regions.Count; ++i)
            {
                string name = regions[i]?.GetValue<string>();
                if (string.IsNullOrWhiteSpace(name) || Array.IndexOf(_regions, name) >= 0)
                    throw new ArgumentException("Palette region names must be distinct and nonempty");
                _regions[i] = name;
            }
        }

        internal CpuBaseColorTexture WithColorGain(Vector3 gain, IReadOnlyDictionary<string, Vector3> palette)
        {
            var variant = (CpuBaseColorTexture)MemberwiseClone();
            variant._gains = new Vector3[(_regions?.Length ?? 0) + 1];
            Array.Fill(variant._gains, gain);
            if (palette != null)
                foreach (var (name, value) in palette)
                {
                    int index = _regions == null ? -1 : Array.IndexOf(_regions, name);
                    if (index < 0) throw new ArgumentException($"Unknown palette region {name}");
                    variant._gains[index + 1] = value;
                }
            return variant;
        }

        // Opaque atlases encode the palette index in inverted alpha. Resolve
        // in linear light before filtering, then free alpha for the finish mask.
        internal void ApplyPalette(byte[] rgba)
        {
            if (_gains == null) return;
            var lookup = new byte[_gains.Length * 768];
            int j = 0;
            foreach (Vector3 gain in _gains)
                foreach (float factor in new[] { gain.X, gain.Y, gain.Z })
                    for (int i = 0; i < 256; i++)
                    {
                        float c = i / 255f;
                        float x = (c <= .04045f ? c / 12.92f : MathF.Pow((c + .055f) / 1.055f, 2.4f)) * factor;
                        float value = x <= .0031308f ? x * 12.92f : 1.055f * MathF.Pow(x, 1 / 2.4f) - .055f;
                        lookup[j++] = (byte)Math.Clamp(MathF.Round(255 * value), 0, 255);
                    }
            for (int i = 0; i < rgba.Length; i += 4)
            {
                int region = _regions == null ? 0 : 255 - rgba[i + 3];
                if (region >= _gains.Length) throw new System.IO.InvalidDataException("Unknown atlas palette index");
                int offset = region * 768;
                rgba[i] = lookup[offset + rgba[i]];
                rgba[i + 1] = lookup[offset + 256 + rgba[i + 1]];
                rgba[i + 2] = lookup[offset + 512 + rgba[i + 2]];
            }
        }

        private static CpuBaseColorTexture FromChannel(MeshPrimitive primitive, int count, MaterialChannel channel,
            Vector3 factor)
        {
            var transform = channel.TextureTransform;
            int uvSet = transform?.TextureCoordinateOverride ?? channel.TextureCoordinate;
            var sourceUv = primitive.GetVertexAccessor($"TEXCOORD_{uvSet}")?.AsVector2Array();
            if (sourceUv == null || sourceUv.Count != count)
                throw new ArgumentException("Mobile textures require per-vertex UVs");

            var uv = new Vector2[count];
            sourceUv.CopyTo(uv, 0);
            if (transform != null)
            {
                var matrix = Matrix3x2.CreateScale(transform.Scale) * Matrix3x2.CreateRotation(transform.Rotation)
                    * Matrix3x2.CreateTranslation(transform.Offset);
                for (int i = 0; i < uv.Length; i++)
                    uv[i] = Vector2.Transform(uv[i], matrix);
            }
            foreach (Vector2 coordinate in uv)
                if (!float.IsFinite(coordinate.X) || !float.IsFinite(coordinate.Y))
                    throw new ArgumentException("Mobile texture UVs must be finite");

            Texture texture = channel.Texture;
            return new CpuBaseColorTexture { Bytes = texture.PrimaryImage.Content.Content.ToArray(), Uv = uv, Factor = factor };
        }
    }
}
