// SPDX-License-Identifier: BSD-2-Clause
// Shared by both clients. Edit UltimateProtocol/shared/occlusion/GeometryColumnCache.cs.
using System;
using System.Collections.Generic;
using Uohd.Enclosures;

#if GODOT
namespace GUO.Game.Occlusion
#else
namespace ClassicUO.Game.Occlusion
#endif
{
    // Only geometry is cached: room membership is always queried from the current topology.
    // Fingerprints include the neighbouring offset door leaves consumed by the column reader.
    // An entry validated at the current revision stamp is trusted without re-fingerprinting:
    // nothing that a fingerprint reads can change without changing that stamp (RoomPeeling
    // passes a stamp of the chunks the fingerprint reads).
    internal sealed class GeometryColumnCache
    {
        internal const int Capacity = 4096;
        private readonly Dictionary<(int, int), (int revision, ulong hash, EnclosureColumn column)> _columns = new();
        private readonly List<(int Distance, (int, int) Key)> _evict = new();
        internal int Count => _columns.Count;
        internal void Clear() => _columns.Clear();

        // Pass the read parameters by value so a hit needs neither a closure nor a second lookup.
        internal EnclosureColumn Get<T>(int x,int y,int revision,T state,Func<T,ulong> fingerprint,Func<T,EnclosureColumn> build)
        {
            bool found=_columns.TryGetValue((x,y),out var entry);
            if (found && revision!=int.MinValue && entry.revision==revision) return entry.column;
            ulong hash=fingerprint(state);
            if (found && entry.hash==hash)
            {
                if (revision!=int.MinValue) _columns[(x,y)]=(revision,hash,entry.column);
                return entry.column;
            }
            var column=build(state);
            if (!found && _columns.Count >= Capacity) Evict(x, y);
#if PERF_BENCH
            PerfProbe.Count("occlusion.columnBuilds");
#endif
            _columns[(x, y)] = (revision, hash, column);
            return column;
        }

        // When full, the quarter furthest from the column being added goes (it used to empty the
        // whole cache, so walking on past 4,096 columns rebuilt the ones around the player too).
        private void Evict(int x, int y)
        {
            _evict.Clear();
            foreach (var key in _columns.Keys)
                _evict.Add((Math.Max(Math.Abs(key.Item1 - x), Math.Abs(key.Item2 - y)), key));
            _evict.Sort((a, b) => b.Distance.CompareTo(a.Distance));
            for (int i = 0; i < Capacity / 4 && i < _evict.Count; i++) _columns.Remove(_evict[i].Key);
            _evict.Clear();
        }
    }
}
