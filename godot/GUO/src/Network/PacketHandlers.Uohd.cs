// SPDX-License-Identifier: BSD-2-Clause

using System;
using System.Collections.Generic;
using GUO.Compat;
using GUO.Configuration;
using GUO.Game;
using GUO.Game.Data;
using GUO.Game.GameObjects;
using GUO.Game.Managers;
using GUO.Game.UI.Gumps;
using GUO.IO;
using GUO.Renderer.Uohd;
using GUO.Utility.Logging;
using Uohd.Movement;

namespace GUO.Network
{
    /// <summary>
    ///     PORT DEVIATION (GUO): the frames of a UOHD connection (ADR-0060, ADR-0062). The shared codec
    ///     (Uohd.Movement.ClassicWire) validates each extended frame; ClassicUO's own handler then reads the
    ///     classic part of it, with the fine pose alongside in <see cref="_fine" />.
    /// </summary>
    /// <remarks>
    ///     AnalyzePacket looks in this table only while the connection negotiated UOHD framing. On every
    ///     other shard nothing here runs: the frames keep upstream's lenient readers, and the extended
    ///     commands below stay unhandled, free for an installed mod.
    /// </remarks>
    internal sealed partial class PacketHandlers
    {
        // The framing of the packet being parsed; default on an ordinary connection.
        private static ClassicFraming _framing;

        // The fine pose of the frame being handled; default (the tile's centre) on an ordinary frame.
        private static FinePose _fine;

        private readonly struct FinePose(sbyte subX, sbyte subY, byte facing, bool walks, bool incoming)
        {
            public readonly sbyte SubX = subX, SubY = subY;
            public readonly byte Facing = facing;

            /// <summary>A mobile's pose (0x77, 0x78), rather than an item's offset (0xF3).</summary>
            public readonly bool Walks = walks;

            /// <summary>A 0x78: the mobile came into view or was refreshed, it did not have to walk here.</summary>
            public readonly bool Incoming = incoming;
        }

        private static readonly OnPacketBufferReader[] _uohdHandlers = UohdHandlers();

        private static OnPacketBufferReader[] UohdHandlers()
        {
            var table = new OnPacketBufferReader[0x100];
            table[ClassicWire.PlayerUpdateId] = UpdatePlayerUohd;
            table[ClassicWire.MoveRejectId] = DenyWalkUohd;
            table[ClassicWire.MoveAckId] = ConfirmWalkUohd;
            table[ClassicWire.MobileMovingId] = UpdateCharacterUohd;
            table[ClassicWire.MobileIncomingId] = UpdateObjectUohd;
            table[0xBF] = ExtendedCommandUohd;
            table[ClassicWire.WorldObjectId] = UpdateItemUohd;
            table[0xF6] = BoatMovingUohd;
            table[ClassicWire.BundleId] = PacketListUohd;

            return table;
        }

        private static void Malformed(int id, int length) => Log.Warn($"Malformed UOHD 0x{id:X2} ({length} bytes)");

        // Hands `length` classic bytes to ClassicUO's handler, positioned past the packet's header.
        private static void Classic(OnPacketBufferReader handler, World world, ReadOnlySpan<byte> frame, int header, in FinePose pose)
        {
            var reader = new StackDataReader(frame);
            reader.Seek(header);
            _fine = pose;

            try
            {
                handler(world, ref reader);
            }
            finally
            {
                _fine = default;
            }
        }

        private static bool ApplyFinePose(World world, Mobile mobile, bool created, ushort x, ushort y, sbyte z, Direction direction, bool run)
        {
            bool initial = created || world.Get(mobile) == null || mobile.X == 0xFFFF && mobile.Y == 0xFFFF;
            byte facing = Uohd.Movement.FineDirection.Resolve(_fine.Facing, (byte)direction);
            mobile.ApplyRemotePose(new RemotePose(x, y, z, _fine.SubX, _fine.SubY, facing), run, _fine.Incoming, initial);

            return true;
        }

        // 0x20, 22 bytes: seeds or corrects the player's offset and heading in both walking modes.
        private static void UpdatePlayerUohd(World world, ref StackDataReader p)
        {
            using ClassicWireFrame frame = ClassicWireFrame.Of(p);

            if (!ClassicWire.TryReadPlayerUpdate(frame.Data, frame.Offset, frame.Length, _framing, out PlayerUpdateFields f))
            {
                Malformed(ClassicWire.PlayerUpdateId, frame.Length);

                return;
            }

            if (world.Player == null)
            {
                return;
            }

            Direction direction = (Direction)f.Direction;

            if (f.Serial == world.Player)
            {
                world.Player.SetSubTilePosition(f.SubX, f.SubY);
                direction = world.Player.UpdateFineFacing(f.Facing, direction);
            }

            UpdatePlayer(world, f.Serial, f.Body, f.GraphicInc, f.Hue, (Flags)f.Flags, f.X, f.Y, f.Z, f.ServerId, direction);
        }

        // 0x21, 11 bytes.
        private static void DenyWalkUohd(World world, ref StackDataReader p)
        {
            using ClassicWireFrame frame = ClassicWireFrame.Of(p);

            if (!ClassicWire.TryReadMoveReject(frame.Data, frame.Offset, frame.Length, _framing, out MoveRejectFields f))
            {
                Malformed(ClassicWire.MoveRejectId, frame.Length);

                return;
            }

            if (world.Player == null)
            {
                return;
            }

            world.Player.SetSubTilePosition(f.SubX, f.SubY);
            Direction direction = world.Player.UpdateFineFacing(f.Facing, (Direction)f.Direction & Direction.Up);
            world.Player.Direction = direction;
            world.Player.Walker.DenyWalk(f.Sequence, f.X, f.Y, f.Z);
            world.Player.Direction = direction;

            world.Weather.Reset();
        }

        // 0x22, 5 bytes.
        private static void ConfirmWalkUohd(World world, ref StackDataReader p)
        {
            using ClassicWireFrame frame = ClassicWireFrame.Of(p);

            if (!ClassicWire.TryReadMoveAck(frame.Data, frame.Offset, frame.Length, _framing, out MoveAckFields f))
            {
                Malformed(ClassicWire.MoveAckId, frame.Length);

                return;
            }

            if (world.Player == null)
            {
                return;
            }

            byte noto = (byte)(f.Notoriety & ~0x40);
            world.Player.NotorietyFlag = (NotorietyFlag)(noto == 0 || noto >= 8 ? 0x01 : noto);
            world.Player.Walker.ConfirmWalk(f.Sequence, f.SubX, f.SubY);
            world.Player.AddToTile();
        }

        // 0x77, 20 bytes: the classic 17 and a fine pose.
        private static void UpdateCharacterUohd(World world, ref StackDataReader p)
        {
            using ClassicWireFrame frame = ClassicWireFrame.Of(p);

            if (!ClassicWire.TryReadMobileMoving(frame.Data, frame.Offset, frame.Length, _framing, out MobileMovingFields f))
            {
                Malformed(ClassicWire.MobileMovingId, frame.Length);

                return;
            }

            Classic(UpdateCharacter, world, frame.Span[..ClassicWire.MobileMovingLength], 1,
                new FinePose(f.SubX, f.SubY, f.Facing, walks: true, incoming: false));
        }

        // 0x78: the fine pose sits between the classic header and the equipment. The codec checks the
        // whole frame (every row and the terminator) before anything changes.
        private static void UpdateObjectUohd(World world, ref StackDataReader p)
        {
            using ClassicWireFrame frame = ClassicWireFrame.Of(p);

            if (!ClassicWire.TryReadMobileIncoming(frame.Data, frame.Offset, frame.Length, _framing, out MobileIncomingFields f, out _))
            {
                Malformed(ClassicWire.MobileIncomingId, frame.Length);

                return;
            }

            const int header = ClassicWire.MobileIncomingEquipmentOffset;
            const int tail = ClassicWire.MobileIncomingExtendedEquipmentOffset - header;

            // The frame is this call's own copy: close the gap in place.
            Span<byte> data = frame.Span;
            data[..header].CopyTo(data[tail..]);

            Classic(UpdateObject, world, data[tail..], 3,
                new FinePose(f.SubX, f.SubY, f.Facing, walks: true, incoming: true));
        }

        // A standalone 0xF3: 31 bytes in High Seas (the classic 26 and a sub-position, model id and
        // facing), 24 before it.
        private static void UpdateItemUohd(World world, ref StackDataReader p)
        {
            using ClassicWireFrame frame = ClassicWireFrame.Of(p);

            if (!ClassicWire.TryReadWorldObject(frame.Data, frame.Offset, frame.Length, _framing, out WorldObjectFields f))
            {
                Malformed(ClassicWire.WorldObjectId, frame.Length);

                return;
            }

            int classic = Math.Min(frame.Length, ClassicWire.WorldObjectHighSeasLength);
            Classic(UpdateItemSA, world, frame.Span[..classic], 1, new FinePose(f.SubX, f.SubY, f.Facing, walks: false, incoming: false));
        }

        /// <summary>Checks a 0xF7's count, exact size and every record id, before any of it changes the world.</summary>
        internal static bool TryValidatePacketList(ref StackDataReader p, ClassicFraming framing, out int count)
        {
            count = 0;

            if (p.Remaining < 2)
            {
                return false;
            }

            int start = p.Position;
            int declared = (p[start] << 8) | p[start + 1];
            int entryLength = ClassicWire.PacketLength(ClassicWire.WorldObjectId, PacketDirection.ServerToClient, framing.WithBundled(true));
            int remaining = p.Remaining - 2;

            if (entryLength <= 0 || (long)declared * entryLength != remaining)
            {
                return false;
            }

            for (int i = 0; i < declared; i++)
            {
                if (p[start + 2 + i * entryLength] != ClassicWire.WorldObjectId)
                {
                    return false;
                }
            }

            count = declared;

            return true;
        }

        // 0xF7: its 0xF3 records keep their classic size on a UOHD connection too.
        private static void PacketListUohd(World world, ref StackDataReader p)
        {
            if (!TryValidatePacketList(ref p, _framing, out int count))
            {
                Malformed(ClassicWire.BundleId, (int)p.Length);

                return;
            }

            if (world.Player == null)
            {
                return;
            }

            int length = ClassicWire.PacketLength(ClassicWire.WorldObjectId, PacketDirection.ServerToClient, _framing.WithBundled(true));
            int record = p.Position + 2;

            for (int i = 0; i < count; i++, record += length)
            {
                p.Seek(record + 1);
                UpdateItemSA(world, ref p);
            }
        }

        // 0xF6 for a ship its snapshots track: only the integer origin moves here, and the crew's
        // pending walks are rebased with it. Any other boat is ClassicUO's.
        private static void BoatMovingUohd(World world, ref StackDataReader p)
        {
            int start = p.Position;
            uint serial = p.ReadUInt32BE();

            if (!world.InGame || !world.Ships.Tracks(serial) || world.Items.Get(serial) is not { } hull)
            {
                p.Seek(start);
                BoatMoving(world, ref p);

                return;
            }

            p.Skip(3); // speed, heading and facing: the snapshots carry them
            ushort x = p.ReadUInt16BE();
            ushort y = p.ReadUInt16BE();
            sbyte z = (sbyte)p.ReadUInt16BE();
            int dx = x - hull.X, dy = y - hull.Y;

            world.BoatMovingManager.ClearSteps(serial);
            hull.SetInWorldTile(x, y, z);

            if (world.HouseManager.TryGetHouse(serial, out House house))
            {
                house.Generate(true, true, true);
            }

            int count = p.ReadUInt16BE();

            for (int i = 0; i < count; i++)
            {
                uint member = p.ReadUInt32BE();
                ushort mx = p.ReadUInt16BE();
                ushort my = p.ReadUInt16BE();
                sbyte mz = (sbyte)p.ReadUInt16BE();

                if (member == world.Player)
                {
                    world.RangeSize.X = mx;
                    world.RangeSize.Y = my;
                }

                if (world.Get(member) is { } entity)
                {
                    world.Ships.Carry(entity, dx, dy, mx, my, mz);
                }
            }
        }

        // The extended commands only a UOHD shard sends; the rest are ClassicUO's.
        private static void ExtendedCommandUohd(World world, ref StackDataReader p)
        {
            int start = p.Position;

            switch (p.ReadUInt16BE())
            {
                case Uohd.BedPose.BedWire.Subcommand:
                    if (WorldView.Available) ReadBedPose(world, ref p);
                    break;

                case Uohd.Celestial.WorldClockWire.Subcommand:
                    if (p.Remaining == Uohd.Celestial.WorldClockWire.PayloadLength &&
                        Uohd.Celestial.WorldClockWire.TryDecode(p.ReadUInt8(), p.ReadUInt8(), p.ReadInt32BE(), out var clock))
                        world.CelestialClock = clock;
                    break;

                case Uohd.Enclosures.EnclosureWire.Subcommand:
                    if (WorldView.Available && world.InGame && ProfileManager.CurrentProfile.RoomAwareRoofPeeling)
                        world.Enclosures.Receive(p.ReadArray(p.Remaining));
                    break;

                case Uohd.Dances.DanceWire.Subcommand:
                    if (WorldView.Available) Mobile.ReadDance(world, ref p);
                    break;

                case Uohd.Physics.JumpWire.Subcommand:
                    ReadJump(world, ref p);
                    break;

                case Uohd.Ships.ShipSnapshot.Command:
                    if (p.Remaining <= Uohd.Ships.ShipClientMath.MaxSnapshotPayloadBytes)
                        world.Ships.Receive(Uohd.Ships.ShipClientMath.TryDecodeSnapshot(p.ReadArray(p.Remaining)));
                    break;

                default:
                    p.Seek(start);
                    ExtendedCommand(world, ref p);
                    break;
            }
        }

        private static void ReadBedPose(World world, ref StackDataReader p)
        {
            if (p.Remaining < 6 || p.ReadUInt8() != Uohd.BedPose.BedWire.Version) return;
            byte op = p.ReadUInt8();
            if (!world.Mobiles.TryGetValue(p.ReadUInt32BE(), out Mobile mobile)) return;
            if (op == Uohd.BedPose.BedWire.Clear && p.Remaining == 0)
            {
                mobile.ClearBedPose();
                return;
            }
            if (op != Uohd.BedPose.BedWire.Set || p.Remaining != 13 || world.Map == null) return;
            uint itemSerial = p.ReadUInt32BE();
            ushort bedGraphic = p.ReadUInt16BE();
            ushort bedX = p.ReadUInt16BE(), bedY = p.ReadUInt16BE();
            sbyte bedZ = p.ReadInt8(), bedSubX = p.ReadInt8(), bedSubY = p.ReadInt8();
            mobile.SetBedPoseDescriptor(itemSerial, bedGraphic, bedX, bedY, bedZ, bedSubX, bedSubY);
        }

        private static void ReadJump(World world, ref StackDataReader p)
        {
            int payloadLength = p.Remaining;
            if (payloadLength < 5) return;
            byte version = p.ReadUInt8();
            if (!world.Mobiles.TryGetValue(p.ReadUInt32BE(), out Mobile jumper)) return;
            if (version != Uohd.Physics.JumpWire.Version)
            {
                jumper.RejectPendingJump($"Jump protocol mismatch. Client version {Uohd.Physics.JumpWire.Version}, server version {version}.");
                return;
            }
            if (payloadLength != Uohd.Physics.JumpWire.PayloadLength)
            {
                jumper.RejectPendingJump("The server sent a jump packet with an unexpected length.");
                return;
            }

            byte facing = p.ReadUInt8(), ticks = p.ReadUInt8();
            ushort travelMs = p.ReadUInt16BE();
            byte flags = p.ReadUInt8();
            var start = new Uohd.Physics.JumpPoint((int)p.ReadUInt32BE(), (int)p.ReadUInt32BE(), p.ReadInt8());
            var end = new Uohd.Physics.JumpPoint((int)p.ReadUInt32BE(), (int)p.ReadUInt32BE(), p.ReadInt8());
            jumper.StartJump(new Uohd.Physics.CharacterJump(start, end, facing, ticks, travelMs,
                (flags & Uohd.Physics.JumpWire.MountedFlag) != 0, (flags & Uohd.Physics.JumpWire.RunningFlag) != 0));
        }

        // A UOHD shard can send the standard tiller gump without the ship handshake; its group names the tiller.
        private static Gump TryOpenStandardHelm(World world, uint sender, uint gumpID, List<string> layout, string[] lines)
        {
            if (!WorldView.Available || gumpID != Uohd.Ships.ShipSnapshot.StandardHelmGump || sender == 0 || lines.Length < 2)
            {
                return null;
            }

            UIManager.GetGump<ShipHelmGump>()?.Dispose();
            uint tiller = 0;

            foreach (string command in layout)
            {
                List<string> parts = _cmdparser.GetTokens(command, false);
                if (parts.Count == 2 && parts[0] == "group" && uint.TryParse(parts[1], out tiller)) break;
            }

            var helm = new ShipHelmGump(world, tiller, sender, lines[1], lines[0]);
            if (UIManager.GetGumpCachePosition(gumpID, out Point position)) helm.Location = position;
            UIManager.Add(helm);

            return helm;
        }
    }
}
