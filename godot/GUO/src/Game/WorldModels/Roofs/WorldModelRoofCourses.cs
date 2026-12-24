// SPDX-License-Identifier: BSD-2-Clause
// Shared by both clients. Edit UltimateProtocol/shared/worldmodels/roofs/WorldModelRoofCourses.cs.
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

#if GODOT
namespace GUO.Game.WorldModels
{
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;
using Color = GUO.Compat.Color;
#else
using Microsoft.Xna.Framework;
namespace ClassicUO.Game.WorldModels
{
#endif
    internal static class WorldModelRoofCourses
    {
        private const byte Underside = 3;
        internal const byte RoofSlope = 12;
        private const byte RoofGable = 13;
        private const float TileSize = 22;
        private const float EdgeDepthPerFineUnit = .04f;
        private static readonly bool Enabled = Environment.GetEnvironmentVariable("UOHD_ROOF_COURSES") != "0";
        private static readonly ConditionalWeakTable<WorldModel, WorldModel> Perspective = new();
        private sealed record RoofPlane(Vector3? Value);
        private static readonly ConditionalWeakTable<WorldModel, RoofPlane> Planes = new();

        internal static Vector3? LightingPlane(WorldModel model) =>
            Planes.GetValue(model, static m => new RoofPlane(FindPlane(m))).Value;

        // The sprite has no vertex heights. Recover z = ax + by + c from the
        // physical roof, with x and y in tiles. Ignore the underside and trim.
        private static Vector3? FindPlane(WorldModel model)
        {
            var vertices = model.Vertices;
            var indices = model.Indices;
            float area = 0;
            Vector3 plane = default;
            for (int i = 0; i + 2 < indices.Length; i += 3)
            {
                var v = vertices[indices[i]];
                if (v.Role != RoofSlope) continue;
                Vector3 p = v.Position;
                Vector3 n = Vector3.Cross(vertices[indices[i + 1]].Position - p, vertices[indices[i + 2]].Position - p);
                if (Math.Abs(n.Z) <= area) continue;
                area = Math.Abs(n.Z);
                plane = new Vector3(-TileSize * n.X, -TileSize * n.Y, Vector3.Dot(n, p)) / n.Z;
            }
            // A rise of 11 Z along the Classic view ray is edge-on. Avoid
            // extrapolating near-vertical trim across the sprite.
            if (area == 0 || Math.Abs(plane.X) + Math.Abs(plane.Y) >= 10) return null;

            // A ridge or valley crosses several planes. Keep its sprite on the
            // crest rather than extending one slope through the other.
            float top = float.MinValue, error = 0;
            foreach (var v in vertices)
            {
                if (v.Role != RoofSlope) continue;
                Vector3 p = v.Position;
                top = Math.Max(top, p.Z);
                error = Math.Max(error, Math.Abs(p.Z - plane.Z - (plane.X * p.X + plane.Y * p.Y) / TileSize));
            }
            return error > .05f ? new Vector3(0, 0, top) : plane;
        }

        // Roof art records overlap outside the tile. Within a continuous
        // course, the in-tile paint should win over the adjacent sprite's
        // fringe. Give the fringe a small recession on the draw mesh only.
        // The texture, physical roof, and the exposed eave outline are kept.
        internal static WorldModel ForPerspective(WorldModel model) => Enabled ? Perspective.GetValue(model, Build) : model;

        private static WorldModel Build(WorldModel model)
        {
            if (!HasContinuousSupport(model)) return model;

            var vertices = new List<WorldModel.Vertex>(model.Vertices.Length);
            var indices = new List<ushort>(model.Indices.Length);
            Span<WorldModel.Vertex> triangle = stackalloc WorldModel.Vertex[3];

            for (int i = 0; i < model.Indices.Length; i += 3)
            {
                for (int j = 0; j < triangle.Length; j++)
                    triangle[j] = model.Vertices[model.Indices[i + j]];
                if (triangle[0].Role is RoofSlope or RoofGable or Underside &&
                    (Beyond(triangle[0].Position) > 0 || Beyond(triangle[1].Position) > 0 || Beyond(triangle[2].Position) > 0))
                    AddRoofPolygon(triangle, 0);
                else
                    AddPolygon(triangle, recessed: false);
            }

            return new WorldModel(vertices.ToArray(), indices.ToArray(), model.Page, model.ExactTile);

            void AddRoofPolygon(ReadOnlySpan<WorldModel.Vertex> polygon, int firstEdge)
            {
                // Split the entire roof shell at the tile edges so the top,
                // eaves and underside share the same continuous recess.
                Span<WorldModel.Vertex> positive = stackalloc WorldModel.Vertex[8];
                Span<WorldModel.Vertex> negative = stackalloc WorldModel.Vertex[8];
                for (int edge = firstEdge; edge < 4; edge++)
                {
                    bool inside = false;
                    bool outside = false;
                    foreach (var vertex in polygon)
                    {
                        float distance = Distance(vertex.Position, edge);
                        inside |= distance > 0;
                        outside |= distance < 0;
                    }
                    if (!inside || !outside) continue;

                    Split(polygon, edge, positive, negative, out int inCount, out int outCount);
                    AddRoofPolygon(positive[..inCount], edge + 1);
                    AddRoofPolygon(negative[..outCount], edge + 1);
                    return;
                }
                AddPolygon(polygon, recessed: true);
            }

            void AddPolygon(ReadOnlySpan<WorldModel.Vertex> polygon, bool recessed)
            {
                if (polygon.Length < 3) return;
                int start = vertices.Count;
                foreach (var vertex in polygon)
                {
                    var position = vertex.Position;
                    if (recessed) position.Z -= EdgeDepthPerFineUnit * Beyond(position);
                    vertices.Add(vertex with { Position = position });
                }
                for (int j = 1; j + 1 < polygon.Length; j++)
                {
                    if (Vector3.Cross(polygon[j].Position - polygon[0].Position,
                            polygon[j + 1].Position - polygon[0].Position).LengthSquared() < 1e-9f)
                        continue;
                    indices.Add(checked((ushort)start));
                    indices.Add(checked((ushort)(start + j)));
                    indices.Add(checked((ushort)(start + j + 1)));
                }
            }
        }

        private static float Beyond(Vector3 p) =>
            Math.Max(0, Math.Max(-p.X, p.X - TileSize)) + Math.Max(0, Math.Max(-p.Y, p.Y - TileSize));

        private static float Distance(Vector3 p, int edge) => edge switch
        {
            0 => p.X,
            1 => TileSize - p.X,
            2 => p.Y,
            _ => TileSize - p.Y
        };

        private static void Split(ReadOnlySpan<WorldModel.Vertex> polygon, int edge,
            Span<WorldModel.Vertex> inside, Span<WorldModel.Vertex> outside, out int inCount, out int outCount)
        {
            inCount = outCount = 0;
            var previous = polygon[^1];
            float from = Distance(previous.Position, edge);
            foreach (var current in polygon)
            {
                float to = Distance(current.Position, edge);
                if (from < 0 && to > 0 || from > 0 && to < 0)
                {
                    float t = from / (from - to);
                    var cut = Vector3.Lerp(previous.Position, current.Position, t);
                    if (edge == 0) cut.X = 0;
                    if (edge == 1) cut.X = TileSize;
                    if (edge == 2) cut.Y = 0;
                    if (edge == 3) cut.Y = TileSize;
                    var shared = current with
                    {
                        Position = cut,
                        UV = Vector2.Lerp(previous.UV, current.UV, t),
                        Normal = Vector3.Lerp(previous.Normal, current.Normal, t),
                        Color = Color.Lerp(previous.Color, current.Color, t)
                    };
                    inside[inCount++] = outside[outCount++] = shared;
                }
                if (to >= 0) inside[inCount++] = current;
                if (to <= 0) outside[outCount++] = current;
                previous = current;
                from = to;
            }
        }

        private static bool HasContinuousSupport(WorldModel model)
        {
            // Partial eave/trim and decorative roof art do not have a main
            // tile whose material should win an overlap.
            if (model.Indices.Length > 4096) return false;
            Span<Vector2> corners = stackalloc Vector2[] { new(.01f, .01f), new(21.99f, .01f),
                new(21.99f, 21.99f), new(.01f, 21.99f) };
            int covered = 0;
            bool overhang = false;
            for (int i = 0; i < model.Indices.Length; i += 3)
            {
                var a = model.Vertices[model.Indices[i]];
                if (a.Role != RoofSlope) continue;
                var b = model.Vertices[model.Indices[i + 1]];
                var c = model.Vertices[model.Indices[i + 2]];
                overhang |= Beyond(a.Position) > .01f || Beyond(b.Position) > .01f || Beyond(c.Position) > .01f;
                for (int j = 0; j < corners.Length; j++)
                    if (WorldModelRenderer.TriangleContains(corners[j], a.Position.XY(), b.Position.XY(), c.Position.XY()))
                        covered |= 1 << j;
            }
            return overhang && covered == 15;
        }

        private static Vector2 XY(this Vector3 p) => new(p.X, p.Y);
    }
}
