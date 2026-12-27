// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Godot;
using Uohd.WorldModels;

namespace GUO.Renderer.Uohd;

// Padded cells keep mip filtering on one material at the edge of a tile.
// Upload a page once per gather, including when the player enters new terrain.
internal sealed class TerrainAtlas : IDisposable
{
    private const int Size = 1024;
    private sealed class Page
    {
        public readonly byte[] Pixels = new byte[Size * Size * 4];
        public readonly ImageTexture Texture = new();
        public int Next;
        public bool Dirty;
    }

    private readonly List<Page> _pages = new();
    private readonly Dictionary<int, SpriteInfo> _tiles = new();
    private Page _diamonds, _squares;

    private uint[] _rock;
    private bool _smooth;

    /// <summary>The filtered look instead of the player's own texels. A change starts the atlas again.</summary>
    internal bool Smooth
    {
        set
        {
            if (_smooth == value) return;
            _smooth = value;
            Dispose();
            _pages.Clear();
            _tiles.Clear();
            (_diamonds, _squares, _rock) = (null, null, null);
        }
    }

    internal SpriteInfo Get(ushort graphic, bool slope, bool flatArt, int x, int y)
    {
        if (!flatArt && (graphic == 0x244 || slope && graphic is >= 0x24a and <= 0x259 or >= 0x262 and <= 0x266))
            graphic = 0x25a;
        var files = Client.Game.UO.FileManager;
        ushort id = files.TileData.LandData[graphic].TexID;
        if (!flatArt && id != 0)
        {
            // Keep the sixteen corner phases separate from normal texmaps
            // and the flat-art keys in the second 64K range. The phases blend
            // the rock with itself, so they belong to the filtered look.
            bool rock = graphic == 0x25a && _smooth;
            int material = rock ? id + ((TerrainPixels.Phase(x, y) + 2) << 16) : id;
            if (!_tiles.TryGetValue(material, out var square))
            {
                var pixels = rock ? _rock ??= Reconstruct(id) : Reconstruct(id);
                if (pixels != null)
                {
                    if (rock) pixels = TerrainPixels.RockTile(pixels, x, y, Lerp);
                    square = Add(ref _squares, pixels, false);
                }
                _tiles[material] = square;
            }
            if (square.Texture != null) return square;
        }
        int key = flatArt ? 65536 + graphic : ~graphic;
        if (_tiles.TryGetValue(key, out var tile)) return tile;
        var art = files.Arts.GetArt(graphic);
        if (art.Width == 44 && art.Height == 44 && art.Pixels.Length == 44 * 44)
            tile = Add(ref _diamonds, art.Pixels, true, flatArt);
        return _tiles[key] = tile;
    }

    private static uint Lerp(uint a, uint b, float weight)
    {
        uint Channel(int shift) => (uint)Mathf.Lerp((a >> shift) & 255, (b >> shift) & 255, weight) << shift;
        return 0xff000000u | Channel(0) | Channel(8) | Channel(16);
    }

    private uint[] Reconstruct(ushort id)
    {
        var tex = Client.Game.UO.FileManager.Texmaps.GetTexmap(id);
        if (tex.Pixels.IsEmpty) return null;
        if (!_smooth)
        {
            // GUO's default: the player's own texels, each repeated to fill the cell. The reconstruction
            // below rounds edges and adds grain, and is most of the time it takes to open a 3D view.
            var plain = new uint[128 * 128];
            for (int y = 0; y < 128; y++)
            for (int x = 0; x < 128; x++)
                plain[y * 128 + x] = tex.Pixels[y * tex.Height / 128 * tex.Width + x * tex.Width / 128] | 0xff000000u;
            return plain;
        }
        var high = TerrainPixels.Reconstruct(id, tex.Pixels, tex.Width, tex.Height);
        // Match WorldModelMipmaps.Downsample for an opaque 2x2 block.
        // Average each channel in isolation, rounding to the nearest byte.
        var tile = new uint[128 * 128];
        for (int y = 0; y < 128; y++)
        for (int x = 0; x < 128; x++)
        {
            int i = y * 512 + x * 2;
            uint a = high[i], b = high[i + 1], c = high[i + 256], d = high[i + 257];
            uint Average(int shift) => ((((a >> shift) & 255) + ((b >> shift) & 255)
                + ((c >> shift) & 255) + ((d >> shift) & 255) + 2) / 4) << shift;
            tile[y * 128 + x] = 0xff000000u | Average(0) | Average(8) | Average(16);
        }
        return tile;
    }

    private SpriteInfo Add(ref Page page, ReadOnlySpan<uint> pixels, bool diamond, bool flatArt = false)
    {
        int side = flatArt ? 44 : diamond ? 32 : 128;
        int cell = diamond ? 64 : 256, pad = (cell - side) / 2, across = Size / cell;
        if (page == null || page.Next == across * across) _pages.Add(page = new Page());
        int left = (page.Next % across) * cell, top = (page.Next / across) * cell;
        page.Next++;
        page.Dirty = true;
        Span<uint> target = MemoryMarshal.Cast<byte, uint>(page.Pixels.AsSpan());
        for (int y = 0; y < cell; y++)
        for (int x = 0; x < cell; x++)
        {
            int u = Math.Clamp(x - pad, 0, side - 1), v = Math.Clamp(y - pad, 0, side - 1);
            // In the default parallel views use the original diamond at one texel per
            // screen pixel. Extend the two sloping edges into the filtering gutter.
            int inset = Math.Max(0, Math.Max(21 - v, v - 22));
            uint color = flatArt ? pixels[v * 44 + Math.Clamp(u, inset, 43 - inset)] :
                diamond ? Diamond(pixels, u, v) : pixels[v * side + u];
            target[(top + y) * Size + left + x] = color | 0xff000000u;
        }
        return new SpriteInfo { Texture = page.Texture, UV = new(left + pad, top + pad, side, side) };
    }

    private static uint Diamond(ReadOnlySpan<uint> pixels, int u, int v)
    {
        float x = 22 + (u - v) * (22f / 32), y = (u + v + 1) * (22f / 32);
        for (int step = 0; step < 6; step++)
        {
            uint pixel = pixels[(int)y * 44 + (int)x];
            if (pixel >> 24 != 0) return pixel;
            x += MathF.Sign(22 - x);
            y += MathF.Sign(22 - y);
        }
        return 0xff567669;
    }

    internal void Flush()
    {
        foreach (var page in _pages)
        {
            if (!page.Dirty) continue;
            using var image = Image.CreateFromData(Size, Size, false, Image.Format.Rgba8, page.Pixels);
            image.GenerateMipmaps();
            page.Texture.SetImage(image);
            page.Dirty = false;
        }
    }

    public void Dispose()
    {
        foreach (var page in _pages) page.Texture.Dispose();
    }

    internal const float InverseSize = 1f / Size;
}
