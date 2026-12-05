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
/// L4 Lab: world-space volumetric smoke, lamp-lit drifting ground fog with
/// volumetric light shafts, dust motes inside light beams, and rising fire embers.
/// Off by default (<see cref="Active"/> == false).
/// </summary>
public static class VolumetricsLab
{
    private struct Puff
    {
        public Vector3 Pos;
        public Vector3 Vel;
        public float Age;
        public float Lifetime;
        public float BaseSize;
        public float Phase;
        public bool IsFireSmoke;
    }

    private struct FogBank
    {
        public Vector3 BasePos;
        public float RadiusPx;
        public float Phase;
        public float Speed;
    }

    private struct Mote
    {
        public Vector3 BasePos;
        public float Phase;
        public float Speed;
    }

    private struct Ember
    {
        public Vector3 Pos;
        public Vector3 Vel;
        public float Age;
        public float Lifetime;
        public float Phase;
    }

    private struct LightSample
    {
        public Vector3 Pos;
        public Color Color;
        public float Radius;
    }

    private static readonly List<Puff> _smoke = new(128);
    private static readonly List<FogBank> _fog = new(48);
    private static readonly List<Mote> _motes = new(128);
    private static readonly List<Ember> _embers = new(64);
    private static readonly List<LightSample> _sceneLights = new(64);
    private static readonly List<RealtimeLightField.Source> _frameLights = new(4);

    private static Transform2D _cameraMatrix = Transform2D.Identity;
    private static Vector2 _cameraOffset;
    private static float _worldTargetW = 1280f;
    private static float _worldTargetH = 720f;
    private static float _time;
    private static float _smokeAccum;
    private static float _emberAccum;
    private static readonly Random _rng = new(7717);

    private static ImageTexture _softDisc;
    private static ImageTexture _lightShaft;

    public static bool Active { get; set; }
    internal static IReadOnlyList<RealtimeLightField.Source> FrameLights => _frameLights;

    public static void Reset()
    {
        _smoke.Clear();
        _fog.Clear();
        _motes.Clear();
        _embers.Clear();
        _sceneLights.Clear();
        _frameLights.Clear();
        _time = 0f;
        _smokeAccum = 0f;
        _emberAccum = 0f;
    }

    public static void InitBritainPlaza()
    {
        Reset();
        var rng = new Random(4041);

        // Drifting ground fog banks across plaza & adjacent grass
        for (int i = 0; i < 36; i++)
        {
            _fog.Add(new FogBank
            {
                BasePos = new Vector3(
                    1429.0f + (float)rng.NextDouble() * 14.5f,
                    1692.5f + (float)rng.NextDouble() * 10.5f,
                    1.0f + (float)rng.NextDouble() * 1.5f),
                RadiusPx = 46f + (float)rng.NextDouble() * 34f,
                Phase = (float)(rng.NextDouble() * Math.PI * 2.0),
                Speed = 0.35f + (float)rng.NextDouble() * 0.35f
            });
        }

        // Dust motes floating in plaza air (illuminated near light beams)
        for (int i = 0; i < 110; i++)
        {
            _motes.Add(new Mote
            {
                BasePos = new Vector3(
                    1430.0f + (float)rng.NextDouble() * 13.0f,
                    1692.5f + (float)rng.NextDouble() * 9.5f,
                    2.5f + (float)rng.NextDouble() * 14.0f),
                Phase = (float)(rng.NextDouble() * Math.PI * 2.0),
                Speed = 0.5f + (float)rng.NextDouble() * 0.8f
            });
        }

        // Pre-warm smoke & embers so frame 0 is already alive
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
        _sceneLights.Clear();
        for (int i = 0; i < sources.Length && _sceneLights.Count < 48; i++)
        {
            ref readonly var s = ref sources[i];
            _sceneLights.Add(new LightSample
            {
                Pos = new Vector3(s.X + s.OffsetX + 0.5f, s.Y + s.OffsetY + 0.5f, s.Z + 10f),
                Color = s.Color,
                Radius = MathF.Max(2f, s.Radius)
            });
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
            0.0f, 0.0f, LightCurve.C, 2.5f * flicker));

        // Spawn chimney smoke & campfire smoke
        _smokeAccum += dt;
        while (_smokeAccum >= 0.08f)
        {
            _smokeAccum -= 0.08f;
            // Bank chimney/roof-edge plume
            _smoke.Add(new Puff
            {
                Pos = new Vector3(1437.5f + (float)(_rng.NextDouble() - 0.5) * 0.25f, 1692.5f + (float)(_rng.NextDouble() - 0.5) * 0.25f, 21.5f),
                Vel = new Vector3(0.42f + (float)_rng.NextDouble() * 0.20f, -0.25f + (float)(_rng.NextDouble() - 0.5) * 0.15f, 5.2f),
                Age = 0f,
                Lifetime = 3.4f + (float)_rng.NextDouble() * 0.8f,
                BaseSize = 14f,
                Phase = (float)(_rng.NextDouble() * Math.PI * 2.0),
                IsFireSmoke = false
            });
            // Campfire smoke plume
            _smoke.Add(new Puff
            {
                Pos = new Vector3(1434.5f + (float)(_rng.NextDouble() - 0.5) * 0.30f, 1697.5f + (float)(_rng.NextDouble() - 0.5) * 0.30f, 3.0f),
                Vel = new Vector3(0.28f + (float)(_rng.NextDouble() - 0.5) * 0.20f, -0.18f + (float)(_rng.NextDouble() - 0.5) * 0.20f, 6.0f),
                Age = 0f,
                Lifetime = 2.6f + (float)_rng.NextDouble() * 0.7f,
                BaseSize = 12f,
                Phase = (float)(_rng.NextDouble() * Math.PI * 2.0),
                IsFireSmoke = true
            });
        }

        for (int i = _smoke.Count - 1; i >= 0; i--)
        {
            Puff p = _smoke[i];
            p.Age += dt;
            if (p.Age >= p.Lifetime) { _smoke.RemoveAt(i); continue; }
            float curl = MathF.Sin(_time * 2.1f + p.Phase + p.Age * 1.8f) * 0.32f;
            p.Pos += new Vector3(p.Vel.X + curl, p.Vel.Y - curl * 0.6f, p.Vel.Z) * dt;
            _smoke[i] = p;
        }

        // Spawn rising fire embers
        _emberAccum += dt;
        while (_emberAccum >= 0.045f)
        {
            _emberAccum -= 0.045f;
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

    private static Color SampleLights(Vector3 pos, Color baseAmbient)
    {
        float r = baseAmbient.R, g = baseAmbient.G, b = baseAmbient.B;
        for (int i = 0; i < _sceneLights.Count; i++)
        {
            LightSample l = _sceneLights[i];
            float d = (l.Pos.X - pos.X) * (l.Pos.X - pos.X) + (l.Pos.Y - pos.Y) * (l.Pos.Y - pos.Y);
            float r2 = l.Radius * l.Radius;
            if (d >= r2) continue;
            float w = 1f - d / r2;
            w *= w;
            r += l.Color.R * w * 0.85f;
            g += l.Color.G * w * 0.85f;
            b += l.Color.B * w * 0.85f;
        }
        return new Color(Math.Clamp(r, 0f, 1f), Math.Clamp(g, 0f, 1f), Math.Clamp(b, 0f, 1f));
    }

    public static void DrawPostLight(UltimaBatcher2D batcher, GUO.Compat.Rectangle gameWorldOnScreen)
    {
        if (!Active)
            return;

        _softDisc ??= CreateSoftDiscTexture();
        _lightShaft ??= CreateLightShaftTexture();

        // 1. Drifting ground fog lit by nearby lamps/fire
        var moonFog = new Color(0.24f, 0.30f, 0.42f);
        for (int i = 0; i < _fog.Count; i++)
        {
            FogBank f = _fog[i];
            Vector3 p = new(
                f.BasePos.X + MathF.Sin(_time * f.Speed + f.Phase) * 0.85f,
                f.BasePos.Y + MathF.Cos(_time * f.Speed * 0.7f + f.Phase) * 0.55f,
                f.BasePos.Z);
            Color lit = SampleLights(p, moonFog);
            Vector2 sc = ProjectToScreen(p, gameWorldOnScreen);
            int rw = (int)MathF.Round(f.RadiusPx * 2.2f);
            int rh = (int)MathF.Round(f.RadiusPx * 0.95f);
            Texture2D tinted = SolidColorTextureCache.GetTexture(new GUO.Compat.Color(
                (byte)(lit.R * 255), (byte)(lit.G * 255), (byte)(lit.B * 255)));
            // Use soft disc with alpha modulation via premultiplied white + tinted overlay
            batcher.Draw(_softDisc, new GUO.Compat.Rectangle((int)sc.X - rw / 2, (int)sc.Y - rh / 2, rw, rh),
                new Vector3(0, 0, 0.22f), 0f);
            batcher.SetBlendState(BlendState.Additive);
            batcher.Draw(_softDisc, new GUO.Compat.Rectangle((int)sc.X - rw / 2, (int)sc.Y - rh / 2, rw, rh),
                new Vector3(0, 0, (lit.R + lit.G * 0.8f) * 0.12f), 0f);
            batcher.SetBlendState(null);
            _ = tinted;
        }

        // 2. Volumetric light shafts through fog (additive cones under lamps & fire)
        batcher.SetBlendState(BlendState.Additive);
        DrawShaft(batcher, gameWorldOnScreen, new Vector3(1438.5f, 1695.5f, 15f), 84, 130, 0.22f);
        DrawShaft(batcher, gameWorldOnScreen, new Vector3(1432.5f, 1699.5f, 15f), 84, 130, 0.20f);
        DrawShaft(batcher, gameWorldOnScreen, new Vector3(1434.5f, 1697.5f, 11f), 96, 120, 0.24f);

        // 3. Dust motes illuminated inside light beams
        Texture2D moteTex = SolidColorTextureCache.GetTexture(new GUO.Compat.Color(255, 232, 175));
        for (int i = 0; i < _motes.Count; i++)
        {
            Mote m = _motes[i];
            Vector3 p = new(
                m.BasePos.X + MathF.Sin(_time * m.Speed + m.Phase) * 0.65f,
                m.BasePos.Y + MathF.Cos(_time * m.Speed * 0.8f + m.Phase) * 0.65f,
                m.BasePos.Z + MathF.Sin(_time * 0.9f + m.Phase) * 1.1f);
            Color lit = SampleLights(p, Colors.Black);
            float lum = lit.R * 0.4f + lit.G * 0.45f + lit.B * 0.15f;
            if (lum < 0.08f) continue;
            Vector2 sc = ProjectToScreen(p, gameWorldOnScreen);
            int sz = lum > 0.45f ? 3 : 2;
            batcher.Draw(moteTex, new GUO.Compat.Rectangle((int)sc.X, (int)sc.Y, sz, sz),
                new Vector3(0, 0, Math.Clamp(lum * 0.95f, 0f, 0.85f)), 0f);
        }

        // 4. Campfire core glow & rising embers
        Texture2D fireCore = SolidColorTextureCache.GetTexture(new GUO.Compat.Color(255, 190, 75));
        Texture2D emberHot = SolidColorTextureCache.GetTexture(new GUO.Compat.Color(255, 225, 130));
        Texture2D emberRed = SolidColorTextureCache.GetTexture(new GUO.Compat.Color(255, 110, 30));
        Vector2 fireSc = ProjectToScreen(new Vector3(1434.5f, 1697.5f, 2.5f), gameWorldOnScreen);
        batcher.Draw(_softDisc, new GUO.Compat.Rectangle((int)fireSc.X - 18, (int)fireSc.Y - 14, 36, 28),
            new Vector3(0, 0, 0.55f), 0f);
        batcher.Draw(fireCore, new GUO.Compat.Rectangle((int)fireSc.X - 4, (int)fireSc.Y - 4, 8, 8),
            new Vector3(0, 0, 0.85f), 0f);

        for (int i = 0; i < _embers.Count; i++)
        {
            Ember e = _embers[i];
            float t = Math.Clamp(e.Age / e.Lifetime, 0f, 1f);
            float fade = (1f - t) * (0.75f + 0.25f * MathF.Sin(_time * 18f + e.Phase));
            Vector2 sc = ProjectToScreen(e.Pos, gameWorldOnScreen);
            batcher.Draw(emberRed, new GUO.Compat.Rectangle((int)sc.X - 2, (int)sc.Y - 2, 5, 5),
                new Vector3(0, 0, 0.45f * fade), 0f);
            batcher.Draw(emberHot, new GUO.Compat.Rectangle((int)sc.X - 1, (int)sc.Y - 1, 2, 2),
                new Vector3(0, 0, 0.95f * fade), 0f);
        }
        batcher.SetBlendState(null);

        // 5. Volumetric curling smoke puffs (chimney + campfire)
        for (int i = 0; i < _smoke.Count; i++)
        {
            Puff p = _smoke[i];
            float t = Math.Clamp(p.Age / p.Lifetime, 0f, 1f);
            float alpha = MathF.Sin(t * MathF.PI) * (p.IsFireSmoke ? 0.34f : 0.42f);
            if (alpha <= 0.01f) continue;
            Vector2 sc = ProjectToScreen(p.Pos, gameWorldOnScreen);
            int sz = (int)MathF.Round(p.BaseSize * (0.9f + t * 2.4f));
            batcher.Draw(_softDisc, new GUO.Compat.Rectangle((int)sc.X - sz / 2, (int)sc.Y - sz / 2, sz, sz),
                new Vector3(0, 0, alpha), 0f);
        }
    }

    private static void DrawShaft(UltimaBatcher2D batcher, GUO.Compat.Rectangle screenRect, Vector3 topWorld, int w, int h, float alpha)
    {
        Vector2 topSc = ProjectToScreen(topWorld, screenRect);
        batcher.Draw(_lightShaft, new GUO.Compat.Rectangle((int)topSc.X - w / 2, (int)topSc.Y, w, h),
            new Vector3(0, 0, alpha), 0f);
    }

    private static ImageTexture CreateSoftDiscTexture()
    {
        const int S = 64;
        byte[] rgba = new byte[S * S * 4];
        for (int y = 0; y < S; y++)
        for (int x = 0; x < S; x++)
        {
            float dx = (x - (S - 1) * 0.5f) / (S * 0.5f);
            float dy = (y - (S - 1) * 0.5f) / (S * 0.5f);
            float r2 = dx * dx + dy * dy;
            float a = Math.Max(0f, 1f - r2);
            a = a * a;
            int idx = (y * S + x) * 4;
            byte v = (byte)(215 * a);
            rgba[idx] = v;
            rgba[idx + 1] = v;
            rgba[idx + 2] = (byte)(225 * a);
            rgba[idx + 3] = (byte)(255 * a);
        }
        using Image img = Image.CreateFromData(S, S, false, Image.Format.Rgba8, rgba);
        return ImageTexture.CreateFromImage(img);
    }

    private static ImageTexture CreateLightShaftTexture()
    {
        const int W = 64, H = 128;
        byte[] rgba = new byte[W * H * 4];
        for (int y = 0; y < H; y++)
        {
            float v = y / (float)(H - 1); // 0 at top, 1 at ground
            float vertFade = MathF.Sin(v * MathF.PI) * (1f - 0.35f * v);
            float halfWidth = 0.18f + 0.78f * v;
            for (int x = 0; x < W; x++)
            {
                float nx = MathF.Abs((x - (W - 1) * 0.5f) / (W * 0.5f));
                float horiz = Math.Max(0f, 1f - nx / halfWidth);
                float a = horiz * horiz * vertFade;
                int idx = (y * W + x) * 4;
                rgba[idx] = (byte)(255 * a);
                rgba[idx + 1] = (byte)(220 * a);
                rgba[idx + 2] = (byte)(155 * a);
                rgba[idx + 3] = (byte)(255 * a);
            }
        }
        using Image img = Image.CreateFromData(W, H, false, Image.Format.Rgba8, rgba);
        return ImageTexture.CreateFromImage(img);
    }
}
#endif
