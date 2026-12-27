// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Collections.Generic;
using Godot;
using GUO.Game.Data;
using GUO.Game.GameObjects;

namespace GUO.Renderer.Uohd;

internal sealed partial class WorldView
{
    private readonly Dictionary<(Texture2D Texture, bool Emitter), WorldSurface> _actors = new();
    private Vector3 _actorCenter, _origin, _ray;
    private float _distance;
    private GameObject _picked;
    private int _layer;
    private bool _lying;
    private Vector3? _bed;       // the middle of the bed under the body that is being drawn

    private void DrawMobiles(Camera camera, UltimaBatcher2D batcher, Vector3 origin, Vector3 ray,
        ref float nearest, ref GameObject hit)
    {
        foreach (var surface in _actors.Values) surface.Reset();
        _origin = origin;
        _ray = ray;
        _distance = nearest;
        _picked = null;
        var pass = Mobile.Pass;
        Mobile.Pass = Mobile.DrawPass.Body;
        batcher.WorldView = this;
        try
        {
            _lying = true;
            foreach (var corpse in _corpses)
            {
                _actorCenter = Position(corpse) + TowardsCamera(FootLift + GroundAbove(corpse));
                _layer = 0;
                corpse.Draw(batcher, -22, -22, 0);
            }
            foreach (var mobile in _mobiles)
            {
                _lying = false;
                _bed = null;
                _actorCenter = Position(mobile);
                _layer = 0;
                ProjectAnchor(mobile, camera);
                mobile.Draw(batcher, -22 - (int)mobile.Offset.X, -22 - (int)(mobile.Offset.Y - mobile.Offset.Z),
                    mobile.CalculateDepthZ());
                if (_shaded && _outside < .75f &&
                    mobile.FindItemByLayer(Layer.TwoHanded) is { ItemData.IsLight: true } held &&
                    !(_useModels && mobile.World.Ships.Find(mobile)?.State.Pilot == mobile.Serial))
                    AddSource(_actorCenter, 14, held.Graphic, (byte)held.ItemData.LightIndex,
                        1 - Mathf.SmoothStep(.4f, .75f, _outside), true);
            }
        }
        finally
        {
            batcher.WorldView = null;
            Mobile.Pass = pass;
        }
        foreach (var surface in _actors.Values) surface.Upload();
        if (_picked != null) { nearest = _distance; hit = _picked; }
        FinishModels(ref nearest, ref hit);
    }

    /// <summary>
    ///     Puts a body without a 3D model to bed, as the last frame of UO's fall onto the back: the head points away from
    ///     its facing there. False when it isn't in a bed.
    /// </summary>
    internal bool LieDown(Mobile sleeper, ref byte group, ref byte frame, ref byte facing)
    {
        const byte OnTheBack = 22;
        const float Hips = .5f;     // tiles from the middle of a bed to where a 3D body has its hips
        const float Above = .55f;   // the bed is a picture that stands up in its tile, and the body has to be before it
        if (!sleeper.IsHuman || sleeper.IsGargoyle || sleeper.BedPose != BedPoseKind.Lying) return false;
        _bed = Position(sleeper) + Anchor(sleeper.BedPoseOffset) - (sleeper.BedPoseFacing == 4 ? Vector3.Right : Vector3.Back) * Hips
            + TowardsCamera(Above);
        _lying = true;
        (group, frame) = (OnTheBack, byte.MaxValue);        // drawing stops at the last frame there is
        facing = (byte)((sleeper.BedPoseFacing / 2 + 4 - FacingOffset) & 7);
        return true;
    }

    // Lifts something without moving it on the screen. A flat camera would carry it far away, so there it rises less.
    private Vector3 TowardsCamera(float lift)
    {
        var sight = _stretch.Inverse() * _camera.Basis.Z;
        return sight * (lift / Math.Max(sight.Y, .35f));
    }

    // A body lies level, and the ground around it may not. UO draws the body over its hill all the same, so it moves
    // towards the camera, along the line of sight, by as much as the ground rises above it. A bank higher than a tile
    // is not what it lies on.
    private static float GroundAbove(GameObject body)
    {
        const int Bank = 8;
        int rise = 0;
        for (int x = body.X - 1; x <= body.X + 2; x++)
        for (int y = body.Y - 1; y <= body.Y + 2; y++)
        {
            int above = body.World.Map.GetTileZ(x, y) - body.Z;
            if (above <= Bank) rise = Math.Max(rise, above);
        }
        return rise * Height;
    }

    internal void LayerSprite(GameObject owner, SpriteInfo sprite, int x, int y, bool flip, Vector3 hue,
        ushort id, byte group, byte dir, bool uop, int frame)
    {
        // ClassicUO renders fallback mobiles on the camera plane. Keeping
        // a vertical world card shortens the animal by cos(pitch).
        bool perspective = _mode == WorldProjection.Perspective;
        Vector3 up = perspective ? _camera.Basis.Y : Vector3.Up;
        Vector3 normal = perspective ? _camera.Basis.Z : _back;
        if (perspective && !_lying) y += 3; // undo the walking sprite's ground inset
        // A body lies on the ground, where UO's own angle shows it.
        if (_lying) (up, normal) = (-_back, Vector3.Up);
        // The first picture is the body. Its middle goes to the middle of the bed, from any side; the clothes follow it.
        if (_bed is { } bed && _layer == 0)
            _actorCenter = bed - (_right * (x + sprite.UV.Width / 2f) + _back * (y + sprite.UV.Height / 2f)) / Pixels;
        var center = _actorCenter + normal * (++_layer * .0015f);
        var surface = Surface(_actors, sprite.Texture);
        // Set both terrain sample bits together to select a point-sampled
        // sprite with no directional surface normal for local lighting.
        Card(surface, center, sprite, x, y, flip, new Vector2(hue.X, hue.Y + 96), up, normal);
        float depth = (center - _origin).Dot(normal) / _ray.Dot(normal);
        if (!(depth > 0 && depth < _distance)) return;
        Vector3 point = (_origin + _ray * depth - center) * Pixels;
        int px = Mathf.FloorToInt(point.Dot(_right) - x);
        int py = Mathf.FloorToInt(-point.Dot(up) - y);
        if ((uint)px >= sprite.UV.Width || (uint)py >= sprite.UV.Height) return;
        if (flip) px = sprite.UV.Width - 1 - px;
        if (!Client.Game.UO.Animations.PixelCheck(id, group, dir, uop, frame, px, py)) return;
        _distance = depth;
        _picked = owner;
    }
}
