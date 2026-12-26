// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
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
    private readonly WorldModelPack _pack;
    private readonly PropCategories _categories;
    private readonly string _directory;

    internal WorldModels()
    {
        var search = WorldModelLoader.Resolve(System.Environment.GetEnvironmentVariable("UOHD_WORLD_MODELS_DIRECTORY"),
            Settings.GlobalSettings.UltimaOnlineDirectory, false, null);
        if (!search.Ready) return;
        try
        {
            _directory = Path.GetDirectoryName(search.Path);
            using var stream = new BufferedStream(File.OpenRead(search.Path), 65536);
            _pack = WorldModelPack.Load(stream);
            string categories = Path.Combine(_directory, "categories.json");
            if (File.Exists(categories))
            {
                using var metadata = File.OpenRead(categories);
                stream.Position = 0;
                _categories = PropCategories.Load(metadata, stream, _pack.Graphics.Select(g => g.Id));
            }
            foreach (var g in _pack.Graphics)
                if (g.IndexCount > 0 && g.IndexCount % 3 == 0) _graphics.Add(g.Id, g);
            GD.Print($"[UOHD] {_graphics.Count} world graphics from {search.Path}");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
            or JsonException or KeyNotFoundException or FormatException or InvalidOperationException)
        {
            GD.PushWarning($"[UOHD] Using original art. {ex.Message}");
        }
    }

    internal bool Enabled(ushort id, bool world, bool props) => _graphics.ContainsKey(id)
        && (_categories?.Enabled(id, world, props) ?? world);

    internal Bitmap Mask(Texture2D page) => _alpha.GetValueOrDefault(page);
    internal Texture2D Coverage(Texture2D page) => _coverage.GetValueOrDefault(page);

    // Some backends upload DXT1 as RGB, losing the cutout bit. Keep the
    // original colour blocks and extract coverage into a black/white BC1
    // texture with the same mip chain. Both endpoints are opaque in RGB
    // and RGBA decoders. This also preserves genuinely black roof details.
    private void AddCoverage(ImageTexture page, Image image)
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
        if (!cutout) return;
        using var mask = Image.CreateFromData(image.GetWidth(), image.GetHeight(), true, Image.Format.Dxt1, data);
        _coverage.Add(page, ImageTexture.CreateFromImage(mask));
    }

    // The roof solver needs local triangles for nearby walls and roofs,
    // independently of whether their texture page has been uploaded yet.
    private readonly Dictionary<ushort, WorldModel> _geometry = new();

    internal bool TryGeometry(ushort id, out WorldModel model)
    {
        if (_geometry.TryGetValue(id, out model)) return true;
        if (!_graphics.TryGetValue(id, out var graphic)) return false;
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

        var key = (number, low);
        if (!_pages.TryGetValue(key, out page))
        {
            string stem = Path.Combine(_directory, $"page_{number:D3}");
            low &= File.Exists(stem + "_lo.png");
            string path = low || !File.Exists(stem + ".png") ? stem + "_lo.png" : stem + ".png";
            using var image = new Image();
            // Use the same full-resolution BC1 chain as ClassicUO. The CPU
            // picker needs only an uncompressed copy of its first level.
            if (!low && File.Exists(stem + ".dds") && image.LoadDdsFromBuffer(File.ReadAllBytes(stem + ".dds")) == Error.Ok
                && image.GetFormat() == Image.Format.Dxt1 && image.HasMipmaps())
            {
                page = ImageTexture.CreateFromImage(image);
                AddCoverage(page, image);
                image.ClearMipmaps();
                if (image.Decompress() != Error.Ok)
                {
                    if (_coverage.Remove(page, out var coverage)) coverage.Dispose();
                    page.Dispose();
                    page = null;
                }
            }
            if (page != null || File.Exists(path) && image.Load(path) == Error.Ok)
            {
                var mask = new Bitmap();
                mask.CreateFromImageAlpha(image, .5f);
                if (page == null)
                {
                    image.GenerateMipmaps();
                    page = ImageTexture.CreateFromImage(image);
                }
                _alpha.Add(page, mask);
            }
            else
                GD.PushWarning($"[UOHD] Cannot read {path}. Using original art for this page.");
            _pages.Add(key, page);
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
