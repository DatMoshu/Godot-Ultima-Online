// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Numerics;

namespace GUO.Renderer.Uohd.Skeletal;
    using Vector3 = System.Numerics.Vector3;

// Clip 25 straddles a saddle. Keep its upper body and plant both feet on the
// chair's floor before skinning, so shoes, trousers and the robe follow the legs.
internal static class ChairPose
{

    internal static float Translation(float seatZ, float pixelsPerMeter, byte sit)
    {
        // After the knees turn forward the supported underside of the
        // standard 400/401 rigs is about .51 m above the rider origin.
        return RestPoseMath.SeatTranslationY(sit) + (4f * seatZ / pixelsPerMeter - .51f) * sit / 16f;
    }

    internal static void Plant(Skeleton rig, Matrix4x4[] local, Matrix4x4[] world, float translationY, byte sit)
    {
        if (sit == 0) return;
        Leg("thigh_l", "calf_l", "foot_l", "ball_l", 1);
        Leg("thigh_r", "calf_r", "foot_r", "ball_r", -1);
        rig.Globals(local, world);

        void Leg(string thigh, string calf, string foot, string ball, int side)
        {
            if (!rig.Index.TryGetValue(thigh, out int hip) || !rig.Index.TryGetValue(calf, out int knee) ||
                !rig.Index.TryGetValue(foot, out int ankle) || !rig.Index.TryGetValue(ball, out int toe) ||
                rig.Parent[knee] != hip || rig.Parent[ankle] != knee || rig.Parent[toe] != ankle) return;
            var start = world[hip].Translation;
            float upper = Vector3.Distance(start, world[knee].Translation);
            // Ankle above the sole, just beyond the seat lip. The pole keeps
            // each knee over its own foot without stretching either bone.
            var target = new Vector3(.15f * side, .09f - translationY, upper + .035f);
            LimbPose.Reach(rig, local, world, hip, knee, ankle, toe, target,
                new Vector3(.12f * side, 0, 1), new Vector3(.08f * side, -.45f, 1), sit / 16f);
        }
    }
}
