// SPDX-License-Identifier: BSD-2-Clause
// Shared by both clients. Edit UltimateProtocol/shared/worldmodels/roofs/WorldModelLogCabin.cs.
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

internal static class WorldModelLogCabin
{
    internal static ushort WindowBacking(ushort graphic) => graphic switch
    {
        0x0098 => 0x0095,
        0x0099 => 0x0094,
        _ => 0
    };

    internal static WorldModelRoofSupport.FaceMap? WallChart(WorldModel plate, bool alongY)
        // The east-facing source has transparent log-end notches even inside
        // its broad face. Its baked interior chart preserves the same wood
        // without those holes. The south-facing source is already opaque.
        => WorldModelRoofSupport.FaceMap.Find(plate, alongY ? -1 : 1, alongY);

    internal static WorldModel Build(WorldModel plate, bool alongY, float inner, float outer, int phase, bool window,
        bool endsInPost = false)
    {
        // Use the same full log elevation on both faces and around the window.
        if (WallChart(plate, alongY) is not { } chart) return null;
        const float Tile = 22, Top = 20;
        const float Left = 6.5f, Right = 15.5f, Sill = 6.5f, Head = 16, Transom = 11;
        const float Trim = .8f, Recess = .55f;
        var along = alongY ? Vector3.UnitY : Vector3.UnitX;
        var across = alongY ? Vector3.UnitX : Vector3.UnitY;
        // The 0x0093 upright covers run 11..22 (12..22 on the other axis).
        // Terminate the entire plate inside it. Leaving the cap at 22 draws
        // end grain in exactly the same plane as the outside of the post.
        float endRun = endsInPost ? 17 : Tile;
        var vertices = new List<WorldModel.Vertex>(plate.Vertices.Length);
        foreach (var v in plate.Vertices)
        {
            float excess = Vector3.Dot(v.Position, along) - endRun;
            vertices.Add(excess > 0 ? v with { Position = v.Position - along * excess } : v);
        }
        var indices = new List<ushort>();
        for (int i = 0; i < plate.Indices.Length; i += 3)
        {
            // Keep the plate's textured ends and caps.
            if (Math.Abs(Vector3.Dot(plate.Vertices[plate.Indices[i]].Normal, across)) > .9f) continue;
            indices.Add(plate.Indices[i]);
            indices.Add(plate.Indices[i + 1]);
            indices.Add(plate.Indices[i + 2]);
        }

        foreach (int side in new[] { -1, 1 })
        {
            float depth = side < 0 ? inner : outer;
            var normal = across * side;
            if (window)
            {
                Band(0, Tile, 0, Sill - Trim, depth, normal);
                Band(0, Tile, Head + Trim, Top, depth, normal);
                Band(0, Left - Trim, Sill - Trim, Head + Trim, depth, normal);
                Band(Right + Trim, Tile, Sill - Trim, Head + Trim, depth, normal);
                Casing(depth, depth - side * Recess, normal);
            }
            else Band(0, endRun, 0, Top, depth, normal);
        }

        if (window)
        {
            Jamb(Left, Sill, Head, inner + Recess, outer - Recess, along);
            Jamb(Right, Sill, Head, inner + Recess, outer - Recess, -along);
            Ledge(Left, Right, Sill, inner + Recess, outer - Recess, Vector3.UnitZ);
            Ledge(Left, Right, Head, inner + Recess, outer - Recess, -Vector3.UnitZ);

            // The original frame has a transom with a single upright above it.
            float center = (inner + outer) * .5f;
            Bar(Left, Right, Transom - .4f, Transom + .4f, center);
            Bar(10.55f, 11.45f, Transom + .4f, Head, center);
        }
        return new WorldModel(vertices.ToArray(), indices.ToArray(), plate.Page, plate.ExactTile);

        Vector3 P(float run, float depth, float z) => along * run + across * depth + Vector3.UnitZ * z;

        void Band(float start, float end, float bottom, float top, float depth, Vector3 normal)
        {
            const float width = WorldModelRoofSupport.LogChartWidth;
            float origin = phase * Tile;
            WorldModel.Vertex V(float run, float z) =>
                chart.Vertex(P(run, depth, z), normal, WorldModelRoofSupport.LogChartRun(origin + run), z);

            float left = start, next = (MathF.Floor((origin + start) / width) + 1) * width - origin;
            for (; next < end; next += width)
            {
                Quad(V(left, bottom), V(next, bottom), V(next, top), V(left, top), normal);
                left = next;
            }
            Quad(V(left, bottom), V(end, bottom), V(end, top), V(left, top), normal);
        }

        WorldModel.Vertex Wood(float run, float depth, float z, Vector3 normal, float u, float v, byte role)
            => chart.Vertex(P(run, depth, z), normal,
                Math.Clamp(u, WorldModelRoofSupport.LogChartStart, WorldModelRoofSupport.LogChartEnd), v) with { Role = role };

        void Casing(float depth, float inset, Vector3 normal)
        {
            Edge(new(Left, Sill), new(Right, Sill), new(-Trim, -Trim), new(Trim, -Trim), true);
            Edge(new(Left, Head), new(Right, Head), new(-Trim, Trim), new(Trim, Trim), true);
            Edge(new(Left, Sill), new(Left, Head), new(-Trim, -Trim), new(-Trim, Trim), false);
            Edge(new(Right, Sill), new(Right, Head), new(Trim, -Trim), new(Trim, Trim), false);

            void Edge(Vector2 a, Vector2 b, Vector2 offsetA, Vector2 offsetB, bool horizontal)
            {
                float U(Vector2 p) => horizontal ? p.X : p.Y;
                var q = a + offsetA;
                var r = b + offsetB;
                Quad(Wood(q.X, depth, q.Y, normal, U(q), 12.5f, 7), Wood(r.X, depth, r.Y, normal, U(r), 12.5f, 7),
                    Wood(b.X, inset, b.Y, normal, U(b), 13.5f, 7), Wood(a.X, inset, a.Y, normal, U(a), 13.5f, 7), normal);
            }
        }

        void Jamb(float run, float bottom, float top, float from, float to, Vector3 normal)
            => Quad(Wood(run, from, bottom, normal, bottom, 9, 7), Wood(run, to, bottom, normal, bottom, 12, 7),
                Wood(run, to, top, normal, top, 12, 7), Wood(run, from, top, normal, top, 9, 7), normal);

        void Ledge(float left, float right, float z, float from, float to, Vector3 normal)
            => Quad(Wood(left, from, z, normal, left, 9, 8), Wood(right, from, z, normal, right, 9, 8),
                Wood(right, to, z, normal, right, 12, 8), Wood(left, to, z, normal, left, 12, 8), normal);

        void Bar(float left, float right, float bottom, float top, float center)
        {
            float from = center - .6f, to = center + .6f;
            Jamb(left, bottom, top, from, to, -along);
            Jamb(right, bottom, top, from, to, along);
            Ledge(left, right, bottom, from, to, -Vector3.UnitZ);
            Ledge(left, right, top, from, to, Vector3.UnitZ);
            Face(from, -across);
            Face(to, across);

            void Face(float depth, Vector3 normal)
                => Quad(Wood(left, depth, bottom, normal, bottom, 9, 7), Wood(right, depth, bottom, normal, bottom, 10, 7),
                    Wood(right, depth, top, normal, top, 10, 7), Wood(left, depth, top, normal, top, 9, 7), normal);
        }

        void Quad(WorldModel.Vertex a, WorldModel.Vertex b, WorldModel.Vertex c, WorldModel.Vertex d, Vector3 normal)
        {
            if (Vector3.Dot(Vector3.Cross(b.Position - a.Position, c.Position - a.Position), normal) * chart.Winding < 0)
                (b, d) = (d, b);
            ushort first = (ushort)vertices.Count;
            vertices.Add(a);
            vertices.Add(b);
            vertices.Add(c);
            vertices.Add(d);
            indices.Add(first);
            indices.Add((ushort)(first + 1));
            indices.Add((ushort)(first + 2));
            indices.Add(first);
            indices.Add((ushort)(first + 2));
            indices.Add((ushort)(first + 3));
        }
    }
}
