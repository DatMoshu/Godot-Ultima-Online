// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Collections.Generic;
using System.Numerics;
using GUO.Game.Data;

namespace GUO.Renderer.Uohd.Skeletal
{
    using Vector3 = System.Numerics.Vector3;

    // Sample the outer surface around the wearer's torso and each limb independently.
    // Both garments must be skinned to the SAME pose first. A sleeve crossing the
    // chest in a cast must never create a permanent hole in the front of a shirt.
    internal static class GarmentOverlap
    {
        // The caller supplies paperdoll order. Cloaks have their own explicit
        // shoulder group, and footwear already has a moving cuff plane.
        internal static bool CanCover(Layer outer, Layer inner) => outer != inner && inner switch
        {
            Layer.Shirt or Layer.Torso or Layer.Tunic or Layer.Arms =>
                outer is Layer.Torso or Layer.Tunic or Layer.Arms
                    or Layer.Robe or Layer.Waist or Layer.Gloves or Layer.Skirt or Layer.Necklace,
            Layer.Pants or Layer.Legs => outer is Layer.Torso or Layer.Tunic
                or Layer.Skirt or Layer.Robe or Layer.Waist or Layer.Legs,
            Layer.Skirt => outer is Layer.Robe or Layer.Waist,
            Layer.Gloves => outer is Layer.Robe or Layer.Arms,
            Layer.Robe => outer == Layer.Waist,
            _ => false
        };

        internal static bool Registered(CpuSkinnedMesh mesh) =>
            GarmentCoverage.HasAnatomy(mesh) && mesh.InverseBind != null && mesh.Positions != null;

        internal static bool Infer(CpuSkinnedMesh mesh, Layer outer, Layer inner)
        {
            if (!mesh.OpaqueCoverage || !CanCover(outer, inner) || !Registered(mesh)) return false;
            // A spatial contract includes artist-selected openings and exclusions.
            // Joint-only contracts can still be supplemented at cuffs and hems.
            foreach (var contract in mesh.StackCover)
                if (contract.TargetLayer == (int)inner && contract.IdleBoxes != null)
                    return false;
            return true;
        }

        private enum Region : byte { Core, LeftArm, RightArm, LeftLeg, RightLeg }

        private static Region Classify(string joint) => joint switch
        {
            "upperarm_l" or "lowerarm_l" or "hand_l" => Region.LeftArm,
            "upperarm_r" or "lowerarm_r" or "hand_r" => Region.RightArm,
            "thigh_l" or "calf_l" or "foot_l" => Region.LeftLeg,
            "thigh_r" or "calf_r" or "foot_r" => Region.RightLeg,
            _ => Region.Core
        };

        // Flowing panels surround the pair of legs, even when skinned to one thigh.
        private static Region[] Regions(CpuSkinnedMesh mesh, bool flowing)
        {
            var regions = new Region[mesh.VertexCount];
            var joints = Array.ConvertAll(mesh.JointNames, Classify);
            for (int v = 0; v < regions.Length; v++)
            {
                int start = v * mesh.Influences, best = start;
                for (int j = start + 1; j < start + mesh.Influences; j++)
                    if (mesh.Weights[j] > mesh.Weights[best]) best = j;
                Region region = joints[mesh.Joints[best]];
                if (flowing && region is Region.LeftLeg or Region.RightLeg) region = Region.Core;
                regions[v] = region;
            }
            return regions;
        }

        private readonly record struct Axis(Vector3 Start, Vector3 End)
        {
            internal Vector3 Radial(Vector3 p)
            {
                Vector3 axis = End - Start;
                float t = Vector3.Dot(p - Start, axis) / axis.LengthSquared();
                return p - (Start + axis * t);
            }
        }

        private readonly record struct Face(Vector3 A, Vector3 AB, Vector3 AC, int Regions)
        {
            // Trace both ways. A puffed sleeve can protrude *past* its cover.
            // Stop short of the centreline so the back cannot cover an open front.
            internal bool Hit(Vector3 p, Vector3 ray, float inward, float outward)
            {
                Vector3 h = Vector3.Cross(ray, AC);
                float det = Vector3.Dot(AB, h);
                if (MathF.Abs(det) < 1e-9f) return false;
                Vector3 s = p - A;
                float u = Vector3.Dot(s, h) / det;
                if (u < 0 || u > 1) return false;
                Vector3 q = Vector3.Cross(s, AB);
                float v = Vector3.Dot(ray, q) / det;
                if (v < 0 || u + v > 1) return false;
                float t = Vector3.Dot(AC, q) / det;
                return t >= -inward && t <= outward;
            }
        }

        internal static void Apply(Skeleton skeleton, Matrix4x4[] globals, CpuSkinnedMesh outer,
            Vector3[] surface, Layer layer, CpuSkinnedMesh inner, Vector3[] points, bool[] covered)
        {
            if (!outer.OpaqueCoverage || !skeleton.Index.TryGetValue("pelvis", out int pelvis)) return;
            bool flowing = GarmentCoverage.IsFlowingCover((int)layer);
            bool[] protect = flowing ? GarmentCoverage.LowerLegTriangles(inner) : null;
            var source = Regions(outer, flowing);
            var target = Regions(inner, flowing);
            Vector3 center = globals[pelvis].Translation;
            Axis Segment(string a, string b) => skeleton.Index.TryGetValue(a, out int i) &&
                skeleton.Index.TryGetValue(b, out int j) ? new(globals[i].Translation, globals[j].Translation) : default;
            Axis[] proximal = [new(center, center + Vector3.UnitY), Segment("upperarm_l", "lowerarm_l"),
                Segment("upperarm_r", "lowerarm_r"), Segment("thigh_l", "calf_l"), Segment("thigh_r", "calf_r")];
            Axis[] distal = [default, Segment("lowerarm_l", "hand_l"), Segment("lowerarm_r", "hand_r"),
                Segment("calf_l", "foot_l"), Segment("calf_r", "foot_r")];

            // Only test triangles in bins crossed by the finite segment.
            const int Width = 32, Height = 40;
            static int X(float x) => Math.Clamp((int)(x * 20) + Width / 2, 0, Width - 1);
            static int Y(float y) => Math.Clamp((int)(y * 20), 0, Height - 1);
            static int Bit(Region r) => 1 << (int)r;
            var bins = new List<int>[Width * Height];
            var faces = new Face[outer.Indices.Length / 3];
            int present = 0;
            for (int f = 0; f < faces.Length; f++)
            {
                int i = outer.Indices[f * 3], j = outer.Indices[f * 3 + 1], k = outer.Indices[f * 3 + 2];
                Vector3 a = surface[i], b = surface[j], c = surface[k];
                faces[f] = new Face(a, b - a, c - a, Bit(source[i]) | Bit(source[j]) | Bit(source[k]));
                present |= faces[f].Regions;
                Vector3 min = Vector3.Min(a, Vector3.Min(b, c)), max = Vector3.Max(a, Vector3.Max(b, c));
                for (int y = Y(min.Y); y <= Y(max.Y); y++)
                    for (int x = X(min.X); x <= X(max.X); x++)
                        (bins[y * Width + x] ??= new()).Add(f);
            }

            bool Crosses(Vector3 p, Vector3 ray, int regions)
            {
                float radius = ray.Length();
                if (!(radius > .005f)) return false;
                ray /= radius;
                float inward = MathF.Min(.09f, radius * .85f);
                float outward = flowing ? .22f : .12f;
                Vector3 a = p - inward * ray, b = p + outward * ray;
                Vector3 min = Vector3.Min(a, b), max = Vector3.Max(a, b);
                for (int y = Y(min.Y); y <= Y(max.Y); y++)
                for (int x = X(min.X); x <= X(max.X); x++)
                {
                    var bucket = bins[y * Width + x];
                    if (bucket == null) continue;
                    foreach (int f in bucket)
                        if ((faces[f].Regions & regions) != 0 && faces[f].Hit(p, ray, inward, outward))
                            return true;
                }
                return false;
            }

            bool Inside(Vector3 p, Region r)
            {
                Axis axis = proximal[(int)r];
                if (axis == default || (present & Bit(r)) == 0) return false;
                if (r != Region.Core && Vector3.Dot(p - axis.End, axis.End - axis.Start) > 0)
                    axis = distal[(int)r];
                if (axis == default) return false;
                if (Crosses(p, axis.Radial(p), Bit(r))) return true;

                // Sleeve caps blend from arm to clavicle. A cylindrical ray can
                // pass above the shoulder or miss the change in joint ownership.
                // Check the rounded cap from the shoulder itself, only where
                // this garment has a sleeve on the corresponding side.
                Region side = p.X > center.X ? Region.LeftArm : Region.RightArm;
                Axis arm = proximal[(int)side];
                if (arm == default || (r != side && r != Region.Core) ||
                    (present & Bit(side)) == 0) return false;
                Vector3 cap = p - arm.Start;
                return cap.LengthSquared() < .14f * .14f &&
                    Crosses(p, cap, Bit(side) | Bit(Region.Core));
            }

            var inside = new bool[points.Length];
            for (int i = 0; i < points.Length; i++) inside[i] = Inside(points[i], target[i]);
            for (int f = 0; f < covered.Length; f++)
            {
                if (covered[f] || protect?[f] == true) continue;
                int i = inner.Indices[f * 3], j = inner.Indices[f * 3 + 1], k = inner.Indices[f * 3 + 2];
                // A triangle spanning a cuff or slit still has exposed fabric.
                if (!inside[i] || !inside[j] || !inside[k]) continue;
                Region region = target[i] == target[j] ? target[i] : target[k];
                covered[f] = Inside((points[i] + points[j] + points[k]) / 3f, region);
            }
        }
    }
}
