// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text.Json;
using GUO.Configuration;

namespace GUO.Renderer.Uohd.Skeletal
{
    using Vector3 = System.Numerics.Vector3;
    internal static class LyingDownPoses
    {
        private static readonly object _gate = new();
        private static string _root;
        private static long _generation = -1;
        private static bool _available;
        private static readonly Dictionary<string, Matrix4x4[]> _jointLocals = new(StringComparer.Ordinal);
        private static readonly Dictionary<Skeleton, Matrix4x4[][]> _skeletonTracks = new();

        internal static bool Available
        {
            get
            {
                EnsureLoaded();
                return _available;
            }
        }

        private static void EnsureLoaded()
        {
            string root = GltfAssetManager.Root;
            if (string.IsNullOrEmpty(root))
                root = Path.Combine(Settings.GlobalSettings.UltimaOnlineDirectory ?? string.Empty, "models3d");
            root = Path.GetFullPath(root);

            lock (_gate)
            {
                if (_root == root && _generation == GltfAssetManager.Generation) return;
                _root = root;
                _generation = GltfAssetManager.Generation;
                _jointLocals.Clear();
                _skeletonTracks.Clear();
                _available = false;

                string path = Path.Combine(root, "lying_down_poses.json");
                if (!File.Exists(path)) return;

                try
                {
                    using var stream = File.OpenRead(path);
                    using var doc = JsonDocument.Parse(stream);
                    foreach (var prop in doc.RootElement.EnumerateObject())
                    {
                        string jointName = prop.Name;
                        int count = prop.Value.GetArrayLength();
                        var matrices = new Matrix4x4[count];
                        int idx = 0;
                        foreach (var frameElem in prop.Value.EnumerateArray())
                        {
                            var tElem = frameElem.GetProperty("t");
                            var rElem = frameElem.GetProperty("r");
                            var sElem = frameElem.GetProperty("s");
                            Vector3 t = new(tElem[0].GetSingle(), tElem[1].GetSingle(), tElem[2].GetSingle());
                            Quaternion r = new(rElem[0].GetSingle(), rElem[1].GetSingle(), rElem[2].GetSingle(), rElem[3].GetSingle());
                            Vector3 s = new(sElem[0].GetSingle(), sElem[1].GetSingle(), sElem[2].GetSingle());
                            matrices[idx++] = Matrix4x4.CreateScale(s) * Matrix4x4.CreateFromQuaternion(r) * Matrix4x4.CreateTranslation(t);
                        }
                        _jointLocals[jointName] = matrices;
                    }
                    _available = _jointLocals.Count > 0;
                }
                catch
                {
                    _available = false;
                }
            }
        }

        // The source ends with pointed toes. Roll the boot up about the
        // ankle as the heel settles, preserving the full-length skeleton.
        internal static Matrix4x4 SettleFoot(Matrix4x4 local, int frame)
        {
            float angle = -MathF.PI / 8 * RestPoseMath.Ease((frame - 6) / 7f);
            return Matrix4x4.CreateRotationX(angle) * local;
        }

        internal static bool TryGetLocals(Skeleton skeleton, byte lieBlend, Matrix4x4[] locals)
        {
            if (!Available) return false;
            int frameIdx = Math.Clamp((int)lieBlend, 0, 16);
            Matrix4x4[][] track;
            lock (_gate)
            {
                if (!_skeletonTracks.TryGetValue(skeleton, out track))
                {
                    int n = skeleton.Names.Length;
                    track = new Matrix4x4[17][];
                    for (int f = 0; f < 17; f++)
                    {
                        track[f] = new Matrix4x4[n];
                        for (int i = 0; i < n; i++)
                        {
                            string name = skeleton.Names[i];
                            if (_jointLocals.TryGetValue(name, out var matrices) && f < matrices.Length)
                            {
                                track[f][i] = name is "foot_l" or "foot_r" ? SettleFoot(matrices[f], f) : matrices[f];
                            }
                            else
                                track[f][i] = skeleton.RestLocal[i];
                        }
                    }
                    _skeletonTracks[skeleton] = track;
                }
            }

            var frameMats = track[frameIdx];
            int count = Math.Min(frameMats.Length, locals.Length);
            Array.Copy(frameMats, 0, locals, 0, count);
            return true;
        }
    }
}
