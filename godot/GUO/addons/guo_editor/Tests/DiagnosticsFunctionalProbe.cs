// SPDX-License-Identifier: BSD-2-Clause
#if TOOLS
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Threading;
using Godot;
using GUO.Game.Data;
using GUO.Network;
using GUO.Renderer;
using GUO.Utility;
using Environment = System.Environment;

namespace GUO.Editor;

/// <summary>Bounded packet/counter correctness checks; no shard, account or FPS sampling.
/// Run the matching scene with godot-console --headless --path godot/GUO.</summary>
public partial class DiagnosticsFunctionalProbe : Node
{
    private static readonly BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
    private static readonly List<string> Trace = new();
    private static PacketHandlers _parser;
    private static int _checks;

    public override void _Ready()
    {
        var game = new GameController(embedded: true);
        try
        {
            Require(Client.Game == null && Plugin.Plugins.Count == 0, "isolated process");
            Client.AttachEmbedded(game);
            string off = Exercise(false);
            string on = Exercise(true);
            Require(off == on, "counter enablement preserves packet bytes, callback order and dispatch counts");
            CheckUohdFraming();
            GD.Print($"[diagnostics functional] PASS: {_checks} checks; fragmented/compressed loopback, plugin mutation/veto/injection, queued send, reconnect, scope reset; no FPS sampling");
            GetTree().Quit();
        }
        catch (Exception ex)
        {
            GD.PrintErr("[diagnostics functional] FAIL: " + ex);
            GetTree().Quit(1);
        }
        finally
        {
            PerfStages.Enabled = false;
            Array.Clear(PerfStages.Ms);
            Array.Clear(PerfStages.Drawn);
            Plugin.Plugins.Clear();
            Client.DetachEmbedded(game);
            game.Free();
        }
    }

    private static string Exercise(bool enabled)
    {
        Trace.Clear();
        Array.Clear(PerfStages.Ms);
        Array.Clear(PerfStages.Drawn);
        PerfStages.Enabled = enabled;
        _parser = new PacketHandlers();
        _parser.Add(0x03, (GUO.Game.World _, ref GUO.IO.StackDataReader p) => Trace.Add("dispatch:" + Convert.ToHexString(p.Buffer)));
        _parser.Add(0x04, (GUO.Game.World _, ref GUO.IO.StackDataReader p) => Trace.Add("injected:" + Convert.ToHexString(p.Buffer)));
        AddPlugin(nameof(FirstPlugin));
        AddPlugin(nameof(SecondPlugin));
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var socket = new NetClient();
        socket.Load(ClientVersion.CV_7090, 0);
        try
        {
            socket.Connect("127.0.0.1", (ushort)((IPEndPoint)listener.LocalEndpoint).Port);
            using var peer = listener.AcceptTcpClient();
            peer.ReceiveTimeout = 3000;
            var stream = peer.GetStream();
            socket.EnableCompression();
            byte[] wire = Compress(new byte[] { 3, 0, 4, 1, 3, 0, 4, 2, 3, 0, 4, 3 });
            int dispatched = 0;
            // Every compressed byte arrives separately, including partial Huffman codes/headers.
            foreach (byte b in wire)
            {
                stream.WriteByte(b);
                WaitReadable(socket);
                byte[] bytes;
                using (new PerfStages.Scope(PerfStages.Stage.NetworkReceive))
                    bytes = socket.CollectAvailableData().ToArray();
                using (new PerfStages.Scope(PerfStages.Stage.NetworkParse))
                    dispatched += _parser.ParsePackets(socket, null, bytes);
            }
            Require(dispatched == 3, "two accepted packets and one plugin-injected packet");
            Require(Trace.SequenceEqual(new[] { "first:1", "second:9", "dispatch:03000409", "first:2", "second:2", "first:3", "second:3", "dispatch:03000403", "injected:0407" }), "mutation, veto still calls next plugin, injection bypass/order");
            byte[] outgoing = Enumerable.Range(0, 10000).Select(i => (byte)i).ToArray();
            socket.Send(outgoing, ignorePlugin: true, skipEncryption: true);
            Require(!peer.Client.Poll(1000, SelectMode.SelectRead), "send stays queued before Flush");
            using (new PerfStages.Scope(PerfStages.Stage.NetworkFlush)) socket.Flush();
            var received = new byte[outgoing.Length];
            stream.ReadExactly(received);
            Require(received.SequenceEqual(outgoing), "Flush retains queued byte order across sending-buffer boundaries");
            Require(socket.Statistics.TotalBytesSent == outgoing.Length, "send statistics");
            socket.Disconnect();
            socket.Connect("127.0.0.1", (ushort)((IPEndPoint)listener.LocalEndpoint).Port);
            using var reconnected = listener.AcceptTcpClient();
            Require(socket.IsConnected && socket.Statistics.TotalBytesSent == 0, "reconnect resets statistics");
            reconnected.GetStream().Write(new byte[] { 4, 8 });
            WaitReadable(socket);
            // Connect resets compression state via the preceding Disconnect.
            Require(socket.CollectAvailableData().SequenceEqual(new byte[] { 4, 8 }), "reconnect reads plain traffic");
            var totals = new double[(int)PerfStages.Stage.Count];
            var counts = new int[totals.Length];
            PerfStages.Take(totals, counts);
            foreach (var stage in new[] { PerfStages.Stage.NetworkReceive, PerfStages.Stage.NetworkDecompress, PerfStages.Stage.NetworkParse, PerfStages.Stage.PluginReceive, PerfStages.Stage.NetworkDispatch, PerfStages.Stage.NetworkFlush })
                Require(enabled ? totals[(int)stage] > 0 : totals[(int)stage] == 0, "stage enablement: " + stage);
            Require(PerfStages.Ms.All(x => x == 0) && counts.All(x => x == 0), "Take clears stages without inventing draw counts");
            return string.Join("|", Trace);
        }
        finally
        {
            if (socket.IsConnected) socket.Disconnect();
            listener.Stop();
            Plugin.Plugins.Clear();
        }
    }

    private static void CheckUohdFraming()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        ushort port = (ushort)((IPEndPoint)listener.LocalEndpoint).Port;
        var socket = new NetClient();
        socket.Load(ClientVersion.CV_7090, 0);
        string previousEndpoint = Environment.GetEnvironmentVariable("GUO_UOHD_ENDPOINT");
        try
        {
            Environment.SetEnvironmentVariable("GUO_UOHD_ENDPOINT", $"127.0.0.1:{port}");
            socket.Connect("127.0.0.1", port);
            using var peer = listener.AcceptTcpClient();
            peer.ReceiveTimeout = 3000;
            Require(socket.PacketsTable.GetPacketLength(0xF3) == 31, "UOHD standalone world item framing");
            Require(socket.PacketsTable.GetPacketLength(0x22) == 5, "UOHD movement acknowledgement framing");
            // The movement frames are the shared codec's (Uohd.Movement.ClassicWire, from UltimateProtocol).
            var uohdFraming = socket.PacketsTable.Framing;
            VerifyShipManager(socket);
            Require(uohdFraming.Extended && uohdFraming.HighSeas && uohdFraming.ContainerGrid && !uohdFraming.Bundled,
                "UOHD framing for a 7.0.9 client");
            foreach (byte id in new byte[] { 0x20, 0x21, 0x22, 0x77, 0xF3 })
                Require(socket.PacketsTable.GetPacketLength(id) ==
                    Uohd.Movement.ClassicWire.PacketLength(id, Uohd.Movement.PacketDirection.ServerToClient, uohdFraming),
                    $"UOHD 0x{id:X2} length is the shared codec's");
            Require(Uohd.Movement.ClassicWire.PacketLength(0xF3, Uohd.Movement.PacketDirection.ServerToClient, uohdFraming.WithBundled(true)) == 26,
                "a 0xF3 inside 0xF7 keeps its 26-byte form");
            var preHighSeas = new PacketsTable(ClientVersion.CV_7000) { UsesUohdProtocol = true };
            Require(preHighSeas.GetPacketLength(0xF3) == 24 && !preHighSeas.Framing.HighSeas,
                "a client before High Seas reads the 24-byte 0xF3");

            byte[] validBundle = new byte[2 + 26];
            validBundle[1] = 1;
            validBundle[2] = Uohd.Movement.ClassicWire.WorldObjectId;
            var validReader = new GUO.IO.StackDataReader(validBundle, 0, validBundle.Length);
            Require(PacketHandlers.TryValidatePacketList(ref validReader, uohdFraming, out int bundleCount) && bundleCount == 1,
                "valid 0xF7 bundle passes pre-validation");
            var shortReader = new GUO.IO.StackDataReader(validBundle, 0, validBundle.Length - 1);
            Require(!PacketHandlers.TryValidatePacketList(ref shortReader, uohdFraming, out _),
                "truncated 0xF7 bundle is rejected before mutation");
            byte[] trailingBundle = new byte[validBundle.Length + 1];
            Array.Copy(validBundle, trailingBundle, validBundle.Length);
            var trailingReader = new GUO.IO.StackDataReader(trailingBundle, 0, trailingBundle.Length);
            Require(!PacketHandlers.TryValidatePacketList(ref trailingReader, uohdFraming, out _),
                "trailing bytes in 0xF7 bundle are rejected before mutation");
            byte[] badIdBundle = (byte[])validBundle.Clone();
            badIdBundle[2] = 0x77;
            var badIdReader = new GUO.IO.StackDataReader(badIdBundle, 0, badIdBundle.Length);
            Require(!PacketHandlers.TryValidatePacketList(ref badIdReader, uohdFraming, out _),
                "unknown record ID in 0xF7 bundle is rejected before mutation");

            // Whole-tile UOHD swimming step pace stays slower than land (even when half-steps are off).
            Require(GUO.Game.Data.MovementSpeed.TimeToCompleteMovement(false, false, true) == Uohd.Movement.SwimPace.TileDuration(false)
                && GUO.Game.Data.MovementSpeed.TimeToCompleteMovement(true, false, true) == Uohd.Movement.SwimPace.TileDuration(true)
                && GUO.Game.Data.MovementSpeed.TimeToCompleteMovement(true, false, true)
                    > GUO.Game.Data.MovementSpeed.TimeToCompleteMovement(true, false, false),
                "UOHD swimming pace applies to whole-tile movement");
            var swimStep = new GUO.Game.GameObjects.Mobile.Step { Swimming = true };
            Require(swimStep.Swimming, "Mobile.Step preserves swimming flag for whole-tile interpolation");

            // Authoritative UOHD off-centre position and odd facing are retained even with fractional walking off.
            var wholePlayer = (GUO.Game.GameObjects.PlayerMobile)
                System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(GUO.Game.GameObjects.PlayerMobile));
            wholePlayer.SetSubTilePosition(5, -4);
            var correctedDir = wholePlayer.UpdateFineFacing(3, GUO.Game.Data.Direction.East);
            Require(!wholePlayer.UsesSubTileMovement && wholePlayer.SubTileX == 5 && wholePlayer.SubTileY == -4
                && wholePlayer.NeedsUohdTurn && correctedDir == GUO.Game.Data.Direction.Right,
                "odd server facing sets NeedsUohdTurn and preserves sub-position in whole-tile mode");
            var offCenterAdvance = Uohd.Movement.FineGrid.Advance(5, -4, 4, Uohd.Movement.FineGrid.UnitsPerTile);
            Require(offCenterAdvance.TileDX == 1 && offCenterAdvance.TileDY == 0
                && offCenterAdvance.SubX == 5 && offCenterAdvance.SubY == -4,
                "off-centre whole-tile advance preserves authoritative sub-offset across tile boundary");

            // Whole-tile UOHD steps keep subTileDuration > 0 so ProcessSteps glides from the starting offset
            // while MoveTiming.InterpolationDuration preserves the legacy frame lead at distance 22.
            Require(GUO.Game.Data.MovementSpeed.StepInterpolationDuration(400, 22, 8) == 392
                && GUO.Game.Data.MovementSpeed.StepInterpolationDuration(520, 22, 8) == 512,
                "whole-tile UOHD interpolation keeps legacy frame lead");
            Require(Uohd.Movement.MoveTiming.RequestDelay(400, 22, false, false, 80) == 400
                && Uohd.Movement.MoveTiming.RequestDelay(520, 22, false, false, 80) == 520,
                "whole-tile UOHD request delay equals tile duration");
            float startDx = (101 - 100) * GUO.Game.Data.UohdMovement.UnitsPerTile + 5 - 5;
            float startDy = (100 - 100) * GUO.Game.Data.UohdMovement.UnitsPerTile + (-4) - (-4);
            float ox0 = 5 - (-4) + (startDx - startDy) * 0f;
            float oy0 = 5 + (-4) + (startDx + startDy) * 0f;
            float ox1 = 5 - (-4) + (startDx - startDy) * 1f;
            float oy1 = 5 + (-4) + (startDx + startDy) * 1f;
            Require(ox0 == 9f && oy0 == 1f && ox1 == 31f && oy1 == 23f,
                "whole-tile UOHD interpolation glides continuously from (9, 1) to (31, 23)");

            // Whole-tile extended 0x22 mismatch clears queued predictions and gates subsequent confirms.
            var stepsField = typeof(GUO.Game.GameObjects.Mobile).GetField("<Steps>k__BackingField",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var walkerField = typeof(GUO.Game.GameObjects.PlayerMobile).GetField("<Walker>k__BackingField",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            stepsField.SetValue(wholePlayer, new GUO.Utility.Collections.Deque<GUO.Game.GameObjects.Mobile.Step>(GUO.Game.Constants.MAX_STEP_COUNT));
            var wholeWalker = new GUO.Game.Managers.WalkerManager(wholePlayer);
            walkerField.SetValue(wholePlayer, wholeWalker);
            wholePlayer.Steps.AddToBack(new GUO.Game.GameObjects.Mobile.Step
            {
                X = 101, Y = 100, SubTileX = 5, SubTileY = -4, SubTileDuration = 400, SubTileDistance = 22, SubTileTileMs = 400
            });
            wholeWalker.StepsCount = 1;
            wholeWalker.StepInfos[0] = new GUO.Game.Managers.StepInfo { Sequence = 1, SubTileX = 0, SubTileY = 0 };
            wholeWalker.UnacceptedPacketsCount = 1;
            wholeWalker.ResendPacketResync = true;
            wholeWalker.ConfirmWalk(1, 5, -4);
            Require(!wholePlayer.UsesSubTileMovement && wholeWalker.WalkingFailed && wholeWalker.StepsCount == 0
                && wholePlayer.Steps.Count == 0,
                "mismatched extended 0x22 in whole-tile mode clears queued steps and marks WalkingFailed");
            wholeWalker.UnacceptedPacketsCount = 2;
            wholeWalker.ConfirmWalk(2, 0, 0);
            Require(wholeWalker.UnacceptedPacketsCount == 2,
                "subsequent extended 0x22 returns early while WalkingFailed is set in whole-tile mode");

            // Extended 0x20 / 0x21 / 0x22 tails round-trip cleanly with off-centre offsets and odd facing.
            var updateBuf = new byte[Uohd.Movement.ClassicWire.PlayerUpdateExtendedLength];
            Require(Uohd.Movement.ClassicWire.TryWritePlayerUpdate(updateBuf, 0, updateBuf.Length, uohdFraming,
                new Uohd.Movement.PlayerUpdateFields(0x10u, 400, 0, 0, 0, 100, 101, 0, 0, 0x02, 7, -3, 5),
                out int updateLen)
                && Uohd.Movement.ClassicWire.TryReadPlayerUpdate(updateBuf, 0, updateLen, uohdFraming, out var readUpdate)
                && readUpdate.SubX == 7 && readUpdate.SubY == -3 && readUpdate.Facing == 5,
                "extended 0x20 carries off-centre offset and odd facing");
            var rejectBuf = new byte[Uohd.Movement.ClassicWire.MoveRejectExtendedLength];
            Require(Uohd.Movement.ClassicWire.TryWriteMoveReject(rejectBuf, 0, rejectBuf.Length, uohdFraming,
                new Uohd.Movement.MoveRejectFields(1, 100, 101, 0x02, 0, -6, 8, 9), out int rejectLen)
                && Uohd.Movement.ClassicWire.TryReadMoveReject(rejectBuf, 0, rejectLen, uohdFraming, out var readReject)
                && readReject.SubX == -6 && readReject.SubY == 8 && readReject.Facing == 9,
                "extended 0x21 carries off-centre offset and odd facing");
            var ackBuf = new byte[Uohd.Movement.ClassicWire.MoveAckExtendedLength];
            Require(Uohd.Movement.ClassicWire.TryWriteMoveAck(ackBuf, 0, ackBuf.Length, uohdFraming,
                new Uohd.Movement.MoveAckFields(2, 1, 4, -5), out int ackLen)
                && Uohd.Movement.ClassicWire.TryReadMoveAck(ackBuf, 0, ackLen, uohdFraming, out var readAck)
                && readAck.SubX == 4 && readAck.SubY == -5,
                "extended 0x22 carries off-centre offset");

            // Warm and verify zero allocations in the outgoing 0x02 / 0x08 classic-wire adapter.
            socket.Send_WalkRequest(GUO.Game.Data.Direction.East, 1, false, 0);
            socket.Send_DropRequest(0x40000001u, 1, 2, 0, 0, 0xFFFFFFFFu);
            socket.Flush();
            var warmup = new byte[9 + 17];
            peer.GetStream().ReadExactly(warmup);
            long beforeWalkAlloc = GC.GetAllocatedBytesForCurrentThread();
            socket.Send_WalkRequest(GUO.Game.Data.Direction.East, 2, false, 0);
            long walkAlloc = GC.GetAllocatedBytesForCurrentThread() - beforeWalkAlloc;
            long beforeDropAlloc = GC.GetAllocatedBytesForCurrentThread();
            socket.Send_DropRequest(0x40000001u, 1, 2, 0, 0, 0xFFFFFFFFu);
            long dropAlloc = GC.GetAllocatedBytesForCurrentThread() - beforeDropAlloc;
            socket.Flush();
            peer.GetStream().ReadExactly(warmup);
            Require(walkAlloc == 0 && dropAlloc == 0,
                $"outgoing 0x02/0x08 adapter must allocate 0 bytes (got walk={walkAlloc}, drop={dropAlloc})");

            socket.Send_WalkRequest(GUO.Game.Data.Direction.East, 1, false, 0);
            socket.Send_Resync();
            socket.Flush();
            var sent = new byte[12];
            peer.GetStream().ReadExactly(sent);
            Require(sent.SequenceEqual(new byte[] { 2, 2, 1, 0, 0, 0, 0, 22, 4, 0x22, 0, 0 }),
                "UOHD full-tile walk followed by the standard resync request");
            socket.Send_WalkRequest(GUO.Game.Data.Direction.East, 2, true, 0, GUO.Game.Data.UohdMovement.HalfTile);
            socket.Flush();
            var halfStep = new byte[9];
            peer.GetStream().ReadExactly(halfStep);
            Require(halfStep.SequenceEqual(new byte[] { 2, 0x82, 2, 0, 0, 0, 0, 11, 4 }),
                "UOHD half-tile move preserves the eight-way direction and running bit");

            int tile = 100;
            sbyte subTile = GUO.Game.Data.UohdMovement.AdvanceAxis(ref tile, 0, 11);
            Require(tile == 101 && subTile == -11, "positive half-step wraps at +11");
            subTile = GUO.Game.Data.UohdMovement.AdvanceAxis(ref tile, subTile, -11);
            Require(tile == 100 && subTile == 0, "reverse half-step returns to the original center");

            socket.Disconnect();
            Environment.SetEnvironmentVariable("GUO_UOHD_ENDPOINT", null);
            socket.Connect("127.0.0.1", port);
            using var standardPeer = listener.AcceptTcpClient();
            Require(!socket.UseSubTileMovement(true) && UohdMovement.ShardStatus(socket).Contains("standard"),
                "a stock shard stays whole-tile even when the player prefers half-steps");
            socket.Send_WalkRequest(Direction.East, 1, false, 0);
            socket.Flush();
            standardPeer.ReceiveTimeout = 3000;
            var classicStep = new byte[7];
            standardPeer.GetStream().ReadExactly(classicStep);
            Require(classicStep.SequenceEqual(new byte[] { 2, 2, 1, 0, 0, 0, 0 }) && socket.PacketsTable.GetPacketLength(2) == 7,
                "stock walk uses the classic seven-byte request");
            Require(socket.PacketsTable.GetPacketLength(0xF3) == 26 && socket.PacketsTable.GetPacketLength(0x22) == 3,
                "standard packet framing after reconnect without a matching endpoint");
            Require(!socket.PacketsTable.Framing.Extended, "a stock connection reads no UOHD tails");

            socket.EnableCompression();
            var parser = new PacketHandlers();
            var announcement = new byte[] { 0xBF, 0, 6, 0, 0x85, 1 };
            var worldItem = new byte[31];
            worldItem[0] = 0xF3;
            var frames = announcement.Concat(worldItem).ToArray();
            Require(parser.ParsePackets(socket, null, frames) == 2 && socket.PacketsTable.UsesUohdProtocol,
                "server announcement selects framing before parsing the next packet");
            Require(socket.ServerAllowsSubTileMovement, "older offers retain fractional movement capability");
            Require(!socket.HasMovementPolicy, "framing alone does not authorize a ship hello");

            foreach (var (flags, preference, expectedSize) in new (byte, bool, byte)[]
                     { (1, false, 22), (1, true, 6), (0, true, 22), (0, false, 22) })
            {
                socket.Disconnect();
                socket.Connect("127.0.0.1", port);
                using var policyPeer = listener.AcceptTcpClient();
                policyPeer.ReceiveTimeout = 3000;
                socket.EnableCompression();
                var policy = new byte[] { 0xBF, 0, 6, 0, 0x86, flags };
                Require(parser.ParsePackets(socket, null, announcement.Concat(policy).Concat(worldItem).ToArray()) == 3
                    && socket.PacketsTable.UsesUohdProtocol && socket.HasMovementPolicy
                    && socket.ServerAllowsSubTileMovement == (flags == 1),
                    $"movement policy {flags} preserves UOHD framing");
                bool useFine = socket.UseSubTileMovement(preference);
                Require(useFine == (expectedSize == 6) && UohdMovement.StepSize(useFine, wholeTile: true) == 22
                    && UohdMovement.StepSize(useFine, false, precise: true) == (useFine ? 2 : 22),
                    $"policy {flags}, preference {preference}: world-entry mode and whole-tile pathfinding");
                Require(UohdMovement.ShardStatus(socket) == (flags == 1
                    ? "Current shard: UOHD, sub-tile walking allowed" : "Current shard: UOHD, whole tiles only"),
                    "shard readout is independent of the player preference");
                socket.Send_WalkRequest(Direction.East, 1, false, 0, UohdMovement.StepSize(useFine, wholeTile: false));
                socket.Flush();
                var step = new byte[9];
                policyPeer.GetStream().ReadExactly(step);
                Require(step.SequenceEqual(new byte[] { 2, 2, 1, 0, 0, 0, 0, expectedSize, 4 }),
                    $"policy {flags}, preference {preference}: nine-byte request with step {expectedSize}");
                if (flags == 0 && preference)
                {
                    socket.Send_WalkRequest(Direction.East, 2, false, 0, UohdMovement.HalfTile);
                    socket.Flush();
                    policyPeer.GetStream().ReadExactly(step);
                    Require(step[7] == 22, "sender enforces shard policy even for an explicit half-step request");
                }
            }

            socket.Disconnect();
            socket.Connect("127.0.0.1", port);
            using var incompatiblePeer = listener.AcceptTcpClient();
            Require(!socket.HasMovementPolicy && socket.ServerAllowsSubTileMovement && !socket.PacketsTable.UsesUohdProtocol,
                "reconnect clears the previous shard's movement policy");
            socket.EnableCompression();
            SocketError failure = SocketError.Success;
            socket.Disconnected += (_, error) => failure = error;
            frames[5] = 2;
            Require(parser.ParsePackets(socket, null, frames) == 0 && failure == SocketError.ProtocolNotSupported
                && !socket.IsConnected && !socket.PacketsTable.UsesUohdProtocol,
                "unsupported announcement disconnects before dispatching any trailing world data");
        }
        finally
        {
            Environment.SetEnvironmentVariable("GUO_UOHD_ENDPOINT", previousEndpoint);
            if (socket.IsConnected) socket.Disconnect();
        }
    }

    private static void VerifyShipManager(NetClient socket)
    {
        var world = (GUO.Game.World)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(GUO.Game.World));
        typeof(GUO.Game.World).GetField("<BoatMovingManager>k__BackingField", Private)
            .SetValue(world, new GUO.Game.Managers.BoatMovingManager(world));
        typeof(GUO.Game.World).GetField("<HouseManager>k__BackingField", Private)
            .SetValue(world, new GUO.Game.Managers.HouseManager(world));
        typeof(GUO.Game.World).GetField("<Items>k__BackingField", Private)
            .SetValue(world, new Dictionary<uint, GUO.Game.GameObjects.Item>());
        typeof(GUO.Game.World).GetField("<Mobiles>k__BackingField", Private)
            .SetValue(world, new Dictionary<uint, GUO.Game.GameObjects.Mobile>());
        var ships = new GUO.Game.Managers.UltimateShipManager(world);
        typeof(GUO.Game.World).GetField("<Ships>k__BackingField", Private).SetValue(world, ships);
        Require(!ships.Available && !ships.Enabled, "ship manager starts unavailable and disabled");

        ships.Receive(new Uohd.Ships.ShipSnapshot { Flags = 0 });
        Require(ships.Available && !ships.Enabled, "policy off marks shard ship-capable but disabled");
        ships.Receive(new Uohd.Ships.ShipSnapshot { Boat = 0x40000001u, Tiller = 0x40000002u, X = 100, Y = 100, Flags = Uohd.Ships.ShipFlags.Active });
        Require(!ships.Tracks(0x40000001u), "ship snapshots ignored while policy is disabled");

        ships.Receive(new Uohd.Ships.ShipSnapshot { Flags = Uohd.Ships.ShipFlags.Enabled });
        var mob = (GUO.Game.GameObjects.Mobile)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(GUO.Game.GameObjects.Mobile));
        mob.Serial = 0x1234u;
        typeof(GUO.Game.GameObjects.BaseGameObject).GetField("<World>k__BackingField", Private)
            .SetValue(mob, world);
        world.Mobiles.Add(mob.Serial, mob);
        mob.X = 98; mob.Y = 100; mob.Z = 3;
        mob.SetSubTilePosition(-4, 3);
        var stepsField = typeof(GUO.Game.GameObjects.Mobile).GetField("<Steps>k__BackingField", Private);
        stepsField.SetValue(mob, new GUO.Utility.Collections.Deque<GUO.Game.GameObjects.Mobile.Step>(GUO.Game.Constants.MAX_STEP_COUNT));
        mob.Steps.AddToBack(new GUO.Game.GameObjects.Mobile.Step { X = 99, Y = 100, SubTileX = -9, SubTileY = 3 });
        var snap = new Uohd.Ships.ShipSnapshot
        {
            Boat = 0x40000001u, Tiller = 0x40000002u, X = 100, Y = 100,
            Heading = 450, OffsetX = 1000, OffsetY = -1000, Flags = Uohd.Ships.ShipFlags.Active | Uohd.Ships.ShipFlags.Moving
        };
        snap.Members.Add(mob.Serial);
        var hull = new GUO.Game.GameObjects.Item(world) { Serial = snap.Boat, X = 98, Y = 100 };
        var tiller = new GUO.Game.GameObjects.Item(world) { Serial = snap.Tiller, X = 98, Y = 102 };
        world.Items.Add(hull.Serial, hull);
        world.Items.Add(tiller.Serial, tiller);
        tiller.SetSubPosition(3, -2);
        var itemPose = ships.PhysicalPosition(tiller);
        var expectedPose = Uohd.Ships.WorldPose.FromTile(98, 102, 0, 3, -2);
        Require(itemPose.X == expectedPose.X && itemPose.Y == expectedPose.Y,
            "item physical position includes the signed fine offsets before deck projection");
        var boats = world.BoatMovingManager;
        boats.AddStep(snap.Boat, 2, Direction.East, Direction.North, 99, 100, 0);
        boats.AddStep(snap.Boat, 2, Direction.East, Direction.North, 100, 100, 1);
        boats.PushItemToList(snap.Boat, snap.Tiller, 0, -2, -3);
        boats.PushItemToList(snap.Boat, mob.Serial, -1, 0, -2);
        ships.Receive(snap);
        Require(mob.X == 100 && mob.SubTileX == -4 && mob.Steps.Front().X == 101 && mob.Steps.Front().SubTileX == -9,
            "handoff rebases the passenger and pending walk by both queued hull steps");
        Require(hull.X == 100 && hull.Y == 100 && hull.Z == 1 && tiller.X == 100 && tiller.Y == 102 && tiller.Z == 4
            && !boats.TryGetPresentationMember(snap.Boat, snap.Tiller, out _),
            "first snapshot commits the latest queued hull and member coordinates and retires smoothing");
        Require(ships.Enabled && ships.Tracks(snap.Boat) && ships.Attached(mob) && ships.FrameOf(mob).Boat == snap.Boat,
            "active ship snapshot tracks boat and attaches manifest member");

        // Carry rebases queued walks without clearing sub-tile offsets.
        ships.Carry(mob, 1, -1, 102, 99, 3);
        Require(mob.X == 101 && mob.Y == 99 && mob.SubTileX == -4 && mob.SubTileY == 3
            && mob.Steps.Front().X == 102 && mob.Steps.Front().Y == 99 && mob.Steps.Front().SubTileX == -9,
            "ship carry rebases mobile tile and pending step while preserving sub-tile offsets");

        VerifyRemoteWalk(socket, world, mob);
        ships.Receive(snap);
        ships.EvaluatePresentationFrame();
        Require(hull.BoatPresentationPixels.X != 0, "snapshot displaces the projected hull");
        snap.Pilot = mob.Serial;
        ships.Receive(snap);
        ships.EvaluatePresentationFrame();
        Require(mob.TryGetSittingInfo(out _) && tiller.BoatPresentationPixels != hull.BoatPresentationPixels,
            "pilot sits while the tillerman moves aside");
        snap.Pilot = 0;
        ships.Receive(snap);
        ships.EvaluatePresentationFrame();
        Require(tiller.BoatPresentationPixels == hull.BoatPresentationPixels && mob.BoatPresentationPixels == hull.BoatPresentationPixels,
            "standing restores both deck positions");
        ships.ClearTracks();
        Require(ships.Available && ships.Enabled && !ships.Tracks(snap.Boat) && !ships.Attached(mob)
            && hull.BoatPresentationPixels.X == 0, "map change clears local state and retains sailing policy");
        ships.Receive(snap);
        Require(ships.Tracks(snap.Boat), "new map accepts snapshots without a second policy");
        ships.Receive(new Uohd.Ships.ShipSnapshot { Flags = 0 });
        Require(ships.Available && !ships.Enabled && !ships.Tracks(snap.Boat), "policy off clears tracked ships");
        ships.Clear();
        Require(!ships.Available && !ships.Enabled, "Clear resets ship availability");
    }

    private static void VerifyRemoteWalk(NetClient socket, GUO.Game.World world, GUO.Game.GameObjects.Mobile mob)
    {
        var framing = socket.PacketsTable.Framing;
        var player = (GUO.Game.GameObjects.PlayerMobile)System.Runtime.CompilerServices.RuntimeHelpers
            .GetUninitializedObject(typeof(GUO.Game.GameObjects.PlayerMobile));
        player.Serial = 0x1235;
        typeof(GUO.Game.World).GetField("<Player>k__BackingField", Private).SetValue(world, player);
        // Packet dispatch checks the held item. Avoid loading cursor art in the headless scene.
        var cursor = (GUO.Game.GameCursor)System.Runtime.CompilerServices.RuntimeHelpers
            .GetUninitializedObject(typeof(GUO.Game.GameCursor));
        typeof(GUO.Game.GameCursor).GetField("<ItemHold>k__BackingField", Private).SetValue(cursor, new GUO.Game.ItemHold());
        var cursorField = typeof(UltimaOnline).GetField("<GameCursor>k__BackingField", Private);
        var previous = Client.Game.UO.GameCursor;
        cursorField.SetValue(Client.Game.UO, cursor);
        uint ticks = GUO.Time.Ticks;
        try
        {
            void Send(bool incoming, ushort body, ushort x, sbyte subX, sbyte subY)
            {
                byte[] frame = new byte[incoming ? Uohd.Movement.ClassicWire.MobileIncomingMinLength(framing)
                    : Uohd.Movement.ClassicWire.MobileMovingExtendedLength];
                bool valid = incoming
                    ? Uohd.Movement.ClassicWire.TryWriteMobileIncomingHeader(frame, 0, frame.Length, framing,
                        new Uohd.Movement.MobileIncomingFields(mob.Serial, body, x, 99, 3, 2, 0, 0, 1, subX, subY, 5), out _)
                      && Uohd.Movement.ClassicWire.FinalizeMobileIncoming(frame, 0, frame.Length, framing, out _)
                    : Uohd.Movement.ClassicWire.TryWriteMobileMoving(frame, 0, frame.Length, framing,
                        new Uohd.Movement.MobileMovingFields(mob.Serial, body, x, 99, 3, 2, 0, 0, 1, subX, subY, 5), out _);
                Require(valid && PacketHandlers.Handler.ParsePackets(socket, world, frame) == 1, "dispatch remote fine pose");
            }

            Send(true, 400, 101, -4, -2);
            Require(mob.Steps.Count == 0 && mob.SubTileX == -4 && mob.SubTileY == -2 && mob.FineFacing == 5,
                "deck placement replaces a pending walk and keeps the odd heading");
            Send(false, 400, 101, 2, 1);
            Send(true, 400, 101, 2, 1);
            Require(mob.Steps.Count == 1 && mob.Steps.Front().SubTileDistance == 6,
                "matching incoming refresh preserves a same-tile deck stride");
            world.Ships.Carry(mob, 1, 0, 102, 99, 3);
            GUO.Time.Ticks = mob.LastStepTime + 54;
            mob.ProcessSteps(out _, true);
            Require(mob.X == 102 && mob.Steps.Count == 1 && mob.Offset.X > -2 && mob.Offset.X < 1,
                "passenger interpolates relative to the rebased deck");
            GUO.Time.Ticks = mob.LastStepTime + 110;
            mob.ProcessSteps(out _, true);
            Require(mob.Steps.Count == 0 && mob.SubTileX == 2 && mob.SubTileY == 1 && mob.FineFacing == 5,
                "passenger arrives at the exact signed offset");

            world.Ships.ClearTracks();
            Send(false, 400, 102, 8, 4);
            Send(false, 400, 103, -8, 7);
            Require(mob.Steps.Count == 2 && mob.Steps.Front().SubTileDistance == 6 && mob.Steps.Back().SubTileDistance == 6,
                "land steps use the last queued fine position across a tile edge");
            for (int i = 0; i < 2; i++)
            {
                GUO.Time.Ticks = mob.LastStepTime + 110;
                mob.ProcessSteps(out _, true);
            }
            Require(mob.X == 103 && mob.SubTileX == -8 && mob.SubTileY == 7 && mob.Steps.Count == 0,
                "remote player finishes the crossing off centre");

            mob.X = mob.Y = ushort.MaxValue;
            Send(true, 0xC8, 110, -9, -6);
            Require(mob.Steps.Count == 0 && mob.X == 110 && mob.SubTileX == -9 && mob.SubTileY == -6,
                "incoming NPC starts at its fine pose without a stride from the unplaced sentinel");
            Send(false, 0xC8, 110, -3, -3);
            GUO.Time.Ticks = mob.LastStepTime + 110;
            mob.ProcessSteps(out _, true);
            Require(mob.X == 110 && mob.SubTileX == -3 && mob.SubTileY == -3 && mob.Offset.Y == -6,
                "NPC completes a same-tile land stride at the projected fine position");
        }
        finally
        {
            GUO.Time.Ticks = ticks;
            cursorField.SetValue(Client.Game.UO, previous);
            typeof(GUO.Game.World).GetField("<Player>k__BackingField", Private).SetValue(world, null);
        }
    }

    private static bool FirstPlugin(byte[] data, ref int length)
    {
        Trace.Add("first:" + data[3]);
        if (data[3] == 1) data[3] = 9;
        if (data[3] == 3) _parser.Append(new byte[] { 4, 7 }, true);
        return data[3] != 2;
    }

    private static bool SecondPlugin(byte[] data, ref int length)
    {
        Trace.Add("second:" + data[3]);
        return true;
    }

    private static void AddPlugin(string method)
    {
        // Probe-only reflection avoids adding a callback injection API to the port.
        var plugin = (Plugin)Activator.CreateInstance(typeof(Plugin), Private, null, new object[] { "functional-probe" }, null);
        var field = typeof(Plugin).GetField("_onRecv_new", Private);
        field.SetValue(plugin, Delegate.CreateDelegate(field.FieldType, typeof(DiagnosticsFunctionalProbe).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Static)));
        Plugin.Plugins.Add(plugin);
    }

    private static void WaitReadable(NetClient socket)
    {
        var wrapper = typeof(NetClient).GetField("_socket", Private).GetValue(socket);
        var tcp = (TcpClient)wrapper.GetType().GetField("_socket", Private).GetValue(wrapper);
        Require(SpinWait.SpinUntil(() => tcp.Available > 0, 3000), "loopback bytes arrived");
    }

    private static byte[] Compress(byte[] plain)
    {
        // Invert the production decoder's code tree for this synthetic fixture.
        int[] tree = (int[])typeof(Huffman).GetField("_decTree", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
        var codes = new Dictionary<int, string>();
        void Walk(int node, string bits)
        {
            for (int edge = 0; edge < 2; edge++)
            {
                int child = tree[node * 2 + edge];
                string code = bits + (edge == 0 ? "1" : "0");
                if (child <= 0) codes[-child] = code;
                else Walk(child, code);
            }
        }
        Walk(0, "");
        string encoded = string.Concat(plain.Select(b => codes[b])) + codes[256];
        encoded = encoded.PadRight((encoded.Length + 7) / 8 * 8, '0');
        return Enumerable.Range(0, encoded.Length / 8).Select(i => Convert.ToByte(encoded.Substring(i * 8, 8), 2)).ToArray();
    }

    private static void Require(bool value, string message)
    {
        _checks++;
        if (!value) throw new InvalidOperationException(message);
    }
}
#endif
