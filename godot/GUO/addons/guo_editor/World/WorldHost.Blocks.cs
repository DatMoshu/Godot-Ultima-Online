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
    }

    private ConditionalWeakTable<Chunk, BlockRecord> _blocks = new();
    private readonly HashSet<ushort> _animatedArt = new();
    private int _blocksSeen;
    private bool _waterInView;
    private int _switches;
    private int _themesSeen;
    private ulong _nextCleanup;
    private bool _freeingBehind;  // the last pass freed all it may: there is more
    internal const int FreeAtOnce = 6;
    /// <summary>Blocks freed since the world started, and the most one pass freed (the checks).</summary>
    internal long FreedBlocks { get; private set; }
    internal long FreedMostAtOnce { get; private set; }
    private long _syncedMap = -1;
    private int _syncedSwitches;
    private ulong _syncedAt;
    private uint _lastDrawTicks;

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
        // Themes change art and graphics without touching the blocks' contents: draw again, the switches again.
        if (_themesSeen != ThemeManager.Revision)
        {
            _themesSeen = ThemeManager.Revision;
            _switches++;
            changed = true;
        }

        // Walking every loaded block costs in every frame: only when a block came or went, a switch changed or an edit or
        // object asked for a redraw, and four times a second for whatever else touches a block.
        ulong now = Godot.Time.GetTicksMsec();
        if (!changed && !_changed && Map.CoverTableVersion == _syncedMap && _switches == _syncedSwitches && now - _syncedAt < 250)
        {
            return false;
        }

        (_syncedMap, _syncedSwitches, _syncedAt) = (Map.CoverTableVersion, _switches, now);

        int count = 0;
        foreach (Chunk chunk in world.Map.GetUsedChunks())
        {
            if (chunk == null || chunk.IsDestroyed)
            {
                continue;
            }

            count++;
            bool known = _blocks.TryGetValue(chunk, out BlockRecord record);
            if (known && record.Version == chunk.ObjectsVersion && record.Switches == _switches)
            {
                continue;
            }

            if (!known)
            {
                _blocks.Add(chunk, record = new BlockRecord());
            }

            bool content = !known || record.Version != chunk.ObjectsVersion;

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
        }

        if (changed || count != _blocksSeen)
        {
            _blocksSeen = count;
            CollectAnimated(world);
        }

        return changed;
    }

    // What in a block can move on its own: animated art, and water (a water style or the water wobble draws it anew each frame).
    private static void Survey(Chunk chunk, BlockRecord record)
    {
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

    private void CollectAnimated(World world)
    {
        _animatedArt.Clear();
        _waterInView = false;
        foreach (Chunk chunk in world.Map.GetUsedChunks())
        {
            if (chunk == null || chunk.IsDestroyed || !_blocks.TryGetValue(chunk, out BlockRecord record))
            {
                continue;
            }

            _waterInView |= record.Water;
            if (record.Animated != null)
            {
                _animatedArt.UnionWith(record.Animated);
            }
        }
    }

    /// <summary>
    /// Frees the blocks no draw has used for a while, a few at a time: a pass twice a second, and while a pass finds more than
    /// it may free, one in every frame, so that a backlog after fast panning neither lasts nor makes a hitch.
    /// "A while" never reaches back past the last draw, so a view that rests keeps what it shows. Blocks holding anything but
    /// land and statics (the stand-in player, placed multis, shard objects, live mobiles) are kept, as the game keeps them;
    /// edits live in the world project, and a freed block reads them again from there when the view returns.
    /// </summary>
    private void FreeOldBlocks()
    {
        ulong now = Godot.Time.GetTicksMsec();
        Map map = World?.Map;
        if ((!_freeingBehind && now < _nextCleanup) || map == null || _lastDrawTicks == 0)
        {
            return;
        }

        _nextCleanup = now + 500;
        uint ticks = GUO.Time.Ticks;
        GUO.Time.Ticks = (uint)Math.Min(now, (ulong)_lastDrawTicks + Constants.CLEAR_TEXTURES_DELAY);
        try
        {
            long before = Map.CoverTableVersion; // counts each block freed
            map.ClearUnusedBlocks(FreeAtOnce);
            long freed = Map.CoverTableVersion - before;
            FreedBlocks += freed;
            FreedMostAtOnce = Math.Max(FreedMostAtOnce, freed);
            _freeingBehind = freed >= FreeAtOnce;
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
