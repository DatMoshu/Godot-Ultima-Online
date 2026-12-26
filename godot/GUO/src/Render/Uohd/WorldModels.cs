// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Uohd.Props;
using Godot;
using GUO.Configuration;
using GUO.Game.WorldModels;
using Uohd.WorldModels;

namespace GUO.Renderer.Uohd;

// The shared collision reader deliberately discards UVs, normals and atlas page IDs.
// Use ClassicUO's visual reader on the same pack, without changing collision state.
internal sealed partial class WorldModels : IDisposable
{
    private readonly Dictionary<ushort, WorldModelPack.Graphic> _graphics = new();
    private readonly Dictionary<(ushort Page, bool Low), ImageTexture> _pages = new();
    private readonly Dictionary<Texture2D, Bitmap> _alpha = new();
    private readonly Dictionary<Texture2D, ImageTexture> _coverage = new();
    private readonly List<(ushort Page, bool Low)> _unused = new();
    private WorldModelPack _pack;
    private PropCategories _categories;
    private readonly string _directory = UohdAssets.WorldModels;

    // The pack and its pages are read and decoded on workers, so neither opening the view nor walking
    // into a new street stalls a frame. Until they arrive the original art stands in.
    private sealed record Loaded(WorldModelPack Pack, PropCategories Categories);
    private sealed record Decoded(Image Page, Image Coverage, Bitmap Mask);
    private Task<Loaded> _loading;
    private readonly Dictionary<(ushort Page, bool Low), Task<Decoded>> _decoding = new();
    private bool _arrived;

    /// <summary>Set by the offline fixture, whose checks look at the first frame.</summary>
    internal static bool Synchronous { get; set; }

    /// <summary>True while the pack itself is still being read.</summary>
    internal bool Loading => _loading != null;

    /// <summary>Set when a lookup fell back to the original art only because its page is not decoded yet.</summary>
    internal bool Waited { get; set; }

    internal WorldModels()
    {
        string path = Path.Combine(_directory, "models.bin");
        if (!File.Exists(path)) return; // UohdAssets.Report already said so
        UohdAssets.Retry(UohdAssets.WorldModelsName);
        _loading = Synchronous ? Task.FromResult(Try(() => Read(path))) : Task.Run(() => Read(path));
        if (Synchronous) Poll();
    }

    private static T Try<T>(Func<T> read) where T : class
    {
        try { return read(); }
        catch (Exception ex) when (Expected(ex)) { Warn(ex); return null; }
    }

    private static bool Expected(Exception ex) => ex is IOException or InvalidDataException or UnauthorizedAccessException
        or JsonException or KeyNotFoundException or FormatException or InvalidOperationException or OverflowException;

    private static void Warn(Exception ex) => UohdAssets.Reject(UohdAssets.WorldModelsName, $"using original art. {ex.Message}");

    private static Loaded Read(string path)
    {
        UohdAssets.CheckSize(path, 1L << 30);
        using var stream = new BufferedStream(File.OpenRead(path), 65536);
        var pack = WorldModelPack.Load(stream);
        PropCategories categories = null;
        string list = Path.Combine(Path.GetDirectoryName(path), "categories.json");
        if (File.Exists(list))
        {
            using var metadata = File.OpenRead(list);
            stream.Position = 0;
            categories = PropCategories.Load(metadata, stream, pack.Graphics.Select(g => g.Id));
        }
        return new Loaded(pack, categories);
    }

#if DEBUG
    /// <summary>For the offline cases: whether a pack models any roof tile.</summary>
    internal static bool HasRoofs(string path) => Try(() => Read(path))?.Pack.Graphics.Any(g =>
        Client.Game.UO.FileManager.TileData.StaticData[g.Id].IsRoof) == true;
#endif

    /// <summary>
    ///     Takes in what the workers finished, on the main thread. True when batches built on stand-in art
    ///     should be rebuilt: the pack arrived, or the last of the pages asked for did.
    /// </summary>
    internal bool Poll()
    {
        bool shaped = _loading == null && PollShapes();
        return PollPack() || shaped;
    }

    private bool PollPack()
    {
        if (_loading is { IsCompleted: true } loading)
        {
            _loading = null;
            if (loading.Exception?.GetBaseException() is { } failure) Warn(failure);
            else if (loading.Result is { } loaded)
            {
                (_pack, _categories) = (loaded.Pack, loaded.Categories);
                foreach (var g in _pack.Graphics)
                    if (g.IndexCount > 0 && g.IndexCount % 3 == 0) _graphics.Add(g.Id, g);
                GD.Print($"[UOHD] {_graphics.Count} world graphics from {_directory}");
            }
            return true;
        }
        if (_decoding.Count == 0) return false;
        foreach (var (key, task) in _decoding)
        {
            if (!task.IsCompleted) continue;
            _decoding.Remove(key);
            _arrived = true;
            if (task.Exception?.GetBaseException() is { } failure) Warn(failure);
            _pages[key] = task.IsCompletedSuccessfully ? Accept(task.Result) : null;
        }
        if (_decoding.Count != 0 || !_arrived) return false;
        _arrived = false;
        return true;
    }

    private ImageTexture Accept(Decoded decoded)
    {
        if (decoded == null) return null;
        using (decoded.Page)
        using (decoded.Coverage)
        {
            var page = ImageTexture.CreateFromImage(decoded.Page);
            if (decoded.Coverage != null) _coverage.Add(page, ImageTexture.CreateFromImage(decoded.Coverage));
            _alpha.Add(page, decoded.Mask);
            return page;
        }
    }

    internal bool Enabled(ushort id, bool world, bool props) => _graphics.ContainsKey(id)
        ? _categories?.Enabled(id, world, props) ?? world
        : world && _loading == null && TryShape(id, out _);

    internal Bitmap Mask(Texture2D page) => _alpha.GetValueOrDefault(page);
    internal Texture2D Coverage(Texture2D page) => _coverage.GetValueOrDefault(page);

    // Some backends upload DXT1 as RGB, losing the cutout bit. Keep the
    // original colour blocks and extract coverage into a black/white BC1
    // texture with the same mip chain. Both endpoints are opaque in RGB
    // and RGBA decoders. This also preserves genuinely black roof details.
    private static Image CoverageOf(Image image)
    {
        byte[] data = image.GetData();
        bool cutout = false;
        for (int i = 0; i < data.Length; i += 8)
        {
            var block = data.AsSpan(i, 8);
            uint endpoints = BinaryPrimitives.ReadUInt32LittleEndian(block);
            uint indices = BinaryPrimitives.ReadUInt32LittleEndian(block[4..]);
            // Index 3 means transparent only in three-colour mode. Map
            // these pixels to index 1 (black) and the others to 0 (white).
            uint holes = (endpoints & 0xffff) <= (endpoints >> 16)
                ? indices & (indices >> 1) & 0x55555555u : 0;
            cutout |= holes != 0;
            BinaryPrimitives.WriteUInt32LittleEndian(block, 0x0000ffff);
            BinaryPrimitives.WriteUInt32LittleEndian(block[4..], holes);
        }
        return cutout ? Image.CreateFromData(image.GetWidth(), image.GetHeight(), true, Image.Format.Dxt1, data) : null;
    }

    // Runs on a worker: only Image and Bitmap work, no textures.
    private static Decoded Decode(string stem, bool low)
    {
        string full = stem + ".png", small = stem + "_lo.png", packed = stem + ".dds";
        // Use the same full-resolution BC1 chain as ClassicUO. The CPU
        // picker needs only an uncompressed copy of its first level.
        if (!low && File.Exists(packed))
        {
            var page = new Image();
            if (page.LoadDdsFromBuffer(UohdAssets.ReadImage(packed)) == Error.Ok
                && page.GetFormat() == Image.Format.Dxt1 && page.HasMipmaps())
            {
                using var plain = (Image)page.Duplicate();
                plain.ClearMipmaps();
                if (plain.Decompress() == Error.Ok) return new Decoded(page, CoverageOf(page), MaskOf(plain));
            }
            page.Dispose();
        }
        string path = low || !File.Exists(full) ? small : full;
        if (!File.Exists(path)) throw new FileNotFoundException($"No page {Path.GetFileName(stem)} in {Path.GetDirectoryName(stem)}.");
        var image = new Image();
        if (image.LoadPngFromBuffer(UohdAssets.ReadImage(path)) != Error.Ok) throw new InvalidDataException($"Cannot read {path}.");
        var mask = MaskOf(image);
        image.GenerateMipmaps();
        return new Decoded(image, null, mask);
    }

    private static Bitmap MaskOf(Image image)
    {
        var mask = new Bitmap();
        mask.CreateFromImageAlpha(image, .5f);
        return mask;
    }

    // The roof solver needs local triangles for nearby walls and roofs,
    // independently of whether their texture page has been uploaded yet.
    private readonly Dictionary<ushort, WorldModel> _geometry = new();

    internal bool TryGeometry(ushort id, out WorldModel model)
    {
        if (_geometry.TryGetValue(id, out model)) return true;
        if (!_graphics.TryGetValue(id, out var graphic)) return _loading == null && TryShape(id, out model);
        _geometry[id] = model = WorldModel.FromPack(_pack, graphic);
        return true;
    }

    private readonly Dictionary<ushort, SeatBounds> _seats = new();

    internal SeatBounds Seat(ushort id)
    {
        if (_seats.TryGetValue(id, out var bounds)) return bounds;
        var samples = SeatSamples.Empty;
        if (_graphics.TryGetValue(id, out var g))
            for (int i = 0; i < g.VertexCount; i++)
            {
                ref readonly var vertex = ref _pack.Vertices[g.FirstVertex + i];
                float x = vertex.X, y = vertex.Y;
                for (int turn = 0; turn < g.QuarterTurns; turn++) (x, y) = (22 - y, x);
                samples = samples.Add(x, y, vertex.Z, vertex.NZ / 127f);
            }
        var seat = SurfaceSupport.ResolveSeat(samples);
        if (seat.HasModel && BroadTop(g, SurfaceSupport.SeatMinZ, SurfaceSupport.SeatMaxZ) is float height)
            seat = new SeatBounds(seat.MinSubX, seat.MaxSubX, seat.MinSubY, seat.MaxSubY, height,
                seat.CenterSubX, seat.CenterSubY, true);
        return _seats[id] = seat;
    }

    // FurnitureSittingBounds.BroadTop: ignore narrow rails and post caps.
    private float? BroadTop(WorldModelPack.Graphic g, float minZ, float maxZ)
    {
        var areas = new Dictionary<int, float>();
        WorldModelPack.Vertex Vertex(int i) => _pack.Vertices[g.FirstVertex + _pack.Indices[g.FirstIndex + i]];
        static Vector3 Point(WorldModelPack.Vertex v) => new(v.X, v.Y, v.Z);
        float largest = 0;
        for (int i = 0; i < g.IndexCount; i += 3)
        {
            var a = Vertex(i);
            var b = Vertex(i + 1);
            var c = Vertex(i + 2);
            if (a.NZ + b.NZ + c.NZ < .65f * 3 * 127) continue;
            float z = (a.Z + b.Z + c.Z) / 3;
            if (z < minZ || z > maxZ) continue;
            int bin = (int)MathF.Round(z * 4);
            float area = (Point(b) - Point(a)).Cross(Point(c) - Point(a)).Length() * .5f;
            areas[bin] = areas.GetValueOrDefault(bin) + area;
            largest = Math.Max(largest, areas[bin]);
        }
        int top = -1;
        foreach (var (bin, area) in areas)
            if (area >= .4f * largest) top = Math.Max(top, bin);
        return top < 0 ? null : top / 4f;
    }

    private readonly Dictionary<ushort, WorldView.MattressBounds> _mattresses = new();

    internal WorldView.MattressBounds Mattress(ushort id, WorldView.MattressBounds fallback)
    {
        if (_mattresses.TryGetValue(id, out var bounds)) return bounds;
        if (!_graphics.TryGetValue(id, out var g) || !TryGeometry(id, out var model)) return fallback;
        float maxX = float.MinValue, maxY = float.MinValue, sumZ = 0;
        int count = 0;
        foreach (ref readonly var v in model.Vertices.AsSpan())
        {
            if (v.Normal.Z < .65f || v.Position.Z is < 1.5f or > 12f) continue;
            maxX = Math.Max(maxX, v.Position.X - 11);
            maxY = Math.Max(maxY, v.Position.Y - 11);
            sumZ += v.Position.Z;
            count++;
        }
        return _mattresses[id] = count < 4 ? fallback :
            new(maxX, maxY, BroadTop(g, 1.5f, 12f) ?? sumZ / count, WorldModel.IsFourPoster(id) ? 2.5f : 0);
    }

    internal void RetireUnused(HashSet<Texture2D> live)
    {
        _unused.Clear();
        foreach (var pair in _pages)
            if (pair.Value != null && !live.Contains(pair.Value)) _unused.Add(pair.Key);
        foreach (var id in _unused)
        {
            _pages.Remove(id, out var page);
            ForgetSheet(id.Page);
            _alpha.Remove(page, out var mask);
            mask?.Dispose();
            if (_coverage.Remove(page, out var coverage)) coverage.Dispose();
            page.Dispose();
        }
    }

    internal bool TryGet(ushort id, bool low, out WorldModelPack.Graphic g, out ImageTexture page)
    {
        page = null;
        if (!_graphics.TryGetValue(id, out g)) return false;
        return TryPage(g.Page, low, out page);
    }

    internal bool TryPage(ushort number, bool low, out ImageTexture page)
    {
        if (number == WorldModelPlaster.GablePage)
        {
            // The plaster chart is procedural. Both resolutions use one copy.
            var plaster = (number, false);
            if (!_pages.TryGetValue(plaster, out page))
            {
                const int size = WorldModelPlaster.TextureSize;
                var pixels = new byte[size * size * 4];
                for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    var color = WorldModelPlaster.SurfaceColor(x / (size - 1f), y / (size - 1f));
                    int i = (y * size + x) * 4;
                    pixels[i] = color.R;
                    pixels[i + 1] = color.G;
                    pixels[i + 2] = color.B;
                    pixels[i + 3] = 255;
                }
                using var image = Image.CreateFromData(size, size, false, Image.Format.Rgba8, pixels);
                image.GenerateMipmaps();
                _pages[plaster] = page = ImageTexture.CreateFromImage(image);
            }
            return true;
        }

        if (number >= FirstSheet) return _pages.TryGetValue((number, false), out page);
        var key = (number, low);
        if (!_pages.TryGetValue(key, out page))
        {
            if (!_decoding.ContainsKey(key))
            {
                string stem = Path.Combine(_directory, $"page_{number:D3}");
                low &= File.Exists(stem + "_lo.png");
                if (Synchronous)
                {
                    _pages[key] = page = Accept(Try(() => Decode(stem, low)));
                    return page != null;
                }
                _decoding.Add(key, Task.Run(() => Decode(stem, low)));
            }
            Waited = true;
        }
        return page != null;
    }

    internal void Append(WorldSurface surface, in WorldModelPack.Graphic g, Vector3 at, Vector2 hue, Basis rotation, int steering)
    {
        if (WorldModel.IsFittedBed(g.Id) && TryGeometry(g.Id, out var bed))
        {
            Append(surface, bed, at, hue, rotation);
            return;
        }
        int start = surface.Count;
        for (int i = 0; i < g.VertexCount; i++)
        {
            ref readonly var v = ref _pack.Vertices[g.FirstVertex + i];
            float x = v.X, y = v.Y, nx = v.NX, ny = v.NY;
            for (int turn = 0; turn < g.QuarterTurns; turn++)
            {
                (x, y) = (22 - y, x);
                (nx, ny) = (-ny, nx);
            }
            // Rudder graphics share stationary hull faces with the blade.
            if (steering != 0 && v.Role == 15)
            {
                var pivot = g.Id switch
                {
                    0x3E4E => new Vector2(-11, 22.6875f), 0x3EBC => new Vector2(11, .6875f),
                    0x3E55 => new Vector2(-.6875f, 11), 0x3E63 => new Vector2(21.3125f, 11),
                    0x3E4B => new Vector2(11, -.6875f), 0x3EC4 => new Vector2(11, 21.3125f),
                    0x3E50 => new Vector2(22.6875f, 11), _ => new Vector2(.6875f, 11)
                };
                float angle = -Mathf.DegToRad(15) * steering / global::Uohd.Ships.ShipClientTrack.FullLock;
                var swung = pivot + (new Vector2(x, y) - pivot).Rotated(angle);
                var normal = new Vector2(nx, ny).Rotated(angle);
                (x, y, nx, ny) = (swung.X, swung.Y, normal.X, normal.Y);
            }
            var mode = hue;
            if ((v.Flags & 1) == 0) mode.Y += WorldSurface.SingleSided;
            surface.Vertex(at + new Vector3(.5f, 0, .5f) + rotation * new Vector3(x / 22 - .5f, v.Z * WorldView.Height, y / 22 - .5f),
                rotation * new Vector3(nx, v.NZ, ny).Normalized(), new Vector2(v.U, v.V), mode);
        }
        for (int i = 0; i < g.IndexCount; i++)
            surface.Index(start + _pack.Indices[g.FirstIndex + i]);
    }

    internal static void Append(WorldSurface surface, WorldModel model, Vector3 at, Vector2 hue, Basis? rotation = null)
    {
        int start = surface.Count;
        foreach (ref readonly var vertex in model.Vertices.AsSpan())
        {
            var mode = hue;
            if ((vertex.Flags & 1) == 0) mode.Y += WorldSurface.SingleSided;
            var p = vertex.Position;
            var n = vertex.Normal;
            var point = new Vector3(p.X / 22, p.Z * WorldView.Height, p.Y / 22);
            var normal = new Vector3(n.X, n.Z, n.Y);
            if (rotation is Basis r)
            {
                var center = new Vector3(.5f, 0, .5f);
                point = center + r * (point - center);
                normal = r * normal;
            }
            surface.Vertex(at + point, normal.Normalized(), new Vector2(vertex.UV.X, vertex.UV.Y), mode);
        }
        foreach (ushort index in model.Indices) surface.Index(start + index);
    }

    public void Dispose()
    {
        foreach (var page in _pages.Values) page?.Dispose();
        foreach (var mask in _alpha.Values) mask.Dispose();
        foreach (var coverage in _coverage.Values) coverage.Dispose();
        _coverage.Clear();
        _pages.Clear();
    }
}
