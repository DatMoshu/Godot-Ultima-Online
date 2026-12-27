// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Collections.Generic;

namespace GUO.Game.WorldModels;

using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;

/// <summary>
///     Reads the shape of a building piece from its own art (ADR-0062), so the 3D views need no model files.
/// </summary>
/// <remarks>
///     UO paints every wall, roof, floor and stair to one fixed projection. A point (x, y) of the tile, 0..1 each
///     way, at height z sits at
///
///         column = middle + (x - y) * 22
///         row    = height - 44 + (x + y) * 22 - 4 * z
///
///     so the outline of the paint says where the piece stands. Each reader below finds the flat faces that explain
///     the outline, and the same two formulas give every corner of a face its pixel: from UO's own angle the result
///     is the original picture, and from any other angle neighbouring pieces meet. Art that fits none of them
///     (posts, plants, clutter) has no shape and stays a picture.
///
///     Pure arithmetic on one piece of art: no files, no engine types, the same answer every time.
/// </remarks>
internal static class ArtShapes
{
    internal const int Cells = 22;              // a tile's side, in the units of a model's x and y
    internal const byte RoofSlope = 12;         // the role the shared roof code looks for (WorldModelRoofCourses)

    /// <summary>
    ///     A hanging roof is painted this much higher than it stands. The turned views move it half a tile north-west
    ///     (RoofRegistration), which is the same place on UO's own screen and is where it meets its walls. So its faces
    ///     are kept lowered, with the role <see cref="RoofSlope" />; a view that does not move roofs raises them again.
    /// </summary>
    internal const float RoofDrop = 5.5f;

    /// <summary>One flat face: 3 or 4 corners (cells, cells, UO height), their pixels in <see cref="Paint" />, and that paint.</summary>
    /// <remarks>
    ///     A side and its twin across the piece are <paramref name="OneSided" />: each shows only from its own side, so a
    ///     fence has one row of bars from anywhere, and the holes of a hull show what UO shows through them.
    /// </remarks>
    internal sealed record Face(Vector3[] Corners, Vector2[] Pixels, Vector3 Normal, byte Role, int Width, int Height, uint[] Paint, bool OneSided = false);

    /// <summary>What tiledata says about a piece.</summary>
    internal readonly record struct Tile(bool Wall, bool Roof, bool Surface, bool Excluded, int Height, bool Stair = false, bool Away = false, bool Floor = false);

    private readonly ref struct Art(ReadOnlySpan<uint> pixels, int width, int height)
    {
        internal readonly ReadOnlySpan<uint> Pixels = pixels;
        internal readonly int Width = width, Height = height;

        internal uint this[int x, int y] => (uint)x < (uint)Width && (uint)y < (uint)Height ? Pixels[y * Width + x] : 0;

        /// <summary>The first painted row of a column and the row below its last; false for an empty column.</summary>
        internal bool Column(int x, out int top, out int foot)
        {
            top = foot = 0;
            if ((uint)x >= (uint)Width) return false;
            while (top < Height && Pixels[top * Width + x] == 0) top++;
            if (top == Height) return false;
            foot = Height;
            while (Pixels[(foot - 1) * Width + x] == 0) foot--;
            return true;
        }

        internal Vector2 Project(Vector3 p) => new(Width / 2f + (p.X - p.Y) * Cells, Height - 44 + (p.X + p.Y) * Cells - 4 * p.Z);
    }

    /// <summary>The faces of a piece, or none when its art is not a wall, roof, block or stair.</summary>
    internal static List<Face> Read(ReadOnlySpan<uint> pixels, int width, int height, Tile tile)
    {
        var faces = new List<Face>();
        if (tile.Excluded || width <= 0 || height <= 0 || pixels.Length < width * height) return faces;
        var art = new Art(pixels, width, height);
        if (tile.Roof)
        {
            Roof(art, faces);
            return faces;
        }
        if (tile.Wall) Walls.Read(art, tile.Height, faces);
        if (Settle(art, faces) || !tile.Surface) return faces;
        if (width is >= 42 and <= 50) Steps(art, tile, faces);
        if (Settle(art, faces)) return faces;
        Table(art, tile.Height, !tile.Floor, faces);
        Settle(art, faces);
        return faces;
    }

    private const float Lost = .25f;    // a shape may leave out this much of the paint: ornaments, spikes, a hanging lamp

    /// <summary>
    ///     Finishes a reading: sides that have a twin show from their own side only. A shape that does not give back the
    ///     picture from UO's own angle is a misreading and is dropped. False when nothing is left. (A roof always paints
    ///     more than its own tile. The next piece covers that, so roofs are not asked.)
    /// </summary>
    private static bool Settle(in Art art, List<Face> faces)
    {
        if (faces.Count == 0) return false;
        bool twins = false;
        foreach (var face in faces) twins |= !Seen(face);
        if (twins)
            for (int i = 0; i < faces.Count; i++)
                if (faces[i].Normal.Z < .5f) faces[i] = faces[i] with { OneSided = true };

        var given = new bool[art.Pixels.Length];
        foreach (var face in faces)
            if (Seen(face)) Cover(art, face, given);
        int painted = 0, lost = 0;
        for (int i = 0; i < given.Length; i++)
        {
            if (art.Pixels[i] == 0) continue;
            painted++;
            if (!given[i]) lost++;
        }
        if (lost > Lost * painted) faces.Clear();
        return faces.Count > 0;
    }

    /// <summary>Does the face look towards UO's own camera?</summary>
    private static bool Seen(Face face) => face.Normal.X + face.Normal.Y + face.Normal.Z > 1e-3f;

    /// <summary>Marks the pixels of the picture that a face gives back.</summary>
    private static void Cover(in Art art, Face face, bool[] given)
    {
        Span<Vector2> p = stackalloc Vector2[face.Corners.Length];
        Vector2 low = new(float.MaxValue), high = new(float.MinValue);
        for (int i = 0; i < p.Length; i++)
        {
            p[i] = art.Project(face.Corners[i] / new Vector3(Cells, Cells, 1));
            low = Vector2.Min(low, p[i]);
            high = Vector2.Max(high, p[i]);
        }
        for (int y = Math.Max(0, (int)MathF.Floor(low.Y)); y < Math.Min(art.Height, high.Y); y++)
        for (int x = Math.Max(0, (int)MathF.Floor(low.X)); x < Math.Min(art.Width, high.X); x++)
            if (Inside(p, new Vector2(x + .5f, y + .5f))) given[y * art.Width + x] = true;
    }

    private static bool Inside(ReadOnlySpan<Vector2> p, Vector2 at)
    {
        int left = 0, right = 0;
        for (int i = 0; i < p.Length; i++)
        {
            Vector2 a = p[i], b = p[(i + 1) % p.Length];
            float side = (b.X - a.X) * (at.Y - a.Y) - (b.Y - a.Y) * (at.X - a.X);
            if (side > 0) left++;
            else if (side < 0) right++;
        }
        return left == 0 || right == 0;
    }

    // ---- outlines ------------------------------------------------------------------------------------------------

    /// <summary>
    ///     The heights of the tile's four edges as the paint shows them, 22 columns each: west to north and north to
    ///     east along the top of the paint, west to south and south to east along its foot. NaN where nothing is painted.
    /// </summary>
    private static bool Outline(in Art art, int shift, Span<float> z)
    {
        int above = 0, below = 0;
        for (int i = 0; i < 44; i++)
        {
            float column = i - 21.5f;
            if (!art.Column((int)MathF.Floor(art.Width / 2f + shift - 22 + i), out int top, out int foot))
            {
                z[i] = z[44 + i] = float.NaN;
                continue;
            }
            z[i] = (art.Height - 44 + Math.Abs(column) - top) / 4;
            z[44 + i] = (art.Height - Math.Abs(column) - foot) / 4;
            above++;
            below++;
        }
        return above >= 36 && below >= 36;
    }

    private static float Median(ReadOnlySpan<float> values)
    {
        Span<float> sorted = stackalloc float[values.Length];
        int count = 0;
        foreach (float v in values)
            if (!float.IsNaN(v)) sorted[count++] = v;
        if (count == 0) return float.NaN;
        sorted = sorted[..count];
        sorted.Sort();
        return count % 2 == 1 ? sorted[count / 2] : (sorted[count / 2 - 1] + sorted[count / 2]) / 2;
    }

    private static float Spread(ReadOnlySpan<float> values, float middle)
    {
        float sum = 0;
        int count = 0;
        foreach (float v in values)
        {
            if (float.IsNaN(v)) continue;
            sum += Math.Abs(v - middle);
            count++;
        }
        return count == 0 ? float.MaxValue : sum / count;
    }

    // ---- faces ---------------------------------------------------------------------------------------------------

    /// <summary>
    ///     A face from its corners in tiles. Paint missing at a solid face's rim is taken from the nearest painted
    ///     pixel, so neighbours touch; the holes of a railing or a table's legs stay holes.
    /// </summary>
    private static Face Flat(in Art art, bool solid, params Vector3[] points)
    {
        var pixels = new Vector2[points.Length];
        Vector2 low = new(float.MaxValue), high = new(float.MinValue);
        for (int i = 0; i < points.Length; i++)
        {
            pixels[i] = art.Project(points[i]);
            low = Vector2.Min(low, pixels[i]);
            high = Vector2.Max(high, pixels[i]);
        }
        int x0 = (int)MathF.Floor(low.X) - 1, y0 = (int)MathF.Floor(low.Y) - 1;
        int width = (int)MathF.Ceiling(high.X) + 1 - x0, height = (int)MathF.Ceiling(high.Y) + 1 - y0;
        var paint = new uint[width * height];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
            paint[y * width + x] = art[x0 + x, y0 + y];
        if (solid) Fill(paint, width, height, 6);

        var corners = new Vector3[points.Length];
        for (int i = 0; i < points.Length; i++)
        {
            corners[i] = new Vector3(points[i].X * Cells, points[i].Y * Cells, points[i].Z);
            pixels[i] -= new Vector2(x0, y0);
        }
        // A unit of height is a quarter of a tile's side over 5.5: 22 pixels of ground are 5.5 of height.
        static Vector3 Real(Vector3 p) => new(p.X, p.Y, p.Z * 4);
        var normal = Vector3.Normalize(Vector3.Cross(Real(corners[1]) - Real(corners[0]), Real(corners[2]) - Real(corners[0])));
        if (normal.Z < -1e-4f || Math.Abs(normal.Z) <= 1e-4f && normal.X + normal.Y < 0) normal = -normal;
        return new Face(corners, pixels, normal, 0, width, height, paint);
    }

    private static void Fill(uint[] paint, int width, int height, int rings)
    {
        for (int ring = 0; ring < rings; ring++)
        {
            bool empty = false;
            var before = (uint[])paint.Clone();
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int i = y * width + x;
                if (before[i] != 0) continue;
                uint near = x > 0 ? before[i - 1] : 0;
                if (near == 0 && x + 1 < width) near = before[i + 1];
                if (near == 0 && y > 0) near = before[i - width];
                if (near == 0 && y + 1 < height) near = before[i + width];
                paint[i] = near;
                empty |= near == 0;
            }
            if (!empty) return;
        }
    }

    /// <summary>How much of a face the art paints, 0..1.</summary>
    private static float Painted(in Art art, params Vector3[] points)
    {
        Span<Vector2> p = stackalloc Vector2[points.Length];
        Vector2 low = new(float.MaxValue), high = new(float.MinValue);
        for (int i = 0; i < p.Length; i++)
        {
            p[i] = art.Project(points[i]);
            low = Vector2.Min(low, p[i]);
            high = Vector2.Max(high, p[i]);
        }
        int inside = 0, painted = 0;
        for (int y = (int)MathF.Floor(low.Y); y < high.Y; y++)
        for (int x = (int)MathF.Floor(low.X); x < high.X; x++)
        {
            if (!Inside(p, new Vector2(x + .5f, y + .5f))) continue;
            inside++;
            if (art[x, y] != 0) painted++;
        }
        return inside == 0 ? 0 : (float)painted / inside;
    }

    // ---- roofs ---------------------------------------------------------------------------------------------------

    // A roof piece rises 3 across its tile. Which corners are high makes it a slope (two neighbours), an outer corner
    // (one) or an inner corner (three); a ridge cap has level corners and raised edge middles.
    private const float Rise = 3, Crest = 1.5f, Eave = 4.75f, GoodRoof = .45f;
    private static readonly (int Corners, int Middles)[] RoofShapes = AllRoofShapes();
    private static readonly float[][] RoofOutlines = Array.ConvertAll(RoofShapes, RoofOutline);

    private static (int, int)[] AllRoofShapes()
    {
        var all = new List<(int, int)>();
        for (int corners = 0; corners < 15; corners++)      // bits: north 8, east 4, south 2, west 1
        for (int middles = 0; middles < (corners == 0 ? 16 : 1); middles++)   // north-east 8, south-east 4, south-west 2, north-west 1
            all.Add((corners, middles));
        return all.ToArray();
    }

    private static float[] RoofOutline((int Corners, int Middles) shape)
    {
        float North = shape.Corners >> 3 & 1, East = shape.Corners >> 2 & 1, South = shape.Corners >> 1 & 1, West = shape.Corners & 1;
        var z = new float[88];
        for (int i = 0; i < 22; i++)
        {
            float t = (i + .5f) / 22, crest = Crest * (1 - Math.Abs(2 * t - 1));
            z[i] = Rise * (West + (North - West) * t) + crest * (shape.Middles & 1);
            z[22 + i] = Rise * (North + (East - North) * t) + crest * (shape.Middles >> 3 & 1);
            z[44 + i] = Rise * (West + (South - West) * t) + crest * (shape.Middles >> 1 & 1);
            z[66 + i] = Rise * (South + (East - South) * t) + crest * (shape.Middles >> 2 & 1);
        }
        return z;
    }

    // Paint that hangs over a neighbour costs little, because the neighbour covers it. Paint that is missing costs a lot.
    private static float Misfit(float beyond) => beyond < 0 ? Math.Min(-beyond, 2) : beyond <= 1 ? .12f * beyond : Math.Min(.12f + .3f * (beyond - 1), 1);

    private static bool FitRoof(in Art art, out int shape, out float low)
    {
        Span<float> z = stackalloc float[88];
        float best = float.MaxValue;
        (shape, low) = (0, 0);
        // Nearly every roof hangs between 3.5 and 6. Look further only when nothing there fits. Some pieces are
        // painted two pixels off centre.
        foreach (var (from, to) in ((float, float)[])[(3.5f, 6), (-1, 15)])
        {
            for (int shift = -2; shift <= 2; shift += 2)
            {
                if (!Outline(art, shift, z)) continue;
                for (int s = 0; s < RoofShapes.Length; s++)
                {
                    var (corners, middles) = RoofShapes[s];
                    bool plain = middles == 0 && corners is 0 or 0b1100 or 0b0110 or 0b0011 or 0b1001;
                    float prior = (plain ? 0 : .03f) + (middles != 0 ? .04f : 0) + .01f * Math.Abs(shift);
                    var model = RoofOutlines[s];
                    for (float height = from; height <= to; height += .25f)
                    {
                        float sum = 0;
                        int count = 0;
                        for (int i = 0; i < 88; i++)
                        {
                            if (float.IsNaN(z[i])) continue;
                            float beyond = z[i] - model[i] - height;
                            sum += Misfit(i < 44 ? beyond : -beyond);
                            count++;
                        }
                        float cost = sum / count + prior;
                        if (cost < best) (best, shape, low) = (cost, s, height);
                    }
                }
            }
            if (best < .3f) break;
        }
        return best <= GoodRoof;
    }

    private static void Roof(in Art art, List<Face> faces)
    {
        if (!FitRoof(art, out int shape, out float low)) return;
        // One height for every piece, or the rows of a roof would not meet: each row stands 3 above the one below.
        if (low is >= 3.9f and <= 5.6f) low = Eave;
        var (corners, middles) = RoofShapes[shape];
        Vector3 north = new(0, 0, low + Rise * (corners >> 3 & 1)), east = new(1, 0, low + Rise * (corners >> 2 & 1));
        Vector3 south = new(1, 1, low + Rise * (corners >> 1 & 1)), west = new(0, 1, low + Rise * (corners & 1));
        if (middles != 0)
        {
            Vector3 centre = new(.5f, .5f, low + Crest);
            Vector3 northEast = new(.5f, 0, low + Crest * (middles >> 3 & 1)), southEast = new(1, .5f, low + Crest * (middles >> 2 & 1));
            Vector3 southWest = new(.5f, 1, low + Crest * (middles >> 1 & 1)), northWest = new(0, .5f, low + Crest * (middles & 1));
            ReadOnlySpan<Vector3> rim = [northWest, north, northEast, east, southEast, south, southWest, west];
            for (int i = 0; i < 8; i++) faces.Add(Flat(art, true, centre, rim[i], rim[(i + 1) % 8]));
        }
        else if (north.Z + south.Z == east.Z + west.Z) faces.Add(Flat(art, true, north, east, south, west));
        else
        {
            // Hips and valleys fold along the diagonal through the corner that differs from the other three.
            bool alongNorth = east.Z == west.Z;
            faces.Add(alongNorth ? Flat(art, true, north, east, south) : Flat(art, true, east, south, west));
            faces.Add(alongNorth ? Flat(art, true, north, south, west) : Flat(art, true, east, west, north));
        }
        if (low >= 3) Hang(faces);      // a lower one lies on its tile
    }

    /// <summary>Lowers a hanging roof to where it stands (<see cref="RoofDrop" />).</summary>
    internal static void Hang(List<Face> faces)
    {
        for (int i = 0; i < faces.Count; i++)
        {
            var face = faces[i] with { Role = RoofSlope };
            for (int c = 0; c < face.Corners.Length; c++) face.Corners[c].Z -= RoofDrop;
            faces[i] = face;
        }
    }

    // ---- blocks and stairs ---------------------------------------------------------------------------------------

    private const float SameLevel = 1.2f;       // heights this close belong to one step
    private const float MinBack = 2;            // the hidden sides of a flatter plank are not worth a face
    private const int MaxTreads = 8;
    private const int Short = 4;        // columns a whole tile's paint may stop short of a corner: rounded stones, worn planks

    private readonly record struct Tread(float From, float To, float Height);

    /// <summary>
    ///     A plank, a stone block, a counter, a flight of steps or the corner of one: level treads on a grid. The far
    ///     edges of the paint show the steps that come down towards UO's camera. Those that lead away hide behind their
    ///     own top step, so tiledata says which way they go and each gets an equal share of the height.
    /// </summary>
    private static bool Steps(in Art art, in Tile tile, List<Face> faces)
    {
        Span<float> z = stackalloc float[88], west = stackalloc float[22];
        if (!Outline(art, 0, z)) return false;
        for (int i = 0; i < 22; i++) west[i] = z[21 - i];      // both edges from the north corner outwards
        var east = z[22..44];
        float atWest = Median(west[17..21]), atNorth = Median(z[20..24]), atEast = Median(east[17..21]);
        float tall = Math.Max(atNorth, Math.Max(atWest, atEast));
        bool highWest = tall - atWest < SameLevel, highNorth = tall - atNorth < SameLevel, highEast = tall - atEast < SameLevel;

        List<Tread> alongX, alongY;
        bool inner = false;
        if (Spread(z[..44], Median(z[..44])) < .35f)
        {
            float top = MathF.Round(Median(z[..44]) * 2) / 2;
            // A box that stops short of the tile's west or east corner is a narrower one (Table).
            if (float.IsNaN(z[Short]) || float.IsNaN(z[43 - Short])) return false;
            if (top <= 0 || Painted(art, new(0, 0, top), new(1, 0, top), new(1, 1, top), new(0, 1, top)) < .93f) return false;
            // Of a corner whose steps lead away on both sides, the far edges show only the lowest one.
            int steps = tile is { Stair: true, Away: true } ? (int)MathF.Round(tile.Height / top) : 1;
            alongX = alongY = Equal(steps > 1 ? tile.Height : top, Math.Clamp(steps, 1, MaxTreads), false);
        }
        else if (highNorth)
        {
            // Down to the south, to the east, or both.
            if (highWest && highEast) return false;
            if (highWest && Spread(west, Median(west)) >= .4f || highEast && Spread(east, Median(east)) >= .4f) return false;
            if (!highWest && tall - atWest <= 1.5f || !highEast && tall - atEast <= 1.5f) return false;
            alongX = highEast ? Equal(MathF.Round(tall), 1, false) : Measured(east);
            alongY = highWest ? Equal(MathF.Round(tall), 1, false) : Measured(west);
            if (alongX == null || alongY == null) return false;
        }
        else
        {
            if (!tile.Stair) return false;
            tall = MathF.Round(tall * 2) / 2;
            int steps = (int)MathF.Round(tall / Math.Max(.1f, atNorth));
            if (steps is < 2 or > MaxTreads) return false;
            if (highWest && highEast)
            {
                alongX = alongY = Equal(tall, steps, false);
                inner = true;
            }
            else
            {
                var level = highWest ? east : west;
                if (Spread(level, Median(level)) >= .4f) return false;
                var away = Equal(tall, steps, false);
                var other = tile.Away ? Equal(tall, 1, false) : Equal(tall, steps, true);
                (alongX, alongY) = highWest ? (other, away) : (away, other);
            }
        }

        float At(int i, int j)
        {
            if (i < 0 || j < 0 || i >= alongX.Count || j >= alongY.Count) return 0;
            return inner ? Math.Max(alongX[i].Height, alongY[j].Height) : Math.Min(alongX[i].Height, alongY[j].Height);
        }
        float least = alongX.Count + alongY.Count > 2 ? .1f : MinBack;
        for (int j = 0; j < alongY.Count; j++)
        for (int i = 0; i < alongX.Count; i++)
        {
            float h = At(i, j);
            if (h <= 0) continue;
            float x0 = alongX[i].From, x1 = alongX[i].To, y0 = alongY[j].From, y1 = alongY[j].To;
            faces.Add(Flat(art, true, new(x0, y0, h), new(x1, y0, h), new(x1, y1, h), new(x0, y1, h)));
            float under = At(i, j + 1);
            if (h > under) Side(art, faces, new(x0, y1, under), new(x1, y1, under), new(x1, y1, h), new(x0, y1, h));
            under = At(i + 1, j);
            if (h > under) Side(art, faces, new(x1, y1, under), new(x1, y0, under), new(x1, y0, h), new(x1, y1, h));

            // The sides UO cannot show get the paint of those it does show, across from them at the same height.
            under = At(i, j - 1);
            for (int o = 0; h - under >= least && o < alongY.Count; o++)
            {
                float low = Math.Max(under, At(i, o + 1)), high = Math.Min(h, At(i, o)), at = alongY[o].To;
                if (high > low) Back(art, faces, new(x0, at, low), new(x1, at, low), new(x1, at, high), new(x0, at, high), new(0, y0 - at, 0));
            }
            under = At(i - 1, j);
            for (int o = 0; h - under >= least && o < alongX.Count; o++)
            {
                float low = Math.Max(under, At(o + 1, j)), high = Math.Min(h, At(o, j)), at = alongX[o].To;
                if (high > low) Back(art, faces, new(at, y1, low), new(at, y0, low), new(at, y0, high), new(at, y1, high), new(x0 - at, 0, 0));
            }
        }
        return true;
    }

    /// <summary>Treads of one size, the highest at 1, or at 0 when they go <paramref name="down" />.</summary>
    private static List<Tread> Equal(float tall, int steps, bool down)
    {
        var treads = new List<Tread>();
        for (int i = 0; i < steps; i++) treads.Add(new Tread((float)i / steps, (i + 1f) / steps, tall * (down ? steps - i : i + 1) / steps));
        return treads;
    }

    /// <summary>The treads along one far edge, from the north corner outwards; null when it does not step down.</summary>
    private static List<Tread> Measured(ReadOnlySpan<float> edge)
    {
        var treads = new List<Tread>();
        for (int i = 0; i < edge.Length;)
        {
            int first = i;
            float height = Math.Max(0, MathF.Round(edge[i]));
            if (float.IsNaN(height)) return null;
            while (i < edge.Length && Math.Max(0, MathF.Round(edge[i])) == height) i++;
            if (treads.Count == MaxTreads || treads.Count > 0 && height > treads[^1].Height) return null;
            treads.Add(new Tread((float)first / edge.Length, (float)i / edge.Length, height));
        }
        return treads;
    }

    private static void Side(in Art art, List<Face> faces, Vector3 a, Vector3 b, Vector3 c, Vector3 d)
    {
        float painted = Painted(art, a, b, c, d);
        if (painted > .02f) faces.Add(Flat(art, painted >= .9f, a, b, c, d));
    }

    /// <summary>The same for a hidden side: the given one's paint, moved across. A side that is there already lends its own.</summary>
    private static void Back(in Art art, List<Face> faces, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 move)
    {
        Vector3 one = a * new Vector3(Cells, Cells, 1), other = c * new Vector3(Cells, Cells, 1);
        int from = faces.FindIndex(face => face.Corners[0] == one && face.Corners[2] == other);
        if (from >= 0)
        {
            faces.Add(Across(faces[from], move));
            return;
        }
        from = faces.Count;
        Side(art, faces, a, b, c, d);
        if (faces.Count > from) faces[from] = Across(faces[from], move);
    }

    /// <summary>A side's twin across the piece, facing the other way.</summary>
    private static Face Across(Face face, Vector3 tiles) => face with
    {
        Corners = Array.ConvertAll(face.Corners, p => p + tiles * new Vector3(Cells, Cells, 1)), Normal = -face.Normal
    };

    // ---- tables and boxes ----------------------------------------------------------------------------------------

    /// <summary>
    ///     A level top that is no whole tile: a table across two tiles, a bench, a crate. The far edges of the paint and
    ///     the height in tiledata say where the top begins. The near edges are its own when it stands on legs, and the
    ///     ground's when it is solid; the paint's left and right end tell which.
    /// </summary>
    private static bool Table(in Art art, int tall, bool furniture, List<Face> faces)
    {
        const int Least = 12;       // columns
        const int Highest = 12;     // UO's furniture is lower than this
        const float Off = 4;        // a leg or a cloth costs a column this much at most
        if (tall is < 3 or > 24) return false;
        furniture &= tall <= Highest;
        var columns = new List<(float C, int Head, int Foot)>();
        for (int x = 0; x < art.Width; x++)
            if (art.Column(x, out int head, out int foot)) columns.Add((x + .5f - art.Width / 2f, head, foot));
            else if (columns.Count > 0) break;
        if (columns.Count < Least) return false;

        // Two straight edges that meet at a corner: the split and the two lines that cost least.
        (float Left, float Right, float Cost, int Split) Edges(bool far)
        {
            float Row(int i) => far ? columns[i].Head : columns[i].Foot;
            float slant = far ? 1 : -1;     // rows fall towards the far corner and rise towards the near one
            (float, float, float, int) best = (0, 0, float.MaxValue, 0);
            var line = new float[columns.Count];
            for (int split = 0; split <= columns.Count; split++)
            {
                float Middle(int from, int to, float sign)
                {
                    if (to <= from) return float.NaN;
                    for (int i = from; i < to; i++) line[i - from] = Row(i) + sign * columns[i].C;
                    Array.Sort(line, 0, to - from);
                    return line[(to - from) / 2];
                }
                float left = Middle(0, split, slant), right = Middle(split, columns.Count, -slant), cost = 0;
                for (int i = 0; i < columns.Count; i++)
                    cost += Math.Min(Off, i < split ? Math.Abs(Row(i) + slant * columns[i].C - left) : Math.Abs(Row(i) - slant * columns[i].C - right));
                if (cost < best.Item3) best = (left, right, cost, split);
            }
            return best with { Item3 = best.Item3 / columns.Count };
        }
        var (farLeft, farRight, farCost, _) = Edges(true);
        var (nearLeft, nearRight, nearCost, near) = Edges(false);
        if (float.IsNaN(farLeft + farRight + nearLeft + nearRight) || farCost > 1 || nearCost > 2) return false;

        float ground = 44 - art.Height, edge = art.Width / 2f - .5f, first = columns[0].C - .5f, last = columns[^1].C + .5f;
        float x0 = (farLeft + ground + 4 * tall) / 44, y0 = (farRight + ground + 4 * tall) / 44, x1 = 0, y1 = 0;
        // Paint that hangs below its near edge is a leg, and the edge is the top's.
        bool found = false, legs = false;
        for (int i = 0; i < columns.Count; i++)
            legs |= columns[i].Foot - (i < near ? nearLeft + columns[i].C : nearRight - columns[i].C) > 2 * tall;
        // The near edges are the top's own, the ground's, or one of each on a piece that goes on in the next one.
        Span<float> south = stackalloc float[2], east = stackalloc float[2], stray = stackalloc float[2], other = stackalloc float[2];
        for (int i = 0; i < 2; i++)
        {
            float under = i == 0 ? 4 * tall : 0;
            (south[i], east[i]) = ((nearLeft + ground + under) / 44, (nearRight + ground + under) / 44);
            float left = (x0 - south[i]) * Cells - first, right = last - (east[i] - y0) * Cells;
            // Paint that stops at the picture's own edge goes on in the next piece.
            stray[i] = first <= -edge ? Math.Max(0, left) : Math.Abs(left);
            other[i] = last >= edge ? Math.Max(0, right) : Math.Abs(right);
        }
        float best = float.MaxValue;
        foreach (var (s, e, cost) in (ReadOnlySpan<(int, int, float)>)[(0, 0, 0), (1, 1, 0), (0, 1, 1), (1, 0, 1)])
        {
            // Many a curved side of a ship would pass for a box as well. Only furniture may be anything but a plain fit.
            if (furniture ? legs && (s, e) != (0, 0) : s != e) continue;
            float score = stray[s] + other[e] + cost;
            if (score >= 6) continue;
            // A piece cut off by its picture fits more than one way. The likely one stays on its own tile.
            float beyond = Math.Max(0, -x0) + Math.Max(0, -y0) + Math.Max(0, east[e] - 1) + Math.Max(0, south[s] - 1);
            if (furniture) score += Cells / 2f * beyond;
            if (score >= best) continue;
            (best, x1, y1, found) = (score, east[e], south[s], true);
        }
        if (!found || x1 - x0 is < .2f or > 1.5f || y1 - y0 is < .2f or > 1.5f || x0 < -.5f || y0 < -.5f || x1 > 1.6f || y1 > 1.6f) return false;

        Vector3 a = new(x0, y0, tall), b = new(x1, y0, tall), c = new(x1, y1, tall), d = new(x0, y1, tall);
        if (Painted(art, a, b, c, d) < .9f) return false;
        int before = faces.Count;
        faces.Add(Flat(art, true, d, c, b, a));
        Side(art, faces, d with { Z = 0 }, c with { Z = 0 }, c, d);
        int south1 = faces.Count;
        Side(art, faces, c with { Z = 0 }, b with { Z = 0 }, b, c);
        // The legs and sides UO could not show are those it did show, across from them.
        for (int i = before + 1, end = faces.Count; i < end; i++)
            faces.Add(Across(faces[i], i < south1 ? new(0, y0 - y1, 0) : new(x0 - x1, 0, 0)));
        return true;
    }

    // ---- walls ---------------------------------------------------------------------------------------------------

    /// <summary>
    ///     A wall is a slanted strip whose foot follows one of the tile's edges. Standing on the line y = c its foot is
    ///     at  row = height + column + 44 * (c - 1),  and on x = c at  row = height - column + 44 * (c - 1). Paint above
    ///     the height in tiledata is the wall's top seen from above: a level strip as deep as it was painted.
    /// </summary>
    private static class Walls
    {
        private const int MinColumns = 8;       // fewer is a post or an ornament
        private const int MinPost = 3;          // a post is at least four columns wide
        private const int MinOpenColumns = 16, MinStanding = 5;
        private const double Slack = 2;         // pixels a foot may stray from its line: rough stone, dithered edges
        private const double MaxTop = 24;       // more painted top than this is something else
        private const int MinSide = 2;          // columns a block shows of its thin side
        private const double Rough = 3, GoodBox = .85;
        private const double Hair = .4;         // a back stands this much further out, so the ends of blocks stay inside

        private static readonly bool[] Axes = { true, false };

        private readonly record struct Strip(bool AlongX, double At, int First, int Last);

        /// <summary>The row of a strip's foot at a column, both in the art's own pixels.</summary>
        private static double Foot(bool alongX, double at, int width, int height, double column) =>
            height + (alongX ? 1 : -1) * (column - width / 2d) + 44 * (at - 1);

        internal static void Read(in Art art, int tall, List<Face> faces)
        {
            if (Box(art, tall, faces)) return;
            List<(int X, int Foot)> all = new(), left = new(), right = new();
            for (int x = 0; x < art.Width; x++)
            {
                if (!art.Column(x, out _, out int foot)) continue;
                all.Add((x, foot));
                (x + .5 < art.Width / 2d ? left : right).Add((x, foot));
            }
            // Two different edges make a corner piece.
            Strip? a = Fit(art, left), b = Fit(art, right);
            if (a is { } west && b is { } east && west.AlongX != east.AlongX)
            {
                Raise(art, west, tall, faces);
                Raise(art, east, tall, faces);
            }
            else if (Fit(art, all) is { } whole) Raise(art, whole, tall, faces, alone: true);
            else if ((a != null || left.Count < MinColumns) && (b != null || right.Count < MinColumns))
            {
                if (a is { } one) Raise(art, one, tall, faces);
                if (b is { } two) Raise(art, two, tall, faces);
            }
            else Open(art, all, tall, faces);
        }

        /// <summary>
        ///     A block of stone, a stack of logs: two sides and a top that together explain the whole outline. The two
        ///     sides UO cannot show get the paint of the ones across from them, so a row of blocks is solid all round.
        /// </summary>
        private static bool Box(in Art art, int tall, List<Face> faces)
        {
            int first = -1, last = -1, lowest = 0, corner = 0;
            for (int x = 0; x < art.Width; x++)
            {
                if (!art.Column(x, out _, out int foot)) continue;
                if (first < 0) first = x;
                last = x;
                if (foot > lowest) (lowest, corner) = (foot, x);
            }
            if (tall == 0 || first < 0 || last - first < MinPost) return false;

            // Where each side stands: its foot runs down to the near corner at one row a column.
            var south = new List<double>();
            var east = new List<double>();
            for (int x = first; x <= last; x++)
            {
                if (!art.Column(x, out _, out int foot)) return false;
                if (x < corner) south.Add(foot - (x + .5));
                else if (x > corner) east.Add(foot + (x + .5));
            }
            int side = last - first < MinColumns ? 1 : MinSide;
            if (south.Count < side || east.Count < side) return false;
            south.Sort();
            east.Sort();
            double middle = art.Width / 2d, down = south[south.Count / 2], up = east[east.Count / 2], near = (up - down) / 2;
            double y1 = 1 + (down + middle - art.Height) / 44, x1 = 1 + (up - middle - art.Height) / 44;
            if (x1 is < -.1 or > 1.1 || y1 is < -.1 or > 1.1) return false;
            double x0 = x1 - (near - first) / Cells, y0 = y1 - (last + 1 - near) / Cells;

            // The far edges of the top give its height, column by column.
            var heights = new List<double>();
            for (int x = first; x <= last; x++)
            {
                art.Column(x, out int head, out _);
                double column = x + .5 - middle;
                heights.Add(art.Height - 44 + 44 * Math.Max(x0 - column / Cells / 2, y0 + column / Cells / 2) - head);
            }
            heights.Sort();
            double height = heights[heights.Count / 2];
            if (height < 4) return false;
            int fits = 0;
            for (int x = first; x <= last; x++)
            {
                art.Column(x, out int head, out int foot);
                double column = x + .5 - middle, ground = x + .5 < near ? down + x + .5 : up - x - .5;
                double far = art.Height - 44 + 44 * Math.Max(x0 - column / Cells / 2, y0 + column / Cells / 2) - height;
                if (Math.Abs(foot - ground) <= Rough && Math.Abs(head - far) <= Rough) fits++;
            }
            int edge = (int)Math.Round(near);
            if (fits < GoodBox * (last + 1 - first) || edge <= first || edge > last) return false;

            if (x0 * Cells is > -3 and < 3) x0 = 0;     // out to the tile's edge, so neighbours touch
            if (y0 * Cells is > -3 and < 3) y0 = 0;
            double stands = Math.Abs(height - 4 * tall) <= 6 ? tall : height / 4;
            Raise(art, new Strip(true, y1, first, edge - 1), tall, faces, (4 * stands, 44 * (y1 - y0)));
            Raise(art, new Strip(false, x1, edge, last), tall, faces, (4 * stands, 44 * (x1 - x0)));
            float h = (float)(height / 4);
            Vector3 northWest = new((float)x0, (float)y0, h), northEast = new((float)x1, (float)y0, h);
            Vector3 southEast = new((float)x1, (float)y1, h), southWest = new((float)x0, (float)y1, h);
            // From the front edge back, like every other wall's top.
            var top = x1 - x0 >= y1 - y0 ? Flat(art, true, southWest, southEast, northEast, northWest) : Flat(art, true, southEast, northEast, northWest, southWest);
            for (int i = 0; i < 4; i++) top.Corners[i].Z = (float)stands;
            faces.Add(top);
            return true;
        }

        /// <summary>
        ///     Arches, pillars and beams: only part of the piece reaches the ground, or none of it. The lowest point is
        ///     the corner between its two sides, and each side belongs to the wall line through that corner. A piece
        ///     that hangs is placed by its painted top instead, on the tile's front edge.
        /// </summary>
        private static void Open(in Art art, List<(int X, int Foot)> columns, int tall, List<Face> faces)
        {
            if (columns.Count < MinOpenColumns) return;     // a post looks the same from every side
            int lowest = 0, from = 0, to = 0;
            foreach (var (x, foot) in columns)
            {
                if (foot > lowest) (lowest, from) = (foot, x);
                if (foot == lowest) to = x;
            }
            double corner = (from + to) / 2d + .5;
            Strip? Side(bool alongX, in Art art, out bool empty)
            {
                double at = 1 + (lowest - Foot(alongX, 1, art.Width, art.Height, corner)) / 44;
                int first = -1, last = -1, standing = 0;
                foreach (var (x, foot) in columns)
                {
                    if (x + .5 <= corner != alongX) continue;
                    if (first < 0) first = x;
                    last = x;
                    if (Math.Abs(foot - Foot(alongX, at, art.Width, art.Height, x + .5)) <= Slack) standing++;
                }
                empty = first < 0 || last - first < 3;
                return standing >= MinStanding && at is >= -.1 and <= 1.1 ? new Strip(alongX, Math.Clamp(at, 0, 1), first, last) : null;
            }
            var left = Side(true, art, out bool noLeft);
            var right = Side(false, art, out bool noRight);
            if ((left != null || right != null) && (left != null || noLeft) && (right != null || noRight))
            {
                // Paint that stops well short of the piece's height is something else, such as a corbel.
                if (Lift(art, left ?? right.Value) < 4 * tall - 8) return;
                if (left is { } one) Raise(art, one, tall, faces);
                if (right is { } two) Raise(art, two, tall, faces);
                return;
            }

            var heads = new double[columns.Count];
            foreach (bool alongX in Axes)
            {
                for (int i = 0; i < heads.Length; i++)
                {
                    art.Column(columns[i].X, out int head, out _);
                    heads[i] = Foot(alongX, 1, art.Width, art.Height, columns[i].X + .5) - head;
                }
                Array.Sort(heads);
                double top = heads[heads.Length / 2];
                int level = 0;
                foreach (double head in heads)
                    if (Math.Abs(head - top) <= Slack) level++;
                if (2 * level < heads.Length || top - 4 * tall is < -3 or > MaxTop) continue;
                Raise(art, new Strip(alongX, 1, columns[0].X, columns[^1].X), tall, faces);
                return;
            }
        }

        private static double Lift(in Art art, Strip strip)
        {
            double top = 0;
            for (int x = strip.First; x <= strip.Last; x++)
                if (art.Column(x, out int head, out _)) top = Math.Max(top, Foot(strip.AlongX, strip.At, art.Width, art.Height, x + .5) - head);
            return top;
        }

        private static Strip? Fit(in Art art, List<(int X, int Foot)> columns)
        {
            if (columns.Count < MinColumns) return null;
            double close = -1, at = 0;
            bool alongX = true;
            var strays = new double[columns.Count];
            foreach (bool axis in Axes)
            {
                for (int i = 0; i < strays.Length; i++) strays[i] = columns[i].Foot - Foot(axis, 1, art.Width, art.Height, columns[i].X + .5);
                Array.Sort(strays);
                double middle = strays[strays.Length / 2];
                double share = 0;
                foreach (double stray in strays)
                    if (Math.Abs(stray - middle) <= Slack) share++;
                share /= strays.Length;
                if (share > close) (close, alongX, at) = (share, axis, 1 + middle / 44);
            }
            if (close < .6 || at is < -.1 or > 1.1) return null;

            // The strip is the run of columns that stand on the line, inside the tile. What sticks out beyond it is the
            // painted top or an ornament.
            int first = -1, last = -1, good = 0;
            foreach (var (x, foot) in columns)
            {
                double along = (alongX ? 1 : -1) * (x + .5 - art.Width / 2d) / Cells + at;
                if (Math.Abs(foot - Foot(alongX, at, art.Width, art.Height, x + .5)) > Slack + 1 || along is < -.03 or > 1.03) continue;
                if (first < 0) first = x;
                last = x;
                good++;
            }
            return good < MinColumns ? null : new Strip(alongX, Math.Clamp(at, 0, 1), first, last);
        }

        /// <summary>
        ///     Is the paint above a wall's height the points of a palisade, the posts of a fence or the broken edge of a
        ///     ruin? Then there is no level top to walk along, and the piece stands as one upright panel.
        /// </summary>
        private static bool Ragged(in Art art, Strip strip, int tall, double deep)
        {
            int sign = strip.AlongX ? 1 : -1, top = 0, painted = 0, face = 0, solid = 0, split = 0;
            for (int quarter = 1; quarter <= 3; quarter++)
            {
                int runs = 0, gap = 2;
                for (int x = strip.First; x <= strip.Last; x++)
                {
                    if (!Above(art, x, deep * quarter / 4)) gap++;
                    else
                    {
                        if (gap >= 2) runs++;
                        gap = 0;
                    }
                }
                if (runs >= 2) split++;
            }
            for (int x = strip.First; x <= strip.Last; x++)
            {
                for (int back = 1; back < deep - 1; back++, top++)
                    if (Above(art, x, back)) painted++;
                double ground = Foot(strip.AlongX, strip.At, art.Width, art.Height, x + .5);
                for (int up = 2; up < 4 * tall - 2; up++, face++)
                    if (art[x, (int)Math.Floor(ground - up)] != 0) solid++;
            }
            double share = top == 0 ? 1 : (double)painted / top, closed = face == 0 ? 1 : (double)solid / face;
            return share < .5 || deep >= 12 && split >= 2 && share < .75 || deep >= 20 && closed < .92 && share < .65;

            bool Above(in Art art, int x, double back) =>
                art[(int)Math.Floor(x + .5 + sign * back / 2), (int)Math.Floor(Foot(strip.AlongX, strip.At, art.Width, art.Height, x + .5) - 4 * tall - back / 2 - .5)] != 0;
        }

        // One side with its painted top, and the side across from it. A box says how high and how thick it is.
        private static void Raise(in Art art, Strip strip, int tall, List<Face> faces, (double Height, double Thick)? box = null, bool alone = false)
        {
            int sign = strip.AlongX ? 1 : -1, artWidth = art.Width, artHeight = art.Height;
            double middle = artWidth / 2d;
            double Ground(double column) => Foot(strip.AlongX, strip.At, artWidth, artHeight, column);

            // Take the strip out to the tile's edge where the paint stops a pixel or two short, so neighbours touch.
            double first = strip.First, last = strip.Last + 1;
            for (int edge = 0; edge <= 1; edge++)
            {
                double column = middle + sign * (edge - strip.At) * Cells;
                if (Math.Abs(column - first) <= 3) first = column;
                if (Math.Abs(column - last) <= 3) last = column;
            }

            double top = 0, low = 0;
            for (int x = strip.First; x <= strip.Last; x++)
            {
                if (!art.Column(x, out int head, out int foot)) continue;
                top = Math.Max(top, Ground(x + .5) - head);
                low = Math.Max(Math.Min(low, Ground(x + .5) - foot), -4);
            }
            double deep = top - 4 * tall;
            if (tall == 0 || deep is < 2 or > MaxTop) deep = 0;
            else if (alone && Ragged(art, strip, tall, deep)) deep = 0;
            double face = top - deep, thick = deep;
            if (box is { } block) (face, thick, deep) = (block.Height, block.Thick, 0);

            // The level top reaches back from the face: 22 columns and 22 rows for every tile of depth.
            double reach = deep / 44 * Cells;
            int x0 = (int)Math.Floor(Math.Min(first, first + sign * reach)), x1 = (int)Math.Ceiling(Math.Max(last, last + sign * reach));
            int y0 = (int)Math.Floor(Math.Min(Ground(first), Ground(last)) - face - deep) - 1, y1 = (int)Math.Ceiling(Math.Max(Ground(first), Ground(last)) - low);
            int width = x1 - x0, height = y1 - y0;
            var paint = new uint[width * height];
            for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++)
            {
                // Beside the strip repeat its nearest column, following the slant. Above it take the art as painted.
                uint value = Ground(x + .5) - y > face ? art[x, y] : 0;
                if (value == 0)
                {
                    int inside = Math.Clamp(x, strip.First, strip.Last), row = y + sign * (inside - x);
                    value = art[inside, row];
                    if (value == 0 && row > 0) value = art[inside, row - 1];   // one more row at the foot hides the ground's seam
                }
                paint[(y - y0) * width + x - x0] = value;
            }

            void Add(Vector3 normal, double behind, params (double Column, double Lift, double Back)[] corners)
            {
                var points = new Vector3[corners.Length];
                var pixels = new Vector2[corners.Length];
                for (int i = 0; i < corners.Length; i++)
                {
                    var (column, lift, back) = corners[i];
                    float along = (float)((sign * (column - middle) / Cells + strip.At) * Cells), across = (float)((strip.At - (back + behind) / 44) * Cells);
                    points[i] = strip.AlongX ? new(along, across, (float)(lift / 4)) : new(across, along, (float)(lift / 4));
                    pixels[i] = new((float)(column + sign * back / 2 - x0), (float)(Ground(column) - lift - back / 2 - y0));
                }
                faces.Add(new Face(points, pixels, normal, 0, width, height, paint));
            }

            var normal = strip.AlongX ? Vector3.UnitY : Vector3.UnitX;
            Add(normal, 0, (first, low, 0), (last, low, 0), (last, face, 0), (first, face, 0));
            // The side UO never painted gets the same paint.
            if (thick > 0) Add(-normal, thick + Hair, (first, low, 0), (last, low, 0), (last, face, 0), (first, face, 0));
            if (deep > 0) Add(Vector3.UnitZ, 0, (first, face, 0), (last, face, 0), (last, face, deep), (first, face, deep));
        }
    }
}
