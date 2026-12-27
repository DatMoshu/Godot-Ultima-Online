// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Linq;
using System.Runtime.InteropServices;
using Godot;
using GUO.Renderer;
using GUO.Renderer.DepthWorld;
using Rectangle = GUO.Compat.Rectangle;

namespace GUO.Host;

public partial class BatcherProbe
{
    // GUO_DW_RECOLOUR (DepthWorldResident.Recolour): whatever is done to a layer,
    // the resident copy must equal that of a world which packs it for the first
    // time, and only quads whose colour changed may be sent.
    private void VerifyResidentRecolour()
    {
        bool was = DepthWorldResident.Recolouring;
        using var red = BuildSolid(new byte[] { 255, 0, 0 });
        using var green = BuildSolid(new byte[] { 0, 255, 0 });
        var layer = new MeshLayer();
        Rid hue = red.GetRid();

        void Fill(int count, int seed)
        {
            layer.EnsureCapacity(count);
            layer.Count = count;
            for (int i = 0; i < count; i++)
            {
                layer.WriteQuadAt(i, i < count / 2 ? red : green, new Rectangle(0, 0, 1, 1), seed + 3 * i, 7 * i, new Vector3(i % 5, i % 3, 1), 100f + i);
                layer.ObjectZ[i] = (sbyte)(i % 40);
                layer.SurfaceData[i] = (uint)(i * 77);
            }
        }

        // As GameScene's walk of a moving view: everything reset, then every tile shown again with its fade.
        void Walk(Func<int, byte> alpha)
        {
            layer.ResetVisibility();
            layer.ResetAlpha();
            for (int i = 0; i < layer.Count; i++) layer.SetVisible(i, alpha(i), i % 11 == 3);
        }

        bool Frame(DepthWorldResident world, bool land)
        {
            world.BeginFrame();
            bool added = world.Add(layer, land, hue, hue, out _);
            world.Merge();
            return added;
        }

        bool Like(DepthWorldResident world, bool land)
        {
            var fresh = new DepthWorldResident();
            Frame(fresh, land);
            // The same quads in the order they are drawn; the ranges may lie elsewhere.
            return world.MergedCount == fresh.MergedCount && world.MergedCount == layer.Count
                && Enumerable.Range(0, world.MergedCount).All(i => MemoryMarshal.AsBytes(world.Quads.AsSpan((int)world.Merged[i], 1))
                    .SequenceEqual(MemoryMarshal.AsBytes(fresh.Quads.AsSpan((int)fresh.Merged[i], 1))));
        }

        try
        {
            DepthWorldResident.Recolouring = true;

            foreach (bool land in new[] { false, true })
            {
                string kind = land ? "land" : "statics";
                Fill(120, 5);
                Walk(i => 255);
                var world = new DepthWorldResident();
                CheckThat($"resident {kind} are packed once", Frame(world, land) && Like(world, land), "first frame");
                world.Uploaded();

                long packed = DepthWorldResident.Packed, recoloured = DepthWorldResident.Recoloured;
                Walk(i => i is 40 or 43 or 90 ? (byte)100 : (byte)255);
                Frame(world, land);
                int sent = world.DirtyQuads.Sum(r => r.Count);
                CheckThat($"resident {kind}: a fade sends its quads only", DepthWorldResident.Packed == packed
                    && DepthWorldResident.Recoloured == recoloured + 3 && world.DirtyQuads.Count == 2 && sent == 5 && !world.MergedDirty,
                    $"{world.DirtyQuads.Count} updates, {sent} quads");
                CheckThat($"resident {kind}: a fade is exact", Like(world, land), "colour differs");
                world.Uploaded();

                Walk(i => i is 40 or 43 or 90 ? (byte)100 : (byte)255);
                Frame(world, land);
                CheckThat($"resident {kind}: a fade that stands still sends nothing", world.DirtyQuads.Count == 0 && !world.MergedDirty, $"{world.DirtyQuads.Count} updates");

                Walk(i => 255);
                layer.SetHue(17, 9, 2);
                Frame(world, land);
                CheckThat($"resident {kind}: the end of a fade and a new hue are exact", world.DirtyQuads.Count > 0 && Like(world, land), "colour differs");
                world.Uploaded();

                packed = DepthWorldResident.Packed;
                layer.WriteQuadAt(60, green, new Rectangle(0, 0, 1, 1), 999, 5, new Vector3(1, 1, 1), 7f);
                Frame(world, land);
                CheckThat($"resident {kind}: moved geometry is packed again", DepthWorldResident.Packed == packed + layer.Count && Like(world, land), "stale quad");
                world.Uploaded();

                // A pooled chunk comes back with as many quads as before.
                layer.SoftReset();
                Fill(120, 400);
                Walk(i => 30);
                Frame(world, land);
                CheckThat($"resident {kind}: a pooled layer is packed again", Like(world, land), "old chunk");
                world.Uploaded();

                var random = new Random(26);
                bool exact = true;
                for (int round = 0; round < 300 && exact; round++)
                {
                    switch (random.Next(5))
                    {
                        case 0: Walk(i => 255); break;
                        case 1: int k = random.Next(1, 40); byte a = (byte)random.Next(256); Walk(i => i % k == 0 ? a : (byte)255); break;
                        case 2: layer.SetHue(random.Next(layer.Count), random.Next(3000), random.Next(8)); break;
                        case 3: Walk(i => (byte)(i * round)); break;
                        case 4: if (random.Next(4) == 0) { layer.SoftReset(); Fill(random.Next(1, 200), round); Walk(i => 255); } break;
                    }

                    Frame(world, land);
                    exact = Like(world, land);
                    world.Uploaded();
                    CheckThat($"resident {kind}: random change {round}", exact, "differs from a fresh world");
                }

                DepthWorldResident.Recolouring = false;
                packed = DepthWorldResident.Packed;
                Walk(i => 77);
                Frame(world, land);
                CheckThat($"resident {kind}: GUO_DW_RECOLOUR=0 packs the layer", DepthWorldResident.Packed >= packed + layer.Count && Like(world, land), "switch");
                DepthWorldResident.Recolouring = true;
                layer.SoftReset();
            }

            // Three hundred walked frames with a fade that stands still.
            Fill(120, 5);
            Walk(i => i % 9 == 0 ? (byte)120 : (byte)255);
            var quiet = new DepthWorldResident();
            for (int i = 0; i < 3; i++) { Frame(quiet, false); quiet.Uploaded(); }
            Func<int, byte> still = i => i % 9 == 0 ? (byte)120 : (byte)255;
            Walk(still); Frame(quiet, false); quiet.Uploaded();
            // An optimised build is compiled in stages, and the runtime sometimes makes an array of its own meanwhile.
            // Garbage of ours would be there in every round.
            long spent = long.MaxValue;
            for (int round = 0; round < 3 && spent != 0; round++)
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 300; i++) { Walk(still); quiet.BeginFrame(); quiet.Add(layer, false, hue, hue, out _); quiet.Merge(); quiet.Uploaded(); }
                spent = Math.Min(spent, GC.GetAllocatedBytesForCurrentThread() - before);
            }
            CheckThat("resident recolouring allocates nothing", spent == 0, $"{spent} bytes in 300 frames, the least of three rounds");
        }
        finally
        {
            DepthWorldResident.Recolouring = was;
            layer.Dispose();
        }
    }
}
