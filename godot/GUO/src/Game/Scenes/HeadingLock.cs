// SPDX-License-Identifier: BSD-2-Clause
// Shared by both clients. Edit UltimateProtocol/shared/camera/HeadingLock.cs.
using System;
#if GODOT
namespace GUO.Game.Scenes
#else
using Microsoft.Xna.Framework;
namespace ClassicUO.Game.Scenes
#endif
{
    // One lock per player or helm. A manual orbit establishes a new relative angle.
    internal sealed class HeadingLock(uint source, float yaw, float heading)
    {
        internal readonly uint Source = source;
        private float _referenceHeading = heading, _referenceYaw = yaw, _lastYaw = yaw, _velocity;
        private float? _boatYaw, _arrowYaw;
        private float? _dragStart, _aim;
        private byte _aimFacing;
        private bool _aiming;

        internal void BeginFrame(bool mouse, bool arrows)
        {
            _aiming = false;
            if (!mouse) StartMouse();
            if (!arrows || mouse) _arrowYaw = null;
        }

        internal float ArrowYaw(float current) => _arrowYaw ??= current;

        internal void StartMouse() => _boatYaw = _dragStart = null;

        // Keep the input axes fixed for this gesture. Feeding the moving camera's
        // inverse projection back into steering makes a stationary cursor turn forever.
        internal Vector2 BoatVector(float currentYaw, float x, float y, float verticalScale)
        {
            float angle = (_boatYaw ??= currentYaw) * (MathF.PI / 180f);
            var (sin, cos) = MathF.SinCos(angle);
            // Perspective foreshortens the ground by sin(pitch) at the player.
            // Bound the inverse near the horizon where the ground is edge-on.
            y /= Math.Max(.1f, verticalScale);
            return new Vector2(x * sin + y * cos, -x * cos + y * sin);
        }

        // A press walks forward. Only horizontal travel since that press turns
        // the player, independent of the camera's current pitch, yaw and lag.
        // A null drag means auto-run has taken over and the cursor is free.
        internal (byte Facing, float Offset) Steer(int? dragX, byte facing, float offset, bool subTile)
        {
            const int slop = 4;
            const float degreesPerPixel = .35f;
            float start = _dragStart ??= PlayerHeading(facing, offset);
            int dx = dragX.GetValueOrDefault();
            float angle = dragX.HasValue
                ? start + (dx - Math.Clamp(dx, -slop, slop)) * degreesPerPixel
                : _aim ?? start;

            // Give sector boundaries a little hysteresis so a shaky hand
            // doesn't keep sending alternating turn packets instead of walking.
            int stride = subTile ? 1 : 2;
            float step = stride * 22.5f;
            byte previous = _aim.HasValue ? _aimFacing : facing;
            float delta = MathF.IEEERemainder(angle - previous * 22.5f, 360f);
            if (previous % stride != 0 || MathF.Abs(delta) > step / 2 + 1.5f)
            {
                int sector = (int)MathF.Round(angle / step);
                previous = (byte)((sector * stride) & 15);
                delta = angle - sector * step;
            }
            _aiming = true;
            _aim = NormalizeYaw(angle);
            _aimFacing = previous;
            return (_aimFacing, delta);
        }

        // A new queued turn (keyboard, pathfinding, server correction) supersedes the aim.
        internal float PlayerHeading(byte requestedFacing, float offset)
        {
            if (!_aiming && requestedFacing != _aimFacing) _aim = null;
            return _aim ?? (requestedFacing * 22.5f + offset);
        }

        private static float NormalizeYaw(float yaw) => (yaw % 360 + 360) % 360;

        internal static float FollowYaw(float yaw, float previous, float heading) =>
            NormalizeYaw(yaw + (heading - previous));

        internal float Advance(float currentYaw, float newHeading, float seconds)
        {
            if (currentYaw != _lastYaw)
            {
                _referenceHeading = newHeading;
                _referenceYaw = currentYaw;
                _velocity = 0;
            }
            float target = FollowYaw(_referenceYaw, _referenceHeading, newHeading);

            // Exact critically damped spring on the shortest arc. Reach 95% in
            // about a quarter second, without snapping after a stalled frame.
            const float rate = 20f;
            float dt = Math.Clamp(seconds, 0, .05f);
            float error = MathF.IEEERemainder(currentYaw - target, 360f);
            float decay = MathF.Exp(-rate * dt);
            float change = (_velocity + rate * error) * dt;
            float remaining = (error + change) * decay;
            _velocity = (_velocity - rate * change) * decay;
            if (MathF.Abs(remaining) < .005f && MathF.Abs(_velocity) < .1f)
            {
                _velocity = 0;
                return _lastYaw = target;
            }
            return _lastYaw = NormalizeYaw(target + remaining);
        }
    }
}
