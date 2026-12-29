#if TOOLS
// What the map benchmark reads from the game's scene: how many land tiles and statics the last world frame drew.
// Added here as partial members (editor builds only) so that no ported file changes; no game code calls them.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using GUO.Game.GameObjects;
using GUO.Game.Map;
using Point = GUO.Compat.Point;

namespace GUO.Game.Scenes;

internal partial class GameScene
{
    /// <summary>Land and static sprites the last world frame queued to draw. Call after the draw, before the next.</summary>
    internal void MapBenchCount(out int land, out int statics) =>
        _renderLists.MapBenchCount(_meshChunks, _maxGroundZ, out land, out statics);

    /// <summary>Whether the ground point of cell (x, y) at height z lies inside the view, as last drawn.</summary>
    private bool MapBenchInView(int x, int y, int z)
    {
        Point p = Camera.WorldToScreen(new Point((x - y) * 22 - _offset.X, (x + y) * 22 - (z << 2) - _offset.Y));
        return p.X >= 0 && p.Y >= 0 && p.X < Camera.Bounds.Width && p.Y < Camera.Bounds.Height;
    }

    private Chunk MapBenchChunk(int x, int y) => _world.Map.GetChunk2(x >> 3, y >> 3, load: false) is { IsDestroyed: false } c ? c : null;

    private static Land MapBenchLand(Chunk chunk, int x, int y)
    {
        for (GameObject o = chunk.GetHeadObject(x & 7, y & 7); o != null; o = o.TNext)
        {
            if (o is Land land) return land;
        }

        return null;
    }

    /// <summary>Shown at full strength: not waiting to be drawn and not fading in. Translucent art and foliage only need to show.</summary>
    private static bool MapBenchShown(GameObject o)
    {
        if (!o.AllowedToDraw) return true;
        if (o is Static s && (s.ItemData.IsTranslucent || s.ItemData.IsFoliage)) return o.AlphaHue != 0;
        return o.AlphaHue == 0xFF;
    }

    /// <summary>One cell's objects: null when all that stand inside the view are built and shown, else what is not.</summary>
    private string MapBenchCellPending(Chunk chunk, int x, int y)
    {
        if (!GUO.Renderer.GpuWorld.Enabled && chunk.Mesh.IsDirty) return $"cell {x},{y}: its block is not built";
        for (GameObject o = chunk.GetHeadObject(x & 7, y & 7); o != null; o = o.TNext)
        {
            if (o is (Land or Static) && !MapBenchShown(o) && MapBenchInView(x, y, o.Z))
                return $"cell {x},{y}: {o.GetType().Name} {o.Graphic} at height {o.Z} has strength {o.AlphaHue}";
        }

        return null;
    }

    private (int X, int Y) _mapBenchLast = (-1, -1);

    /// <summary>
    /// Null when every cell of the view (its ground point, at its own height, inside the view) is loaded and drawn without
    /// fading; else the first that is not. Call after a draw.
    /// </summary>
    internal string MapBenchViewPending()
    {
        // The cell that failed last is the likeliest to fail again: ask it first, so a waiting frame costs little.
        if (_mapBenchLast.X >= 0 && MapBenchPending(_mapBenchLast.X, _mapBenchLast.Y) is { } again) return again;
        for (int x = _minTile.X; x <= _maxTile.X; x++)
        {
            for (int y = _minTile.Y; y <= _maxTile.Y; y++)
            {
                if (MapBenchPending(x, y) is { } why)
                {
                    _mapBenchLast = (x, y);
                    return why;
                }
            }
        }

        _mapBenchLast = (-1, -1);
        return null;
    }

    private string MapBenchPending(int x, int y)
    {
        var size = Client.Game.UO.FileManager.Maps.MapsDefaultSize;
        if (x < 0 || y < 0 || x >= size[_world.MapIndex, 0] || y >= size[_world.MapIndex, 1]) return null;
        // No height can bring this cell into the view.
        Point low = Camera.WorldToScreen(new Point((x - y) * 22 - _offset.X, (x + y) * 22 - (-128 << 2) - _offset.Y));
        Point high = Camera.WorldToScreen(new Point((x - y) * 22 - _offset.X, (x + y) * 22 - (127 << 2) - _offset.Y));
        if (low.X < 0 || low.X >= Camera.Bounds.Width || low.Y < 0 || high.Y >= Camera.Bounds.Height) return null;
        Chunk chunk = MapBenchChunk(x, y);
        if (chunk == null)
        {
            return MapBenchInView(x, y, _world.Map.GetTileZ(x, y)) ? $"cell {x},{y}: its block is not loaded" : null;
        }

        Land land = MapBenchLand(chunk, x, y);
        return land != null && MapBenchInView(x, y, land.Z) ? MapBenchCellPending(chunk, x, y) : null;
    }

    /// <summary>What the program's own data holds for a cell; null when its block is not loaded.</summary>
    internal MapBenchCell MapBenchReadCell(int x, int y)
    {
        Chunk chunk = MapBenchChunk(x, y);
        Land land = chunk == null ? null : MapBenchLand(chunk, x, y);
        if (land == null) return null;
        var cell = new MapBenchCell { LandId = land.OriginalGraphic, LandZ = land.Z };
        for (GameObject o = chunk.GetHeadObject(x & 7, y & 7); o != null; o = o.TNext)
        {
            if (o is Static s) cell.Statics.Add((s.OriginalGraphic, s.Z, s.Hue));
        }

        cell.Statics.Sort();
        return cell;
    }

    /// <summary>
    /// Null when every one of <paramref name="want"/>'s cells that lies inside the view holds those ids, heights, hues and
    /// that number of statics, built and shown; else the first difference. <paramref name="inView"/> counts them.
    /// </summary>
    internal string MapBenchCellsPending(Dictionary<(int X, int Y), MapBenchCell> want, out int inView)
    {
        inView = 0;
        foreach (((int x, int y), MapBenchCell cell) in want)
        {
            if (!MapBenchInView(x, y, cell.LandZ)) continue;
            inView++;
            MapBenchCell has = MapBenchReadCell(x, y);
            if (has == null) return $"cell {x},{y}: its block is not loaded";
            if (!has.Same(cell)) return $"cell {x},{y}: holds {has}, not {cell}";
            if (MapBenchCellPending(MapBenchChunk(x, y), x, y) is { } why) return why;
        }

        return null;
    }
}

/// <summary>A cell's land and statics, as the correctness judge sees them.</summary>
internal sealed class MapBenchCell
{
    public ushort LandId;
    public sbyte LandZ;
    public List<(ushort Id, sbyte Z, ushort Hue)> Statics = new();

    public MapBenchCell Copy() => new() { LandId = LandId, LandZ = LandZ, Statics = new(Statics) };

    public bool Same(MapBenchCell other)
    {
        if (LandId != other.LandId || LandZ != other.LandZ || Statics.Count != other.Statics.Count) return false;
        for (int i = 0; i < Statics.Count; i++)
        {
            if (Statics[i] != other.Statics[i]) return false;
        }

        return true;
    }

    public override string ToString() => $"land {LandId} at {LandZ} with {Statics.Count} statics";
}

internal partial class RenderLists
{
    internal void MapBenchCount(List<Chunk> meshChunks, sbyte maxGroundZ, out int land, out int statics)
    {
        land = 0;
        statics = 0;

        // Chunk meshes hold most land and statics; a set flag means the walk chose to draw that sprite this frame,
        // whichever path (canvas, GPU or resident depth world) then draws it.
        foreach (Chunk chunk in meshChunks)
        {
            var mesh = chunk.Mesh;
            land += mesh.Land.Visible.AsSpan(0, mesh.Land.Count).Count(true);
            statics += mesh.Statics.Visible.AsSpan(0, mesh.Statics.Count).Count(true);
        }

        // Land the meshes leave out (animated water and the like).
        if (_tiles != null)
        {
            foreach (GameObject o in _tiles)
            {
                if (o.Z <= maxGroundZ) land++;
            }
        }

        if (_stretchedTiles != null)
        {
            foreach (GameObject o in _stretchedTiles)
            {
                if (o.Z <= maxGroundZ) land++;
            }
        }

        // Statics queued as sprites of their own rather than from a mesh (the mesh entries are counted above).
        var span = CollectionsMarshal.AsSpan(_world);
        for (int i = 0; i < span.Length; i++)
        {
            if (span[i].Mesh == null && span[i].Object is Static or Multi && span[i].Object.Z <= maxGroundZ) statics++;
        }
    }
}
#endif
