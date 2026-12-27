// SPDX-License-Identifier: BSD-2-Clause
// PORT DEVIATION (GUO): not upstream's. Upstream sends each packed rectangle to
// its texture through FNA's SetDataPointerEXT. Godot's ImageTexture can only
// replace a whole page, so one new 44x44 tile sent 16 MiB again. Here a page is
// a texture of the rendering device. New sprites are gathered on a sheet, the
// sheet is sent once a flush, and the graphics card copies each sprite from it
// into its page.

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Godot;
using RD = Godot.RenderingDevice;

namespace GUO.Renderer;

public sealed partial class TextureAtlas
{
    /// <summary>
    /// Send only the new sprites. GUO_ATLAS_REGIONS=0 goes back to whole pages,
    /// as does a renderer without a rendering device (OpenGL, web, headless).
    /// Read when a page is made; the batcher probe flips it.
    /// </summary>
    internal static bool RegionUploads { get; set; } =
        System.Environment.GetEnvironmentVariable("GUO_ATLAS_REGIONS") != "0";

    /// <summary>Below this a whole page is as cheap as a part of one.</summary>
    private const int MinRegionPage = 1024;

    // A sprite larger than a piece is cut. Pieces stand on shelves of 16, 32,
    // 64, 128 and 256 rows, so little of the sheet is wasted.
    private const int SheetWidth = 512;
    private const int PieceRows = 256;
    private const int MinShelfRows = 16;
    private const int MinSheetRows = 64;
    private const int MaxSheetRows = 2048;

    /// <summary>Bytes sent to the graphics card for atlas pages, since start.</summary>
    internal static long UploadedBytes;

    /// <summary>Page uploads that sent only the new sprites, since start. <see cref="PageUploads"/> counts them as well.</summary>
    internal static long PartialUploads;

    private sealed class DevicePage
    {
        internal Rid Rid;
        internal long PendingBytes;

        /// <summary>A copy failed: send the whole page, whose image is always complete.</summary>
        internal bool Lost;
    }

    private readonly record struct SpriteCopy(DevicePage Page, int SheetX, int SheetY, int X, int Y, int Width, int Height);

    // Beside _pages, by index; null for a page Godot owns.
    private readonly List<DevicePage> _devicePages = new();

    private static readonly List<SpriteCopy> _copies = new();
    private static readonly Dictionary<int, Rid> _sheetTextures = new(); // by rows
    private static readonly Vector2I[] _shelves = NewShelves();
    private static uint[] _sheet = Array.Empty<uint>();
    private static int _sheetRows;

    /// <summary>
    /// A blank page the device can copy into, or null where that is not
    /// possible. The caller then makes an ordinary one.
    /// </summary>
    private Texture2D CreateDevicePage(out DevicePage page)
    {
        page = null;

        // The device may only be used on the render thread, which in GUO is the main thread.
        if (!RegionUploads || _width < MinRegionPage || _height < MinRegionPage
            || !RenderingServer.IsOnRenderThread()
            || RenderingServer.GetRenderingDevice() is not RD rd)
        {
            return null;
        }

        Rid rid = CreateDeviceTexture(rd, _width, _height);

        if (!rid.IsValid)
        {
            return null;
        }

        if (rd.TextureClear(rid, new Color(0, 0, 0, 0), 0, 1, 0, 1) != Error.Ok)
        {
            rd.FreeRid(rid);
            return null;
        }

        PageCreations++;
        page = new DevicePage { Rid = rid };
        return new Texture2Drd { TextureRdRid = rid };
    }

    private static Rid CreateDeviceTexture(RD rd, int width, int height)
    {
        const RD.TextureUsageBits usage = RD.TextureUsageBits.SamplingBit | RD.TextureUsageBits.CanUpdateBit
            | RD.TextureUsageBits.CanCopyToBit | RD.TextureUsageBits.CanCopyFromBit;

        if (!rd.TextureIsFormatSupportedForUsage(RD.DataFormat.R8G8B8A8Unorm, usage))
        {
            return default;
        }

        using var format = new RDTextureFormat
        {
            Format = RD.DataFormat.R8G8B8A8Unorm,
            Width = (uint)width, Height = (uint)height, Depth = 1,
            ArrayLayers = 1, Mipmaps = 1, TextureType = RD.TextureType.Type2D,
            Samples = RD.TextureSamples.Samples1, UsageBits = usage,
        };
        // Godot makes a view of each for a texture it wraps, as it does for its own.
        format.AddShareableFormat(RD.DataFormat.R8G8B8A8Unorm);
        format.AddShareableFormat(RD.DataFormat.R8G8B8A8Srgb);
        using var view = new RDTextureView();
        return rd.TextureCreate(format, view, new Godot.Collections.Array<byte[]>());
    }

    /// <summary>Puts new pixels of a page on the sheet. A page Godot owns is sent whole and needs none.</summary>
    private void Stage(int index, ReadOnlySpan<uint> pixels, int width, int height, int x, int y)
    {
        if (_devicePages[index] is not DevicePage page)
        {
            return;
        }

        page.PendingBytes += (long)width * height * 4;

        for (int top = 0; top < height; top += PieceRows)
        {
            for (int left = 0; left < width; left += SheetWidth)
            {
                int w = Math.Min(SheetWidth, width - left), h = Math.Min(PieceRows, height - top);
                Vector2I at = Place(w, h);

                for (int row = 0; row < h; row++)
                {
                    pixels.Slice((top + row) * width + left, w)
                        .CopyTo(_sheet.AsSpan((at.Y + row) * SheetWidth + at.X, w));
                }

                _copies.Add(new SpriteCopy(page, at.X, at.Y, x + left, y + top, w, h));
            }
        }
    }

    /// <summary>A free place on the sheet; a full sheet is sent first.</summary>
    private static Vector2I Place(int width, int height)
    {
        int shelf = 0, rows = MinShelfRows;

        while (rows < height)
        {
            rows *= 2;
            shelf++;
        }

        Vector2I at = _shelves[shelf];

        if (at.X + width > SheetWidth)
        {
            if (_sheetRows + rows > MaxSheetRows)
            {
                SendSheet();
            }

            at = new Vector2I(0, _sheetRows);
            _sheetRows += rows;

            if (_sheet.Length < _sheetRows * SheetWidth)
            {
                Array.Resize(ref _sheet, SheetTextureRows() * SheetWidth);
            }
        }

        _shelves[shelf] = new Vector2I(at.X + width, at.Y);
        return at;
    }

    private static Vector2I[] NewShelves()
    {
        var shelves = new Vector2I[5];
        Array.Fill(shelves, new Vector2I(SheetWidth, 0)); // full: the first piece opens one
        return shelves;
    }

    private static int SheetTextureRows()
    {
        int rows = MinSheetRows;

        while (rows < _sheetRows)
        {
            rows *= 2;
        }

        return rows;
    }

    /// <summary>
    /// Sends the sheet and lets the graphics card copy from it, in the order the
    /// sprites came: a later one may overwrite an earlier one. The device keeps
    /// its own copy of the pixels, so the sheet can be filled again at once.
    /// </summary>
    private static void SendSheet()
    {
        if (_copies.Count == 0)
        {
            return;
        }

        RD rd = RenderingServer.GetRenderingDevice();
        int rows = SheetTextureRows();

        if (!_sheetTextures.TryGetValue(rows, out Rid sheet))
        {
            sheet = CreateDeviceTexture(rd, SheetWidth, rows);
            _sheetTextures.Add(rows, sheet);
        }

        bool sent = sheet.IsValid && rd.TextureUpdate(sheet, 0,
            MemoryMarshal.AsBytes(_sheet.AsSpan(0, rows * SheetWidth))) == Error.Ok;

        foreach (SpriteCopy copy in _copies)
        {
            if (!sent || rd.TextureCopy(sheet, copy.Page.Rid, new Vector3(copy.SheetX, copy.SheetY, 0),
                    new Vector3(copy.X, copy.Y, 0), new Vector3(copy.Width, copy.Height, 1), 0, 0, 0, 0) != Error.Ok)
            {
                copy.Page.Lost = true;
            }
        }

        UploadedBytes += (long)rows * SheetWidth * 4;
        ClearSheet();
    }

    private static void ClearSheet()
    {
        _copies.Clear();
        _sheetRows = 0;
        Array.Fill(_shelves, new Vector2I(SheetWidth, 0));
    }

    /// <summary>Brings a page on the graphics card up to date and returns the bytes of it that were sent.</summary>
    private long Upload(int index)
    {
        Image image = _pages[index];
        long whole = PageBytes(image);

        if (_devicePages[index] is not DevicePage page)
        {
            ((ImageTexture)_textures[index]).Update(image);
            UploadedBytes += whole;
            return whole;
        }

        SendSheet(); // for all pages at once; the next page finds it empty
        long bytes = page.PendingBytes;
        page.PendingBytes = 0;

        if (page.Lost)
        {
            GUO.Utility.Logging.Log.Warn("atlas: the graphics card refused a copy; sent the whole page");
            page.Lost = false;
            RenderingServer.Texture2DUpdate(_textures[index].GetRid(), image, 0);
            UploadedBytes += whole;
            return whole;
        }

        PartialUploads++;
        return bytes;
    }

    private static long PageBytes(Image image) => (long)image.GetWidth() * image.GetHeight() * 4;

    /// <summary>
    /// The wrapper holds its own view of the page and must let go of it first:
    /// freeing the page takes the view with it.
    /// </summary>
    private void FreeDevicePage(int index)
    {
        if (_devicePages[index] is not DevicePage page)
        {
            return;
        }

        _copies.RemoveAll(copy => copy.Page == page);
        ((Texture2Drd)_textures[index]).TextureRdRid = default;
        RenderingServer.GetRenderingDevice()?.FreeRid(page.Rid);
        _devicePages[index] = null;
    }

    private static void DisposeSheets()
    {
        ClearSheet();

        foreach (Rid sheet in _sheetTextures.Values)
        {
            if (sheet.IsValid)
            {
                RenderingServer.GetRenderingDevice()?.FreeRid(sheet);
            }
        }

        _sheetTextures.Clear();
        _sheet = Array.Empty<uint>();
    }

    /// <summary>For the batcher probe: what the graphics card holds of a page, or null for a page Godot owns.</summary>
    internal static byte[] ReadDevicePage(Texture2D texture)
        => TryFindPage(texture, out TextureAtlas atlas, out int index) && atlas._devicePages[index] is DevicePage page
            ? RenderingServer.GetRenderingDevice().TextureGetData(page.Rid, 0)
            : null;

    /// <summary>For the batcher probe: makes the next flush behave as if a copy had failed.</summary>
    internal static bool LoseDevicePage(Texture2D texture)
    {
        if (!TryFindPage(texture, out TextureAtlas atlas, out int index) || atlas._devicePages[index] is not DevicePage page)
        {
            return false;
        }

        return page.Lost = true;
    }
}
