// SPDX-License-Identifier: BSD-2-Clause
// The UOHD movement framing GUO reads and writes through the shared codec (Uohd.Movement.ClassicWire,
// copied from UltimateProtocol): PacketsTable's lengths on stock and UOHD connections, the
// 24/26/31-byte 0xF3, the walk request, and the pooled frame the UOHD packet handlers read.
using GUO.IO;
using GUO.Network;
using GUO.Utility;
using Uohd.Movement;
using Uohd.Ships;

internal static class ClassicWireTests
{
    private static int _checks;

    private static void Check(bool condition, string message)
    {
        _checks++;
        if (!condition) throw new Exception("FAIL: " + message);
    }

    public static int Run()
    {
        _checks = 0;
        PacketTableLengths();
        WorldObjectFrames();
        WalkRequests();
        LegacyEquipment();
        PooledFrames();
        ShipProtocolAndTrack();
        return _checks;
    }

    // Stock connections keep the version's table; the UOHD offer switches the movement frames live.
    private static void PacketTableLengths()
    {
        foreach (ClientVersion version in new[] { ClientVersion.CV_500A, ClientVersion.CV_6017, ClientVersion.CV_7000,
                     ClientVersion.CV_7090, ClientVersion.CV_70331 })
        {
            var table = new PacketsTable(version);
            ClassicFraming stock = table.Framing;
            Check(!stock.Extended, $"{version}: a new connection is stock");
            Check(stock.ContainerGrid == version >= ClientVersion.CV_6017, $"{version}: container grid");
            Check(stock.HighSeas == version >= ClientVersion.CV_7090, $"{version}: High Seas");
            Check(stock.NewEquipment == version >= ClientVersion.CV_70331, $"{version}: equipment layout");
            Check(table.GetPacketLength(0xF3) == ClassicWire.PacketLength(0xF3, PacketDirection.ServerToClient, stock),
                $"{version}: stock 0xF3 is the codec's");

            table.UsesUohdProtocol = true;
            ClassicFraming uohd = table.Framing;
            Check(uohd.Extended, $"{version}: the offer switches the framing");
            foreach (byte id in new byte[] { 0x02, 0x08 })
                Check(table.GetPacketLength(id) == ClassicWire.PacketLength(id, PacketDirection.ClientToServer, uohd),
                    $"{version}: UOHD 0x{id:X2} is the codec's");
            foreach (byte id in new byte[] { 0x20, 0x21, 0x22, 0x77, 0xF3 })
                Check(table.GetPacketLength(id) == ClassicWire.PacketLength(id, PacketDirection.ServerToClient, uohd),
                    $"{version}: UOHD 0x{id:X2} is the codec's");
            Check(table.GetPacketLength(0x78) == -1, $"{version}: 0x78 stays variable");
            Check(table.GetPacketLength(0xFE) == 35, $"{version}: 0xFE keeps its UOHD length");
        }

        var preHighSeas = new PacketsTable(ClientVersion.CV_7000) { UsesUohdProtocol = true };
        Check(preHighSeas.GetPacketLength(0xF3) == 24, "a UOHD shard before High Seas sends the 24-byte 0xF3");
        var highSeas = new PacketsTable(ClientVersion.CV_7090) { UsesUohdProtocol = true };
        Check(highSeas.GetPacketLength(0xF3) == 31, "a High Seas UOHD shard sends the 31-byte 0xF3");
    }

    private static byte[] WorldObject(in ClassicFraming framing, out int written)
    {
        byte[] frame = new byte[ClassicWire.WorldObjectExtendedLength];
        var value = new WorldObjectFields(0, 0x40000001, 0x0E75, 0, 1, 1, 1234, 567, -5, 0, 0x0481, 0x20, 0xBEEF,
            -7, 9, 0x1234, 5);
        Check(ClassicWire.TryWriteWorldObject(frame, 0, frame.Length, framing, value, out written), "0xF3 written");
        return frame;
    }

    // The old reader always read the High Seas word, two bytes past a 24-byte frame.
    private static void WorldObjectFrames()
    {
        ClassicFraming pre = new PacketsTable(ClientVersion.CV_7000).Framing;
        byte[] frame = WorldObject(pre, out int written);
        Check(written == 24, "pre-High Seas 0xF3 is 24 bytes");
        Check(ClassicWire.TryReadWorldObject(frame, 0, written, pre, out WorldObjectFields f), "24-byte 0xF3 read");
        Check(f.Serial == 0x40000001 && f.X == 1234 && f.Y == 567 && f.Z == -5 && f.Hue == 0x0481 && f.HighSeasWord == 0,
            "24-byte 0xF3 fields");
        Check(f.SubX == FineGrid.Center && f.SubY == FineGrid.Center, "no sub-position without the UOHD tail");
        var hsTable = new PacketsTable(ClientVersion.CV_7090);
        Check(!ClassicWire.TryReadWorldObject(frame, 0, written, hsTable.Framing, out _), "a High Seas read refuses 24 bytes");

        hsTable.UsesUohdProtocol = true;
        ClassicFraming uohd = hsTable.Framing;
        frame = WorldObject(uohd, out written);
        Check(written == 31, "UOHD High Seas 0xF3 is 31 bytes");
        Check(ClassicWire.TryReadWorldObject(frame, 0, written, uohd, out f) && f.SubX == -7 && f.SubY == 9 &&
            f.ModelId == 0x1234 && f.Facing == 5, "31-byte 0xF3 tail");

        ClassicFraming bundled = uohd.WithBundled(true);
        frame = WorldObject(bundled, out written);
        Check(written == 26 && ClassicWire.PacketLength(0xF3, PacketDirection.ServerToClient, bundled) == 26,
            "a bundled 0xF3 keeps the 26-byte form");
        Check(ClassicWire.TryReadWorldObject(frame, 0, written, bundled, out f) && f.HighSeasWord == 0xBEEF &&
            f.SubX == FineGrid.Center, "bundled 0xF3 fields");
    }

    private static void WalkRequests()
    {
        var table = new PacketsTable(ClientVersion.CV_7090);
        var fields = new MoveRequestFields(0x82, 7, 0x01020304, 11, 4);
        byte[] data = new byte[16];

        Check(ClassicWire.TryWriteMoveRequest(data, 0, data.Length, table.Framing, fields, out int written) && written == 7,
            "a stock walk request is 7 bytes, the UOHD fields dropped");
        Check(data.AsSpan(0, 7).SequenceEqual(new byte[] { 0x02, 0x82, 7, 1, 2, 3, 4 }), "stock walk request bytes");

        table.UsesUohdProtocol = true;
        Check(ClassicWire.TryWriteMoveRequest(data, 0, data.Length, table.Framing, fields, out written) && written == 9,
            "a UOHD walk request is 9 bytes");
        Check(data.AsSpan(0, 9).SequenceEqual(new byte[] { 0x02, 0x82, 7, 1, 2, 3, 4, 11, 4 }),
            "UOHD walk request: GUO's 11-unit step in the 8-way heading");
        Check(ClassicWire.TryReadMoveRequest(data, 0, written, table.Framing, out MoveRequestFields back) &&
            back.Distance == 11 && back.Facing == 4, "walk request round trip");
    }

    // Before 7.0.33.1 a hue is flagged by the graphic's top bit, so such graphics can't be written.
    private static void LegacyEquipment()
    {
        ClassicFraming legacy = new PacketsTable(ClientVersion.CV_7000).Framing;
        byte[] data = new byte[16];
        Check(!ClassicWire.TryWriteEquipment(data, 0, data.Length, legacy, new EquipmentFields(0x40000002, 0x8001, 1, 0), out _),
            "legacy equipment refuses graphics >= 0x8000");
        Check(ClassicWire.TryWriteEquipment(data, 0, data.Length, legacy, new EquipmentFields(0x40000002, 0x1F03, 5, 0x21), out int written)
            && written == 9, "legacy equipment with a hue is 9 bytes");
        Check(ClassicWire.TryReadEquipment(data, 0, written, legacy, out EquipmentFields row, out int consumed) &&
            consumed == 9 && row.Graphic == 0x1F03 && row.Hue == 0x21, "legacy equipment round trip");
    }

    // The parser reuses one buffer for every packet, so a handler's frame must be its own copy.
    private static void PooledFrames()
    {
        byte[] buffer = new byte[64];
        for (int i = 0; i < buffer.Length; i++) buffer[i] = (byte)i;
        var reader = new StackDataReader(buffer.AsSpan(10, 20));
        Check(reader.Length == 20 && reader[0] == 10, "a reader over a slice of the parser's buffer");
        Check(FrameIsItsOwnCopy(reader, buffer), "editing a frame leaves the parser's buffer alone");
        Check(OutOfRangeIsEmpty(reader), "a frame past the packet is empty");
        Check(WholePacketFrame(new byte[] { 100, 101, 102, 103 }), "a whole packet as one frame");
    }

    private static bool FrameIsItsOwnCopy(StackDataReader reader, byte[] buffer)
    {
        using ClassicWireFrame frame = ClassicWireFrame.Of(reader, 2, 5);
        bool copied = !ReferenceEquals(frame.Data, buffer) && frame.Length == 5 &&
            frame.Span.SequenceEqual(buffer.AsSpan(12, 5));
        frame.Span.Clear();
        return copied && buffer[12] == 12 && buffer[16] == 16;
    }

    private static bool OutOfRangeIsEmpty(StackDataReader reader)
    {
        using ClassicWireFrame frame = ClassicWireFrame.Of(reader, 16, 5);
        return frame.Data == null;
    }

    private static bool WholePacketFrame(byte[] source)
    {
        using ClassicWireFrame frame = ClassicWireFrame.Of(new StackDataReader(source));
        return frame.Offset == 0 && frame.Length == 4 && frame.Span.SequenceEqual(source);
    }

    private static void ShipProtocolAndTrack()
    {
        var snap = new ShipSnapshot
        {
            Boat = 0x40000001, Tiller = 0x40000002, Pilot = 7, X = 100, Y = 200,
            Heading = 3590, OffsetX = 11264, OffsetY = -11264, Facing = 0, Flags = ShipFlags.Active | ShipFlags.Moving
        };
        snap.Members.Add(7);
        byte[] packet = snap.Encode();
        Check(packet[0] == 0xBF && packet[4] == ShipSnapshot.Command, "0xBF/0x0087 header");
        var decoded = ShipClientMath.TryDecodeSnapshot(packet[5..]);
        Check(decoded != null && decoded.Boat == snap.Boat && decoded.Heading == 3590 && decoded.Members.Count == 1,
            "ShipSnapshot round-trip via ShipClientMath");
        Check(ShipClientMath.TryDecodeSnapshot(new byte[ShipClientMath.MaxSnapshotPayloadBytes + 1]) == null,
            "oversized ShipSnapshot rejected");

        var track = new ShipClientTrack();
        track.Accept(decoded, 1000);
        track.Evaluate(100, 200, 0, 1000, 22, 22);
        var next = new ShipSnapshot
        {
            Boat = 0x40000001, Tiller = 0x40000002, Pilot = 7, X = 100, Y = 200,
            Heading = 35, OffsetX = 22528, OffsetY = -22528, Facing = 0, Flags = ShipFlags.Active | ShipFlags.Moving
        };
        track.Accept(next, 1000);
        var sample = track.Evaluate(100, 200, 0, 1060, 22, 22);
        Check(sample.SteeringStep > 0 && sample.SteeringStep < ShipClientTrack.FullLock,
            "ShipClientTrack eases steering across north");
        Check(!track.IsExpired(1000 + ShipClientTrack.ExpireMs) && track.IsExpired(1000 + ShipClientTrack.ExpireMs + 1),
            "ShipClientTrack expiry threshold");
        Check(ShipClientMath.IsHelmGraphic(0x3E4E) && !ShipClientMath.IsHelmGraphic(0x3EBC),
            "helm graphic classification");
    }
}
