// SPDX-License-Identifier: BSD-2-Clause
// Task #3554 regression: WaterQuickGump.RevertTuning restores the profile's exact
// snapshot, so legacy above-max tuning survives open -> change -> revert (the slider
// clamp must not be what is written back). Drives the real gump on the live client,
// as GuoOptionsFlowProbe does, because the gump needs Client.Game. Scratch profile
// only; the owner's profile and path are restored afterwards.
using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Godot;
using GUO.Configuration;
using GUO.Game.Managers;
using GUO.Game.UI.Controls;

namespace GUO.Game.UI.Gumps;

public partial class WaterRevertProbe : Node
{
    private const BindingFlags Inst = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    public override async void _Ready()
    {
        bool ok = false;
        try { ok = await Run(); }
        catch (Exception e) { GD.PrintErr("[water-revert] FAIL: unhandled " + e); }
        GetTree().Quit(ok ? 0 : 1);
    }

    private async Task<bool> Run()
    {
        long t0 = System.Environment.TickCount64;
        while (Client.Game?.UO?.Gumps == null && System.Environment.TickCount64 - t0 < 180000) await Frames(1);
        if (Client.Game?.UO?.Gumps == null)
        {
            GD.PrintErr("[water-revert] FAIL: client not initialised");
            return false;
        }
        await Frames(60);
        World world = Client.Game.UO.World;

        string tmp = Path.Combine(Path.GetTempPath(), "water-revert-" + System.Environment.ProcessId);
        Directory.CreateDirectory(tmp);
        Profile savedProfile = ProfileManager.CurrentProfile;
        string savedPath = ProfileManager.ProfilePath;
        try
        {
            UIManager.GetGump<WaterQuickGump>()?.Dispose();

            // Legacy above-max values: the sliders top out at 160/150/150/160/100, but a profile
            // written by an older build may hold more. Revert must hand these back unclamped.
            var p = new Profile
            {
                WaterTuneSpeed = 250, WaterTuneWave = 240, WaterTuneFoam = 300, WaterTuneGlint = 230,
                WaterTuneDepth = 260, WaterTuneShore = 270, WaterTuneCaustics = 280,
                // Wind is clamped to 0..1 by Profile.WindStrength, so it is not above-max; use a
                // fraction the 1% slider cannot hold, to prove the exact snapshot is restored.
                WindStrength = 0.37f,
            };
            SetCurrent(p, Path.Combine(tmp, "profile.json"));

            WaterQuickGump.Open(world);
            var gump = UIManager.GetGump<WaterQuickGump>();
            Check(gump != null, "water panel opens");
            if (gump == null) return false;

            // Change the sliders the user would touch; each write goes to the profile.
            F<HSliderBar>(gump, "_speed").Value = 40;
            F<HSliderBar>(gump, "_wave").Value = 10;
            F<HSliderBar>(gump, "_foam").Value = 20;
            Check(p.WaterTuneSpeed == 40 && p.WaterTuneWave == 10 && p.WaterTuneFoam == 20,
                $"changes reach the profile before revert: speed={p.WaterTuneSpeed} wave={p.WaterTuneWave} foam={p.WaterTuneFoam}");

            Invoke(gump, "RevertTuning");

            Check(p.WaterTuneSpeed == 250, $"speed restored unclamped: {p.WaterTuneSpeed} (want 250)");
            Check(p.WaterTuneWave == 240, $"wave restored unclamped: {p.WaterTuneWave} (want 240)");
            Check(p.WaterTuneFoam == 300, $"foam restored unclamped: {p.WaterTuneFoam} (want 300)");
            Check(p.WaterTuneGlint == 230, $"glint restored unclamped: {p.WaterTuneGlint} (want 230)");
            Check(p.WaterTuneDepth == 260, $"depth restored unclamped: {p.WaterTuneDepth} (want 260)");
            Check(p.WaterTuneShore == 270, $"shore restored unclamped: {p.WaterTuneShore} (want 270)");
            Check(p.WaterTuneCaustics == 280, $"caustics restored unclamped: {p.WaterTuneCaustics} (want 280)");
            Check(Math.Abs(p.WindStrength - 0.37f) < 1e-6f, $"wind restored exactly: {p.WindStrength} (want 0.37)");

            gump.Dispose();
        }
        finally
        {
            UIManager.GetGump<WaterQuickGump>()?.Dispose();
            SetCurrent(savedProfile, savedPath);
            try { Directory.Delete(tmp, true); } catch { }
        }

        if (_failures == 0)
        {
            GD.Print("[water-revert] PASS: legacy above-max water tuning (speed 250, wave 240, foam 300, glint 230, depth 260, shore 270, caustics 280) and wind 0.37 survive open, change and revert, unclamped and exact");
            return true;
        }
        GD.PrintErr($"[water-revert] FAIL: {_failures} check(s) failed");
        return false;
    }

    private int _failures;

    private void Check(bool ok, string what)
    {
        if (ok) return;
        _failures++;
        GD.PrintErr("[water-revert] FAIL: " + what);
    }

    private static T F<T>(object o, string name)
    {
        var f = o.GetType().GetField(name, Inst);
        if (f == null) throw new InvalidOperationException("no field " + name + " on " + o.GetType().Name);
        return (T)f.GetValue(o);
    }

    private static void Invoke(object o, string name)
    {
        var m = o.GetType().GetMethod(name, Inst);
        if (m == null) throw new InvalidOperationException("no method " + name);
        try { m.Invoke(o, null); }
        catch (TargetInvocationException e) { throw e.InnerException ?? e; }
    }

    private static void SetCurrent(Profile p, string path)
    {
        typeof(ProfileManager).GetProperty("CurrentProfile").SetValue(null, p);
        typeof(ProfileManager).GetProperty("ProfilePath").SetValue(null, path);
    }

    private async Task Frames(int n)
    {
        for (int i = 0; i < n; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }
}
