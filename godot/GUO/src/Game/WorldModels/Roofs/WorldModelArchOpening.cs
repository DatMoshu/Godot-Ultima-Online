// SPDX-License-Identifier: BSD-2-Clause
// Shared by both clients. Edit UltimateProtocol/shared/worldmodels/roofs/WorldModelArchOpening.cs.
using System;
using System.Collections.Generic;
using Uohd.WorldModels;

#if GODOT
using GUO.Game.GameObjects;
using GUO.Game.Movement;
namespace GUO.Game.WorldModels;
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;
using Color = GUO.Compat.Color;
#else
using ClassicUO.Game.GameObjects;
using Microsoft.Xna.Framework;
using ClassicUO.Game.Movement;
namespace ClassicUO.Game.WorldModels;
#endif

// One section for the entire opening, expressed in each placed tile's local
// coordinates. Wider spans can extend into an authored overhead course.
internal sealed partial class WorldModelArchOpening
{
    internal enum Section { Sandstone, Plaster, RoofSandstone, Brick, ShortSandstone, ColumnSandstone, BridgeStone, CourtStone, Fieldstone }

    private const int Tile = 22;
    internal const ushort KeystonePage = ushort.MaxValue - 3;
    internal const float CourseBase = 20;
    private static readonly bool BrickEnabled = Environment.GetEnvironmentVariable("UOHD_BRICK_ARCHES") != "0";
    private readonly bool alongY;
    private readonly int offset, last;
    private readonly float span, spring, crown, inner;
    private readonly float start;
    private readonly bool capTop;
    private readonly bool stoneCoping;
    private readonly float courseHeight;
    private readonly bool onColumns;
    private readonly bool storeySandstone;
    private readonly int lowerStart, lowerEnd;
    private readonly float[] breaks;

    internal WorldModelArchOpening(bool alongY, int offset, int separation = 2, Section section = Section.Sandstone,
        bool separateCenter = false, float courseHeight = CourseBase)
    {
        this.courseHeight = courseHeight;
        stoneCoping = section is Section.CourtStone or Section.Fieldstone;
        this.alongY = alongY;
        this.offset = offset;
        last = separation * Tile;
        bool plaster = section == Section.Plaster;
        bool brick = section == Section.Brick;
        bool shortSandstone = section == Section.ShortSandstone;
        onColumns = section == Section.ColumnSandstone;
        storeySandstone = section == Section.RoofSandstone && separation == 2;
        start = shortSandstone ? 8 : 0;
        float bearing = section == Section.CourtStone ? 13 : section == Section.Fieldstone ? 14 : 12;
        span = shortSandstone ? 28 : last + (plaster || brick ? 11 : bearing);
        capTop = section is Section.ShortSandstone or Section.RoofSandstone or Section.ColumnSandstone
            or Section.BridgeStone or Section.CourtStone or Section.Fieldstone;
        inner = plaster || brick ? 17 : bearing;
        spring = onColumns ? 0 : shortSandstone ? 11.5f : plaster ? 9 : 11;
        // The gap tiles have no lower wall. Their existing courses start at
        // Z20, so the ellipse must reach that level at both ends of the gap.
        float riseAtLastTile = Ellipse(last);
        crown = section switch
        {
            Section.Brick => 18.5f,
            Section.BridgeStone => 17.5f,
            Section.CourtStone or Section.Fieldstone => 18.5f,
            Section.ShortSandstone => 16.5f,
            Section.ColumnSandstone => 9.5f,
            Section.Plaster or Section.RoofSandstone => separation == 1 ? 17.75f : 19.5f,
            _ => Math.Max(22.5f, spring + (CourseBase - spring) / riseAtLastTile + .45f)
        };
        // Divide the missing spandrel at an existing tile boundary.
        int split = ((separation + 1) / 2) * Tile;
        OwnsSpandrel = separation > 1 && section != Section.Sandstone && !separateCenter;
        lowerStart = OwnsSpandrel && offset == last ? split - offset : 0;
        lowerEnd = OwnsSpandrel && offset == 0 ? split : Tile;
        breaks = MakeBreaks(section == Section.BridgeStone ? 12 : 48);
    }

    internal bool AlongY => alongY;
    internal bool OwnsSpandrel { get; }
    internal bool CrossesCourse => crown > CourseBase;
    internal float Run(Vector3 p) => alongY ? p.Y : p.X;

    // Which placed tiles join into an opening, and what a classic sandstone end draws, are the
    // shared placement rules (Uohd.WorldModels.ArchitecturalPlacement) over the client's tiles.
    // This class keeps the opening's geometry and meshes.
    internal static bool IsSandstoneCenter(ushort graphic) => ArchitecturalPlacement.IsSandstoneCenter(graphic);
    internal static bool IsHalf(ushort graphic) => ArchitecturalPlacement.IsHalf(graphic);
    internal static ushort CourtWall(ushort graphic) => ArchitecturalPlacement.CourtWall(graphic);
    internal static bool IsCourse(ushort graphic) => ArchitecturalPlacement.IsCourse(graphic);
    internal static bool IsPlasterHalf(ushort graphic) => ArchitecturalPlacement.IsPlasterHalf(graphic);
    internal static ushort BrickWall(ushort graphic) => ArchitecturalPlacement.BrickWall(graphic);
    internal static ushort BrickMaterial(ushort graphic) => ArchitecturalPlacement.BrickMaterial(graphic);
    internal static ushort BrickSpandrelMaterial(ushort graphic) => ArchitecturalPlacement.BrickSpandrelMaterial(graphic);

    internal WorldModelArchOpening(in ArchOpeningInfo info)
        : this(info.AlongY, info.Offset, info.Separation, (Section)info.Section, info.SeparateCenter, info.CourseHeight)
    {
    }

    internal static bool HasBrickPairBelow(GameObject wall, bool east)
    {
        var columns = new ClientColumnSource(wall.World);
        return ArchitecturalPlacement.HasBrickPairBelow(ref columns, ClientColumnSource.Place(wall), east, BrickEnabled);
    }

    internal static bool ReplacesBrickCourse(GameObject course)
    {
        // A short course overlaps both the reconstructed crown and the
        // storey directly above it. Keep freestanding coping as its own art.
        var columns = new ClientColumnSource(course.World);
        return ArchitecturalPlacement.ReplacesBrickCourse(ref columns, ClientColumnSource.Place(course), BrickEnabled);
    }

    internal static bool TryGet(GameObject obj, out WorldModelArchOpening opening)
    {
        opening = default;
        var columns = new ClientColumnSource(obj.World);
        if (!ArchitecturalPlacement.TryResolveArch(ref columns, ClientColumnSource.Place(obj), BrickEnabled, out var info))
            return false;
        opening = new WorldModelArchOpening(info);
        return true;
    }

    private float Ellipse(float u)
    {
        float x = 2 * (u - start) / span - 1;
        return MathF.Sqrt(Math.Max(0, 1 - x * x));
    }

    private float Height(float u) => spring + (crown - spring) * Ellipse(u);

    private float[] MakeBreaks(int segments)
    {
        var points = new List<float> { start, start + span };
        for (int seam = Tile; seam <= last; seam += Tile) points.Add(seam);
        for (int i = 1; i < segments; i++) points.Add(start + (1 - MathF.Cos(i * MathF.PI / segments)) * span / 2);
        if (CrossesCourse)
        {
            float crossing = span / 2 * (1 - MathF.Sqrt(1 - MathF.Pow((CourseBase - spring) / (crown - spring), 2)));
            points.Add(crossing);
            points.Add(span - crossing);
        }
        points.Sort();
        return points.ToArray();
    }

    internal IEnumerable<(float U0, float Z0, float U1, float Z1)> Segments() => Segments(0, Tile);

    internal IEnumerable<(float U0, float Z0, float U1, float Z1)> LowerSegments()
    {
        if (!onColumns)
        {
            foreach (var segment in Segments(lowerStart, lowerEnd)) yield return segment;
            yield break;
        }
        // The source first half rises from the neighboring capital's east
        // edge. The second lands on this tile's 12..22 capital. The common
        // crown and horizontal tangents keep the asymmetric halves joined.
        bool first = offset == 0;
        Vector2 a = first ? Vector2.Zero : new(0, crown);
        Vector2 b = first ? new(2, 4.5f) : new(7, crown);
        Vector2 c = first ? new(14, crown) : new(11.8f, 4.75f);
        Vector2 d = first ? new(Tile, crown) : new(12, 0);
        Vector2 left = a;
        const int count = 10;
        for (int i = 1; i <= count; ++i)
        {
            float t = i / (float)count, s = 1 - t;
            var right = s * s * s * a + 3 * s * s * t * b + 3 * s * t * t * c + t * t * t * d;
            yield return (left.X, left.Y, right.X, right.Y);
            left = right;
        }
    }

    private IEnumerable<(float U0, float Z0, float U1, float Z1)> Segments(int low, int high)
    {
        for (int i = 1; i < breaks.Length; i++)
        {
            float a = breaks[i - 1] - offset, b = breaks[i] - offset;
            if (a >= low && b <= high && b - a > .0001f)
                yield return (a, Height(breaks[i - 1]), b, Height(breaks[i]));
        }
    }

    internal WorldModel LowerPiece(WorldModel source, WorldModel stone)
    {
        if (WorldModelRoofSupport.FaceMap.Find(stone, -1) is not { } inside
            || WorldModelRoofSupport.FaceMap.Find(stone, 1) is not { } outside) return source;
        var coping = stoneCoping ? WorldModelRoofSupport.FaceMap.Find(stone, 1, alongY, cap: true) : null;
        var vertices = new List<WorldModel.Vertex>();
        foreach (var (u0, z0, u1, z1) in LowerSegments())
        {
            if (Math.Max(z0, z1) > courseHeight + .001f) continue;
            Side(u0, z0, u1, z1, inner, -1, inside, onColumns);
            Side(u0, z0, u1, z1, 22, 1, outside, onColumns);
            Reveal(vertices, outside, u0, z0, u1, z1, 0);
            if (capTop) Horizontal(u0, u1, courseHeight, Vector3.UnitZ);
        }
        if (offset == last)
        {
            float pillar = start + span - offset;
            Side(pillar, 0, Tile, 0, inner, -1, inside);
            Side(pillar, 0, Tile, 0, 22, 1, outside);
            End(pillar, 0, spring, -1);
            End(Tile, 0, courseHeight, 1);
            if (capTop) { Horizontal(pillar, Tile, courseHeight, Vector3.UnitZ); Horizontal(pillar, Tile, 0, -Vector3.UnitZ); }
        }
        else if (offset == 0)
        {
            End(0, start > 0 ? 0 : spring, courseHeight, -1);
            if (start > 0)
            {
                Side(0, 0, start, 0, inner, -1, inside);
                Side(0, 0, start, 0, 22, 1, outside);
                End(start, 0, spring, 1);
                Horizontal(0, start, courseHeight, Vector3.UnitZ);
                Horizontal(0, start, 0, -Vector3.UnitZ);
            }
        }
        return Mesh(vertices, stone.Page);

        void Side(float a, float az, float b, float bz, float across, int sign, WorldModelRoofSupport.FaceMap map,
            bool carvedBand = false)
        {
            var normal = (alongY ? Vector3.UnitX : Vector3.UnitY) * sign;
            float tileStart = TileStart(a, b);
            WorldModel.Vertex V(float u, float z) => map.Vertex(Point(u, across, z), normal, u - tileStart, Math.Min(z, CourseBase));
            if (carvedBand)
            {
                // Follow the intrados with a strip of the same sandstone.
                // Use opening coordinates so the grain meets at the crown.
                float upperA = az + BandWidth(a), upperB = bz + BandWidth(b);
                WorldModel.Vertex Band(float u, float z, float sampleZ) =>
                    map.Vertex(Point(u, across, z), normal, 4 + (u + offset) * .44f, sampleZ);
                Quad(vertices, Band(a, az, 6), Band(b, bz, 6), Band(b, upperB, 9), Band(a, upperA, 9),
                    normal, map.Winding);
                az = upperA;
                bz = upperB;
            }
            Quad(vertices, V(a, az), V(b, bz), V(b, courseHeight), V(a, courseHeight), normal, map.Winding);
        }

        float BandWidth(float u)
        {
            float x = 2 * (u + offset) / span - 1;
            return 1 + 1.75f * MathF.Sqrt(Math.Max(0, 1 - x * x));
        }

        void End(float u, float bottom, float top, int sign)
        {
            var normal = (alongY ? Vector3.UnitY : Vector3.UnitX) * sign;
            WorldModel.Vertex V(float across, float z) => outside.Vertex(Point(u, across, z), normal, across - inner, Math.Min(z, CourseBase));
            Quad(vertices, V(inner, bottom), V(22, bottom), V(22, top), V(inner, top), normal, outside.Winding);
        }

        void Horizontal(float a, float b, float z, Vector3 n)
        {
            float tileStart = TileStart(a, b);
            // The coping chart uses absolute wall depth, the side chart uses height.
            var top = n.Z > 0 ? coping : null;
            var map = top ?? outside;
            WorldModel.Vertex V(float u, float depth) => map.Vertex(Point(u, depth, z), n,
                u - tileStart, top.HasValue ? depth : depth - inner);
            Quad(vertices, V(a, inner), V(b, inner), V(b, 22), V(a, 22), n, map.Winding);
        }
    }

    internal void Reveal(List<WorldModel.Vertex> vertices, WorldModelRoofSupport.FaceMap map,
        float u0, float z0, float u1, float z1, float baseZ, float sampleZ = 9)
    {
        var run = alongY ? Vector3.UnitY : Vector3.UnitX;
        var normal = Vector3.Normalize(run * (z1 - z0) - Vector3.UnitZ * (u1 - u0));
        // The soffit continues the plain stone below the gable. A narrow
        // interior row avoids dragging the wall chart's painted trim around it.
        float tileStart = TileStart(u0, u1);
        WorldModel.Vertex V(float u, float across, float z) => map.Vertex(Point(u, across, z - baseZ), normal,
            u - tileStart, Math.Max(.1f, sampleZ - (across - inner) / 4));
        Quad(vertices, V(u0, inner, z0), V(u1, inner, z1), V(u1, 22, z1), V(u0, 22, z0), normal, map.Winding);
    }

    private Vector3 Point(float u, float across, float z) => alongY ? new(across, u, z) : new(u, across, z);
    private static float TileStart(float a, float b) => MathF.Floor((a + b) / (2 * Tile)) * Tile;

    internal static WorldModel Mesh(List<WorldModel.Vertex> vertices, ushort page)
    {
        var indices = new ushort[vertices.Count];
        for (int i = 0; i < indices.Length; i++) indices[i] = (ushort)i;
        return new WorldModel(vertices.ToArray(), indices, page, exactTile: true);
    }

    private static void Quad(List<WorldModel.Vertex> vertices, WorldModel.Vertex a, WorldModel.Vertex b,
        WorldModel.Vertex c, WorldModel.Vertex d, Vector3 normal, float winding)
    {
        Triangle(a, b, c);
        Triangle(a, c, d);
        void Triangle(WorldModel.Vertex p, WorldModel.Vertex q, WorldModel.Vertex r)
        {
            var cross = Vector3.Cross(q.Position - p.Position, r.Position - p.Position);
            if (cross.LengthSquared() < 1e-8f) return;
            if (Vector3.Dot(cross, normal) * winding < 0) (q, r) = (r, q);
            vertices.Add(p); vertices.Add(q); vertices.Add(r);
        }
    }
}
