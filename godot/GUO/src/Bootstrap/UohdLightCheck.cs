// SPDX-License-Identifier: BSD-2-Clause
#if DEBUG
using System;
using Godot;
using GUO.Configuration;
using GUO.Game;
using GUO.Game.Scenes;
using GUO.Network;

namespace GUO.Host;

/// <summary>
///     Offline case "shard-light": sends a shard's light packets and checks that a 3D view gets as bright as
///     ClassicUO would draw the same moment. The numbers are ClassicUO's: (32 - darkness) / 32, or the player's
///     own light when that is more, and no darkness at all once the player's light reaches the shard's.
/// </summary>
internal static class UohdLightCheck
{
    private readonly record struct Moment(string What, byte Dark, byte Own, float Expected, Action<Profile, World> Setup = null);

    private static readonly Moment[] Moments =
    {
        new("day", 0, 0, 1),
        new("dusk", 12, 0, 20 / 32f),
        new("a dungeon", 26, 0, 6 / 32f),
        new("a dungeon with a lantern", 26, 10, 10 / 32f),
        new("a dungeon with night sight", 26, 26, 1),
        new("a dungeon with dark nights", 26, 0, 6 / 32f - .04f, (p, _) => p.UseDarkNights = true),
        new("a dungeon with alternative lights", 26, 0, 1, (p, _) => p.UseAlternativeLights = true),
        new("a dungeon with the player's light setting at 5", 26, 0, 27 / 32f, (p, w) =>
        {
            p.UseCustomLightLevel = true;
            w.Light.Overall = 5;
            w.Light.Personal = 0;
        })
    };

    internal static void Run(World world)
    {
        var tree = Client.Game.GetTree();
        var profile = ProfileManager.CurrentProfile;
        int frame = 0, failed = 0;
        Report(!new Profile().UseCelestialCycle, "a new profile follows the shard's light");
        tree.ProcessFrame += Step;

        void Report(bool ok, string what)
        {
            if (!ok) failed++;
            GD.Print($"[UOHD light] {(ok ? "pass" : "FAIL")}: {what}");
        }

        void Step()
        {
            // Four frames a moment: the packets go in on the first, the view has drawn with them by the last.
            var (index, part) = Math.DivRem(frame++, 4);
            var moment = Moments[index];
            if (part == 0)
            {
                profile.UseDarkNights = profile.UseAlternativeLights = profile.UseCustomLightLevel = false;
                moment.Setup?.Invoke(profile, world);
                uint me = world.Player.Serial;
                Send(world, [0x4E, (byte)(me >> 24), (byte)(me >> 16), (byte)(me >> 8), (byte)me, moment.Own]);
                Send(world, [0x4F, moment.Dark]);
            }
            if (part != 3) return;
            float drawn = Client.Game.GetScene<GameScene>().WorldView.Daylight;
            Report(Math.Abs(drawn - moment.Expected) < .001f, FormattableString.Invariant($"{moment.What}: {drawn:F3}, ClassicUO {moment.Expected:F3}"));
            if (index < Moments.Length - 1) return;
            tree.ProcessFrame -= Step;
            if (failed == 0) GD.Print("[UOHD] Shard light check passed.");
            else GD.PushError($"[UOHD] Shard light check failed: {failed}.");
            tree.Quit(failed == 0 ? 0 : 1);
        }
    }

    private static void Send(World world, byte[] packet) => PacketHandlers.Handler.ParsePackets(NetClient.Socket, world, packet);
}
#endif
