// SPDX-License-Identifier: BSD-2-Clause
#if DEBUG
using System;
using System.Reflection;
using GUO.Game;
using GUO.Game.GameObjects;
using GUO.Game.Managers;
using GUO.Game.Scenes;
using GUO.Input;
using GUO.IO;
using GUO.Network;
using SDL = GUO.Platform.Sdl.SDL;
using Uohd.Celestial;
using Uohd.Ships;

namespace GUO.Host;

/// <summary>
///     Offline proof that a shard which never offers UOHD gets ClassicUO's client: its packets are read as
///     leniently as upstream reads them, UOHD-only commands change nothing, and walking and Space do what
///     they always did. The "ordinary" cases of tools/scenarios/client/uohd_world.json run it.
/// </summary>
internal static class UohdOrdinaryCheck
{
    internal static void Run(World world)
    {
        int frame = 0, passed = 0, failed = 0;
        var tree = Client.Game.GetTree();
        tree.ProcessFrame += Step;

        void Check(bool ok, string what)
        {
            if (ok) passed++;
            else failed++;
            Godot.GD.Print($"[UOHD ordinary] {(ok ? "pass" : "FAIL")}: {what}");
        }

        void Step()
        {
            switch (++frame)
            {
                case 10:
                    try { Packets(world, Check); }
                    catch (Exception ex) { Check(false, "packets threw " + ex); }
                    break;

                case 14:
                    UohdShot.LastRequest = null;
                    Key(true);
                    break;

                case 16:
                    Key(false);
                    // 0x02, direction, sequence and a four-byte key: seven bytes, no fine facing or sub-position.
                    Check(UohdShot.LastRequest is { Length: 7 } step && step[0] == 0x02 && (step[1] & 7) == (int)ArrowDown(),
                        $"arrow walking sends ClassicUO's request ({Convert.ToHexString(UohdShot.LastRequest ?? [])})");
                    Check(SolverUntouched(world), "walking uses ClassicUO's pathfinder, not the shared solver");
                    Check(!Client.Game.GetScene<GameScene>().TryArmJumpKey(new SDL.SDL_KeyboardEvent { key = (uint)SDL.SDL_Keycode.SDLK_SPACE }),
                        "Space is left to chat and macros");
                    tree.ProcessFrame -= Step;
                    Godot.GD.Print($"[UOHD ordinary] {passed} passed, {failed} failed");
                    tree.Quit(failed > 0 ? 1 : 0);
                    break;
            }
        }
    }

    // The key is screen-down in the original view; a turned 3D camera may walk another way.
    private static Game.Data.Direction ArrowDown() => Client.Game.GetScene<GameScene>().WorldView == null
        ? Game.Data.DirectionHelper.DirectionFromKeyboardArrows(false, true, false, false)
        : (Game.Data.Direction)(UohdShot.LastRequest[1] & 7);

    private static void Key(bool pressed)
    {
        using var key = new Godot.InputEventKey { Keycode = Godot.Key.Down, Pressed = pressed };
        GodotInput.Handle(key);
    }

    private static bool SolverUntouched(World world)
    {
        object scratch = typeof(Pathfinder).GetField("_scratch", BindingFlags.Instance | BindingFlags.NonPublic)
            ?.GetValue(world.Player.Pathfinder);
        return scratch is Uohd.Movement.ClientSurfaceWorkspace { CurrentCapacity: 0, TargetCapacity: 0 };
    }

    private static void Packets(World world, Action<bool, string> check)
    {
        ushort x = world.Player.X, y = world.Player.Y;
        sbyte z = world.Player.Z;

        // ClassicUO reads equipment to the zero serial or the end of the packet, whichever comes first.
        Send(world, Mobile(0x101, (ushort)(x + 1), y, z, 0x40000F01, terminator: true, trailing: 0));
        check(Dressed(world, 0x101), "0x78, exact length");
        Send(world, Mobile(0x102, (ushort)(x + 2), y, z, 0x40000F02, terminator: true, trailing: 4));
        check(Dressed(world, 0x102), "0x78 with four bytes after its terminator still shows the mobile");
        Send(world, Mobile(0x103, (ushort)(x + 3), y, z, 0x40000F03, terminator: false, trailing: 0));
        check(Dressed(world, 0x103), "0x78 without a terminator still shows the mobile");

        Send(world, Bundle(2, 0, 0x40000F11, 0x40000F12, x, y, z));
        check(OnGround(world, 0x40000F11) && OnGround(world, 0x40000F12), "0xF7, exact length");
        Send(world, Bundle(2, 2, 0x40000F13, 0x40000F14, x, y, z));
        check(OnGround(world, 0x40000F13) && OnGround(world, 0x40000F14), "0xF7 with two bytes after its records still shows both items");

        // Commands of the UOHD protocol, sent without its offer.
        Send(world, new ShipSnapshot { Flags = ShipFlags.Enabled }.Encode());
        check(!world.Ships.Available && !world.Ships.Enabled, "ship packets are ignored");
        Send(world, WorldClockWire.Encode(new WorldClock(true, 600)));
        check(!world.CelestialClock.Held, "clock packets are ignored");
        Send(world, [0xBF, 0, 6, 0, 0x86, 3]);
        check(!NetClient.Socket.PacketsTable.UsesUohdProtocol && !world.Player.UsesSubTileMovement,
            "a movement policy without an offer changes nothing");
    }

    private static void Send(World world, byte[] packet) => PacketHandlers.Handler.ParsePackets(NetClient.Socket, world, packet);

    private static bool Dressed(World world, uint serial) =>
        world.Mobiles.Get(serial) is { } mobile && mobile.FindItemByLayer(Game.Data.Layer.Robe) != null;

    private static bool OnGround(World world, uint serial) => world.Items.Get(serial) is { OnGround: true };

    private static byte[] Mobile(uint serial, ushort x, ushort y, sbyte z, uint robe, bool terminator, int trailing)
    {
        var w = new StackDataWriter(64);
        w.WriteUInt8(0x78);
        w.WriteUInt16BE(0);
        w.WriteUInt32BE(serial);
        w.WriteUInt16BE(400);
        w.WriteUInt16BE(x);
        w.WriteUInt16BE(y);
        w.WriteInt8(z);
        w.WriteUInt8(4);
        w.WriteUInt16BE(0);
        w.WriteUInt8(0);
        w.WriteUInt8(1);
        w.WriteUInt32BE(robe);
        w.WriteUInt16BE(0x1F03);
        w.WriteUInt8((byte)Game.Data.Layer.Robe);
        w.WriteUInt16BE(0x21);
        if (terminator) w.WriteUInt32BE(0);
        for (int i = 0; i < trailing; i++) w.WriteUInt8(0);

        return Finish(ref w);
    }

    // Two gold piles, in the High Seas record size every client since 7.0.9 reads.
    private static byte[] Bundle(ushort count, int trailing, uint first, uint second, ushort x, ushort y, sbyte z)
    {
        var w = new StackDataWriter(80);
        w.WriteUInt8(0xF7);
        w.WriteUInt16BE(0);
        w.WriteUInt16BE(count);

        foreach (uint serial in new[] { first, second })
        {
            w.WriteUInt8(0xF3);
            w.WriteUInt16BE(1);
            w.WriteUInt8(0);
            w.WriteUInt32BE(serial);
            w.WriteUInt16BE(0x0EED);
            w.WriteUInt8(0);
            w.WriteUInt16BE(5);
            w.WriteUInt16BE(5);
            w.WriteUInt16BE(x);
            w.WriteUInt16BE((ushort)(y + 1));
            w.WriteInt8(z);
            w.WriteUInt8(0);
            w.WriteUInt16BE(0);
            w.WriteUInt8(0);
            w.WriteUInt16BE(0);
        }

        for (int i = 0; i < trailing; i++) w.WriteUInt8(0);

        return Finish(ref w);
    }

    private static byte[] Finish(ref StackDataWriter w)
    {
        byte[] packet = w.RawBuffer[..w.BytesWritten].ToArray();
        w.Dispose();
        packet[1] = (byte)(packet.Length >> 8);
        packet[2] = (byte)packet.Length;

        return packet;
    }
}
#endif
