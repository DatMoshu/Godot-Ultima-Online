// SPDX-License-Identifier: BSD-2-Clause
#if DEBUG
using Godot;
using GUO.Renderer.Uohd;

namespace GUO.Host;

/// <summary>Offline case "late-shapes", see <see cref="WorldModels.CheckLateShapes"/>. It needs no view of its own.</summary>
internal static class UohdShapeCheck
{
    internal static void Run()
    {
        var wrong = WorldModels.CheckLateShapes();
        if (wrong.Count == 0) GD.Print("[UOHD] Shape check passed.");
        else GD.PushError("[UOHD] Shape check failed: " + string.Join("; ", wrong) + ".");
        Client.Game.GetTree().Quit(wrong.Count == 0 ? 0 : 1);
    }
}
#endif
