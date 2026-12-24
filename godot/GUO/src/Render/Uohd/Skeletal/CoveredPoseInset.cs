// SPDX-License-Identifier: BSD-2-Clause

using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace GUO.Renderer.Uohd.Skeletal
{
    using Vector3 = System.Numerics.Vector3;

    // Each sample certifies a sparse patch of the actual target surface for one
    // runtime seat blend. A transition with no matching sample has zero inset.
    internal sealed record CoveredPoseInset(
        int SourceLayer, int TargetLayer, string SourceGeometry, string TargetGeometry,
        string TargetFile, string WearerFile, CpuSkinnedMesh.InsetRun[][] SeatSamples, string SourceClothPose = null)
    {
        internal const float MaximumDepth = .050f;
        internal const int MaxBlend = 16;

        internal bool Matches(int sourceLayer, int targetLayer, CpuSkinnedMesh source, CpuSkinnedMesh target,
            GltfModel targetModel, GltfModel wearer)
        {
            return SourceLayer == sourceLayer && TargetLayer == targetLayer && targetModel.Meshes.Count == 1 &&
                !source.HasSeatedClothOutfitSamples && !target.HasSeatedClothOutfitSamples &&
                SameDigest(SourceGeometry, source.InsetGeometryDigest) && SameDigest(TargetGeometry, target.InsetGeometryDigest) &&
                SameDigest(TargetFile, targetModel.SourceDigest?.Value) && SameDigest(WearerFile, wearer.SourceDigest?.Value) &&
                string.Equals(SourceClothPose, source.SeatedClothPoseDigest, StringComparison.OrdinalIgnoreCase);
        }

        internal bool ValidSample(int vertexCount, CpuSkinnedMesh.InsetRun[] sample)
        {
            if (sample == null)
                return false;

            foreach (var (start, count, metres) in sample)
            {
                if (!CpuSkinnedMesh.ValidInsetRun(vertexCount, start, count, metres, MaximumDepth))
                    return false;
            }

            return true;
        }

        private static bool SameDigest(string expected, string actual) =>
            actual != null && string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase);

        internal static CoveredPoseInset Parse(JsonNode node)
        {
            if (node is not JsonObject entry || !ReadInt(entry["source_layer"], out int sourceLayer) ||
                !ReadInt(entry["target_layer"], out int targetLayer) ||
                sourceLayer is < 1 or > 25 || targetLayer is < 0 or > 25 || sourceLayer == targetLayer ||
                !ReadDigest(entry["source_geometry_sha256"], out string sourceGeometry) ||
                !ReadDigest(entry["target_geometry_sha256"], out string targetGeometry) ||
                !ReadDigest(entry["target_file_sha256"], out string targetFile) ||
                !ReadDigest(entry["wearer_sha256"], out string wearerFile) ||
                entry["seat_samples"] is not JsonArray samples || samples.Count is < 1 or > MaxBlend)
                return null;

            var byBlend = new CpuSkinnedMesh.InsetRun[MaxBlend + 1][];
            string sourceClothPose = null;
            if (entry.TryGetPropertyValue("source_cloth_pose_sha256", out JsonNode clothPose) &&
                !ReadDigest(clothPose, out sourceClothPose))
                return null;
            foreach (JsonNode sample in samples)
            {
                if (sample is not JsonObject frame || !ReadInt(frame["blend"], out int blend) ||
                    blend is < 1 or > MaxBlend || byBlend[blend] != null ||
                    frame["runs"] is not JsonArray rows || rows.Count is < 1 or > 16384)
                    return null;

                var runs = new CpuSkinnedMesh.InsetRun[rows.Count];
                int end = 0;
                for (int i = 0; i < rows.Count; i++)
                {
                    if (rows[i] is not JsonArray row || row.Count != 3 ||
                        !ReadInt(row[0], out int start) || !ReadInt(row[1], out int count) ||
                        start < end || count <= 0 || start > int.MaxValue - count ||
                        row[2] is not JsonValue offset || !offset.TryGetValue(out float metres) ||
                        !float.IsFinite(metres) || metres >= 0 || metres < -MaximumDepth)
                        return null;
                    runs[i] = new CpuSkinnedMesh.InsetRun(start, count, metres);
                    end = start + count;
                }

                byBlend[blend] = runs;
            }
            return new CoveredPoseInset(sourceLayer, targetLayer, sourceGeometry, targetGeometry, targetFile, wearerFile,
                byBlend, sourceClothPose);
        }

        // Exclude the inset metadata itself from the binding, while pinning the
        // covering mesh's separately authored seated geometry byte stream.
        internal static string DigestClothPose(JsonObject pose)
        {
            var data = new StringBuilder()
                .Append(pose["wearer_sha256"].GetValue<string>()).Append('\n')
                .Append(pose["source_geometry_sha256"].GetValue<string>()).Append('\n')
                .Append(pose["source_layer"].GetValue<int>()).Append('\n');
            foreach (JsonNode sample in (JsonArray)pose["samples"])
                data.Append(sample["blend"].GetValue<int>()).Append('\n')
                    .Append(sample["deltas_mm"].GetValue<string>()).Append('\n');
            return Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(data.ToString()))).ToLowerInvariant();
        }

        private static bool ReadInt(JsonNode node, out int value)
        {
            value = 0;
            return node is JsonValue entry && entry.TryGetValue(out value);
        }

        private static bool ReadDigest(JsonNode node, out string value)
        {
            value = null;
            if (node is not JsonValue entry || !entry.TryGetValue(out value) || value?.Length != 64)
                return false;
            foreach (char digit in value)
                if (!Uri.IsHexDigit(digit)) return false;
            return true;
        }
    }

    // Posed triangle normals belong to geometry. Lighting continues to use the
    // existing skinned normals without this worker-local displacement.
    internal sealed class PosedInsetSurface
    {
        private readonly Dictionary<Vector3, int> _welds = new();
        private int[] _groups = Array.Empty<int>();
        private Vector3[] _normalSums = Array.Empty<Vector3>();
        private bool[] _splitDisagrees = Array.Empty<bool>();

        internal void Apply(Vector3[] positions, int[] indices, float[] inset)
        {
            int count = positions.Length;
            if (_groups.Length < count)
            {
                _groups = new int[count];
                _normalSums = new Vector3[count];
                _splitDisagrees = new bool[count];
            }
            _welds.Clear();
            Array.Clear(_normalSums, 0, count);
            Array.Clear(_splitDisagrees, 0, count);

            for (int i = 0; i < count; i++)
            {
                Vector3 p = positions[i] * 1_000_000f;
                var key = new Vector3(MathF.Round(p.X), MathF.Round(p.Y), MathF.Round(p.Z));
                if (!_welds.TryGetValue(key, out int group))
                {
                    group = i;
                    _welds.Add(key, group);
                }
                _groups[i] = group;
                _splitDisagrees[group] |= inset[i] != inset[group];
            }

            for (int i = 0; i < indices.Length; i += 3)
            {
                int a = indices[i], b = indices[i + 1], c = indices[i + 2];
                if (inset[a] == 0 && inset[b] == 0 && inset[c] == 0)
                    continue;

                Vector3 area = Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]);
                _normalSums[_groups[a]] += area;
                _normalSums[_groups[b]] += area;
                _normalSums[_groups[c]] += area;
            }

            for (int i = 0; i < count; i++)
            {
                int group = _groups[i];
                Vector3 outward = _normalSums[group];
                float length = outward.Length();
                if (inset[i] < 0 && !_splitDisagrees[group] && length > 1e-10f && float.IsFinite(length))
                    positions[i] += outward * (inset[i] / length);
            }
        }
    }
}
