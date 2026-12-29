// SPDX-License-Identifier: BSD-2-Clause
// PORT DEVIATION (GUO): a window size request is asynchronous on desktop.
using System;

namespace GUO.Platform;

/// <summary>The logical surface presented over the actual drawable pixels.</summary>
internal readonly record struct ClientArea(int PixelsX, int PixelsY, int Width, int Height, float Scale)
{
    // A scale change can resize a window that followed the last request.
    // A user-sized, tiled or maximised window remains under the WM's control.
    internal bool FollowsRequest(int askedWidth, int askedHeight, bool windowed) =>
        windowed && PixelsX == askedWidth && PixelsY == askedHeight;

    // The request and window mode only affect what we ask the OS to do.
    // A tiled or maximised window and a late reply use exactly the same layout.
    internal static ClientArea Measure(int width, int height, float dpi, bool login, int dock = 0)
    {
        if (width <= 0 || height <= 0) return default;

        if (!float.IsFinite(dpi) || dpi <= 0) dpi = 1;

        if (login)
        {
            // Fit the painting without stretching it. Keep the scale local to
            // this scene so it never changes screen zoom or profile positions.
            dpi = Math.Min(width / (640f + dock), height / 480f);
            // Float division can otherwise turn the limiting side into 639 or 479.
            if (width / dpi < 640 + dock || height / dpi < 480)
                dpi = MathF.BitDecrement(dpi);
        }

        return new(width, height, Math.Max(1, (int)(width / dpi)), Math.Max(1, (int)(height / dpi)), dpi);
    }

    // The UI target is drawn over the whole surface, including a possible
    // fractional last texel. Invert that exact rectangle for pointer input.
    internal int LogicalX(float x) => (int)((double)x * Width / PixelsX);
    internal int LogicalY(float y) => (int)((double)y * Height / PixelsY);
}
