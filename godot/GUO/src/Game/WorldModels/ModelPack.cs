// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text.Json;

namespace GUO.Game.WorldModels;

using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;

/// <summary>
///     A downloaded pack of 3D models (docs/data_formats.md, "Downloaded models"; built by tools/model_pack). It holds
///     shapes and where in UO's own art each face finds its paint, and no picture: the paint is the player's own.
/// </summary>
/// <remarks>
///     A pack comes from the internet, so every number in it is checked here, before any is used. No engine types, and
///     nothing is written. Once loaded it never changes, so workers may read it.
/// </remarks>
internal sealed class ModelPack
{
    internal const string Format = "guo-model-pack";
    internal const int Version = 1;
    internal const long MaxFileBytes = 256L << 20;
    private const long MaxEntryBytes = 256L << 20, MaxTextBytes = 4L << 20;
    private const int HeaderSize = 24, ArtSize = 6, ObjectSize = 16, FaceSize = 6, CornerSize = 10;
    private const int MaxRole = 15, MaxCorners = 32, MaxArtSide = 1024;
    private const int Margin = 4;               // paint may start this many pixels outside its art
    private const byte Opaque = 1, TwoSided = 2;
    private const string ArtChoice = "art";     // this object keeps the shape read from its art

    internal sealed record Source(string Title, string Credit, string Licence, int Objects);

    /// <summary>One object of one set.</summary>
    internal readonly record struct Shape(int Set, int FirstFace, int Faces, int FirstCorner, bool Prop);

    /// <summary>One piece of the player's art, as the painter needs it.</summary>
    internal readonly record struct Art(uint[] Pixels, int Width, int Height);

    private sealed class Set
    {
        internal byte[] Data;
        internal ushort[] Arts;
        internal (int Width, int Height)[] Sizes;
        internal int Faces, Corners;            // where the two tables start
        internal readonly Dictionary<ushort, Shape> Shapes = new();
    }

    private readonly List<Set> _sets = new();
    private readonly Dictionary<ushort, int> _choices = new();      // -1: the shape read from art

    internal string Name { get; private set; }
    internal List<Source> Sources { get; } = new();

    private ModelPack() { }

    /// <summary>Reads and checks a whole pack. Throws InvalidDataException naming the first thing wrong.</summary>
    internal static ModelPack Load(string path)
    {
        long size = new FileInfo(path).Length;
        Need(size <= MaxFileBytes, $"the file is {size >> 20} MB; the limit is {MaxFileBytes >> 20} MB");
        using var stream = File.OpenRead(path);
        return Load(stream);
    }

    internal static ModelPack Load(Stream stream)
    {
        ZipArchive zip;
        try { zip = new ZipArchive(stream, ZipArchiveMode.Read, true); }
        catch (InvalidDataException ex) { throw new InvalidDataException("the file is damaged, or it is not a model pack", ex); }
        try
        {
            using (zip) return Load(zip);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or OverflowException)
        {
            throw new InvalidDataException("this is not a GUO model pack", ex);
        }
    }

    private static ModelPack Load(ZipArchive zip)
    {
        using var info = JsonDocument.Parse(Read(zip, "pack.json", MaxTextBytes));
        var root = info.RootElement;
        Need(root.GetProperty("format").GetString() == Format, "this is not a GUO model pack");
        Need(root.GetProperty("version").GetInt32() == Version, $"the pack is version {root.GetProperty("version").GetInt32()}; this GUO reads version {Version}");
        var pack = new ModelPack { Name = Line(root.GetProperty("name").GetString()) };
        var numbers = new Dictionary<string, int> { [ArtChoice] = -1 };
        foreach (var entry in root.GetProperty("sets").EnumerateArray())
        {
            string id = entry.GetProperty("id").GetString();
            Need(numbers.TryAdd(id, pack._sets.Count), $"set {id} is there twice");
            var set = ReadSet(Read(zip, entry.GetProperty("file").GetString(), MaxEntryBytes), pack._sets.Count);
            pack._sets.Add(set);
            pack.Sources.Add(new Source(Line(entry.GetProperty("title").GetString()), Line(entry.GetProperty("credit").GetString()),
                Line(entry.GetProperty("licence").GetString()), set.Shapes.Count));
        }
        Need(pack._sets.Count != 0, "the pack holds no models");
        using var choices = JsonDocument.Parse(Read(zip, "choices.json", MaxTextBytes));
        foreach (var choice in choices.RootElement.GetProperty("use").EnumerateObject())
            if (numbers.TryGetValue(choice.Value.GetString() ?? "", out int set))
                pack._choices[Convert.ToUInt16(choice.Name, 16)] = set;
        return pack;
    }

    // A name from the pack is shown on the options page: one short line, whatever it holds.
    private static string Line(string text)
    {
        text ??= "";
        var line = new char[Math.Min(text.Length, 120)];
        for (int i = 0; i < line.Length; i++) line[i] = char.IsControl(text[i]) ? ' ' : text[i];
        return new string(line);
    }

    private static byte[] Read(ZipArchive zip, string name, long limit)
    {
        var entry = zip.GetEntry(name ?? "") ?? throw new InvalidDataException($"the pack has no {name}");
        Need(entry.Length <= limit, $"{name} is too large");
        var data = new byte[entry.Length];
        using var stream = entry.Open();
        stream.ReadExactly(data);       // never more than the size it promised
        return data;
    }

    private static void Need(bool ok, string wrong)
    {
        if (!ok) throw new InvalidDataException(wrong);
    }

    private static ushort U16(byte[] data, int at) => BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at));
    private static uint U32(byte[] data, int at) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at));
    private static short I16(byte[] data, int at) => BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(at));

    private static Set ReadSet(byte[] data, int number)
    {
        Need(data.Length >= HeaderSize && data.AsSpan(0, 4).SequenceEqual("GSHP"u8), "a set is not a shape file");
        Need(U16(data, 4) == Version && U16(data, 6) == 0, "a set has an unknown version");
        long objects = U32(data, 8), arts = U32(data, 12), faces = U32(data, 16), corners = U32(data, 20);
        Need(objects <= 65536 && arts <= 65536 && HeaderSize + arts * ArtSize + objects * ObjectSize + faces * FaceSize + corners * CornerSize == data.Length,
            "a set's length does not match its header");
        var set = new Set { Data = data, Arts = new ushort[arts], Sizes = new (int, int)[arts] };
        for (int i = 0, at = HeaderSize; i < arts; i++, at += ArtSize)
        {
            set.Arts[i] = U16(data, at);
            set.Sizes[i] = (U16(data, at + 2), U16(data, at + 4));
            Need((i == 0 || set.Arts[i] > set.Arts[i - 1]) && set.Sizes[i].Width is > 0 and <= MaxArtSide && set.Sizes[i].Height is > 0 and <= MaxArtSide,
                "a set's art table is damaged");
        }
        int table = HeaderSize + (int)arts * ArtSize;
        set.Faces = table + (int)objects * ObjectSize;
        set.Corners = set.Faces + (int)faces * FaceSize;
        long face = 0, corner = 0;
        int last = -1;
        for (int i = 0, at = table; i < objects; i++, at += ObjectSize)
        {
            ushort graphic = U16(data, at), count = U16(data, at + 8);
            Need(graphic > last && data[at + 2] <= 1 && data[at + 3] == 0 && U16(data, at + 10) == 0 && U32(data, at + 4) == face
                && U32(data, at + 12) == corner && count > 0 && face + count <= faces, $"object 0x{graphic:X4} is damaged");
            last = graphic;
            set.Shapes.Add(graphic, new Shape(number, (int)face, count, (int)corner, data[at + 2] == 1));
            long first = corner;
            for (int f = 0; f < count; f++, face++)
            {
                int row = set.Faces + (int)face * FaceSize, points = data[row + 2], art = U16(data, row + 4);
                Need(data[row] <= MaxRole && data[row + 1] <= (Opaque | TwoSided) && data[row + 3] == 0 && points is >= 3 and <= MaxCorners
                    && art < arts && corner + points <= corners, $"object 0x{graphic:X4} has a damaged face");
                var (width, height) = set.Sizes[art];
                for (int p = 0; p < points; p++, corner++)
                {
                    int c = set.Corners + (int)corner * CornerSize;
                    float u = I16(data, c + 6) / 16f, v = I16(data, c + 8) / 16f;
                    Need(u >= -Margin && u <= width + Margin && v >= -Margin && v <= height + Margin, $"object 0x{graphic:X4} is painted from outside its art");
                }
            }
            Need(corner - first <= ushort.MaxValue, $"object 0x{graphic:X4} has too many corners");
        }
        Need(face == faces && corner == corners, "a set has faces that belong to no object");
        return set;
    }

    /// <summary>
    ///     The shapes to try for an object, best first: the set the choice list names, then the others in the pack's
    ///     order. None when the pack has none, or when the shape read from the art was preferred.
    /// </summary>
    internal IEnumerable<Shape> Candidates(ushort graphic)
    {
        int chosen = _choices.GetValueOrDefault(graphic, 0);
        if (chosen < 0) yield break;
        if (_sets[chosen].Shapes.TryGetValue(graphic, out var best)) yield return best;
        for (int i = 0; i < _sets.Count; i++)
            if (i != chosen && _sets[i].Shapes.TryGetValue(graphic, out var other)) yield return other;
    }

    internal bool Has(ushort graphic)
    {
        foreach (var _ in Candidates(graphic)) return true;
        return false;
    }

    internal bool IsProp(ushort graphic)
    {
        foreach (var shape in Candidates(graphic)) return shape.Prop;
        return false;
    }

    /// <summary>
    ///     Collects the player's art a shape is painted from. False when a piece is missing or has another size than the
    ///     shape was made for: its paint would land in the wrong place, so the object needs another shape.
    /// </summary>
    internal bool Gather(in Shape shape, Func<ushort, Art> read, Dictionary<ushort, Art> arts)
    {
        var set = _sets[shape.Set];
        for (int f = 0, row = set.Faces + shape.FirstFace * FaceSize; f < shape.Faces; f++, row += FaceSize)
        {
            int number = U16(set.Data, row + 4);
            ushort graphic = set.Arts[number];
            if (!arts.TryGetValue(graphic, out var art)) arts.Add(graphic, art = read(graphic));
            if (art.Pixels == null || (art.Width, art.Height) != set.Sizes[number]) return false;
        }
        return true;
    }

    /// <summary>The shape with its paint, as <see cref="ArtShapes" /> would give it. Pure arithmetic, for a worker.</summary>
    internal List<ArtShapes.Face> Paint(in Shape shape, bool roof, IReadOnlyDictionary<ushort, Art> arts)
    {
        var set = _sets[shape.Set];
        var data = set.Data;
        var cells = new Dictionary<(ushort Graphic, bool Filled), uint[]>();
        var faces = new List<ArtShapes.Face>(shape.Faces);
        int c = set.Corners + shape.FirstCorner * CornerSize;
        for (int f = 0, row = set.Faces + shape.FirstFace * FaceSize; f < shape.Faces; f++, row += FaceSize)
        {
            byte flags = data[row + 1];
            var corners = new Vector3[data[row + 2]];
            var pixels = new Vector2[corners.Length];
            ushort graphic = set.Arts[U16(data, row + 4)];
            var art = arts[graphic];
            bool filled = (flags & Opaque) != 0;
            if (!cells.TryGetValue((graphic, filled), out var paint)) cells.Add((graphic, filled), paint = Cell(art, filled));
            for (int i = 0; i < corners.Length; i++, c += CornerSize)
            {
                corners[i] = new Vector3(I16(data, c), I16(data, c + 2), I16(data, c + 4)) / 256;
                pixels[i] = new Vector2(I16(data, c + 6), I16(data, c + 8)) / 16 + new Vector2(Margin);
            }
            if (Normal(corners) is not { } normal) continue;
            faces.Add(new ArtShapes.Face(corners, pixels, normal, data[row], art.Width + 2 * Margin, art.Height + 2 * Margin, paint, (flags & TwoSided) == 0));
        }
        if (roof) ArtShapes.Hang(faces);
        return faces;
    }

    // Outwards, by the order of the corners. Newell's sum also holds for a face that is not quite flat. x, y and z here
    // form a left-handed set, as the corners were written. Heights count four to a pixel, as in ArtShapes.
    private static Vector3? Normal(Vector3[] corners)
    {
        var sum = Vector3.Zero;
        for (int i = 0; i < corners.Length; i++)
        {
            Vector3 a = corners[i], b = corners[(i + 1) % corners.Length];
            sum += new Vector3((a.Y - b.Y) * (a.Z + b.Z) * 4, (a.Z - b.Z) * 4 * (a.X + b.X), (a.X - b.X) * (a.Y + b.Y));
        }
        return sum.LengthSquared() < 1e-8f ? null : Vector3.Normalize(sum);
    }

    // The art with a rim. A solid face takes the nearest painted pixel where UO painted nothing, so it has no holes.
    private static uint[] Cell(in Art art, bool filled)
    {
        int width = art.Width + 2 * Margin, height = art.Height + 2 * Margin;
        var cell = new uint[width * height];
        for (int y = 0; y < art.Height; y++) Array.Copy(art.Pixels, y * art.Width, cell, (y + Margin) * width + Margin, art.Width);
        if (!filled) return cell;
        var queue = new Queue<int>();
        for (int i = 0; i < cell.Length; i++)
            if (cell[i] != 0) queue.Enqueue(i);
        while (queue.TryDequeue(out int at))
        {
            int x = at % width;
            if (x > 0) Spread(at - 1);
            if (x + 1 < width) Spread(at + 1);
            if (at >= width) Spread(at - width);
            if (at + width < cell.Length) Spread(at + width);

            void Spread(int to)
            {
                if (cell[to] != 0) return;
                cell[to] = cell[at];
                queue.Enqueue(to);
            }
        }
        return cell;
    }
}
