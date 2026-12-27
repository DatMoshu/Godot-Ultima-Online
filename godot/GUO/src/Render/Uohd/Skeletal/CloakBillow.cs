// SPDX-License-Identifier: BSD-2-Clause

using System;
using System.Numerics;
using System.Text.Json.Nodes;
using GUO.Assets;
using Uohd.Dances;
using Uohd.Physics;

namespace GUO.Renderer.Uohd.Skeletal
{
    using Vector3 = System.Numerics.Vector3;
    using Vector2 = System.Numerics.Vector2;
    internal readonly struct CloakBillow
    {
        private static readonly Vector3 RearYoke = new Vector3(0f, 1.32f, -0.30f);
        private readonly float _phase;
        private readonly int _frameCount;
        private readonly float _framePosition;
        private readonly bool _mounted;
        private readonly bool _allowFittedPitch;
        private readonly Matrix4x4? _shoulderMotion;
        private readonly float _stream, _pitchSin, _pitchCos;
        private readonly Quaternion _swing;
        internal readonly bool WearerMotion;
        internal bool Streaming => _stream > 0;

        internal CloakBillow(float framePosition, int frameCount, bool mounted, bool allowFittedPitch = false,
            Matrix4x4? shoulderMotion = null)
        {
            _phase = MathF.Tau * framePosition / frameCount;
            _framePosition = framePosition;
            _frameCount = frameCount;
            _mounted = mounted;
            _allowFittedPitch = !mounted && allowFittedPitch;
            _shoulderMotion = shoulderMotion;
            _stream = 1f;
            _swing = Quaternion.Identity;
        }

        // Secondary motion on clips supplied by the wearer. Keep the skinned
        // drape for slower moves and transition to the running ribbon at speed.
        internal CloakBillow(CloakMotion motion, bool mounted, Matrix4x4? shoulderMotion)
            : this(motion.Cycles, 1, mounted, shoulderMotion: shoulderMotion)
        {
            WearerMotion = true;
            _stream = motion.Stream;
            (_pitchSin, _pitchCos) = MathF.SinCos(motion.Pitch);
            _swing = Quaternion.CreateFromYawPitchRoll(0, motion.Lift, motion.Sway);
            if (shoulderMotion is Matrix4x4 torso && _swing != Quaternion.Identity)
            {
                // A dancer can turn through a full circle within one clip.
                var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(torso.M31, torso.M33));
                _swing = turn * _swing * Quaternion.Conjugate(turn);
            }
        }

        internal static Vector2[] ReadPitchTrack(JsonNode node)
        {
            if (node is not JsonArray samples || samples.Count is < 2 or > 64)
                return null;
            var track = new Vector2[samples.Count];
            for (int i = 0; i < track.Length; i++)
            {
                if (samples[i] is not JsonArray pair || pair.Count != 2 ||
                    pair[0] is not JsonValue first || !first.TryGetValue(out float shoulder) ||
                    pair[1] is not JsonValue second || !second.TryGetValue(out float hem) ||
                    !float.IsFinite(shoulder) || !float.IsFinite(hem) ||
                    MathF.Abs(shoulder) > 0.22f || MathF.Abs(hem) > 0.22f)
                    return null;
                track[i] = new Vector2(shoulder, hem);
            }
            return track;
        }

        /// <summary>
        /// Optional per-asset rear-panel profile: the cloak's own bind centre
        /// depth (Z) sampled every <c>step_m</c> metres of drop below the rear
        /// yoke. Without it the trail measures cross-section depth against the
        /// flared body-400 reference, which makes a cloak that hangs close to
        /// the back dive below the ribbon and then flatten into a hinge.
        /// </summary>
        internal static CloakTrailDepth ReadDepthProfile(JsonNode node)
        {
            if (node is not JsonObject profile ||
                profile["step_m"] is not JsonValue stepValue || !stepValue.TryGetValue(out float step) ||
                !float.IsFinite(step) || step < 0.01f || step > 0.20f ||
                profile["z"] is not JsonArray samples || samples.Count is < 2 or > 64)
                return null;
            var depth = new float[samples.Count];
            for (int i = 0; i < depth.Length; i++)
            {
                if (samples[i] is not JsonValue value || !value.TryGetValue(out float z) ||
                    !float.IsFinite(z) || z > -0.05f || z < -0.90f)
                    return null;
                depth[i] = z;
            }
            return new CloakTrailDepth(step, depth);
        }

        private Vector2 Pitch(Vector2[] track)
        {
            if (!_allowFittedPitch || track == null || track.Length != _frameCount)
                return Vector2.Zero;
            float frame = Math.Clamp(_framePosition, 0f, _frameCount);
            int floor = (int)frame;
            return Vector2.Lerp(track[floor % _frameCount], track[(floor + 1) % _frameCount], frame - floor);
        }

        internal static bool UsesWearerMotion(byte action, bool mounted) => mounted
            // A rear shares the standing jump ID, but the rider stays seated.
            ? action is JumpWire.HorseRunAction or JumpWire.HorseWalkAction
            : action is >= JumpWire.StandingAction and <= JumpWire.LandingAction
                or >= JumpWire.WalkTakeoffAction and <= JumpWire.WalkLandingAction
                or 247 or 249 or 248
                || DanceWire.IsDance(action);

        internal static bool Applies(byte action, bool mounted) => UsesWearerMotion(action, mounted) ||
            (mounted ? action == (byte)PeopleAnimationGroup.OnmountRideFast
                : action is (byte)PeopleAnimationGroup.RunUnarmed or (byte)PeopleAnimationGroup.RunArmed);


        internal bool FitMesh(CpuSkinnedMesh mesh, Vector3[] positions, Vector3[] normals)
        {
            Vector3[] bind = mesh.Positions;
            // Follow the skinned rear yoke, including rider/seat elevation. The
            // clasp and yoke themselves keep their authored pose.
            Vector3 shift = default;
            float total = 0f;
            float panelMin = float.PositiveInfinity, panelMax = float.NegativeInfinity;
            for (int i = 0; i < bind.Length; i++)
            {
                Vector3 delta = bind[i] - RearYoke;
                if (WearerMotion && delta.Y < -.25f)
                {
                    panelMin = Math.Min(panelMin, bind[i].Z);
                    panelMax = Math.Max(panelMax, bind[i].Z);
                }
                float distance = MathF.Abs(delta.X) + 3f * MathF.Abs(delta.Y) + MathF.Abs(delta.Z);
                float weight = MathF.Max(0f, 0.13f - distance);
                shift += (positions[i] - bind[i]) * weight;
                total += weight;
            }

            // On the close-fitting cloak even the centre of a pleat may
            // cross Z=0. A back-plane cutoff would leave strips of the hem
            // attached to the legs when the rest of the panel lifts.
            bool closeFit = panelMax > -.1f;
            Vector3 yoke;
            if (total > 0f)
                yoke = RearYoke + shift / total;
            else if (_shoulderMotion is Matrix4x4 shoulder)
                // A simplified mesh can span the yoke with triangles and have no vertices there.
                yoke = Vector3.Transform(closeFit ? RearYoke with { Z = -.14f } : RearYoke, shoulder);
            else
                return false;

            Vector2 pitch = Pitch(mesh.CloakRunPitch);
            float? closeDepth = closeFit ? (panelMin + panelMax) * .5f : null;
            for (int i = 0; i < bind.Length; i++)
            {
                if (_swing != Quaternion.Identity)
                {
                    float weight = Smooth((RearYoke.Y - bind[i].Y) / .85f);
                    if (weight > 0)
                    {
                        var rotation = Quaternion.Lerp(Quaternion.Identity, _swing, weight);
                        positions[i] = yoke + Vector3.Transform(positions[i] - yoke, rotation);
                        normals[i] = Vector3.Transform(normals[i], rotation);
                    }
                }
                if (_stream > 0)
                    Trail(yoke, bind[i], mesh.Normals[i], pitch, mesh.CloakTrailDepth, closeDepth, ref positions[i], ref normals[i]);
            }
            return true;
        }

        private void Trail(Vector3 yoke, Vector3 bind, Vector3 bindNormal, Vector2 pitch, CloakTrailDepth profile,
            float? closeDepth, ref Vector3 position, ref Vector3 normal)
        {
            float length = RearYoke.Y - bind.Y;
            if (length <= 0f || !closeDepth.HasValue && bind.Z >= -0.10f)
                return;

            // The unsupported panel follows one continuous ribbon. Use the same
            // travelling wave on both sides so the hems do not flap independently.
            float freedom = _stream * Smooth(length / 0.20f);
            if (!closeDepth.HasValue) freedom *= Smooth((-0.10f - bind.Z) / 0.09f);
            float progress = length / 1.02f;
            float wavePhase = _phase - (_mounted ? 0f : 0.8f) - 1.4f * progress;
            (float waveSin, float wave) = MathF.SinCos(wavePhase);
            float reach = _mounted ? 1.03f : 0.92f;
            float drop = _mounted ? 0.39f : 0.17f;
            float amplitude = _mounted ? 0.034f : 0.085f;
            float rear = progress * (reach + 0.045f * wave);
            float fall = progress * (drop + amplitude * wave);
            float tangent = wave + 1.4f * progress * waveSin;
            float slope = (drop + amplitude * tangent) / (reach + 0.045f * tangent);
            float sin = 1f / MathF.Sqrt(1f + slope * slope), cos = slope * sin;
            if (WearerMotion)
            {
                (fall, rear) = (fall * _pitchCos - rear * _pitchSin, rear * _pitchCos + fall * _pitchSin);
                (sin, cos) = (sin * _pitchCos + cos * _pitchSin, cos * _pitchCos - sin * _pitchSin);
            }
            else if (pitch != Vector2.Zero)
            {
                // Integrate a linear pitch change in two equal length segments.
                // Their rotations preserve each segment length and local pleats.
                float t = Math.Clamp(progress, 0f, 1f);
                float change = (pitch.Y - pitch.X) * t;
                (float earlySin, float earlyCos) = MathF.SinCos(pitch.X + 0.25f * change);
                (float lateSin, float lateCos) = MathF.SinCos(pitch.X + 0.75f * change);
                float arcSin = 0.5f * (earlySin + lateSin), arcCos = 0.5f * (earlyCos + lateCos);
                (fall, rear) = (fall * arcCos - rear * arcSin, rear * arcCos + fall * arcSin);
                (float endSin, float endCos) = MathF.SinCos(pitch.X + change);
                (sin, cos) = (sin * endCos + cos * endSin, cos * endCos - sin * endSin);
            }

            // Carry the bind-space pleats and cross-section into the ribbon's
            // local frame. Taper the outer hems slightly as the cloth streams back.
            // A declared profile keeps the panel's centre on the ribbon so only
            // pleats and the wrapped side hems are carried as cross-section.
            // Mounted ride-fast keeps the flared reference its drop/reach were fitted with.
            float reference = !_mounted && profile != null
                ? profile.At(length)
                : closeDepth ?? RearYoke.Z - 0.19f * Smooth(length / 0.47f);
            float depth = bind.Z - reference;
            Vector3 trail = yoke + new Vector3(
                bind.X * (1f - 0.10f * progress),
                -fall - depth * sin,
                -rear + depth * cos);
            position = Vector3.Lerp(position, trail, freedom);
            Vector3 turned = new Vector3(bindNormal.X, cos * bindNormal.Y - sin * bindNormal.Z, sin * bindNormal.Y + cos * bindNormal.Z);
            normal = Vector3.Lerp(normal, turned, freedom);
        }

        // Assets fitted to other bodies retain their authored cloth motion and
        // the original additive bend. The rear-yoke fit uses body 400 dimensions.
        internal void Bend(Vector3 bind, ref Vector3 position, ref Vector3 normal)
        {
            float length = 1.43f - bind.Y;
            if (length <= 0f || bind.Z >= -0.02f) return;

            float rear = Smooth((-0.02f - bind.Z) / 0.08f);
            float progress = Math.Clamp(length / 0.88f, 0f, 1f);
            float wave = MathF.Sin(_phase - 1.9f * progress + 3f * bind.X);
            float fold = MathF.Cos(15f * bind.X + 1.2f * progress - 0.3f * wave);
            float bend = progress * rear * ((_mounted ? 1.05f : 0.82f) + 0.14f * wave + 0.055f * fold);
            if (bend < 1e-4f) return;

            float drape = _mounted ? 0.85f : -0.10f;
            (float sinStart, float cosStart) = MathF.SinCos(drape);
            (float sinEnd, float cosEnd) = MathF.SinCos(drape + bend);
            float radius = length / bend;
            position.Y += radius * (bend * cosStart - (sinEnd - sinStart));
            position.Z += radius * (bend * sinStart - (cosStart - cosEnd));

            (float sin, float cos) = MathF.SinCos(bend);
            normal = new Vector3(normal.X, cos * normal.Y - sin * normal.Z, sin * normal.Y + cos * normal.Z);
        }

        private static float Smooth(float value)
        {
            float t = Math.Clamp(value, 0f, 1f);
            return t * t * (3f - 2f * t);
        }
    }

    internal sealed class CloakTrailDepth
    {
        private readonly float _step;
        private readonly float[] _z;

        internal CloakTrailDepth(float step, float[] z)
        {
            _step = step;
            _z = z;
        }

        /// <summary>Linear interpolation, clamped to the first and last sample.</summary>
        internal float At(float drop)
        {
            float x = Math.Clamp(drop / _step, 0f, _z.Length - 1);
            int i = Math.Min((int)x, _z.Length - 2);
            return _z[i] + (_z[i + 1] - _z[i]) * (x - i);
        }
    }
}
