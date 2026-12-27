// SPDX-License-Identifier: BSD-2-Clause
// PORT DEVIATION (GUO): adapted from ModernUO Client's MapObjectRecycler
// (modernuo/ModernUO-Client, branch poc/modern-client-clean at c9680088,
// BSD-2-Clause, Copyright (c) 2025, andreakarasho; see
// docs/upstream/LICENSE-ModernUO-Client-BSD-2). GUO adds the ownership test,
// the quarantine in drawn frames and the full comparison in check mode.

using System;
using System.Collections.Generic;
using System.Reflection;
using GUO.Game.GameObjects;

namespace GUO.Game.Map
{
    /// <summary>
    /// Reuses the Land and Static objects of evicted chunks for later chunk
    /// loads. Every object a load allocates survives, so the collector has to
    /// copy it, and that copy is a pause inside the frame that is travelling.
    /// </summary>
    /// <remarks>
    /// A reused object that something still holds would draw, or be clicked, as
    /// the wrong tile. These rules prevent that:
    /// <list type="number">
    /// <item>Only <see cref="Chunk.Destroy"/> retires, and only what Chunk.Load
    /// made, still live, and still in that chunk's own tile list. The last part
    /// matters because an anchor that moved away can lead Destroy into another
    /// chunk's list, whose objects that chunk still points at.</item>
    /// <item>A retired object stays destroyed for <see cref="QuarantineMs"/> and
    /// for <see cref="QuarantineFrames"/> drawn frames. The frames cover what is
    /// rebuilt on each draw, also when drawing has paused.</item>
    /// <item>What outlives that is cleared on retirement (the selection) or
    /// remembers the incarnation it kept (<see cref="MapObjectRef"/>).</item>
    /// <item>Reuse starts from the constructor's state
    /// (<see cref="GameObject.ResetForReuse"/>) and then takes the same path as
    /// a new object.</item>
    /// </list>
    /// GUO_MAP_RECYCLE=0 turns it off: no recycler exists and chunks load and
    /// unload as before. GUO_MAP_RECYCLE=hold retires but never reuses, which
    /// shows a holder these rules missed. GUO_MAP_RECYCLE_CHECK=1 compares each
    /// reused object with a new one and sweeps the tile and draw lists.
    /// </remarks>
    internal sealed class MapObjectRecycler
    {
        internal const uint QuarantineMs = 1000;
        internal const int QuarantineFrames = 2;
        internal const int MaxLands = Constants.PREDICTABLE_TILE_COUNT;
        internal const int MaxStatics = Constants.PREDICTABLE_STATICS;

        private static readonly string _mode = Environment.GetEnvironmentVariable("GUO_MAP_RECYCLE");
        internal static readonly bool Check = Environment.GetEnvironmentVariable("GUO_MAP_RECYCLE_CHECK") == "1";

        /// <summary>Totals of the session, for the perf probe.</summary>
        internal static long Retired, Reused, Allocated, CheckFailures;

        private readonly record struct Entry<T>(T Object, uint Tick, int Frame);

        // Sized for a full pool at once: growing would copy through the large
        // object heap while the player travels.
        private readonly Queue<Entry<Land>> _lands = new(MaxLands);
        private readonly Queue<Entry<Static>> _statics = new(MaxStatics);
        private readonly World _world;
        private readonly bool _reuse;
        private int _frame;

        internal MapObjectRecycler(World world, bool reuse = true)
        {
            _world = world;
            _reuse = reuse;
        }

        /// <summary>The recycler of a world, or null when it is turned off.</summary>
        internal static MapObjectRecycler ForWorld(World world) =>
            _mode == "0" ? null : new MapObjectRecycler(world, _mode != "hold");

        internal int PooledLands => _lands.Count;
        internal int PooledStatics => _statics.Count;

        /// <summary>The world is about to be drawn once more.</summary>
        internal void NextFrame() => _frame++;

        /// <summary>Whether <see cref="Chunk.Destroy"/> may retire this object from its tile. Ask before unlinking it.</summary>
        internal static bool MayRetire(GameObject obj, Chunk chunk, int x, int y) =>
            obj.FromMap && !obj.IsDestroyed && obj.HasTileMembership(chunk, x, y);

        /// <summary>Takes an object Chunk.Destroy has destroyed and unlinked.</summary>
        internal void Retire(GameObject obj, uint now)
        {
            if (!obj.FromMap || obj.InRecycler || !obj.IsDestroyed || !obj.IsUnlinked || !ReferenceEquals(obj.World, _world))
            {
                return;
            }

            obj.InRecycler = true;
            Retired++;

            if (!_reuse)
            {
                return;
            }

            if (obj is Land land && _lands.Count < MaxLands)
            {
                _lands.Enqueue(new Entry<Land>(land, now, _frame));
            }
            else if (obj is Static st && _statics.Count < MaxStatics)
            {
                _statics.Enqueue(new Entry<Static>(st, now, _frame));
            }
        }

        /// <summary>
        /// Fills the pools up to these counts with new objects that need no
        /// quarantine, for the first arrivals after a login (GameScene.MapWarmup.cs).
        /// </summary>
        internal void Prefill(int lands, int statics, uint now)
        {
            if (!_reuse)
            {
                return;
            }

            for (int i = _lands.Count; i < Math.Min(lands, MaxLands); i++)
            {
                Add(_lands, Land.NewForRecycler(_world), now);
            }

            for (int i = _statics.Count; i < Math.Min(statics, MaxStatics); i++)
            {
                Add(_statics, new Static(_world), now);
            }
        }

        private void Add<T>(Queue<Entry<T>> pool, T obj, uint now) where T : GameObject
        {
            obj.Destroy();
            obj.InRecycler = true;
            pool.Enqueue(new Entry<T>(obj, now - QuarantineMs, _frame - QuarantineFrames));
        }

        /// <summary>A retired Land in a new one's state, or null: make a new one.</summary>
        internal Land TakeLand(uint now) => Take(_lands, now);

        /// <summary>A retired Static in a new one's state, or null: make a new one.</summary>
        internal Static TakeStatic(uint now) => Take(_statics, now);

        private T Take<T>(Queue<Entry<T>> pool, uint now) where T : GameObject
        {
            // Oldest first, so the first one that must still wait ends the search.
            if (!pool.TryPeek(out Entry<T> oldest)
                || now - oldest.Tick < QuarantineMs
                || _frame - oldest.Frame < QuarantineFrames)
            {
                Allocated++;

                return null;
            }

            pool.Dequeue();
            oldest.Object.ResetForReuse();
            Reused++;

            if (Check)
            {
                GameObject fresh = oldest.Object is Land ? Land.NewForRecycler(_world) : new Static(_world);

                if (Difference(fresh, oldest.Object) is string field)
                {
                    Fail($"a reused {typeof(T).Name} is not like a new one: {field}");
                }
            }

            return oldest.Object;
        }

        /// <summary>
        /// The selection is read by input handling after the frame that set it,
        /// and a held button keeps it for as long as it is down.
        /// </summary>
        internal static void ReleaseSelection()
        {
            if (SelectedObject.Object is GameObject { IsDestroyed: true })
            {
                SelectedObject.Object = null;
            }

            if (SelectedObject.LastLeftDownObject is GameObject { IsDestroyed: true })
            {
                SelectedObject.LastLeftDownObject = null;
            }
        }

        internal static void Fail(string what)
        {
            if (CheckFailures++ < 8)
            {
                Godot.GD.PrintErr($"[GUO] map recycler check: {what}");
            }
        }

        /// <summary>Every instance field of a type and its bases.</summary>
        internal static IEnumerable<FieldInfo> Fields(Type type)
        {
            for (; type != null && type != typeof(object); type = type.BaseType)
            {
                foreach (FieldInfo field in type.GetFields(BindingFlags.Instance | BindingFlags.Public
                    | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    yield return field;
                }
            }
        }

        /// <summary>The first field in which a reused object differs from a new one, or null. The incarnation is meant to.</summary>
        internal static string Difference(GameObject fresh, GameObject reused)
        {
            foreach (FieldInfo field in Fields(fresh.GetType()))
            {
                if (field.Name == nameof(GameObject.Incarnation))
                {
                    continue;
                }

                object want = field.GetValue(fresh), got = field.GetValue(reused);

                if (field.FieldType.IsValueType ? !Equals(want, got) : !ReferenceEquals(want, got))
                {
                    return $"{field.DeclaringType.Name}.{field.Name} is {got ?? "null"}, a new one has {want ?? "null"}";
                }
            }

            return null;
        }
    }
}
