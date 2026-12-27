// SPDX-License-Identifier: BSD-2-Clause
#if DEBUG
using System;
using System.Collections.Generic;
using Godot;
using GUO.Configuration;

namespace GUO.Host;

/// <summary>
///     Offline case "switch-views": opens and leaves the 3D views again and again, flips Smooth art in each, and
///     checks that Original gives back everything they took. Nodes must return to the same count; objects and video memory may not
///     keep growing once every cache has been filled. The last round ends with an error inside the view, which has to
///     lead back to Original by itself.
/// </summary>
internal static class UohdSwitchCheck
{
    private const int Frames = 20, Warm = 6; // two rounds per projection fill the caches: areas out of sight arrive over several frames
    private readonly record struct Sample(double Nodes, double Orphans, double Objects, double Video, long Managed);

    internal static void Run(int rounds)
    {
        var tree = Client.Game.GetTree();
        var samples = new List<Sample>();
        int frame = 0;
        tree.ProcessFrame += Step;

        void Step()
        {
            int step = frame++ % (2 * Frames);
            var profile = ProfileManager.CurrentProfile;
            if (step == 0) profile.UohdView = samples.Count % 3 + 1;
            else if (step == Frames / 2) profile.UohdSmoothArt = !profile.UohdSmoothArt; // an open view rebuilds itself
            else if (step == Frames && samples.Count == rounds - 1) UohdShot.FailView = true;
            else if (step == Frames) profile.UohdView = 0;
            // What only the collector lets go of leaves video memory some frames later. Measured at once, the same view gave
            // back a sheet more or less from round to round.
            else if (step == 2 * Frames - 10) Collect();
            if (step != 2 * Frames - 1) return;
            samples.Add(Take());
            if (samples.Count < rounds) return;
            tree.ProcessFrame -= Step;
            Report(samples, tree);
        }
    }

    private static void Collect()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
    }

    private static Sample Take()
    {
        Collect();
        double Read(Performance.Monitor what) => Performance.GetMonitor(what);
        return new(Read(Performance.Monitor.ObjectNodeCount), Read(Performance.Monitor.ObjectOrphanNodeCount),
            Read(Performance.Monitor.ObjectCount), Read(Performance.Monitor.RenderVideoMemUsed) / 1048576, GC.GetTotalMemory(true));
    }

    private static void Report(List<Sample> samples, SceneTree tree)
    {
        Sample first = samples[Math.Min(Warm, samples.Count - 1)], last = samples[^1];
        int rounds = samples.Count - 1 - Math.Min(Warm, samples.Count - 1);
        GD.Print(FormattableString.Invariant($"[UOHD switch] {samples.Count} rounds; from round {Warm + 1} to {samples.Count}: nodes {first.Nodes} to {last.Nodes}, orphans {first.Orphans} to {last.Orphans}, objects {first.Objects} to {last.Objects}, video {first.Video:F1} to {last.Video:F1} MB, managed {first.Managed / 1048576.0:F1} to {last.Managed / 1048576.0:F1} MB"));
        bool pass = rounds > 0 && last.Nodes == first.Nodes && last.Orphans <= first.Orphans
            && last.Objects - first.Objects <= rounds && last.Video - first.Video < 1 && last.Managed - first.Managed < rounds * 262144;
        if (ProfileManager.CurrentProfile.UohdView != 0 || UohdShot.FailView)
        {
            GD.PushError("[UOHD] View switch check failed: an error inside the view did not lead back to Original.");
            pass = false;
        }
        else if (pass) GD.Print("[UOHD] View switch check passed.");
        else GD.PushError("[UOHD] View switch check failed: something the 3D views took was not given back.");
        tree.Quit(pass ? 0 : 1);
    }
}
#endif
