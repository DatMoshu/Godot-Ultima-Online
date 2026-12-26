// SPDX-License-Identifier: BSD-2-Clause
using System;
using Godot;
using GUO.Renderer;

namespace GUO.Host;

public partial class BatcherProbe
{
    // GUO_ATLAS_REGIONS (TextureAtlas.Regions.cs): only new sprites are sent, so
    // after every flush the page on the graphics card is read back and compared
    // with the page in memory, byte for byte.
    private void VerifyAtlasRegions()
    {
        RenderingDevice rd = RenderingServer.GetRenderingDevice();
        bool was = TextureAtlas.RegionUploads;

        try
        {
            TextureAtlas.RegionUploads = true;

            using (var small = new TextureAtlas(512, 512))
            {
                Texture2D page = small.AddSprite(new uint[] { 0xFFFFFFFF }, 1, 1, out _);
                CheckThat("atlas regions leave small pages to Godot", page is ImageTexture, "512 page");
            }

            if (rd == null)
            {
                using var fallback = new TextureAtlas(2048, 2048);
                Texture2D page = fallback.AddSprite(new uint[] { 0xFFFFFFFF }, 1, 1, out _);
                fallback.Flush();
                CheckThat("atlas regions fall back without a rendering device", page is ImageTexture, "whole pages");
                return;
            }

            var random = new Random(20261226);
            var atlas = new TextureAtlas(2048, 2048, "probe-regions");
            Texture2D first = atlas.AddSprite(Noise(random, 44, 44), 44, 44, out Compat.Rectangle tile);
            CheckThat("atlas regions make a device page", first is Texture2Drd && first.GetWidth() == 2048 && first.GetHeight() == 2048, "2048 page");
            CheckThat("atlas regions keep the page's metadata", TextureAtlas.TryGetMetadata(first, out var metadata)
                && metadata.Width == 2048 && metadata.Height == 2048 && metadata.Rid == first.GetRid(), "size and RID");

            long bytes = TextureAtlas.UploadedBytes, pages = TextureAtlas.PageUploads, parts = TextureAtlas.PartialUploads;
            atlas.Flush();
            CheckThat("one new tile sends one small sheet", TextureAtlas.UploadedBytes - bytes == 512 * 64 * 4, "128 KiB, not 16 MiB");
            CheckThat("a partial upload counts as a page upload", TextureAtlas.PageUploads - pages == 1
                && TextureAtlas.PartialUploads - parts == 1, "the UI cache watches this");
            CheckThat("a blank page is blank around its first tile", SamePage(first), "cleared page");
            // The gamepad overlay, the touch theme and the mannequin cut their art out of this.
            using (Image whole = first.GetImage())
            {
                CheckThat("a device page can be read as an image", whole != null && whole.GetFormat() == Image.Format.Rgba8
                    && TextureAtlas.TryGetPage(first, out Image kept, out _) && whole.GetData().AsSpan().SequenceEqual(kept.GetData()), "GetImage");
            }

            bytes = TextureAtlas.UploadedBytes;
            atlas.Flush();
            CheckThat("a clean flush sends nothing", TextureAtlas.UploadedBytes == bytes, "no new sprite");

            foreach ((string what, int count, int width, int height) in new[]
            {
                ("a few sprites", 7, 90, 120), ("an arrival", 300, 100, 260), ("more than one sheet", 700, 64, 64),
                ("thin sprites", 60, 3, 200), ("flat sprites", 40, 300, 2),
            })
            {
                Texture2D last = null;

                for (int i = 0; i < count; i++)
                {
                    int w = 1 + random.Next(width), h = 1 + random.Next(height);
                    Texture2D page = atlas.AddSprite(Noise(random, w, h), w, h, out _);

                    if (last != null && page != last)
                    {
                        atlas.Flush();
                        CheckThat($"atlas regions, {what}: the page that filled up", SamePage(last), "every byte");
                    }

                    last = page;
                }

                atlas.Flush();
                CheckThat($"atlas regions, {what}", SamePage(last), "every byte");
            }

            // Wider and taller than a piece of the sheet, and an odd size.
            Texture2D large = atlas.AddSprite(Noise(random, 1301, 703), 1301, 703, out _);
            atlas.Flush();
            CheckThat("atlas regions cut a large sprite", SamePage(large), "1301x703");

            // The minimap paints into its own gump: twice before one flush, the last one wins.
            TextureAtlas.TryWriteRegion(first, tile, Noise(random, 44, 44));
            uint[] final = Noise(random, 44, 44);
            TextureAtlas.TryWriteRegion(first, tile, final);
            TextureAtlas.FlushAll();
            var read = new uint[44 * 44];
            TextureAtlas.TryReadRegion(first, tile, read);
            CheckThat("atlas regions keep the order of writes", SamePage(first) && read.AsSpan().SequenceEqual(final), "painted twice");

            // A refused copy: the whole page is sent, and the next flush is partial again.
            Texture2D lost = atlas.AddSprite(Noise(random, 30, 30), 30, 30, out _);
            CheckThat("atlas regions can lose a page", TextureAtlas.LoseDevicePage(lost), "test hook");
            parts = TextureAtlas.PartialUploads;
            atlas.Flush();
            CheckThat("a refused copy sends the whole page", SamePage(lost) && TextureAtlas.PartialUploads == parts, "every byte");
            lost = atlas.AddSprite(Noise(random, 30, 30), 30, 30, out _);
            atlas.Flush();
            CheckThat("and the next flush is partial again", SamePage(lost) && TextureAtlas.PartialUploads == parts + 1, "every byte");

            // Freed with sprites still waiting: nothing may copy into it afterwards.
            using (var other = new TextureAtlas(2048, 2048, "probe-regions-other"))
            {
                atlas.AddSprite(Noise(random, 40, 40), 40, 40, out _);
                Texture2D kept = other.AddSprite(Noise(random, 50, 50), 50, 50, out _);
                Rid freed = ((Texture2Drd)first).TextureRdRid;
                atlas.Dispose();
                CheckThat("a disposed atlas frees its device pages", !rd.TextureIsValid(freed), "no leak");
                parts = TextureAtlas.PartialUploads;
                other.Flush();
                CheckThat("waiting sprites of a disposed atlas are dropped, others are sent",
                    SamePage(kept) && TextureAtlas.PartialUploads == parts + 1, "two atlases on one sheet");
            }

            // The least of three rounds: while it compiles, the runtime itself sometimes makes an array.
            long spent = long.MaxValue;
            for (int round = 0; round < 3 && spent != 0; round++)
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 1000; i++) TextureAtlas.FlushAll();
                spent = Math.Min(spent, GC.GetAllocatedBytesForCurrentThread() - before);
            }
            CheckThat("clean flushes allocate nothing", spent == 0, $"{spent} bytes in 1000 flushes");

            TextureAtlas.RegionUploads = false;
            using var off = new TextureAtlas(2048, 2048);
            CheckThat("GUO_ATLAS_REGIONS=0 keeps Godot's pages",
                off.AddSprite(new uint[] { 0xFFFFFFFF }, 1, 1, out _) is ImageTexture, "whole pages");
        }
        finally
        {
            TextureAtlas.RegionUploads = was;
        }
    }

    private static uint[] Noise(Random random, int width, int height)
    {
        var pixels = new uint[width * height];
        random.NextBytes(System.Runtime.InteropServices.MemoryMarshal.AsBytes(pixels.AsSpan()));
        return pixels;
    }

    private static bool SamePage(Texture2D page)
    {
        byte[] device = TextureAtlas.ReadDevicePage(page);
        return device != null && TextureAtlas.TryGetPage(page, out Image image, out _)
            && device.AsSpan().SequenceEqual(image.GetData());
    }
}
