// SPDX-License-Identifier: BSD-2-Clause

using System;
using System.IO;
using System.Numerics;

namespace GUO.Renderer.Uohd.Skeletal
{
    using Vector3 = System.Numerics.Vector3;
    using Vector2 = System.Numerics.Vector2;
    /// <summary>
    /// A height field of the posed horse's upper surface in glTF Y-up metres.
    /// The mounted skirt can bridge the saddle and hang down either flank.
    /// Each pose worker owns this buffer. No geometry depends on the viewing direction.
    /// </summary>
    internal sealed class MountedClothFit
    {
        private const float Cell = 0.035f;
        private const float MinX = -1.0f, MinZ = -2.0f;
        private const int Width = 58, Length = 116;
        private const float MinimumSurfaceY = 0.85f;
        private const float Clearance = 0.045f;
        private const string HalfApronModel = "anim_0466.glb";
        private readonly float[] _top = new float[Width * Length];
        private float _seatZ;
        private float _skirtTop;
        private bool _hasSurface;
        // A jumping horse (rear, launch, air, landing) tilts and lifts its saddle, and the rider with it
        // (PoseBuilder.SaddleMotion). The fit works in the saddle's frame then, where the horse
        // stands level as in the ridden stand: otherwise a rearing neck reads as surface under the
        // skirt and lifts the robe's front up past the rider's head.
        private bool _saddled;
        private Matrix4x4 _saddle, _unsaddle;
        private Vector3[] _normalsBeforeLift = Array.Empty<Vector3>();
        private Vector3[] _normalsAfterLift = Array.Empty<Vector3>();

        // Body 400 supplies a straddled pelvis for walk, run, idle, melee, bow and crossbow.
        internal static bool Supports(ushort rider, byte action) => rider == 400 && action is >= 23 and <= 29;

        internal static bool IsGarment(GltfModel model, out bool cloak)
        {
            ReadOnlySpan<char> file = Path.GetFileName(model.Path.AsSpan());
            cloak = file is "anim_0468.glb";
            // These animation families share their fit across tile aliases.
            return cloak || file is "anim_0447.glb" or "anim_0448.glb" or HalfApronModel or "anim_0469.glb" or "anim_0970.glb" or "anim_0987.glb";
        }

        internal static bool IsApron(GltfModel model) => Path.GetFileName(model.Path.AsSpan()) is HalfApronModel;

        internal void Begin(float seatZ, Matrix4x4? saddle = null)
        {
            _seatZ = seatZ;
            _saddled = saddle.HasValue && Matrix4x4.Invert(saddle.Value, out _unsaddle);
            if (_saddled) _saddle = saddle.Value;
            _skirtTop = float.PositiveInfinity;
            _hasSurface = false;
            Array.Fill(_top, float.NegativeInfinity);
        }

        internal void Complete()
        {
            // Measure the saddle band immediately behind the pelvis. High
            // samples farther forward belong to the neck and could otherwise
            // pull the folded edge of a closed skirt up toward the mane.
            float saddle = float.NegativeInfinity;
            int x = (int)MathF.Round(-MinX / Cell);
            int z = Math.Clamp((int)MathF.Round((_seatZ - 0.10f - MinZ) / Cell), 1, Length - 2);
            for (int j = z - 1; j <= z + 1; j++)
            for (int i = x - 2; i <= x + 2; i++)
                saddle = MathF.Max(saddle, _top[i + j * Width]);

            if (float.IsFinite(saddle))
                _skirtTop = saddle + 0.065f + Clearance;
        }

        internal void AddSurface(CpuSkinnedMesh mesh, Vector3[] positions)
        {
            int[] indices = mesh.Indices;

            for (int i = 0; i < indices.Length; i += 3)
            {
                Vector3 a = positions[indices[i]], b = positions[indices[i + 1]], c = positions[indices[i + 2]];
                if (_saddled)
                {
                    a = Vector3.Transform(a, _unsaddle);
                    b = Vector3.Transform(b, _unsaddle);
                    c = Vector3.Transform(c, _unsaddle);
                }
                if (MathF.Max(a.Y, MathF.Max(b.Y, c.Y)) < MinimumSurfaceY)
                    continue;

                float ax = b.X - a.X, az = b.Z - a.Z;
                float bx = c.X - a.X, bz = c.Z - a.Z;
                float det = ax * bz - az * bx;
                if (MathF.Abs(det) < 1e-7f)
                    continue;

                int x0 = Math.Max(0, (int)MathF.Ceiling((MathF.Min(a.X, MathF.Min(b.X, c.X)) - MinX) / Cell));
                int z0 = Math.Max(0, (int)MathF.Ceiling((MathF.Min(a.Z, MathF.Min(b.Z, c.Z)) - MinZ) / Cell));
                int x1 = Math.Min(Width - 1, (int)MathF.Floor((MathF.Max(a.X, MathF.Max(b.X, c.X)) - MinX) / Cell));
                int z1 = Math.Min(Length - 1, (int)MathF.Floor((MathF.Max(a.Z, MathF.Max(b.Z, c.Z)) - MinZ) / Cell));

                for (int z = z0; z <= z1; z++)
                for (int x = x0; x <= x1; x++)
                {
                    float px = MinX + x * Cell - a.X, pz = MinZ + z * Cell - a.Z;
                    float u = (px * bz - pz * bx) / det, v = (ax * pz - az * px) / det;

                    if (u >= -1e-5f && v >= -1e-5f && u + v <= 1.00001f)
                    {
                        float y = a.Y + (b.Y - a.Y) * u + (c.Y - a.Y) * v;
                        int index = x + z * Width;
                        if (y >= MinimumSurfaceY && y > _top[index])
                        {
                            _top[index] = y;
                            _hasSurface = true;
                        }
                    }
                }
            }
        }

        // Taper beyond the finite horse surface. At a flank this lets the cloth
        // return to its free-hanging height without a hard edge in the deformer.
        private float Overlap(Vector3 position, float heightLimit = float.PositiveInfinity)
        {
            int ix = (int)MathF.Round((position.X - MinX) / Cell);
            int iz = (int)MathF.Round((position.Z - MinZ) / Cell);
            float overlap = 0;
            const int radius = 4;

            for (int j = Math.Max(0, iz - radius); j <= Math.Min(Length - 1, iz + radius); j++)
            for (int i = Math.Max(0, ix - radius); i <= Math.Min(Width - 1, ix + radius); i++)
            {
                float rise = MathF.Min(_top[i + j * Width] + Clearance, heightLimit) - position.Y;
                if (rise <= overlap)
                    continue;

                float dx = MinX + i * Cell - position.X, dz = MinZ + j * Cell - position.Z;
                float t = Math.Clamp((MathF.Sqrt(dx * dx + dz * dz) / Cell - 1f) / (radius - 1), 0f, 1f);
                overlap = MathF.Max(overlap, rise * (1f - t * t * (3f - 2f * t)));
            }

            return overlap;
        }

        internal Vector3 Fit(Vector3 posed, Vector3 bind, bool cloak)
        {
            if (!_hasSurface)
                return posed;

            // Pin the belt, neckline and shoulders in the garment's bind space.
            float freedom = Smooth(((cloak ? 1.42f : 1.12f) - bind.Y) / (cloak ? 0.68f : 0.32f));
            if (freedom == 0)
                return posed;

            float overlap = Overlap(posed);
            float side = Math.Clamp(posed.X / 0.23f, -1f, 1f);

            if (cloak)
            {
                // Lay loose cape length behind the rider over the croup. A cape
                // hanging straight down intersects the body of the mount even
                // if its place on the rider's shoulders is correct.
                posed.Z -= MathF.Max(0f, MathF.Min(0.76f, posed.Z - (_seatZ - 1.06f))) * freedom;
                posed.X += side * Math.Min(0.10f, overlap * 0.28f) * freedom;
            }
            else
            {
                if (overlap <= 0)
                    return posed;

                // Gather the centre of the front skirt back toward the seat
                // before it meets the rising neck. Leave the side panels free
                // to follow the rider's legs down either flank.
                float centre = 1f - Smooth(MathF.Abs(posed.X) / 0.36f);
                posed.Z -= MathF.Max(0f, posed.Z - (_seatZ + 0.025f)) *
                    (0.58f + 0.42f * centre) * Smooth(overlap / 0.16f) * freedom;
                posed.X += side * Math.Min(0.15f, overlap * 0.50f) * freedom;
            }

            posed.Y += Overlap(posed, cloak ? float.PositiveInfinity : _skirtTop) * freedom;
            return posed;
        }

        private static float Smooth(float value)
        {
            float t = Math.Clamp(value, 0f, 1f);
            return t * t * (3f - 2f * t);
        }

        internal void FitMesh(CpuSkinnedMesh mesh, Vector3[] positions, Vector3[] normals, bool cloak, CloakBillow? billow)
        {
            // A slow jump moves the loose hem but still needs the normal
            // saddle drape. Only a streaming panel replaces that fit.
            if (billow is { } motion && motion.FitMesh(mesh, positions, normals) && motion.Streaming)
            {
                ClearTrail(mesh, positions, normals);
                return;
            }
            for (int i = 0; i < positions.Length; i++)
                positions[i] = _saddled
                    ? Vector3.Transform(Fit(Vector3.Transform(positions[i], _unsaddle), mesh.Positions[i], cloak), _saddle)
                    : Fit(positions[i], mesh.Positions[i], cloak);
        }

        internal void SettleRear(Vector3[] bind, Vector3[] positions)
        {
            if (!_saddled || !_hasSurface || _saddle.M32 <= 0f) return;
            // As the rider straightens, take up the slack between the
            // shoulders and the seated hem in the saddle's down direction.
            for (int i = 0; i < positions.Length; i++)
            {
                float weight = Smooth((1.46f - bind[i].Y) / .30f) * Smooth((bind[i].Y - .67f) / .51f);
                if (weight == 0f) continue;
                Vector3 local = Vector3.Transform(positions[i], _unsaddle);
                float drop = .38f * _saddle.M32 * weight;
                local.Y -= drop;
                local.Y += Math.Min(drop, Overlap(local));
                positions[i] = Vector3.Transform(local, _saddle);
            }
        }

        private static float TrailFreedom(Vector3 bind) =>
            Smooth((1.32f - bind.Y) / .34f) * Smooth((-.10f - bind.Z) / .09f);

        private void ClearTrail(CpuSkinnedMesh mesh, Vector3[] positions, Vector3[] normals)
        {
            if (!_hasSurface) return;

            // A coarse cape can span the croup with one triangle. Sample the
            // panel and lift it continuously to avoid a dent at each contact.
            float lift = 0f;
            void Measure(Vector3 point, float freedom)
            {
                if (freedom < .2f) return;
                Vector3 local = _saddled ? Vector3.Transform(point, _unsaddle) : point;
                lift = MathF.Max(lift, Overlap(local) / freedom);
            }
            for (int i = 0; i < positions.Length; i++)
                Measure(positions[i], TrailFreedom(mesh.Positions[i]));

            int[] faces = mesh.Indices;
            if (faces != null)
                for (int face = 0; face < faces.Length; face += 3)
                {
                    int a = faces[face], b = faces[face + 1], c = faces[face + 2];
                    Measure((positions[a] + positions[b] + positions[c]) / 3f,
                        (TrailFreedom(mesh.Positions[a]) + TrailFreedom(mesh.Positions[b]) +
                            TrailFreedom(mesh.Positions[c])) / 3f);
                }
            if (lift <= 0f) return;

            lift = MathF.Min(lift, .22f);
            if (faces != null)
            {
                if (_normalsBeforeLift.Length < positions.Length)
                {
                    _normalsBeforeLift = new Vector3[positions.Length];
                    _normalsAfterLift = new Vector3[positions.Length];
                }
                SeatedClothGeometry.Accumulate(positions, faces, _normalsBeforeLift, positions.Length);
            }
            Vector3 up = _saddled ? Vector3.TransformNormal(Vector3.UnitY, _saddle) : Vector3.UnitY;
            for (int i = 0; i < positions.Length; i++)
                positions[i] += up * (lift * TrailFreedom(mesh.Positions[i]));
            if (faces != null)
            {
                SeatedClothGeometry.Accumulate(positions, faces, _normalsAfterLift, positions.Length);
                SeatedClothGeometry.TransportNormals(normals, _normalsBeforeLift, _normalsAfterLift, positions.Length);
            }
        }

        internal void FitApron(CpuSkinnedMesh mesh, Vector3[] positions)
        {
            if (!_hasSurface)
                return;

            for (int i = 0; i < positions.Length; i++)
            {
                Vector3 bind = mesh.Positions[i];
                Vector3 posed = _saddled ? Vector3.Transform(positions[i], _unsaddle) : positions[i];
                // Pin the waistband and favor the free front panel over the
                // ties. Spread it over the straddled thighs before the horse
                // depth test naturally hides the center.
                float hemWeight = Smooth((1.125f - bind.Y) / 0.27f);
                float frontWeight = Smooth((bind.Z - 0.025f) / 0.11f);
                float freedom = hemWeight * frontWeight;
                if (freedom == 0f)
                    continue;

                float side = Math.Clamp(bind.X / 0.15f, -1f, 1f);
                posed.X += 0.20f * side * freedom;
                posed.Z += 0.14f * freedom;
                posed.Y += MathF.Min(0.055f, Overlap(posed, _skirtTop)) * freedom;
                positions[i] = _saddled ? Vector3.Transform(posed, _saddle) : posed;
            }
        }
    }
}
