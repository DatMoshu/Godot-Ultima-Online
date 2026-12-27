// SPDX-License-Identifier: BSD-2-Clause
using System;
using Uohd.Dances;
using Uohd.Physics;

namespace GUO.Renderer.Uohd.Skeletal;

// Evaluated at the same fractional key as the skeleton. No simulation history
// is needed when a pose is skipped, replayed or built on another worker.
internal readonly record struct CloakMotion(float Cycles = 0, float Stream = 0, float Pitch = 0,
    float Lift = 0, float Sway = 0)
{
    private static float Ease(float x)
    {
        x = Math.Clamp(x, 0, 1);
        return x * x * (3 - 2 * x);
    }

    internal CloakMotion BlendFrom(CloakMotion previous, float weight)
    {
        // Interpolate the travelling wave across the nearest wrap.
        float delta = previous.Cycles - Cycles;
        return new(Cycles + (delta - MathF.Round(delta)) * weight,
            float.Lerp(Stream, previous.Stream, weight), float.Lerp(Pitch, previous.Pitch, weight),
            float.Lerp(Lift, previous.Lift, weight), float.Lerp(Sway, previous.Sway, weight));
    }

    private static float JumpPitch(float phase)
    {
        // Let the hem lag below the shoulders on the way up. It floats
        // behind them at the apex, then rises as the wearer drops.
        float lag = Ease(phase * 3) * (1 - Ease((phase - .55f) / .45f));
        float lift = Ease((phase - 1) / .68f) * (1 - Ease((phase - 1.72f) / .50f));
        return -.15f * lag + .68f * lift;
    }

    internal static CloakMotion Sample(byte action, float frame, int count, bool running = false, bool shore = false,
        float? jumpPhase = null)
    {
        float t = Math.Clamp(frame / Math.Max(1, count - 1), 0, 1);
        float beat = MathF.Tau * t;
        float envelope = Ease(t * 4) * Ease((1 - t) * 4);

        // Mobile.AirborneFrame loops keys 5..12 or skips directly from 4
        // to 14. Match the wave and the angle at both ends of that loop.
        if (action is >= JumpWire.TakeoffAction and <= JumpWire.LandingAction
            or >= JumpWire.WalkTakeoffAction and <= JumpWire.WalkLandingAction)
        {
            float stage = action switch
            {
                JumpWire.TakeoffAction or JumpWire.WalkTakeoffAction => t,
                JumpWire.LandingAction or JumpWire.WalkLandingAction => 3 + t,
                _ when frame < 5 => 1 + Ease(frame / 4),
                _ when frame >= 14 => 2 + Ease((frame - 14) / 4),
                _ => 2
            };
            float cycle = stage / 4;
            if (action is JumpWire.AirAction or JumpWire.WalkAirAction && frame is >= 5 and < 14)
                cycle += Math.Min(1, (frame - 5) / 8);
            if (action <= JumpWire.LandingAction)
                return new(cycle, 1, JumpPitch(jumpPhase ?? (stage <= 2 ? stage / 2 : stage - 1)));
            float pitch = -.15f * MathF.Sin(stage * MathF.PI / 2);
            float lift = Ease(stage) * Ease(4 - stage);
            return new(cycle, lift, pitch - .62f);
        }

        return action switch
        {
            // Horse keys 0..5 climb, 5..9 fall, 9..15 recover.
            JumpWire.HorseRunAction => new(t, 1, JumpPitch(jumpPhase ??
                (frame <= 5 ? frame / 5 : frame <= 9 ? 1 + (frame - 5) / 4 : 2 + (frame - 9) / 6))),
            JumpWire.HorseWalkAction => new(Lift: .21f * envelope),
            JumpWire.StandingAction => new(Lift: envelope * (.15f - .11f * MathF.Sin(beat))),
            248 => new(Lift: .22f + .07f * MathF.Sin(beat * 2), Sway: .07f * MathF.Sin(beat)),
            249 => new(t, .82f, -.38f + .10f * MathF.Sin(beat)),
            247 => Scramble(t, running, shore),
            DanceWire.TavernReel => new(Lift: .17f * envelope, Sway: .16f * envelope * MathF.Sin(beat * 2)),
            DanceWire.CourtlyPavane => new(Lift: .09f * envelope, Sway: .11f * envelope * MathF.Sin(beat * 3)),
            DanceWire.TambourineSpin => new(Lift: .33f * envelope, Sway: .24f * envelope * MathF.Sin(beat - .7f)),
            _ => default
        };
    }

    private static CloakMotion Scramble(float t, bool running, bool shore)
    {
        // Wet cloth hangs lower as the shoulders clear the water. Lift
        // again with the push off the planted foot when continuing a run.
        float push = Ease((t - .58f) / .42f);
        float pull = Ease(t / .42f);
        float start = shore ? .82f : running ? 1 : 0;
        float stream = start * (1 - pull) + .52f * pull * (1 - push) + (running ? push : 0);
        return new(t, stream, -.38f * (shore ? 1 - pull : 0) - .61f * pull * (1 - push));
    }
}
