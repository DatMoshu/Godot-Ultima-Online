// SPDX-License-Identifier: BSD-2-Clause
using System;
using Godot;
using GUO.Renderer;

namespace GUO;

// GUO_CACHE_UI_PASS: the interface's last picture is shown again while nothing in it has changed.
internal sealed partial class GameController
{
    /// <summary>For the perf probe: frames that showed the last picture again, and what the others drew it for.</summary>
    internal static long UiPassesReused, UiDrawnForItems, UiDrawnForCommands, UiDrawnForTextures;
    internal static long UiReuseChecks, UiReuseMismatches;

    // GUO_CACHE_UI_PASS_VERIFY=N: every Nth time the interface is drawn anyway and compared with the picture kept.
    private static readonly int UiVerifyEvery =
        int.TryParse(System.Environment.GetEnvironmentVariable("GUO_CACHE_UI_PASS_VERIFY"), out int every) ? every : 0;

    private int _uiRecordedAtFrame = -1;

    /// <summary>
    /// Godot draws nothing while no window can show it (minimised), yet the client goes on. A change
    /// recorded then is not in the picture, even if the next frame changes nothing more.
    /// </summary>
    private bool LastUiPictureWasDrawn => Engine.GetFramesDrawn() != _uiRecordedAtFrame;

    private static void CountUiPass(bool reused, bool items, bool commands, bool textures)
    {
        if (reused) UiPassesReused++;
        if (items) UiDrawnForItems++;
        if (commands) UiDrawnForCommands++;
        if (textures) UiDrawnForTextures++;
    }

    private bool VerifyUiReuse(RenderTarget2D target)
    {
        if (UiVerifyEvery <= 0 || UiPassesReused % UiVerifyEvery != 0) return false;
        byte[] kept;
        using (Image image = target.Texture.GetImage()) kept = image.GetData();
        void Compare()
        {
            RenderingServer.FramePostDraw -= Compare;
            if (target.IsDisposed) return;
            using Image image = target.Texture.GetImage();
            byte[] drawn = image.GetData();
            UiReuseChecks++;
            if (kept.AsSpan().SequenceEqual(drawn)) return;
            UiReuseMismatches++;
            int first = kept.Length == drawn.Length ? kept.AsSpan().CommonPrefixLength(drawn) / 4 : -1;
            GD.PrintErr($"[GUO] interface reuse: the kept picture differs, first at {(first < 0 ? "its size" : $"{first % target.Width},{first / target.Width}")}");
        }
        RenderingServer.FramePostDraw += Compare;
        return true;
    }
}
