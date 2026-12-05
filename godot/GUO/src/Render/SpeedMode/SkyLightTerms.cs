// SPDX-License-Identifier: BSD-2-Clause
// Compatibility bookkeeping for existing artistic shadow strengths, not physical GI.
using System;
using N3 = System.Numerics.Vector3;

namespace GUO.Renderer.SpeedMode;

internal static class SkyLightTerms
{
    internal readonly record struct Terms(N3 Neutral, N3 Sky, N3 Direct, float Budget, bool Admitted);

    /// <summary>
    /// R8 MAX masks already include strength. Round its budget upward so a
    /// stored mask (notably .32 -> 82/255) cannot exceed the direct-light share.
    /// Nonfinite/negative input disables the share; finite values above one cap
    /// at one. This changes bookkeeping only, never the original shadow mask.
    /// </summary>
    internal static float QuantizedSunBudget(float strength)
    {
        if (!float.IsFinite(strength) || strength <= 0f) return 0f;
        return MathF.Ceiling(Math.Min(strength, 1f) * 255f) / 255f;
    }

    /// <summary>
    /// Split already-shadowed ambient RGB using an explicit quantized budget.
    /// visibility is the existing min(1-legacyMask, 1-structuralOcclusion).
    /// Both terms still contain the existing roof factor and night floor; the
    /// sky remainder is not a measured sky-irradiance estimate. Admitted=false
    /// identifies contradictory inputs rather than certifying a valid split.
    /// Neutral retains the old operation order regardless of the diagnostic terms.
    /// </summary>
    internal static Terms Split(N3 ambient, float roof, float visibility, float quantizedBudget)
    {
        float remainder = 1f - quantizedBudget;
        bool admitted = FiniteNonnegative(ambient) && float.IsFinite(roof) && roof >= 0f && roof <= 1f
            && float.IsFinite(quantizedBudget) && quantizedBudget >= 0f && quantizedBudget <= 1f
            && float.IsFinite(visibility) && visibility >= remainder && visibility <= 1f;
        return new(ambient * (roof * visibility), ambient * (roof * remainder),
            ambient * (roof * Math.Max(0f, visibility - remainder)), quantizedBudget, admitted);
    }

    private static bool FiniteNonnegative(N3 value) => float.IsFinite(value.X) && value.X >= 0f
        && float.IsFinite(value.Y) && value.Y >= 0f && float.IsFinite(value.Z) && value.Z >= 0f;

    private static float SmoothStep(float edge0, float edge1, float x)
    {
        float t = Math.Clamp((x - edge0) / (edge1 - edge0), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    private static N3 Lerp(N3 a, N3 b, float t) => a + (b - a) * Math.Clamp(t, 0f, 1f);

    /// <summary>
    /// Split outdoor lighting into cool sky/night ambient and warm directional
    /// sun key across the shard light level (0 = darkest night, 1 = full noon).
    /// </summary>
    internal static void EvaluateDayNight(float level, float nightFloor, out N3 sky, out N3 directSun)
    {
        float t = float.IsFinite(level) ? Math.Clamp(level, 0f, 1f) : 0f;
        float floor = float.IsFinite(nightFloor) ? Math.Clamp(nightFloor, 0f, 1f) : 0.03f;

        // Deep blue-slate night floor calibrated so stone roofs (~0.39) and cobbles (~0.18)
        // retain readable silhouettes (~0.075-0.095 on roofs, ~0.035-0.045 on cobbles).
        N3 nightSky = new N3(0.15f, 0.185f, 0.245f) * MathF.Max(1f, floor / 0.18f);
        N3 duskSky = new(0.21f, 0.25f, 0.36f);
        N3 noonSky = new(0.42f, 0.46f, 0.54f);

        float skyMid = SmoothStep(0.12f, 0.55f, t);
        float skyHigh = SmoothStep(0.50f, 0.95f, t);
        sky = Lerp(Lerp(nightSky, duskSky, skyMid), noonSky, skyHigh);

        // Direct sun fades out cleanly below twilight, warms to golden-amber at dusk,
        // and sums with noonSky to (1, 1, 1) at full noon.
        float sunPresence = SmoothStep(0.18f, 0.52f, t);
        float sunWarmth = SmoothStep(0.45f, 0.92f, t);
        N3 duskSun = new(0.62f, 0.43f, 0.21f);
        N3 noonSun = new(0.58f, 0.54f, 0.46f);
        directSun = Lerp(duskSun, noonSun, sunWarmth) * sunPresence;
    }

    // Inserted into the real light fragment after its existing roof/sun queries.
    // The host supplies Q in ambient-only origin_curve.w. Probe terms use the
    // same production shader and preserve alpha=1; their RGB, not alpha, sums.
    // In ordinary mode the original expression and operation order stay literal.
    internal const string OutputGlsl = """
        if(pc.screen_mode.w==1.0) {
            light=vec4(pc.ambient_roof.rgb*(roof*(1.0-pc.origin_curve.w)),1); return;
        }
        if(pc.screen_mode.w==2.0) {
            light=vec4(pc.ambient_roof.rgb*(roof*max(0.0,sun-(1.0-pc.origin_curve.w))),1); return;
        }
        light=vec4(pc.ambient_roof.rgb*(roof*sun),1); return;
""";
}
