#if GUO_LABS
using System;
using System.Collections.Generic;
using Godot;
using GUO.Compat;
using GUO.Renderer;
using GUO.Renderer.Lights;
using Color = Godot.Color;

namespace GUO.Labs.Volumetrics;

/// <summary>
/// L4 Lab: depth-aware GPU raymarched ground fog, wall-occluded volumetric light shafts,
/// self-shadowed chimney &amp; campfire smoke, 3D beam dust motes, and rising embers.
/// Off by default (<see cref="Active"/> == false).
/// </summary>
public static class VolumetricsLab
{
    private struct Ember
    {
        public Vector3 Pos;
        public Vector3 Vel;
        public float Age;
        public float Lifetime;
        public float Phase;
    }

    private static readonly List<Ember> _embers = new(64);
    private static readonly List<RealtimeLightField.Source> _frameLights = new(4);
    private static readonly Vector4[] _lightPos = new Vector4[12];
    private static readonly Vector4[] _lightCol = new Vector4[12];
    private static int _lightCount;

    private static Transform2D _cameraMatrix = Transform2D.Identity;
    private static Vector2 _cameraOffset;
    private static float _worldTargetW = 1280f;
    private static float _worldTargetH = 720f;
    private static float _time;
    private static float _emberAccum;
    private static readonly Random _rng = new(7717);

    private static ShaderMaterial _material;

    public static bool Active { get; set; }
    public static float Daylight { get; set; } = 0.35f;
    internal static IReadOnlyList<RealtimeLightField.Source> FrameLights => _frameLights;

    public static void Reset()
    {
        _embers.Clear();
        _frameLights.Clear();
        _lightCount = 0;
        _time = 0f;
        _emberAccum = 0f;
    }

    public static void InitBritainPlaza()
    {
        Reset();
        Active = true;
        for (int i = 0; i < 120; i++)
            Step(1f / 60f);
    }

    public static void CaptureCamera(Transform2D matrix, Vector2 offset, float worldTargetW, float worldTargetH)
    {
        _cameraMatrix = matrix;
        _cameraOffset = offset;
        if (worldTargetW > 1f) _worldTargetW = worldTargetW;
        if (worldTargetH > 1f) _worldTargetH = worldTargetH;
    }

    internal static void CaptureSceneLights(ReadOnlySpan<RealtimeLightField.Source> sources)
    {
        // Keep top 12 brightest/nearest lights around Britain Bank plaza (1435, 1697)
        _lightCount = 0;
        for (int i = 0; i < sources.Length && _lightCount < 12; i++)
        {
            ref readonly var s = ref sources[i];
            float dx = s.X - 1435f;
            float dy = s.Y - 1697f;
            if (dx * dx + dy * dy > 256f) continue;
            _lightPos[_lightCount] = new Vector4(s.X + s.OffsetX + 0.5f, s.Y + s.OffsetY + 0.5f, s.Z + 10f, MathF.Max(2f, s.Radius));
            _lightCol[_lightCount] = new Vector4(s.Color.R, s.Color.G, s.Color.B, s.Energy);
            _lightCount++;
        }
    }

    public static void Step(float dt)
    {
        _frameLights.Clear();
        if (!Active)
            return;

        _time += dt;

        // Flickering campfire light at (1434.5, 1697.5, 2)
        float flicker = 0.90f + 0.10f * MathF.Sin(_time * 13.7f) + 0.06f * MathF.Cos(_time * 23.1f);
        _frameLights.Add(new RealtimeLightField.Source(
            1434, 1697, 2, 5,
            new Color(1.0f, 0.52f, 0.14f),
            0.0f, 0.0f, LightCurve.C, 2.8f * flicker));

        _emberAccum += dt;
        while (_emberAccum >= 0.04f)
        {
            _emberAccum -= 0.04f;
            _embers.Add(new Ember
            {
                Pos = new Vector3(1434.5f + (float)(_rng.NextDouble() - 0.5) * 0.45f, 1697.5f + (float)(_rng.NextDouble() - 0.5) * 0.45f, 2.0f),
                Vel = new Vector3((float)(_rng.NextDouble() - 0.5) * 0.7f, (float)(_rng.NextDouble() - 0.5) * 0.7f, 6.5f + (float)_rng.NextDouble() * 4.5f),
                Age = 0f,
                Lifetime = 1.6f + (float)_rng.NextDouble() * 0.9f,
                Phase = (float)(_rng.NextDouble() * Math.PI * 2.0)
            });
        }

        for (int i = _embers.Count - 1; i >= 0; i--)
        {
            Ember e = _embers[i];
            e.Age += dt;
            if (e.Age >= e.Lifetime) { _embers.RemoveAt(i); continue; }
            float swirl = MathF.Sin(_time * 5.0f + e.Phase + e.Age * 4.0f) * 0.65f;
            e.Pos += new Vector3(e.Vel.X + swirl, e.Vel.Y + MathF.Cos(_time * 4.2f + e.Phase) * 0.5f, e.Vel.Z) * dt;
            _embers[i] = e;
        }
    }

    private static Vector2 ProjectToScreen(Vector3 worldPos, GUO.Compat.Rectangle gameWorldOnScreen)
    {
        Vector2 worldPx = new(
            (worldPos.X - worldPos.Y) * 22f - _cameraOffset.X,
            (worldPos.X + worldPos.Y) * 22f - worldPos.Z * 4f - _cameraOffset.Y
        );
        Vector2 viewPx = _cameraMatrix * worldPx;
        float sx = gameWorldOnScreen.X + viewPx.X * (gameWorldOnScreen.Width / _worldTargetW);
        float sy = gameWorldOnScreen.Y + viewPx.Y * (gameWorldOnScreen.Height / _worldTargetH);
        return new Vector2(sx, sy);
    }

    internal static void DrawPostLight(
        UltimaBatcher2D batcher,
        GUO.Compat.Rectangle gameWorldOnScreen,
        Texture2D surfaceBuffer,
        Texture2D lightBuffer,
        Vector2I surfaceOrigin)
    {
        if (!Active)
            return;

        if (surfaceBuffer != null && lightBuffer != null)
        {
            if (_material == null)
            {
                _material = new ShaderMaterial
                {
                    Shader = GD.Load<Shader>("res://src/Labs/Volumetrics/volumetrics.gdshader")
                };
            }

            _material.SetShaderParameter("surface_buffer", surfaceBuffer);
            _material.SetShaderParameter("light_buffer", lightBuffer);
            _material.SetShaderParameter("surface_origin", new Vector2(surfaceOrigin.X, surfaceOrigin.Y));
            _material.SetShaderParameter("seconds", _time);
            _material.SetShaderParameter("daylight", Math.Clamp(Daylight, 0f, 1f));
            _material.SetShaderParameter("light_count", _lightCount);
            _material.SetShaderParameter("light_pos", _lightPos);
            _material.SetShaderParameter("light_col", _lightCol);

            batcher.DrawOverviewTexture(
                SolidColorTextureCache.GetTexture(GUO.Compat.Color.White),
                new Rect2(gameWorldOnScreen.X, gameWorldOnScreen.Y, gameWorldOnScreen.Width, gameWorldOnScreen.Height),
                _material);
        }

        // Crisp additive campfire core & rising embers
        batcher.SetBlendState(BlendState.Additive);
        Texture2D fireCore = SolidColorTextureCache.GetTexture(new GUO.Compat.Color(255, 195, 80));
        Texture2D emberHot = SolidColorTextureCache.GetTexture(new GUO.Compat.Color(255, 225, 130));
        Texture2D emberRed = SolidColorTextureCache.GetTexture(new GUO.Compat.Color(255, 110, 30));
        Vector2 fireSc = ProjectToScreen(new Vector3(1434.5f, 1697.5f, 2.5f), gameWorldOnScreen);
        batcher.Draw(fireCore, new GUO.Compat.Rectangle((int)fireSc.X - 4, (int)fireSc.Y - 4, 8, 8), new Vector3(0, 0, 0.85f), 0f);

        for (int i = 0; i < _embers.Count; i++)
        {
            Ember e = _embers[i];
            float t = Math.Clamp(e.Age / e.Lifetime, 0f, 1f);
            float fade = (1f - t) * (0.75f + 0.25f * MathF.Sin(_time * 18f + e.Phase));
            Vector2 sc = ProjectToScreen(e.Pos, gameWorldOnScreen);
            batcher.Draw(emberRed, new GUO.Compat.Rectangle((int)sc.X - 2, (int)sc.Y - 2, 5, 5), new Vector3(0, 0, 0.45f * fade), 0f);
            batcher.Draw(emberHot, new GUO.Compat.Rectangle((int)sc.X - 1, (int)sc.Y - 1, 2, 2), new Vector3(0, 0, 0.95f * fade), 0f);
        }
        batcher.SetBlendState(null);
    }
}
#endif
