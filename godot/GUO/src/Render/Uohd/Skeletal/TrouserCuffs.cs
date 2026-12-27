// SPDX-License-Identifier: BSD-2-Clause

using System;

namespace GUO.Renderer.Uohd.Skeletal
{
    using Vector3 = System.Numerics.Vector3;

    // Source-space planes travel with the trousers. Coverage requires a
    // tall shaft on that leg, independent of view, depth and draw order.
    internal readonly record struct TrouserCuffs(float Left, float Right)
    {
        internal bool Active => float.IsFinite(Left) || float.IsFinite(Right);

        internal static TrouserCuffs FromShafts(
            float leftTop, float rightTop, float leftAnkle, float rightAnkle, float leftKnee, float rightKnee) =>
            new(CuffHeight(leftTop, leftAnkle, leftKnee), CuffHeight(rightTop, rightAnkle, rightKnee));

        private static float CuffHeight(float top, float ankle, float knee)
        {
            // A shaft can end just below the knee. The upper-calf threshold
            // leaves ankle shoes and the tall straps on sandals intact.
            const float UpperCalf = .85f;
            return knee > ankle && top > ankle + (knee - ankle) * UpperCalf ? top : float.NegativeInfinity;
        }

        internal bool Clips(float x, float y) => Active && y < (x >= 0f ? Left : Right);

        internal bool ClipsTriangle(Vector3 a, Vector3 b, Vector3 c) =>
            MathF.Max(a.Y, MathF.Max(b.Y, c.Y)) < (
                a.X >= 0f && b.X >= 0f && c.X >= 0f ? Left
                : a.X < 0f && b.X < 0f && c.X < 0f ? Right
                : MathF.Min(Left, Right));

        internal static TrouserCuffs ForBoots(GltfModel boots, Skeleton skeleton)
        {
            if (boots == null || !skeleton.Index.TryGetValue("calf_l", out int leftKnee) ||
                !skeleton.Index.TryGetValue("calf_r", out int rightKnee) ||
                !skeleton.Index.TryGetValue("foot_l", out int leftAnkle) ||
                !skeleton.Index.TryGetValue("foot_r", out int rightAnkle))
                return new(float.NegativeInfinity, float.NegativeInfinity);
            float leftTop = float.NegativeInfinity, rightTop = float.NegativeInfinity;
            foreach (CpuSkinnedMesh mesh in boots.Meshes)
            {
                if (mesh.Positions == null) continue;
                foreach (Vector3 point in mesh.Positions)
                {
                    if (point.X >= 0f) leftTop = MathF.Max(leftTop, point.Y);
                    else rightTop = MathF.Max(rightTop, point.Y);
                }
            }
            return FromShafts(leftTop, rightTop,
                skeleton.RestGlobal[leftAnkle].Translation.Y, skeleton.RestGlobal[rightAnkle].Translation.Y,
                skeleton.RestGlobal[leftKnee].Translation.Y, skeleton.RestGlobal[rightKnee].Translation.Y);
        }
    }
}
