// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Collections.Generic;
using GUO.Game.Data;

namespace GUO.Renderer.Uohd.Skeletal
{
    // Garment-specific holdout sensitivity. The body still renders normally
    // and can occlude every other piece of equipment.
    internal sealed class GarmentCoverage
    {
        private const float ProfileDepth = .040f;
        internal bool ProfileActive { get; private set; }
        internal void Configure(bool active) => ProfileActive = active;

        internal static bool IsFlowingCover(int layer) => layer is (int)Layer.Robe or (int)Layer.Skirt;

        internal static bool IsLegUnderlayer(int layer) => (Layer)layer is Layer.Pants or Layer.Legs or Layer.Shoes;

        internal static bool HasAnatomy(CpuSkinnedMesh mesh) => mesh?.Indices != null && mesh.JointNames != null &&
            mesh.Joints != null && mesh.Weights != null && mesh.Influences > 0;

        internal static bool CoversBodyLayer(int layer) => (Layer)layer is Layer.Shirt or Layer.Torso or Layer.Tunic
            or Layer.Skirt or Layer.Robe or Layer.Arms or Layer.Gloves or Layer.Pants or Layer.Legs or Layer.Shoes
            or Layer.Helmet or Layer.Cloak or Layer.Waist or Layer.Necklace;

        private readonly Dictionary<(CpuSkinnedMesh Body, Layer Layer), bool[]> _masks = new();
        private readonly Dictionary<(CpuSkinnedMesh, CpuSkinnedMesh), bool[]> _covered = new();

        // PoseBuilder.ItemBodyCover extends the explicit triangle mask to
        // the V16 underwear regions only when this particular garment
        // covers more than a quarter of the corresponding torso section.
        internal bool[] BodyCover(CpuSkinnedMesh body, CpuSkinnedMesh garment)
        {
            if (garment.BodyCover.Count == 0) return null;
            if (_covered.TryGetValue((body, garment), out var mask)) return mask;
            mask = new bool[body.Indices.Length / 3];
            foreach (var (start, count) in garment.BodyCover)
                if (start >= 0 && count > 0 && start <= mask.Length - count)
                    Array.Fill(mask, true, start, count);
            if (body.Region != null)
            {
                int pelvis = 0, chest = 0, pants = 0, shirt = 0;
                for (int t = 0; t < mask.Length; t++)
                {
                    int i = 3 * t, v = body.Indices[i];
                    if (body.Region[v] is 1 or 2) continue;
                    var p = (body.Positions[v] + body.Positions[body.Indices[i + 1]] + body.Positions[body.Indices[i + 2]]) / 3;
                    if (p.Y is > .85f and < 1.02f && MathF.Abs(p.X) < .16f)
                    {
                        pelvis++;
                        if (mask[t]) pants++;
                    }
                    if (p.Y is > 1.22f and < 1.42f && MathF.Abs(p.X) < .17f)
                    {
                        chest++;
                        if (mask[t]) shirt++;
                    }
                }
                for (int t = 0; t < mask.Length; t++)
                {
                    byte region = body.Region[body.Indices[3 * t]];
                    mask[t] |= region == 1 && 4 * pants > pelvis || region == 2 && 4 * shirt > chest;
                }
            }
            if (_covered.Count >= 512) _covered.Clear();
            return _covered[(body, garment)] = mask;
        }

        internal bool[] EligibleTriangles(CpuSkinnedMesh body, int layer)
        {
            if (!ProfileActive || !HasAnatomy(body) || !CoversBodyLayer(layer)) return null;
            var key = (body, (Layer)layer);
            if (!_masks.TryGetValue(key, out bool[] mask))
                _masks[key] = mask = BuildMask(body, (Layer)layer, true);
            return mask;
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<CpuSkinnedMesh, bool[]> LowerLegs = new();

        internal static bool[] LowerLegTriangles(CpuSkinnedMesh mesh) =>
            LowerLegs.GetValue(mesh, BuildLowerLegMask);

        private static bool[] BuildLowerLegMask(CpuSkinnedMesh mesh)
        {
            var triangles = new bool[mesh.Indices.Length / 3];
            if (!HasAnatomy(mesh))
            {
                Array.Fill(triangles, true);
                return triangles;
            }
            var joints = Array.ConvertAll(mesh.JointNames, name =>
                name != null && (name is "calf_l" or "calf_r" or "foot_l" or "foot_r" ||
                    name.StartsWith("ball_", StringComparison.Ordinal)));
            var vertices = new bool[mesh.VertexCount];
            for (int vertex = 0; vertex < vertices.Length; vertex++)
                for (int i = vertex * mesh.Influences; i < (vertex + 1) * mesh.Influences; i++)
                    if (mesh.Joints[i] < joints.Length && joints[mesh.Joints[i]] && mesh.Weights[i] >= .25f)
                    {
                        vertices[vertex] = true;
                        break;
                    }
            for (int t = 0; t < triangles.Length; t++)
                triangles[t] = vertices[mesh.Indices[t * 3]] || vertices[mesh.Indices[t * 3 + 1]] ||
                    vertices[mesh.Indices[t * 3 + 2]];
            return triangles;
        }

        private static bool[] BuildMask(CpuSkinnedMesh body, Layer layer, bool fullAnatomy, bool includeFeet = false)
        {
            bool[] supportedJoints = new bool[body.JointNames.Length];
            for (int i = 0; i < supportedJoints.Length; i++)
                supportedJoints[i] = IsSupportedJoint(layer, body.JointNames[i], fullAnatomy) ||
                    (includeFeet && IsSupportedJoint(Layer.Shoes, body.JointNames[i], fullAnatomy));

            bool[] coveredVertices = new bool[body.VertexCount];
            for (int vertex = 0; vertex < coveredVertices.Length; vertex++)
            {
                int start = vertex * body.Influences;
                float strongest = 0;
                for (int offset = 0; offset < body.Influences; offset++)
                {
                    int influence = start + offset;
                    int joint = body.Joints[influence];
                    float weight = body.Weights[influence];
                    if (weight < strongest || !(weight > 0))
                        continue;

                    bool supported = joint < supportedJoints.Length && supportedJoints[joint];
                    // A tie with a protected joint preserves the visible body.
                    coveredVertices[vertex] = supported && (weight > strongest || coveredVertices[vertex]);
                    strongest = weight;
                }
            }

            bool[] triangles = new bool[body.Indices.Length / 3];
            for (int id = 0; id < triangles.Length; id++)
            {
                int index = id * 3;
                triangles[id] = coveredVertices[body.Indices[index]] &&
                    coveredVertices[body.Indices[index + 1]] && coveredVertices[body.Indices[index + 2]];
            }
            if (IsFlowingCover((int)layer))
            {
                bool[] lowerLeg = LowerLegTriangles(body);
                for (int t = 0; t < triangles.Length; t++)
                    triangles[t] &= !lowerLeg[t];
            }
            return triangles;
        }

        internal static bool IsSupportedJoint(Layer layer, string joint, bool fullAnatomy)
        {
            if (string.IsNullOrEmpty(joint))
                return false;
            bool torso = joint is "spine_01" or "spine_02" or "spine_03";
            bool pelvis = joint == "pelvis";
            bool thigh = joint is "thigh_l" or "thigh_r";
            bool calf = joint is "calf_l" or "calf_r";
            if (fullAnatomy)
            {
                bool upperArm = joint is "clavicle_l" or "clavicle_r" or "upperarm_l" or "upperarm_r";
                bool forearm = joint is "lowerarm_l" or "lowerarm_r";
                bool arm = upperArm || forearm;
                bool hand = joint is "hand_l" or "hand_r" ||
                    joint.StartsWith("thumb_", StringComparison.Ordinal) ||
                    joint.StartsWith("index_", StringComparison.Ordinal) ||
                    joint.StartsWith("middle_", StringComparison.Ordinal) ||
                    joint.StartsWith("ring_", StringComparison.Ordinal) ||
                    joint.StartsWith("pinky_", StringComparison.Ordinal);
                bool foot = joint is "foot_l" or "foot_r" || joint.StartsWith("ball_", StringComparison.Ordinal);
                return layer switch
                {
                    Layer.Shirt or Layer.Torso or Layer.Tunic => pelvis || torso || arm,
                    Layer.Robe => pelvis || torso || arm || thigh,
                    Layer.Skirt => pelvis || thigh,
                    Layer.Pants or Layer.Legs => pelvis || thigh || calf,
                    Layer.Arms => arm,
                    Layer.Gloves => hand,
                    Layer.Shoes => calf || foot,
                    Layer.Cloak => torso || upperArm,
                    Layer.Waist => pelvis || joint == "spine_01",
                    // Helmet surfaces get the smaller depth allowance used for exposed extremities.
                    Layer.Helmet => joint is "Head" or "head",
                    Layer.Necklace => joint.StartsWith("neck", StringComparison.Ordinal) || joint == "spine_03",
                    _ => false
                };
            }
            return layer switch
            {
                Layer.Shirt or Layer.Torso or Layer.Tunic => pelvis || torso,
                Layer.Skirt => pelvis || thigh,
                Layer.Robe => pelvis || torso || thigh,
                _ => false
            };
        }

        internal float BodyDepthFor(int layer) => !ProfileActive ? 0f :
            (Layer)layer is Layer.Helmet or Layer.Gloves or Layer.Shoes or Layer.Necklace ? .008f : ProfileDepth;
    }
}
