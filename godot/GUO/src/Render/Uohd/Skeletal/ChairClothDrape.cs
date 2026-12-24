// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Buffers;
using System.Numerics;

namespace GUO.Renderer.Uohd.Skeletal;
    using Vector3 = System.Numerics.Vector3;

// Lays a robe, dress or skirt over the posed legs of a chair sitter. The cloth
// keeps a thin shell around each leg and bridges flat between them, so authored
// or skinned volume cannot stand away from the lap and shins.
internal static class ChairClothDrape
{
    // Metres from the bone to the inside of the cloth, over trousers or armor.
    private const float HipRadius = .16f, KneeRadius = .135f, AnkleRadius = .104f;
    private const float Slack = .025f;

    // Points and normals are posed; translationY is already included in points.
    internal static void Fit(Skeleton rig, Matrix4x4[] globals, float translationY, ReadOnlySpan<Vector3> rest,
        Vector3[] points, Vector3[] normals, int[] faces, int count, byte sit)
    {
        if (sit == 0 || !Leg("thigh_l", "calf_l", "foot_l", out var hipL, out var kneeL, out var ankleL) ||
            !Leg("thigh_r", "calf_r", "foot_r", out var hipR, out var kneeR, out var ankleR)) return;

        Vector3[] before = ArrayPool<Vector3>.Shared.Rent(count);
        Vector3[] after = ArrayPool<Vector3>.Shared.Rent(count);
        try
        {
            SeatedClothGeometry.Accumulate(points, faces, before, count);
            Fit(rest, points.AsSpan(0, count), (hipL, kneeL, ankleL), (hipR, kneeR, ankleR), Math.Min(sit, (byte)16) / 16f);
            SeatedClothGeometry.Accumulate(points, faces, after, count);
            SeatedClothGeometry.TransportNormals(normals, before, after, count);
        }
        finally
        {
            ArrayPool<Vector3>.Shared.Return(before);
            ArrayPool<Vector3>.Shared.Return(after);
        }

        bool Leg(string thigh, string calf, string foot, out Vector3 hip, out Vector3 knee, out Vector3 ankle)
        {
            hip = knee = ankle = default;
            if (!rig.Index.TryGetValue(thigh, out int a) || !rig.Index.TryGetValue(calf, out int b) ||
                !rig.Index.TryGetValue(foot, out int c)) return false;
            var lift = new Vector3(0, translationY, 0);
            hip = globals[a].Translation + lift;
            knee = globals[b].Translation + lift;
            ankle = globals[c].Translation + lift;
            return true;
        }
    }

    internal static void Fit(ReadOnlySpan<Vector3> rest, Span<Vector3> points,
        (Vector3 Hip, Vector3 Knee, Vector3 Ankle) left, (Vector3 Hip, Vector3 Knee, Vector3 Ankle) right, float amount)
    {
        Vector3 hip = (left.Hip + right.Hip) * .5f, knee = (left.Knee + right.Knee) * .5f,
            ankle = (left.Ankle + right.Ankle) * .5f;
        float hipHalf = MathF.Abs(left.Hip.X - right.Hip.X) * .5f, kneeHalf = MathF.Abs(left.Knee.X - right.Knee.X) * .5f,
            ankleHalf = MathF.Abs(left.Ankle.X - right.Ankle.X) * .5f;
        for (int i = 0; i < points.Length; i++)
        {
            Vector3 p = points[i];
            // Below the waist and inside the arms of the bind pose. Cloth behind
            // the hips at seat height stays where it rests on the chair.
            float weight = amount * Math.Clamp((1.04f - rest[i].Y) / .18f, 0, 1) *
                Math.Clamp((.36f - MathF.Abs(rest[i].X)) / .08f, 0, 1) *
                MathF.Max(Math.Clamp((p.Z - hip.Z + .02f) / .14f, 0, 1), Math.Clamp((hip.Y - .12f - p.Y) / .16f, 0, 1));
            if (weight <= 0) continue;

            float t = Along(p, hip, knee), u = Along(p, knee, ankle);
            Vector3 thigh = Vector3.Lerp(hip, knee, t), shin = Vector3.Lerp(knee, ankle, u);
            bool upper = Planar(p - thigh) <= Planar(p - shin);
            Vector3 core = upper ? thigh : shin;
            float half = upper ? float.Lerp(hipHalf, kneeHalf, t) : float.Lerp(kneeHalf, ankleHalf, u);
            float radius = upper ? float.Lerp(HipRadius, KneeRadius, t) : float.Lerp(KneeRadius, AnkleRadius, u);
            core.X += Math.Clamp(p.X - core.X, -half, half);
            Vector3 away = p - core;
            float distance = away.Length();
            if (distance < .0001f) continue;
            float fitted = Math.Clamp(distance, radius, radius + Slack);
            points[i] = Vector3.Lerp(p, core + away * (fitted / distance), weight);
        }

        static float Planar(Vector3 v) => v.Y * v.Y + v.Z * v.Z;

        static float Along(Vector3 p, Vector3 a, Vector3 b)
        {
            Vector3 d = b - a;
            float length = Planar(d);
            return length < 1e-8f ? 0 : Math.Clamp(((p.Y - a.Y) * d.Y + (p.Z - a.Z) * d.Z) / length, 0, 1);
        }
    }
}
