// SPDX-License-Identifier: BSD-2-Clause
// GUO-owned: reads the effective native map, plus current shard items/multis.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using N3 = System.Numerics.Vector3;
using System.Runtime.InteropServices;
using GUO.Assets;
using GUO.Game;
using GUO.Game.GameObjects;
using GUO.Renderer.Lights;

namespace GUO.Renderer.SpeedMode.PhysicalWorld;

/// <summary>
/// A bounded, synchronous native producer. Call on the game thread: FileReader cursors,
/// item collections and art loaders are shared with native drawing. Nothing is selected
/// by AllowedToDraw, roof cutaway, draw lists or camera depth. No generated GLB is read.
/// Every capture owns its output; there are no live object references in the snapshot.
/// </summary>
internal static class NativePhysicalWorldProducer
{
    internal const int MaxSourceRecords = 131072;
    private const int MaxCachedBlocks = 512;

    private readonly struct CachedBlock
    {
        public readonly MapBlock Map;
        public readonly bool StaticInvalid;
        public readonly StaticsBlock[] Statics;
        public CachedBlock(MapBlock map, bool staticInvalid, StaticsBlock[] statics)
        { Map = map; StaticInvalid = staticInvalid; Statics = statics; }
    }

    private static readonly Dictionary<(int Bx, int By), CachedBlock> _blockCache = new();
    private static readonly Queue<(int Bx, int By)> _blockOrder = new();
    private static object _blockCacheFiles;
    private static long _blockCacheMapRevision = -1;
    private static int _blockCacheFacet = -1;
    internal static long BlockCacheHits { get; private set; }

    public static PhysicalWorldSnapshot Build(World world, PhysicalSnapshotKey key, PhysicalRect bounds,
        bool enumerationIncomplete = false)
        => new IncrementalCapture(world, key, bounds, enumerationIncomplete).Step(double.PositiveInfinity)!;

    internal static IncrementalCapture BeginIncremental(World world, PhysicalSnapshotKey key, PhysicalRect bounds,
        bool enumerationIncomplete = false)
        => new IncrementalCapture(world, key, bounds, enumerationIncomplete);

    // GetChunk(x,y,false) still reloads a destroyed chunk and touches its access
    // time. This pure table lookup neither streams source data nor pins pages.
    internal static void FillLoadedCoverage(World world, PhysicalRect bounds, Span<byte> loaded)
    {
        loaded = loaded[..checked(bounds.Width * bounds.Height)];
        loaded.Clear();
        if (world?.Map == null || world.Player == null) return;
        var sizes = Client.Game.UO.FileManager.Maps.MapBlocksSize;
        int width = sizes[world.Map.Index, 0], height = sizes[world.Map.Index, 1];
        int firstX = Math.Max(0, bounds.X >> 3), firstY = Math.Max(0, bounds.Y >> 3);
        int lastX = Math.Min(width - 1, (bounds.Right - 1) >> 3);
        int lastY = Math.Min(height - 1, (bounds.Bottom - 1) >> 3);
        for (int bx = firstX; bx <= lastX; bx++)
        for (int by = firstY; by <= lastY; by++)
        {
            var chunk = world.Map.GetChunk(bx * height + by);
            if (chunk == null || chunk.IsDestroyed) continue;
            int left = Math.Max(bounds.X, bx * 8), right = Math.Min(bounds.Right, bx * 8 + 8);
            int top = Math.Max(bounds.Y, by * 8), bottom = Math.Min(bounds.Bottom, by * 8 + 8);
            for (int y = top; y < bottom; y++)
            for (int x = left; x < right; x++)
                if (Math.Abs(x - world.Player.X) <= world.ClientViewRange
                    && Math.Abs(y - world.Player.Y) <= world.ClientViewRange)
                    loaded[(y - bounds.Y) * bounds.Width + x - bounds.X] = 1;
        }
    }

    // NoShoot alone is not an opaque-volume recipe, but it is evidence that
    // silently excluding the object cannot certify an empty structural column.
    // Native 0x0648..0x064A tent roofs are real examples without the Roof flag.
    internal static bool RequiresStructuralClassification(TileFlag flags)
        => (flags & (TileFlag.Roof | TileFlag.Wall | TileFlag.Door | TileFlag.Window
            | TileFlag.Surface | TileFlag.Impassable | TileFlag.Bridge | TileFlag.NoShoot)) != 0;

    internal readonly record struct SyntheticStatic(int X, int Y, int Z, ushort Graphic, StaticTiles Tile);

    internal static PhysicalWorldSnapshot BuildSyntheticForTesting(
        PhysicalSnapshotKey key, PhysicalRect bounds, ReadOnlySpan<SyntheticStatic> statics)
    {
        var capture = new IncrementalCapture(null, key, bounds, enumerationIncomplete: false);
        return capture.SealSynthetic(statics);
    }

    private readonly record struct Source(int X, int Y, int Z, ushort Graphic,
        PhysicalOwnerKey Owner, StaticTiles Tile, bool Moving = false);
    private readonly record struct Ground(ushort Graphic, int Z);

    internal sealed class IncrementalCapture
    {
        private readonly World _world;
        private readonly PhysicalSnapshotKey _key;
        private readonly PhysicalRect _bounds;
        private readonly PhysicalWorldBuilder _builder;
        private readonly int _haloX, _haloY, _haloW, _haloH;
        private readonly Ground[] _ground;
        private readonly bool[] _hasGround;
        private readonly List<Source> _sources = new();
        private readonly Dictionary<(int, int), List<Source>> _roofs = new();
        private readonly Dictionary<ushort, PhysicalArtRecipe> _art = new();
        private ulong _fingerprint = 14695981039346656037UL;
        private int _blocks, _statics, _items, _multis, _excluded, _unsupported;
        private int _visitedRecords;
        private bool _recordLimit;
        private double _totalMs;
        private int _stage; // 0=init, 1=blocks, 2=overlay, 3=terrain, 4=structures, 5=done
        private int _bx, _by, _firstX, _lastX, _firstY, _lastY, _mapHeight;
        private int _terrainY, _sourceIndex;
        private PhysicalWorldSnapshot _result;

        public IncrementalCapture(World world, PhysicalSnapshotKey key, PhysicalRect bounds, bool enumerationIncomplete)
        {
            _world = world;
            _key = key;
            _bounds = bounds;
            _haloX = bounds.X - 1;
            _haloY = bounds.Y - 1;
            _haloW = bounds.Width + 2;
            _haloH = bounds.Height + 2;
            _ground = new Ground[_haloW * _haloH];
            _hasGround = new bool[_haloW * _haloH];
            _builder = new PhysicalWorldBuilder(key, bounds);
            _recordLimit = enumerationIncomplete;
        }

        private void SetGround(int x, int y, Ground g)
        {
            int idx = (y - _haloY) * _haloW + (x - _haloX);
            _ground[idx] = g;
            _hasGround[idx] = true;
        }

        private bool TryGetGround(int x, int y, out Ground g)
        {
            int lx = x - _haloX, ly = y - _haloY;
            if ((uint)lx >= (uint)_haloW || (uint)ly >= (uint)_haloH) { g = default; return false; }
            int idx = ly * _haloW + lx;
            if (!_hasGround[idx]) { g = default; return false; }
            g = _ground[idx];
            return true;
        }

        private static bool OverBudget(long startTick, double budgetMs)
            => !double.IsPositiveInfinity(budgetMs)
            && (Stopwatch.GetTimestamp() - startTick) * 1000.0 / Stopwatch.Frequency >= budgetMs;

        public PhysicalWorldSnapshot Step(double budgetMs)
        {
            if (_result != null) return _result;
            long t0 = Stopwatch.GetTimestamp();
            try
            {
                if (_stage == 0)
                {
                    if (_recordLimit)
                    {
                        ForCells((x, y) => _builder.MarkUnknown(x, y, PhysicalUnknownReason.EnumerationLimit));
                        _stage = 5;
                        return _result = _builder.Seal();
                    }
                    if (_world?.Map == null || Client.Game?.UO?.FileManager == null || _world.Map.Index != _key.Facet)
                    {
                        _stage = 5;
                        return _result = _builder.Seal();
                    }
                    Hash((ulong)_key.Facet);
                    Hash(1); // Recipe/schema version; units remain native tile/tile/Z.
                    var files = Client.Game.UO.FileManager;
                    var maps = files.Maps;
                    if (!ReferenceEquals(_blockCacheFiles, files) || _blockCacheMapRevision != maps.DataRevision || _blockCacheFacet != _key.Facet)
                    {
                        _blockCache.Clear();
                        _blockOrder.Clear();
                        _blockCacheFiles = files;
                        _blockCacheMapRevision = maps.DataRevision;
                        _blockCacheFacet = _key.Facet;
                    }
                    int width = maps.MapBlocksSize[_key.Facet, 0];
                    _mapHeight = maps.MapBlocksSize[_key.Facet, 1];
                    _firstX = Math.Max(0, (_bounds.X - 1) >> 3);
                    _firstY = Math.Max(0, (_bounds.Y - 1) >> 3);
                    _lastX = Math.Min(width - 1, _bounds.Right >> 3);
                    _lastY = Math.Min(_mapHeight - 1, _bounds.Bottom >> 3);
                    _bx = _firstX;
                    _by = _firstY;
                    _stage = 1;
                }

                if (_stage == 1)
                {
                    int processed = 0;
                    while (_bx <= _lastX)
                    {
                        while (_by <= _lastY)
                        {
                            ReadSingleBlock(_bx, _by, _mapHeight);
                            _by++;
                            processed++;
                            if (_recordLimit) break;
                            if (OverBudget(t0, budgetMs)) return null;
                        }
                        if (_recordLimit) break;
                        _by = _firstY;
                        _bx++;
                    }
                    _stage = _recordLimit ? 5 : 2;
                    if (_stage == 2 && OverBudget(t0, budgetMs)) return null;
                }

                if (_stage == 2)
                {
                    ReadLiveOverlay();
                    _terrainY = _bounds.Y;
                    _stage = _recordLimit ? 5 : 3;
                    if (_stage == 3 && OverBudget(t0, budgetMs)) return null;
                }

                if (_stage == 3)
                {
                    var landTiles = Client.Game.UO.FileManager.TileData.LandData;
                    while (_terrainY < _bounds.Bottom)
                    {
                        EmitTerrainRow(_terrainY, landTiles);
                        _terrainY++;
                        if (_terrainY < _bounds.Bottom && OverBudget(t0, budgetMs)) return null;
                    }
                    _sourceIndex = 0;
                    _stage = 4;
                    if (OverBudget(t0, budgetMs)) return null;
                }

                if (_stage == 4)
                {
                    while (_sourceIndex < _sources.Count)
                    {
                        Source source = _sources[_sourceIndex++];
                        if (_bounds.Contains(source.X, source.Y)) EmitStructure(source);
                        if (_sourceIndex < _sources.Count && OverBudget(t0, budgetMs)) return null;
                    }
                    _stage = 5;
                    if (OverBudget(t0, budgetMs)) return null;
                }

                if (_recordLimit)
                    ForCells((x, y) => _builder.MarkUnknown(x, y, PhysicalUnknownReason.EnumerationLimit));
                double sliceMs = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
                _totalMs += sliceMs;
                return _result = _builder.Seal(_fingerprint, new PhysicalWorldDiagnostics(_blocks, _statics,
                    _items, _multis, _excluded, _unsupported, _totalMs));
            }
            finally
            {
                if (_result == null)
                    _totalMs += (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
            }
        }

        private unsafe void ReadSingleBlock(int bx, int by, int height)
        {
            if (_blockCache.TryGetValue((bx, by), out CachedBlock cached))
            {
                BlockCacheHits++;
            }
            else
            {
                ref IndexMap index = ref _world.Map.GetIndex(bx, by);
                if (!index.IsValid() || index.MapFile == null || index.MapFile.Length < 196 || index.MapAddress > (ulong)(index.MapFile.Length - 196))
                    return;
                index.MapFile.Seek((long)index.MapAddress, SeekOrigin.Begin);
                var readBlock = index.MapFile.Read<MapBlock>();
                bool staticInvalid = false;
                StaticsBlock[] readStatics = Array.Empty<StaticsBlock>();
                if (index.StaticAddress != 0 && index.StaticCount != 0)
                {
                    long bytes = (long)index.StaticCount * 7;
                    if (index.StaticFile == null ||
                        index.StaticAddress > (ulong)Math.Max(0, index.StaticFile.Length - bytes) ||
                        index.StaticCount > MaxSourceRecords)
                    {
                        staticInvalid = true;
                    }
                    else
                    {
                        readStatics = new StaticsBlock[index.StaticCount];
                        index.StaticFile.Seek((long)index.StaticAddress, SeekOrigin.Begin);
                        if (index.StaticFile.Read(MemoryMarshal.AsBytes(readStatics.AsSpan())) != bytes)
                        {
                            staticInvalid = true;
                            readStatics = Array.Empty<StaticsBlock>();
                        }
                        else
                        {
                        }
                    }
                }
                cached = new CachedBlock(readBlock, staticInvalid, readStatics);
                if (_blockOrder.Count >= MaxCachedBlocks)
                    _blockCache.Remove(_blockOrder.Dequeue());
                _blockCache[(bx, by)] = cached;
                _blockOrder.Enqueue((bx, by));
            }

            var block = cached.Map;
            _blocks++;
            for (int i = 0; i < 64; i++)
            {
                int x = bx * 8 + (i & 7), y = by * 8 + (i >> 3);
                var cell = block.Cells[i];
                if (InHalo(x, y)) SetGround(x, y, new Ground((ushort)(cell.TileID & 0x3FFF), cell.Z));
                Hash((uint)x | ((ulong)(uint)y << 32));
                Hash(cell.TileID | ((ulong)(byte)cell.Z << 16));
                _builder.MarkComplete(x, y);
            }
            if (cached.StaticInvalid)
            {
                MarkBlock(bx, by, PhysicalUnknownReason.InvalidSource);
                return;
            }
            if (cached.Statics.Length == 0) return;
            int count = Math.Min(cached.Statics.Length, MaxSourceRecords - _visitedRecords);
            if (count == 0) { _recordLimit = true; return; }
            for (int ordinal = 0; ordinal < count; ordinal++)
            {
                _visitedRecords++;
                var record = cached.Statics[ordinal];
                if (record.Color == 0 || record.Color == ushort.MaxValue) continue;
                if (record.X > 7 || record.Y > 7) { MarkBlock(bx, by, PhysicalUnknownReason.InvalidSource); continue; }
                ulong blockIdentity = (ulong)(uint)(bx * height + by);
                Add(new Source(bx * 8 + record.X, by * 8 + record.Y, record.Z, record.Color,
                    new PhysicalOwnerKey(PhysicalSourceKind.MapStatic, blockIdentity, (uint)ordinal), Tile(record.Color)));
                _statics++;
            }
            if (count < cached.Statics.Length) _recordLimit = true;
        }

        private void ReadLiveOverlay()
        {
            // Native base records have already been read. Loaded Static objects would duplicate
            // them and Static.Index is a tile-cell index, NOT a record ordinal.
            foreach (Item item in _world.Items.Values)
            {
                if (!VisitRecord()) return;
                if (item.IsDestroyed || !item.OnGround || item.IsMulti || !InHalo(item.X, item.Y)) continue;
                Add(new Source(item.X, item.Y, item.Z, item.Graphic,
                    new PhysicalOwnerKey(PhysicalSourceKind.Item, item.Serial), Tile(item.Graphic), Moving(item)));
                _items++;
            }
            foreach (House house in _world.HouseManager.Houses)
            {
                if (!VisitRecord()) return;
                if (house.Serial == 0) continue; // Local placement preview is not world structure.
                for (int i = 0; i < house.Components.Count; i++)
                {
                    if (!VisitRecord()) return;
                    Multi component = house.Components[i];
                    if (component.IsDestroyed || !InHalo(component.X, component.Y)) continue;
                    Add(new Source(component.X, component.Y, component.Z, component.Graphic,
                        new PhysicalOwnerKey(PhysicalSourceKind.Multi, house.Serial, (uint)i), Tile(component.Graphic), Moving(component)));
                    Hash(house.Revision);
                    _multis++;
                }
            }
            // Raw map data can extend beyond the live server window. That supplies useful known
            // casters, but cannot certify that an unreceived door/house is absent there.
            Span<byte> loaded = stackalloc byte[PhysicalWorldBuilder.MaxSide * PhysicalWorldBuilder.MaxSide];
            FillLoadedCoverage(_world, _bounds, loaded);
            for (int y = _bounds.Y; y < _bounds.Bottom; y++)
            for (int x = _bounds.X; x < _bounds.Right; x++)
                if (loaded[(y - _bounds.Y) * _bounds.Width + x - _bounds.X] == 0)
                    _builder.MarkUnknown(x, y, PhysicalUnknownReason.MissingLiveChunk);
        }

        private bool VisitRecord()
        {
            if (_visitedRecords >= MaxSourceRecords) { _recordLimit = true; return false; }
            _visitedRecords++;
            return true;
        }

        private StaticTiles Tile(ushort graphic)
        {
            ref var data = ref Client.Game.UO.FileManager.TileData.StaticData;
            return graphic < data.Length ? data[graphic] : default;
        }

        private bool InHalo(int x, int y) => x >= _bounds.X - 1 && x <= _bounds.Right && y >= _bounds.Y - 1 && y <= _bounds.Bottom;
        private static bool Moving(GameObject obj) => obj.Offset.X != 0 || obj.Offset.Y != 0 || obj.Offset.Z != 0;
        private void Add(Source source)
        {
            if (_sources.Count >= MaxSourceRecords) { _recordLimit = true; return; }
            if (source.Graphic >= Client.Game.UO.FileManager.TileData.StaticData.Length)
            {
                _builder.MarkUnknown(source.X, source.Y, PhysicalUnknownReason.InvalidSource);
                return;
            }
            Hash((uint)source.X | ((ulong)(uint)source.Y << 32));
            Hash((uint)source.Z | ((ulong)source.Graphic << 32));
            Hash((ulong)source.Owner.Kind); Hash(source.Owner.Identity); Hash(source.Owner.Component);
            Hash((ulong)source.Tile.Flags); Hash(source.Tile.Height);
            Hash(source.Moving ? 1UL : 0UL);
            // Every native record still counts against the shared visit limit,
            // and contributes to the same fingerprint, including outside cells.
            if (!InHalo(source.X, source.Y)) return;
            _sources.Add(source);
            if (source.Tile.IsRoof && !source.Moving)
            {
                if (!_roofs.TryGetValue((source.X, source.Y), out List<Source> roofs))
                    _roofs[(source.X, source.Y)] = roofs = new List<Source>();
                roofs.Add(source);
            }
        }

        private void EmitTerrainRow(int y, LandTiles[] tiles)
        {
            for (int x = _bounds.X; x < _bounds.Right; x++)
            {
                if (!TryGetGround(x, y, out Ground top) || top.Graphic <= 2 || top.Graphic >= tiles.Length)
                { _builder.MarkUnknown(x, y, PhysicalUnknownReason.MissingNativeBlock); continue; }
                var tile = tiles[top.Graphic];
                bool stretched = !(tile.TexID == 0 && tile.IsWet) &&
                    Client.Game.UO.FileManager.Texmaps.File.GetValidRefEntry(tile.TexID).Length > 0;
                Ground right = top, left = top, bottom = top;
                if (stretched && (!TryGetGround(x + 1, y, out right) || !TryGetGround(x, y + 1, out left) ||
                    !TryGetGround(x + 1, y + 1, out bottom)))
                { _builder.MarkUnknown(x, y, PhysicalUnknownReason.Boundary); continue; }
                var owner = new PhysicalOwnerKey(PhysicalSourceKind.Land, (uint)x | ((ulong)(uint)y << 32));
                var material = tile.IsWet ? PhysicalMaterial.Receiver : PhysicalMaterial.Terrain;
                N3 a = new(x, y, top.Z), b = new(x + 1, y, right.Z), c = new(x + 1, y + 1, bottom.Z), d = new(x, y + 1, left.Z);
                // ChunkMesh maps 0/1/2/3 to top/right/left/bottom; MeshLayer emits
                // 0,1,2 + 1,3,2. Match that actual rendered diagonal (right-left).
                // Land.AverageZ's opposite-corner choice is a movement rule instead.
                Quad(b, c, d, a, owner, material, PhysicalProvenance.NativeTerrain, top.Graphic);
                Hash((ulong)tile.Flags); Hash(tile.TexID);
            }
        }

        private void EmitStructure(Source source)
        {
            var tile = source.Tile;
            if (tile.IsWet || tile.IsFoliage) { _excluded++; return; }
            // A nonstructural emitting prop is decoration in this structure-only
            // contract, even if movement flags make its tiny base impassable.
            // Do not invent a solid volume for a candelabra, or mark its entire
            // source cell unknown and thereby prevent every finite lamp receipt.
            // Other unknown structures sharing this cell retain their own flags.
            if (tile.IsLight && !tile.IsWall && !tile.IsRoof && !tile.IsDoor && !tile.IsWindow
                && !tile.IsSurface && !tile.IsBridge && !tile.IsNoShoot) { _excluded++; return; }
            bool structural = RequiresStructuralClassification(tile.Flags);
            if (!structural) { _excluded++; return; }
            if (source.Moving) { Unknown(source, PhysicalUnknownReason.UnsupportedStructure); return; }
            if (tile.IsAnimated) { Unknown(source, PhysicalUnknownReason.UnsupportedStructure); return; }
            // An arrow slit is flagged Window but is solid masonry: it goes on to the
            // art-qualified wall recipe (and stays unknown if its art fails it).
            bool slit = tile.IsWindow && !LightOpenings.TransmitsLight(source.Graphic, true);
            if (slit) Hash(source.Graphic);
            // Labs: the wall around a window casts; only its opening stays clear.
            if (LightOpenings.WindowWallsCast && tile.IsWindow && !slit && tile.IsWall && tile.Height > 0
                && EmitWindowWall(source)) return;
            if ((tile.IsWindow && !slit) || tile.IsTransparent || tile.IsTranslucent)
            { Unknown(source, PhysicalUnknownReason.OpticalOpening); return; }
            if (tile.IsRoof)
            {
                if (!TryRoofCorner(source, 1, 0, out int east) || !TryRoofCorner(source, 0, 1, out int south) ||
                    !TryRoofCorner(source, 1, 1, out int southeast))
                { if (!RoofLid(source)) Unknown(source, PhysicalUnknownReason.UnsupportedRoof); return; }
                if (southeast != east + south - source.Z ||
                    !PhysicalReceiverRecipe.FitRoof(source.Graphic, east - source.Z, south - source.Z).Qualified)
                { if (!RoofLid(source)) Unknown(source, PhysicalUnknownReason.UnsupportedRoof); return; }
                // Four native corner samples; no art-lift twin or synthetic gable is admitted.
                Quad(new(source.X, source.Y, source.Z), new(source.X + 1, source.Y, east),
                    new(source.X + 1, source.Y + 1, southeast), new(source.X, source.Y + 1, south),
                    source.Owner, PhysicalMaterial.OpaqueStructure, PhysicalProvenance.NeighbourRoof, source.Graphic);
                return;
            }
            if (IsChimney(in tile))
            {
                EmitChimney(source);
                return;
            }
            if (tile.IsWall || tile.IsDoor)
            {
                PhysicalArtRecipe art = Recipe(source.Graphic);
                if (tile.Height == 0 || art.Faces.Count == 0)
                { Unknown(source, PhysicalUnknownReason.UnsupportedWall); return; }
                bool emitted = EmitWallFace(source, art, art.Faces.First);
                if (art.Faces.Count == 2) emitted &= EmitWallFace(source, art, art.Faces.Second);
                // Labs: a door leaf whose art is not a full wall face still casts where it is drawn.
                if (!emitted && LightOpenings.WindowWallsCast && tile.IsDoor && art.Faces.Count >= 1
                    && PhysicalReceiverRecipe.WallSpan(art, art.Faces.First, out float dlo, out float dhi))
                {
                    WallFaces.Face f = art.Faces.First;
                    N3 a = f.AlongX ? new(source.X + dlo, source.Y + f.Offset, source.Z) : new(source.X + f.Offset, source.Y + dlo, source.Z);
                    N3 b = f.AlongX ? new(source.X + dhi, source.Y + f.Offset, source.Z) : new(source.X + f.Offset, source.Y + dhi, source.Z);
                    Hash(4);
                    Quad(a, b, b + new N3(0, 0, tile.Height), a + new N3(0, 0, tile.Height), source.Owner,
                        PhysicalMaterial.OpaqueStructure & ~PhysicalMaterial.Receiver, PhysicalProvenance.ArtQualifiedWall, source.Graphic);
                    emitted = true;
                }
                if (!emitted) Unknown(source, PhysicalUnknownReason.OpticalOpening);
                return;
            }
            if (tile.IsSurface && tile.Height <= 4 && !tile.IsBridge)
            {
                PhysicalArtRecipe art = Recipe(source.Graphic);
                float z = source.Z + tile.Height;
                if (!art.FullFloor(tile.Height)) { Unknown(source, PhysicalUnknownReason.UnsupportedStructure); return; }
                // Ground-level paving/floors must not block local carried lights across adjacent terrain;
                // upper-storey floors keep BlocksLocalLight to isolate rooms/storeys.
                bool groundLevel = TryGetGround(source.X, source.Y, out Ground g) && Math.Abs(z - g.Z) <= 4f;
                var floorMat = groundLevel
                    ? (PhysicalMaterial.BlocksSun | PhysicalMaterial.BlocksWeather | PhysicalMaterial.Receiver)
                    : PhysicalMaterial.OpaqueStructure;
                Quad(new(source.X, source.Y, z), new(source.X + 1, source.Y, z),
                    new(source.X + 1, source.Y + 1, z), new(source.X, source.Y + 1, z),
                    source.Owner, floorMat, PhysicalProvenance.NativeFloor, source.Graphic);
                return;
            }
            Unknown(source, PhysicalUnknownReason.UnsupportedStructure);
        }

        private bool TryRoofCorner(Source source, int dx, int dy, out int z)
        {
            z = source.Z;
            if (!_roofs.TryGetValue((source.X + dx, source.Y + dy), out List<Source> neighbours)) return false;
            int matches = 0;
            foreach (Source neighbour in neighbours)
            {
                // Nearby stacked surfaces are ambiguous even if one is a slightly better fit.
                if (Math.Abs(neighbour.Z - source.Z) > 6) continue;
                if (matches > 0 && z != neighbour.Z) return false;
                z = neighbour.Z;
                matches++;
            }
            return matches > 0;
        }

        private static bool IsChimney(in StaticTiles tile)
            => tile.Height > 0 && tile.Name != null && tile.Name.Contains("chimney", StringComparison.OrdinalIgnoreCase);

        private void EmitChimney(Source source)
        {
            // Anchor the chimney caster down to the supporting sloped roof beneath it
            // so rays passing under elevated hearth-top Z values do not leave a gap.
            // Prefer an exact same-tile supporting roof before checking cardinal neighbors.
            int? bestRoofZ = null;
            if (_roofs.TryGetValue((source.X, source.Y), out List<Source> sameTileRoofs))
            {
                foreach (Source r in sameTileRoofs)
                {
                    if (r.Z <= source.Z && source.Z - r.Z <= 16 && (!bestRoofZ.HasValue || r.Z > bestRoofZ.Value))
                        bestRoofZ = r.Z;
                }
            }
            if (!bestRoofZ.HasValue)
            {
                for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    if ((dx == 0 && dy == 0) || (dx != 0 && dy != 0)) continue;
                    if (!_roofs.TryGetValue((source.X + dx, source.Y + dy), out List<Source> list)) continue;
                    foreach (Source r in list)
                    {
                        if (r.Z <= source.Z && source.Z - r.Z <= 16 && (!bestRoofZ.HasValue || r.Z > bestRoofZ.Value))
                            bestRoofZ = r.Z;
                    }
                }
            }

            float baseZ = bestRoofZ ?? source.Z;
            float topZ = source.Z + source.Tile.Height;
            const float lo = 0.15f, hi = 0.85f;
            N3 p00 = new(source.X + lo, source.Y + lo, baseZ);
            N3 p10 = new(source.X + hi, source.Y + lo, baseZ);
            N3 p11 = new(source.X + hi, source.Y + hi, baseZ);
            N3 p01 = new(source.X + lo, source.Y + hi, baseZ);
            N3 dz = new(0, 0, topZ - baseZ);
            Quad(p00, p10, p10 + dz, p00 + dz, source.Owner, PhysicalMaterial.OpaqueStructure, PhysicalProvenance.ArtQualifiedWall, source.Graphic);
            Quad(p10, p11, p11 + dz, p10 + dz, source.Owner, PhysicalMaterial.OpaqueStructure, PhysicalProvenance.ArtQualifiedWall, source.Graphic);
            Quad(p11, p01, p01 + dz, p11 + dz, source.Owner, PhysicalMaterial.OpaqueStructure, PhysicalProvenance.ArtQualifiedWall, source.Graphic);
            Quad(p01, p00, p00 + dz, p01 + dz, source.Owner, PhysicalMaterial.OpaqueStructure, PhysicalProvenance.ArtQualifiedWall, source.Graphic);
        }

        private bool EmitWallFace(Source source, PhysicalArtRecipe art, WallFaces.Face face)
        {
            // Recover the actual face endpoints from the fitted art-column interval, rather
            // than silently extending a short post or half-wall across the complete tile.
            if (!PhysicalReceiverRecipe.WallSpan(art, face, out float lo, out float hi)
                || !art.FullWall(face, lo, hi, source.Tile.Height)) return false;
            N3 a = face.AlongX ? new(source.X + lo, source.Y + face.Offset, source.Z) : new(source.X + face.Offset, source.Y + lo, source.Z);
            N3 b = face.AlongX ? new(source.X + hi, source.Y + face.Offset, source.Z) : new(source.X + face.Offset, source.Y + hi, source.Z);
            Quad(a, b, b + new N3(0, 0, source.Tile.Height), a + new N3(0, 0, source.Tile.Height),
                source.Owner, PhysicalMaterial.OpaqueStructure, PhysicalProvenance.ArtQualifiedWall, source.Graphic);
            return true;
        }

        // One wall face with a rectangular opening: sill, head and two jambs. The piece
        // stays unknown (as before) when its art does not fit one full wall face.
        private bool EmitWindowWall(Source source)
        {
            PhysicalArtRecipe art = Recipe(source.Graphic);
            if (art.Faces.Count != 1) return false;
            WallFaces.Face face = art.Faces.First;
            float height = source.Tile.Height;
            if (!PhysicalReceiverRecipe.WallSpan(art, face, out float lo, out float hi)
                || !art.WindowFrame(face, lo, hi, height, out float a0, out float a1, out float z0, out float z1)) return false;
            Hash(2); Hash(source.Graphic);
            void Part(float from, float to, float bottom, float top)
            {
                if (to - from < .02f || top - bottom < .25f) return;
                N3 a = face.AlongX ? new(source.X + from, source.Y + face.Offset, source.Z + bottom) : new(source.X + face.Offset, source.Y + from, source.Z + bottom);
                N3 b = face.AlongX ? new(source.X + to, source.Y + face.Offset, source.Z + bottom) : new(source.X + face.Offset, source.Y + to, source.Z + bottom);
                Quad(a, b, b + new N3(0, 0, top - bottom), a + new N3(0, 0, top - bottom),
                    source.Owner, PhysicalMaterial.OpaqueStructure, PhysicalProvenance.ArtQualifiedWall, source.Graphic);
            }
            Part(lo, hi, 0, z0); Part(lo, hi, z1, height); Part(lo, a0, z0, z1); Part(a1, hi, z0, z1);
            return true;
        }

        // Labs (window walls cast): a roof piece the slope recipe cannot place still keeps
        // the sun and the lamps of the storey below under it, as a flat lid at its base.
        private bool RoofLid(Source source)
        {
            if (!LightOpenings.WindowWallsCast) return false;
            Hash(3);
            Quad(new(source.X, source.Y, source.Z), new(source.X + 1, source.Y, source.Z),
                new(source.X + 1, source.Y + 1, source.Z), new(source.X, source.Y + 1, source.Z),
                source.Owner, PhysicalMaterial.OpaqueStructure & ~PhysicalMaterial.Receiver,
                PhysicalProvenance.NeighbourRoof, source.Graphic);
            // Stepped lids leave risers open to a slanted sun: close them with a skirt.
            const float Skirt = 6;
            var material = PhysicalMaterial.BlocksSun;
            for (int side = 0; side < 4; side++)
            {
                N3 a = side switch { 0 => new(source.X, source.Y, source.Z), 1 => new(source.X + 1, source.Y, source.Z),
                    2 => new(source.X + 1, source.Y + 1, source.Z), _ => new(source.X, source.Y + 1, source.Z) };
                N3 b = side switch { 0 => new(source.X + 1, source.Y, source.Z), 1 => new(source.X + 1, source.Y + 1, source.Z),
                    2 => new(source.X, source.Y + 1, source.Z), _ => new(source.X, source.Y, source.Z) };
                Quad(a - new N3(0, 0, Skirt), b - new N3(0, 0, Skirt), b, a, source.Owner, material,
                    PhysicalProvenance.NeighbourRoof, source.Graphic);
            }
            return true;
        }

        private PhysicalArtRecipe Recipe(ushort graphic)
        {
            if (_art.TryGetValue(graphic, out PhysicalArtRecipe recipe)) return recipe;
            recipe = PhysicalArtRecipe.For(graphic);
            _art[graphic] = recipe;
            Hash(graphic); Hash((uint)recipe.Width | ((ulong)(uint)recipe.Height << 32));
            Hash(recipe.CoverageFingerprint);
            return recipe;
        }

        private void Unknown(Source source, PhysicalUnknownReason reason)
        {
            _unsupported++;
            _builder.MarkUnknown(source.X, source.Y, reason);
        }

        private void Quad(N3 a, N3 b, N3 c, N3 d, PhysicalOwnerKey owner,
            PhysicalMaterial material, PhysicalProvenance provenance, ushort graphic)
        {
            _builder.AddTriangle(new PhysicalTriangle(a, b, c, owner, material, provenance, graphic));
            _builder.AddTriangle(new PhysicalTriangle(a, c, d, owner, material, provenance, graphic));
        }

        private void MarkBlock(int bx, int by, PhysicalUnknownReason reason)
        {
            for (int y = by * 8; y < by * 8 + 8; y++)
            for (int x = bx * 8; x < bx * 8 + 8; x++) _builder.MarkUnknown(x, y, reason);
        }

        private void ForCells(Action<int, int> visit)
        {
            for (int y = _bounds.Y; y < _bounds.Bottom; y++)
            for (int x = _bounds.X; x < _bounds.Right; x++) visit(x, y);
        }

        private void Hash(ulong value)
        {
            // Deterministic effective-record receipt; never a path-based installation identity.
            for (int i = 0; i < 8; i++) { _fingerprint ^= (byte)value; _fingerprint *= 1099511628211UL; value >>= 8; }
        }

        internal PhysicalWorldSnapshot SealSynthetic(ReadOnlySpan<SyntheticStatic> statics)
        {
            ForCells((x, y) => _builder.MarkComplete(x, y));
            ulong ownerId = 1;
            foreach (ref readonly var s in statics)
            {
                var src = new Source(s.X, s.Y, s.Z, s.Graphic,
                    new PhysicalOwnerKey(PhysicalSourceKind.MapStatic, ownerId++), s.Tile);
                if (s.Tile.IsRoof)
                {
                    if (!_roofs.TryGetValue((s.X, s.Y), out var list))
                        _roofs[(s.X, s.Y)] = list = new();
                    list.Add(src);
                }
                else
                {
                    _sources.Add(src);
                }
            }
            foreach (Source src in _sources)
                EmitStructure(src);
            return _builder.Seal();
        }
    }

}
