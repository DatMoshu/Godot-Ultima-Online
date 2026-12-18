#if GUO_LABS
using System;
using System.Collections.Generic;
using Godot;
using GUO.Compat;
using GUO.Renderer.Lights;
using GUO.Renderer.SpeedMode.PhysicalWorld;
using GUO.Renderer;
using Color = Godot.Color;

namespace GUO.Labs.Sparks;

/// <summary>
/// L4 Lab: gravity-driven sparks colliding against <see cref="PhysicalWorldSnapshot"/>
/// walls and floors, emitting tiny fading point lights and additive emissive points.
/// Off by default (<see cref="Active"/> == false).
/// </summary>
public static class SparksLab
{
    private struct Spark
    {
        public Vector3 Pos;
        public Vector3 PrevPos;
        public Vector3 Vel;
        public float Age;
        public float Lifetime;
        public float Intensity;
    }

    private static readonly List<Spark> _sparks = new(256);
    private static readonly List<RealtimeLightField.Source> _frameLights = new(16);
    private static readonly List<Vector3> _sceneLights = new(48);
    private static PhysicalWorldSnapshot _snapshot;
    private static Transform2D _cameraMatrix = Transform2D.Identity;
    private static Vector2 _cameraOrigin;
    private static float _worldTargetW = 1280f;
    private static float _worldTargetH = 720f;

    public static bool Active { get; set; }
    public static long WallBounces { get; private set; }
    public static long FloorBounces { get; private set; }
    public static int ActiveCount => _sparks.Count;

    internal static IReadOnlyList<RealtimeLightField.Source> FrameLights => _frameLights;

    public static void Reset()
    {
        _sparks.Clear();
        _frameLights.Clear();
        WallBounces = 0;
        FloorBounces = 0;
    }

    internal static void CaptureSnapshot(PhysicalWorldSnapshot snapshot)
    {
        if (snapshot != null)
            _snapshot = snapshot;
    }

    public static void CaptureCamera(Transform2D matrix, Vector2 origin, float worldTargetW, float worldTargetH)
    {
        _cameraMatrix = matrix;
        _cameraOrigin = origin;
        if (worldTargetW > 1f) _worldTargetW = worldTargetW;
        if (worldTargetH > 1f) _worldTargetH = worldTargetH;
    }

    /// <summary>
    /// Keeps up to 48 scene light positions from the speed-mode source list, as burst candidates for
    /// live play (<c>labs sparks on</c>). Called from GameScene under GUO_LABS before the lab's own lights are appended.
    /// </summary>
    internal static void CaptureSceneLights(ReadOnlySpan<RealtimeLightField.Source> sources)
    {
        _sceneLights.Clear();
        for (int i = 0; i < sources.Length && _sceneLights.Count < 48; i++)
        {
            ref readonly var s = ref sources[i];
            if (s.Energy <= 0f)
                continue;
            _sceneLights.Add(new Vector3(s.X + s.OffsetX + 0.5f, s.Y + s.OffsetY + 0.5f, s.Z + 1f));
        }
    }

    /// <summary>Picks a captured light within <paramref name="maxDist"/> tiles of (x, y), starting at a seeded index.</summary>
    internal static bool TryPickSceneLight(float x, float y, float maxDist, int seed, out Vector3 pos)
    {
        pos = default;
        int n = _sceneLights.Count;
        if (n == 0)
            return false;
        int start = seed % n;
        for (int k = 0; k < n; k++)
        {
            Vector3 c = _sceneLights[(start + k) % n];
            float dx = c.X - x;
            float dy = c.Y - y;
            if (dx * dx + dy * dy <= maxDist * maxDist)
            {
                pos = c;
                return true;
            }
        }
        return false;
    }

    public static void SpawnBurst(Vector3 worldPos, Vector3 baseVel, int count, float spread, int seed)
    {
        var rng = new Random(seed);
        for (int i = 0; i < count; i++)
        {
            float vx = baseVel.X + (float)(rng.NextDouble() * 2.0 - 1.0) * spread;
            float vy = baseVel.Y + (float)(rng.NextDouble() * 2.0 - 1.0) * spread;
            float vz = baseVel.Z + (float)(rng.NextDouble() * 14.0 + 4.0);
            float life = 1.15f + (float)rng.NextDouble() * 0.95f;
            float intensity = 0.85f + (float)rng.NextDouble() * 0.35f;
            _sparks.Add(new Spark
            {
                Pos = worldPos,
                PrevPos = worldPos,
                Vel = new Vector3(vx, vy, vz),
                Age = 0f,
                Lifetime = life,
                Intensity = intensity
            });
        }
    }

    public static void Step(float dt)
    {
        _frameLights.Clear();
        if (!Active || _sparks.Count == 0)
            return;

        const float gravityZ = -34f;
        const float drag = 0.988f;
        const float restitution = 0.64f;

        for (int i = _sparks.Count - 1; i >= 0; i--)
        {
            Spark s = _sparks[i];
            s.Age += dt;
            if (s.Age >= s.Lifetime)
            {
                _sparks.RemoveAt(i);
                continue;
            }

            s.PrevPos = s.Pos;
            s.Vel = new Vector3(
                s.Vel.X * drag,
                s.Vel.Y * drag,
                s.Vel.Z * drag + gravityZ * dt
            );

            Vector3 next = s.Pos + s.Vel * dt;
            if (TryCollide(s.Pos, next, out Vector3 hitPos, out Vector3 hitNormal, out bool isWall))
            {
                s.Pos = hitPos + hitNormal * 0.04f;
                float vn = s.Vel.Dot(hitNormal);
                if (vn < 0f)
                {
                    Vector3 reflected = s.Vel - (1f + restitution) * vn * hitNormal;
                    // Tangential friction on bounce
                    s.Vel = new Vector3(reflected.X * 0.86f, reflected.Y * 0.86f, reflected.Z * 0.88f);
                }
                if (isWall)
                    WallBounces++;
                else
                    FloorBounces++;
            }
            else if (next.Z <= 0.1f && s.Vel.Z < 0f)
            {
                s.Pos = new Vector3(next.X, next.Y, 0.1f);
                s.Vel = new Vector3(s.Vel.X * 0.82f, s.Vel.Y * 0.82f, -s.Vel.Z * restitution);
                FloorBounces++;
            }
            else
            {
                s.Pos = next;
            }

            _sparks[i] = s;
        }

        // Emit up to 8 tiny fading point lights from the brightest sparks.
        int lightBudget = Math.Min(8, _sparks.Count);
        int stride = Math.Max(1, _sparks.Count / Math.Max(1, lightBudget));
        for (int i = 0; i < _sparks.Count && _frameLights.Count < lightBudget; i += stride)
        {
            Spark s = _sparks[i];
            float t = Math.Clamp(s.Age / s.Lifetime, 0f, 1f);
            float fade = (1f - t) * (1f - t);
            if (fade <= 0.03f)
                continue;

            int ix = (int)MathF.Floor(s.Pos.X);
            int iy = (int)MathF.Floor(s.Pos.Y);
            int iz = (int)MathF.Round(s.Pos.Z);
            float ox = s.Pos.X - (ix + 0.5f);
            float oy = s.Pos.Y - (iy + 0.5f);
            int rad = Math.Clamp((int)MathF.Round(2.5f + 1.2f * (1f - t)), 2, 4);
            _frameLights.Add(new RealtimeLightField.Source(
                ix, iy, iz, rad,
                new Color(1.0f, 0.45f + 0.40f * (1f - t), 0.10f + 0.35f * (1f - t)),
                ox, oy, LightCurve.C, 2.8f * fade * s.Intensity));
        }
    }

    private static bool TryCollide(
        Vector3 p0,
        Vector3 p1,
        out Vector3 hitPos,
        out Vector3 hitNormal,
        out bool isWall)
    {
        hitPos = default;
        hitNormal = default;
        isWall = false;

        if (_snapshot == null)
            return false;

        Vector3 delta = p1 - p0;
        float len = delta.Length();
        if (len < 1e-5f)
            return false;

        Vector3 dir = delta / len;
        float bestT = len + 0.05f;
        bool hit = false;
        float minX = MathF.Min(p0.X, p1.X) - 0.1f, maxX = MathF.Max(p0.X, p1.X) + 0.1f;
        float minY = MathF.Min(p0.Y, p1.Y) - 0.1f, maxY = MathF.Max(p0.Y, p1.Y) + 0.1f;
        float minZ = MathF.Min(p0.Z, p1.Z) - 0.5f, maxZ = MathF.Max(p0.Z, p1.Z) + 0.5f;
        ReadOnlySpan<PhysicalTriangle> tris = _snapshot.Triangles.Span;

        for (int i = 0; i < tris.Length; i++)
        {
            ref readonly PhysicalTriangle tri = ref tris[i];
            float tMinX = MathF.Min(tri.A.X, MathF.Min(tri.B.X, tri.C.X));
            float tMaxX = MathF.Max(tri.A.X, MathF.Max(tri.B.X, tri.C.X));
            if (tMaxX < minX || tMinX > maxX) continue;
            float tMinY = MathF.Min(tri.A.Y, MathF.Min(tri.B.Y, tri.C.Y));
            float tMaxY = MathF.Max(tri.A.Y, MathF.Max(tri.B.Y, tri.C.Y));
            if (tMaxY < minY || tMinY > maxY) continue;
            float tMinZ = MathF.Min(tri.A.Z, MathF.Min(tri.B.Z, tri.C.Z));
            float tMaxZ = MathF.Max(tri.A.Z, MathF.Max(tri.B.Z, tri.C.Z));
            if (tMaxZ < minZ || tMinZ > maxZ) continue;

            Vector3 a = new(tri.A.X, tri.A.Y, tri.A.Z);
            Vector3 b = new(tri.B.X, tri.B.Y, tri.B.Z);
            Vector3 c = new(tri.C.X, tri.C.Y, tri.C.Z);
            Vector3 ab = b - a;
            Vector3 ac = c - a;
            Vector3 n = ab.Cross(ac);
            float nLen = n.Length();
            if (nLen < 1e-5f)
                continue;
            n /= nLen;

            bool isFloorLike = Math.Abs(n.Z) > 0.65f;
            bool blocks = (tri.Material & PhysicalMaterial.BlocksLocalLight) != 0;
            if (!blocks && !isFloorLike)
                continue;

            if (!RayTriangle(p0, dir, a, ab, ac, out float t))
                continue;

            if (t >= 0f && t <= bestT)
            {
                bestT = t;
                hitPos = p0 + dir * t;
                hitNormal = n.Dot(dir) > 0f ? -n : n;
                isWall = blocks && !isFloorLike;
                hit = true;
            }
        }

        return hit;
    }

    private static bool RayTriangle(
        Vector3 origin,
        Vector3 dir,
        Vector3 a,
        Vector3 ab,
        Vector3 ac,
        out float t)
    {
        t = 0f;
        Vector3 pvec = dir.Cross(ac);
        float det = ab.Dot(pvec);
        if (Math.Abs(det) < 1e-6f)
            return false;

        float invDet = 1f / det;
        Vector3 tvec = origin - a;
        float u = tvec.Dot(pvec) * invDet;
        if (u < -0.02f || u > 1.02f)
            return false;

        Vector3 qvec = tvec.Cross(ab);
        float v = dir.Dot(qvec) * invDet;
        if (v < -0.02f || u + v > 1.02f)
            return false;

        t = ac.Dot(qvec) * invDet;
        return t >= 0f;
    }

    private static Vector2 ProjectToScreen(Vector3 worldPos, GUO.Compat.Rectangle gameWorldOnScreen)
    {
        Vector2 worldPx = new(
            (worldPos.X - worldPos.Y) * 22f - _cameraOrigin.X,
            (worldPos.X + worldPos.Y) * 22f - worldPos.Z * 4f - _cameraOrigin.Y
        );
        Vector2 viewPx = _cameraMatrix * worldPx;
        float sx = gameWorldOnScreen.X + viewPx.X * (gameWorldOnScreen.Width / _worldTargetW);
        float sy = gameWorldOnScreen.Y + viewPx.Y * (gameWorldOnScreen.Height / _worldTargetH);
        return new Vector2(sx, sy);
    }

    public static void DrawPostLight(UltimaBatcher2D batcher, GUO.Compat.Rectangle gameWorldOnScreen)
    {
        if (!Active || _sparks.Count == 0)
            return;

        Texture2D white = SolidColorTextureCache.GetTexture(GUO.Compat.Color.White);
        Texture2D amber = SolidColorTextureCache.GetTexture(new GUO.Compat.Color(255, 165, 50));
        Texture2D hot = SolidColorTextureCache.GetTexture(new GUO.Compat.Color(255, 240, 175));

        batcher.SetBlendState(BlendState.Additive);

        for (int i = 0; i < _sparks.Count; i++)
        {
            Spark s = _sparks[i];
            float t = Math.Clamp(s.Age / s.Lifetime, 0f, 1f);
            float fade = (1f - t) * (1f - t);
            if (fade <= 0.02f)
                continue;

            Vector2 cur = ProjectToScreen(s.Pos, gameWorldOnScreen);
            Vector2 prev = ProjectToScreen(s.PrevPos, gameWorldOnScreen);
            int cx = (int)MathF.Round(cur.X);
            int cy = (int)MathF.Round(cur.Y);

            // Outer warm halo
            batcher.Draw(amber, new GUO.Compat.Rectangle(cx - 4, cy - 4, 9, 9), new Vector3(0, 0, 0.45f * fade), 0f);
            // Mid trail dot
            int tx = (int)MathF.Round((cur.X + prev.X) * 0.5f);
            int ty = (int)MathF.Round((cur.Y + prev.Y) * 0.5f);
            batcher.Draw(amber, new GUO.Compat.Rectangle(tx - 2, ty - 2, 4, 4), new Vector3(0, 0, 0.65f * fade), 0f);
            // Bright core
            batcher.Draw(hot, new GUO.Compat.Rectangle(cx - 2, cy - 2, 5, 5), new Vector3(0, 0, 0.95f * fade), 0f);
            if (t < 0.65f)
                batcher.Draw(white, new GUO.Compat.Rectangle(cx - 1, cy - 1, 3, 3), new Vector3(0, 0, 1.0f * fade), 0f);
        }

        batcher.SetBlendState(null);
    }
}
#endif
