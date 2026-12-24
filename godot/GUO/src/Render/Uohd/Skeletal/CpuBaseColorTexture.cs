// SPDX-License-Identifier: BSD-2-Clause

using System;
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

        internal Vector2[] Uv;
        internal static CpuBaseColorTexture FromPrimitive(MeshPrimitive primitive, int count)
        {
            var channel = primitive.Material?.FindChannel("BaseColor");
            if (primitive.Material?.Alpha != AlphaMode.OPAQUE || channel?.Texture == null)
                throw new ArgumentException("base_color_texture requires an opaque glTF base color texture");

            Vector4 color = channel.Value.Color;
            return FromChannel(primitive, count, channel.Value, new Vector3(color.X, color.Y, color.Z));
        }

        internal CpuBaseColorTexture WithColorGain(Vector3 gain)
        {
            var variant = (CpuBaseColorTexture)MemberwiseClone();
            variant.Factor *= gain;
            return variant;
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
