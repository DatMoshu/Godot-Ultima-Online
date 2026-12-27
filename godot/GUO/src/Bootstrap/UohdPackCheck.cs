// SPDX-License-Identifier: BSD-2-Clause
#if DEBUG
using System;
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
        if (wrong.Count == 0) GD.Print("[UOHD] Model pack check passed.");
        else GD.PushError("[UOHD] Model pack check failed: " + string.Join("; ", wrong) + ".");
        Client.Game.GetTree().Quit(wrong.Count == 0 ? 0 : 1);
    }
}
#endif
