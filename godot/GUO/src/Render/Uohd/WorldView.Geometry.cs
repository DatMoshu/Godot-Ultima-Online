// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Collections.Generic;
using Godot;
using GUO.Configuration;
using GUO.Game;
using GUO.Game.Data;
using GUO.Game.GameObjects;
using GUO.Game.Map;
using GUO.Game.Occlusion;
using GUO.Game.WorldModels;

namespace GUO.Renderer.Uohd;

internal sealed partial class WorldView
{
    private readonly record struct Entry(GameObject Owner, ushort Id, ushort Hue, Vector3 At, bool Highlight, Basis Rotation, int Steering, Extra Extra);
    private List<Entry> _scratch = new();
    // Moving ships must not invalidate the map underneath.
    private readonly Batch _dynamic = new();
    // Upright art turns with the camera, not with the frame. One mesh per atlas holds every visible chunk's
    // cards, in the order the chunks are walked, until the heading or a chunk changes.
    private readonly Batch _cards = new();
    private readonly List<Batch> _visible = new();
    private Vector3 _cardsRight, _cardsBack;
    private bool _cardsStale;
    private readonly record struct Billboard(Entry Entry, SpriteInfo Sprite, Vector2 Hue, bool Emitter, Vector2 Offset, bool Fold);
    private bool _nativeLand;
    private Rect2I _footprint;

    private sealed class Batch : IDisposable
    {
        internal int Seen;
        internal bool Models, Props, Low, RegisterRoofs, Waiting, Far;
        internal int PackRevision;
        internal WorldProjection Projection;
        internal int RoofCut, PeelRevision, CutawayRevision;
        internal ulong Structure;
        internal TileRecord Tiles;
        internal readonly List<Billboard> Cards = new();
        internal readonly List<Entry> Entries = new();
        internal readonly Dictionary<(Texture2D Texture, bool Emitter), WorldSurface> Surfaces = new();
        public void Dispose()
        {
            foreach (var surface in Surfaces.Values) surface.Dispose();
            Surfaces.Clear();
            Cards.Clear();
            Entries.Clear();
        }
    }

    private WorldSurface Surface(Dictionary<(Texture2D Texture, bool Emitter), WorldSurface> surfaces, Texture2D texture, bool emitter = false)
    {
        if (!surfaces.TryGetValue((texture, emitter), out var surface))
            surfaces.Add((texture, emitter), surface = new WorldSurface(_root, Material(texture), _models?.Mask(texture), emitter,
                ReferenceEquals(surfaces, _skins) || ReferenceEquals(surfaces, _actors)));
        return surface;
    }

    private int Gather(World world, Profile profile, int maxZ, int maxGround, bool hideRoofs)
    {
        // All three cameras orbit the same modelled buildings.
        var models = profile.UohdWorldModels && !hideRoofs && _models?.Loading == false ? _models : null;
        bool localCut = _mode == WorldProjection.Perspective && world.RoofPeeling.Enabled;
        if (!localCut) RoofCutaway.Reset();
        WorldModelRoofSupport.Begin(models, localCut ? int.MaxValue : maxZ);
        try { return GatherChunks(world, profile, maxZ, maxGround, hideRoofs, localCut); }
        finally { WorldModelRoofSupport.End(); }
    }

    private int GatherChunks(World world, Profile profile, int maxZ, int maxGround, bool hideRoofs, bool localCut)
    {
        var sizes = Client.Game.UO.FileManager.Maps.MapBlocksSize;
        int map = world.Map.Index;
        // The diamond UVs rotate with the ground. Switching to texmaps for
        // every angle except 45 degrees flashes the whole map during orbit.
        _nativeLand = _mode != WorldProjection.Perspective;
        _dynamic.Models = profile.UohdWorldModels;
        _dynamic.Props = profile.UohdProps;
        _dynamic.Low = _lowPages;
        foreach (var surface in _dynamic.Surfaces.Values) surface.Reset();
        int objects = 0;
        int radius = Math.Clamp((int)MathF.Ceiling((_mode == WorldProjection.Perspective
            ? _camera.Position.Length() * .85f : _camera.Size) * Math.Max(1, _viewport.Size.Aspect())), 22, 62);
        // At low pitch the camera sees past the normal range. Extend only
        // the edges facing the horizon, as in WorldModelDebugCamera.
        var ahead = _nativeLand ? Vector3.Zero : -_back * (48 * (1 - Mathf.SmoothStep(10, 30, Math.Abs(_pitch))));
        int dx = Mathf.RoundToInt(ahead.X), dy = Mathf.RoundToInt(ahead.Z);
        int x0 = Math.Max(0, (world.Player.X - radius + Math.Min(0, dx)) >> 3);
        int y0 = Math.Max(0, (world.Player.Y - radius + Math.Min(0, dy)) >> 3);
        int x1 = Math.Min(sizes[map, 0] - 1, (world.Player.X + radius + Math.Max(0, dx)) >> 3);
        int y1 = Math.Min(sizes[map, 1] - 1, (world.Player.Y + radius + Math.Max(0, dy)) >> 3);
        _footprint = new Rect2I(x0 * 8, y0 * 8, (x1 - x0 + 1) * 8, (y1 - y0 + 1) * 8);
        var data = Client.Game.UO.FileManager.TileData.StaticData;
        // Registration flood-fills loaded neighbours. Make the whole visible
        // region available before solving the first assembly on a chunk edge.
        bool roofs = WorldModelRoofSupport.Filling;
        // ClassicUO keeps the authored gables only in the original fixed view.
        // Rotating it or tracking a ship switches to registered 3D roofs.
        // Treat subpixel yaw jitter at the default angle as the same view.
        bool registerRoofs = roofs && (_mode != WorldProjection.Classic ||
            Math.Abs(_yaw - 45) >= .01f || world.Ships.SailingView);
        if (roofs || localCut)
            for (int x = x0; x <= x1; x++)
            for (int y = y0; y <= y1; y++)
                world.Map.GetChunk2(x, y);
        if (localCut) RoofCutaway.Set(maxZ, hideRoofs, world);
        _visible.Clear();
        _corpses.Clear();
        _things.Clear();
        _speaking.Clear();
        bool ghost = world.Player.IsDead && profile.EnableBlackWhiteEffect, far = profile.NoColorObjectsOutOfRange;
        SettleTiles(new(maxZ, maxGround, hideRoofs, ghost, profile.HideVegetation, profile.TreeToStumps, world.Season,
            GUO.Game.Managers.ThemeManager.Revision), !far && !profile.HighlightGameObjects && !world.RoofPeeling.Enabled);
        for (int cx = x0; cx <= x1; cx++)
        for (int cy = y0; cy <= y1; cy++)
        {
            var chunk = world.Map.GetChunk2(cx, cy);
            if (chunk == null) continue;
            if (!_chunks.TryGetValue(chunk, out var batch)) _chunks.Add(chunk, batch = new Batch());
            batch.Seen = _frame;
            _visible.Add(batch);
            // Walls, roofs and what hangs on them depend on pieces many tiles away, everything else on the next two tiles.
            ulong Around(bool wide)
            {
                int reach = wide && roofs ? WorldModelRoofSupport.ContextTileReach : 2;
                return world.Map.StructureArea(cx * 8 - reach, cy * 8 - reach, cx * 8 + 7 + reach, cy * 8 + 7 + reach);
            }
            ulong structure = Around(batch.Far);
            BeginTiles(chunk, batch, structure);
            for (int x = 0; x < 8; x++)
            for (int y = 0; y < 8; y++)
            for (var o = FirstOn(chunk, x, y); o != null; o = o.TNext)
            {
                if (o is not (Land or Static) || o.TextContainer is { IsEmpty: false }) Watch(x, y);
                if (o.IsDestroyed || !o.AllowedToDraw && o is not (Land or Mobile)) continue;
                if (world.RoofPeeling.ShouldPeel(o)) continue;
                if (o is Mobile mobile)
                {
                    // The original hides who stands under an upper floor. Here that floor does it, and the flag may be old.
                    mobile.AllowedToDraw = true;
                    if (localCut ? !RoofCutaway.Hides(mobile) : o.Z < maxZ) _mobiles.Add(mobile);
                    continue;
                }
                ushort id = o is Item item ? item.DisplayedGraphic : o.Graphic, color = o.Hue;
                Extra extra = Extra.None;
                if (o is Land ground)
                {
                    if (localCut ? RoofCutaway.HidesLand(ground) : o.Z > maxGround) continue;
                    if (!o.AllowedToDraw && (id = NeighbourArt(ground)) == 0) continue;
                }
                else
                {
                    if (o is not (Static or Multi or Item or GameEffect) || id >= data.Length) continue;
                    if (localCut ? RoofCutaway.Hides(o) : o.Z >= maxZ) continue;
                    ref var tile = ref data[id];
                    if (o is GameEffect effect)
                    {
                        if (_shaded && _daylight.X < 1 && tile.IsLight && o is not LightningEffect) AddFixture(o, id, tile);
                        Effect(effect, far && o.Distance > world.ClientViewRange ? (ushort)Constants.OUT_RANGE_COLOR
                            : ghost ? (ushort)Constants.DEAD_RANGE_COLOR : color);
                        objects++;
                        continue;
                    }
                    if (!Look(o, ref tile, ref color, ref extra)) continue;
                    if (tile.IsAnimated || tile.IsLight || Forge(id)) Watch(x, y);
                    if ((!localCut && hideRoofs && tile.IsRoof) || (profile.HideVegetation && tile.IsFoliage)
                        || !FoliageVisibility.IsVisible(id, tile.IsFoliage, tile.IsMultiMovable, world.Season)) continue;
                    if (_shaded && _daylight.X < 1 && !tile.IsWindow && (tile.IsLight || Forge(id)))
                        AddFixture(o, id, tile);
                    if (profile.TreeToStumps && !(o is Multi && tile.IsMultiMovable))
                    {
                        if (tile.IsFoliage) continue;
                        if (o is Static && StaticFilters.IsTree(id, out _)) id = Constants.TREE_REPLACE_GRAPHIC;
                    }
                    if (profile.FieldsType == 2 && tile.IsAnimated && o is Item { OnGround: true } && FieldTile(id, ref color))
                        id = Constants.FIELD_REPLACE_GRAPHIC;
                    else if (tile.IsAnimated && _models?.Enabled(id, profile.UohdWorldModels, profile.UohdProps) != true)
                        id = (ushort)(id + Client.Game.UO.FileManager.Arts.File.GetValidRefEntry(id + 0x4000).AnimOffset);
                    if (id >= data.Length) continue;
                }
                if (o is Item { OnGround: true, IsMulti: false, IsHidden: false } helm && id == helm.Graphic &&
                    global::Uohd.Ships.ShipClientMath.IsHelmGraphic(id) && _models?.Enabled(id, profile.UohdWorldModels, profile.UohdProps) == true)
                    GatherCrew(helm);
                if (far && o.Distance > world.ClientViewRange) color = Constants.OUT_RANGE_COLOR;
                else if (ghost) color = Constants.DEAD_RANGE_COLOR;
                if (o.TextContainer is { IsEmpty: false }) _speaking.Add(o);
                bool highlight = o is not Land && profile.HighlightGameObjects && ReferenceEquals(SelectedObject.Object, o);
                if (_deck.TryGetValue(o, out var deck))
                {
                    var center = deck.Center;
                    var rotation = deck.Rotation;
                    if (deck.Source is { } source)
                    {
                        if (source.Graphic == 0) continue; // extra proxy fragment
                        id = source.Graphic;
                        center += rotation * new Vector3(source.X, 0, source.Y);
                        rotation *= new Basis(Vector3.Up, -deck.Quarter * Mathf.Pi / 2);
                    }
                    Prop(_dynamic, new(o, id, color, center, highlight, rotation, deck.Steering, extra));
                    objects++;
                }
                else _scratch.Add(new(o, id, color, Position(o), highlight, Basis.Identity, 0, extra));
            }
            int cut = roofs ? maxZ : int.MinValue;
            // A roof in a neighbouring chunk can supply this wall's gable.
            int peelRevision = roofs ? world.RoofPeeling.Revision : 0;
            int cutawayRevision = roofs && localCut ? RoofCutaway.Revision : 0;
            bool changed = batch.Models != profile.UohdWorldModels || batch.Props != profile.UohdProps
                || batch.Low != _lowPages || batch.Projection != _mode;
            bool around = batch.Structure != structure
                || batch.Far && (batch.RoofCut != cut || batch.RegisterRoofs != registerRoofs || batch.CutawayRevision != cutawayRevision || batch.PeelRevision != peelRevision)
                || batch.Waiting && batch.PackRevision != _packRevision;
            bool dirty = EndTiles(chunk, batch, changed || around, !changed && (around || batch.Tiles?.Rules != _rulesNumber));
            if (dirty)
            {
                _cardsStale |= batch.Cards.Count != 0;
                batch.Dispose();
                batch.RoofCut = cut;
                batch.PeelRevision = peelRevision;
                batch.CutawayRevision = cutawayRevision;
                _looksFar = false;
                batch.Models = profile.UohdWorldModels;
                batch.Props = profile.UohdProps;
                batch.Low = _lowPages;
                batch.Projection = _mode;
                batch.RegisterRoofs = registerRoofs;
                batch.PackRevision = _packRevision;
                if (_models != null) _models.Waited = _models.Loading;
                batch.Entries.AddRange(_scratch);
                foreach (var entry in _scratch)
                {
                    if (entry.Owner is Land land) Terrain(batch, land, entry.Id, entry.Hue);
                    else Prop(batch, entry);
                }
                foreach (var surface in batch.Surfaces.Values) surface.Upload();
                _cardsStale |= batch.Cards.Count != 0;
                batch.Waiting = _models?.Waited == true;
                batch.Far = _looksFar;
                batch.Structure = Around(_looksFar);
            }
            objects += batch.Entries.Count;
        }
        Submit(_dynamic);
        foreach (var (helm, crew) in _crew)
            if (!_deck.ContainsKey(crew)) _crew.Remove(helm);
        _retired.Clear();
        foreach (var pair in _chunks)
            if (pair.Value.Seen != _frame) _retired.Add(pair.Key);
        foreach (var chunk in _retired)
        {
            _cardsStale |= _chunks[chunk].Cards.Count != 0;
            _chunks[chunk].Dispose();
            _chunks.Remove(chunk);
        }
        if (_cardsStale || _cardsRight != _right || _cardsBack != _back)
        {
            foreach (var surface in _cards.Surfaces.Values) surface.Reset();
            foreach (var batch in _visible)
                foreach (var card in batch.Cards) DrawCard(_cards, card);
            Submit(_cards);
            (_cardsRight, _cardsBack, _cardsStale) = (_right, _back, false);
        }
#if DEBUG
        if (Host.UohdShot.RoomCheck != null && world.RoofPeeling.CompletedBuilds > 0
            && world.RoofPeeling.PlayerRoom.Known && world.RoofPeeling.CurrentPolicyMatches
            && (world.RoofPeeling.PeeledTiles != 0 || world.RoofPeeling.PlayerRoom.VolumeId == 0))
            CheckRoom(world, maxZ, hideRoofs);
        if (_frame == 1 && Host.UohdShot.RoofCheck is { } check) CheckRoofs(check);
#endif
        return objects;
    }

    private static void Submit(Batch batch)
    {
        foreach (var (key, surface) in batch.Surfaces)
        {
            if (surface.Count != 0) surface.Upload();
            else
            {
                batch.Surfaces.Remove(key);
                surface.Dispose();
            }
        }
    }

    private static Vector2 Hue(ushort hue, bool partial = false)
    {
        var h = ShaderHueTranslator.GetHueVector(hue, partial, 1);
        return new(h.X, h.Y);
    }

    private readonly TerrainAtlas _terrain = new();

    private static ushort NeighbourArt(Land land)
    {
        ReadOnlySpan<(int, int)> around = [(-1,0), (0,-1), (1,0), (0,1), (-1,-1), (1,-1), (-1,1), (1,1)];
        foreach (var (x, y) in around)
            for (var obj = land.World.Map.GetTile(land.X + x, land.Y + y, false); obj != null; obj = obj.TNext)
                if (obj is Land { AllowedToDraw: true } other) return other.Graphic;
        return 0;
    }

    private void Terrain(Batch batch, Land land, ushort graphic, ushort color)
    {
        bool flatArt = _nativeLand && !land.IsStretched;
        var sprite = _terrain.Get(graphic, land.IsStretched, flatArt, land.X, land.Y);
        if (sprite.Texture == null) return;
        var surface = Surface(batch.Surfaces, sprite.Texture);
        var rect = sprite.UV;
        // Square texmaps run from texel centre to texel centre.
        float inset = rect.Width == 128 ? .5f : 0;
        var origin = new Vector2(rect.X + inset, rect.Y + inset);
        float size = rect.Width - 2 * inset;
        var hue = Hue(color);
        // Distinguish diamond and square terrain for sampling and slope lighting.
        hue.Y += flatArt ? 32 : 64;
        float a = land.Z * Height, b = a, c = a, d = a;
        if (land.IsStretched)
        {
            b = land.YOffsets.Right * Height / 4;
            c = land.YOffsets.Left * Height / 4;
            d = land.YOffsets.Bottom * Height / 4;
        }
        else if (land.TileData.IsWet || Client.Game.UO.FileManager.Texmaps.File.GetValidRefEntry(land.TileData.TexID).Length <= 0)
        {
            // ApplyStretch leaves water and diamond-only art flat. Share the
            // bank's actual corners so the seabed cannot open along the cliff.
            var map = land.World.Map;
            float Corner(int x, int y)
            {
                sbyte z = map.GetTileZ(x, y);
                return z == -125 ? a : z * Height;
            }
            b = Corner(land.X + 1, land.Y);
            c = Corner(land.X, land.Y + 1);
            d = Corner(land.X + 1, land.Y + 1);
        }
        // Land.CalculateNormal already averages the four adjacent faces at
        // each corner. Rotate the diamond's screen axes into world X/Z.
        static Vector3 CornerNormal(Vector3 n) => new((n.X + n.Y) * .70710678f, n.Z, (n.Y - n.X) * .70710678f);
        bool smooth = land.IsStretched && !land.TileData.IsWet;
        Vector3 na = CornerNormal(land.NormalTop), nb = CornerNormal(land.NormalRight);
        Vector3 nc = CornerNormal(land.NormalLeft), nd = CornerNormal(land.NormalBottom);
        // Same four-by-four bilinear patch as ClassicUO WorldModelTerrainSurface.
        int steps = a == b && a == c && a == d ? 1 : 4;
        int start = surface.Count;
        for (int y = 0; y <= steps; y++)
        for (int x = 0; x <= steps; x++)
        {
            float u = (float)x / steps, v = (float)y / steps;
            float z = Mathf.Lerp(Mathf.Lerp(a, b, u), Mathf.Lerp(c, d, u), v);
            var normal = smooth ? na.Lerp(nb, u).Lerp(nc.Lerp(nd, u), v).Normalized() : Vector3.Up;
            var st = flatArt ? new Vector2((1 + u - v) * .5f, (u + v) * .5f) : new Vector2(u, v);
            Vector2 uv = (origin + st * size) * TerrainAtlas.InverseSize;
            surface.Vertex(new(land.X + u, z, land.Y + v), normal, uv, hue);
            if (x < steps && y < steps) surface.Quad(start + y * (steps + 1) + x, steps + 1);
        }
        surface.Finish(land);
    }

    private readonly List<WorldModel> _gables = new();

    private bool Architecture(Batch batch, GameObject owner, bool roof, Vector3 at, Vector2 hue, bool emitter)
    {
        if (!WorldModelRenderer.TryGetLightGeometry(owner, out var model)) return false;
        WorldModel extra = null;
        if (roof)
        {
            if (_mode == WorldProjection.Perspective) model = WorldModelRoofCourses.ForPerspective(model);
        }
        else if (batch.RegisterRoofs)
        {
            model = WorldModelRoofSupport.FitToRoof(owner, model);
            extra = WorldModelRoofSupport.SupportFor(owner);
        }

        // A gable can borrow a different atlas from the wall. Resolve both
        // before drawing so a missing page leaves the original model intact.
        ImageTexture finish = null;
        if (!_models.TryPage(model.Page, batch.Low, out var page)
            || extra != null && !_models.TryPage(extra.Page, batch.Low, out finish)) return false;
#if DEBUG
        if (_frame == 1 && Host.UohdShot.RoofCheck != null)
        {
            if (roof) _visibleRoofs++;
            if (roof && batch.RegisterRoofs && RoofRegistration.Of(owner) != 0) _registeredRoofs++;
            if (roof && RoofRegistration.PitchLift(owner) != 0) _liftedRoofs++;
            if (!roof) _supportTriangles += WorldModelRoofSupport.SupportTriangles(owner);
        }
#endif
        Submit(model, page);
        if (extra != null) Submit(extra, finish);
        return true;

        void Submit(WorldModel part, ImageTexture texture)
        {
            if (part.Indices.Length == 0) return;
            var surface = Surface(batch.Surfaces, texture, emitter);
            WorldModels.Append(surface, part, at, hue);
            if (roof) JoinRoof(surface, owner, part, at, hue);
            surface.Finish(owner);
        }
    }

    private bool _looksFar;     // a piece asked for others more than two tiles away

    private void Prop(Batch batch, Entry entry)
    {
        var (owner, id, color, center, highlight, rotation, steering, extra) = entry;
        // UO paints a stack as two pieces, the second five pixels up and to the left of the first.
        if ((extra & Extra.Stack) != 0)
            Prop(batch, entry with { Extra = extra & ~Extra.Stack, At = center - new Vector3(10f / 44, .002f, 0) });
        ref var tile = ref Client.Game.UO.FileManager.TileData.StaticData[id];
        // What a wall or a roof looks like depends on the roofs around it, and on which of them are hidden.
        _looksFar |= tile.IsWall || tile.IsRoof || tile.IsWindow || WorldModelRoofSupport.IsWallPiece(id);
        var hue = highlight ? Hue(Constants.HIGHLIGHT_CURRENT_OBJECT_HUE)
            : Hue(color, tile.IsPartialHue && color is not (Constants.DEAD_RANGE_COLOR or Constants.OUT_RANGE_COLOR));
        if ((extra & Extra.SeeThrough) != 0) hue.X += WorldSurface.SeeThrough;
        // Equal-depth art (notably trunk + leaves) follows the tile's draw
        // order even when split across materials. Recess slab edges behind
        // the masonry they meet. Adjacent tiles can also overlap at joints.
        bool slab = tile.IsSurface && !tile.IsWall && !tile.IsRoof && tile.Height <= 2;
        hue.Y += WorldSurface.DepthLayer(owner, slab);
        bool emitter = tile.IsLight && !tile.IsWindow;
        // UV2.y stores the hue mode in the low two bits. Keep emission per
        // vertex because ordinary props can share the same page as a lamp.
        if (emitter)
        {
            string name = tile.Name?.Trim();
            bool fire = string.Equals(name, "fire", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "field of fire", StringComparison.OrdinalIgnoreCase)
                || name?.Contains("flame", StringComparison.OrdinalIgnoreCase) == true
                || name?.Contains("fire field", StringComparison.OrdinalIgnoreCase) == true;
            hue.Y += fire ? 8 : 4;
        }
        var at = center - new Vector3(.5f, 0, .5f);
        // Server Z for place settings can sit just below the modelled top.
        bool tabletop = batch != _dynamic && WorldModelPerspectiveGeometry.IsTabletop(owner.Graphic);
        if (tabletop)
        {
            float lift = TabletopLift(owner, batch);
            at.Y += lift;
            center.Y += lift;
        }
        else if (batch.Models && batch != _dynamic && !slab && !tile.IsWall && !tile.IsRoof && !tile.IsWet)
        {
            float lift = FloorTop(owner);
            at.Y += lift;
            center.Y += lift;
        }
        // Apply the same assembly correction to packed and fallback pieces.
        if (tile.IsRoof && WorldModelRoofSupport.Filling && batch != _dynamic)
        {
            var (shift, lift) = RoofRegistration.Resolve(owner);
            // The shared gable solver samples registered roof undersides.
            // Apply that same offset exactly when fitting the walls below.
            if (!batch.RegisterRoofs) shift = 0;
            at += new Vector3(shift, lift * Height, shift);
            center = at + new Vector3(.5f, 0, .5f);
        }
        bool modelled = _models?.Loading == false && _models.InLibrary(id) && (_models.IsProp(id) ? batch.Props : batch.Models);
        if (modelled && _models.TryModel(id, out var made) && _models.TryPage(made.Page, false, out var pages))
        {
            Downloaded(batch, owner, id, made, pages, at, hue, rotation, emitter, tabletop);
            return;
        }
        // A piece no installed model covers has the shape its own art shows (ArtShapes). While a downloaded model is on
        // its way, only what gables need is read from art too.
        if (batch.Models && (!modelled || tile.IsWall || tile.IsRoof) && _models?.Loading == false && _models.TryShape(id, out var shape) && _models.TryPage(shape.Page, false, out var sheet))
        {
            if (tile.IsSurface || tile.IsBridge || tile.IsRoof) at.Y += WorldModelPerspectiveGeometry.SurfaceLift;
            _gables.Clear();
            if (batch.RegisterRoofs && tile.IsWall && !tile.IsRoof) shape = ArtGables.Fit(owner, shape, _models, _gables);
            else if (!batch.RegisterRoofs && shape.Vertices[0].Role == ArtShapes.RoofSlope) at.Y += ArtShapes.RoofDrop * Height;
            Shape(shape, sheet);
            foreach (var gable in _gables)
                if (_models.TryPage(gable.Page, false, out var paint)) Shape(gable, paint);
            return;

            void Shape(WorldModel part, ImageTexture texture)
            {
                if (part.Indices.Length == 0) return;
                var built = Surface(batch.Surfaces, texture, emitter);
                WorldModels.Append(built, part, at, hue, rotation);
                built.Finish(owner);
            }
        }
        if (_models?.Enabled(id, batch.Models, batch.Props) == true && _models.TryGet(id, batch.Low, out var g, out var page))
        {
            // Keep shared ship sections level. Floor overlays must clear the
            // surface beneath them even when the overlay is itself walkable.
            bool ship = IsShip(id);
            bool overlay = WorldModelPerspectiveGeometry.IsCarpet(id) || WorldModelPerspectiveGeometry.IsFloorSymbol(id);
            at.Y += ship ? 0 : tabletop ? WorldModelPerspectiveGeometry.ContactLift
                : overlay ? WorldModelPerspectiveGeometry.OverlayLift
                : tile.IsSurface || tile.IsBridge || tile.IsRoof ? WorldModelPerspectiveGeometry.SurfaceLift : 0;
            if (WorldModelRoofSupport.Filling && batch != _dynamic && !ship && owner.Graphic == id
                && owner is Static or Multi or Item { OnGround: true, IsMulti: false }
                && (tile.IsRoof || WorldModelRoofSupport.IsWallPiece(id))
                && Architecture(batch, owner, tile.IsRoof, at, hue, emitter)) return;
            var mesh = Surface(batch.Surfaces, page, emitter);
            if (owner.Graphic == id && WorldModel.IsFittedBed(id))
            {
                _looksFar = true;
                at += rotation * Anchor(_models.BedShift(owner));
            }
            _models.Append(mesh, g, at, hue, rotation, steering);
            mesh.Finish(owner);
            return;
        }
        var sprite = Client.Game.UO.Arts.GetArt(id);
        if (sprite.Texture == null) return;
        // The water animation includes short, clipped shore tiles. Its art
        // is anchored 22 pixels above the bottom, even for a partial diamond.
        bool water = tile.IsWet || owner.Graphic is >= 0x1796 and <= 0x17b2
            or >= 0x346e and <= 0x3485 or >= 0x3494 and <= 0x34ab or >= 0x34b8 and <= 0x34ca
            or 0x34d2 or >= 0x55f0 and <= 0x5624 or >= 0x5633 and <= 0x564a or >= 0x5657 and <= 0x5669;
        if (!water && batch != _dynamic && owner is Static or Multi or Item { IsMulti: false, OnGround: true }
            && FixedArt(batch, entry, at, sprite, hue, emitter)) return;
        // A ship's deck is painted flat, although tiledata calls it thick, and it lies on the sea.
        bool deck = tile.IsSurface && IsShip(id);
        // A floor is recessed behind the masonry it meets (DepthLayer), so it needs the lift of the shaped floors to stay
        // above ground of its own height. What lies on a floor clears that lift too.
        at.Y += water ? WaterLift : deck ? DeckLift : slab ? WorldModelPerspectiveGeometry.SurfaceLift : FlatLift;
        if (!water && !((tile.Height <= 1 || deck) && (tile.IsSurface || tile.IsBackground) && sprite.UV.Height <= 46))
        {
            // Sails also carry the foliage flag, but use the ship's depth.
            if (FoliageVisibility.IsTreeFoliage(owner.Graphic, tile.IsFoliage))
                hue.Y += WorldSurface.CanopyLead;
            Vector2 offset = default;
            if (!_nativeLand && owner is (Static or Multi) && IsTree(tile.Name))
            {
                AnchorTree(owner, tile.IsFoliage, ref center, out offset);
                // On unpacked sprite art bit 16 denotes a filtered tree.
                hue.Y += 16;
            }
            bool fold = offset == default && Client.Game.UO.Arts.GetRealArtBounds(id).Bottom > sprite.UV.Height - Foot;
            var card = new Billboard(entry with { At = center }, sprite, hue, emitter, offset, fold);
            if (batch == _dynamic) DrawCard(_dynamic, card);
            else batch.Cards.Add(card);
            return;
        }
        var surface = Surface(batch.Surfaces, sprite.Texture, emitter);
        {
            int start = surface.Count;
            var size = sprite.Texture.GetSize();
            var mid = new Vector2(sprite.UV.X + sprite.UV.Width * .5f, sprite.UV.Y + sprite.UV.Height - 22);
            for (int i = 0; i < 4; i++)
            {
                int x = i % 2, y = i / 2;
                // Clip the UVs to this atlas entry. Partial shore art can
                // have a much smaller width than a full 44px diamond.
                var uv = (mid + new Vector2(x - y, x + y - 1) * 20).Clamp(
                    new Vector2(sprite.UV.X + .5f, sprite.UV.Y + .5f),
                    new Vector2(sprite.UV.X + sprite.UV.Width - .5f, sprite.UV.Y + sprite.UV.Height - .5f));
                surface.Vertex(at + new Vector3(x, 0, y), Vector3.Up, uv / size, hue);
            }
            surface.Quad(start);
            if (water && owner is Static && sprite.UV.Width >= 42 && sprite.UV.Height >= 43)
                JoinWater(surface, owner, at, hue, mid, size);
        }
        surface.Finish(owner, id);
    }

    private void Downloaded(Batch batch, GameObject owner, ushort id, WorldModel model, ImageTexture page, Vector3 at, Vector2 hue,
        Basis rotation, bool emitter, bool tabletop)
    {
        ref var tile = ref Client.Game.UO.FileManager.TileData.StaticData[id];
        at.Y += IsShip(id) ? 0 : tabletop ? WorldModelPerspectiveGeometry.ContactLift
            : WorldModelPerspectiveGeometry.IsCarpet(id) || WorldModelPerspectiveGeometry.IsFloorSymbol(id) ? WorldModelPerspectiveGeometry.OverlayLift
            : tile.IsSurface || tile.IsBridge || tile.IsRoof ? WorldModelPerspectiveGeometry.SurfaceLift : 0;
        _gables.Clear();
        if (tile.IsRoof)
        {
            if (!batch.RegisterRoofs) at.Y += ArtShapes.RoofDrop * Height;
        }
        else if (batch.RegisterRoofs && tile.IsWall && _models.TryShape(id, out var plain))
        {
            // Gables are fitted to the shape read from art. Where the roof cuts that, the cut wall is the one to show.
            var fitted = ArtGables.Fit(owner, plain, _models, _gables);
            if (!ReferenceEquals(fitted, plain) && _models.TryPage(fitted.Page, false, out var own)) (model, page) = (fitted, own);
        }
        Add(model, page);
        foreach (var gable in _gables)
            if (_models.TryPage(gable.Page, false, out var paint)) Add(gable, paint);

        void Add(WorldModel part, ImageTexture texture)
        {
            if (part.Indices.Length == 0) return;
            var surface = Surface(batch.Surfaces, texture, emitter);
            WorldModels.Append(surface, part, at, hue, rotation);
            surface.Finish(owner);
        }
    }

    // Valley and ridge art overhangs the nominal tile by different amounts.
    // Close the join just under the shingles, where the two shells can miss
    // one another. Slice the actual slope so the flashing follows the pitch.
    private static void JoinRoof(WorldSurface surface, GameObject owner, WorldModel model, Vector3 at, Vector2 hue)
    {
        var vertices = model.Vertices;
        var indices = model.Indices;
        var here = RoofRegistration.Resolve(owner);
        Join(1, 0);
        Join(-1, 0);
        Join(0, 1);
        Join(0, -1);

        void Join(int dx, int dy)
        {
            var next = owner.World.Map.GetTile(owner.X + dx, owner.Y + dy, false);
            for (; next != null; next = next.TNext)
            {
                // Repeated panels within one course already have matching profiles.
                if (next is not (Static or Multi or Item { OnGround: true, IsMulti: false }) ||
                    next.Graphic == owner.Graphic || !RoofRegistration.IsRoof(next.Graphic) ||
                    WorldModelRoofSupport.HiddenRoof(next) ||
                    !RoofRegistration.SameRoofMaterial(owner.Graphic, next.Graphic)) continue;
                var there = RoofRegistration.Resolve(next);
                if (here.Offset == there.Offset && next.Z + there.Lift - (owner.Z + here.Lift) is 0 or 3) break;
            }
            if (next == null) return;

            // Recess the strip inside this tile to avoid coplanar trim.
            float boundary = dx + dy > 0 ? 21.95f : .05f;
            Span<(System.Numerics.Vector3 Position, System.Numerics.Vector2 UV)> cuts =
                stackalloc (System.Numerics.Vector3, System.Numerics.Vector2)[2];
            for (int i = 0; i < indices.Length; i += 3)
            {
                if (vertices[indices[i]].Role != WorldModelRoofCourses.RoofSlope) continue;
                int count = 0;
                var center = System.Numerics.Vector2.Zero;
                for (int j = 0; j < 3; j++)
                {
                    var a = vertices[indices[i + j]];
                    var b = vertices[indices[i + (j + 1) % 3]];
                    center += a.UV / 3;
                    float x = dx != 0 ? a.Position.X : a.Position.Y;
                    float y = dx != 0 ? b.Position.X : b.Position.Y;
                    if ((x < boundary) == (y < boundary)) continue;
                    float t = (boundary - x) / (y - x);
                    cuts[count++] = (System.Numerics.Vector3.Lerp(a.Position, b.Position, t),
                        System.Numerics.Vector2.Lerp(a.UV, b.UV, t));
                }
                if (count != 2) continue;
                // Keep the strip inside this tile, even when the painted
                // triangle extends beyond the eave at the end of a course.
                float s = dx != 0 ? cuts[0].Position.Y : cuts[0].Position.X;
                float tEnd = dx != 0 ? cuts[1].Position.Y : cuts[1].Position.X;
                if (Math.Min(s, tEnd) >= 22 || Math.Max(s, tEnd) <= 0 || s == tEnd) continue;
                // Shade the join as a continuation of the upper roof face.
                var n = vertices[indices[i]].Normal;
                var normal = new Vector3(n.X, n.Z, n.Y).Normalized();
                if (normal.Y < 0) normal = -normal;
                if ((tEnd > s) != (dx > 0 || dy < 0)) normal = -normal;
                var first = cuts[0].Position;
                var last = cuts[1].Position;
                cuts[0].Position = System.Numerics.Vector3.Lerp(first, last, (Math.Clamp(s, 0, 22) - s) / (tEnd - s));
                cuts[1].Position = System.Numerics.Vector3.Lerp(first, last, (Math.Clamp(tEnd, 0, 22) - s) / (tEnd - s));
                int start = surface.Count;
                foreach (var cut in cuts)
                {
                    var p = cut.Position;
                    var tex = System.Numerics.Vector2.Lerp(cut.UV, center, .35f);
                    var uv = new Vector2(tex.X, tex.Y);
                    var top = at + new Vector3(p.X / 22, (p.Z - .03f) * Height, p.Y / 22);
                    surface.Vertex(top, normal, uv, hue);
                    surface.Vertex(top + Vector3.Down * (1.5f * Height), normal, uv, hue);
                }
                surface.Quad(start);
            }
        }
    }

    private const float FlatLift = .0145f, WaterLift = .025f, DeckLift = .032f;

    private static bool IsShip(ushort id) => id is >= 0x3e3f and <= 0x3ed5 or >= 0x3edc and <= 0x3ee7;

    // A water static sits slightly above its placement Z to beat the
    // seabed. Cover just this step where the adjacent tile is water land.
    private static void JoinWater(WorldSurface surface, GameObject owner, Vector3 at, Vector2 hue, Vector2 mid, Vector2 size)
    {
        Edge(1, 0, 1, 0, 1, 1);
        Edge(-1, 0, 0, 1, 0, 0);
        Edge(0, 1, 1, 1, 0, 1);
        Edge(0, -1, 0, 0, 1, 0);

        void Edge(int dx, int dy, int x0, int y0, int x1, int y1)
        {
            int x = owner.X + dx, y = owner.Y + dy;
            var land = owner.World.Map.GetChunk(x, y, false)?.GetFirstLand(x & 7, y & 7);
            if (land == null || !land.TileData.IsWet || land.Z != owner.Z) return;
            int start = surface.Count;
            var a = at + new Vector3(x0, 0, y0);
            var b = at + new Vector3(x1, 0, y1);
            var u = (mid + new Vector2(x0 - y0, x0 + y0 - 1) * 20) / size;
            var v = (mid + new Vector2(x1 - y1, x1 + y1 - 1) * 20) / size;
            surface.Vertex(a, Vector3.Up, u, hue);
            surface.Vertex(a + Vector3.Down * WaterLift, Vector3.Up, u, hue);
            surface.Vertex(b, Vector3.Up, v, hue);
            surface.Vertex(b + Vector3.Down * WaterLift, Vector3.Up, v, hue);
            surface.Quad(start);
        }
    }

    private float TabletopLift(GameObject owner, Batch batch)
    {
        if (_models == null) return 0;
        float nearest = float.MaxValue;
        // A single table mesh can span several tiles. Require its footprint
        // to reach the setting, and never pull art up to another storey.
        for (int dx = -2; dx <= 2; dx++)
        for (int dy = -2; dy <= 2; dy++)
        for (var o = owner.World.Map.GetTile(owner.X + dx, owner.Y + dy, false); o != null; o = o.TNext)
        {
            if (o == owner || o.IsDestroyed || o is not (Static or Multi or Item)) continue;
            ref var tile = ref Client.Game.UO.FileManager.TileData.StaticData[o.Graphic];
            if (!tile.IsSurface || tile.IsWall || tile.Height == 0
                || !_models.Enabled(o.Graphic, batch.Models, batch.Props)
                || !_models.TryGeometry(o.Graphic, out var model)) continue;
            float top = float.MinValue, x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
            foreach (var vertex in model.Vertices)
            {
                var p = vertex.Position;
                top = Math.Max(top, p.Z);
                x0 = Math.Min(x0, p.X); x1 = Math.Max(x1, p.X);
                y0 = Math.Min(y0, p.Y); y1 = Math.Max(y1, p.Y);
            }
            if (dx * 22 + x0 > 22 || dx * 22 + x1 < 0 || dy * 22 + y0 > 22 || dy * 22 + y1 < 0) continue;
            float gap = top + o.Z - owner.Z;
            if (gap >= -.05f && gap <= WorldModelPerspectiveGeometry.TabletopRestLimit && Math.Abs(gap) < Math.Abs(nearest))
                nearest = gap;
        }
        return nearest == float.MaxValue ? 0 : nearest * Height;
    }

    // UO paints a background floor first and everything at its height over it. Shaped, a floor that shows its edge (a
    // pier's planks) has its top a little above that height, and would swallow the foot of what stands there.
    private float FloorTop(GameObject owner)
    {
        if (_models?.Loading != false) return 0;
        var data = Client.Game.UO.FileManager.TileData.StaticData;
        float top = 0;
        for (var o = owner.World.Map.GetTile(owner.X, owner.Y, false); o != null; o = o.TNext)
        {
            if (o == owner || o.IsDestroyed || o.Z != owner.Z || o is not (Static or Multi) || o.Graphic >= data.Length) continue;
            ref readonly var tile = ref data[o.Graphic];
            if (!tile.IsBackground || !tile.IsSurface || tile.IsWall || tile.IsRoof || tile.IsWet || tile.Height > 2
                || !_models.TryModel(o.Graphic, out var floor) && !_models.TryShape(o.Graphic, out floor)) continue;
            foreach (var vertex in floor.Vertices) top = Math.Max(top, vertex.Position.Z);
        }
        return top * Height;
    }

    // Undo the isometric projection once, at chunk build time. The full art
    // rectangle (including transparent padding) retains its original anchor.
    private bool FixedArt(Batch batch, Entry entry, Vector3 at, SpriteInfo sprite, Vector2 hue, bool emitter)
    {
        var owner = entry.Owner;
        ushort graphic = owner is Item item ? item.DisplayedGraphic : owner.Graphic;
        ref var tile = ref Client.Game.UO.FileManager.TileData.StaticData[graphic];
        bool floor = WorldModelPerspectiveGeometry.Orientation(graphic, tile.Height, tile.Name)
            == WorldModelPerspectiveGeometry.BillboardPlane.Floor;
        var wall = floor ? default : HangingArt.WallOf(graphic);
        if (!floor && wall.Side == HangingArt.Wall.None) return false;

        bool west = wall.Side == HangingArt.Wall.West;
        float face = 0;
        if (floor) at.Y += WorldModelPerspectiveGeometry.ContactLift;
        else
        {
            _looksFar = true;
            int back = HangingArt.StepsBack(owner);
            int z = owner.Z - HangingArt.ZPerStep * back;
            var mount = WallMount(owner, west, back, z, batch.Models);
            face = mount.Face;
            float drop = Math.Max(0, z + wall.Top + 11 * face - (mount.Top - 1));
            at -= new Vector3(back, (HangingArt.ZPerStep * back + drop) * Height, back);
        }

        var surface = Surface(batch.Surfaces, sprite.Texture, emitter);
        int start = surface.Count;
        var rect = sprite.UV;
        var size = sprite.Texture.GetSize();
        var normal = floor ? Vector3.Up : west ? Vector3.Right : Vector3.Back;
        for (int i = 0; i < 4; i++)
        {
            int x = i % 2 * rect.Width, y = i / 2 * rect.Height;
            float u = x - rect.Width * .5f, v = y - (rect.Height - 44);
            float rise = (44 * face + (west ? -u : u) - v) * Height / 4;
            var point = floor ? new Vector3((v + u) / 44, 0, (v - u) / 44)
                : west ? new Vector3(face, rise, face - u / 22)
                : new Vector3(face + u / 22, rise, face);
            surface.Vertex(at + point, normal, new Vector2(rect.X + x, rect.Y + y) / size, hue);
        }
        surface.Quad(start);
        surface.Finish(owner, entry.Id);
        return true;
    }

    private (float Face, float Top) WallMount(GameObject owner, bool west, int back, int z, bool models)
    {
        // A wall can occupy either tile touching the edge. Use the front
        // face of its mesh so thicker walls don't swallow the painting.
        float face = float.MinValue, top = float.MinValue;
        for (int behind = 0; behind <= 1; behind++)
        {
            int x = owner.X - back - (west ? behind : 0), y = owner.Y - back - (west ? 0 : behind);
            for (var o = owner.World.Map.GetTile(x, y, false); o != null; o = o.TNext)
            {
                if (o == owner || o is not (Static or Multi or Item) || Math.Abs(o.Z - z) > 20) continue;
                ref var data = ref Client.Game.UO.FileManager.TileData.StaticData[o.Graphic];
                if (!(data.IsWall || data.IsWindow) || !models || _models == null
                    || !_models.TryGeometry(o.Graphic, out var model)) continue;
                foreach (var vertex in model.Vertices)
                {
                    var p = vertex.Position;
                    float along = (west ? p.X : p.Y) / 22 - behind;
                    if (Math.Abs(along) >= .5f) continue;
                    face = Math.Max(face, along);
                    if (o.Z <= z + 2) top = Math.Max(top, o.Z + p.Z);
                }
            }
        }
        return (face == float.MinValue ? .04f : face + .02f, top == float.MinValue ? float.MaxValue : top);
    }

    private void DrawCard(Batch batch, in Billboard card)
    {
        var sprite = card.Sprite;
        var surface = Surface(batch.Surfaces, sprite.Texture, card.Emitter);
        if (card.Fold)
        {
            FoldedCard(surface, card);
            return;
        }
        Card(surface, card.Entry.At, sprite, -sprite.UV.Width * .5f + card.Offset.X,
            Foot - sprite.UV.Height + card.Offset.Y, false, card.Hue, Vector3.Up, _back);
        surface.Finish(card.Entry.Owner, card.Entry.Id);
    }

    // UO paints a bed or a crate down to the near corner of its tile, this many rows below the middle it stands on.
    // Upright, those rows would be under the floor. Here they lie on it, towards the camera: the same picture from
    // UO's own angle, and never cut off from another. They clear water, decks and carpets, and move along UO's line
    // of sight to do so.
    private const int Foot = 22;
    private const float FootLift = .04f;

    private void FoldedCard(WorldSurface surface, in Billboard card)
    {
        var rect = card.Sprite.UV;
        var size = surface.AtlasSize(card.Sprite.Texture);
        int middle = rect.Height - Foot, fold = Math.Max(middle, 0);
        for (int lying = fold > 0 ? 0 : 1; lying < 2; lying++)
        {
            int start = surface.Count, top = lying * fold, bottom = lying == 0 ? fold : rect.Height;
            var down = lying == 0 ? Vector3.Down : _back;
            var at = card.Entry.At + (Vector3.Up + _back) * (lying * FootLift);
            for (int i = 0; i < 4; i++)
            {
                int u = i % 2 * rect.Width, v = i / 2 == 0 ? top : bottom;
                var point = at + (_right * (u - rect.Width * .5f) + down * (v - middle)) / Pixels;
                surface.Vertex(point, _back, new Vector2(rect.X + u, rect.Y + v) / size, card.Hue);
            }
            surface.Quad(start);
            surface.Finish(card.Entry.Owner, card.Entry.Id);
        }
    }

    private void Card(WorldSurface surface, Vector3 center, SpriteInfo sprite, float x, float y, bool flip, Vector2 hue, Vector3 up, Vector3 normal)
    {
        int start = surface.Count;
        var rect = sprite.UV;
        var size = surface.AtlasSize(sprite.Texture);
        for (int i = 0; i < 4; i++)
        {
            int u = i % 2, v = i / 2;
            var uv = new Vector2(rect.X + (flip ? 1 - u : u) * rect.Width, rect.Y + v * rect.Height) / size;
            var point = center + (_right * (x + u * rect.Width) - up * (y + v * rect.Height)) / Pixels;
            surface.Vertex(point, normal, uv, hue);
        }
        surface.Quad(start);
    }

    private static float CeilingClearance(GameObject source)
    {
        var map = source.World?.Map;
        if (map == null) return float.MaxValue;
        var data = Client.Game.UO.FileManager.TileData.StaticData;
        const float CeilingMargin = 3;
        float limit = float.MaxValue;
        for (int i = 0; i < 5; i++)
        {
            int x = source.X + (i == 1 ? 1 : i == 2 ? -1 : 0), y = source.Y + (i == 3 ? 1 : i == 4 ? -1 : 0);
            for (GameObject o = map.GetTile(x, y, false); o != null; o = o.TNext)
            {
                // A light dug in under its own tile's ground (a cellar's candelabra): the
                // ground is its ceiling.
                if (i == 0 && o is Land ground && ground.Z > source.Z + CeilingMargin)
                {
                    limit = Math.Min(limit, ground.Z - source.Z - CeilingMargin - 4);
                    continue;
                }
                if (o == source || o.IsDestroyed || o is not (Static or Multi or Item { IsMulti: false }) || o.Z <= source.Z + CeilingMargin
                    || o.Graphic >= data.Length) continue;
                ref readonly var d = ref data[o.Graphic];
                // Beside the light only a roof counts (the roof around a hearth's chimney tile),
                // flagged or named so: Nujel'm's flat "stone roof" is tiledata floor. Other floor
                // next door is a balcony or an upper storey beside a street lamp, not over it
                // (the Sweet Dreams Inn's lamp, 1498,1626, sank to its knees).
                bool slab = d.IsSurface && d.Height <= 2;
                bool roof = d.IsRoof || slab && d.Name != null && d.Name.Contains("roof", StringComparison.OrdinalIgnoreCase);
                if (d.IsWall || !(roof || i == 0 && slab)) continue;
                limit = Math.Min(limit, o.Z - source.Z - CeilingMargin);
            }
        }
        return Math.Max(1f, limit);
    }
}
