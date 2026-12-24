// SPDX-License-Identifier: BSD-2-Clause
using System;

namespace GUO.Renderer.Uohd.Skeletal
{
    // The weights form a triangle: standing is the remainder after sit and lie.
    internal static class RestPoseMath
    {
        internal static float Ease(float progress)
        {
            float t = Math.Clamp(progress, 0f, 1f);
            return t * t * (3f - 2f * t);
        }

        // Rest transitions in classic animation frames (GUO.Game.Constants.CHARACTER_ANIMATION_DELAY each).
        // Lying down plays LyingDownPoses' 16 steps over 12 frames; getting up replays them
        // backwards in 8; sitting down or standing up takes four.
        internal const int LieDownFrames = 12, GetUpFromLyingFrames = 8, SitFrames = 4;

        // The 16-way steps from the seat's facing to the lying facing: a quarter turn either way
        // from a long side, none at the foot. Anything else turns at once.
        internal static int LieTurnSteps(int seatDir, int lieDir)
        {
            int diff = (lieDir - seatDir) & 15;
            if (diff > 8) diff -= 16;
            return Math.Abs(diff) <= 4 ? diff : 0;
        }

        internal static int LieDownTotalFrames(int sitFrames, int turnSteps) => sitFrames + Math.Abs(turnSteps) + LieDownFrames;

        // The authored knees lift in keys 1..5. Turn with that lift, then
        // settle on the sleeping line before the shoulders meet the pillow.
        internal static (float Lie, float Pivot, float Slide) BedMotion(float frame, int turnSteps)
        {
            float t = Math.Clamp(frame / LieDownTotalFrames(0, turnSteps), 0f, 1f);
            const float kneesUp = .375f;
            float lie = t < kneesUp ? .5f * t / kneesUp : .5f + .5f * (t - kneesUp) / (1f - kneesUp);
            return (lie, Ease(t / .34f), Ease(t / .48f));
        }

        internal static float SeatTranslationY(byte sit) => -0.85f * sit / 16f;
    }
}
