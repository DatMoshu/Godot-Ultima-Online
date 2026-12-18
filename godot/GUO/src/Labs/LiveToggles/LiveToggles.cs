// SPDX-License-Identifier: BSD-2-Clause
#if GUO_LABS
using System;
using GUO.Configuration;
using GUO.Game;
using GUO.Labs.Sparks;
using GUO.Labs.Volumetrics;
using GUO.Renderer.SpeedMode;

namespace GUO.Labs.LiveToggles;

/// <summary>
/// Live switches for <see cref="VolumetricsLab"/> (fog) and <see cref="SparksLab"/> (sparks),
/// driven from the normal command path and Options. Both labs need Lighting speed mode, because
/// their light and draw passes run inside it. Inactive labs cost nothing: <see cref="Step"/>
/// touches a lab only while it is <c>Active</c>.
/// </summary>
public static class LiveToggles
{
    /// <summary>Britain bank plaza, where the fog emitters are hardcoded (VolumetricsLab.InitBritainPlaza).</summary>
    internal const int PlazaX = 1435;
    internal const int PlazaY = 1697;
    private const float FarTiles = 40f;
    private const float BurstInterval = 1.2f;
    private const float MaxStep = 0.1f;
    private const float NearLightTiles = 14f;

    private static float _burstTimer;
    private static bool _farNoted;
    private static uint _seed = 0x9E3779B9u;

    /// <summary>Gate: Lighting speed mode must be on and supported. Says why when not.</summary>
    private static bool SpeedModeReady(World world, string lab)
    {
        Profile profile = ProfileManager.CurrentProfile;
        if (profile != null && profile.LightingSpeedMode && SpeedModeDebug.Supported)
            return true;

        string why = SpeedModeDebug.Supported
            ? "Lighting speed mode is off."
            : "Lighting speed mode is unsupported here: " + (SpeedModeDebug.UnavailableReason ?? "not supported on this renderer") + ".";
        Say(world, $"labs {lab}: {why} Turn on the Lighting speed mode option, then try again. Nothing changed.");
        return false;
    }

    /// <summary>Last message the command printed. Read by LiveTogglesProbe; no game logic depends on it.</summary>
    internal static string LastMessage;

    private static void Say(World world, string text)
    {
        LastMessage = text;
        Godot.GD.Print("[labs] " + text);
        if (world != null)
            GameActions.Print(world, "[labs] " + text);
    }

    /// <summary>Entry point for <c>labs</c>. Args exclude the command name.</summary>
    internal static void Dispatch(World world, string[] args)
    {
        string verb = args.Length > 0 ? args[0].ToLowerInvariant() : "";
        string arg = args.Length > 1 ? args[1].ToLowerInvariant() : "";
        switch (verb)
        {
            case "fog" when arg == "on":
                SetFog(world, true);
                return;
            case "fog" when arg == "off":
                SetFog(world, false);
                return;
            case "sparks" when arg == "on":
                SetSparks(world, true);
                return;
            case "sparks" when arg == "off":
                SetSparks(world, false);
                return;
            case "sparks" when arg == "burst":
                Burst(world);
                return;
            default:
                Say(world, "usage: labs fog on|off   |   labs sparks on|off|burst   (needs Lighting speed mode)");
                return;
        }
    }

    internal static bool FogOn => VolumetricsLab.Active;
    internal static bool SparksOn => SparksLab.Active;

    internal static void ToggleFog(World world) => SetFog(world, !FogOn);
    internal static void ToggleSparks(World world) => SetSparks(world, !SparksOn);

    internal static void SetFog(World world, bool on)
    {
        if (!on)
        {
            VolumetricsLab.Active = false;
            VolumetricsLab.Reset();
            Say(world, "fog off.");
            return;
        }

        if (!SpeedModeReady(world, "fog on")) return;
        _farNoted = false;
        VolumetricsLab.InitBritainPlaza();
        Say(world, "fog on: Britain bank plaza emitters; daylight follows the shard light level.");
        CheckFar(world);
    }

    internal static void SetSparks(World world, bool on)
    {
        if (!on)
        {
            SparksLab.Active = false;
            SparksLab.Reset();
            Say(world, "sparks off.");
            return;
        }

        if (!SpeedModeReady(world, "sparks on")) return;
        if (!SparksLab.Active)
        {
            SparksLab.Reset();
            SparksLab.Active = true;
        }
        _burstTimer = 0f;
        Say(world, "sparks on: a burst near a nearby light every " + BurstInterval.ToString("0.0") + " s.");
    }

    /// <summary>One burst at the player now. Turns sparks on if they are off.</summary>
    internal static void Burst(World world)
    {
        if (!SpeedModeReady(world, "sparks burst")) return;
        if (!SparksLab.Active)
        {
            SparksLab.Reset();
            SparksLab.Active = true;
        }
        SpawnAt(world, nearLight: false);
        Say(world, "sparks burst at the player.");
    }

    private static uint NextSeed()
    {
        _seed = _seed * 1664525u + 1013904223u;
        return _seed;
    }

    private static void SpawnAt(World world, bool nearLight)
    {
        int px = world.Player.X;
        int py = world.Player.Y;
        int pz = world.Player.Z;
        uint seed = NextSeed();
        var pos = new Godot.Vector3(px + 0.5f, py + 0.5f, pz + 1f);
        if (nearLight && SparksLab.TryPickSceneLight(px, py, NearLightTiles, (int)(seed & 0x7fffffff), out var lightPos))
            pos = lightPos;

        float angle = (seed & 0xffff) / 65535f * MathF.PI * 2f;
        var baseVel = new Godot.Vector3(MathF.Cos(angle) * 5f, MathF.Sin(angle) * 5f, 6f);
        SparksLab.SpawnBurst(pos, baseVel, 20, 2.5f, (int)(seed & 0x7fffffff));
    }

    private static void CheckFar(World world)
    {
        float dx = world.Player.X - PlazaX;
        float dy = world.Player.Y - PlazaY;
        float dist = MathF.Sqrt(dx * dx + dy * dy);
        if (dist > FarTiles)
        {
            if (!_farNoted)
            {
                _farNoted = true;
                Say(world, $"fog emitters are at Britain bank plaza ({PlazaX}, {PlazaY}); you are {dist:0} tiles away, so the fog will not be visible here.");
            }
        }
        else
        {
            _farNoted = false;
        }
    }

    /// <summary>
    /// Called once per game update from GameScene, under GUO_LABS. Steps each lab only while active.
    /// <paramref name="ambient"/> is the shard light level as 0 (full light) to 1 (darkest).
    /// </summary>
    internal static void Step(World world, float dt, float ambient)
    {
        if (world == null || !world.InGame) return;
        dt = Math.Clamp(dt, 0f, MaxStep);

        if (VolumetricsLab.Active)
        {
            VolumetricsLab.Daylight = Math.Clamp(1f - ambient, 0f, 1f);
            VolumetricsLab.Step(dt);
            CheckFar(world);
        }

        if (SparksLab.Active)
        {
            _burstTimer -= dt;
            if (_burstTimer <= 0f)
            {
                _burstTimer = BurstInterval;
                SpawnAt(world, nearLight: true);
            }
            SparksLab.Step(dt);
        }
    }
}
#endif
