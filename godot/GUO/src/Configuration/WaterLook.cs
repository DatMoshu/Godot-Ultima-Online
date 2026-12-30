// SPDX-License-Identifier: BSD-2-Clause
// GUO-owned (owner request 2026-12-30, ADR-0037): the Water panel's named looks
// and the player's saved Custom look. Data only; percentages are of the active
// style's own numbers.
using System;

namespace GUO.Configuration;

/// <summary>One water look: what a named look or the saved Custom look sets.</summary>
internal sealed record WaterLook
{
    public string Style { get; set; } = "lighting";
    public int Speed { get; set; } = 100;
    public int Wave { get; set; } = 100;
    public int Glint { get; set; } = 100;
    public int Wind { get; set; }
    public int Foam { get; set; } = 100;
    public int Shore { get; set; } = 100;
    public int Depth { get; set; } = 100;
    public int Caustics { get; set; } = 100;
    public bool Ripples { get; set; } = true;
    public int RippleDensity { get; set; } = 65;
    public int Wake { get; set; } = 100;
    public bool Shallow { get; set; }
    public int ShallowStrength { get; set; } = 20;

    /// <summary>The look a profile is showing now.</summary>
    public static WaterLook From(Profile p) => new()
    {
        Style = p.WaterStyle,
        Speed = p.WaterTuneSpeed, Wave = p.WaterTuneWave, Glint = p.WaterTuneGlint,
        Wind = (int)MathF.Round(p.WindStrength * 100),
        Foam = p.WaterTuneFoam, Shore = p.WaterTuneShore, Depth = p.WaterTuneDepth, Caustics = p.WaterTuneCaustics,
        Ripples = UoPlusOptions.Requested(p, UoPlusFeature.WaterRipples),
        RippleDensity = UoPlusOptions.Density(p, UoPlusFeature.WaterRipples),
        Wake = p.WaterTuneWake,
        Shallow = UoPlusOptions.Requested(p, UoPlusFeature.ShallowShores),
        ShallowStrength = UoPlusOptions.Density(p, UoPlusFeature.ShallowShores),
    };

    /// <summary>
    /// Writes the numbers to a profile; the style is the caller's, since a map or a shard may
    /// decide it. A named look (<paramref name="whole"/> false) leaves ripples and shallow
    /// shores switched as the player had them.
    /// </summary>
    public void ApplyNumbers(Profile p, bool whole)
    {
        p.WaterTuneSpeed = Speed;
        p.WaterTuneWave = Wave;
        p.WaterTuneGlint = Glint;
        p.WindStrength = Wind / 100f;
        p.WaterTuneFoam = Foam;
        p.WaterTuneShore = Shore;
        p.WaterTuneDepth = Depth;
        p.WaterTuneCaustics = Caustics;
        p.WaterTuneWake = Wake;
        bool ripples = whole ? Ripples : UoPlusOptions.Requested(p, UoPlusFeature.WaterRipples);
        UoPlusOptions.Set(p, UoPlusFeature.WaterRipples, ripples, RippleDensity);
        if (whole) UoPlusOptions.Set(p, UoPlusFeature.ShallowShores, Shallow, ShallowStrength);
    }

    /// <summary>The same numbers, ignoring the style and the switches a named look leaves alone.</summary>
    public bool SameNumbers(WaterLook other) =>
        this == other with { Style = Style, Ripples = Ripples, Shallow = Shallow, ShallowStrength = ShallowStrength };
}

/// <summary>The named starting looks. All are the Lighting style.</summary>
internal static class WaterLooks
{
    // The numbers of the Calm Harbor, Clear Coast and Choppy Sea presets they replace, with the
    // ripples and the wake to match. Rough no longer previews a storm: a look is only what is saved.
    internal static readonly (string Name, WaterLook Look)[] Named =
    {
        ("Calm", new WaterLook { Speed = 75, Wave = 65, Glint = 45, Wind = 25, Foam = 65, Shore = 60, Depth = 110, Caustics = 75, RippleDensity = 50, Wake = 80 }),
        ("Coastal", new WaterLook { Speed = 90, Wave = 80, Glint = 70, Wind = 40, Foam = 80, Shore = 85, Depth = 130, Caustics = 110, RippleDensity = 65, Wake = 100 }),
        ("Rough", new WaterLook { Speed = 125, Wave = 120, Glint = 95, Wind = 85, Foam = 115, Shore = 115, Depth = 100, Caustics = 65, RippleDensity = 100, Wake = 130 }),
    };

    internal static WaterLook Find(string name)
    {
        foreach (var (n, look) in Named)
            if (string.Equals(n, name, StringComparison.OrdinalIgnoreCase)) return look;
        return null;
    }
}
