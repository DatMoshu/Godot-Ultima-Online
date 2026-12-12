// SPDX-License-Identifier: BSD-2-Clause
#if GUO_LABS
// Headless contract for the `labs` chat command. It drives the real command path:
// CommandManager.Execute(name, tokens) with the name as args[0], as SystemChatControl
// does for "-labs ...". Needs --depth-world so SpeedModeDebug.Supported is true; the
// speed-mode gate is then the profile flag alone. Synthetic world; no shard or client data.
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Godot;
using GUO.Configuration;
using GUO.Game;
using GUO.Game.GameObjects;
using GUO.Game.Managers;
using GUO.Labs.Sparks;
using GUO.Labs.Volumetrics;
using GUO.Renderer.SpeedMode;

namespace GUO.Labs.LiveToggles;

public partial class LiveTogglesProbe : Node
{
    private const float Dt = 1f / 60f;

    public override void _Ready() => GetTree().Quit(Run() ? 0 : 1);

    internal static bool Run()
    {
        PropertyInfo currentProfile = typeof(ProfileManager).GetProperty(nameof(ProfileManager.CurrentProfile));
        PropertyInfo profilePath = typeof(ProfileManager).GetProperty(nameof(ProfileManager.ProfilePath));
        Profile savedProfile = ProfileManager.CurrentProfile;
        string savedPath = ProfileManager.ProfilePath;

        // World constructs ContainerManager, which may write a default file. Preserve
        // pre-existing files and retire only what this fixture created (ShardClockProbe pattern).
        string dataDir = Path.Combine(CUOEnviroment.ExecutablePath, "Data");
        string clientDir = Path.Combine(dataDir, "Client");
        string containerFile = Path.Combine(clientDir, "containers.txt");
        bool hadDataDir = Directory.Exists(dataDir), hadClientDir = Directory.Exists(clientDir);
        bool hadContainerFile = File.Exists(containerFile);
        try
        {
            var world = new World();
            // InGame needs a Player and a Map; LiveToggles.Step returns early without them.
            var player = (PlayerMobile)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(PlayerMobile));
            typeof(World).GetProperty(nameof(World.Player)).SetValue(world, player);
            var map = (GUO.Game.Map.Map)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(GUO.Game.Map.Map));
            typeof(World).GetProperty(nameof(World.Map)).SetValue(world, map);
            player.X = 1435;
            player.Y = 1697;
            player.Z = 0;

            var commands = new CommandManager(world);
            commands.Initialize();

            var profile = new Profile();
            currentProfile.SetValue(null, profile);
            profilePath.SetValue(null, Path.Combine(Path.GetTempPath(), "labs-commands-probe.json"));
            Reset();

            // 1. Lighting speed mode off: refuse, name the option, change nothing.
            profile.LightingSpeedMode = false;
            Execute(commands, "fog", "on");
            Require((LiveToggles.LastMessage ?? "").StartsWith("labs fog on: Lighting speed mode is off", StringComparison.Ordinal),
                "labs fog on with speed mode off names the option: " + LiveToggles.LastMessage);
            Require(!VolumetricsLab.Active && !SparksLab.Active, "refused fog/sparks leave both labs inactive");
            Execute(commands, "sparks", "on");
            Require((LiveToggles.LastMessage ?? "").StartsWith("labs sparks on: Lighting speed mode is off", StringComparison.Ordinal) && !SparksLab.Active,
                "labs sparks on with speed mode off refuses and stays inactive");

            // 2. Lighting speed mode on: fog and sparks run through the real command path.
            profile.LightingSpeedMode = true;
            Require(SpeedModeDebug.Supported, "smoke must pass --depth-world: " + (SpeedModeDebug.UnavailableReason ?? "unsupported"));

            Execute(commands, "fog", "on");
            Require(VolumetricsLab.Active, "labs fog on activates VolumetricsLab: " + LiveToggles.LastMessage);
            var energies = new HashSet<float>();
            for (int i = 0; i < 12; i++)
            {
                LiveToggles.Step(world, Dt, 0.5f);
                if (VolumetricsLab.FrameLights.Count > 0) energies.Add(VolumetricsLab.FrameLights[0].Energy);
            }
            Require(energies.Count > 1, "active fog advances over Step calls (flicker changes energy)");

            Execute(commands, "sparks", "on");
            Require(SparksLab.Active, "labs sparks on activates SparksLab: " + LiveToggles.LastMessage);
            // Steps of 0.1 s; a burst fires every 1.2 s, so 40 steps yield several bursts.
            for (int i = 0; i < 40; i++)
                LiveToggles.Step(world, 0.1f, 0.5f);
            Require(SparksLab.ActiveCount > 0, "active sparks spawn bursts over Step calls");

            int beforeBurst = SparksLab.ActiveCount;
            Execute(commands, "sparks", "burst");
            Require(SparksLab.ActiveCount > beforeBurst,
                $"labs sparks burst adds sparks: {beforeBurst} -> {SparksLab.ActiveCount}");

            Execute(commands, "fog", "off");
            Require(!VolumetricsLab.Active && VolumetricsLab.FrameLights.Count == 0,
                "labs fog off inactivates and clears fog lights");

            Execute(commands, "sparks", "off");
            Require(!SparksLab.Active && SparksLab.ActiveCount == 0 && SparksLab.FrameLights.Count == 0,
                "labs sparks off inactivates and clears sparks and lights");

            // Off-state: a following Step changes nothing.
            for (int i = 0; i < 20; i++)
                LiveToggles.Step(world, 0.1f, 0.5f);
            Require(!VolumetricsLab.Active && VolumetricsLab.FrameLights.Count == 0
                && !SparksLab.Active && SparksLab.ActiveCount == 0 && SparksLab.FrameLights.Count == 0,
                "after off, Step leaves no frame lights and no active sparks or embers");

            // 3. Unknown verb prints the usage line.
            Execute(commands, "bogus");
            Require((LiveToggles.LastMessage ?? "").StartsWith("usage: labs fog", StringComparison.Ordinal),
                "unknown verb prints usage: " + LiveToggles.LastMessage);

            GD.Print("[labs-commands] PASS speed-mode-gate=pass fog=pass sparks=pass burst=pass off-clean=pass usage=pass command-path=CommandManager.Execute");
            return true;
        }
        catch (Exception ex)
        {
            GD.PushError("[labs-commands] FAIL: " + ex.Message);
            return false;
        }
        finally
        {
            Reset();
            currentProfile.SetValue(null, savedProfile);
            profilePath.SetValue(null, savedPath);
            if (!hadContainerFile && File.Exists(containerFile)) File.Delete(containerFile);
            if (!hadClientDir && Directory.Exists(clientDir) && Directory.GetFileSystemEntries(clientDir).Length == 0)
                Directory.Delete(clientDir);
            if (!hadDataDir && Directory.Exists(dataDir) && Directory.GetFileSystemEntries(dataDir).Length == 0)
                Directory.Delete(dataDir);
        }
    }

    // Same call SystemChatControl makes for "-labs ...": Execute(tt[0], tt), the name is also args[0].
    private static void Execute(CommandManager commands, params string[] words)
    {
        LiveToggles.LastMessage = null;
        var tokens = new string[words.Length + 1];
        tokens[0] = "labs";
        Array.Copy(words, 0, tokens, 1, words.Length);
        commands.Execute("labs", tokens);
    }

    private static void Reset()
    {
        VolumetricsLab.Active = false;
        VolumetricsLab.Reset();
        SparksLab.Active = false;
        SparksLab.Reset();
        LiveToggles.LastMessage = null;
    }

    private static void Require(bool cond, string message)
    {
        if (!cond) throw new InvalidOperationException(message);
    }
}
#endif
