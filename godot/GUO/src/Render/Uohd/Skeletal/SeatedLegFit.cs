// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Numerics;

namespace GUO.Renderer.Uohd.Skeletal;
    using Vector3 = System.Numerics.Vector3;

// The standing overlap mask intentionally protects calves, since an animated hem
// can uncover them. Gather trousers around the bent knee under long skirts
// instead of removing triangles that may be visible below the hem.
internal static class SeatedLegFit
{
    internal static void Gather(Skeleton rig, Matrix4x4[] globals, float lift, Vector3[] rest,
        Vector3[] positions, int count, float amount, Matrix4x4? saddle)
    {
        if (!rig.Index.TryGetValue("thigh_l", out int hl) || !rig.Index.TryGetValue("thigh_r", out int hr) ||
            !rig.Index.TryGetValue("calf_l", out int kl) || !rig.Index.TryGetValue("calf_r", out int kr) ||
            !rig.Index.TryGetValue("foot_l", out int al) || !rig.Index.TryGetValue("foot_r", out int ar)) return;

        Vector3 Joint(int i)
        {
            Vector3 p = globals[i].Translation + new Vector3(0, lift, 0);
            return saddle.HasValue ? Vector3.Transform(p, saddle.Value) : p;
        }
        Vector3 leftHip = Joint(hl), leftKnee = Joint(kl), leftAnkle = Joint(al);
        Vector3 rightHip = Joint(hr), rightKnee = Joint(kr), rightAnkle = Joint(ar);
        for (int i = 0; i < count; i++)
        {
            float y = rest[i].Y;
            if (y <= .21f || y >= .86f) continue;
            float weight = amount * Math.Clamp(Math.Min(y - .21f, .86f - y) / .12f, 0, 1);
            var p = positions[i];
            var fitted = rest[i].X > 0 ? Fit(p, leftHip, leftKnee, leftAnkle) : Fit(p, rightHip, rightKnee, rightAnkle);
            positions[i] = Vector3.Lerp(p, fitted, weight);
        }
    }

    internal static Vector3 Fit(Vector3 p, Vector3 hip, Vector3 knee, Vector3 ankle)
    {
        Vector3 upper = Segment(hip, knee), lower = Segment(knee, ankle);
        Vector3 core = Vector3.DistanceSquared(p, upper) < Vector3.DistanceSquared(p, lower) ? upper : lower;
        Vector3 delta = p - core;
        return core + delta * (.062f / Math.Max(.062f, delta.Length()));

        Vector3 Segment(Vector3 a, Vector3 b)
        {
            Vector3 axis = b - a;
            return a + axis * Math.Clamp(Vector3.Dot(p - a, axis) / Math.Max(axis.LengthSquared(), .0001f), 0, 1);
        }
    }

    // Test the hem around both legs, independent of vertex density.
    internal static bool SurroundsLegs(CpuSkinnedMesh mesh)
    {
        int sectors = 0;
        foreach (var v in mesh.Positions)
        {
            if (v.Y >= .32f || MathF.Abs(v.X) < .04f || MathF.Abs(v.Z + .035f) < .045f) continue;
            sectors |= 1 << ((v.X > 0 ? 1 : 0) + (v.Z > -.035f ? 2 : 0));
            if (sectors == 15) return true;
        }
        return false;
    }
}
