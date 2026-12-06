// SPDX-License-Identifier: BSD-2-Clause

using System.Collections.Generic;
using Godot;
using GUO.Compat;
using GUO.Game.GameObjects;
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
        private System.Action<UltimaBatcher2D, Land, sbyte> _drawTerrainOverlayOver;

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
                    layer.OrderedTexture?.Dispose();
                    layer.OrderedTexture = null;
                    layer.Pieces = null;
                }
            }

            _renderLists.DrawDecals = null;
            _renderLists.DrawDecalsOver = null;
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
            _renderLists.DrawDecalsOver = any ? _drawTerrainOverlayOver ??= DrawTerrainOverlayOver : null;
        }

        /// <summary>
        /// The decal pass (RenderLists.DrawDecals): every visible overlay,
        /// flat at its rect's highest corner, over the land just drawn and
        /// under every static, item and mobile still to come. An overlay
        /// above maxGroundZ (under a roof, on a floor the scene is hiding)
        /// is skipped, as the sorted pass skips objects above it.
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

                // Lighting speed mode's ordered world takes the decal tile by
                // tile; the canvas (and a frame already rejected) takes the quad.
                if (batcher.OrderedWorldDeferring && RecordOverlay(batcher, layer))
                {
                    continue;
                }

                batcher.DrawLayerMesh(layer.Mesh, layer.Texture);
            }
        }

        private static readonly Vector3 DecalNormal = new(0, 0, 1);

        /// <summary>
        /// One tile's piece of the overlay's flat quad: the tile's share of the
        /// same corners and UVs RefreshMesh builds (shared corners, so pieces
        /// meet without seams), in RefreshMesh's tile space (X from x0 + 0.5,
        /// Y from y0 - 0.5), minus <paramref name="off"/>. On screen, Position2
        /// is the left corner, Position1 the right, Position0 the top and
        /// Position3 the bottom.
        /// </summary>
        private static MeshQuad OverlayPiece(TerrainLayer layer, int tx, int ty, Vector2 off)
        {
            int x0 = System.Math.Min(layer.X0, layer.X1), x1 = System.Math.Max(layer.X0, layer.X1);
            int y0 = System.Math.Min(layer.Y0, layer.Y1), y1 = System.Math.Max(layer.Y0, layer.Y1);
            float tilesX = x1 - x0 + 1, tilesY = y1 - y0 + 1;
            float u0 = (tx - x0) / tilesX, u1 = (tx - x0 + 1) / tilesX;
            float v0 = (ty - y0) / tilesY, v1 = (ty - y0 + 1) / tilesY;
            int z = layer.CenterZ;
            var hue = new Vector3(0, ShaderHueTranslator.SHADER_NONE, System.Math.Clamp(layer.Opacity, 0f, 1f));
            return new MeshQuad
            {
                Position0 = TerrainLayers.TilePxF(tx + 0.5f, ty - 0.5f, z) - off,
                Position1 = TerrainLayers.TilePxF(tx + 1.5f, ty - 0.5f, z) - off,
                Position2 = TerrainLayers.TilePxF(tx + 0.5f, ty + 0.5f, z) - off,
                Position3 = TerrainLayers.TilePxF(tx + 1.5f, ty + 0.5f, z) - off,
                TextureCoordinate0 = new Vector2(u0, v0), TextureCoordinate1 = new Vector2(u1, v0),
                TextureCoordinate2 = new Vector2(u0, v1), TextureCoordinate3 = new Vector2(u1, v1),
                Hue0 = hue, Hue1 = hue, Hue2 = hue, Hue3 = hue,
                Normal0 = DecalNormal, Normal1 = DecalNormal, Normal2 = DecalNormal, Normal3 = DecalNormal,
            };
        }

        /// <summary>
        /// The overlay into the ordered Depth World (G-3): one piece per tile
        /// (OverlayPiece) at that tile's land depth
        /// (UltimaBatcher2D.RecordOrderedDecal). A single quad cannot: one
        /// depth for the whole rect would hide the statics on its north half
        /// or lose to the land on its south half. Pieces off the view are
        /// skipped. False only when nothing was recorded (the caller then draws
        /// the quad on the canvas); a rejection part-way leaves the recorded
        /// pieces to the canvas replay.
        /// </summary>
        private bool RecordOverlay(UltimaBatcher2D batcher, TerrainLayer layer)
        {
            int x0 = System.Math.Min(layer.X0, layer.X1), x1 = System.Math.Max(layer.X0, layer.X1);
            int y0 = System.Math.Min(layer.Y0, layer.Y1), y1 = System.Math.Max(layer.Y0, layer.Y1);
            return RecordOverlay(batcher, layer, x0, y0, x1, y1);
        }

        private bool RecordOverlay(UltimaBatcher2D batcher, TerrainLayer layer, int x0, int y0, int x1, int y1)
        {
            Texture2D texture = TerrainLayers.OrderedTexture(layer);
            if (texture == null)
            {
                return false;
            }

            var off = new Vector2(_offset.X, _offset.Y);
            bool surfaces = Renderer.SpeedMode.SpeedModeDebug.Active;
            int recorded = 0;
            for (int ty = y0; ty <= y1; ty++)
            {
                for (int tx = x0; tx <= x1; tx++)
                {
                    MeshQuad quad = OverlayPiece(layer, tx, ty, off);
                    if (quad.Position1.X < _minPixel.X - 44 || quad.Position2.X > _maxPixel.X + 44
                        || quad.Position3.Y < _minPixel.Y - 44 || quad.Position0.Y > _maxPixel.Y + 44)
                    {
                        continue;
                    }

                    Land land = FirstLand(tx, ty);
                    float depth = land != null
                        ? land.CalculateDepthZ() + 0.5f // ChunkMesh's land depth, bias included
                        : tx + ty + (127 + TileZ(tx, ty) - 2) * 0.01f + 0.5f; // a flat land's
                    var surface = surfaces && land != null ? Renderer.SpeedMode.SurfaceRow.For(land) : default;
                    if (!batcher.RecordOrderedDecal(texture, quad, depth, surface))
                    {
                        return recorded > 0;
                    }

                    recorded++;
                }
            }

            return true;
        }

        /// <summary>
        /// RenderLists.DrawDecalsOver: the canvas sort draws a land again over
        /// what sits under it (CoverFromBelow, around mobiles and on slopes),
        /// after the decal pass, which erased the overlay on that tile. This
        /// puts the tile's piece of every overlay back over it. In an ordered
        /// world without a depth buffer the piece is recorded instead; with one,
        /// the land-depth decal already wins and no cover land is queued.
        /// </summary>
        private void DrawTerrainOverlayOver(UltimaBatcher2D batcher, Land land, sbyte maxGroundZ)
        {
            if (_terrainLayers == null)
            {
                return;
            }

            int tx = land.X, ty = land.Y;
            foreach (TerrainLayer layer in _terrainLayers)
            {
                if (layer.Kind != LayerKind.Overlay || layer.Texture == null || layer.Mesh == null
                    || layer.LoggedVisible != true || layer.CenterZ > maxGroundZ || layer.Facet != _world.MapIndex
                    || tx < System.Math.Min(layer.X0, layer.X1) || tx > System.Math.Max(layer.X0, layer.X1)
                    || ty < System.Math.Min(layer.Y0, layer.Y1) || ty > System.Math.Max(layer.Y0, layer.Y1))
                {
                    continue;
                }

                if (batcher.OrderedWorldDeferring && RecordOverlay(batcher, layer, tx, ty, tx, ty))
                {
                    continue;
                }

                batcher.DrawLayerMesh(PieceMesh(layer, tx, ty), layer.Texture, new Vector2(-_offset.X, -_offset.Y));
            }
        }

        /// <summary>
        /// One tile's piece as a mesh in world pixels (RefreshMesh's layout:
        /// triangles a b c, b d c; opacity in the vertex colour), cached on the
        /// layer until its height changes, and drawn moved by the camera offset.
        /// </summary>
        private static ArrayMesh PieceMesh(TerrainLayer layer, int tx, int ty)
        {
            if (layer.Pieces == null || layer.PiecesZ != layer.CenterZ)
            {
                layer.Pieces = new Dictionary<int, ArrayMesh>();
                layer.PiecesZ = layer.CenterZ;
            }

            int x0 = System.Math.Min(layer.X0, layer.X1), x1 = System.Math.Max(layer.X0, layer.X1);
            int y0 = System.Math.Min(layer.Y0, layer.Y1);
            int key = (ty - y0) * (x1 - x0 + 1) + (tx - x0);
            if (layer.Pieces.TryGetValue(key, out ArrayMesh mesh))
            {
                return mesh;
            }

            MeshQuad q = OverlayPiece(layer, tx, ty, Vector2.Zero);
            var color = new Godot.Color(1f, 1f, 1f, System.Math.Clamp(layer.Opacity, 0f, 1f));
            using var arrays = new Godot.Collections.Array();
            arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex] = new[]
            {
                new Vector3(q.Position0.X, q.Position0.Y, 0f), new Vector3(q.Position1.X, q.Position1.Y, 0f),
                new Vector3(q.Position2.X, q.Position2.Y, 0f), new Vector3(q.Position1.X, q.Position1.Y, 0f),
                new Vector3(q.Position3.X, q.Position3.Y, 0f), new Vector3(q.Position2.X, q.Position2.Y, 0f),
            };
            arrays[(int)Mesh.ArrayType.Color] = new[] { color, color, color, color, color, color };
            arrays[(int)Mesh.ArrayType.TexUV] = new[]
            {
                q.TextureCoordinate0, q.TextureCoordinate1, q.TextureCoordinate2,
                q.TextureCoordinate1, q.TextureCoordinate3, q.TextureCoordinate2,
            };
            mesh = new ArrayMesh();
            mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
            layer.Pieces.Add(key, mesh);
            return mesh;
        }

        private Land FirstLand(int x, int y)
        {
            for (GameObject obj = _world.Map.GetTile(x, y, false); obj != null; obj = obj.TNext)
            {
                if (obj is Land land)
                {
                    return land;
                }
            }

            return null;
        }

        /// <summary>
        /// Whether this frame's terrain layers need the canvas world, which turns
        /// the ordered Depth World and lighting speed mode off (G-3). Overlays
        /// record inside the ordered world (RecordOverlay); an underlay draws
        /// before it, under its opaque backdrop, so only an underlay in view on
        /// this facet does. Layers off-screen or on another facet cost nothing.
        /// </summary>
        private bool TerrainLayersNeedCanvas()
        {
            EnsureTerrainLayers();
            if (_terrainLayers == null || _world?.Map == null)
            {
                return false;
            }

            foreach (TerrainLayer layer in _terrainLayers)
            {
                if (layer.Kind == LayerKind.Underlay && layer.Texture != null && LayerVisible(layer))
                {
                    return true;
                }
            }

            return false;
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
