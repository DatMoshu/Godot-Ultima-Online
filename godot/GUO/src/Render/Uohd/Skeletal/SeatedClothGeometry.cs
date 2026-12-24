// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Numerics;
using System.Text.Json.Nodes;
using GUO.Game.Data;

namespace GUO.Renderer.Uohd.Skeletal
{
    using Vector3 = System.Numerics.Vector3;
    using Vector2 = System.Numerics.Vector2;
    // Authored deformed-space cloth samples for the unmounted rest path.
    // Standing and mounted morphs stay on the existing model clips.
    internal sealed class SeatedClothGeometry
    {
        private readonly record struct Offset(int Vertex, Vector3 Metres);
        private readonly record struct Sample(int Blend, Offset[] Offsets);
        private readonly record struct OutfitCurve(int Layer, string FileDigest, string GeometryDigest, Sample[] Samples);
        private readonly string _wearerDigest;
        private readonly string _sourceGeometryDigest;
        private readonly int _layer;
        private readonly Sample[] _samples;
        private readonly OutfitCurve[] _outfits;

        private SeatedClothGeometry(string wearer, string source, int layer, Sample[] samples, OutfitCurve[] outfits)
        {
            _wearerDigest = wearer;
            _sourceGeometryDigest = source;
            _layer = layer;
            _samples = samples;
            _outfits = outfits;
        }

        internal bool Matches(string wearer, int layer, CpuSkinnedMesh mesh) =>
            layer == _layer && string.Equals(wearer, _wearerDigest, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(mesh.InsetGeometryDigest, _sourceGeometryDigest, StringComparison.OrdinalIgnoreCase);

        internal static SeatedClothGeometry Parse(JsonNode value, int vertexCount)
        {
            if (value is not JsonObject entry ||
                entry["wearer_sha256"] is not JsonValue wearerValue || !wearerValue.TryGetValue(out string wearer) || !Digest(wearer) ||
                entry["source_geometry_sha256"] is not JsonValue geometryValue || !geometryValue.TryGetValue(out string geometry) || !Digest(geometry) ||
                entry["source_layer"] is not JsonValue layerValue || !layerValue.TryGetValue(out int layer) ||
                (Layer)layer is not (Layer.Robe or Layer.Skirt or Layer.Cloak))
                return null;
            Sample[] samples = ReadSamples(entry["samples"], vertexCount);
            if (samples == null)
                return null;
            var outfits = Array.Empty<OutfitCurve>();
            if (entry.TryGetPropertyValue("outfit_samples", out JsonNode alternatives))
            {
                if (alternatives is not JsonArray rows || rows.Count is < 1 or > 8)
                    return null;
                outfits = new OutfitCurve[rows.Count];
                var identities = new HashSet<(int, string)>();
                for (int i = 0; i < rows.Count; ++i)
                {
                    if (rows[i] is not JsonObject outfit ||
                        outfit["lower_layer"] is not JsonValue lowerValue || !lowerValue.TryGetValue(out int lower) ||
                        (Layer)lower is not (Layer.Pants or Layer.Legs) ||
                        outfit["lower_file_sha256"] is not JsonValue fileValue || !fileValue.TryGetValue(out string file) || !Digest(file) ||
                        outfit["lower_geometry_sha256"] is not JsonValue lowerGeometryValue ||
                        !lowerGeometryValue.TryGetValue(out string lowerGeometry) || !Digest(lowerGeometry) ||
                        !identities.Add((lower, file.ToLowerInvariant())) ||
                        ReadSamples(outfit["samples"], vertexCount) is not Sample[] curve)
                        return null;
                    outfits[i] = new OutfitCurve(lower, file, lowerGeometry, curve);
                }
            }
            return new SeatedClothGeometry(wearer, geometry, layer, samples, outfits);
        }

        private static Sample[] ReadSamples(JsonNode value, int vertexCount)
        {
            if (value is not JsonArray rows || rows.Count is < 1 or > 16)
                return null;
            var samples = new Sample[rows.Count];
            int lastBlend = 0;
            for (int i = 0; i < rows.Count; ++i)
            {
                if (rows[i] is not JsonObject row ||
                    row["blend"] is not JsonValue blendValue || !blendValue.TryGetValue(out int blend) || blend <= lastBlend || blend > 16 ||
                    row["deltas_mm"] is not JsonValue data || !data.TryGetValue(out string encoded) ||
                    encoded == null || encoded.Length > ((Math.Min(vertexCount, 65536) * 8L + 2) / 3) * 4)
                    return null;

                byte[] packed;
                try { packed = Convert.FromBase64String(encoded); }
                catch (FormatException) { return null; }
                if (packed.Length % 8 != 0)
                    return null;
                var offsets = new Offset[packed.Length / 8];
                int lastVertex = -1;
                for (int j = 0; j < offsets.Length; ++j)
                {
                    ReadOnlySpan<byte> item = packed.AsSpan(j * 8, 8);
                    int vertex = BinaryPrimitives.ReadUInt16LittleEndian(item);
                    var delta = new Vector3(
                        BinaryPrimitives.ReadInt16LittleEndian(item[2..]),
                        BinaryPrimitives.ReadInt16LittleEndian(item[4..]),
                        BinaryPrimitives.ReadInt16LittleEndian(item[6..])) * .001f;
                    if (vertex <= lastVertex || vertex >= vertexCount || delta.LengthSquared() > .65f * .65f)
                        return null;
                    offsets[j] = new Offset(vertex, delta);
                    lastVertex = vertex;
                }
                samples[i] = new Sample(blend, offsets);
                lastBlend = blend;
            }
            return samples[^1].Blend == 16 ? samples : null;
        }

        private static bool Digest(string value)
        {
            if (value == null || value.Length != 64)
                return false;
            foreach (char c in value)
                if (!char.IsAsciiHexDigit(c))
                    return false;
            return true;
        }

        private Sample[] CurveFor(IReadOnlyList<(GltfModel Model, ushort Hue, bool Partial, int Layer)> equipment)
        {
            if (equipment == null || _outfits.Length == 0)
                return _samples;
            GltfModel lower = null;
            int lowerLayer = 0;
            foreach (var entry in equipment)
            {
                if ((Layer)entry.Layer is not (Layer.Pants or Layer.Legs))
                    continue;
                // A single-layer proof does not certify a second armored layer over trousers.
                if (lower != null)
                    return _samples;
                lower = entry.Model;
                lowerLayer = entry.Layer;
            }
            if (lower?.Meshes.Count != 1)
                return _samples;
            foreach (OutfitCurve candidate in _outfits)
                if (lowerLayer == candidate.Layer &&
                    string.Equals(lower.SourceDigest?.Value, candidate.FileDigest, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(lower.Meshes[0].InsetGeometryDigest, candidate.GeometryDigest, StringComparison.OrdinalIgnoreCase))
                    return candidate.Samples;
            return _samples;
        }

        internal void Apply(byte blend, Vector3[] points, Vector3[] normals, int[] faces, int count,
            IReadOnlyList<(GltfModel Model, ushort Hue, bool Partial, int Layer)> equipment = null, Vector3[] chairRobe = null)
        {
            if (blend is 0 or > 16)
                return;
            Sample[] samples = CurveFor(equipment);
            Sample low = new(0, Array.Empty<Offset>()), high = samples[^1];
            foreach (Sample sample in samples)
            {
                if (sample.Blend >= blend)
                {
                    high = sample;
                    break;
                }
                low = sample;
            }
            float weight = (float)(blend - low.Blend) / (high.Blend - low.Blend);
            if (low.Offsets.Length == 0 && high.Offsets.Length == 0)
                return;

            Vector3[] before = ArrayPool<Vector3>.Shared.Rent(count);
            Vector3[] after = ArrayPool<Vector3>.Shared.Rent(count);
            try
            {
                Accumulate(points, faces, before, count);
                foreach (Offset offset in low.Offsets)
                    points[offset.Vertex] += (1f - weight) * offset.Metres;
                foreach (Offset offset in high.Offsets)
                    points[offset.Vertex] += weight * offset.Metres;
                if (chairRobe != null) ChairPose.Drape(points, chairRobe, blend);
                Accumulate(points, faces, after, count);

                TransportNormals(normals, before, after, count);
            }
            finally
            {
                ArrayPool<Vector3>.Shared.Return(before);
                ArrayPool<Vector3>.Shared.Return(after);
            }
        }

        // Transport authored split normals with the local surface rotation.
        internal static void TransportNormals(Vector3[] normals, Vector3[] before, Vector3[] after, int count)
        {
            for (int vertex = 0; vertex < count; ++vertex)
            {
                if (before[vertex] == after[vertex] || before[vertex].LengthSquared() <= 1e-16f ||
                    after[vertex].LengthSquared() <= 1e-16f)
                    continue;
                Vector3 a = Vector3.Normalize(before[vertex]), b = Vector3.Normalize(after[vertex]);
                float cosine = Vector3.Dot(a, b);
                if (cosine < -.999f)
                    continue;
                Vector3 axis = Vector3.Cross(a, b);
                Vector3 normal = normals[vertex];
                normals[vertex] = cosine * normal + Vector3.Cross(axis, normal) +
                    axis * (Vector3.Dot(axis, normal) / (1f + cosine));
            }
        }

        internal static void Accumulate(Vector3[] points, int[] faces, Vector3[] normals, int count)
        {
            Array.Clear(normals, 0, count);
            for (int f = 0; f < faces.Length; f += 3)
            {
                int a = faces[f], b = faces[f + 1], c = faces[f + 2];
                Vector3 normal = Vector3.Cross(points[b] - points[a], points[c] - points[a]);
                normals[a] += normal;
                normals[b] += normal;
                normals[c] += normal;
            }
        }
    }
}
