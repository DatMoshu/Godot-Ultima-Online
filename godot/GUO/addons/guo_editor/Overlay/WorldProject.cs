#if TOOLS
namespace GUO.Editor;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using GUO.Assets;
using GUO.IO;
using GUO.Workspace;

/// <summary>One map block (8x8 cells) as a world project stores it: all 64 land cells and every static.</summary>
public sealed class WorldBlock
{
    public int Facet;
    public int Bx, By;

    /// <summary>Land cells, index y * 8 + x.</summary>
    public readonly ushort[] LandId = new ushort[64];
    public readonly sbyte[] LandZ = new sbyte[64];

    public readonly List<WorldStatic> Statics = new();

    public string Key => $"{Bx}_{By}";
}

public struct WorldStatic
{
    public ushort Id;
    public byte X, Y;
    public sbyte Z;
    public ushort Hue;
}

/// <summary>
/// A world project (docs/editor_plan.md §4.3, ADR-0011): a folder of ours
/// holding whole replaced map blocks, laid over the read-only client install
/// the way the client's own mapdif/stadif are.
/// </summary>
/// <remarks>
/// <para>
/// On disk (docs/data_formats.md §9): <c>project.json</c>, and one
/// <c>blocks/&lt;facet&gt;/&lt;bx&gt;_&lt;by&gt;.json</c> per replaced block. JSON so a
/// change reviews as a diff: land is eight rows of eight <c>id:z</c> cells.
/// </para>
/// <para>
/// Applying a project to a loaded map writes the blocks, in the client's own
/// binary block layout, to a scratch file under the project's <c>.cache</c>
/// and repoints those blocks' <see cref="IndexMap"/> entries at it, the way
/// UltimaLive and the verdata patch layer repoint theirs. <c>Chunk.Load</c>
/// reads through whatever reader the entry holds, so no ported file changes.
/// An edit applies only the blocks it changed: their new bytes are appended to
/// the same file. Nothing is ever written to the install: this class has no
/// path into <c>UO_CLIENT_DATA</c> except reading the fingerprint.
/// </para>
/// </remarks>
public sealed class WorldProject : IDisposable
{
    public const int Format = 1;
    private const int MapBlockSize = 4 + 64 * 3;
    private const int StaticSize = 7;
    // A scratch file is at least this long, and twice its blocks: the room edits write into before a new file is needed.
    private const int ScratchRoom = 1 << 20;

    private readonly Dictionary<int, Scratch> _overlays = new();
    private readonly Dictionary<(int facet, int block), IndexMap> _originals = new();
    private int _generation;

    /// <summary>One facet's scratch file, the reader the block table points into, and where each applied block's bytes are.</summary>
    private sealed class Scratch : IDisposable
    {
        public string File;
        public FileStream Writer;
        public UOFileMul Reader;
        public long Used;
        public bool Applied = true; // false once Restore has taken the facet's blocks off the map
        public readonly Dictionary<int, (long At, byte[] Bytes)> Blocks = new();

        public void Dispose()
        {
            Writer?.Dispose();
            Reader?.Dispose();
            TryDelete(File);
        }
    }

    public string Root { get; }
    public string Name { get; private set; }
    public string BaseFingerprint { get; private set; }

    private WorldProject(string root)
    {
        Root = root;
    }

    /// <summary>
    /// Opens the project at <paramref name="root"/>, creating it if there is
    /// none. The base install's fingerprint is recorded at creation, so a
    /// project made against one install is noticed on another.
    /// </summary>
    public static WorldProject OpenOrCreate(string root, string clientData, string clientVersion)
    {
        var p = new WorldProject(Path.GetFullPath(root));
        string file = Path.Combine(p.Root, "project.json");
        if (File.Exists(file))
        {
            JsonNode j = JsonNode.Parse(File.ReadAllText(file));
            p.Name = (string)j["name"];
            p.BaseFingerprint = (string)j["base"]?["fingerprint"];
            p.RecoverBlockTransaction();
            return p;
        }

        Directory.CreateDirectory(p.Root);
        p.Name = Path.GetFileName(p.Root.TrimEnd('/', '\\'));
        p.BaseFingerprint = Fingerprint(clientData);
        var json = new JsonObject
        {
            ["format"] = Format,
            ["name"] = p.Name,
            ["created"] = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
            ["base"] = new JsonObject
            {
                ["client_version"] = clientVersion,
                ["fingerprint"] = p.BaseFingerprint,
            },
        };
        Workspace.WriteAtomic(file, json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
        return p;
    }

    /// <summary>
    /// Names and sizes of the install's map and statics files, hashed. Cheap,
    /// and enough to tell one install from another; not a content hash.
    /// </summary>
    public static string Fingerprint(string clientData)
    {
        var sb = new StringBuilder();
        foreach (string f in Directory.GetFiles(clientData)
                     .Where(f =>
                     {
                         string n = Path.GetFileName(f).ToLowerInvariant();
                         return n.StartsWith("map") || n.StartsWith("statics") || n.StartsWith("staidx");
                     })
                     .OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            sb.Append(Path.GetFileName(f).ToLowerInvariant()).Append(':').Append(new FileInfo(f).Length).Append('\n');
        }

        return Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(sb.ToString()))).ToLowerInvariant();
    }

    private string BlockDir(int facet) => Path.Combine(Root, "blocks", facet.ToString(CultureInfo.InvariantCulture));

    /// <summary>Where a block's file lives, whether or not it exists.</summary>
    public string BlockPath(int facet, int bx, int by) =>
        Path.Combine(BlockDir(facet), $"{bx}_{by}.json");

    /// <summary>A block file's text, or null when the project does not replace that block.</summary>
    public string BlockText(int facet, int bx, int by)
    {
        string path = BlockPath(facet, bx, by);
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    /// <summary>
    /// Puts a block file back to <paramref name="text"/>; null removes it, so
    /// the block is the install's again. What undo and redo write.
    /// </summary>
    public void SetBlockText(int facet, int bx, int by, string text)
    {
        string path = BlockPath(facet, bx, by);
        if (text == null)
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }

            return;
        }

        Directory.CreateDirectory(BlockDir(facet));
        Workspace.WriteAtomic(path, text);
    }

    internal sealed record BlockSnapshot(int Facet, int Bx, int By, string Text);

    // A stroke's block files are read and written on several threads: each write is flushed to disk, and one after the other
    // they add up. One block is done inline. An exception comes out as itself, which is what callers catch.
    private static void ForBlocks(int count, Action<int> one)
    {
        if (count == 1)
        {
            one(0);
            return;
        }

        try
        {
            Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = 8 }, one);
        }
        catch (AggregateException ex)
        {
            ExceptionDispatchInfo.Capture(ex.InnerExceptions[0]).Throw();
        }
    }

    /// <summary>Each block file's text, in the order asked; null where the project does not replace the block.</summary>
    internal string[] BlockTexts(int facet, IReadOnlyList<(int Bx, int By)> blocks)
    {
        var texts = new string[blocks.Count];
        ForBlocks(texts.Length, i => texts[i] = BlockText(facet, blocks[i].Bx, blocks[i].By));
        return texts;
    }

    /// <summary>The first of <paramref name="blocks"/> whose file no longer holds that text, or null.</summary>
    internal BlockSnapshot FirstChanged(BlockSnapshot[] blocks)
    {
        var same = new bool[blocks.Length];
        ForBlocks(blocks.Length, i => same[i] = BlockText(blocks[i].Facet, blocks[i].Bx, blocks[i].By) == blocks[i].Text);
        int first = Array.IndexOf(same, false);
        return first < 0 ? null : blocks[first];
    }

    private string BlockJournal => Path.Combine(Root, ".block-transaction.json");

    private void RestoreBlocks(IEnumerable<BlockSnapshot> blocks)
    {
        foreach (var b in blocks)
            SetBlockText(b.Facet, b.Bx, b.By, b.Text);
    }

    internal bool RecoverBlockTransaction()
    {
        if (!File.Exists(BlockJournal)) return false;
        RestoreBlocks(JsonSerializer.Deserialize<BlockSnapshot[]>(File.ReadAllText(BlockJournal))
            ?? throw new InvalidDataException("Missing world block transaction data"));
        File.Delete(BlockJournal);
        return true;
    }

    // The journal holds the rollback state until all block files have been replaced.
    internal void ReplaceBlocks(BlockSnapshot[] before, BlockSnapshot[] after)
    {
        if (File.Exists(BlockJournal))
            throw new IOException("Reopen the world project to recover an unfinished block edit");

        // One block is one atomic write (or delete): after a crash it is the old file or the new one, so no journal.
        if (after.Length == 1)
        {
            RestoreBlocks(after);
            return;
        }

        Workspace.WriteAtomic(BlockJournal, JsonSerializer.Serialize(before));
        try
        {
            ForBlocks(after.Length, i => SetBlockText(after[i].Facet, after[i].Bx, after[i].By, after[i].Text));
            File.Delete(BlockJournal);
        }
        catch
        {
            RecoverBlockTransaction();
            throw;
        }
    }

    /// <summary>Every block the project replaces on a facet.</summary>
    public List<WorldBlock> Blocks(int facet)
    {
        var list = new List<WorldBlock>();
        string dir = BlockDir(facet);
        if (!Directory.Exists(dir))
        {
            return list;
        }

        foreach (string f in Directory.GetFiles(dir, "*.json").OrderBy(f => f, StringComparer.Ordinal))
        {
            list.Add(ReadBlock(f));
        }

        return list;
    }

    public static WorldBlock ReadBlock(string path) => ParseBlock(File.ReadAllText(path));

    /// <summary>A block from a block file's text.</summary>
    public static WorldBlock ParseBlock(string text)
    {
        JsonNode j = JsonNode.Parse(text);
        var b = new WorldBlock
        {
            Facet = (int)j["facet"],
            Bx = (int)j["block"][0],
            By = (int)j["block"][1],
        };

        JsonArray rows = j["land"].AsArray();
        for (int y = 0; y < 8; y++)
        {
            string[] cells = ((string)rows[y]).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            for (int x = 0; x < 8; x++)
            {
                string[] c = cells[x].Split(':');
                b.LandId[y * 8 + x] = ushort.Parse(c[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                b.LandZ[y * 8 + x] = sbyte.Parse(c[1], CultureInfo.InvariantCulture);
            }
        }

        foreach (JsonNode s in j["statics"].AsArray())
        {
            b.Statics.Add(new WorldStatic
            {
                Id = Hex((string)s["id"]),
                X = (byte)(int)s["x"],
                Y = (byte)(int)s["y"],
                Z = (sbyte)(int)s["z"],
                Hue = Hex((string)s["hue"]),
            });
        }

        return b;
    }

    private static ushort Hex(string s) =>
        ushort.Parse(s.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? s[2..] : s, NumberStyles.HexNumber, CultureInfo.InvariantCulture);

    /// <summary>Saves a block. Statics are written sorted by cell, then z, so a diff shows only what changed.</summary>
    public string WriteBlock(WorldBlock b)
    {
        SetBlockText(b.Facet, b.Bx, b.By, BlockContents(b));
        return BlockPath(b.Facet, b.Bx, b.By);
    }

    internal static string BlockContents(WorldBlock b)
    {
        // Written by hand rather than by the serializer so that one land row
        // and one static are one line each: a change to a block reviews as a
        // diff of exactly the rows and statics that changed.
        var ci = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.Append("{\n");
        sb.Append($"  \"format\": {Format},\n");
        sb.Append($"  \"facet\": {b.Facet},\n");
        sb.Append($"  \"block\": [{b.Bx}, {b.By}],\n");
        sb.Append("  \"land\": [\n");
        for (int y = 0; y < 8; y++)
        {
            sb.Append("    \"");
            for (int x = 0; x < 8; x++)
            {
                if (x > 0)
                {
                    sb.Append(' ');
                }

                sb.Append(b.LandId[y * 8 + x].ToString("X4", ci)).Append(':').Append(b.LandZ[y * 8 + x].ToString(ci));
            }

            sb.Append(y < 7 ? "\",\n" : "\"\n");
        }

        sb.Append("  ],\n");
        sb.Append("  \"statics\": [");
        List<WorldStatic> statics = b.Statics.OrderBy(s => s.Y).ThenBy(s => s.X).ThenBy(s => s.Z).ThenBy(s => s.Id).ToList();
        for (int i = 0; i < statics.Count; i++)
        {
            WorldStatic s = statics[i];
            sb.Append(i == 0 ? "\n" : ",\n");
            sb.Append($"    {{\"id\": \"0x{s.Id:X4}\", \"x\": {s.X}, \"y\": {s.Y}, \"z\": {s.Z.ToString(ci)}, \"hue\": \"0x{s.Hue:X4}\"}}");
        }

        sb.Append(statics.Count > 0 ? "\n  ]\n" : "]\n");
        sb.Append("}\n");

        return sb.ToString();
    }

    /// <summary>
    /// Reads a block as the map currently has it (the install, its patches,
    /// and any overlay already applied), through the same reader Chunk.Load uses.
    /// </summary>
    public static WorldBlock Capture(MapLoader maps, int facet, int bx, int by)
    {
        if (maps.BlockData[facet] == null)
        {
            maps.LoadMap(facet);
        }

        ref IndexMap im = ref maps.GetIndex(facet, bx, by);
        if (!im.IsValid() || im.MapFile == null)
        {
            return null;
        }

        var b = new WorldBlock { Facet = facet, Bx = bx, By = by };
        im.MapFile.Seek((long)im.MapAddress, SeekOrigin.Begin);
        MapBlock block = im.MapFile.Read<MapBlock>();
        for (int i = 0; i < 64; i++)
        {
            b.LandId[i] = block.Cells[i].TileID;
            b.LandZ[i] = block.Cells[i].Z;
        }

        if (im.StaticFile != null && im.StaticCount > 0)
        {
            im.StaticFile.Seek((long)im.StaticAddress, SeekOrigin.Begin);
            for (uint c = 0; c < im.StaticCount; c++)
            {
                StaticsBlock st = im.StaticFile.Read<StaticsBlock>();
                if (st.Color == 0 || st.Color == 0xFFFF)
                {
                    continue;
                }

                b.Statics.Add(new WorldStatic { Id = st.Color, X = st.X, Y = st.Y, Z = st.Z, Hue = st.Hue });
            }
        }

        return b;
    }

    /// <summary>How many blocks of a facet the project replaces, without reading them.</summary>
    public int BlockCount(int facet) =>
        _overlays.TryGetValue(facet, out Scratch s) && s.Applied ? s.Blocks.Count : BlockKeys(facet).Count();

    /// <summary>The blocks of a facet the project replaces, from the file names alone.</summary>
    public IEnumerable<(int Bx, int By)> BlockKeys(int facet)
    {
        string dir = BlockDir(facet);
        if (!Directory.Exists(dir))
        {
            yield break;
        }

        foreach (string f in Directory.EnumerateFiles(dir, "*.json"))
        {
            string[] at = Path.GetFileNameWithoutExtension(f).Split('_');
            if (at.Length == 2 && int.TryParse(at[0], out int bx) && int.TryParse(at[1], out int by))
            {
                yield return (bx, by);
            }
        }
    }

    /// <summary>
    /// Lays every block of a facet over the loaded map. Returns the block
    /// numbers changed, so the caller can reload those chunks. Blocks the
    /// project no longer has go back to the install's.
    /// </summary>
    public List<int> Apply(MapLoader maps, int facet)
    {
        if (maps.BlockData[facet] == null)
        {
            maps.LoadMap(facet);
        }

        int height = maps.MapBlocksSize[facet, 1];
        var blocks = new Dictionary<int, byte[]>();
        foreach (WorldBlock b in Blocks(facet))
        {
            blocks[b.Bx * height + b.By] = Encode(b);
        }

        // A new file each time, as the old one stays mapped until its reader
        // is disposed below.
        Scratch next = NewScratch(facet, blocks);
        var changed = new List<int>();

        // Restore blocks the project dropped, before the old reader goes.
        foreach (var ((f, number), original) in _originals.ToList())
        {
            if (f == facet && !blocks.ContainsKey(number))
            {
                maps.BlockData[facet][number] = original;
                _originals.Remove((f, number));
                changed.Add(number);
            }
        }

        foreach (int number in blocks.Keys)
        {
            Point(maps, facet, number, next);
            changed.Add(number);
        }

        if (_overlays.TryGetValue(facet, out Scratch old))
        {
            old.Dispose();
        }

        _overlays[facet] = next;
        return changed;
    }

    /// <summary>
    /// Lays only the blocks an edit changed over the map, where
    /// <see cref="Apply(MapLoader, int)"/> reads the whole project again (as
    /// this does too while the facet is not applied). Returns the block numbers
    /// to reload: the changed ones, and the project's blocks beside them whose
    /// land shades against a height that changed.
    /// </summary>
    public List<int> Apply(MapLoader maps, int facet, IEnumerable<(int Bx, int By)> edited)
    {
        if (!_overlays.TryGetValue(facet, out Scratch s) || !s.Applied || maps.BlockData[facet] == null)
        {
            return Apply(maps, facet);
        }

        int height = maps.MapBlocksSize[facet, 1];
        var changed = new List<int>();
        var beside = new HashSet<int>();
        var blocks = edited.ToArray();
        var encoded = new byte[blocks.Length][]; // null: the project does not replace the block
        ForBlocks(blocks.Length, i =>
        {
            string text = BlockText(facet, blocks[i].Bx, blocks[i].By);
            encoded[i] = text == null ? null : Encode(ParseBlock(text));
        });

        for (int i = 0; i < blocks.Length; i++)
        {
            var (bx, by) = blocks[i];
            int number = bx * height + by;
            if (encoded[i] == null && !_originals.ContainsKey((facet, number)))
            {
                continue; // nothing of ours there, on disk or on the map
            }

            sbyte[] before = Heights(maps.BlockData[facet][number]);
            if (encoded[i] == null)
            {
                maps.BlockData[facet][number] = _originals[(facet, number)];
                _originals.Remove((facet, number));
                s.Blocks.Remove(number);
            }
            else
            {
                s = Put(maps, facet, s, number, encoded[i]);
            }

            changed.Add(number);
            AddBeside(beside, s, height, bx, by, before, Heights(maps.BlockData[facet][number]));
        }

        beside.ExceptWith(changed);
        changed.AddRange(beside);
        return changed;
    }

    // A block as Chunk.Load reads it: the land header and cells, then the statics.
    private static byte[] Encode(WorldBlock b)
    {
        var bytes = new byte[MapBlockSize + b.Statics.Count * StaticSize];
        using var w = new BinaryWriter(new MemoryStream(bytes));
        w.Write(0u);
        for (int i = 0; i < 64; i++)
        {
            w.Write(b.LandId[i]);
            w.Write(b.LandZ[i]);
        }

        foreach (WorldStatic s in b.Statics)
        {
            w.Write(s.Id);
            w.Write(s.X);
            w.Write(s.Y);
            w.Write(s.Z);
            w.Write(s.Hue);
        }

        return bytes;
    }

    private Scratch NewScratch(int facet, IReadOnlyDictionary<int, byte[]> blocks)
    {
        string cache = Path.Combine(Root, ".cache");
        Directory.CreateDirectory(cache);
        var s = new Scratch { File = Path.Combine(cache, $"overlay_map{facet}_{++_generation}.bin") };
        s.Writer = new FileStream(s.File, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
        foreach (var (number, bytes) in blocks)
        {
            s.Writer.Write(bytes);
            s.Blocks[number] = (s.Used, bytes);
            s.Used += bytes.Length;
        }

        // The reader maps the file at this length, so later blocks are written inside it. (It cannot map an empty one.)
        s.Writer.SetLength(Math.Max(ScratchRoom, s.Used * 2));
        s.Writer.Flush();
        s.Reader = new UOFileMul(s.File);
        return s;
    }

    // Writes one block's bytes into the facet's scratch file and points the map at them. A full file is replaced by a new
    // one holding only the current bytes; reading without a memory map (MMFileReader.UseMemoryMap) needs that every time.
    private Scratch Put(MapLoader maps, int facet, Scratch s, int number, byte[] bytes)
    {
        if (MMFileReader.UseMemoryMap && s.Used + bytes.Length <= s.Reader.Length)
        {
            s.Writer.Position = s.Used;
            s.Writer.Write(bytes);
            s.Writer.Flush();
            s.Blocks[number] = (s.Used, bytes);
            s.Used += bytes.Length;
            Point(maps, facet, number, s);
            return s;
        }

        Dictionary<int, byte[]> blocks = s.Blocks.ToDictionary(p => p.Key, p => p.Value.Bytes);
        blocks[number] = bytes;
        Scratch next = NewScratch(facet, blocks);
        foreach (int n in next.Blocks.Keys)
        {
            Point(maps, facet, n, next);
        }

        s.Dispose();
        return _overlays[facet] = next;
    }

    // Points a block's table entry at its bytes in the scratch file, keeping the install's entry the first time.
    private void Point(MapLoader maps, int facet, int number, Scratch s)
    {
        var (at, bytes) = s.Blocks[number];
        ref IndexMap im = ref maps.BlockData[facet][number];
        if (!_originals.ContainsKey((facet, number)))
        {
            _originals[(facet, number)] = im;
        }

        im.MapFile = s.Reader;
        im.MapAddress = (ulong)at;
        im.StaticFile = s.Reader;
        im.StaticAddress = (ulong)(at + MapBlockSize);
        im.StaticCount = (uint)((bytes.Length - MapBlockSize) / StaticSize);
    }

    private static sbyte[] Heights(IndexMap im)
    {
        var z = new sbyte[64];
        if (!im.IsValid() || im.MapFile == null)
        {
            return z;
        }

        im.MapFile.Seek((long)im.MapAddress, SeekOrigin.Begin);
        MapBlock block = im.MapFile.Read<MapBlock>();
        for (int i = 0; i < 64; i++)
        {
            z[i] = block.Cells[i].Z;
        }

        return z;
    }

    // Where a tile reads heights from, relative to itself: what Land.ApplyStretch asks Map.GetTileZ for.
    private static readonly (int X, int Y)[] StretchReads =
        { (1, 0), (0, 1), (1, 1), (0, -1), (1, -1), (-1, 0), (2, 0), (-1, 1), (2, 1), (0, 2), (1, 2) };

    // The project's blocks beside (bx, by) with a tile that reads a height which changed. The install's blocks are left as
    // they are, as they were when every edit reloaded the whole project.
    private static void AddBeside(HashSet<int> beside, Scratch s, int height, int bx, int by, sbyte[] before, sbyte[] after)
    {
        for (int i = 0; i < 64; i++)
        {
            if (before[i] == after[i])
            {
                continue;
            }

            foreach (var (dx, dy) in StretchReads)
            {
                int nx = bx + ((i % 8 - dx) >> 3), ny = by + ((i / 8 - dy) >> 3);
                if ((nx != bx || ny != by) && nx >= 0 && ny >= 0 && ny < height && s.Blocks.ContainsKey(nx * height + ny))
                {
                    beside.Add(nx * height + ny);
                }
            }
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Puts the install's blocks back and closes the scratch files.</summary>
    public void Dispose()
    {
        foreach (Scratch s in _overlays.Values)
        {
            s.Dispose();
        }

        _overlays.Clear();
    }

    /// <summary>Restores every facet before any scratch reader is disposed.</summary>
    public Dictionary<int, List<int>> RestoreAll(MapLoader maps)
    {
        var restored = new Dictionary<int, List<int>>();
        foreach (int facet in _originals.Keys.Select(key => key.facet).Distinct().ToList())
        {
            restored[facet] = Restore(maps, facet);
        }

        return restored;
    }
    /// <summary>
    /// Restores every overridden entry on a loaded map (before the scratch
    /// readers close) and returns the block numbers restored.
    /// </summary>
    public List<int> Restore(MapLoader maps, int facet)
    {
        var restored = new List<int>();
        foreach (var ((f, number), original) in _originals.ToList())
        {
            if (f == facet && maps.BlockData[facet] != null)
            {
                maps.BlockData[facet][number] = original;
                _originals.Remove((f, number));
                restored.Add(number);
            }
        }

        // The next Apply of this facet lays the whole project over it again.
        if (_overlays.TryGetValue(facet, out Scratch s))
        {
            s.Applied = false;
        }

        return restored;
    }
}
#endif
