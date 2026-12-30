#if TOOLS
namespace GUO.Editor;

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using GUO.Game;
using GUO.Game.GameObjects;
using GUO.Game.Managers;
using GUO.Game.Map;
using GUO.Renderer.Water;

/// <summary>
/// The loaded map blocks. The layer switches and heights are applied to a block once, when it is loaded or rebuilt and when a
/// switch changes, not to every object of every loaded block in every frame; and blocks the view has left are freed, as the
/// game's own scene frees them (<c>GameScene.Update</c>, which the editor never runs).
/// </summary>
internal sealed partial class WorldHost
{
    // What the editor last did with a loaded block. Weak: a freed block takes its record with it, and a pooled one that
    // Load fills again has a new ObjectsVersion.
    private sealed class BlockRecord
    {
        public int Version;        // Chunk.ObjectsVersion at the last look
        public int Switches;       // _switches when its flags were last applied
        public bool Filtered;      // the switches, away from their defaults, were applied to it
        public ushort[] Animated;  // graphics of its animated art, or null
        public bool Water;         // holds wet land or water statics
        public int Graphics;       // _graphics when Animated and Water were read
    }

    private ConditionalWeakTable<Chunk, BlockRecord> _blocks = new();
    private readonly HashSet<ushort> _animatedArt = new();
    private bool _freedSinceWalk;
    private bool _waterInView;
    private int _switches;
    private int _graphics; // moves on when objects may show other art than they did (themes, seasons, replaced art)
    private (int Revision, int Reapplied) _themesSeen;
    private ulong _nextCleanup;
    private int _tooMany;         // loaded blocks above KeepBlocks, still to free
    internal const int FreeAtOnce = 8;
    /// <summary>Blocks freed since the world started, and the most one pass freed (the checks).</summary>
    internal long FreedBlocks { get; private set; }
    internal long FreedMostAtOnce { get; private set; }
    private long _syncedMap = -1;
    private int _syncedSwitches;
    private ulong _syncedAt;
    private uint _lastDrawTicks;
    private bool _anyFiltered; // some block may still carry flags the switches gave it

    /// <summary>Times the loaded blocks were gone through for the switches (for the checks).</summary>
    internal long BlockSyncs { get; private set; }

    private bool SwitchesAtDefault => _showLand && _showStatics && _showMultis && !_ghostRoofs && _minVisibleZ == -128 && _maxVisibleZ == 127;

    /// <summary>
    /// Brings every block that was loaded or rebuilt since the last call in line with the switches, and every loaded block once
    /// after a switch changed. Only writes, and marks a mesh dirty, where a flag differs. True when the picture may differ.
    /// </summary>
    private bool SyncBlocks()
    {
        World world = World;
        if (world?.Map == null)
        {
            return false;
        }

        bool filter = !SwitchesAtDefault;
        bool changed = false;
        // Themes change art and graphics and bring the game's own flags back, without touching the blocks' contents, also in the
        // first world frame: draw again, the switches again.
        if (_themesSeen != (ThemeManager.Revision, ThemeManager.Reapplied))
        {
            _themesSeen = (ThemeManager.Revision, ThemeManager.Reapplied);
            _switches++;
            _graphics++; // another graphic may move, or be water
            changed = true;
        }

        // Going through every loaded block took a third of the frame after a long tour. It is for the switches, while one is
        // away from its default or was, and for what moves by itself, while animation is on.
        bool forSwitches = filter || _anyFiltered;
        if (!forSwitches && !_animate) return changed;

        // And then only when there may be something to find: a block came (not through the loader or the freeing, which keep
        // the count in step), a switch changed, a redraw was asked for. Four times a second while filtering, for whatever
        // else touches a block; every two seconds after freeing, to forget what moved there.
        ulong now = Godot.Time.GetTicksMsec();
        bool news = changed || _changed || _switches != _syncedSwitches || Map.CoverTableVersion != _syncedMap;
        if (!news && !(forSwitches && now - _syncedAt >= 250) && !(_freedSinceWalk && now - _syncedAt >= 2000))
        {
            return false;
        }

        (_syncedMap, _syncedSwitches, _syncedAt, _freedSinceWalk) = (Map.CoverTableVersion, _switches, now, false);
        if (forSwitches) BlockSyncs++;
        _anyFiltered = filter;
        _animatedArt.Clear();
        _waterInView = false;

        foreach (Chunk chunk in world.Map.GetUsedChunks())
        {
            if (chunk == null || chunk.IsDestroyed)
            {
                continue;
            }

            bool known = _blocks.TryGetValue(chunk, out BlockRecord record);
            if (known && record.Version == chunk.ObjectsVersion && record.Switches == _switches)
            {
                Collect(record);
                continue;
            }

            if (!known)
            {
                _blocks.Add(chunk, record = new BlockRecord());
            }

            bool content = !known || record.Version != chunk.ObjectsVersion || record.Graphics != _graphics;

            // At their defaults the switches leave the game's own flags alone (splats hide art with them), except to bring
            // back a block they were applied to before.
            if (filter || record.Filtered)
            {
                if (Filter(world, chunk))
                {
                    chunk.Mesh.IsDirty = true;
                    changed = true;
                }

                record.Filtered = filter;
            }

            if (content)
            {
                Survey(chunk, record);
                changed = true;
            }

            record.Version = chunk.ObjectsVersion;
            record.Switches = _switches;
            Collect(record);
        }

        return changed;
    }

    // Set by a block that arrived, taken by the next look for a roof over the centre.
    private bool _arrived;

    /// <summary>
    /// Every block the map loads comes through here (Map.Arrived), whoever asked for it: the loader, the draw's own walk, a
    /// jump, the stand-in player's cell, a live object. Before anything can draw or pick it, it is fully opaque and as the
    /// switches say.
    /// </summary>
    private void Arrive(Map map, Chunk chunk)
    {
        World world = World;
        if (world == null || !ReferenceEquals(map, world.Map) || chunk.IsDestroyed)
        {
            return;
        }

        ShowAtOnce(chunk);
        BlockRecord record = _blocks.GetValue(chunk, static _ => new BlockRecord());
        record.Version = -1; // still to be looked at, by the loader (Notice) or the next walk
        record.Filtered = !SwitchesAtDefault;
        if (record.Filtered)
        {
            Filter(world, chunk);
            _anyFiltered = true;
        }

        _arrived = true;
    }

    // A block the loader just brought in, with nothing filtered: looked at here, so it needs no walk.
    private void Notice(Chunk chunk)
    {
        if (!_blocks.TryGetValue(chunk, out BlockRecord record))
        {
            _blocks.Add(chunk, record = new BlockRecord());
        }
        else if (record.Version == chunk.ObjectsVersion && record.Graphics == _graphics)
        {
            Collect(record);
            return;
        }

        Survey(chunk, record);
        record.Version = chunk.ObjectsVersion;
        record.Switches = _switches;
        record.Filtered = false;
        Collect(record);
        _syncedMap = Map.CoverTableVersion;
    }

    private void Collect(BlockRecord record)
    {
        _waterInView |= record.Water;
        if (record.Animated != null) _animatedArt.UnionWith(record.Animated);
    }

    // What in a block can move on its own: animated art, and water (a water style or the water wobble draws it anew each frame).
    private void Survey(Chunk chunk, BlockRecord record)
    {
        record.Graphics = _graphics;
        List<ushort> animated = null;
        record.Water = false;
        for (int x = 0; x < 8; x++)
        {
            for (int y = 0; y < 8; y++)
            {
                for (GameObject o = chunk.GetHeadObject(x, y); o != null; o = o.TNext)
                {
                    bool moves = false;
                    switch (o)
                    {
                        case Land land:
                            record.Water |= land.TileData.IsWet;
                            continue;
                        case Static s:
                            moves = s.ItemData.IsAnimated;
                            record.Water |= WaterRender.IsWaterStatic(s.Graphic);
                            break;
                        case Multi m:
                            moves = m.ItemData.IsAnimated;
                            break;
                        case Item item when !item.IsMulti:
                            moves = item.ItemData.IsAnimated;
                            break;
                    }

                    if (moves)
                    {
                        animated ??= new List<ushort>();
                        if (!animated.Contains(o.Graphic)) animated.Add(o.Graphic);
                    }
                }
            }
        }

        record.Animated = animated?.ToArray();
    }

    /// <summary>
    /// How many blocks stay loaded, those the view has left included, so that going back to a place shows it at once: about
    /// ten views at zoom 1.0. A block takes some 45 KB. Beyond that the blocks loaded first go first.
    /// </summary>
    internal int KeepBlocks { get; set; } = 2500;

    /// <summary>
    /// Above <see cref="KeepBlocks"/>, frees the blocks no draw has used for a while. The loaded blocks are counted twice a
    /// second; what is too many goes a few in every frame, so that a backlog after fast panning neither lasts nor makes a hitch.
    /// "A while" never reaches back past the last draw, so a view that rests keeps what it shows. Blocks holding anything but
    /// land and statics (the stand-in player, placed multis, shard objects, live mobiles) are kept, as the game keeps them;
    /// edits live in the world project, and a freed block reads them again from there when the view returns.
    /// </summary>
    private void FreeOldBlocks()
    {
        ulong now = Godot.Time.GetTicksMsec();
        Map map = World?.Map;
        if (map == null || _lastDrawTicks == 0)
        {
            return;
        }

        if (now >= _nextCleanup)
        {
            _nextCleanup = now + 500;
            _tooMany = -KeepBlocks;
            foreach (Chunk _ in map.GetUsedChunks())
            {
                _tooMany++;
            }
        }

        int most = Math.Min(FreeAtOnce, _tooMany);
        if (most <= 0)
        {
            return;
        }

        uint ticks = GUO.Time.Ticks;
        GUO.Time.Ticks = (uint)Math.Min(now, (ulong)_lastDrawTicks + Constants.CLEAR_TEXTURES_DELAY);
        try
        {
            long before = Map.CoverTableVersion; // one up for every block freed
            bool inStep = before == _syncedMap;
            map.ClearUnusedBlocks(most);
            long freed = Map.CoverTableVersion - before;
            FreedBlocks += freed;
            FreedMostAtOnce = Math.Max(FreedMostAtOnce, freed);
            // Fewer than it might: the others were used a moment ago. The next count looks again.
            _tooMany = freed < most ? 0 : _tooMany - (int)freed;
            // A freed block brings nothing to look at; what it moved is dropped at the next walk.
            if (inStep) _syncedMap = Map.CoverTableVersion;
            _freedSinceWalk |= freed > 0;
        }
        finally
        {
            GUO.Time.Ticks = ticks;
        }
    }

    // The value when shown is what the game itself assigns: Land.cs (graphic > 2), Static.cs and Multi.cs (CanBeDrawn).
    private bool Filter(World world, Chunk chunk)
    {
        bool dirty = false;
        for (int x = 0; x < 8; x++)
        {
            for (int y = 0; y < 8; y++)
            {
                for (GameObject o = chunk.GetHeadObject(x, y); o != null; o = o.TNext)
                {
                    bool want;
                    switch (o)
                    {
                        case Land:
                            want = _showLand && o.Graphic > 2;
                            break;
                        case Static:
                            want = _showStatics && GameObject.CanBeDrawn(world, o.Graphic);
                            break;
                        case Multi:
                            want = _showMultis && GameObject.CanBeDrawn(world, o.Graphic);
                            break;
                        default:
                            continue;
                    }

                    want &= o.Z >= _minVisibleZ && o.Z <= _maxVisibleZ;
                    if (_ghostRoofs && o is Static roof && roof.ItemData.IsRoof) want = false;
                    if (o.AllowedToDraw != want)
                    {
                        o.AllowedToDraw = want;
                        dirty = true;
                    }
                }
            }
        }

        return dirty;
    }
}
#endif
