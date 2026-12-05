// SPDX-License-Identifier: BSD-2-Clause
#if GUO_LABS
using System;
using Godot;
using GUO.Renderer.SpeedMode.PhysicalWorld;
using N3 = System.Numerics.Vector3;

namespace GUO.Labs.Sparks;

public partial class SparksProbe : Node
{
    public override void _Ready()
    {
        try
        {
            SparksLab.Active = false;
            SparksLab.Reset();
            SparksLab.Step(1f / 60f);
            Require(!SparksLab.Active && SparksLab.FrameLights.Count == 0 && SparksLab.ActiveCount == 0,
                "SparksLab must default off and stay inert when inactive");

            var key = new PhysicalSnapshotKey(0, 1, 0);
            var bounds = new PhysicalRect(8, 8, 8, 8);
            var builder = new PhysicalWorldBuilder(key, bounds);
            var owner = default(PhysicalOwnerKey);
            // Vertical wall at y = 10, x = 9..13, z = 0..20
            builder.AddTriangle(new PhysicalTriangle(
                new N3(9f, 10f, 0f), new N3(13f, 10f, 0f), new N3(13f, 10f, 20f),
                owner, PhysicalMaterial.OpaqueStructure, PhysicalProvenance.ArtQualifiedWall));
            builder.AddTriangle(new PhysicalTriangle(
                new N3(9f, 10f, 0f), new N3(13f, 10f, 20f), new N3(9f, 10f, 20f),
                owner, PhysicalMaterial.OpaqueStructure, PhysicalProvenance.ArtQualifiedWall));
            PhysicalWorldSnapshot snap = builder.Seal();

            SparksLab.Active = true;
            SparksLab.CaptureSnapshot(snap);
            SparksLab.SpawnBurst(new Vector3(11f, 11.5f, 6f), new Vector3(0f, -6f, 6f), 16, 1.0f, 123);

            bool sawLights = false;
            for (int i = 0; i < 90; i++)
            {
                SparksLab.Step(1f / 60f);
                if (SparksLab.FrameLights.Count > 0)
                    sawLights = true;
            }

            Require(SparksLab.WallBounces > 0, $"Expected wall bounces > 0, got {SparksLab.WallBounces}");
            Require(SparksLab.FloorBounces > 0, $"Expected floor bounces > 0, got {SparksLab.FloorBounces}");
            Require(sawLights, "Expected active sparks to emit fading point lights");

            SparksLab.Active = false;
            SparksLab.Reset();
            Require(SparksLab.FrameLights.Count == 0 && SparksLab.ActiveCount == 0,
                "Reset must clear sparks and lights");

            GD.Print($"[sparks-lab] PASS wall_bounces={SparksLab.WallBounces} floor_bounces={SparksLab.FloorBounces}");
            GetTree().Quit(0);
        }
        catch (Exception ex)
        {
            GD.PushError($"[sparks-lab] FAIL: {ex.Message}");
            GetTree().Quit(1);
        }
    }

    private static void Require(bool cond, string message)
    {
        if (!cond) throw new InvalidOperationException(message);
    }
}
#endif
