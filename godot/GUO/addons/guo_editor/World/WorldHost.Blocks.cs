#if TOOLS
namespace GUO.Editor;

using System;
using System.Runtime.CompilerServices;
using GUO.Game;
using GUO.Game.GameObjects;
using GUO.Game.Managers;
using GUO.Game.Map;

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
    }

    private readonly ConditionalWeakTable<Chunk, BlockRecord> _blocks = new();
    private int _switches;
    private (int Revision, int Reapplied) _themesSeen;
    private ulong _nextCleanup;
    private uint _lastDrawTicks;
    private bool _anyFiltered; // some block may still carry flags the switches gave it

    /// <summary>Times the loaded blocks were gone through for the switches (for the checks).</summary>
    internal long BlockSyncs { get; private set; }

    private bool SwitchesAtDefault => _showLand && _showStatics && _showMultis && !_ghostRoofs && _minVisibleZ == -128 && _maxVisibleZ == 127;

    /// <summary>
    /// Brings every block that was loaded or rebuilt since the last call in line with the switches, and every loaded block once
    /// after a switch changed. Only writes, and marks a mesh dirty, where a flag differs.
    /// </summary>
    private void SyncBlocks()
    {
        World world = World;
        if (world?.Map == null)
        {
            return;
        }

        bool filter = !SwitchesAtDefault;
        // Everything is shown and no block was ever told otherwise: there is nothing to do, however many blocks are loaded.
        // Going through them all to find that out took a third of the frame after a long tour.
        if (!filter && !_anyFiltered)
        {
            return;
        }

        BlockSyncs++;
        _anyFiltered = filter;
        // Themes give objects other graphics and the game's own flags without touching the blocks' contents, also in the first
        // world frame: apply the switches again.
        if (_themesSeen != (ThemeManager.Revision, ThemeManager.Reapplied))
        {
            _themesSeen = (ThemeManager.Revision, ThemeManager.Reapplied);
            _switches++;
        }

        foreach (Chunk chunk in world.Map.GetUsedChunks())
        {
            if (chunk == null || chunk.IsDestroyed)
            {
                continue;
            }

            if (!_blocks.TryGetValue(chunk, out BlockRecord record))
            {
                _blocks.Add(chunk, record = new BlockRecord());
            }
            else if (record.Version == chunk.ObjectsVersion && record.Switches == _switches)
            {
                continue;
            }

            // At their defaults the switches leave the game's own flags alone (splats hide art with them), except to bring
            // back a block they were applied to before.
            if (filter || record.Filtered)
            {
                if (Filter(world, chunk))
                {
                    chunk.Mesh.IsDirty = true;
                }

                record.Filtered = filter;
            }

            record.Version = chunk.ObjectsVersion;
            record.Switches = _switches;
        }
    }

    /// <summary>
    /// How many blocks stay loaded, those the view has left included, so that going back to a place shows it at once: about
    /// ten views at zoom 1.0. A block takes some 45 KB. Beyond that the blocks loaded first go first.
    /// </summary>
    internal int KeepBlocks { get; set; } = 2500;

    /// <summary>
    /// Above <see cref="KeepBlocks"/>, frees the blocks no draw has used for a while, as the game does: twice a second, at most its limit per pass. While
    /// there are more than that, it goes on twenty times a second, because a fast tour loads hundreds of blocks a second.
    /// "A while" never reaches back past the last draw, so a view that rests keeps what it shows. Blocks holding anything but
    /// land and statics (the stand-in player, placed multis, shard objects, live mobiles) are kept, as the game keeps them;
    /// edits live in the world project, and a freed block reads them again from there when the view returns.
    /// </summary>
    private void FreeOldBlocks()
    {
        ulong now = Godot.Time.GetTicksMsec();
        Map map = World?.Map;
        if (now < _nextCleanup || map == null || _lastDrawTicks == 0)
        {
            return;
        }

        _nextCleanup = now + 500;
        int loaded = 0;
        foreach (Chunk _ in map.GetUsedChunks())
        {
            loaded++;
        }

        if (loaded <= KeepBlocks)
        {
            return;
        }

        uint ticks = GUO.Time.Ticks;
        GUO.Time.Ticks = (uint)Math.Min(now, (ulong)_lastDrawTicks + Constants.CLEAR_TEXTURES_DELAY);
        try
        {
            long before = Map.CoverTableVersion; // one up for every block freed
            map.ClearUnusedBlocks();
            if (Map.CoverTableVersion - before >= Constants.MAX_MAP_OBJECT_REMOVED_BY_GARBAGE_COLLECTOR)
            {
                _nextCleanup = now + 50;
            }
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
