// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Collections.Generic;
using GUO.Game.Data;
using NMatrix = System.Numerics.Matrix4x4;
using NVector3 = System.Numerics.Vector3;

namespace GUO.Renderer.Uohd.Skeletal;

// A mask is bound to the lower mesh, the upper mesh's contract and the wearer's
// rest pose. Reuse it for every frame, including under an orbiting camera.
internal sealed class EquipmentCoverage
{
    private readonly Dictionary<(GltfModel, GltfModel, CpuSkinnedMesh, CpuSkinnedMesh.StackCoverContract), bool[]> _masks = new();
    private readonly Dictionary<(GltfModel, GltfModel, CpuSkinnedMesh, GltfModel, CpuSkinnedMesh, Layer), bool[]> _overlaps = new();

    internal bool[] Overlap(GltfModel body, GltfModel inner, CpuSkinnedMesh target,
        GltfModel outer, CpuSkinnedMesh source, Layer layer)
    {
        var key = (body, inner, target, outer, source, layer);
        if (_overlaps.TryGetValue(key, out var mask)) return mask;
        mask = new bool[target.Indices.Length / 3];
        GarmentOverlap.Apply(body.Skeleton, body.IdleGlobals, source, ResolveIdlePositions(body, outer, source),
            layer, target, ResolveIdlePositions(body, inner, target), mask);
        if (_overlaps.Count >= 512) _overlaps.Clear();
        return _overlaps[key] = mask;
    }

    internal bool[] Get(GltfModel body, GltfModel owner, CpuSkinnedMesh mesh, CpuSkinnedMesh.StackCoverContract contract)
    {
        var key = (body, owner, mesh, contract);
        if (!_masks.TryGetValue(key, out var mask))
        {
            var positions = contract.IdleBoxes == null ? null : ResolveIdlePositions(body, owner, mesh);
            _masks.Add(key, mask = BuildStackCover(mesh, [contract], positions));
        }
        return mask;
    }

    private static NVector3[] ResolveIdlePositions(GltfModel body, GltfModel owner, CpuSkinnedMesh mesh)
    {
        if (body?.Skeleton == null || owner == null || mesh?.Positions == null ||
            mesh.JointNames == null || mesh.InverseBind == null || mesh.Joints == null ||
            mesh.Weights == null || mesh.Influences <= 0)
            return mesh?.Positions;

        var skin = new NMatrix[mesh.JointNames.Length];
        GltfModel.ResolveJoints(mesh, owner, body.Skeleton, body.IdleGlobals, skin);
        var result = new NVector3[mesh.VertexCount];
        int stride = mesh.Influences;
        for (int v = 0; v < mesh.VertexCount; v++)
        {
            NVector3 pos = NVector3.Zero;
            NVector3 bind = mesh.Positions[v];
            int offset = v * stride;
            for (int k = 0; k < stride; k++)
            {
                float w = mesh.Weights[offset + k];
                if (w <= 0f) continue;
                pos += NVector3.Transform(bind, skin[mesh.Joints[offset + k]]) * w;
            }
            result[v] = pos;
        }
        return result;
    }

    internal static bool[] BuildStackCover(
        CpuSkinnedMesh lower,
        IReadOnlyList<CpuSkinnedMesh.StackCoverContract> contracts,
        NVector3[] spatialPositions = null)
    {
        int triangles = lower?.Indices?.Length / 3 ?? 0;
        var covered = new bool[triangles];
        if (triangles == 0 || lower.JointNames == null || lower.Joints == null || lower.Weights == null || lower.Influences <= 0)
            return covered;

        NVector3[] positions = spatialPositions ?? lower.Positions;
        bool[] vertexCovered = null;
        foreach (CpuSkinnedMesh.StackCoverContract contract in contracts)
        {
            if (contract.MatchMode == StackCoverMatchMode.Centroid)
            {
                StackCoverGroups.ApplyCentroidContract(lower, contract, positions, covered);
                continue;
            }

            vertexCovered ??= new bool[lower.VertexCount];
            var jointSet = new HashSet<string>(contract.Joints, StringComparer.Ordinal);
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
                if (weight < contract.MinimumWeight)
                    continue;
                if (contract.IdleBoxes != null)
                {
                    if (positions == null || vertex >= positions.Length)
                        continue;
                    NVector3 p = positions[vertex];
                    if (StackCoverGroups.ContainsAny(contract.ExcludeIdleBoxes, p))
                        continue;
                    if (!StackCoverGroups.ContainsAny(contract.IdleBoxes, p))
                        continue;
                }
                vertexCovered[vertex] = true;
            }
        }

        if (vertexCovered != null)
        {
            for (int triangle = 0; triangle < triangles; triangle++)
            {
                int offset = triangle * 3;
                covered[triangle] |= vertexCovered[lower.Indices[offset]] &&
                    vertexCovered[lower.Indices[offset + 1]] && vertexCovered[lower.Indices[offset + 2]];
            }
        }
        return covered;
    }
}
