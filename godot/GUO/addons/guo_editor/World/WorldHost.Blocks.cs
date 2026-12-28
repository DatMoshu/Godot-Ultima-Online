#if TOOLS
namespace GUO.Editor;

using System.Runtime.CompilerServices;
using GUO.Game;
using GUO.Game.GameObjects;
using GUO.Game.Managers;
using GUO.Game.Map;

/// <summary>
/// The layer switches and heights, applied to a loaded block once, when it is loaded or rebuilt and when a switch changes,
/// not to every object of every loaded block in every frame.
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
    private int _themesSeen;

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
        // Themes give objects other graphics without touching the blocks' contents: apply the switches again.
        if (_themesSeen != ThemeManager.Revision)
        {
            _themesSeen = ThemeManager.Revision;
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
