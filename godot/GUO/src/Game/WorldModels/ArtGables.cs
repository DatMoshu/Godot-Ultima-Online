// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Collections.Generic;
using GUO.Game.GameObjects;
using ModelStore = GUO.Renderer.Uohd.WorldModels;

namespace GUO.Game.WorldModels;

using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;

/// <summary>
///     Fits walls read from art (<see cref="ArtShapes" />) to the roof above them. UO steps a gable up behind the
///     paint of its roof, and leaves it out on the two sides its own camera never sees. From another side the steps
///     would stand out of the slope or stop short of it, and you would look in under the roof.
/// </summary>
internal static class ArtGables
{
    // A gable's steps stand out by one course at most. A roof further below a wall's top leans against its side.
    private const float MostCut = 8;
    private const float Step = 4.5f;            // and they stop at most this far below the slope
    private const float Under = .05f;           // stay this far below the shingles
    private const int Storey = 17;              // what stands lower is a railing or a parapet, and stays open above
    private const int Run = 12;                 // tiles to follow a wall; chunks depend on as many (ContextTileReach)

    private readonly record struct Section(float Low, float High, float AtLow, float AtHigh)
    {
        internal float At(float u) => High - Low < 1e-4f ? AtLow : AtLow + (u - Low) / (High - Low) * (AtHigh - AtLow);
    }

    /// <summary>One face of a wall's model: corners 0-1 run along its foot, 3-2 above them, or behind them on its top.</summary>
    private readonly struct Face
    {
        internal readonly WorldModel Model;
        internal readonly WorldModel.Vertex A, B, C, D;
        internal readonly bool AlongX;          // stands on a line y = Line; otherwise on x = Line
        internal readonly float Line;

        internal Face(WorldModel model, int first)
        {
            Model = model;
            (A, B, C, D) = (model.Vertices[first], model.Vertices[first + 1], model.Vertices[first + 2], model.Vertices[first + 3]);
            AlongX = Math.Abs(B.Position.X - A.Position.X) > Math.Abs(B.Position.Y - A.Position.Y);
            Line = AlongX ? (A.Position.Y + D.Position.Y) / 2 : (A.Position.X + D.Position.X) / 2;
        }

        internal float From => U(A);
        internal float To => U(B);
        internal float Foot => A.Position.Z;
        internal float Top => D.Position.Z;
        internal float U(in WorldModel.Vertex v) => AlongX ? v.Position.X : v.Position.Y;

        /// <summary>The paint at a place on the face: 0..1 along it and 0..1 up.</summary>
        internal Vector2 Paint(float along, float up) =>
            Vector2.Lerp(Vector2.Lerp(A.UV, B.UV, along), Vector2.Lerp(D.UV, C.UV, along), up);
    }

    /// <summary>
    ///     The wall, or a copy without what stands above the roof. What carries it up to a higher roof goes to
    ///     <paramref name="fills" />, which may use other paint.
    /// </summary>
    internal static WorldModel Fit(GameObject wall, WorldModel model, ModelStore models, List<WorldModel> fills)
    {
        var roofs = Roofs(wall, models);
        if (roofs.Count == 0 || model.Vertices.Length % 4 != 0) return model;
        bool carries = Carries(wall);
        if (carries && Data(wall).Height >= Storey) return model;
        var vertices = new List<WorldModel.Vertex>();
        var indices = new List<ushort>();
        bool cut = false, closed = false;
        (bool AlongX, bool Down, Face Paint)? row = null;       // a wall's back belongs to the same row as its front
        for (int first = 0; first < model.Vertices.Length; first += 4)
        {
            var face = new Face(model, first);
            bool level = face.A.Normal.Z > .5f;
            if (!level) closed |= !carries && Close(wall, face, roofs, models, fills, ref row);
            else if (closed)
            {
                (cut, closed) = (true, false);      // the wall goes on where its top was
                continue;
            }
            cut |= Cut(model.Vertices.AsSpan(first, 4), level, face, roofs, vertices, indices);
        }
        return cut ? new WorldModel(vertices.ToArray(), indices.ToArray(), model.Page) : model;
    }

    // The roofs drawn over the wall's tile and the tiles around it, as triangles in the wall's own space.
    private static List<(Vector3 A, Vector3 B, Vector3 C)> Roofs(GameObject wall, ModelStore models)
    {
        var found = new List<(Vector3, Vector3, Vector3)>();
        for (int dx = -1; dx <= 1; dx++)
        for (int dy = -1; dy <= 1; dy++)
        for (var o = wall.World.Map.GetTile(wall.X + dx, wall.Y + dy, false); o != null; o = o.TNext)
        {
            if (o.IsDestroyed || o is not (Static or Multi or Item { IsMulti: false }) || !RoofRegistration.IsRoof(o.Graphic)
                || !models.TryShape(o.Graphic, out var roof) || WorldModelRoofSupport.HiddenRoof(o)) continue;
            var (offset, lift) = RoofRegistration.Resolve(o);
            var at = new Vector3((dx + offset) * ArtShapes.Cells, (dy + offset) * ArtShapes.Cells, o.Z + lift - wall.Z);
            for (int i = 0; i < roof.Indices.Length; i += 3)
                found.Add((roof.Vertices[roof.Indices[i]].Position + at, roof.Vertices[roof.Indices[i + 1]].Position + at,
                    roof.Vertices[roof.Indices[i + 2]].Position + at));
        }
        return found;
    }

    private static ref readonly Assets.StaticTiles Data(GameObject o) => ref Client.Game.UO.FileManager.TileData.StaticData[o.Graphic];

    private static bool Structure(in Assets.StaticTiles tile) => !tile.IsRoof && (tile.IsWall || tile.IsWindow || tile.IsDoor);

    // Whether a floor or another wall stands on it. A tall one is a storey then, not a gable's step.
    private static bool Carries(GameObject wall)
    {
        int top = wall.Z + Data(wall).Height;
        for (var o = wall.World.Map.GetTile(wall.X, wall.Y, false); o != null; o = o.TNext)
        {
            if (o == wall || o.IsDestroyed || o is not (Static or Multi) || o.Z < top - 1 || o.Z > top + 3) continue;
            ref readonly var tile = ref Data(o);
            if (Structure(tile) || !tile.IsRoof && tile.IsSurface) return true;
        }
        return false;
    }

    // A course: a low piece on top of a wall.
    private static bool Stands(GameObject course)
    {
        for (var o = course.World.Map.GetTile(course.X, course.Y, false); o != null; o = o.TNext)
            if (o != course && !o.IsDestroyed && o is Static or Multi && Structure(Data(o))
                && Math.Abs(o.Z + Data(o).Height - course.Z) <= 1) return true;
        return false;
    }

    // Where the triangle crosses the wall's line, and how high it is there.
    private static Section? Cross(in (Vector3 A, Vector3 B, Vector3 C) roof, bool alongX, float line)
    {
        float low = float.MaxValue, high = float.MinValue, atLow = 0, atHigh = 0;
        void Edge(Vector3 a, Vector3 b)
        {
            float da = (alongX ? a.Y : a.X) - line, db = (alongX ? b.Y : b.X) - line;
            if (da > 0 == db > 0 && da != 0 && db != 0) return;
            if (da == db)
            {
                Take(a);
                Take(b);
            }
            else Take(Vector3.Lerp(a, b, da / (da - db)));
        }
        void Take(Vector3 p)
        {
            float u = alongX ? p.X : p.Y;
            if (u < low) (low, atLow) = (u, p.Z);
            if (u > high) (high, atHigh) = (u, p.Z);
        }
        Edge(roof.A, roof.B);
        Edge(roof.B, roof.C);
        Edge(roof.C, roof.A);
        return high - low < .01f ? null : new Section(low, high, atLow, atHigh);
    }

    // Adds one quad in the face's own direction, so that its lit side stays its lit side.
    private static void Add(in Face face, float u0, float u1, Func<float, bool, WorldModel.Vertex> corner,
        List<WorldModel.Vertex> vertices, List<ushort> indices)
    {
        int first = vertices.Count;
        if (face.From > face.To) (u0, u1) = (u1, u0);
        vertices.Add(corner(u0, false));
        vertices.Add(corner(u1, false));
        vertices.Add(corner(u1, true));
        vertices.Add(corner(u0, true));
        Quad(vertices, first, indices);
    }

    // The order of the corners says which side is the front, and a wall with a twin shows from that side only. (The
    // diagonals also tell when two corners of the quad have met under the slope.)
    private static void Quad(List<WorldModel.Vertex> vertices, int first, List<ushort> indices)
    {
        Vector3 a = vertices[first].Position, b = vertices[first + 1].Position, c = vertices[first + 2].Position, d = vertices[first + 3].Position;
        ReadOnlySpan<int> order = [0, 1, 2, 0, 2, 3], turned = [0, 2, 1, 0, 3, 2];
        foreach (int i in Vector3.Dot(Vector3.Cross(c - a, d - b), vertices[first].Normal) < 0 ? turned : order) indices.Add((ushort)(first + i));
    }

    private static bool Cut(ReadOnlySpan<WorldModel.Vertex> quad, bool level, in Face face,
        List<(Vector3 A, Vector3 B, Vector3 C)> roofs, List<WorldModel.Vertex> vertices, List<ushort> indices)
    {
        WorldModel.Vertex a = quad[0], b = quad[1], c = quad[2], d = quad[3];
        float from = face.U(a), to = face.U(b), foot = a.Position.Z, top = d.Position.Z;
        float low = Math.Min(from, to), high = Math.Max(from, to);
        // A wall's top goes wherever a roof lies on it. Nobody sees it there, and a slope would let it show through.
        float reach = level ? top + Step : top;

        var sections = new List<Section>();
        var breaks = new List<float> { low, high };
        foreach (var roof in roofs)
        {
            if (Cross(roof, face.AlongX, face.Line) is not { } section || section.High <= low || section.Low >= high) continue;
            if (Math.Max(section.AtLow, section.AtHigh) < top - MostCut || Math.Min(section.AtLow, section.AtHigh) >= reach) continue;
            sections.Add(section);
            Break(breaks, section, reach + Under, low, high);
        }
        if (sections.Count == 0)
        {
            int first = vertices.Count;
            foreach (var v in quad) vertices.Add(v);
            Quad(vertices, first, indices);
            return false;
        }
        breaks.Sort();
        for (int i = 0; i + 1 < breaks.Count; i++)
        {
            float u0 = breaks[i], u1 = breaks[i + 1], middle = (u0 + u1) / 2;
            if (u1 - u0 < .01f) continue;
            float t0 = top, t1 = top, lowest = reach;
            foreach (var section in sections)
            {
                float at = section.At(middle) - Under;
                if (middle < section.Low || middle > section.High || at >= lowest || at < top - MostCut) continue;
                (lowest, t0, t1) = (at, Math.Min(section.At(u0) - Under, top), Math.Min(section.At(u1) - Under, top));
            }
            if (level ? lowest < reach : Math.Max(t0, t1) <= foot) continue;
            Add(face, u0, u1, (u, upper) =>
            {
                float s = (u - from) / (to - from), height = Math.Max(u == u0 ? t0 : t1, foot);
                float t = !upper ? 0 : level ? 1 : (height - foot) / (top - foot);
                return a with
                {
                    Position = Vector3.Lerp(Vector3.Lerp(a.Position, b.Position, s), Vector3.Lerp(d.Position, c.Position, s), t),
                    UV = Vector2.Lerp(Vector2.Lerp(a.UV, b.UV, s), Vector2.Lerp(d.UV, c.UV, s), t)
                };
            }, vertices, indices);
        }
        return true;
    }

    // The ends of a roof's section, and where it passes a height.
    private static void Break(List<float> breaks, in Section section, float height, float low, float high)
    {
        breaks.Add(Math.Clamp(section.Low, low, high));
        breaks.Add(Math.Clamp(section.High, low, high));
        float rise = section.AtHigh - section.AtLow;
        if (Math.Abs(rise) > 1e-4f)
            breaks.Add(Math.Clamp(section.Low + (height - section.AtLow) / rise * (section.High - section.Low), low, high));
    }

    // Carries one face up to a roof that is above it. True when that made it a taller wall, without a top of its own.
    private static bool Close(GameObject wall, in Face face, List<(Vector3 A, Vector3 B, Vector3 C)> roofs, ModelStore models,
        List<WorldModel> fills, ref (bool AlongX, bool Down, Face Paint)? row)
    {
        float top = face.Top, foot = face.Foot, low = Math.Min(face.From, face.To), high = Math.Max(face.From, face.To);
        if (top - foot < 1 || high - low < 1) return false;
        var sections = new List<Section>();
        var breaks = new List<float> { low, high };
        foreach (var roof in roofs)
        {
            if (Cross(roof, face.AlongX, face.Line) is not { } section || section.High <= low || section.Low >= high
                || Math.Max(section.AtLow, section.AtHigh) < top - MostCut) continue;
            foreach (var other in sections)
            {
                // Two roofs that cross here.
                float a = section.At(low) - other.At(low), b = section.At(high) - other.At(high);
                if (a > 0 != b > 0) breaks.Add(low + (high - low) * a / (a - b));
            }
            sections.Add(section);
            Break(breaks, section, top + Under, low, high);
        }
        if (sections.Count == 0) return false;

        breaks.Sort();
        var open = new List<(float U0, float U1, float At0, float At1)>();
        float tallest = 0, lowest = float.MaxValue;
        for (int i = 0; i + 1 < breaks.Count; i++)
        {
            float u0 = breaks[i], u1 = breaks[i + 1], middle = (u0 + u1) / 2, at = float.MaxValue;
            if (u1 - u0 < .01f) continue;
            Section over = default;
            foreach (var section in sections)
                if (middle >= section.Low && middle <= section.High && section.At(middle) < at) (at, over) = (section.At(middle), section);
            if (at == float.MaxValue) continue;
            float at0 = over.At(u0) - Under, at1 = over.At(u1) - Under;
            lowest = Math.Min(lowest, Math.Min(at0, at1));
            if (Math.Max(at0, at1) <= top + Under) continue;
            open.Add((u0, u1, Math.Max(at0, top), Math.Max(at1, top)));
            tallest = Math.Max(tallest, Math.Max(at0, at1) - top);
        }
        if (open.Count == 0) return false;

        var paint = face;
        bool step = tallest <= Step;
        if (!step)
        {
            if (Data(wall).Height < Storey)
            {
                if (tallest > MostCut || !Stands(wall)) return false;
                step = !Plain(wall, face, models);
            }
            else
            {
                if (row is not { } known || known.AlongX != face.AlongX)
                {
                    bool plain = Plain(wall, face, models);
                    bool down = high - low > ArtShapes.Cells / 2 && Follow(wall, face, lowest <= top + Step, ref plain, ref paint, models);
                    row = known = (face.AlongX, down, plain ? paint : default);
                }
                if (!known.Down) return false;
                step = known.Paint.Model == null;       // no plain stretch anywhere: repeat the top of this one
                if (!step) paint = known.Paint;
            }
        }

        var vertices = new List<WorldModel.Vertex>();
        var indices = new List<ushort>();
        float band = step ? top - foot : paint.Top - paint.Foot;
        foreach (var (u0, u1, at0, at1) in open)
            for (int k = 0; top + k * band < Math.Max(at0, at1) - .01f; k++)
                Band(face, paint, step, top + k * band, band, k, u0, u1, at0, at1, vertices, indices);
        fills.Add(new WorldModel(vertices.ToArray(), indices.ToArray(), paint.Model.Page));
        return tallest > Step;
    }

    // The part of one band of paint that lies under the roof's line from (u0, at0) to (u1, at1).
    private static void Band(Face face, Face paint, bool mirror, float bottom, float height, int number, float u0, float u1, float at0, float at1,
        List<WorldModel.Vertex> vertices, List<ushort> indices)
    {
        float Where(float z) => u0 + (z - at0) / (at1 - at0) * (u1 - u0);
        float upper = bottom + height;
        if (at0 < bottom) (u0, at0) = (Where(bottom), bottom);
        else if (at1 < bottom) (u1, at1) = (Where(bottom), bottom);
        if (at0 > upper != at1 > upper)
        {
            float middle = Where(upper);
            Piece(u0, middle, Math.Min(at0, upper), upper);
            Piece(middle, u1, upper, Math.Min(at1, upper));
        }
        else Piece(u0, u1, Math.Min(at0, upper), Math.Min(at1, upper));

        void Piece(float from, float to, float atFrom, float atTo)
        {
            if (to - from < .01f) return;
            Add(face, from, to, (u, over) =>
            {
                float z = over ? u == from ? atFrom : atTo : bottom, up = Math.Clamp((z - bottom) / height, 0, 1);
                if (mirror && number % 2 == 0) up = 1 - up;
                float along = Math.Clamp((u - paint.From) / (paint.To - paint.From), 0, 1);
                return face.A with
                {
                    Position = face.AlongX ? new Vector3(u, face.Line, z) : new Vector3(face.Line, u, z),
                    UV = paint.Paint(along, up)
                };
            }, vertices, indices);
        }
    }

    // Whether the roof over this wall comes down to the same row of walls, so that they belong together. On the way it
    // finds a plain stretch to paint with when this piece is a window, a door or an arch.
    private static bool Follow(GameObject wall, in Face face, bool down, ref bool plain, ref Face paint, ModelStore models)
    {
        foreach (int way in (ReadOnlySpan<int>)[-1, 1])
        {
            int missing = 0;
            bool roofed = true;
            for (int i = 1; i <= Run && missing < 3 && (!down && roofed || !plain); i++)
            {
                if (Next(wall, face, way * i, models, out var next) is not { } o)
                {
                    missing++;
                    continue;
                }
                missing = 0;
                if (!plain && Plain(o, next, models)) (plain, paint) = (true, next);
                if (down || !roofed) continue;
                float lowest = float.MaxValue;
                foreach (var roof in Roofs(o, models))
                    if (Cross(roof, face.AlongX, next.Line) is { } section && section.High > 0 && section.Low < ArtShapes.Cells)
                        lowest = Math.Min(lowest, Math.Min(section.At(Math.Max(section.Low, 0)), section.At(Math.Min(section.High, ArtShapes.Cells))));
                roofed = lowest != float.MaxValue;
                down = roofed && lowest + o.Z - wall.Z <= face.Top + Step;
            }
        }
        return down;
    }

    // The wall of the same storey on the same line, some tiles along.
    private static GameObject Next(GameObject wall, in Face face, int along, ModelStore models, out Face next)
    {
        next = default;
        int x = wall.X + (face.AlongX ? along : 0), y = wall.Y + (face.AlongX ? 0 : along);
        for (var o = wall.World.Map.GetTile(x, y, false); o != null; o = o.TNext)
        {
            if (o.IsDestroyed || o is not (Static or Multi or Item { IsMulti: false }) || Math.Abs(o.Z - wall.Z) > 1
                || !Structure(Data(o)) || Data(o).Height < Storey || !models.TryShape(o.Graphic, out var model)) continue;
            for (int first = 0; first + 3 < model.Vertices.Length; first += 4)
            {
                if (model.Vertices[first].Normal.Z > .5f) continue;
                next = new Face(model, first);
                if (next.AlongX == face.AlongX && Math.Abs(next.Line - face.Line) < 1) return o;
            }
        }
        return null;
    }

    // A stretch of wall without a window, a door or a hole in it.
    private static bool Plain(GameObject wall, in Face face, ModelStore models)
    {
        ref readonly var tile = ref Data(wall);
        if (tile.IsWindow || tile.IsDoor || Math.Abs(face.To - face.From) < ArtShapes.Cells - 2) return false;
        if (!models.TryPage(face.Model.Page, false, out var page) || models.Mask(page) is not { } mask) return false;
        var size = mask.GetSize();
        for (int i = 1; i < 8; i++)
        for (int j = 1; j < 8; j++)
        {
            var at = face.Paint(i / 8f, j / 8f);
            if (!mask.GetBit(Math.Clamp((int)(at.X * size.X), 0, size.X - 1), Math.Clamp((int)(at.Y * size.Y), 0, size.Y - 1))) return false;
        }
        return true;
    }
}
