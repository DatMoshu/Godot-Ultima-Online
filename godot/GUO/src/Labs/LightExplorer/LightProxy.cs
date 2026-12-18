// SPDX-License-Identifier: BSD-2-Clause
#if GUO_LABS
// GUO Labs (L4): a simple proxy shape for one floor of the visible world: wall lines on
// the tile lattice, openings in them (windows, doors), whole-tile solids, shelter, rooms.
// It is a shared shape source for lighting experiments, queried by segment. It is not
// collision, not gameplay authority and not a visible mesh. Engine-free.
//
// Coordinates: X/Y in tiles (continuous; a tile spans [x, x+1)), Z in native UO units.
// A wall line "along X" lies on y = Y between x = X and X+1 and separates tile (X, Y-1)
// from tile (X, Y). A line "along Y" lies on x = X and separates (X-1, Y) from (X, Y).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace GUO.Labs.LightExplorer;

internal enum ProxyEdge : byte { None, Wall, Window, DoorClosed, DoorOpen, DoorUnknown }
internal enum ProxyVisibility : byte { Clear, ThroughAperture, Blocked, Unknown }

/// <summary>A run of same-kind opening edges on one wall line.</summary>
internal sealed record ProxyAperture(int Id, ProxyEdge Kind, bool AlongX, int X, int Y, int Length,
    float ZBase, float ZTop, ushort Graphic)
{
    public int RoomA { get; internal set; } = -1;
    public int RoomB { get; internal set; } = -1;
    public float CentreX => AlongX ? X + Length * 0.5f : X;
    public float CentreY => AlongX ? Y : Y + Length * 0.5f;
}

internal readonly record struct ProxyFixture(int X, int Y, int Z, ushort Graphic, string Name);

internal sealed class ProxyRoom
{
    public int Id;
    public readonly List<(int X, int Y)> Tiles = new();
    public int MinX = int.MaxValue, MinY = int.MaxValue, MaxX = int.MinValue, MaxY = int.MinValue;
    public readonly List<int> Apertures = new();
    public readonly List<ProxyFixture> Fixtures = new();
    /// <summary>Tile sides that meet open sky with no wall line: a porch or an awning has them.</summary>
    public int OpenSides;
    /// <summary>The flood reached the proxy's bounds, so the room may continue outside it.</summary>
    public bool Clipped;
    public int Area => Tiles.Count;
    public int Width => MaxX - MinX + 1;
    public int Height => MaxY - MinY + 1;
}

internal sealed class LightProxy
{
    internal const string Schema = "guo/light-proxy@0";
    internal const float NoWall = -32768f;
    /// <summary>A window's opening inside its wall piece, UO Z above the piece's base.</summary>
    internal const float WindowSill = 6f, WindowHead = 18f;
    internal const float DoorHead = 20f;

    public readonly int X0, Y0, Width, Height;
    public readonly float FloorZ;
    private readonly float[] _hBase, _hTop, _vBase, _vTop, _hApBase, _hApTop, _vApBase, _vApTop, _solid, _surface;
    private readonly ProxyEdge[] _hKind, _vKind;
    private readonly ushort[] _hGraphic, _vGraphic;
    private readonly bool[] _roofed;
    private int[] _room = Array.Empty<int>();
    private readonly List<ProxyFixture> _fixtures = new();
    public readonly List<ProxyRoom> Rooms = new();
    public readonly List<ProxyAperture> Apertures = new();
    public bool Sealed { get; private set; }
    public int WallEdges { get; private set; }
    public int UnknownDoors { get; private set; }

    internal LightProxy(int x0, int y0, int width, int height, float floorZ)
    {
        if (width is < 1 or > 512 || height is < 1 or > 512) throw new ArgumentOutOfRangeException(nameof(width));
        X0 = x0; Y0 = y0; Width = width; Height = height; FloorZ = floorZ;
        int h = width * (height + 1), v = (width + 1) * height, t = width * height;
        _hBase = new float[h]; _hTop = new float[h]; _hApBase = new float[h]; _hApTop = new float[h];
        _vBase = new float[v]; _vTop = new float[v]; _vApBase = new float[v]; _vApTop = new float[v];
        _hKind = new ProxyEdge[h]; _vKind = new ProxyEdge[v]; _hGraphic = new ushort[h]; _vGraphic = new ushort[v];
        _solid = new float[t]; _surface = new float[t]; _roofed = new bool[t];
        Array.Fill(_solid, NoWall); Array.Fill(_surface, NoWall);
    }

    public bool Contains(int x, int y) => x >= X0 && y >= Y0 && x < X0 + Width && y < Y0 + Height;
    private int Tile(int x, int y) => (y - Y0) * Width + x - X0;
    private int H(int x, int line) => x < X0 || x >= X0 + Width || line < Y0 || line > Y0 + Height ? -1 : (line - Y0) * Width + x - X0;
    private int V(int line, int y) => y < Y0 || y >= Y0 + Height || line < X0 || line > X0 + Width ? -1 : (y - Y0) * (Width + 1) + line - X0;

    public void SetRoofed(int x, int y) { if (Contains(x, y)) _roofed[Tile(x, y)] = true; }
    public bool IsRoofed(int x, int y) => Contains(x, y) && _roofed[Tile(x, y)];
    public void AddSolid(int x, int y, float top) { if (Contains(x, y)) _solid[Tile(x, y)] = Math.Max(_solid[Tile(x, y)], top); }
    public void AddSurface(int x, int y, float top) { if (Contains(x, y)) _surface[Tile(x, y)] = Math.Max(_surface[Tile(x, y)], top); }
    public float SurfaceTop(int x, int y) => Contains(x, y) ? _surface[Tile(x, y)] : NoWall;
    public bool IsSolid(int x, int y) => Contains(x, y) && _solid[Tile(x, y)] > NoWall;
    public void AddFixture(ProxyFixture fixture) { if (Contains(fixture.X, fixture.Y) && _fixtures.Count < 4096) _fixtures.Add(fixture); }
    public int RoomAt(int x, int y) => Sealed && Contains(x, y) ? _room[Tile(x, y)] : -1;

    /// <summary>
    /// Adds a wall piece's line. <paramref name="offset"/> is the line's place on the tile (0..1):
    /// below one half it is the tile's near side, otherwise its far side. An opening keeps its
    /// own Z range inside the wall's; the strongest kind on a line wins (window over wall,
    /// door over both).
    /// </summary>
    public void AddEdge(int x, int y, bool alongX, float offset, float zBase, float zTop, ProxyEdge kind, ushort graphic)
    {
        if (kind == ProxyEdge.None || !(zTop > zBase)) return;
        int far = offset >= 0.5f ? 1 : 0;
        int i = alongX ? H(x, y + far) : V(x + far, y);
        if (i < 0) return;
        var kinds = alongX ? _hKind : _vKind;
        float[] bases = alongX ? _hBase : _vBase, tops = alongX ? _hTop : _vTop;
        float[] apBase = alongX ? _hApBase : _vApBase, apTop = alongX ? _hApTop : _vApTop;
        if (kinds[i] == ProxyEdge.None) { bases[i] = zBase; tops[i] = zTop; WallEdges++; }
        else { bases[i] = Math.Min(bases[i], zBase); tops[i] = Math.Max(tops[i], zTop); }
        if (kind != ProxyEdge.Wall && Rank(kind) >= Rank(kinds[i]))
        {
            bool door = kind != ProxyEdge.Window;
            apBase[i] = door ? zBase : zBase + WindowSill;
            apTop[i] = door ? zBase + DoorHead : Math.Min(zTop, zBase + WindowHead);
            (alongX ? _hGraphic : _vGraphic)[i] = graphic;
        }
        if (Rank(kind) > Rank(kinds[i])) kinds[i] = kind;
    }
    private static int Rank(ProxyEdge kind) => kind switch
    { ProxyEdge.None => 0, ProxyEdge.Wall => 1, ProxyEdge.Window => 2, _ => 3 };

    public ProxyEdge EdgeAlongX(int x, int line) => H(x, line) is >= 0 and var i ? _hKind[i] : ProxyEdge.None;
    public ProxyEdge EdgeAlongY(int line, int y) => V(line, y) is >= 0 and var i ? _vKind[i] : ProxyEdge.None;

    private ProxyVisibility Cross(bool alongX, int index, float z)
    {
        if (index < 0) return ProxyVisibility.Unknown;
        var kind = (alongX ? _hKind : _vKind)[index];
        if (kind == ProxyEdge.None) return ProxyVisibility.Clear;
        float bottom = (alongX ? _hBase : _vBase)[index], top = (alongX ? _hTop : _vTop)[index];
        if (z < bottom || z >= top) return ProxyVisibility.Clear;
        if (kind == ProxyEdge.Wall || kind == ProxyEdge.DoorClosed) return ProxyVisibility.Blocked;
        // An unknown door is a closed one for light: never invent an opening.
        if (kind == ProxyEdge.DoorUnknown) return ProxyVisibility.Blocked;
        float apBase = (alongX ? _hApBase : _vApBase)[index], apTop = (alongX ? _hApTop : _vApTop)[index];
        return z >= apBase && z <= apTop ? ProxyVisibility.ThroughAperture : ProxyVisibility.Blocked;
    }

    /// <summary>
    /// Is the straight segment from a to b free of this floor's walls? Leaving the proxy's
    /// bounds is <see cref="ProxyVisibility.Unknown"/>, never clear.
    /// </summary>
    public ProxyVisibility Visible(float ax, float ay, float az, float bx, float by, float bz)
    {
        int ix = (int)MathF.Floor(ax), iy = (int)MathF.Floor(ay), ex = (int)MathF.Floor(bx), ey = (int)MathF.Floor(by);
        if (!Contains(ix, iy) || !Contains(ex, ey)) return ProxyVisibility.Unknown;
        float dx = bx - ax, dy = by - ay, dz = bz - az;
        int sx = dx > 0 ? 1 : -1, sy = dy > 0 ? 1 : -1;
        float tx = dx == 0 ? float.PositiveInfinity : ((dx > 0 ? ix + 1 : ix) - ax) / dx;
        float ty = dy == 0 ? float.PositiveInfinity : ((dy > 0 ? iy + 1 : iy) - ay) / dy;
        float stepX = dx == 0 ? float.PositiveInfinity : MathF.Abs(1f / dx), stepY = dy == 0 ? float.PositiveInfinity : MathF.Abs(1f / dy);
        bool aperture = false;
        for (int guard = 0; (ix != ex || iy != ey) && guard < 2048; guard++)
        {
            ProxyVisibility crossing;
            float t;
            if (tx <= ty)
            {
                t = tx; crossing = Cross(false, V(dx > 0 ? ix + 1 : ix, iy), az + dz * t);
                ix += sx; tx += stepX;
            }
            else
            {
                t = ty; crossing = Cross(true, H(ix, dy > 0 ? iy + 1 : iy), az + dz * t);
                iy += sy; ty += stepY;
            }
            if (t > 1f) break;
            if (crossing is ProxyVisibility.Blocked or ProxyVisibility.Unknown) return crossing;
            if (crossing == ProxyVisibility.ThroughAperture) aperture = true;
            if (!Contains(ix, iy)) return ProxyVisibility.Unknown;
            if ((ix != ex || iy != ey) && _solid[Tile(ix, iy)] > az + dz * t) return ProxyVisibility.Blocked;
        }
        return aperture ? ProxyVisibility.ThroughAperture : ProxyVisibility.Clear;
    }

    /// <summary>Rooms (sheltered tiles joined where no wall line parts them) and aperture runs.</summary>
    public LightProxy Seal()
    {
        if (Sealed) return this;
        _room = new int[Width * Height]; Array.Fill(_room, -1);
        var stack = new Stack<(int X, int Y)>();
        Span<(int X, int Y, ProxyEdge Edge)> next = stackalloc (int, int, ProxyEdge)[4];
        for (int y = Y0; y < Y0 + Height; y++) for (int x = X0; x < X0 + Width; x++)
        {
            if (!_roofed[Tile(x, y)] || _room[Tile(x, y)] >= 0 || _solid[Tile(x, y)] > NoWall) continue;
            var room = new ProxyRoom { Id = Rooms.Count }; Rooms.Add(room);
            _room[Tile(x, y)] = room.Id; stack.Push((x, y));
            while (stack.Count > 0)
            {
                var (cx, cy) = stack.Pop();
                room.Tiles.Add((cx, cy));
                room.MinX = Math.Min(room.MinX, cx); room.MaxX = Math.Max(room.MaxX, cx);
                room.MinY = Math.Min(room.MinY, cy); room.MaxY = Math.Max(room.MaxY, cy);
                next[0] = (cx, cy - 1, _hKind[H(cx, cy)]); next[1] = (cx, cy + 1, _hKind[H(cx, cy + 1)]);
                next[2] = (cx - 1, cy, _vKind[V(cx, cy)]); next[3] = (cx + 1, cy, _vKind[V(cx + 1, cy)]);
                foreach (var (nx, ny, edge) in next)
                {
                    if (edge != ProxyEdge.None) continue;
                    if (!Contains(nx, ny)) { room.Clipped = true; continue; }
                    int tile = Tile(nx, ny);
                    if (_solid[tile] > NoWall) continue;
                    if (!_roofed[tile]) { room.OpenSides++; continue; }
                    if (_room[tile] >= 0) continue;
                    _room[tile] = room.Id; stack.Push((nx, ny));
                }
            }
        }
        // Aperture runs along each wall line.
        for (int line = Y0; line <= Y0 + Height; line++)
            for (int x = X0; x < X0 + Width;)
            {
                int i = H(x, line); var kind = _hKind[i];
                if (kind is ProxyEdge.None or ProxyEdge.Wall) { x++; continue; }
                int start = x; float zb = _hApBase[i], zt = _hApTop[i]; ushort graphic = _hGraphic[i];
                while (x < X0 + Width && _hKind[H(x, line)] == kind) x++;
                AddAperture(new ProxyAperture(Apertures.Count, kind, true, start, line, x - start, zb, zt, graphic),
                    RoomAtSafe(start, line - 1), RoomAtSafe(start, line));
            }
        for (int line = X0; line <= X0 + Width; line++)
            for (int y = Y0; y < Y0 + Height;)
            {
                int i = V(line, y); var kind = _vKind[i];
                if (kind is ProxyEdge.None or ProxyEdge.Wall) { y++; continue; }
                int start = y; float zb = _vApBase[i], zt = _vApTop[i]; ushort graphic = _vGraphic[i];
                while (y < Y0 + Height && _vKind[V(line, y)] == kind) y++;
                AddAperture(new ProxyAperture(Apertures.Count, kind, false, line, start, y - start, zb, zt, graphic),
                    RoomAtSafe(line - 1, start), RoomAtSafe(line, start));
            }
        foreach (var fixture in _fixtures)
        {
            int room = _room[Tile(fixture.X, fixture.Y)];
            if (room >= 0) Rooms[room].Fixtures.Add(fixture);
        }
        Sealed = true;
        return this;
    }
    private int RoomAtSafe(int x, int y) => Contains(x, y) ? _room[Tile(x, y)] : -1;
    private void AddAperture(ProxyAperture aperture, int a, int b)
    {
        aperture.RoomA = a; aperture.RoomB = b;
        if (aperture.Kind == ProxyEdge.DoorUnknown) UnknownDoors++;
        Apertures.Add(aperture);
        if (a >= 0) Rooms[a].Apertures.Add(aperture.Id);
        if (b >= 0 && b != a) Rooms[b].Apertures.Add(aperture.Id);
    }

    /// <summary>Wall-line runs for drawing and export: (alongX, x, y, length, kind).</summary>
    public IEnumerable<(bool AlongX, int X, int Y, int Length, ProxyEdge Kind, float ZBase, float ZTop)> EdgeRuns()
    {
        for (int line = Y0; line <= Y0 + Height; line++)
            for (int x = X0; x < X0 + Width;)
            {
                int i = H(x, line); var kind = _hKind[i];
                if (kind == ProxyEdge.None) { x++; continue; }
                int start = x; float zb = _hBase[i], zt = _hTop[i];
                while (x < X0 + Width && _hKind[H(x, line)] == kind) x++;
                yield return (true, start, line, x - start, kind, zb, zt);
            }
        for (int line = X0; line <= X0 + Width; line++)
            for (int y = Y0; y < Y0 + Height;)
            {
                int i = V(line, y); var kind = _vKind[i];
                if (kind == ProxyEdge.None) { y++; continue; }
                int start = y; float zb = _vBase[i], zt = _vTop[i];
                while (y < Y0 + Height && _vKind[V(line, y)] == kind) y++;
                yield return (false, line, start, y - start, kind, zb, zt);
            }
    }

    /// <summary>The versioned export a second shape source (an external mesh export) is compared with.</summary>
    public string ToJson(int facet) => JsonSerializer.Serialize(new
    {
        schema = Schema,
        units = new { xy = "tile", z = "uo-z", zPerTileScreenHeight = 11 },
        provenance = "guo-native-tiles: tiledata flags, wall-face art classifier, live items; one floor",
        facet, bounds = new { x = X0, y = Y0, width = Width, height = Height }, floorZ = FloorZ,
        limits = new[] { "one floor (floorZ - 5 .. floorZ + 18)", "window opening is a fixed sill/head inside its piece",
            "door state known only for the classic 0x0675-0x06F4 families", "no roofs, stairs or terrain" },
        walls = EdgeRuns().Select(e => new { alongX = e.AlongX, x = e.X, y = e.Y, length = e.Length, kind = e.Kind.ToString(), zBase = e.ZBase, zTop = e.ZTop }),
        apertures = Apertures.Select(a => new { id = a.Id, kind = a.Kind.ToString(), alongX = a.AlongX, x = a.X, y = a.Y, length = a.Length,
            zBase = a.ZBase, zTop = a.ZTop, graphic = a.Graphic, rooms = new[] { a.RoomA, a.RoomB } }),
        rooms = Rooms.Select(r => new { id = r.Id, x = r.MinX, y = r.MinY, width = r.Width, height = r.Height, area = r.Area,
            openSides = r.OpenSides, clipped = r.Clipped, apertures = r.Apertures,
            fixtures = r.Fixtures.Select(f => new { x = f.X, y = f.Y, z = f.Z, graphic = f.Graphic, name = f.Name }) })
    }, new JsonSerializerOptions { WriteIndented = true });
}
#endif
