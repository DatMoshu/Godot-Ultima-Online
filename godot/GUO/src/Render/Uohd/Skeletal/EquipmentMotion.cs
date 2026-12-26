// SPDX-License-Identifier: BSD-2-Clause

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using SharpGLTF.Schema2;

namespace GUO.Renderer.Uohd.Skeletal
{
    // A reviewed item can rotate a wrist, forearm, or both on the same arm.
    // The shared animation still supplies every other channel, including fingers.
    internal sealed class EquipmentMotion
    {
        private readonly string _joint, _wearer;
        private readonly Dictionary<int, AnimationClip.Channel> _actions = new();
        private readonly Dictionary<int, AnimationClip.Channel> _paired = new();
        private readonly string _partner;
        private readonly ConcurrentDictionary<AnimationClip, AnimationClip> _clips = new();
        internal bool Left => _joint.EndsWith("_l", StringComparison.Ordinal);
        internal string SourceDigest { get; }

        private EquipmentMotion(string joint, string wearer, string sourceDigest)
        {
            _joint = joint;
            _partner = (joint.StartsWith("hand_", StringComparison.Ordinal) ? "lowerarm_" : "hand_") + joint[^1];
            _wearer = wearer;
            SourceDigest = sourceDigest;
        }

        internal static string Digest(string path)
        {
            using var stream = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        }

        internal static EquipmentMotion Load(string glb)
        {
            string path = Path.ChangeExtension(glb, "motion.json");
            if (!File.Exists(path)) return null;
            try
            {
                if (new FileInfo(path).Length > 128 * 1024)
                    throw new InvalidDataException("Oversized motion sidecar");
                byte[] bytes = File.ReadAllBytes(path);
                using var doc = JsonDocument.Parse(bytes);
                var root = doc.RootElement;
                string joint = root.GetProperty("joint").GetString();
                if (root.GetProperty("schema").GetString() != "uohd-standard-joint-motion-v1" ||
                    root.GetProperty("model_sha256").GetString() != Digest(glb) ||
                    joint is not ("hand_l" or "hand_r" or "lowerarm_l" or "lowerarm_r"))
                    throw new InvalidDataException("Incompatible equipment motion");
                var motion = new EquipmentMotion(joint, root.GetProperty("source_body_sha256").GetString(),
                    Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
                foreach (var track in root.GetProperty("tracks").EnumerateArray())
                {
                    int action = track.GetProperty("action").GetByte();
                    var timeKeys = track.GetProperty("times");
                    var rotations = track.GetProperty("xyzw");
                    int count = timeKeys.GetArrayLength();
                    if (count is 0 or > 1024 || count != rotations.GetArrayLength())
                        throw new InvalidDataException("Invalid motion key count");
                    var times = new float[count];
                    int t = 0;
                    foreach (var value in timeKeys.EnumerateArray()) times[t++] = value.GetSingle();
                    for (int i = 0; i < count; i++)
                    {
                        if (!float.IsFinite(times[i]) || times[i] < 0 ||
                            (i > 0 && times[i] <= times[i - 1])) throw new InvalidDataException("Invalid motion key");
                    }
                    motion._actions.Add(action, ReadChannel(times, rotations));
                    if (track.TryGetProperty("paired_xyzw", out var paired))
                        motion._paired.Add(action, ReadChannel(times, paired));
                }
                return motion;
            }
            catch (Exception error)
            {
                GltfAssetManager.Warn($"Equipment motion {path} skipped: {error.Message}");
                return null;
            }
        }

        private static AnimationClip.Channel ReadChannel(float[] times, JsonElement keys)
        {
            if (keys.GetArrayLength() != times.Length) throw new InvalidDataException("Mismatched joint timelines");
            var rotations = new Quaternion[times.Length];
            int i = 0;
            foreach (var key in keys.EnumerateArray())
            {
                if (key.GetArrayLength() != 4) throw new InvalidDataException("Invalid rotation key");
                var q = new Quaternion(key[0].GetSingle(), key[1].GetSingle(), key[2].GetSingle(), key[3].GetSingle());
                if (!(MathF.Abs(q.LengthSquared() - 1) < 0.0001f)) throw new InvalidDataException("Invalid motion rotation");
                rotations[i++] = q;
            }
            return new AnimationClip.Channel { Path = PropertyPath.rotation, Times = times, Rotations = rotations };
        }

        internal bool BindsTo(GltfModel body) =>
            body.SourceDigest.Value == _wearer && body.Skeleton.Index.ContainsKey(_joint)
            && (_paired.Count == 0 || body.Skeleton.Index.ContainsKey(_partner));

        internal bool Matches(GltfModel body, int action) => _actions.ContainsKey(action) && BindsTo(body);

        internal AnimationClip Apply(AnimationClip clip, GltfModel body, int action)
        {
            if (_clips.TryGetValue(clip, out var cached)) return cached;
            var patched = Replace(clip, body.Skeleton.Index[_joint], _actions[action]);
            if (_paired.TryGetValue(action, out var paired))
                patched = Replace(patched, body.Skeleton.Index[_partner], paired);
            return _clips.GetOrAdd(clip, patched);
        }

        private static AnimationClip Replace(AnimationClip clip, int node, AnimationClip.Channel track) =>
            clip.WithRotation(new AnimationClip.Channel
            {
                Node = node, Path = PropertyPath.rotation, Times = track.Times, Rotations = track.Rotations
            });
    }
}
