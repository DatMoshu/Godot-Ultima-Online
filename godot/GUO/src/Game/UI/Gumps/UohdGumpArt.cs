// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Godot;
using GUO.Assets;

namespace GUO.Game.UI.Gumps;

// PORT DEVIATION (GUO): use straight-alpha Godot textures for the ClassicUO controls.
internal static class UohdGumpArt
{
    private static readonly Dictionary<string, Texture2D> Textures = new();
    private static readonly Dictionary<Texture2D, BitArray> Masks = new();

    internal static Texture2D Load(string filename)
    {
        if (Textures.TryGetValue(filename, out var texture) && (texture == null || GodotObject.IsInstanceValid(texture)))
            return texture;
        using var stream = typeof(UohdGumpArt).Assembly.GetManifestResourceStream("uohd/" + Path.GetFileName(filename));
        if (stream == null) return Textures[filename] = null;
        var png = new byte[stream.Length];
        stream.ReadExactly(png);
        using var image = new Image();
        if (image.LoadPngFromBuffer(png) != Error.Ok) return Textures[filename] = null;
        image.Convert(Image.Format.Rgba8);
        if (filename == "Camera/camera_case.png")
        {
            var rgba = image.GetData();
            var gumps = Client.Game.UO.FileManager.Gumps;
            Overlay(rgba, image.GetWidth(), gumps.GetGump(5011), 133, 205, 0xFF080808);
            var crystal = gumps.GetGump(2152);
            Overlay(rgba, image.GetWidth(), crystal, 134, 95);
            Overlay(rgba, image.GetWidth(), crystal, 134, 317);
            Overlay(rgba, image.GetWidth(), crystal, 23, 206);
            Overlay(rgba, image.GetWidth(), crystal, 245, 206);
            image.SetData(image.GetWidth(), image.GetHeight(), false, Image.Format.Rgba8, rgba);
        }
        var mask = new BitArray(image.GetWidth() * image.GetHeight());
        byte[] data = image.GetData();
        for (int i = 0; i < mask.Length; i++) mask[i] = data[4 * i + 3] != 0;
        texture = ImageTexture.CreateFromImage(image);
        Masks[texture] = mask;
        return Textures[filename] = texture;
    }

    internal static BitArray Mask(Texture2D texture) => Masks[texture];

    private static void Overlay(byte[] rgba, int width, GumpInfo art, int cx, int cy, uint key = 0)
    {
        var pixels = MemoryMarshal.Cast<byte, uint>(rgba.AsSpan());
        int left = cx - art.Width / 2, top = cy - art.Height / 2;
        for (int y = Math.Max(0, -top); y < Math.Min(art.Height, pixels.Length / width - top); y++)
        for (int x = Math.Max(0, -left); x < Math.Min(art.Width, width - left); x++)
        {
            uint pixel = art.Pixels[y * art.Width + x];
            if (pixel != 0 && pixel != key) pixels[(top + y) * width + left + x] = pixel;
        }
    }
}
