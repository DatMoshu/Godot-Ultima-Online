using System.Security.Cryptography;
using GUO.MapGen.IR;
using GUO.MapGen.Pipeline;

namespace GUO.MapGen.Output;

/// <summary>
/// The client's three map files (map, staidx, statics). Blocks are 8x8 cells, stored column by column.
/// The first record of the statics file is left blank: the client reads a block whose objects start at
/// offset 0 as an empty block, so without it everything in the first used block would be missing.
/// </summary>
public sealed class MapFiles
{
    private const int LandBlock = 196, Record = 7, IndexRow = 12;

    public required int Width { get; init; }
    public required int Height { get; init; }
    public required ushort[] Land { get; init; }
    public required sbyte[] Z { get; init; }
    public required List<StaticOp> Statics { get; init; }

    public static MapFiles Of(GenIR ir) => new() { Width = ir.Width, Height = ir.Height, Land = ir.LandId!, Z = ir.Height_Z!, Statics = ir.StaticOps };

    public static string[] Names(int facet) => new[] { $"map{facet}.mul", $"staidx{facet}.mul", $"statics{facet}.mul" };

    public void Write(string dir, int facet)
    {
        Directory.CreateDirectory(dir);
        int bh = Height / 8, blocks = Width / 8 * bh;
        var map = new byte[blocks * LandBlock];
        Strips.Each(Height, (y1, y2) =>
        {
            for (int y = y1; y < y2; y++)
            for (int x = 0; x < Width; x++)
            {
                int i = y * Width + x, at = LandOffset(x, y, bh);
                map[at] = (byte)Land[i];
                map[at + 1] = (byte)(Land[i] >> 8);
                map[at + 2] = (byte)Z[i];
            }
        });

        var next = new int[blocks];     // where the block's next object goes, as a record number
        foreach (var s in Statics) next[Block(s, bh)]++;
        var index = new byte[blocks * IndexRow];
        for (int block = 0, first = 1; block < blocks; block++)
        {
            int count = next[block];
            BitConverter.TryWriteBytes(index.AsSpan(block * IndexRow), count == 0 ? -1 : first * Record);
            BitConverter.TryWriteBytes(index.AsSpan(block * IndexRow + 4), count == 0 ? -1 : count * Record);
            next[block] = first;
            first += count;
        }
        var objects = new byte[Statics.Count == 0 ? 0 : (Statics.Count + 1) * Record];
        foreach (var s in Statics)
        {
            var o = objects.AsSpan(next[Block(s, bh)]++ * Record, Record);
            BitConverter.TryWriteBytes(o, s.Id);
            o[2] = (byte)(s.X & 7);
            o[3] = (byte)(s.Y & 7);
            o[4] = (byte)s.Z;
            BitConverter.TryWriteBytes(o[5..], s.Hue);
        }
        var names = Names(facet);
        File.WriteAllBytes(Path.Combine(dir, names[0]), map);
        File.WriteAllBytes(Path.Combine(dir, names[1]), index);
        File.WriteAllBytes(Path.Combine(dir, names[2]), objects);
    }

    public static MapFiles Read(string dir, int facet, int width, int height)
    {
        var bytes = Names(facet).Select(n => File.ReadAllBytes(Path.Combine(dir, n))).ToArray();
        int bh = height / 8, blocks = width / 8 * bh;
        if (width % 8 != 0 || height % 8 != 0 || bytes[0].Length != blocks * LandBlock || bytes[1].Length != blocks * IndexRow)
            throw new InvalidDataException($"map{facet}.mul and staidx{facet}.mul do not hold a {width}x{height} map");
        var m = new MapFiles { Width = width, Height = height, Land = new ushort[width * height], Z = new sbyte[width * height], Statics = new(bytes[2].Length / Record) };
        Strips.Each(height, (y1, y2) =>
        {
            for (int y = y1; y < y2; y++)
            for (int x = 0; x < width; x++)
            {
                int at = LandOffset(x, y, bh);
                m.Land[y * width + x] = BitConverter.ToUInt16(bytes[0], at);
                m.Z[y * width + x] = (sbyte)bytes[0][at + 2];
            }
        });
        for (int block = 0; block < blocks; block++)
        {
            int start = BitConverter.ToInt32(bytes[1], block * IndexRow), length = BitConverter.ToInt32(bytes[1], block * IndexRow + 4);
            if (start == -1 && length == -1) continue;
            if (start < Record || length <= 0 || length % Record != 0 || length > bytes[2].Length - start) throw new InvalidDataException($"staidx{facet}.mul: block {block} points outside statics{facet}.mul");
            for (int p = start; p < start + length; p += Record)
                m.Statics.Add(new StaticOp((ushort)(block / bh * 8 + bytes[2][p + 2]), (ushort)(block % bh * 8 + bytes[2][p + 3]), (sbyte)bytes[2][p + 4],
                    BitConverter.ToUInt16(bytes[2], p), BitConverter.ToUInt16(bytes[2], p + 5)));
        }
        return m;
    }

    /// <summary>True when both hold the same land, heights and objects (objects in any order).</summary>
    public bool Same(MapFiles other) =>
        Width == other.Width && Height == other.Height && Land.AsSpan().SequenceEqual(other.Land) && Z.AsSpan().SequenceEqual(other.Z)
        && Statics.Count == other.Statics.Count && (ByBlock().AsSpan().SequenceEqual(other.ByBlock()) || Sorted(Statics).SequenceEqual(Sorted(other.Statics)));

    /// <summary>The objects in the order of the statics file.</summary>
    private StaticOp[] ByBlock()
    {
        int bh = Height / 8;
        var next = new int[Width / 8 * bh + 1];
        foreach (var s in Statics) next[Block(s, bh) + 1]++;
        for (int block = 1; block < next.Length; block++) next[block] += next[block - 1];
        var all = new StaticOp[Statics.Count];
        foreach (var s in Statics) all[next[Block(s, bh)]++] = s;
        return all;
    }

    private static IEnumerable<StaticOp> Sorted(List<StaticOp> s) => s.OrderBy(o => o.Y).ThenBy(o => o.X).ThenBy(o => o.Z).ThenBy(o => o.Id).ThenBy(o => o.Hue);

    private static int Block(StaticOp s, int bh) => s.X / 8 * bh + s.Y / 8;

    private static int LandOffset(int x, int y, int bh) => (x / 8 * bh + y / 8) * LandBlock + 4 + ((y & 7) * 8 + (x & 7)) * 3;

    /// <summary>One SHA-256 over the three files; it names a map.</summary>
    public static string Hash(string dir, int facet)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var name in Names(facet)) sha.AppendData(File.ReadAllBytes(Path.Combine(dir, name)));
        return Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
    }
}
