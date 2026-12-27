// SPDX-License-Identifier: BSD-2-Clause
#if DEBUG
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.Json.Nodes;
using GUO.Configuration;
using GUO.Game;

namespace GUO.Host;

/// <summary>
///     Offline cases "pace-*": walks a fixed route at running speed, ten tiles a second, and reports the long frames. The
///     clock moves the player, not the frame count, so a slow build meets the same streets in the same time.
/// </summary>
internal static class UohdWalkCost
{
    private const int Settle = 120;             // frames for the first view to fill
    private const double TileMilliseconds = 100;


    internal static void Run(World world, string name, JsonArray corners)
    {
        var route = Route(corners);
        var tree = Client.Game.GetTree();
        var state = new PerfProbe.MeasurementState();
        var frames = new List<double>(8192);
        long start = 0, previous = 0;
        int frame = -Settle, at = 0, collections = 0;
        tree.ProcessFrame += Step;

        void Step()
        {
            if (++frame < 0) return;
            long now = Stopwatch.GetTimestamp();
            if (frame == 0)
            {
                state.Uncap();
                (start, previous, collections) = (now, now, GC.CollectionCount(0));
                return;
            }
            frames.Add(Stopwatch.GetElapsedTime(previous, now).TotalMilliseconds);
            previous = now;
            int next = (int)(Stopwatch.GetElapsedTime(start, now).TotalMilliseconds / TileMilliseconds);
            if (next < route.Count)
            {
                if (next == at) return;
                at = next;
                var (x, y) = route[at];
                world.Player.SetInWorldTile(x, y, world.Map.GetTileZ(x, y));
                world.RangeSize.X = x;
                world.RangeSize.Y = y;
                return;
            }
            tree.ProcessFrame -= Step;
            state.Dispose();
            Report(name, route.Count, frames, GC.CollectionCount(0) - collections);
            tree.Quit();
        }
    }

    private static List<(ushort X, ushort Y)> Route(JsonArray corners)
    {
        var route = new List<(ushort, ushort)>();
        int x = (int)corners[0][0], y = (int)corners[0][1];
        route.Add(((ushort)x, (ushort)y));
        foreach (var corner in corners)
            while (x != (int)corner[0] || y != (int)corner[1])
            {
                x += Math.Sign((int)corner[0] - x);
                y += Math.Sign((int)corner[1] - y);
                route.Add(((ushort)x, (ushort)y));
            }
        return route;
    }

    private static void Report(string name, int tiles, List<double> frames, int collections)
    {
        int Over(double limit) => frames.FindAll(ms => ms > limit).Count;
        double total = 0;
        foreach (double ms in frames) total += ms;
        frames.Sort();
        double At(double part) => frames[(int)(part * (frames.Count - 1))];
        Godot.GD.Print(FormattableString.Invariant($"[UOHD pace] {name} view={ProfileManager.CurrentProfile.UohdView} tiles={tiles} frames={frames.Count} mean={total / frames.Count:F2}ms p99={At(.99):F1}ms over16={Over(16.7)} over33={Over(33.3)} longest={frames[^1]:F0}ms collections={collections}"));
    }
}
#endif
