// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Collections.Generic;
using System.Numerics;

namespace GUO.Renderer.Uohd.Skeletal
{
    using Vector3 = System.Numerics.Vector3;

    internal sealed partial class CpuSkinnedMesh
    {
        private bool? _closedShell;
        internal bool ClosedShell => _closedShell ??= IsClosedShell(Positions, Indices);
        private int[] _vertexFaceStart, _vertexFaces;
        private Vector3[] _faceNormals;
        internal Vector3[] CornerRgb;

        // A lined cloak has a single smooth normal even at folds where the
        // lining turns back onto the outer panel. At these corners, average
        // only incident faces on this side of ClassicUO's 60 degree crease.
        private void ShadeFolds(Matrix4x4 view, Vector3[] normals, Vector3 light, Vector3 half)
        {
            const float cos = .5f;
            if (_vertexFaceStart == null)
                BuildVertexFaces(Indices, VertexCount, out _vertexFaceStart, out _vertexFaces);
            _faceNormals ??= new Vector3[Indices.Length / 3];
            CornerRgb ??= new Vector3[Indices.Length];
            for (int j = 0; j < Indices.Length; j += 3)
            {
                Vector3 p = Posed[Indices[j]];
                _faceNormals[j / 3] = Vector3.Cross(Posed[Indices[j + 1]] - p, Posed[Indices[j + 2]] - p);
            }
            for (int corner = 0; corner < Indices.Length; corner++)
            {
                int v = Indices[corner];
                CornerRgb[corner] = ShadedRgb[v];
                Vector3 face = _faceNormals[corner / 3];
                float length = face.Length();
                if (length < 1e-12f || Vector3.Dot(normals[v], face) >= cos * length) continue;
                face /= length;
                Vector3 sum = Vector3.Zero;
                for (int j = _vertexFaceStart[v]; j < _vertexFaceStart[v + 1]; j++)
                {
                    Vector3 other = _faceNormals[_vertexFaces[j]];
                    if (Vector3.Dot(other, face) >= cos * other.Length()) sum += other;
                }
                Vector3 normal = sum.LengthSquared() > 1e-24f ? Vector3.Normalize(sum) : face;
                Shade(v, Vector3.TransformNormal(normal, view), light, half, Shading);
                (CornerRgb[corner], ShadedRgb[v]) = (ShadedRgb[v], CornerRgb[corner]);
            }
        }

        internal static bool IsClosedShell(Vector3[] positions, int[] indices)
        {
            if (positions == null || indices == null || indices.Length < 3 || indices.Length % 3 != 0)
                return false;

            var welded = new Dictionary<(long, long, long), int>(positions.Length);
            var weld = new int[positions.Length];
            for (int i = 0; i < positions.Length; i++)
            {
                Vector3 p = positions[i];
                var key = ((long)MathF.Round(p.X * 1e5f), (long)MathF.Round(p.Y * 1e5f), (long)MathF.Round(p.Z * 1e5f));
                if (!welded.TryGetValue(key, out weld[i]))
                    welded.Add(key, weld[i] = welded.Count);
            }

            var edges = new HashSet<(int, int)>(indices.Length);
            for (int t = 0; t < indices.Length; t += 3)
            {
                for (int k = 0; k < 3; k++)
                {
                    int a = weld[indices[t + k]], b = weld[indices[t + (k + 1) % 3]];
                    if (a == b || !edges.Add((a, b)))
                        return false;
                }
            }

            foreach ((int a, int b) in edges)
            {
                if (!edges.Contains((b, a)))
                    return false;
            }
            return true;
        }

        private static void BuildVertexFaces(int[] indices, int count, out int[] start, out int[] faces)
        {
            int used = indices.Length - indices.Length % 3;
            start = new int[count + 1];
            for (int c = 0; c < used; c++)
                if ((uint)indices[c] < (uint)count)
                    start[indices[c] + 1]++;
            for (int v = 0; v < count; v++)
                start[v + 1] += start[v];
            faces = new int[start[count]];
            int[] fill = (int[])start.Clone();
            for (int c = 0; c < used; c++)
                if ((uint)indices[c] < (uint)count)
                    faces[fill[indices[c]]++] = c / 3;
        }
    }
}
