// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Godot;
using GUO.Game.Data;
using GUO.Game.GameObjects;
using GUO.Game.Managers;
using GUO.Game.Map;

namespace GUO.Renderer.Uohd;

// Which tiles the walk in GatherChunks has to look at. Thousands of objects are in view, and reading them all takes most
// of a frame, though nearly all of them are ground and statics that stay as they are. Nothing about those changes until
// something joins or leaves their tile, or one of the values in TileRules does. So a tile that holds nothing else is
// skipped, and what the last walk found there still counts. People, items, houses, effects, lights, animated art and
// whatever has a text over it are looked at in every frame.
//
// GUO_UOHD_REUSE=0 looks at every tile in every frame. GUO_UOHD_REUSE=check does so too, and reports each tile that would
// have been skipped although it changed.
internal sealed partial class WorldView
{
    private static readonly string TileReuse = System.Environment.GetEnvironmentVariable("GUO_UOHD_REUSE");

    /// <summary>What decides, apart from the objects, what the walk makes of a tile.</summary>
    private readonly record struct TileRules(int MaxZ, int MaxGround, bool HideRoofs, bool Ghost, bool HideVegetation, bool Stumps,
        Season Season, int Themes);

    /// <summary>What the last walk over a chunk found: where each tile's entries start, and which tiles may change by themselves.</summary>
    private sealed class TileRecord
    {
        internal int Rules, Objects;
        internal ulong Watched;
        internal readonly int[] Starts = new int[65];
    }

    private readonly int[] _starts = new int[65];           // where each tile's entries start in _scratch
    private readonly int[] _asides = new int[65];           // for the check: the lamps and texts found before each tile
    private List<Entry> _merged = new();
    private TileRules _rules;
    private int _rulesNumber;
    private bool _reuseTiles;
    private ulong _walked, _expected, _watched;             // a bit per tile, (x << 3) | y
    private int _objectsVersion;
    private long _tilesChecked;
    private int _tilesWrong;

    private void SettleTiles(in TileRules rules, bool possible)
    {
        if (rules != _rules) (_rules, _rulesNumber) = (rules, _rulesNumber + 1);
        _reuseTiles = possible && TileReuse != "0";
        (_unseenSince, _followSince, _unseenLeft) = (0, 0, false);
        if (TileReuse == "check" && _frame % 600 == 0)
            GD.Print($"[UOHD] Reuse check: {_tilesChecked} tiles compared, {_tilesWrong} changed unnoticed.");
    }

    private void BeginTiles(Chunk chunk, Batch batch, ulong structure)
    {
        _scratch.Clear();
        _watched = 0;
        _objectsVersion = chunk.ObjectsVersion;
        _walked = _reuseTiles && batch.Tiles is { } last && last.Rules == _rulesNumber && last.Objects == _objectsVersion
            && batch.Structure == structure ? last.Watched : ulong.MaxValue;
        _expected = _walked;
        if (TileReuse == "check") _walked = ulong.MaxValue;
    }

    private GameObject FirstOn(Chunk chunk, int x, int y)
    {
        int tile = x << 3 | y;
        _starts[tile] = _scratch.Count;
        _asides[tile] = _sources.Count + _speaking.Count;
        return (_walked >> tile & 1) != 0 ? chunk.GetHeadObject(x, y) : null;
    }

    private void Watch(int x, int y) => _watched |= 1UL << (x << 3 | y);

    /// <summary>
    ///     Whether the chunk has to be built again. _scratch holds all its entries then, also those of the tiles that
    ///     were skipped.
    /// </summary>
    private bool EndTiles(Chunk chunk, Batch batch, bool dirty, bool around)
    {
        _starts[64] = _scratch.Count;
        _asides[64] = _sources.Count + _speaking.Count;
        var last = batch.Tiles;
        if (last != null && _expected != ulong.MaxValue && TileReuse == "check") CheckTiles(chunk, batch);
        dirty |= last == null;
        for (int tile = 0; !dirty && tile < 64; tile++)
            dirty = (_walked >> tile & 1) != 0 && !SameTile(batch, tile);
        if (dirty && _walked != ulong.MaxValue)
        {
            _merged.Clear();
            for (int tile = 0; tile < 64; tile++)
            {
                bool walked = (_walked >> tile & 1) != 0;
                var (entries, starts) = walked ? (_scratch, _starts) : (batch.Entries, last.Starts);
                int start = _merged.Count;
                for (int i = starts[tile]; i < starts[tile + 1]; i++) _merged.Add(entries[i]);
                _starts[tile] = start;      // the next tile needs only what comes after this
            }
            _starts[64] = _merged.Count;
            (_scratch, _merged) = (_merged, _scratch);
        }
        if (dirty && (around && last != null && CanFollow(batch) || CanWait(chunk)))
        {
            if (last != null) last.Rules = -1;      // the next frame looks at every tile again, and comes back here
            return false;
        }
        last = batch.Tiles ??= new TileRecord();
        (last.Rules, last.Objects, last.Watched) = (_rulesNumber, _objectsVersion, _watched);
        if (dirty || _walked == ulong.MaxValue) _starts.CopyTo(last.Starts, 0);
        return dirty;
    }

    // Walking onto new ground asks for a whole row of chunks in one frame, and for the two rows before it once more,
    // because their roofs may go on there. That was a hitch every eight tiles. What lies outside the picture is built
    // over the next frames instead: at least one chunk in each, and more for as long as this takes. Not while the sun of
    // the world clock shines: shadows fall into the picture from far outside.
    private const double UnseenMilliseconds = 1;
    private long _unseenSince;
    private bool _unseenLeft;

    private bool CanWait(Chunk chunk)
    {
        if (_frame == 1 || _sun.Visible || InPicture(chunk)) return false;
        if (_unseenSince == 0) _unseenSince = Stopwatch.GetTimestamp();
        else if (Stopwatch.GetElapsedTime(_unseenSince).TotalMilliseconds >= UnseenMilliseconds) return _unseenLeft = true;
        return false;
    }

    // Downloaded models have several times the corners of shapes read from art. When a row of chunks joins, a shape arrives
    // or the player steps under a roof, dozens of chunks are due at once, and not for anything that happened in them. They
    // follow over the next frames and show what they did before until then.
    private const double FollowMilliseconds = 5;
    private long _followSince;

    private bool CanFollow(Batch batch)
    {
        if (_frame == 1 || WorldModels.Synchronous || _models?.HasLibrary != true) return false;
        foreach (ref readonly var entry in CollectionsMarshal.AsSpan(batch.Entries))
            if (entry.Owner.IsDestroyed) return false;      // the mouse must not find it
        if (_followSince == 0) _followSince = Stopwatch.GetTimestamp();
        else if (Stopwatch.GetElapsedTime(_followSince).TotalMilliseconds >= FollowMilliseconds) return _unseenLeft = true;
        return false;
    }

    // Whether anything in _scratch, the chunk's entries, can reach into the picture.
    private bool InPicture(Chunk chunk)
    {
        var data = Client.Game.UO.FileManager.TileData.StaticData;
        float low = float.MaxValue, high = float.MinValue;
        int side = 2;       // how many tiles art reaches past the one it stands on
        foreach (ref readonly var entry in CollectionsMarshal.AsSpan(_scratch))
        {
            float bottom = entry.At.Y, top = bottom;
            if (entry.Owner is Land land)
            {
                if (land.IsStretched)
                {
                    var (a, b, c, d) = (land.YOffsets.Top, land.YOffsets.Right, land.YOffsets.Left, land.YOffsets.Bottom);
                    (bottom, top) = (Math.Min(Math.Min(a, b), Math.Min(c, d)) * Height / 4, Math.Max(Math.Max(a, b), Math.Max(c, d)) * Height / 4);
                }
            }
            else
            {
                ref readonly var tile = ref data[entry.Id];
                bool tree = tile.IsFoliage;
                if (tree) side = 4;
                top += (tree ? 64 : tile.IsWall || tile.IsRoof || tile.IsSurface ? tile.Height + 6 : Math.Max(tile.Height + 6, 32)) * Height;
            }
            low = Math.Min(low, bottom);
            high = Math.Max(high, top);
        }
        if (low > high) return true;        // nothing there, nothing to wait for
        var view = _camera.Transform.AffineInverse() * _root.Transform;
        bool parallel = _mode != WorldProjection.Perspective;
        float half = parallel ? _camera.Size / 2 : MathF.Tan(Mathf.DegToRad(_camera.Fov) / 2), aspect = _viewport.Size.Aspect();
        int left = 0, right = 0, above = 0, below = 0;
        for (int i = 0; i < 8; i++)
        {
            var corner = view * new Vector3(chunk.X * 8 + ((i & 1) == 0 ? -side : 8 + side), (i & 2) == 0 ? low : high,
                chunk.Y * 8 + ((i & 4) == 0 ? -side : 8 + side));
            float y = parallel ? half : -corner.Z * half, x = y * aspect;
            if (corner.X < -x) left++;
            if (corner.X > x) right++;
            if (corner.Y > y) above++;
            if (corner.Y < -y) below++;
        }
        return left < 8 && right < 8 && above < 8 && below < 8;
    }

    private bool SameTile(Batch batch, int tile)
    {
        int now = _starts[tile], count = _starts[tile + 1] - now, then = batch.Tiles.Starts[tile];
        if (batch.Tiles.Starts[tile + 1] - then != count) return false;
        for (int i = 0; i < count; i++)
        {
            // A re-created entity can compare equal by serial. Picks must use the live instance.
            if (!ReferenceEquals(_scratch[now + i].Owner, batch.Entries[then + i].Owner) || _scratch[now + i] != batch.Entries[then + i]) return false;
        }
        return true;
    }

    private void CheckTiles(Chunk chunk, Batch batch)
    {
        for (int tile = 0; tile < 64; tile++)
        {
            if ((_expected >> tile & 1) != 0) continue;
            _tilesChecked++;
            if (SameTile(batch, tile) && _asides[tile] == _asides[tile + 1]) continue;
            if (_tilesWrong++ < 10)
                GD.PushWarning($"[UOHD] Reuse check: the tile {chunk.X * 8 + (tile >> 3)}, {chunk.Y * 8 + (tile & 7)} changed unnoticed.");
        }
    }
}
