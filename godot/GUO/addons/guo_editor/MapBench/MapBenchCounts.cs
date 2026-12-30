#if TOOLS
// What the map benchmark reads from the game's scene: how many land tiles and statics the last world frame drew.
// Added here as partial members (editor builds only) so that no ported file changes; no game code calls them.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using GUO.Editor;
using GUO.Game.GameObjects;
using GUO.Game.Map;
using Point = GUO.Compat.Point;

namespace GUO.Game.Scenes;

internal partial class GameScene
{
    /// <summary>Land and static sprites the last world frame queued to draw. Call after the draw, before the next.</summary>
    internal void MapBenchCount(out int land, out int statics) =>
        _renderLists.MapBenchCount(_meshChunks, _maxGroundZ, out land, out statics);

    /// <summary>
    /// The camera target the last drawn picture shows in its middle: the map point drawn there at height 0, read back
    /// from the offset the frame was drawn with. A cell's point is the south corner of its flat ground, as in the other
    /// editor: ((x - y) * 22, (x + y) * 22 + 22) in the game's unzoomed pixels.
    /// </summary>
    internal (double X, double Y) MapBenchCamera()
    {
        double mx = _offset.X + (Camera.Bounds.Width >> 1), my = _offset.Y + (Camera.Bounds.Height >> 1) - 22;
        return ((mx + my) / 44, (my - mx) / 44);
    }

    private readonly HashSet<GameObject> _mapBenchQueued = new();
    private readonly HashSet<Chunk> _mapBenchMeshed = new();
    private int _mapBenchAt;

    /// <summary>
    /// Null when every cell of <paramref name="view"/> has its land and each of its statics the game shows submitted for
    /// drawing by the last drawn frame, at full strength; else the first that has not. The cells come from the map files
    /// alone, so a cell that is not loaded, or holds no land, is missing. Call after a draw.
    /// </summary>
    internal string MapBenchCellsShown(BenchCells.Set view)
    {
        var (cx, cy) = MapBenchCamera();
        if (Math.Abs(cx - view.X) > .001 || Math.Abs(cy - view.Y) > .001)
            return $"camera {cx},{cy} instead of {view.X},{view.Y}";
        var cells = view.Cells;
        int noDraw = 0;
        if (GUO.Renderer.GpuWorld.Enabled) return "the resident world path is on: what it submits cannot be read";
        _mapBenchMeshed.Clear();
        _mapBenchMeshed.UnionWith(_meshChunks);
        bool queuedRead = false;
        // Start at the cell that failed last, so a waiting frame costs little.
        for (int n = 0; n < cells.Length; n++)
        {
            int at = (_mapBenchAt + n) % cells.Length;
            (int x, int y) = cells[at];
            if (MapBenchNotSubmitted(x, y, view, view.StaticCounts[at], ref noDraw, ref queuedRead) is { } why)
            {
                _mapBenchAt = at;
                return why;
            }
        }

        if (noDraw != view.NoDrawLand) return $"{noDraw} void cells instead of {view.NoDrawLand}";
        return cells.Length == 0 ? "no cell is in view" : null;
    }

    /// <summary>
    /// The same walk for a caller that has cells and no view to compare with (the World view's own checks): null when each
    /// cell has its land and drawable statics submitted. It checks neither the camera nor the map's void cells and static
    /// counts, so a benchmark run passes a <see cref="BenchCells.Set"/>.
    /// </summary>
    internal string MapBenchCellsShown((int X, int Y)[] cells)
    {
        if (GUO.Renderer.GpuWorld.Enabled) return "the resident world path is on: what it submits cannot be read";
        _mapBenchMeshed.Clear();
        _mapBenchMeshed.UnionWith(_meshChunks);
        int noDraw = 0;
        bool queuedRead = false;
        foreach ((int x, int y) in cells)
        {
            if (MapBenchNotSubmitted(x, y, null, 0, ref noDraw, ref queuedRead) is { } why) return why;
        }

        return cells.Length == 0 ? "no cell is in view" : null;
    }

    private string MapBenchNotSubmitted(int x, int y, BenchCells.Set view, int remaining, ref int noDraw, ref bool queuedRead)
    {
        Chunk chunk = MapBenchChunk(x, y);
        if (chunk == null) return $"cell {x},{y}: its block is not loaded";
        var land = MapBenchLand(chunk, x, y);
        if (land == null) return $"cell {x},{y}: it holds no land";
        int id = 0;
        bool excepted = view == null ? land.OriginalGraphic <= 2 : view.Void.TryGetValue((x, y), out id);
        if (view != null && (excepted != (land.OriginalGraphic <= 2) || (excepted && id != land.OriginalGraphic)))
            return $"cell {x},{y}: unexpected land {land.OriginalGraphic}";
        if (excepted) noDraw++;
        for (GameObject o = chunk.GetHeadObject(x & 7, y & 7); o != null; o = o.TNext)
        {
            // The layer switches also set AllowedToDraw. Only native omissions can excuse a missing submission.
            if (o is not (Land or Static) || (o == land && excepted)) continue;
            if (o is Static)
            {
                remaining--;
                if (!GameObject.CanBeDrawn(_world, o.Graphic)) continue;
            }
            // The gather leaves out a static whose 44 pixel box starts above or below the view's margin: not shown.
            int top = (x + y) * 22 - (o.Z << 2) - _offset.Y - 22;
            if (o is Static && (top < _minPixel.Y || top > _maxPixel.Y)) continue;
            if (!o.AllowedToDraw) return $"cell {x},{y}: hidden {o.GetType().Name} {o.Graphic}";
            if (!MapBenchShown(o)) return $"cell {x},{y}: {o.GetType().Name} {o.Graphic} has strength {o.AlphaHue}";
            if (o.InChunkMesh && o.MeshSpriteIndex >= 0 && _mapBenchMeshed.Contains(chunk))
            {
                var layer = o is Land ? chunk.Mesh.Land : chunk.Mesh.Statics;
                if (o.MeshSpriteIndex < layer.Count && layer.Visible[o.MeshSpriteIndex]) continue;
            }

            // Not from its block's mesh: then it must be in the frame's own lists.
            if (!queuedRead)
            {
                _mapBenchQueued.Clear();
                _renderLists.MapBenchQueued(_mapBenchQueued);
                queuedRead = true;
            }

            if (!_mapBenchQueued.Contains(o)) return $"cell {x},{y}: {o.GetType().Name} {o.Graphic} at height {o.Z} was not submitted";
        }

        return view == null || remaining == 0 ? null : $"cell {x},{y}: static count differs from the map by {remaining}";
    }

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
    /// Null when every one of <paramref name="want"/>'s cells that is in <paramref name="view"/> holds those ids, heights,
    /// hues and that number of statics, and every cell of the view was submitted (with no <paramref name="view"/>: every
    /// cell the game holds there is shown); else the first difference.
    /// </summary>
    internal string MapBenchCellsPending(Dictionary<(int X, int Y), MapBenchCell> want, IReadOnlyList<(int X, int Y)> edited,
        HashSet<(int X, int Y)> inView, BenchCells.Set view)
    {
        int seen = 0;
        foreach ((int X, int Y) at in edited)
        {
            if (!inView.Contains(at)) continue;
            seen++;
            if (!want.TryGetValue(at, out MapBenchCell cell)) return $"cell {at.X},{at.Y}: it was not loaded before the edit";
            MapBenchCell has = MapBenchReadCell(at.X, at.Y);
            if (has == null) return $"cell {at.X},{at.Y}: its block is not loaded";
            if (!has.Same(cell)) return $"cell {at.X},{at.Y}: holds {has}, not {cell}";
        }

        if (seen == 0) return "no changed cell is inside the view";
        return view == null ? MapBenchViewPending() : MapBenchCellsShown(view);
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
    /// <summary>Every object the frame's lists hold, whichever pass draws it.</summary>
    internal void MapBenchQueued(HashSet<GameObject> into)
    {
        foreach (Drawable d in CollectionsMarshal.AsSpan(_world)) into.Add(d.Object);
        if (_tiles != null) into.UnionWith(_tiles);
        if (_stretchedTiles != null) into.UnionWith(_stretchedTiles);
        into.UnionWith(_transparentObjects);
    }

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
