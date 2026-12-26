// SPDX-License-Identifier: BSD-2-Clause

using System;
using System.Collections.Generic;
using System.Numerics;

namespace GUO.Renderer.Uohd.Skeletal
{
    using Vector3 = System.Numerics.Vector3;

    /// <summary>Tuck the outer surface of the trousers under the posed boot shell.</summary>
    internal sealed class MountedFootwearFit
    {
        private const float Reach = .05f;
        private const float Clearance = .004f;
        private const float BandHeight = .05f;
        private const float BaseHeight = -1f;
        private readonly List<int>[] _bands = new List<int>[80];
        private readonly List<Facet> _facets = new();

        private const float GroundedReach = .10f;
        private readonly Leg[] _legs = new Leg[2];
        private readonly float[] _cuff = new float[2];
        private bool _grounded;
        private float _cuffFade;

        private readonly record struct Leg(Vector3 Thigh, Vector3 Knee, Vector3 Ankle, float RestKnee)
        {
            internal Vector3 Radial(Vector3 point)
            {
                var upper = point - Closest(Thigh, Knee, point);
                var lower = point - Closest(Knee, Ankle, point);
                return upper.LengthSquared() < lower.LengthSquared() ? upper : lower;
            }

            private static Vector3 Closest(Vector3 a, Vector3 b, Vector3 point)
            {
                var segment = b - a;
                float t = Vector3.Dot(point - a, segment) / Math.Max(segment.LengthSquared(), 1e-8f);
                return a + segment * Math.Clamp(t, 0f, 1f);
            }
        }

        internal bool BeginGrounded(Skeleton skeleton, Matrix4x4[] globals, float lift, float cuffFade)
        {
            if (!MakeLeg("thigh_l", "calf_l", "foot_l", out _legs[0]) ||
                !MakeLeg("thigh_r", "calf_r", "foot_r", out _legs[1]))
                return false;
            _grounded = true;
            _cuffFade = cuffFade;
            Array.Fill(_cuff, float.NegativeInfinity);
            return true;

            bool MakeLeg(string thigh, string knee, string ankle, out Leg leg)
            {
                leg = default;
                if (!skeleton.Index.TryGetValue(thigh, out int h) || !skeleton.Index.TryGetValue(knee, out int k) ||
                    !skeleton.Index.TryGetValue(ankle, out int a))
                    return false;
                Vector3 offset = new(0, lift, 0);
                leg = new Leg(globals[h].Translation + offset, globals[k].Translation + offset,
                    globals[a].Translation + offset, skeleton.RestGlobal[k].Translation.Y);
                return true;
            }
        }

        private static int RestSide(Vector3 point) => point.X >= 0f ? 0 : 1;
        internal bool HasGroundedShaft => _grounded && HasSurface &&
            (_cuff[0] > _legs[0].RestKnee || _cuff[1] > _legs[1].RestKnee);

        private readonly record struct Facet(Vector3 A, Vector3 U, Vector3 V, Vector3 Normal,
            Vector3 Min, Vector3 Max, int Side);

        internal void Clear()
        {
            _grounded = false;
            if (_facets.Count == 0) return;
            _facets.Clear();
            foreach (List<int> band in _bands)
                band?.Clear();
        }

        internal bool HasSurface => _facets.Count > 0;

        private int Band(float y) =>
            Math.Clamp((int)MathF.Floor((y - BaseHeight) / BandHeight), 0, _bands.Length - 1);

        internal void AddSurface(Vector3[] positions, int[] triangles, bool[] culled,
            Vector3[] rest = null)
        {
            float reach = Reach;
            if (_grounded)
            {
                reach = GroundedReach;
                foreach (var point in rest)
                {
                    int side = RestSide(point);
                    _cuff[side] = Math.Max(_cuff[side], point.Y);
                }
            }
            for (int i = 0; i < triangles.Length; i += 3)
            {
                if (culled != null && culled[i / 3]) continue;
                int i0 = triangles[i], i1 = triangles[i + 1], i2 = triangles[i + 2];
                int side = -1;
                if (_grounded)
                {
                    side = RestSide(rest[i0]);
                    if (RestSide(rest[i1]) != side || RestSide(rest[i2]) != side)
                        continue;
                }
                Vector3 a = positions[i0], b = positions[i1], c = positions[i2];
                Vector3 u = b - a, v = c - a;
                Vector3 normal = Vector3.Cross(u, v);
                float area = normal.Length();
                if (area < 1e-8f) continue;
                Vector3 min = Vector3.Min(a, Vector3.Min(b, c)) - new Vector3(reach);
                Vector3 max = Vector3.Max(a, Vector3.Max(b, c)) + new Vector3(reach);
                int id = _facets.Count;
                Vector3 unitNormal = normal / area;
                _facets.Add(new Facet(a, Vector3.Cross(v, unitNormal) / area,
                    Vector3.Cross(unitNormal, u) / area, unitNormal, min, max, side));
                for (int band = Band(min.Y), last = Band(max.Y); band <= last; band++)
                    (_bands[band] ??= new()).Add(id);
            }
        }

        internal void Fit(Vector3[] positions, Vector3[] normals, Vector3[] rest = null)
        {
            if (_grounded && !HasGroundedShaft) return;
            for (int i = 0; i < positions.Length; i++)
            {
                Vector3 point = positions[i];
                List<int> band = _bands[Band(point.Y)];
                if (band == null || band.Count == 0) continue;
                Vector3 direction = normals[i];
                int side = -1;
                float reach = Reach;
                float fade = 1f;
                if (_grounded)
                {
                    side = RestSide(rest[i]);
                    // Stop below the garment's authored cuff. A low shoe cannot
                    // tuck fabric up the shin, and a crossing leg cannot claim it.
                    if (_cuff[side] <= _legs[side].RestKnee)
                        continue;
                    float t = Math.Clamp((_cuff[side] - rest[i].Y) / _cuffFade, 0f, 1f);
                    fade = t * t * (3f - 2f * t);
                    if (fade == 0f)
                        continue;
                    direction = _legs[side].Radial(point);
                    reach = GroundedReach;
                }
                float length = direction.Length();
                if (length < 1e-5f) continue;
                Vector3 outward = direction / length;

                // Find the outer-facing surface on the same local ray as the
                // pant vertex. A different leg or a distant shoe can't claim it.
                float outermost = float.NegativeInfinity;
                foreach (int id in band)
                {
                    Facet facet = _facets[id];
                    if (facet.Side != side)
                        continue;
                    if (point.X < facet.Min.X || point.X > facet.Max.X ||
                        point.Z < facet.Min.Z || point.Z > facet.Max.Z)
                        continue;
                    float facing = Vector3.Dot(outward, facet.Normal);
                    if (facing < .35f) continue;
                    float distance = Vector3.Dot(facet.A - point, facet.Normal) / facing;
                    if (distance < -reach || distance > reach || distance <= outermost) continue;
                    Vector3 fromA = point + outward * distance - facet.A;
                    float u = Vector3.Dot(fromA, facet.U);
                    float v = Vector3.Dot(fromA, facet.V);
                    if (u >= -1e-5f && v >= -1e-5f && u + v <= 1f + 1e-5f)
                        outermost = distance;
                }

                if (float.IsFinite(outermost) && outermost < Clearance)
                {
                    float cap = side < 0 ? reach : Math.Min(reach, .7f * length);
                    positions[i] -= outward * (fade * MathF.Min(cap, Clearance - outermost));
                }
            }
        }
    }
}
