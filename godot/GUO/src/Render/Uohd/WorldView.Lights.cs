// SPDX-License-Identifier: BSD-2-Clause
using System;
using Godot;
using GUO.Assets;
using GUO.Configuration;
using GUO.Game;
using GUO.Game.Data;
using GUO.Game.GameObjects;
using Uohd.World;

namespace GUO.Renderer.Uohd;

internal sealed partial class WorldView
{
    // Match WorldLighting3D.AddLight. Keep Godot's depth-tested shadow maps,
    // but use the actual light.mul footprint, flame height and colour ramp.
    private const int MaxLights = 24;
    private readonly record struct Source(Vector3 Point, float Flame, float Reach, bool Carried,
        float Energy, int Ramp, Vector4 Atlas);
    private readonly Image _lightImage = Image.CreateEmpty(3, MaxLights + 3, false, Image.Format.Rgbaf);
    private readonly ImageTexture _lightData = new();
    private Texture2D _lightAtlas;
    private float _outside;
    private readonly DirectionalLight3D _sun = new()
    {
        Visible = false, LightSpecular = 0, ShadowEnabled = true,
        DirectionalShadowBlendSplits = true, ShadowBias = .035f, ShadowNormalBias = .5f,
        SkyMode = DirectionalLight3D.SkyModeEnum.LightOnly
    };

    // The shard decides how bright the world is, by the Original view's rule (GameScene.UseLights and
    // PrepareLightsRendering): night sight, dungeons and the player's own light setting count here too.
    private static float ShardLight(World world, Profile profile)
    {
        var light = world.Light;
        bool dark = profile.UseCustomLightLevel ? light.Personal < light.Overall : light.RealPersonal < light.RealOverall;
        if (!dark || profile.UseAlternativeLights || world.Player.IsDead && profile.EnableBlackWhiteEffect) return 1;
        return Math.Clamp(light.IsometricLevel - (profile.UseDarkNights ? .04f : 0), 0, 1);
    }

    private CelestialCycle.Frame? UpdateDaylight(World world, Profile profile)
    {
        CelestialCycle.Frame? cycle = null;
        Vector3 ambient = Vector3.One * ShardLight(world, profile);
        _outside = ambient.X;
        bool direct = false;
        if (_shaded && profile.UseCelestialCycle)
        {
            // The local sky moves with longitude, but both Britannian moons
            // keep the same phase everywhere. Advance in whole game minutes.
            var utc = DateTime.UtcNow;
            var clock = world.CelestialClock;
            double local = Math.Floor(clock.LocalMinutes(utc, world.MapIndex, world.Player.X));
            double orbital = Math.Floor(clock.LocalMinutes(utc, 0, 0));
#if DEBUG
            if (Host.UohdShot.CelestialMinutes is { } fixedTime) local = orbital = fixedTime;
#endif
            var frame = CelestialCycle.Evaluate(local, world.MapIndex, orbital);
            cycle = frame;
            ambient = new Vector3(frame.Ambient.X, frame.Ambient.Y, frame.Ambient.Z);
            if (profile.UseDarkNights) ambient -= Vector3.One * .04f;
            var color = frame.DirectColor;
            _outside = Math.Max(ambient.X + color.X, Math.Max(ambient.Y + color.Y, ambient.Z + color.Z));
            if (color.LengthSquared() > .000001f)
            {
                // Map axes are east, south, up. Stretch the ray for Godot's
                // shadow map only. Lambert lighting uses the physical normal.
                var d = frame.Direction;
                var toSun = new Vector3(d.X, d.Z, d.Y);
                _sun.Basis = Basis.LookingAt(-(_stretch * toSun).Normalized(), Vector3.Up);
                _sun.DirectionalShadowMaxDistance = _camera.Position.Length() + 65;
                _lightImage.SetPixel(0, MaxLights + 2, new Color(toSun.X, toSun.Y, toSun.Z));
                _lightImage.SetPixel(1, MaxLights + 2, new Color(color.X, color.Y, color.Z));
                direct = true;
            }
        }
        if (_sun.Visible != direct) _sun.Visible = direct;
        if (ambient != _daylight)
        {
            _daylight = ambient;
            foreach (var material in _materials.Values) material.SetShaderParameter("daylight", ambient);
        }
        return cycle;
    }

    private static bool Forge(ushort id) => id is 0x0fb1 or 0x426d
        or >= 0x1996 and <= 0x199d or >= 0x19a2 and <= 0x19a9;

    // The way a wall sconce or wall torch faces, away from the tile edge it hangs on. Kept here rather than
    // read from the footprint table, which is optional: without it their light would fall from mid-tile.
    private static Vector3? Mounted(ushort id) => id switch
    {
        >= 0x09FB and <= 0x09FF or >= 0x0A0C and <= 0x0A0E => Vector3.Back,
        >= 0x0A02 and <= 0x0A04 or >= 0x0A07 and <= 0x0A09 => Vector3.Right,
        _ => null
    };

    private void AddFixture(GameObject obj, ushort id, in StaticTiles tile)
    {
        Vector3 at = Position(obj);
        float flame = Math.Clamp((int)tile.Height, 4, 20), energy = 1;
        int shape = obj is Item item ? item.LightID : tile.Layer;
        if (Forge(id))
        {
            shape = id == 0x0fb1 ? 2 : 29;
            if (id == 0x0fb1)
            {
                at += new Vector3(1.25f / 22, 0, 1.25f / 22);
                flame = 5.75f;
            }
            else if (id == 0x426d)
            {
                at -= new Vector3(.5f, 0, .5f);
                flame = 16;
            }
            else
            {
                energy = .47f;
                flame = 11.5f;
            }
        }
        else if (id is >= 0x3e02 and <= 0x3e0b or >= 0x3914 and <= 0x3929 or 0x0b1d)
            shape = 2;
        else if (shape == 0 && obj is Item { OnGround: true, IsMulti: false })
        {
            int fallback = tile.IsWearable ? tile.LightIndex : tile.Layer;
            if (fallback is 1 or 2 or 29) shape = fallback;
            if (id == 0x0b26 && shape == 29) energy = .15f;
        }

        if (Mounted(id) is { } facing)
        {
            at += facing * (3f / Shapes.Cells - .5f);
            flame = 4;
        }
        else flame = Math.Min(flame, CeilingClearance(obj));
        AddSource(at, flame, id, shape, energy, false);
    }

    private void AddSource(Vector3 at, float flame, ushort id, int shape, float energy, bool carried)
    {
        int ramp = 0;
        if (ProfileManager.CurrentProfile.UseColoredLights)
        {
            if (shape > 200)
            {
                ramp = shape - 200;
                shape = 1;
            }
            if (Forge(id) && id != 0x0fb1) ramp = id == 0x426d ? 2 : 30;
            else if (LightColors.GetHue(id, out ushort color, out bool hue)) ramp = hue ? -color : color;
        }
        if ((uint)shape >= LightsLoader.MAX_LIGHTS_DATA_INDEX_COUNT) return;
        ref readonly var sprite = ref Client.Game.UO.Lights.GetLight((uint)shape);
        if (sprite.Texture == null) return;
        if (_lightAtlas == null)
        {
            _lightAtlas = sprite.Texture;
            foreach (var material in _materials.Values) material.SetShaderParameter("light_atlas", _lightAtlas);
        }
        var uv = sprite.UV;
        float reach = uv.Width * .5f / Pixels;
        var rect = new Vector4(uv.X + uv.Width * .5f, uv.Y + uv.Height * .5f, uv.Width * .5f, uv.Height * .5f);
        _sources.Add(new(at + Vector3.Up * (flame * Height), flame * Height, reach, carried, energy, ramp, rect));
    }

    // Cover the full cylinder from the fixture's base to its flame, including
    // the projection stretch. The shader removes Godot's radial fade.
    private float LightRange(Source source) => (source.Reach + source.Flame) * _stretch.Y.Y * 1.1f;

    private void UploadLights(int count)
    {
        // A single shared table avoids updating every material every frame.
        // Rows 0 and MaxLights+1 convert between rendered and physical
        // units. The final row holds the directional light independently.
        var inverse = _stretch.Inverse();
        for (int axis = 0; axis < 3; axis++)
        {
            var v = inverse[axis];
            _lightImage.SetPixel(axis, 0, new Color(v.X, v.Y, v.Z));
            v = _stretch[axis];
            _lightImage.SetPixel(axis, MaxLights + 1, new Color(v.X, v.Y, v.Z));
        }
        for (int i = 0; i < count; i++)
        {
            var s = _sources[i];
            var p = s.Point - _target;
            var uv = s.Atlas;
            _lightImage.SetPixel(0, i + 1, new Color(p.X, p.Y, p.Z, s.Flame));
            _lightImage.SetPixel(1, i + 1, new Color(uv.X, uv.Y, uv.Z, uv.W));
            _lightImage.SetPixel(2, i + 1, new Color(s.Reach, s.Energy, s.Ramp, LightRange(s)));
        }
        _lightData.Update(_lightImage);
    }
}
