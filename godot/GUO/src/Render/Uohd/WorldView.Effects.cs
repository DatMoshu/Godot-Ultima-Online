// SPDX-License-Identifier: BSD-2-Clause
using System;
using Godot;
using GUO.Game.Data;
using GUO.Game.GameObjects;

namespace GUO.Renderer.Uohd;

// Spell effects, arrows and lightning, as GameEffectView and LightningEffectView draw them. They change with every
// frame, so they never join a chunk's geometry.
internal sealed partial class WorldView
{
    // How far an effect moves towards the camera. The art reaches 22 pixels below the middle of its tile, which has to
    // clear the floor.
    private const float EffectLead = 1.5f;

    private void Effect(GameEffect effect, ushort color)
    {
        if (effect.AnimationGraphic == 0xFFFF) return;
        bool bolt = effect is LightningEffect; // its pictures are gumps
        SpriteInfo sprite = bolt ? Client.Game.UO.Gumps.GetGump(effect.AnimationGraphic) : Client.Game.UO.Arts.GetArt(effect.AnimationGraphic);
        if (sprite.Texture == null) return;
        ref readonly var tile = ref Client.Game.UO.FileManager.TileData.StaticData[effect.Graphic];
        var hue = Hue(color, !bolt && tile.IsPartialHue);
        if (bolt || effect.Blend is GraphicEffectBlendMode.Screen or GraphicEffectBlendMode.ScreenMore) hue.X += WorldSurface.LightOnly;
        else if (tile.IsTranslucent || effect.Blend != GraphicEffectBlendMode.Normal) hue.X += WorldSurface.SeeThrough;
        if (bolt || tile.IsLight) hue.Y += 8; // it glows at night

        bool perspective = _mode == WorldProjection.Perspective;
        Vector3 up = perspective ? _camera.Basis.Y : Vector3.Up, normal = perspective ? _camera.Basis.Z : _back;
        // UO draws an effect over whoever it happens to. Along the line of sight it keeps its place in the picture.
        var at = Position(effect) + _stretch.Inverse() * _camera.Basis.Z * EffectLead;
        var surface = Surface(_dynamic.Surfaces, sprite.Texture, true);
        float x = -sprite.UV.Width * .5f, y = Foot - sprite.UV.Height;
        switch (effect)
        {
            case MovingEffect:
                // Upstream turns the art about its corner and makes up for it with 22 pixels to the right.
                at -= new Vector3(.5f, 0, -.5f);
                TurnedCard(surface, at, sprite, Heading(effect.AngleToTarget), hue, up, normal);
                break;
            case LightningEffect:
                Card(surface, at, sprite, x - 22, y - 44, false, hue, up, normal);
                break;
            case DragEffect: // it slides to the left, against its own offset
                Card(surface, at, sprite, x - 22 - 2 * effect.Offset.X, y - 22, false, hue, up, normal);
                break;
            default:
                Card(surface, at, sprite, x, y, false, hue, up, normal);
                break;
        }
        surface.Finish(effect);
    }

    // The angle of a flight is measured on UO's own picture. Lay that line on the ground and look at it from here.
    private float Heading(float angle)
    {
        var (y, x) = MathF.SinCos(angle);
        var line = new Vector3(x + y, 0, y - x);
        return MathF.Atan2(line.Dot(_back) * GroundDepth, line.Dot(_right));
    }

    // How much of its length a line across the ground keeps in the picture. UO's own angle keeps all of it.
    private float GroundDepth => _mode switch
    {
        WorldProjection.Classic => 1,
        WorldProjection.Dimetric => .5f,
        _ => MathF.Sin(Mathf.DegToRad(_pitch))
    };

    /// <summary>A way across the ground, turned so that UO's own angle would show it where this camera does.</summary>
    internal (int X, int Y) Turn(int x, int y)
    {
        var line = new Vector3(x, 0, y);
        float across = line.Dot(_right), down = line.Dot(_back) * GroundDepth;
        return (Mathf.RoundToInt((across + down) * .70711f), Mathf.RoundToInt((down - across) * .70711f));
    }

    private void TurnedCard(WorldSurface surface, Vector3 middle, SpriteInfo sprite, float angle, Vector2 hue, Vector3 up, Vector3 normal)
    {
        var rect = sprite.UV;
        var size = surface.AtlasSize(sprite.Texture);
        var (sin, cos) = MathF.SinCos(angle);
        int start = surface.Count;
        for (int i = 0; i < 4; i++)
        {
            int u = i % 2, v = i / 2;
            float x = (u - .5f) * rect.Width, y = (v - .5f) * rect.Height;
            var point = middle + (_right * (cos * x - sin * y) - up * (sin * x + cos * y)) / Pixels;
            surface.Vertex(point, normal, new Vector2(rect.X + u * rect.Width, rect.Y + v * rect.Height) / size, hue);
        }
        surface.Quad(start);
    }
}
