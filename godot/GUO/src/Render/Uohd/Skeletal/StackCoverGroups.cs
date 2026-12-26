// SPDX-License-Identifier: BSD-2-Clause

using System;
using System.Collections.Generic;
using System.Numerics;
using GUO.Game.Data;

namespace GUO.Renderer.Uohd.Skeletal
{
    using Vector3 = System.Numerics.Vector3;
    internal enum StackCoverGroup : byte
    {
        None = 0,
        CloakShoulder = 1
    }

    internal enum StackCoverMatchMode : byte
    {
        AllVertices = 0,
        Centroid = 1
    }

    /// <summary>
    /// Centralized named coverage groups and applicability rules for equipment-on-equipment
    /// triangle suppression via <see cref="CpuSkinnedMesh.StackCoverContract"/>.
    /// </summary>
    internal static class StackCoverGroups
    {
        internal const string CloakShoulderName = "cloak_shoulder";
        internal const string MatchAllVerticesName = "all_vertices";
        internal const string MatchCentroidName = "centroid";

        internal static bool TryParseGroup(string name, out StackCoverGroup group)
        {
            if (string.Equals(name, CloakShoulderName, StringComparison.Ordinal))
            {
                group = StackCoverGroup.CloakShoulder;
                return true;
            }

            group = StackCoverGroup.None;
            return false;
        }

        internal static bool TryParseMatchMode(string name, out StackCoverMatchMode mode)
        {
            if (string.Equals(name, MatchAllVerticesName, StringComparison.Ordinal))
            {
                mode = StackCoverMatchMode.AllVertices;
                return true;
            }
            if (string.Equals(name, MatchCentroidName, StringComparison.Ordinal))
            {
                mode = StackCoverMatchMode.Centroid;
                return true;
            }

            mode = StackCoverMatchMode.AllVertices;
            return false;
        }

        internal static int SourceLayer(StackCoverGroup group) => group switch
        {
            StackCoverGroup.CloakShoulder => (int)Layer.Cloak,
            _ => 0
        };

        internal static bool ContainsTargetLayer(StackCoverGroup group, int layer) => group switch
        {
            StackCoverGroup.CloakShoulder => (Layer)layer is
                Layer.Shirt or Layer.Torso or Layer.Tunic or Layer.Arms or Layer.Robe,
            _ => false
        };

        internal static bool SupportsIdleSpatialMask(StackCoverGroup group) =>
            group == StackCoverGroup.CloakShoulder;

        internal static StackCoverGroup ResolveEffectiveGroup(CpuSkinnedMesh.StackCoverContract contract)
        {
            if (contract == null)
                return StackCoverGroup.None;
            if (contract.Group != StackCoverGroup.None)
                return contract.Group;
            // Backwards compatibility for pre-group cloak contracts that carried source_layer=20 + idle_boxes.
            if (contract.SourceLayer == (int)Layer.Cloak &&
                contract.IdleBoxes != null &&
                ContainsTargetLayer(StackCoverGroup.CloakShoulder, contract.TargetLayer))
            {
                return StackCoverGroup.CloakShoulder;
            }
            return StackCoverGroup.None;
        }

        internal static bool IsFrontCloakReordered(int dir) => (((dir + 6) & 15) >> 1) == 3;

        /// <summary>
        /// Determines whether an authored <paramref name="contract"/> on <paramref name="upperLayer"/>
        /// at equipment stack slot <paramref name="upperIndex"/> applies to <paramref name="lowerLayer"/>
        /// at <paramref name="lowerIndex"/> for facing <paramref name="dir"/>.
        /// </summary>
        internal static bool AppliesInEquipmentStack(
            int upperIndex,
            int upperLayer,
            int lowerIndex,
            int lowerLayer,
            CpuSkinnedMesh.StackCoverContract contract,
            int dir)
        {
            if (contract == null || contract.TargetLayer != lowerLayer)
                return false;

            StackCoverGroup group = ResolveEffectiveGroup(contract);
            if (group != StackCoverGroup.None)
            {
                if (upperLayer != SourceLayer(group) || !ContainsTargetLayer(group, lowerLayer))
                    return false;
                if (upperIndex > lowerIndex)
                    return true;
                // PaperdollOrder.ApplyDirectionCloak moves Layer.Cloak to index 0 only in front view
                // (layerDir == 3) for 2D back-panel paint order; in 3D the cloak still sits outside
                // its named shoulder-underlayer group.
                return group == StackCoverGroup.CloakShoulder &&
                    contract.IdleBoxes != null &&
                    upperIndex == 0 &&
                    IsFrontCloakReordered(dir);
            }

            if (contract.SourceLayer != 0 && contract.SourceLayer != upperLayer)
                return false;
            return upperIndex > lowerIndex;
        }

        internal static bool ContainsAny(CpuSkinnedMesh.StackCoverBox[] boxes, Vector3 p)
        {
            if (boxes == null)
                return false;
            for (int i = 0; i < boxes.Length; i++)
            {
                if (boxes[i].Contains(p))
                    return true;
            }
            return false;
        }

        internal static void ApplyCentroidContract(
            CpuSkinnedMesh lower,
            CpuSkinnedMesh.StackCoverContract contract,
            Vector3[] positions,
            bool[] covered)
        {
            if (positions == null || contract.IdleBoxes == null || contract.IdleBoxes.Length == 0)
                return;

            var jointSet = new HashSet<string>(contract.Joints, StringComparer.Ordinal);
            var vertexWeight = new float[lower.VertexCount];
            var vertexInBox = new bool[lower.VertexCount];
            var vertexExcluded = contract.ExcludeIdleBoxes != null ? new bool[lower.VertexCount] : null;

            for (int vertex = 0; vertex < lower.VertexCount; vertex++)
            {
                float weight = 0f;
                int offset = vertex * lower.Influences;
                for (int influence = 0; influence < lower.Influences; influence++)
                {
                    int slot = offset + influence;
                    int joint = lower.Joints[slot];
                    if (joint >= 0 && joint < lower.JointNames.Length && jointSet.Contains(lower.JointNames[joint]))
                        weight += lower.Weights[slot];
                }
                vertexWeight[vertex] = weight;
                if (vertex < positions.Length)
                {
                    Vector3 p = positions[vertex];
                    if (vertexExcluded != null && ContainsAny(contract.ExcludeIdleBoxes, p))
                        vertexExcluded[vertex] = true;
                    else if (ContainsAny(contract.IdleBoxes, p))
                        vertexInBox[vertex] = true;
                }
            }

            int triangles = covered.Length;
            for (int triangle = 0; triangle < triangles; triangle++)
            {
                if (covered[triangle])
                    continue;
                int offset = triangle * 3;
                int i0 = lower.Indices[offset];
                int i1 = lower.Indices[offset + 1];
                int i2 = lower.Indices[offset + 2];
                if (i0 >= positions.Length || i1 >= positions.Length || i2 >= positions.Length)
                    continue;
                if (vertexExcluded != null && (vertexExcluded[i0] || vertexExcluded[i1] || vertexExcluded[i2]))
                    continue;
                if (!vertexInBox[i0] && !vertexInBox[i1] && !vertexInBox[i2])
                    continue;
                float avgWeight = (vertexWeight[i0] + vertexWeight[i1] + vertexWeight[i2]) * (1f / 3f);
                if (avgWeight < contract.MinimumWeight)
                    continue;
                Vector3 centroid = (positions[i0] + positions[i1] + positions[i2]) * (1f / 3f);
                if (contract.ExcludeIdleBoxes != null && ContainsAny(contract.ExcludeIdleBoxes, centroid))
                    continue;
                if (ContainsAny(contract.IdleBoxes, centroid))
                    covered[triangle] = true;
            }
        }
    }
}
