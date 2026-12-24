// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using GUO.Configuration;

namespace GUO.Renderer.Uohd.Skeletal
{
    internal readonly record struct MountSeatSample(float TranslationY, float ScreenY);

    // Immutable, hash-bound opt-in attachment correction. The frozen skeletons and
    // mount geometry are unchanged; all rider meshes receive the same translation.
    internal sealed class MountSeatTrack
    {
        internal readonly int FrameCount;
        internal readonly ulong Signature;
        private readonly MountSeatSample[] _samples;
        internal MountSeatTrack(int count, ulong signature, MountSeatSample[] samples)
        {
            FrameCount = count; Signature = signature; _samples = (MountSeatSample[])samples.Clone();
        }
        internal MountSeatSample Sample(float frame, bool loop)
        {
            if (!float.IsFinite(frame)) return default;
            frame = loop ? ((frame % FrameCount) + FrameCount) % FrameCount : Math.Clamp(frame, 0, FrameCount - 1);
            float position = frame * 8;
            int i = Math.Min((int)position, _samples.Length - 2);
            float t = position - i;
            var a = _samples[i]; var b = _samples[i + 1];
            return new MountSeatSample(a.TranslationY + (b.TranslationY - a.TranslationY) * t,
                a.ScreenY + (b.ScreenY - a.ScreenY) * t);
        }
    }

    internal static class MountSeats
    {
        private static readonly object _gate = new();
        private static string _root;
        private static long _generation = -1;
        private static Dictionary<(ushort, ushort, byte), MountSeatTrack> _tracks = new();

        // The seat of a rider (400/401) on a mount with a model, per mounted walk, run and stand.
        // An alias body (bodies/body_<id>.json) uses its model's tracks.
        internal static MountSeatTrack Get(ushort mountBody, ushort riderBody, byte riderAction)
        {
            if (riderBody is not (400 or 401) || riderAction is not (23 or 24 or 25)) return null;
            string root = GltfAssetManager.Root;
            if (string.IsNullOrEmpty(root)) root = Path.Combine(Settings.GlobalSettings.UltimaOnlineDirectory ?? string.Empty, "models3d");
            root = Path.GetFullPath(root);
            lock (_gate)
            {
                // Root reload is the existing asset invalidation boundary. Missing metadata
                // is cached too, keeping ordinary unmodified assets free of per-draw I/O.
                if (_root != root || _generation != GltfAssetManager.Generation)
                {
                    _root = root; _generation = GltfAssetManager.Generation;
                    _tracks = Load(root);
                }
                return _tracks.TryGetValue((mountBody, riderBody, riderAction), out var track) ? track : null;
            }
        }

        // Pure file/format validation is separate from graphics and runtime caches for tests.
        // Any malformed track or mismatched binding disables the whole optional document.
        internal static Dictionary<(ushort, ushort, byte), MountSeatTrack> Load(string root)
        {
            var result = new Dictionary<(ushort, ushort, byte), MountSeatTrack>();
            string path = Path.Combine(root, "mount_seats.json");
            if (!File.Exists(path)) return result;
            try
            {
                byte[] bytes = File.ReadAllBytes(path);
                using var doc = JsonDocument.Parse(bytes);
                var data = doc.RootElement;
                if (data.GetProperty("version").GetInt32() != 1) return result;
                var bindings = data.GetProperty("bindings");
                var mounts = new HashSet<ushort>();
                foreach (var mount in bindings.GetProperty("mounts").EnumerateObject())
                {
                    if (!ushort.TryParse(mount.Name, out ushort body) || !Bound(root, mount.Value, body)) return result;
                    mounts.Add(body);
                }
                if (mounts.Count == 0 ||
                    !Bound(root, bindings.GetProperty("riders").GetProperty("400"), 400) ||
                    !Bound(root, bindings.GetProperty("riders").GetProperty("401"), 401)) return result;
                ulong signature = BinaryPrimitives.ReadUInt64LittleEndian(SHA256.HashData(bytes));
                foreach (var row in data.GetProperty("tracks").EnumerateArray())
                {
                    ushort mount = row.GetProperty("mount_body").GetUInt16(), rider = row.GetProperty("rider_body").GetUInt16();
                    byte action = row.GetProperty("rider_action").GetByte();
                    int count = row.GetProperty("frame_count").GetInt32();
                    if (!mounts.Contains(mount) || rider is not (400 or 401) || action is not (23 or 24 or 25) ||
                        count != (action == 25 ? 1 : 5) || row.GetProperty("sample_step").GetSingle() != .125f)
                        return new();
                    var values = row.GetProperty("samples");
                    if (values.GetArrayLength() != count * 8 + 1) return new();
                    var samples = new MountSeatSample[values.GetArrayLength()];
                    int i = 0;
                    foreach (var value in values.EnumerateArray())
                    {
                        float frame = value.GetProperty("frame").GetSingle();
                        float y = value.GetProperty("translation_y_m").GetSingle(), screen = value.GetProperty("screen_y_px").GetSingle();
                        if (!float.IsFinite(frame) || frame != i * .125f || !float.IsFinite(y) || !float.IsFinite(screen) ||
                            MathF.Abs(y) > .5f || MathF.Abs(screen) > 200f) return new();
                        samples[i++] = new MountSeatSample(y, screen);
                    }
                    if (MathF.Abs(samples[0].TranslationY - samples[^1].TranslationY) > 1e-6f ||
                        MathF.Abs(samples[0].ScreenY - samples[^1].ScreenY) > 1e-6f ||
                        !result.TryAdd((mount, rider, action), new MountSeatTrack(count, signature, samples))) return new();
                }
                if (result.Count != 6 * mounts.Count) return new();
                AddAliases(root, result);
                return result;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException or FormatException or OverflowException)
            {
                return new();
            }
        }

        // Alias bodies (bodies/body_<id>.json, {"model": "body_<model>.glb", ...}) share their
        // model's geometry and clips, and so its seats.
        private static void AddAliases(string root, Dictionary<(ushort, ushort, byte), MountSeatTrack> result)
        {
            string folder = Path.Combine(root, "bodies");
            if (!Directory.Exists(folder)) return;
            foreach (string path in Directory.EnumerateFiles(folder, "body_*.json"))
            {
                if (!ushort.TryParse(Path.GetFileNameWithoutExtension(path).Substring(5), out ushort alias)) continue;
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
                    string model = doc.RootElement.GetProperty("model").GetString();
                    if (model == null || !model.StartsWith("body_") || !model.EndsWith(".glb") ||
                        !ushort.TryParse(model.Substring(5, model.Length - 9), out ushort target)) continue;
                    foreach (var ((mount, rider, action), track) in new List<KeyValuePair<(ushort, ushort, byte), MountSeatTrack>>(result))
                        if (mount == target) result.TryAdd((alias, rider, action), track);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException)
                {
                }
            }
        }

        private static bool Bound(string root, JsonElement binding, ushort body)
        {
            string expected = Path.GetFullPath(Path.Combine(root, "bodies", $"body_{body}.glb"));
            string relative = binding.GetProperty("path").GetString();
            if (string.IsNullOrEmpty(relative) || Path.IsPathRooted(relative)) return false;
            string path = Path.GetFullPath(Path.Combine(root, relative));
            string hash = binding.GetProperty("sha256").GetString();
            return path == expected && File.Exists(path) && hash?.Length == 64 &&
                string.Equals(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))), hash, StringComparison.OrdinalIgnoreCase);
        }
    }
}
