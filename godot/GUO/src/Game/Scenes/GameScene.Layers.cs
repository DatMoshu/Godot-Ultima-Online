// SPDX-License-Identifier: BSD-2-Clause

using System.Collections.Generic;
using Godot;
using GUO.Compat;
using GUO.Renderer;

namespace GUO.Game.Scenes
{
    /// <summary>
    /// Generated terrain layers (ComfyUI underlays/overlays) as world
    /// content. Overlays are decals: drawn in their own pass once all the
    /// land is down and before the first static (RenderLists.DrawDecals), so
    /// everything standing on the rect draws over them. Underlays draw once
    /// before everything, below even the land. Nothing without GUO_LAYER_DIR
    /// (or the default layers folder).
    /// </summary>
    internal partial class GameScene
    {
        private List<TerrainLayer> _terrainLayers;
        private bool _terrainLoaded;
        private System.Action<UltimaBatcher2D, sbyte> _drawTerrainOverlays;

        /// <summary>
        /// Set each world draw: a loaded overlay or underlay with a texture is
        /// inside the view this frame. Read by the Depth World admission and
        /// the ordered-world begin, so both see the same answer.
        /// </summary>
        private bool _terrainLayersInView;

        /// <summary>
        /// Whether any underlay that would draw this frame touches the view.
        /// Off-screen or other-facet layers do not count. A visible underlay still
        /// blocks the Depth World (DrawLayerMesh rejects it), as before. Overlays
        /// are decals (ADR-0048) and never block it.
        /// </summary>
        private bool TerrainLayersInView()
        {
            EnsureTerrainLayers();
            if (_terrainLayers == null || _world == null)
            {
                return false;
            }

            foreach (TerrainLayer layer in _terrainLayers)
            {
                if (layer.Texture == null || layer.Kind != LayerKind.Underlay)
                {
                    continue;
                }

                if (LayerVisible(layer))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Drops the boot-loaded manifest and textures so the next frame
        /// re-reads layers.json (-relayers).
        /// </summary>
        internal void ReloadTerrainLayers()
        {
            if (_terrainLayers != null)
            {
                foreach (TerrainLayer layer in _terrainLayers)
                {
                    layer.Texture?.Dispose();
                    layer.Texture = null;
                }
            }

            _renderLists.DrawDecals = null;
            _terrainLayers = null;
            _terrainLoaded = false;
        }

        private void EnsureTerrainLayers()
        {
            if (_terrainLoaded)
            {
                return;
            }

            _terrainLoaded = true;
            _terrainLayers = TerrainLayers.Load(out _);
            if (_terrainLayers.Count == 0)
            {
                return;
            }

            string dir = TerrainLayers.LayerDir();
            foreach (TerrainLayer layer in _terrainLayers)
            {
                layer.Texture ??= TerrainLayers.LoadTexture(dir, layer);
                GD.Print($"[GUO] terrain layer {layer.Id}: {layer.Kind} texture "
                    + (layer.Texture == null ? "MISSING" : "ok"));
            }

            GD.Print($"[GUO] terrain layers: {_terrainLayers.Count} layer(s) from {dir}");
        }

        private int TileZ(int x, int y)
        {
            try
            {
                return _world.Map.GetTileZ(x, y);
            }
            catch (System.Exception)
            {
                return 0;
            }
        }

        /// <summary>
        /// Whether the layer's rect touches the view. Logs only when the
        /// answer changes, with the camera offset of that frame: the first
        /// frame (offset still at its default, before the camera reaches the
        /// player) reads as culled, and the next line shows the real camera
        /// bringing it into view.
        /// </summary>
        private bool LayerVisible(TerrainLayer layer)
        {
            bool hit;
            string why;
            float ox = _offset.X, oy = _offset.Y;
            if (layer.Facet != _world.MapIndex)
            {
                hit = false;
                why = $"facet {layer.Facet} vs map {_world.MapIndex}";
            }
            else
            {
                int x0 = System.Math.Min(layer.X0, layer.X1), x1 = System.Math.Max(layer.X0, layer.X1);
                int y0 = System.Math.Min(layer.Y0, layer.Y1), y1 = System.Math.Max(layer.Y0, layer.Y1);
                // TilePx is world-absolute; the pixel bounds (like everything
                // the queue culls against) are camera-relative: same subtraction
                // UpdateRealScreenPosition applies per object.
                Vector2 a = TerrainLayers.TilePx(x0, y0, 0) - new Vector2(ox, oy);
                Vector2 b = TerrainLayers.TilePx(x1, y0, 0) - new Vector2(ox, oy);
                Vector2 c = TerrainLayers.TilePx(x0, y1, 0) - new Vector2(ox, oy);
                Vector2 d = TerrainLayers.TilePx(x1, y1, 0) - new Vector2(ox, oy);
                float lx = System.Math.Min(System.Math.Min(a.X, b.X), System.Math.Min(c.X, d.X)) - 256f;
                float rx = System.Math.Max(System.Math.Max(a.X, b.X), System.Math.Max(c.X, d.X)) + 256f;
                float ty = System.Math.Min(System.Math.Min(a.Y, b.Y), System.Math.Min(c.Y, d.Y)) - 256f;
                float by = System.Math.Max(System.Math.Max(a.Y, b.Y), System.Math.Max(c.Y, d.Y)) + 256f;
                hit = rx >= _minPixel.X && lx <= _maxPixel.X && by >= _minPixel.Y && ty <= _maxPixel.Y;
                why = $"box {lx:0},{ty:0}-{rx:0},{by:0} vs pixels {_minPixel.X},{_minPixel.Y}-{_maxPixel.X},{_maxPixel.Y}";
            }

            if (layer.LoggedVisible != hit)
            {
                layer.LoggedVisible = hit;
                GD.Print($"[GUO] layer {layer.Id}: {(hit ? "in view" : "culled")} ({why}, camera offset {ox:0},{oy:0})");
            }

            return hit;
        }

        /// <summary>
        /// Arms the decal pass when there is an overlay to draw. The overlay
        /// is one quad per layer (one image, one mesh, no per-tile cutting,
        /// so stitching cannot tear), drawn by DrawTerrainOverlays between
        /// the land and the statics rather than sorted among them.
        /// </summary>
        private void QueueTerrainLayers()
        {
            EnsureTerrainLayers();
            bool any = false;
            if (_terrainLayers != null && _world?.Player != null)
            {
                foreach (TerrainLayer layer in _terrainLayers)
                {
                    if (layer.Kind == LayerKind.Overlay && layer.Texture != null)
                    {
                        any = true;
                        break;
                    }
                }
            }

            _renderLists.DrawDecals = any ? _drawTerrainOverlays ??= DrawTerrainOverlays : null;
        }

        /// <summary>
        /// The decal pass (RenderLists.DrawDecals): every visible overlay,
        /// flat at its rect's highest corner, over the land just drawn and
        /// under every static, item and mobile still to come. Under the Depth
        /// World each corner carries its own depth, so taller land in front
        /// hides the overlay (ADR-0048). An overlay above maxGroundZ (under a
        /// roof, on a floor the scene is hiding) is skipped, as the sorted
        /// pass skips objects above it.
        /// </summary>
        private void DrawTerrainOverlays(UltimaBatcher2D batcher, sbyte maxGroundZ)
        {
            if (_terrainLayers == null)
            {
                return;
            }

            foreach (TerrainLayer layer in _terrainLayers)
            {
                if (layer.Kind != LayerKind.Overlay || layer.Texture == null || !LayerVisible(layer))
                {
                    continue;
                }

                TerrainLayers.RefreshMesh(layer, TileZ, _offset.X, _offset.Y);
                if (layer.CenterZ > maxGroundZ || layer.Mesh == null || layer.Mesh.GetSurfaceCount() == 0)
                {
                    continue;
                }

                batcher.DrawDecalMesh(layer.Mesh, layer.Texture, layer.CornerA, layer.CornerB, layer.CornerC,
                    layer.CornerD, layer.CornerDepth, System.Math.Clamp(layer.Opacity, 0f, 1f));
            }
        }

        private bool _underlaysDebugDone;

        /// <summary>Underlays draw before everything, below even the land.</summary>
        private void DrawUnderlays(UltimaBatcher2D batcher)
        {
            EnsureTerrainLayers();
            if (_terrainLayers == null)
            {
                return;
            }

            bool debug = !_underlaysDebugDone;
            _underlaysDebugDone = true;
            if (debug)
            {
                GD.Print($"[GUO] DrawUnderlays: {_terrainLayers.Count} layer(s)");
            }

            foreach (TerrainLayer layer in _terrainLayers)
            {
                try
                {
                    if (debug)
                    {
                        GD.Print($"[GUO] underlay check {layer.Id}: kind={layer.Kind} tex={(layer.Texture == null ? "null" : "ok")}");
                    }

                    if (layer.Kind != LayerKind.Underlay || layer.Texture == null)
                    {
                        continue;
                    }

                    bool visible = LayerVisible(layer);
                    if (debug)
                    {
                        GD.Print($"[GUO] underlay {layer.Id}: visible={visible}");
                    }

                    if (!visible)
                    {
                        continue;
                    }

                    TerrainLayers.RefreshMesh(layer, TileZ, _offset.X, _offset.Y);
                    if (layer.Mesh != null)
                    {
                        if (debug)
                        {
                            var arrays = layer.Mesh.SurfaceGetArrays(0);
                            var verts = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                            GD.Print($"[GUO] underlay {layer.Id}: drawing {verts.Length} verts "
                                + $"({verts[0].X:0},{verts[0].Y:0})-({verts[4].X:0},{verts[4].Y:0})");
                        }

                        batcher.DrawLayerMesh(layer.Mesh, layer.Texture);
                    }
                    else if (debug)
                    {
                        GD.Print($"[GUO] underlay {layer.Id}: mesh null after refresh");
                    }
                }
                catch (System.Exception ex)
                {
                    GD.Print($"[GUO] underlay {layer.Id}: EX {ex.GetType().Name}: {ex.Message}");
                }
            }
        }
    }
}
