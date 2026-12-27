// SPDX-License-Identifier: BSD-2-Clause
// PORT DEVIATION (GUO): not in ClassicUO, which asks SDL for the display's scale. ADR-0063.
using System;
using Godot;
using GUO.Game.Managers;
using GUO.Game.UI.Gumps;
using Point = GUO.Compat.Point;

namespace GUO.Platform;

/// <summary>
/// The one place that reads a monitor's scale. Godot 4.7.2 answers 1.0 from
/// <c>ScreenGetScale</c> on Windows whatever Windows is set to; the DPI is right.
/// </summary>
internal static class DisplayScale
{
    /// <summary>
    /// What <c>--follow-display-scale on|off</c> said, for this run only.
    /// Null leaves it to the setting. Scripted runs set false unless told, so
    /// their pixels do not depend on the machine they run on.
    /// </summary>
    public static bool? Override { get; set; }

    /// <summary>The DPI a probe pretends the monitor has; 0 reads the real one.</summary>
    internal static int PretendDpi { get; set; }

    public static float FromDpi(int dpi) => dpi > 0 ? dpi / 96f : 1f;

    /// <summary>The engine's own answer, which GUO used before ADR-0063.</summary>
    public static float Engine(int screen)
    {
        float scale = DisplayServer.ScreenGetScale(screen);
        return scale > 0f ? scale : 1f;
    }

    /// <summary>The scale the system is set to on this monitor.</summary>
    public static float System(int screen)
    {
        if (!OperatingSystem.IsWindows())
        {
            return Engine(screen);
        }

        return FromDpi(PretendDpi > 0 ? PretendDpi : DisplayServer.ScreenGetDpi(screen));
    }

    public static bool Following => Override ?? Configuration.Settings.GlobalSettings.FollowDisplayScale;

    /// <summary>A saved position moved so it stays in the same place on the screen.</summary>
    public static Point Move(Point p, float ratio) =>
        new((int)global::System.Math.Round(p.X * ratio), (int)global::System.Math.Round(p.Y * ratio));

    /// <summary>
    /// Client units changed size: keep every open window in the same place on
    /// the screen. <paramref name="ratio"/> is old scale / new scale. No
    /// window is resized, and snapped windows move as one group.
    /// </summary>
    public static void MoveOpenWindows(float ratio)
    {
        var groups = new global::System.Collections.Generic.Dictionary<AnchorManager.AnchorGroup, Point>();

        foreach (Gump g in UIManager.Gumps)
        {
            if (g.IsDisposed || g.Parent != null)
            {
                continue;
            }

            if (g is WorldViewportGump viewport)
            {
                if (Configuration.ProfileManager.CurrentProfile is { GameWindowFullSize: false } profile)
                {
                    viewport.SetGameWindowPosition(Move(viewport.Location, ratio));
                    profile.GameWindowPosition = viewport.Location;
                }

                continue;
            }

            if (g is AnchorableGump anchored && UIManager.AnchorManager[anchored] is { } group)
            {
                if (!groups.TryGetValue(group, out Point delta))
                {
                    Point moved = Move(g.Location, ratio);
                    groups[group] = delta = new Point(moved.X - g.X, moved.Y - g.Y);
                }

                g.X += delta.X;
                g.Y += delta.Y;
                continue;
            }

            g.Location = Move(g.Location, ratio);
        }

        UIManager.MoveSavedPositions(ratio);
    }
}
