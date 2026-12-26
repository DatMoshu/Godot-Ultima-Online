// SPDX-License-Identifier: BSD-2-Clause

using System;
using System.Numerics;
using Uohd.Physics;

namespace GUO.Renderer.Uohd.Skeletal
{
    using Vector3 = System.Numerics.Vector3;
    // Build missing jump keys once on the animal's own rig. The mobile supplies the flight
    // arc, so these clips only gather, fold the legs, reach for the ground and absorb impact.
    internal static class MountJumpClips
    {
        internal static void AddMissing(ushort body, GltfModel model)
        {
            if (body is not (210 or 218 or 219 or 220) || !model.Clips.TryGetValue(2, out AnimationClip stand))
                return;

            Skeleton rig = model.Skeleton;
            var locals = new Matrix4x4[rig.Names.Length];
            var rest = new Matrix4x4[locals.Length];
            stand.Sample(rig, 0, locals);
            rig.Globals(locals, rest);
            Add(JumpWire.StandingAction);
            Add(JumpWire.HorseWalkAction);
            Add(JumpWire.HorseRunAction);

            void Add(byte action)
            {
                if (model.Clips.ContainsKey(action)) return;
                AnimationClip clip = Build(rig, rest, body == 220, action);
                if (clip != null) model.Clips.Add(action, clip);
            }
        }

        private static AnimationClip Build(Skeleton rig, Matrix4x4[] rest, bool llama, byte action)
        {
            // Match Mobile.TryGetJumpFrame, including the shorter descent of a moving jump.
            bool standing = action == JumpWire.StandingAction;
            bool running = action == JumpWire.HorseRunAction;
            int launch = standing ? 3 : 0, apex = standing ? 8 : 5, land = standing ? 13 : 9;
            int count = standing ? 20 : 16;
            var clip = new AnimationClip { FrameCount = count, Matrices = new() };
            var motion = new Matrix4x4?[rest.Length];
            var globals = new Matrix4x4[rest.Length];
            foreach (int i in rig.Order) clip.Matrices[i] = new Matrix4x4[count];

            for (int key = 0; key < count; key++)
            {
                Array.Clear(motion);
                float phase = key <= apex ? Math.Max(0, key - launch) / (float)(apex - launch)
                    : 1f + Math.Min(key - apex, land - apex) / (float)(land - apex);
                float air = MathF.Sin(phase * MathF.PI * .5f);
                float swing = MathF.Sin(phase * MathF.PI);
                float gather = key < launch ? MathF.Sin(MathF.PI * key / launch)
                    : key > land ? MathF.Sin(MathF.PI * (key - land) / (count - 1 - land)) : 0f;
                float tuck = air * (running ? 1f : .82f) + .32f * gather;
                float sweep = (standing ? 5f : 17f) * swing;
                float pitch = (standing ? -4f : -9f) * swing + 3f * gather;
                // Carry the running stride through launch and contact. When movement stops,
                // the recovery keys return the neck and feet to their idle position.
                float run = running ? Math.Min(1f, (count - 1 - key) / 6f) : 0f;
                float lowest = float.PositiveInfinity;
                bool valid = true;

                // Absolute pitch around each joint, following the transformed parent endpoint.
                // The feet on both rigs are independent root children, so explicitly attach
                // them to the end of the lower leg for the duration of the jump.
                Matrix4x4 Turn(string name, float degrees, Matrix4x4 parent, bool foot = false)
                {
                    if (!rig.Index.TryGetValue(name, out int i))
                    {
                        valid = false;
                        return parent;
                    }

                    Vector3 pivot = rest[i].Translation;
                    Vector3 shift = Vector3.Transform(pivot, parent) - pivot;
                    if (foot) lowest = Math.Min(lowest, shift.Y);
                    Matrix4x4 delta = Matrix4x4.CreateRotationX(degrees * MathF.PI / 180f, pivot)
                        * Matrix4x4.CreateTranslation(shift);
                    motion[i] = delta;
                    return delta;
                }

                Matrix4x4 torso = Turn(llama ? "Body" : "body", pitch, Matrix4x4.Identity);
                float reach = (llama ? 12f : 29f) * run * (1f - .65f * air);
                var neck = Turn(llama ? "Neck" : "neck", reach + 8f * tuck + pitch * .35f, torso);
                Turn(llama ? "Head" : "head", .3f * reach - 5f * swing, neck);
                if (!llama)
                {
                    var tail = Turn("tail_base", 19f * run + 12f * tuck + 7f * swing, torso);
                    Turn("tail_mid", 22f * run + 17f * tuck - 5f * swing, tail);
                }

                for (int side = -1; side <= 1; side += 2)
                {
                    float stride = sweep + side * ((standing ? 2f : 9f) * air + 21f * run * (1f - air));
                    if (llama)
                    {
                        string suffix = side < 0 ? ".L" : ".R";
                        var knee = Turn("FrontUpLeg" + suffix, -42f * tuck + stride, torso);
                        var shin = Turn("FrontLowLeg" + suffix, 56f * tuck + stride, knee);
                        Turn("FrontFoot" + suffix, 48f * tuck + stride, shin, true);
                        var thigh = Turn("BackUpLeg" + suffix, 31f * tuck + stride, torso);
                        var hock = Turn("BackLowLeg" + suffix, -38f * tuck + stride, thigh);
                        Turn("BackFoot" + suffix, 18f * tuck + stride, hock, true);
                    }
                    else
                    {
                        string suffix = side < 0 ? "_l" : "_r";
                        var thigh = Turn("thigh" + suffix, -30f * tuck + stride, torso);
                        var shin = Turn("shin" + suffix, 32f * tuck + stride, thigh);
                        var ankle = Turn("ankle" + suffix, 8f * tuck + stride, shin);
                        Turn("foot" + suffix, 24f * tuck + stride, ankle, true);
                    }
                }

                if (!valid) return null; // A replacement model can have a different skeleton.
                // Keep contact through the crouch and release the feet as the animal rises.
                foreach (int i in rig.Order)
                {
                    int parent = rig.Parent[i];
                    motion[i] ??= parent < 0 ? Matrix4x4.Identity : motion[parent];
                    globals[i] = rest[i] * motion[i].Value;
                    globals[i].M42 -= lowest * (1f - air);
                    if (parent < 0) clip.Matrices[i][key] = globals[i];
                    else if (Matrix4x4.Invert(globals[parent], out Matrix4x4 inverse))
                        clip.Matrices[i][key] = globals[i] * inverse;
                    else return null;
                }
            }
            return clip;
        }
    }
}
