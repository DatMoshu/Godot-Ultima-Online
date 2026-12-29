#if TOOLS
namespace GUO.Editor;

using System.Collections.Generic;
using GUO.Game;
using GUO.Game.Data;
using GUO.Game.GameObjects;

/// <summary>
/// Live mobiles and items in the editor's World tab: the bridge's "mobiles"
/// and "items" feeds become real game objects in the editor world's own
/// dictionaries, so its GameScene draws them through the normal path (depth,
/// light, anims) beside the map files. Sync runs on every feed reply;
/// anything unseen for two syncs is destroyed (the world's update loop drops
/// destroyed objects from its dictionaries). Nothing here touches the shard:
/// the feed is read-only and the objects die with the session.
/// </summary>
internal static class LiveObjects
{
    private static readonly Dictionary<uint, Mobile> _mobs = new();
    private static readonly Dictionary<uint, Item> _items = new();
    private static readonly Dictionary<uint, int> _seenMob = new();
    private static readonly Dictionary<uint, int> _seenItem = new();
    private static int _tick;

    /// <summary>
    /// Goes up when what the feed draws changed (new, moved, turned, looks different, gone): a view that rests draws again. The
    /// same answer twice leaves it as it is.
    /// </summary>
    public static long Version { get; private set; }

    /// <summary>
    /// True while the viewer calls <see cref="Animate"/> every frame: a short move is then walked as the client walks it,
    /// step by step, instead of jumping to the new tile.
    /// </summary>
    public static bool Smooth { get; set; }

    /// <summary>Moves every live character's walk and idle animation on, once a frame.</summary>
    public static void Animate()
    {
        foreach (Mobile m in _mobs.Values) m.Update();
    }

    /// <summary>The live character with this serial, or null.</summary>
    public static Mobile Find(uint serial) => _mobs.GetValueOrDefault(serial);

    // Queues the steps from where the character's walk ends to where the shard has it. False when it is too far to have walked.
    private static bool Walk(Mobile m, LiveMobile l)
    {
        m.GetEndPosition(out int x, out int y, out sbyte z, out _);
        int far = System.Math.Max(System.Math.Abs(l.X - x), System.Math.Abs(l.Y - y));
        if (far == 0) return l.Z == z;
        if (far > 3 || m.Steps.Count + far >= Constants.MAX_STEP_COUNT) return false;
        for (int i = 0; i < far; i++)
        {
            int nx = x + System.Math.Sign(l.X - x), ny = y + System.Math.Sign(l.Y - y);
            bool last = i == far - 1;
            Direction to = DirectionHelper.CalculateDirection(x, y, nx, ny);
            if (!m.EnqueueStep(nx, ny, last ? (sbyte)System.Math.Clamp(l.Z, -128, 127) : z, to, far > 1)) return false;
            (x, y) = (nx, ny);
        }

        return true;
    }

    public static void Sync(World world, int facet, IReadOnlyList<LiveMobile> mobs, IReadOnlyList<LiveItem> items)
    {
        if (world == null)
        {
            return;
        }

        _tick++;
        if (mobs != null)
        {
            foreach (LiveMobile l in mobs)
            {
                if (l.Facet != facet || l.Serial == 0)
                {
                    continue;
                }

                bool arrived = !_mobs.TryGetValue(l.Serial, out Mobile m);
                if (arrived)
                {
                    m = new Mobile(world, l.Serial);
                    world.Mobiles[l.Serial] = m;
                    _mobs[l.Serial] = m;
                }

                var was = Look(m);
                bool walks = Smooth && _seenMob.ContainsKey(l.Serial) && Walk(m, l);
                if (!walks)
                {
                    m.ClearSteps();
                    // The scene draws from chunks, not dictionaries: join this
                    // tile like a packet arrival does, screen position included.
                    Place(world, m, l.X, l.Y, l.Z);
                }

                m.Graphic = (ushort)l.Body;
                m.Name = l.Name;
                m.Hits = (ushort)System.Math.Max(0, l.Hits);
                m.HitsMax = (ushort)System.Math.Max(1, l.MaxHits);
                // The shard's own facing (WeesaMap reads the same field),
                // not derived: standing turns show too.
                if (!walks || m.Steps.Count == 0) m.Direction = (Direction)(l.Direction & 7);
                m.FixHue((ushort)l.Hue);
                bool dressed = SyncEquipment(m, l);
                if (arrived || dressed || Look(m) != was)
                {
                    Version++;
                }

                _seenMob[l.Serial] = _tick;
            }
        }

        if (items != null)
        {
            foreach (LiveItem l in items)
            {
                if (l.Facet != facet || l.Serial == 0)
                {
                    continue;
                }

                bool arrived = !_items.TryGetValue(l.Serial, out Item item);
                if (arrived)
                {
                    item = new Item(world);
                    item.Serial = l.Serial;
                    world.Items[l.Serial] = item;
                    _items[l.Serial] = item;
                }

                var was = Look(item);
                item.Graphic = (ushort)l.Id;
                item.FixHue((ushort)l.Hue);
                item.Amount = (ushort)l.Amount;
                // The order on a tile depends on the graphic: a new one is placed again.
                Place(world, item, l.X, l.Y, l.Z, resort: item.Graphic != was.Graphic);
                if (arrived || Look(item) != was)
                {
                    Version++;
                }

                _seenItem[l.Serial] = _tick;
            }
        }

        Sweep(world, _mobs, _seenMob, DropEquipment);
        Sweep(world, _items, _seenItem);
    }

    // What of a character and of an item the view draws.
    private static (int X, int Y, int Z, Direction Facing, ushort Graphic, ushort Hue, int Steps) Look(Mobile m) =>
        (m.X, m.Y, m.Z, m.Direction, m.Graphic, m.Hue, m.Steps.Count);

    private static (int X, int Y, int Z, ushort Graphic, ushort Hue, int Amount) Look(Item item) =>
        (item.X, item.Y, item.Z, item.Graphic, item.Hue, item.Amount);

    // Only what moved is put on its tile: putting it back where it stands counts as a change to the block.
    private static void Place(World world, GameObject o, int x, int y, int z, bool resort = false)
    {
        ushort tx = (ushort)System.Math.Max(0, x), ty = (ushort)System.Math.Max(0, y);
        sbyte tz = (sbyte)System.Math.Clamp(z, -128, 127);
        if (!resort && o.X == tx && o.Y == ty && o.Z == tz
            && world.Map?.GetChunk2(tx >> 3, ty >> 3, load: false) is { IsDestroyed: false } chunk && o.HasTileMembership(chunk, tx & 7, ty & 7))
        {
            return;
        }

        o.SetInWorldTile(tx, ty, tz);
    }

    /// <summary>Destroys a mobile's worn items with it (they ride the mobile, not the world).</summary>
    private static void DropEquipment(uint serial)
    {
        var gone = new List<(uint, int)>();
        foreach (var kv in _equip)
        {
            if (kv.Key.Mob == serial)
            {
                gone.Add(kv.Key);
            }
        }

        foreach (var key in gone)
        {
            if (_equip.Remove(key, out Item item) && item != null)
            {
                item.Destroy();
            }
        }
    }

    private static readonly Dictionary<(uint Mob, int Layer), Item> _equip = new();

    /// <summary>
    /// Worn items ride the mobile's own item list (what MobileView draws),
    /// keyed by layer: created, updated, and unlinked as layers change. Never
    /// in the world's dictionaries or on a tile: they are not on the ground.
    /// </summary>
    private static bool SyncEquipment(Mobile m, LiveMobile l)
    {
        bool changed = false;
        var want = new HashSet<(uint, int)>();
        if (l.Equip != null)
        {
            foreach (LiveEquip w in l.Equip)
            {
                var key = (l.Serial, w.Layer);
                want.Add(key);
                if (!_equip.TryGetValue(key, out Item item))
                {
                    item = new Item(m.World);
                    item.Serial = w.Serial;
                    _equip[key] = item;
                }

                var was = (item.Graphic, item.Hue);
                item.Graphic = (ushort)w.Id;
                item.FixHue((ushort)w.Hue);
                item.Layer = (GUO.Game.Data.Layer)(byte)w.Layer;
                changed |= was != (item.Graphic, item.Hue);
                if (item.Container != m.Serial)
                {
                    changed = true;
                    item.Container = m.Serial;
                    m.PushToBack(item);
                }
            }
        }

        var gone = new List<(uint, int)>();
        foreach (var kv in _equip)
        {
            if (kv.Key.Mob == l.Serial && !want.Contains(kv.Key))
            {
                gone.Add(kv.Key);
            }
        }

        foreach (var key in gone)
        {
            _equip.Remove(key, out Item item);
            if (item != null)
            {
                m.Remove(item);
                item.Container = 0xFFFF_FFFF;
                item.Destroy();
                changed = true;
            }
        }

        return changed;
    }

    private static void Sweep<T>(World world, Dictionary<uint, T> objects, Dictionary<uint, int> seen,
        System.Action<uint> onDestroy = null) where T : Entity
    {
        var gone = new List<uint>();
        foreach (var kv in seen)
        {
            if (kv.Value < _tick - 1)
            {
                gone.Add(kv.Key);
            }
        }

        foreach (uint serial in gone)
        {
            Version++;
            seen.Remove(serial);
            onDestroy?.Invoke(serial);
            if (objects.TryGetValue(serial, out T o))
            {
                objects.Remove(serial);
                o.Destroy();
            }
        }
    }

    /// <summary>Destroys every live object (disconnect, facet change).</summary>
    public static void Clear(World world)
    {
        if (_mobs.Count + _items.Count > 0)
        {
            Version++;
        }

        foreach (Mobile m in _mobs.Values)
        {
            DropEquipment(m.Serial);
            m.Destroy();
        }

        foreach (Item item in _items.Values)
        {
            item.Destroy();
        }

        _mobs.Clear();
        _items.Clear();
        _seenMob.Clear();
        _seenItem.Clear();
    }
}
#endif
