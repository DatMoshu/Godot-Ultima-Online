// SPDX-License-Identifier: BSD-2-Clause
using System;
using Godot;
using GUO.Renderer.Uohd.Skeletal;

namespace GUO.Renderer.Uohd;

internal sealed partial class WorldView
{
    // Match the authored mobile camera independently of the terrain's vertical
    // stretch. Retain per-vertex depth for equipment, walls and picking.
    private readonly struct MobileProjection
    {
        internal readonly float Elevation;
        private readonly Vector3 _center, _right, _back, _up, _toward;
        private readonly float _placement, _sin, _cos, _inverseDistance;
        private readonly bool _physical;

        internal MobileProjection(WorldView world, ImpostorCamera camera, Vector3 center, Vector3 origin)
        {
            // Rasterize in actor-local space. Adding then subtracting a large
            // map coordinate can move samples across an outline or a cuff.
            _center = center - origin;
            _right = world._right;
            _back = world._back;
            _physical = world._sit > 0;
            Elevation = world._mode == WorldProjection.Dimetric ? MathF.PI / 6 :
                _physical && world._mode == WorldProjection.Perspective ? Mathf.DegToRad(world._pitch) : camera.Elevation;
            (_sin, _cos) = MathF.SinCos(Elevation);
            _placement = camera.PlacementX / Pixels;
            Basis inverse = world._stretch.Inverse();
            _up = inverse * world._camera.Basis.Y;
            _toward = inverse * world._camera.Basis.Z;
            // The native parallel renderer anchors walking art three pixels
            // above the tile centre. The perspective sprite sheet undoes it.
            if (!_physical && world._mode != WorldProjection.Perspective)
                _center += _up * (3f / Pixels);
            if (world._mode == WorldProjection.Perspective)
            {
                var ray = world._camera.Position + world._target - center;
                _inverseDistance = 1 / Math.Max(.1f, ray.Dot(_toward));
                _toward = ray * _inverseDistance;
            }
        }

        internal Vector3 Place(Vector3 offset)
        {
            // Seated poses must stay registered to the chair or helm.
            if (_physical) return _center + offset;
            float forward = offset.Dot(_back);
            float x = offset.Dot(_right) + _placement;
            float y = offset.Y * _cos - forward * _sin;
            float depth = forward * _cos + offset.Y * _sin;
            // Compensate for perspective along each ray. Scale varies with
            // distance to the feet, not with distance to individual body parts.
            return _center + (_right * x + _up * y) * (1 - depth * _inverseDistance) + _toward * depth;
        }
    }
}
