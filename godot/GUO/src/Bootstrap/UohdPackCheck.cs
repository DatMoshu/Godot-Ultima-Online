// SPDX-License-Identifier: BSD-2-Clause
#if DEBUG
using System;
using System.IO;
using System.Text.Json.Nodes;
using GUO.Renderer.Uohd.Skeletal;
using Godot;
using GUO.Renderer.Uohd;

namespace GUO.Host;

/// <summary>Offline case "model-pack", see <see cref="WorldModels.CheckModelPack"/>. It needs no pack and no view.</summary>
internal static class UohdPackCheck
{
    internal static void Run()
    {
        string folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "guo-model-pack-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(folder);
        var wrong = WorldModels.CheckModelPack(folder);
        System.IO.Directory.Delete(folder, true);       // ours: it was made three lines up
        try { CheckSkinDetail(); }
        catch (InvalidDataException ex) { wrong.Add(ex.Message); }
        if (wrong.Count == 0) GD.Print("[UOHD] Model pack check passed.");
        else GD.PushError("[UOHD] Model pack check failed: " + string.Join("; ", wrong) + ".");
        Client.Game.GetTree().Quit(wrong.Count == 0 ? 0 : 1);
    }

    private static void CheckSkinDetail()
    {
        // Paint only the last texel to catch a truncated atlas or a wrong row stride.
        var pixels = new byte[512 * 512 * 4];
        pixels[^4] = pixels[^1] = 255;
        var atlas = new JsonObject
        {
            ["version"] = 3, ["body_sha256"] = "probe", ["width"] = 512, ["height"] = 512,
            ["rgba8"] = Convert.ToBase64String(pixels), ["uv16_le"] = Convert.ToBase64String(new byte[12])
        };
        int[] indices = { 0, 1, 2 };
        BodySkinDetail Read() => BodySkinDetail.Parse(atlas, "probe", 3, indices);
        var detail = Read();
        bool painted = false;
        var color = detail.Shade(Vector2.One, Colors.White, ref painted);
        if (!painted || !color.IsEqualApprox(Colors.Red))
            throw new InvalidDataException("Painted skin lost the last texel of its 512 atlas.");

        void Reject(int width, int height)
        {
            atlas["width"] = width;
            atlas["height"] = height;
            try { Read(); }
            catch (InvalidDataException) { return; }
            throw new InvalidDataException($"Accepted invalid skin dimensions {width} x {height}.");
        }
        // Keep byte counts correct so only the dimension guard can reject these inputs.
        Reject(256, 1024);
        atlas["rgba8"] = Convert.ToBase64String(new byte[384 * 2 * 4]);
        Reject(384, 2);
        atlas["version"] = 2;
        atlas["linear_gain8"] = Convert.ToBase64String(new byte[512 * 2]);
        Reject(512, 2);
    }
}
#endif
