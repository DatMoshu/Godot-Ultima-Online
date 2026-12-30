#if TOOLS
namespace GUO.Editor;

using System;
using System.Buffers;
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
public sealed partial class WorldProject : IDisposable
{
    public const int Format = 1;
    private const int MapBlockSize = 4 + 64 * 3;
    private const int StaticSize = 7;
    // A scratch file is at least this long, and twice its blocks: the room edits write into before a new file is needed.
    private const int ScratchRoom = 1 << 20;

    private readonly Dictionary<int, Scratch> _overlays = new();
    private readonly Dictionary<(int facet, int block), IndexMap> _originals = new();
    private readonly string _session = Guid.NewGuid().ToString("N");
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
        // Exact project text last shown. Missing means the original install entry.
        public Dictionary<int, string> Text = new();
        public int Height;
        public HashSet<int> Checked; // null until another window publishes

        public void Dispose()
        {
            Writer?.Dispose();
            Reader?.Dispose();
            TryDelete(File);
        }
    }

    private readonly string _root;
    public string Root => _root;
    public string Name { get; private set; }
    public string BaseFingerprint { get; private set; }

    private WorldProject(string root)
    {
        _root = root;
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
            p.RemoveLeftoverScratch();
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

    private string BlockDir(int facet) => Path.Combine(_root, "blocks", facet.ToString(CultureInfo.InvariantCulture));

    /// <summary>Where a block's file lives, whether or not it exists. Waits for the writer, so the file is current.</summary>
    public string BlockPath(int facet, int bx, int by)
    {
        Drain();
        return DiskPath(facet, bx, by);
    }

    private string DiskPath(int facet, int bx, int by) => Path.Combine(BlockDir(facet), $"{bx}_{by}.json");

    /// <summary>The latest saved text, including a deletion waiting for the writer.</summary>
    public string BlockText(int facet, int bx, int by)
    {
        lock (_gate)
        {
            if (_pending.TryGetValue((facet, bx, by), out var pending)) return pending.Text;
        }
        return ReadDisk(DiskPath(facet, bx, by));
    }

    /// <summary>
    /// Puts a block file back to <paramref name="text"/>; null removes it, so
    /// the block is the install's again. What undo and redo write.
    /// </summary>
    public void SetBlockText(int facet, int bx, int by, string text)
    {
        Drain();
        using var lease = OpenLog();
        RequireEmpty(lease);
        MarkPublication();
        foreach (var scratch in _overlays.Values) scratch.Checked = new();
        WriteDisk(facet, bx, by, text);
    }

    private void WriteDisk(int facet, int bx, int by, string text)
    {
        string path = DiskPath(facet, bx, by);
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

    // Independent reads and decodes can run in parallel. An exception comes out as itself, which is what callers catch.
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

    internal static void PrepareBlocks()
    {
        // Exercise generic collection, JSON, UTF-8 and checksum paths with synthetic
        // data. A static and a land change use both branches of the block codec;
        // two statics at one height make its sorting compare.
        DirectoryInfo temp = Directory.CreateTempSubdirectory("guo-edit-");
        try
        {
            using var sample = new WorldProject(temp.FullName);
            var editor = WorldHost.ScratchEditor(sample);
            var block = new WorldBlock();
            block.Statics.Add(new WorldStatic { Id = 1 });
            block.Statics.Add(new WorldStatic { Id = 2 });
            sample.WriteBlock(block);
            sample.WriteBlock(new WorldBlock { Bx = 1 });
            editor.Stamp(0, 1, 1, 0, 1, 0);
            editor.SetHue(0, 1, 1, 0, 1, 2);
            editor.Erase(0, 1, 1, 0, 1);
            editor.Altitude(0, 1, 1, 1);
            var stroke = new WorldBrush.StrokePlan(new WorldBrush.CellEdit[]
            {
                new(0, 0, WorldBrush.EditKind.Material, 1, 0),
                new(1, 1, WorldBrush.EditKind.Height, 0, 2),
                new(2, 2, WorldBrush.EditKind.Add, 1, 0),
                new(2, 2, WorldBrush.EditKind.Hue, 1, 0),
                new(8, 0, WorldBrush.EditKind.Erase, 0, 0),
                new(8, 1, WorldBrush.EditKind.Material, 2, 0),
            }, 0, "", 1, -128, 127);
            stroke.Apply(editor, 0, "brush");
            editor.Undo();
            editor.Redo();
            ForBlocks(8, i => Encode(ParseBlock(sample.BlockText(0, i % 2, 0))));
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    /// <summary>Each block file's text, in the order asked; null where the project does not replace the block.</summary>
    internal string[] BlockTexts(int facet, IReadOnlyList<(int Bx, int By)> blocks)
    {
        var texts = new string[blocks.Count];
        // CheckEdit has reconciled this read set under the exclusive handle. Reuse the
        // exact applied text. ReplaceBlocks still checks the write set against the files.
        if (_overlays.TryGetValue(facet, out var scratch) && scratch.Applied)
        {
            for (int i = 0; i < blocks.Count; i++)
                texts[i] = scratch.Text.GetValueOrDefault(blocks[i].Bx * scratch.Height + blocks[i].By);
        }
        else ForBlocks(texts.Length, i => texts[i] = BlockText(facet, blocks[i].Bx, blocks[i].By));
        return texts;
    }

    private string BlockJournal => Path.Combine(_root, ".block-transaction.json");

    /// <summary>Every block the project replaces on a facet.</summary>
    public List<WorldBlock> Blocks(int facet) => Blocks(facet, null, 0);

    private List<WorldBlock> Blocks(int facet, Dictionary<int, string> shown, int height)
    {
        var list = new List<WorldBlock>();
        Dictionary<string, string> waiting = Unpublished(facet, out var lease);
        using (lease)
        {
            string dir = BlockDir(facet);
            var files = new SortedSet<string>(waiting.Keys, StringComparer.Ordinal);
            if (Directory.Exists(dir))
            {
                files.UnionWith(Directory.GetFiles(dir, "*.json"));
            }

            foreach (string f in files)
            {
                if (!waiting.TryGetValue(f, out string text)) text = File.ReadAllText(f);
                if (text == null) continue;
                var block = ParseBlock(text);
                if (shown != null) shown[block.Bx * height + block.By] = text;
                list.Add(block);
            }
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

        return Capture(maps.GetIndex(facet, bx, by), facet, bx, by);
    }

    internal WorldBlock CaptureInstall(MapLoader maps, int facet, int bx, int by) =>
        _originals.TryGetValue((facet, bx * maps.MapBlocksSize[facet, 1] + by), out var original)
            ? Capture(original, facet, bx, by) : Capture(maps, facet, bx, by);

    private static WorldBlock Capture(IndexMap im, int facet, int bx, int by)
    {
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
        Dictionary<string, string> waiting = Unpublished(facet, out var handle);
        using var lease = handle;
        string dir = BlockDir(facet);
        var files = new HashSet<string>(StringComparer.Ordinal);
        if (Directory.Exists(dir))
        {
            files.UnionWith(Directory.EnumerateFiles(dir, "*.json"));
        }

        foreach (var (path, text) in waiting)
        {
            if (text == null) files.Remove(path);
            else files.Add(path);
        }

        foreach (string f in files)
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
    public List<int> Apply(MapLoader maps, int facet) => Apply(maps, facet, out _);

    internal List<int> Apply(MapLoader maps, int facet, out int applied)
    {
        if (maps.BlockData[facet] == null)
        {
            maps.LoadMap(facet);
        }

        int height = maps.MapBlocksSize[facet, 1];
        var blocks = new Dictionary<int, byte[]>();
        var shown = new Dictionary<int, string>();
        foreach (WorldBlock b in Blocks(facet, shown, height))
        {
            blocks[b.Bx * height + b.By] = Encode(b);
        }

        // A new file each time, as the old one stays mapped until its reader
        // is disposed below.
        Scratch next = NewScratch(facet, blocks);
        next.Text = shown;
        next.Height = height;
        var changed = new List<int>();

        var beside = new HashSet<int>();
        // Restore blocks the project dropped, before the old reader goes.
        foreach (var ((f, number), original) in _originals.ToList())
        {
            if (f == facet && !blocks.ContainsKey(number))
            {
                AddBeside(beside, maps, facet, number, Heights(maps.BlockData[facet][number]), Heights(original));
                maps.BlockData[facet][number] = original;
                _originals.Remove((f, number));
                changed.Add(number);
            }
        }

        foreach (int number in blocks.Keys)
        {
            sbyte[] before = Heights(maps.BlockData[facet][number]);
            Point(maps, facet, number, next);
            AddBeside(beside, maps, facet, number, before, Heights(maps.BlockData[facet][number]));
            changed.Add(number);
        }

        if (_overlays.TryGetValue(facet, out Scratch old))
        {
            old.Dispose();
        }

        _overlays[facet] = next;
        applied = changed.Count;
        beside.ExceptWith(changed);
        changed.AddRange(beside);
        return changed;
    }

    /// <summary>
    /// Lays only the blocks an edit changed over the map, where
    /// <see cref="Apply(MapLoader, int)"/> reads the whole project again (as
    /// this does too while the facet is not applied). Returns the block numbers
    /// to reload: the changed ones, and any blocks beside them whose
    /// land shades against a height that changed.
    /// </summary>
    public List<int> Apply(MapLoader maps, int facet, IEnumerable<(int Bx, int By)> edited) =>
        Apply(maps, facet, edited, out _);

    // Called with the writer lease pinned. A brush can sample across any edge or corner.
    // After a foreign publication compare a block once, including negative (install) entries.
    internal List<(int, int)> StaleBlocks(MapLoader maps, int facet, IEnumerable<(int, int)> reads)
    {
        var scratch = _overlays[facet];
        if (scratch.Checked == null) return null;
        int height = maps.MapBlocksSize[facet, 1], width = maps.MapBlocksSize[facet, 0];
        HashSet<(int, int)> stale = null;
        foreach (var (bx, by) in reads)
        for (int x = bx - 1; x <= bx + 1; x++)
        for (int y = by - 1; y <= by + 1; y++)
        {
            if ((uint)x >= width || (uint)y >= height) continue;
            int number = x * height + y;
            if (scratch.Checked.Contains(number)) continue;
            if (scratch.Text.GetValueOrDefault(number) != BlockText(facet, x, y))
                (stale ??= new()).Add((x, y));
            else scratch.Checked.Add(number);
        }
        return stale?.ToList();
    }

    internal bool CanApplyEdit(MapLoader maps, int facet) =>
        _overlays.TryGetValue(facet, out Scratch s) && s.Applied && maps.BlockData[facet] != null;

    internal List<int> Apply(MapLoader maps, int facet, IEnumerable<(int Bx, int By)> edited, out int applied,
        BlockSnapshot[] prepared = null)
    {
        if (!_overlays.TryGetValue(facet, out Scratch s) || !s.Applied || maps.BlockData[facet] == null)
        {
            return Apply(maps, facet, out applied);
        }

        int height = maps.MapBlocksSize[facet, 1];
        var changed = new List<int>();
        var beside = new HashSet<int>();
        (int Bx, int By)[] blocks = edited as (int, int)[] ?? edited.ToArray();
        var texts = new string[blocks.Length];
        var encoded = new byte[blocks.Length][]; // null: the project does not replace the block
        ForBlocks(blocks.Length, i =>
        {
            string text = prepared == null ? BlockText(facet, blocks[i].Bx, blocks[i].By) : prepared[i].Text;
            texts[i] = text;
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
                s.Text.Remove(number);
            }
            else
            {
                s = Put(maps, facet, s, number, encoded[i]);
                s.Text[number] = texts[i];
            }

            changed.Add(number);
            AddBeside(beside, maps, facet, number, before, Heights(maps.BlockData[facet][number]));
        }

        beside.ExceptWith(changed);
        applied = changed.Count;
        foreach (int number in beside)
        {
            if (s.Blocks.ContainsKey(number)) applied++;
            changed.Add(number);
        }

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

    // The scratch file this many allocations ahead; the smoke check puts something in its way.
    internal string ScratchPath(int facet, int ahead) =>
        Path.Combine(_root, ".cache", $"overlay_map{facet}_{_session}_{_generation + ahead}.bin");

    private Scratch NewScratch(int facet, IReadOnlyDictionary<int, byte[]> blocks)
    {
        Directory.CreateDirectory(Path.Combine(_root, ".cache"));
        var s = new Scratch { File = ScratchPath(facet, 1) };
        _generation++;
        try
        {
            Fill(s, blocks);
        }
        catch
        {
            s.Dispose();
            throw;
        }

        return s;
    }

    private static void Fill(Scratch s, IReadOnlyDictionary<int, byte[]> blocks)
    {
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
    }

    internal Action<byte[]> ScratchRead; // let the smoke check simulate a stale mapped view

    private bool VisibleToReader(Scratch s, byte[] bytes)
    {
        // A mapped view need not see a separate WriteFile immediately on Windows.
        // Check the same reader Chunk.Load uses before publishing the new address.
        byte[] copy = ArrayPool<byte>.Shared.Rent(bytes.Length);
        try
        {
            s.Reader.Seek(s.Used, SeekOrigin.Begin);
            var seen = copy.AsSpan(0, bytes.Length);
            s.Reader.Reader.BaseStream.ReadExactly(seen);
            ScratchRead?.Invoke(copy);
            return seen.SequenceEqual(bytes);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(copy);
        }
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
            if (VisibleToReader(s, bytes))
            {
                s.Blocks[number] = (s.Used, bytes);
                s.Used += bytes.Length;
                Point(maps, facet, number, s);
                return s;
            }
        }

        Dictionary<int, byte[]> blocks = s.Blocks.ToDictionary(p => p.Key, p => p.Value.Bytes);
        blocks[number] = bytes;
        Scratch next = NewScratch(facet, blocks);
        next.Text = s.Text;
        next.Height = s.Height;
        next.Checked = s.Checked;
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

    // Land reads the same neighbouring heights whether its own block comes
    // from the project or the install. Only ReloadBlocks looks up loaded chunks.
    private static void AddBeside(HashSet<int> beside, MapLoader maps, int facet, int number, sbyte[] before, sbyte[] after)
    {
        int width = maps.MapBlocksSize[facet, 0], height = maps.MapBlocksSize[facet, 1];
        int bx = number / height, by = number % height;
        for (int i = 0; i < 64; i++)
        {
            if (before[i] == after[i])
            {
                continue;
            }

            foreach (var (dx, dy) in StretchReads)
            {
                int nx = bx + ((i % 8 - dx) >> 3), ny = by + ((i / 8 - dy) >> 3);
                if ((nx != bx || ny != by) && nx >= 0 && nx < width && ny >= 0 && ny < height)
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
        // A failed writer must not keep the project or the tab open: its edits stay in the log.
        WaitForWriter();
        foreach (Scratch s in _overlays.Values)
        {
            s.Dispose();
        }

        _overlays.Clear();
    }

    /// <summary>Restores every facet before any scratch reader is disposed.</summary>
    public Dictionary<int, List<int>> RestoreAll(MapLoader maps)
    {
        WaitForWriter();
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
        var beside = new HashSet<int>();
        foreach (var ((f, number), original) in _originals.ToList())
        {
            if (f == facet && maps.BlockData[facet] != null)
            {
                AddBeside(beside, maps, facet, number, Heights(maps.BlockData[facet][number]), Heights(original));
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

        beside.ExceptWith(restored);
        restored.AddRange(beside);
        return restored;
    }
}
#endif
