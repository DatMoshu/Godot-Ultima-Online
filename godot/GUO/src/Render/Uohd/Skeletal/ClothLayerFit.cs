// SPDX-License-Identifier: BSD-2-Clause

using System;
using System.IO;
using System.Numerics;
using GUO.Game.Data;

namespace GUO.Renderer.Uohd.Skeletal
{
    using Vector3 = System.Numerics.Vector3;
    using Vector2 = System.Numerics.Vector2;
    // Use posed model-space depth (glTF +Z forward), independent of view and paperdoll order.
    internal sealed class ClothLayerFit
    {
        private const float Cell = 0.02f;
        private const float Clearance = 0.008f;
        private const float CloakMaxTravel = 0.12f;
        private const float ShoulderMaxTravel = 0.065f;
        private const float RearYokeMaxTravel = 0.085f;
        private const float SideShoulderMaxTravel = 0.06f;
        private const float TorsoMaxTravel = 0.055f;
        private const float SashMaxTravel = 0.12f;
        private const float RobeMaxTravel = 0.12f;
        private const float OffsetFalloffPerCell = Cell * 0.7f;
        private const int MaxCells = 128;

        private readonly float[] _support = new float[MaxCells * MaxCells];
        private readonly float[] _garment = new float[MaxCells * MaxCells];
        private readonly float[] _offset = new float[MaxCells * MaxCells];
        private float[] _faceContacts = Array.Empty<float>();
        private Vector2 _origin;
        private int _width, _height;

        private enum ShoulderRegion { Front, Rear, Left, Right, SashTop }

        private readonly record struct ShoulderFrame(Vector3 Right, Vector3 Up, Vector3 Outward, ShoulderRegion Region)
        {
            internal static ShoulderFrame FromMotion(Matrix4x4 motion, ShoulderRegion region)
            {
                Vector3 neutral = region switch
                {
                    ShoulderRegion.Front => new Vector3(0f, 0.6f, 0.8f),
                    ShoulderRegion.Rear => new Vector3(0f, 0.4f, -0.96f),
                    ShoulderRegion.Left => new Vector3(-0.8f, 0.48f, 0.36f),
                    ShoulderRegion.SashTop => Vector3.UnitY,
                    _ => new Vector3(0.8f, 0.48f, 0.36f)
                };
                Vector3 outward = Vector3.Normalize(Vector3.TransformNormal(neutral, motion));
                Vector3 up = Vector3.Normalize(Vector3.Cross(outward, Vector3.TransformNormal(Vector3.UnitX, motion)));
                return new ShoulderFrame(Vector3.Cross(up, outward), up, outward, region);
            }

            internal float TravelLimit => Region switch
            {
                ShoulderRegion.Front or ShoulderRegion.SashTop => ShoulderMaxTravel,
                ShoulderRegion.Rear => RearYokeMaxTravel,
                _ => SideShoulderMaxTravel
            };
        }

        internal readonly record struct Surface(Vector3[] Positions, int[] Indices, bool[] Culled = null,
            bool TorsoOnly = false, Vector3[] Rest = null);

        internal static bool IsSashSupportLayer(int layer) => (Layer)layer is Layer.Shirt or Layer.Torso or Layer.Arms;

        internal static bool IsOuterSupportLayer(int layer) => (Layer)layer is Layer.Tunic or Layer.Robe;

        internal static bool IsSash(GltfModel model, int layer) =>
            layer == (int)Layer.Tunic && Path.GetFileName(model.Path.AsSpan()) is "anim_0490.glb";

        internal static bool IsRobe(GltfModel model, int layer) =>
            layer == (int)Layer.Robe && Path.GetFileName(model.Path.AsSpan()) is "anim_0469.glb";

        internal static bool IsRobeSupportLayer(int layer) => (Layer)layer is Layer.Pants or Layer.Legs;

        // The closed robe encloses these garments where its posed mesh covers them.
        // Footwear and handheld items have independent visibility at the openings.
        internal static bool IsRobeCoveredLayer(int layer) => layer == (int)Layer.Shirt || IsRobeSupportLayer(layer);

        internal void FitRobe(Vector3[] positions, Vector3[] normals, ReadOnlySpan<Vector3> rest,
            ReadOnlySpan<int> indices, ReadOnlySpan<Surface> supports)
        {
            // Clear posed leg armor at the front and along both side panels.
            // Bind-space mobility pins the waist and fades before the free hem.
            Apply(positions, normals, rest, indices, supports, direction: 1, cloak: false, robe: true);
            Apply(positions, normals, rest, indices, supports, direction: 1, cloak: false, robe: true, lateral: true);
            Apply(positions, normals, rest, indices, supports, direction: -1, cloak: false, robe: true, lateral: true);
        }

        // Ease the folded hood against the wearer's back when it is under a
        // cloak. Apply the identical fold to the support and to the visible
        // robe so the back stays closed when the cape streams away.
        internal static void FoldHood(Span<Vector3> positions, ReadOnlySpan<Vector3> rest, Matrix4x4 motion)
        {
            for (int i = 0; i < rest.Length; i++)
            {
                Vector3 p = rest[i];
                if (p.Y <= 1.12f || p.Z >= -.14f || MathF.Abs(p.X) >= .29f) continue;
                float blend = Math.Clamp((p.Y - 1.12f) / .21f, 0f, 1f) *
                    Math.Clamp((.29f - MathF.Abs(p.X)) / .09f, 0f, 1f);
                float tuck = MathF.Min(.11f, (-p.Z - .14f) * .8f);
                float drop = Math.Clamp((p.Y - 1.45f) * .48f, 0f, .075f) * MathF.Min(1f, tuck / .04f);
                positions[i] += Vector3.TransformNormal(new Vector3(0, -drop, tuck) * blend, motion);
            }
        }

        internal void FitCloak(Vector3[] positions, Vector3[] normals, ReadOnlySpan<Vector3> rest,
            ReadOnlySpan<int> indices, ReadOnlySpan<Surface> supports, Matrix4x4? shoulderMotion = null)
        {
            if (shoulderMotion is Matrix4x4 motion)
            {
                Apply(positions, normals, rest, indices, supports, direction: 1, cloak: true,
                    shoulderFrame: ShoulderFrame.FromMotion(motion, ShoulderRegion.Front));
                Apply(positions, normals, rest, indices, supports, direction: 1, cloak: true,
                    shoulderFrame: ShoulderFrame.FromMotion(motion, ShoulderRegion.Left));
                Apply(positions, normals, rest, indices, supports, direction: 1, cloak: true,
                    shoulderFrame: ShoulderFrame.FromMotion(motion, ShoulderRegion.Right));
            }
            // The side adjustments have a forward component. Resolve the
            // back last so a raised sleeve cannot undo the rear clearance.
            Apply(positions, normals, rest, indices, supports, direction: -1, cloak: true);
            Apply(positions, normals, rest, indices, supports, direction: -1, cloak: true, torsoOnly: true);
            if (shoulderMotion is Matrix4x4 rearMotion)
            {
                Apply(positions, normals, rest, indices, supports, direction: 1, cloak: true,
                    shoulderFrame: ShoulderFrame.FromMotion(rearMotion, ShoulderRegion.Rear));
            }
        }

        internal void FitSash(Vector3[] positions, ReadOnlySpan<Vector3> rest,
            ReadOnlySpan<int> indices, ReadOnlySpan<Surface> supports, Matrix4x4? shoulderMotion = null)
        {
            // Keep the authored surface normals across the thin strip. Gradients
            // between armor samples can otherwise turn a small lift into a specular streak.
            Apply(positions, null, rest, indices, supports, direction: 1, cloak: false);
            Apply(positions, null, rest, indices, supports, direction: -1, cloak: false);
            // The strip crosses the shoulder above the torso, where fore/aft
            // displacement alone leaves it inside the underlayer.
            if (shoulderMotion is Matrix4x4 motion)
                Apply(positions, null, rest, indices, supports, direction: 1, cloak: false,
                    shoulderFrame: ShoulderFrame.FromMotion(motion, ShoulderRegion.SashTop));
        }

        private void Apply(Vector3[] positions, Vector3[] normals, ReadOnlySpan<Vector3> rest,
            ReadOnlySpan<int> indices, ReadOnlySpan<Surface> supports, int direction, bool cloak, bool torsoOnly = false, bool robe = false,
            bool lateral = false, ShoulderFrame? shoulderFrame = null)
        {
            if (positions.Length == 0 || supports.IsEmpty) return;
            bool rearYoke = shoulderFrame?.Region == ShoulderRegion.Rear;
            bool hasSupport = false;
            foreach (Surface support in supports)
                hasSupport |= !cloak || support.TorsoOnly == torsoOnly || rearYoke;
            if (!hasSupport) return;

            var min = new Vector2(float.PositiveInfinity);
            var max = new Vector2(float.NegativeInfinity);
            for (int i = 0; i < positions.Length; i++)
            {
                if (shoulderFrame is ShoulderFrame frame && ShoulderMobility(rest[i], frame.Region) == 0f)
                    continue;
                Vector2 p = ContactPlane(positions[i], lateral, shoulderFrame);
                min = Vector2.Min(min, p);
                max = Vector2.Max(max, p);
            }

            // Keep the samples on a stable lattice between animation keys and
            // leave room to interpolate at the model-space boundary.
            var latticeMin = new Vector2(MathF.Floor(min.X / Cell), MathF.Floor(min.Y / Cell));
            _origin = (latticeMin - new Vector2(2f)) * Cell;
            Vector2 extent = max / Cell - latticeMin;
            if (!(extent.X < MaxCells - 5 && extent.Y < MaxCells - 5)) return;
            _width = (int)MathF.Ceiling(extent.X) + 5;
            _height = (int)MathF.Ceiling(extent.Y) + 5;
            int count = _width * _height;
            Array.Fill(_support, float.NegativeInfinity, 0, count);
            Array.Fill(_garment, float.PositiveInfinity, 0, count);
            Array.Clear(_offset, 0, count);

            foreach (Surface support in supports)
            {
                if (!cloak || support.TorsoOnly == torsoOnly || rearYoke)
                    Rasterize(support.Positions, support.Indices, support.Culled, default, direction, cloak, torsoOnly, robe,
                        lateral, shoulderFrame, support.Rest, 0f);
            }
            float maxTravel = shoulderFrame is ShoulderFrame shoulder ? shoulder.TravelLimit :
                cloak ? (torsoOnly ? TorsoMaxTravel : CloakMaxTravel) : robe ? RobeMaxTravel : SashMaxTravel;
            if (shoulderFrame.HasValue || cloak)
            {
                if (_faceContacts.Length < positions.Length)
                    _faceContacts = new float[positions.Length];
                Array.Clear(_faceContacts, 0, positions.Length);
            }
            Rasterize(positions, indices, null, rest, direction, cloak, torsoOnly, robe, lateral, shoulderFrame, default, maxTravel);

            bool needsFit = false;
            for (int y = 1; y < _height - 1; y++)
            {
                for (int x = 1; x < _width - 1; x++)
                {
                    int index = y * _width + x;
                    float overlap = Math.Clamp(_support[index] - _garment[index] + Clearance, 0f, maxTravel);
                    if (overlap == 0f) continue;
                    needsFit = true;

                    // Extend one sample beyond contact to retain the required depth
                    // under interpolation between the contact samples.
                    for (int oy = -1; oy <= 1; oy++)
                    {
                        for (int ox = -1; ox <= 1; ox++)
                        {
                            int neighbor = index + oy * _width + ox;
                            _offset[neighbor] = MathF.Max(_offset[neighbor], overlap);
                        }
                    }
                }
            }

            if (!needsFit) return;
            SpreadOffset();

            Vector3 axis = shoulderFrame?.Outward ?? (lateral ? Vector3.UnitX : Vector3.UnitZ);
            Vector3 right = shoulderFrame?.Right ?? (lateral ? Vector3.UnitZ : Vector3.UnitX);
            Vector3 up = shoulderFrame?.Up ?? Vector3.UnitY;
            for (int i = 0; i < positions.Length; i++)
            {
                float mobility = Mobility(rest[i], direction, cloak, torsoOnly, robe, lateral, shoulderFrame);
                if (mobility == 0f) continue;
                Vector2 sample = (ContactPlane(positions[i], lateral, shoulderFrame) - _origin) / Cell;
                int x = (int)sample.X, y = (int)sample.Y;
                float tx = sample.X - x, ty = sample.Y - y;
                int index = y * _width + x;
                float a = _offset[index], b = _offset[index + 1];
                float c = _offset[index + _width], d = _offset[index + _width + 1];
                if (shoulderFrame.HasValue)
                {
                    // Follow the local robe surface instead of inheriting a
                    // large correction from the opposite side of a fold.
                    float target = Depth(positions[i], lateral, shoulderFrame) - Clearance;
                    a = Math.Min(a, ShoulderContact(index, target));
                    b = Math.Min(b, ShoulderContact(index + 1, target));
                    c = Math.Min(c, ShoulderContact(index + _width, target));
                    d = Math.Min(d, ShoulderContact(index + _width + 1, target));
                }
                float lower = float.Lerp(a, b, tx), upper = float.Lerp(c, d, tx);
                float offset = float.Lerp(lower, upper, ty);
                if (shoulderFrame.HasValue || cloak)
                    offset = MathF.Max(offset, _faceContacts[i]);
                float displacement = direction * mobility * offset;
                positions[i] += axis * displacement;
                if (normals == null || shoulderFrame.HasValue) continue;
                // Inverse transpose of the local depth shear.
                // Keep the authored normals when the correction is a pure translation.
                float normalDepth = -direction * Vector3.Dot(normals[i], axis) * mobility / Cell;
                float horizontalNormal = normalDepth * float.Lerp(b - a, d - c, ty);
                normals[i] += right * horizontalNormal + up * (normalDepth * (upper - lower));
            }
        }

        // Keep garment attachments fixed while adjusting the surrounding cloth.
        private float ShoulderContact(int index, float target)
        {
            // One cell of tolerance preserves the wrap across different mesh
            // tessellations and fades near an edge of the posed robe.
            float neighborDepth = MathF.Max(MathF.Max(_support[index - 1], _support[index + 1]),
                MathF.Max(_support[index - _width], _support[index + _width]));
            return MathF.Max(0f, MathF.Max(_support[index], neighborDepth - Cell) - target);
        }

        private static float Mobility(Vector3 rest, int direction, bool cloak, bool torsoOnly, bool robe, bool lateral,
            ShoulderFrame? shoulderFrame) =>
            shoulderFrame is ShoulderFrame frame ? ShoulderMobility(rest, frame.Region) :
            robe
                ? Math.Clamp((1.17f - rest.Y) / 0.11f, 0f, 1f) *
                  Math.Clamp((rest.Y - 0.47f) / 0.20f, 0f, 1f) *
                  Math.Clamp((direction * Depth(rest, lateral) - 0.015f) / 0.055f, 0f, 1f)
                : cloak
                ? Math.Clamp((1.50f - rest.Y) / 0.22f, 0f, 1f) *
                  // A pleat can fold forward of the bind axis below the waist.
                  Math.Clamp((-0.02f - rest.Z + MathF.Max(0f, 1.15f - rest.Y)) / 0.06f, 0f, 1f) *
                  (torsoOnly ? Math.Clamp((rest.Y - 1.04f) / 0.20f, 0f, 1f) : 1f)
                : Math.Clamp((1.55f - rest.Y) / 0.12f, 0f, 1f) *
                  Math.Clamp((direction * rest.Z - 0.015f) / 0.035f, 0f, 1f);

        // The front of the yoke can ride up and out over the worn shoulder.
        // Fade to the fixed clasp, back of the neckline and loose trailing cloth.
        private static float ShoulderMobility(Vector3 rest, ShoulderRegion region) =>
            region switch
            {
                ShoulderRegion.SashTop => Math.Clamp((rest.Y - 1.40f) / 0.10f, 0f, 1f) *
                  Math.Clamp((0.16f - MathF.Abs(rest.Z + 0.035f)) / 0.08f, 0f, 1f),
                ShoulderRegion.Rear => Math.Clamp((0.36f - MathF.Abs(rest.X)) / 0.10f, 0f, 1f) *
                  Math.Clamp((rest.Y - 1.04f) / 0.15f, 0f, 1f) *
                  Math.Clamp((-0.005f - rest.Z) / 0.045f, 0f, 1f),
                ShoulderRegion.Front => Math.Clamp((MathF.Abs(rest.X) - 0.035f) / 0.075f, 0f, 1f) *
                  Math.Clamp((rest.Y - 1.30f) / 0.12f, 0f, 1f) *
                  Math.Clamp((rest.Z + 0.16f) / 0.13f, 0f, 1f),
                _ => Math.Clamp((SideCoordinate(rest, region) - 0.11f) / 0.09f, 0f, 1f) *
                  Math.Clamp((rest.Y - 1.32f) / 0.115f, 0f, 1f) *
                  Math.Clamp((rest.Z + 0.22f) / 0.085f, 0f, 1f) *
                  Math.Clamp((0.11f - rest.Z) / 0.10f, 0f, 1f)
            };

        private static bool IsShoulderSupport(Vector3 rest, ShoulderRegion region) =>
            rest.Y >= (region == ShoulderRegion.Rear ? 1.08f : 1.28f) && MathF.Abs(rest.X) <= 0.36f && (region switch
            {
                ShoulderRegion.Front => rest.Z >= -0.25f,
                ShoulderRegion.Rear => rest.Z <= -0.04f,
                ShoulderRegion.SashTop => rest.Y >= 1.40f,
                _ => SideCoordinate(rest, region) >= 0.075f && rest.Z >= -0.27f
            });

        private static float SideCoordinate(Vector3 rest, ShoulderRegion region) =>
            region == ShoulderRegion.Left ? -rest.X : rest.X;

        private void SpreadOffset()
        {
            // Upper envelope of all contact corrections with a linear falloff.
            // This carries a broader area of fabric and limits contact ridges.
            for (int y = 0; y < _height; y++)
            {
                int row = y * _width;
                for (int x = 1; x < _width; x++)
                    _offset[row + x] = MathF.Max(_offset[row + x], _offset[row + x - 1] - OffsetFalloffPerCell);
                for (int x = _width - 2; x >= 0; x--)
                    _offset[row + x] = MathF.Max(_offset[row + x], _offset[row + x + 1] - OffsetFalloffPerCell);
            }

            for (int y = 1; y < _height; y++)
                for (int x = 0; x < _width; x++)
                {
                    int i = y * _width + x;
                    _offset[i] = MathF.Max(_offset[i], _offset[i - _width] - OffsetFalloffPerCell);
                }

            for (int y = _height - 2; y >= 0; y--)
                for (int x = 0; x < _width; x++)
                {
                    int i = y * _width + x;
                    _offset[i] = MathF.Max(_offset[i], _offset[i + _width] - OffsetFalloffPerCell);
                }
        }

        private void Rasterize(ReadOnlySpan<Vector3> points, ReadOnlySpan<int> triangles,
            bool[] culled, ReadOnlySpan<Vector3> rest, int direction, bool cloak, bool torsoOnly, bool robe, bool lateral,
            ShoulderFrame? shoulderFrame, ReadOnlySpan<Vector3> supportRest, float maxTravel)
        {
            bool isSupport = rest.IsEmpty;
            float[] field = isSupport ? _support : _garment;
            for (int i = 0; i < triangles.Length; i += 3)
            {
                if (culled != null && culled[i / 3]) continue;
                int ia = triangles[i], ib = triangles[i + 1], ic = triangles[i + 2];
                float ma = 0f, mb = 0f, mc = 0f;
                if (!isSupport)
                {
                    ma = Mobility(rest[ia], direction, cloak, torsoOnly, robe, lateral, shoulderFrame);
                    mb = Mobility(rest[ib], direction, cloak, torsoOnly, robe, lateral, shoulderFrame);
                    mc = Mobility(rest[ic], direction, cloak, torsoOnly, robe, lateral, shoulderFrame);
                    if (ma == 0f && mb == 0f && mc == 0f)
                        continue;
                }

                Vector3 a = points[ia], b = points[ib], c = points[ic];
                var pa = (ContactPlane(a, lateral, shoulderFrame) - _origin) / Cell;
                var pb = (ContactPlane(b, lateral, shoulderFrame) - _origin) / Cell;
                var pc = (ContactPlane(c, lateral, shoulderFrame) - _origin) / Cell;
                float da = Depth(a, lateral, shoulderFrame), db = Depth(b, lateral, shoulderFrame), dc = Depth(c, lateral, shoulderFrame);
                Vector2 min = Vector2.Min(pa, Vector2.Min(pb, pc)), max = Vector2.Max(pa, Vector2.Max(pb, pc));
                int x0 = Math.Max(1, (int)MathF.Ceiling(min.X)), y0 = Math.Max(1, (int)MathF.Ceiling(min.Y));
                int x1 = Math.Min(_width - 2, (int)MathF.Floor(max.X)), y1 = Math.Min(_height - 2, (int)MathF.Floor(max.Y));
                Vector2 ab = pb - pa, ac = pc - pa;
                float area = Cross(ab, ac);
                if (MathF.Abs(area) < 1e-6f) continue;

                for (int y = y0; y <= y1; y++)
                {
                    for (int x = x0; x <= x1; x++)
                    {
                        var delta = new Vector2(x, y) - pa;
                        float u = Cross(delta, ac) / area, v = Cross(ab, delta) / area;
                        if (u < -1e-5f || v < -1e-5f || u + v > 1.00001f) continue;
                        if (isSupport && shoulderFrame is ShoulderFrame frame)
                        {
                            ReadOnlySpan<Vector3> bind = supportRest.IsEmpty ? points : supportRest;
                            Vector3 bindPoint = bind[ia] + u * (bind[ib] - bind[ia]) + v * (bind[ic] - bind[ia]);
                            if (!IsShoulderSupport(bindPoint, frame.Region)) continue;
                        }
                        int index = y * _width + x;
                        float depth = direction * (da + u * (db - da) + v * (dc - da));
                        field[index] = isSupport ? MathF.Max(field[index], depth) : MathF.Min(field[index], depth);
                        if (!isSupport && (shoulderFrame.HasValue || cloak))
                        {
                            // The triangle can cross a raised edge between its
                            // vertices. Carry this interior contact to the three
                            // corners with the strongest correction nearest it.
                            float contact = shoulderFrame.HasValue ? ShoulderContact(index, depth - Clearance)
                                : _support[index] - depth + Clearance;
                            // Keep enough travel through the rear fade to clear
                            // the raised edge, while preserving the fixed seam.
                            if (shoulderFrame?.Region == ShoulderRegion.Rear)
                            {
                                float available = ma + u * (mb - ma) + v * (mc - ma);
                                contact /= MathF.Max(0.65f, available);
                            }
                            contact = Math.Min(maxTravel, contact);
                            if (contact <= 0f) continue;
                            RecordFaceContact(ia, contact, 1f - u - v);
                            RecordFaceContact(ib, contact, u);
                            RecordFaceContact(ic, contact, v);
                        }
                    }
                }
            }
        }

        private void RecordFaceContact(int vertex, float contact, float influence)
        {
            float travel = contact * MathF.Min(1f, MathF.Max(0f, influence) * 2.5f);
            _faceContacts[vertex] = MathF.Max(_faceContacts[vertex], travel);
        }

        private static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;

        private static Vector2 ContactPlane(Vector3 point, bool lateral, ShoulderFrame? shoulderFrame) =>
            shoulderFrame is ShoulderFrame frame
                ? new(Vector3.Dot(point, frame.Right), Vector3.Dot(point, frame.Up))
                : new(lateral ? point.Z : point.X, point.Y);

        private static float Depth(Vector3 point, bool lateral, ShoulderFrame? shoulderFrame = null) =>
            shoulderFrame is ShoulderFrame frame ? Vector3.Dot(point, frame.Outward) : lateral ? point.X : point.Z;
    }
}
