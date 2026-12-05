// SPDX-License-Identifier: BSD-2-Clause
#if GUO_LABS
using System;
using Godot;

namespace GUO.Labs.Volumetrics;

public partial class VolumetricsProbe : Node
{
    public override void _Ready()
    {
        try
        {
            VolumetricsLab.Active = false;
            VolumetricsLab.Reset();
            VolumetricsLab.Step(1f / 60f);
            Require(!VolumetricsLab.Active && VolumetricsLab.FrameLights.Count == 0,
                "VolumetricsLab must default off and stay inert when inactive");

            VolumetricsLab.InitBritainPlaza();
            Require(VolumetricsLab.Active, "InitBritainPlaza activates VolumetricsLab");
            for (int i = 0; i < 10; i++)
                VolumetricsLab.Step(1f / 60f);

            Require(VolumetricsLab.FrameLights.Count == 1 && VolumetricsLab.FrameLights[0].Energy > 0f,
                "Active VolumetricsLab emits flickering campfire light");

            VolumetricsLab.Active = false;
            VolumetricsLab.Reset();
            Require(VolumetricsLab.FrameLights.Count == 0, "Reset clears VolumetricsLab frame lights");

            GD.Print("[volumetrics-lab] PASS");
            GetTree().Quit(0);
        }
        catch (Exception ex)
        {
            GD.PushError($"[volumetrics-lab] FAIL: {ex.Message}");
            GetTree().Quit(1);
        }
    }

    private static void Require(bool cond, string message)
    {
        if (!cond) throw new InvalidOperationException(message);
    }
}
#endif
