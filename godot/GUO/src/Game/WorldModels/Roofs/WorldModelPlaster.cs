// SPDX-License-Identifier: BSD-2-Clause
// Shared by both clients. Edit UltimateProtocol/shared/worldmodels/roofs/WorldModelPlaster.cs.
using System;
using System.Collections.Generic;

#if GODOT
namespace GUO.Game.WorldModels;
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;
using Color = GUO.Compat.Color;
#else
using Microsoft.Xna.Framework;
namespace ClassicUO.Game.WorldModels;
#endif

// Both orientations of the timber-and-plaster set share the wall's finish.
internal static partial class WorldModelPlaster
{
    internal const ushort SouthWall = 0x0136, EastWall = 0x0137;
    internal const ushort SouthGable = 0x014A, EastGable = 0x014B;
    internal const ushort GablePage = ushort.MaxValue;
    internal const int SurfaceTiles = 16, SurfaceHeight = 48;
    internal const int TextureSize = 512;
    internal static bool IsGableCourse(ushort graphic) => graphic is SouthGable or EastGable;
    // The set's windows and arches, whose tiledata names are not "plaster wall": the plain windows,
    // the arches and the timber-framed windows. Above them the wall is plain plaster too.
    internal static bool IsOpening(ushort graphic) => graphic is >= 0x013A and <= 0x0140 or >= 0x0154 and <= 0x0157;

    internal static WorldModel Arch(ushort graphic, WorldModel wall)
    {
        bool east = graphic is 0x013D or 0x0140;
        bool pier = graphic is 0x013D or 0x013F;
        var front = WorldModelRoofSupport.FaceMap.Find(wall, 1);
        var back = WorldModelRoofSupport.FaceMap.Find(wall, -1);
        if (front is not { } exterior || back is not { } interior) return null;

        const float crown = 17.75f, spring = 9f;
        float halfRun = pier ? 11 : 22;
        // The shaped half starts at the crown and meets a vertical jamb at the
        // springline. The companion ends at the same crown on the next tile.
        var profile = new List<Vector2> { new(0, 20), new(0, crown) };
        const int segments = 12;
        for (int i = 1; i <= segments; i++)
        {
            float t = (MathF.PI / 2) * i / segments;
            profile.Add(new(halfRun * MathF.Sin(t), spring + (crown - spring) * MathF.Cos(t)));
        }
        if (pier)
        {
            profile.Add(new(halfRun, 0));
            profile.Add(new(22, 0));
        }
        profile.Add(new(22, 20));
        if (!pier)
            for (int i = 0; i < profile.Count; i++) profile[i] = new Vector2(22 - profile[i].X, profile[i].Y);

        var vertices = new List<WorldModel.Vertex>();
        var indices = new List<ushort>();
        Vector3 P(float cross, Vector2 p) => east ? new(cross, p.X, p.Y) : new(p.X, cross, p.Y);
        void Triangle(WorldModel.Vertex a, WorldModel.Vertex b, WorldModel.Vertex c, float winding)
        {
            var normal = Vector3.Cross(b.Position - a.Position, c.Position - a.Position);
            if (normal.LengthSquared() < 1e-8f) return;
            if (Vector3.Dot(normal, a.Normal) * winding < 0) (b, c) = (c, b);
            indices.Add((ushort)vertices.Count);
            indices.Add((ushort)(vertices.Count + 1));
            indices.Add((ushort)(vertices.Count + 2));
            vertices.Add(a); vertices.Add(b); vertices.Add(c);
        }

        foreach (int side in new[] { -1, 1 })
        {
            float cross = side == 1 ? 22 : 17;
            var outward = (east ? Vector3.UnitX : Vector3.UnitY) * side;
            var map = side == 1 ? exterior : interior;
            WorldModel.Vertex V(Vector2 p) => map.Vertex(P(cross, p), outward, p.X, p.Y);
            // Each profile interval has an unbroken vertical span up to the trim.
            for (int i = 1; i < profile.Count - 1; i++)
            {
                var a = profile[i]; var b = profile[i + 1];
                if (Math.Abs(a.X - b.X) < .001f) continue;
                var c = new Vector2(a.X, 20); var d = new Vector2(b.X, 20);
                Triangle(V(a), V(b), V(c), map.Winding);
                Triangle(V(c), V(b), V(d), map.Winding);
            }
        }

        for (int i = 0; i < profile.Count; i++)
        {
            var a = profile[i]; var b = profile[(i + 1) % profile.Count];
            var direction = b - a;
            if (direction.LengthSquared() < 1e-8f) continue;
            var n = Vector2.Normalize(new Vector2(direction.Y, -direction.X)) * (pier ? 1 : -1);
            var normal = east ? new Vector3(0, n.X, n.Y) : new Vector3(n.X, 0, n.Y);
            // The unpainted return takes its colour from the same plaster or
            // the timber band at the crown. Its cross-section uses an inset
            // strip of the wall face rather than its dark sprite silhouette.
            WorldModel.Vertex V(float cross, Vector2 p) => exterior.Vertex(P(cross, p), normal,
                Math.Clamp(p.X, 3, 16) + (cross - 17) * .5f, Math.Clamp(p.Y, 1, 19));
            Triangle(V(17, a), V(22, a), V(22, b), exterior.Winding);
            Triangle(V(17, a), V(22, b), V(17, b), exterior.Winding);
        }
        return new WorldModel(vertices.ToArray(), indices.ToArray(), wall.Page, exactTile: true);
    }

    internal static Vector2 SurfaceUv(int tile, float run, float bandZ)
        => new(((tile & (SurfaceTiles - 1)) + run) / SurfaceTiles, bandZ / SurfaceHeight);

    // Calibrated to the original gable's unlit colour. Fine periodic noise
    // replaces the mirrored patches of upscaled sprite texture across the wall.
    internal static Color SurfaceColor(float u, float v)
    {
        float grain = Noise(u, v, 256, 1) * 12 + Noise(u, v, 128, 2) * 9
            + Noise(u, v, 64, 3) * 7 + Noise(u, v, 16, 4) * 4;
        float warmth = Noise(u, v, 48, 5) * 6;
        return new Color((byte)(152 + (int)(grain + warmth)), (byte)(139 + (int)grain), (byte)(119 + (int)(grain - warmth)));
    }

    private static float Noise(float u, float v, int frequency, uint seed)
    {
        float x = u * frequency, y = v * frequency;
        int x0 = (int)MathF.Floor(x), y0 = (int)MathF.Floor(y);
        float dx = x - x0, dy = y - y0;
        float Sample(int i, int j)
        {
            uint hash = unchecked((uint)(i % frequency) * 0x9E3779B9u ^ (uint)(j % frequency) * 0x85EBCA77u ^ seed);
            hash = unchecked((hash ^ (hash >> 16)) * 0x7FEB352Du);
            hash = unchecked((hash ^ (hash >> 15)) * 0x846CA68Bu);
            return ((hash ^ (hash >> 16)) & 0xffff) / 32767.5f - 1;
        }
        static float Lerp(float a, float b, float t) => a + (b - a) * t;
        return Lerp(Lerp(Sample(x0, y0), Sample(x0 + 1, y0), dx),
            Lerp(Sample(x0, y0 + 1), Sample(x0 + 1, y0 + 1), dx), dy);
    }
}
