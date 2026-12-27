// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Numerics;

namespace GUO.Renderer.Uohd.Skeletal;
    using Vector3 = System.Numerics.Vector3;
    using Vector2 = System.Numerics.Vector2;

internal static class LimbPose
{
    internal static void Reach(Skeleton rig, Matrix4x4[] local, Matrix4x4[] world,
        int root, int mid, int end, int tip, Vector3 target, Vector3 pole, Vector3 direction, float weight)
    {
        var start = world[root].Translation;
        float upper = Vector3.Distance(start, world[mid].Translation);
        float lower = Vector3.Distance(world[mid].Translation, world[end].Translation);
        Aim(root, mid, Joint(target - start, upper, lower, pole));
        Aim(mid, end, target - world[mid].Translation);
        Aim(end, tip, direction);

        void Aim(int joint, int child, Vector3 to)
        {
            Vector3 from = Vector3.TransformNormal(local[child].Translation, world[joint]);
            float w = from.Length() * to.Length() + Vector3.Dot(from, to);
            if (w < 1e-7f) return;
            var rotation = Quaternion.Normalize(new Quaternion(Vector3.Cross(from, to), w));
            Rotate(rig, local, world, joint, Quaternion.Slerp(Quaternion.Identity, rotation, weight));
            world[child] = local[child] * world[joint];
        }
    }

    internal static void Rotate(Skeleton rig, Matrix4x4[] local, Matrix4x4[] world, int i, Quaternion turn)
    {
        int parent = rig.Parent[i];
        if (parent < 0 || !Matrix4x4.Invert(world[parent], out Matrix4x4 inverse)) return;
        var rotated = world[i] * Matrix4x4.CreateFromQuaternion(turn);
        rotated.Translation = world[i].Translation;
        world[i] = rotated;
        local[i] = rotated * inverse;
    }

    // Two-bone IK. Keep a small bend at full reach so an unreachable target cannot
    // stretch a limb or flip the elbow/knee through the straight position.
    internal static Vector3 Joint(Vector3 target, float upper, float lower, Vector3 pole)
    {
        float length = target.Length();
        if (length < 1e-5f || Math.Min(upper, lower) < 1e-5f) return Vector3.Zero;
        Vector3 axis = target / length;
        float margin = .005f * Math.Min(upper, lower);
        float reach = Math.Clamp(length, Math.Abs(upper - lower) + margin, upper + lower - margin);
        float along = (reach * reach + upper * upper - lower * lower) / (2 * reach);
        Vector3 normal = pole - axis * Vector3.Dot(axis, pole);
        if (normal.LengthSquared() < 1e-6f)
            normal = Vector3.Cross(axis, Math.Abs(axis.X) < .9f ? Vector3.UnitX : Vector3.UnitY);
        return axis * along + Vector3.Normalize(normal) * MathF.Sqrt(Math.Max(0, upper * upper - along * along));
    }
}
