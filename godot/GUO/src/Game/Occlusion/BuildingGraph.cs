// SPDX-License-Identifier: BSD-2-Clause
// Shared by both clients. Edit UltimateProtocol/shared/occlusion/BuildingGraph.cs.
using System;
using System.Collections.Generic;
using Uohd.Enclosures;

#if GODOT
namespace GUO.Game.Occlusion
#else
namespace ClassicUO.Game.Occlusion
#endif
{
    // Which rooms of a topology table are one building. A table is storage: it holds every
    // building that touches another (a row of shops, a guild beside an armourer), so it cannot
    // say which rooms a player's storey takes. Two rooms are one building when
    //   - their air meets face to face with a body's height in common: the bake ends a room only
    //     at a doorway (a door, its frame, an arch's threshold), so air that touches another
    //     room's air touches it in a doorway, open or shut. A wall keeps them apart by its own
    //     thickness, a party wall included; or
    //   - one stands on the other's ceiling over a few tiles: the storeys of one house.
    // Only enclosed rooms and atria take part through doorways. A porch or an arcade is air outside
    // the walls, and a covered walk along a street joins every building it passes; the air under a
    // stilt house's deck is no storey of it either. A porch takes part only as an upper storey
    // standing on rooms' ceilings over most of each room: Luna's central building is five rooms
    // under one covered upper floor and balcony, which the bake makes a single arcade with its
    // ground-floor hall, and those rooms are one building (2026-12-19).
    internal sealed class BuildingGraph
    {
        // The most two rooms' heights may differ at a doorway's sill or a stacked floor's beam.
        internal const int StackStep = 4;
        // Floor shared by stacked rooms that makes them one building: a stair's head over a hall.
        internal const int StackTiles = 2;
        // Nooks touching no room (a corner of a deck's railings): no room of their own either.
        public readonly HashSet<ulong> Nooks = new();
        // The most floor, in cells, of a nook in the walls.
        private const long NookArea = 4L * EnclosureConstants.Cells * EnclosureConstants.Cells;

        private readonly Dictionary<ulong, ulong> _parent = new();

        // VOLUMEAT (fine cell x, y and a height) names the volume whose air is there, 0 for none. Boxes
        // cover whole tiles unless two rooms share one at the same heights, so a room's box may reach a
        // party wall's far edge: a doorway is only where both rooms' air is at the face. Without it
        // the boxes are taken as drawn.
        // GROUNDAT (tile x, y and a height) says whether the land's surface is there: a room whose
        // ceiling is the ground is a cave or cellar under the town, no storey of the houses on it
        // (Buccaneer's Den's cave made every house above it one building).
        public static BuildingGraph Build(RoomTable table, Func<int, int, int, ulong> volumeAt = null,
            Func<int, int, int, bool> groundAt = null)
        {
            var graph = new BuildingGraph();
            var boxes = new List<(ulong Volume, RoomBox Box, bool Porch)>();
            foreach (var room in table.Rooms)
            {
                bool porch = room.Type == VolumeType.ArcadeOrPorch;
                if (room.Boundary || !porch && room.Type is not (VolumeType.EnclosedRoom or VolumeType.AtriumOrMezzanine)) continue;
                ulong volume = VolumeBuilder.Identity(table.Map, table.X, table.Y, room.Volume, 2);
                if (!porch) graph.Find(volume);
                foreach (var box in room.Boxes) boxes.Add((volume, box, porch));
            }
            // Faces: a box's east face (X1) meets boxes whose west face (X0) is there, likewise south.
            var west = new Dictionary<int, List<int>>();
            var north = new Dictionary<int, List<int>>();
            for (int i = 0; i < boxes.Count; i++)
            {
                var b = boxes[i].Box;
                (west.TryGetValue(b.X0, out var w) ? w : west[b.X0] = new()).Add(i);
                (north.TryGetValue(b.Y0, out var n) ? n : north[b.Y0] = new()).Add(i);
            }
            for (int i = 0; i < boxes.Count; i++)
            {
                var (volume, a, porch) = boxes[i];
                if (porch) continue;
                if (west.TryGetValue(a.X1, out var east))
                    foreach (int j in east)
                    {
                        var b = boxes[j].Box;
                        if (boxes[j].Porch) continue;
                        if (boxes[j].Volume != volume && Overlap(a.Y0, a.Y1, b.Y0, b.Y1) > 0 && Doorway(a, b)
                            && Meets(volumeAt, volume, boxes[j].Volume, a, b, true))
                            graph.Union(volume, boxes[j].Volume);
                    }
                if (north.TryGetValue(a.Y1, out var south))
                    foreach (int j in south)
                    {
                        var b = boxes[j].Box;
                        if (boxes[j].Porch) continue;
                        if (boxes[j].Volume != volume && Overlap(a.X0, a.X1, b.X0, b.X1) > 0 && Doorway(a, b)
                            && Meets(volumeAt, volume, boxes[j].Volume, a, b, false))
                            graph.Union(volume, boxes[j].Volume);
                    }
            }
            // Stacks: floor shared by a room standing on another's ceiling, summed per pair of rooms.
            var floors = new Dictionary<int, List<int>>();
            for (int i = 0; i < boxes.Count; i++)
            {
                int floor = boxes[i].Box.Floor;
                (floors.TryGetValue(floor, out var f) ? f : floors[floor] = new()).Add(i);
            }
            // A porch storey is one level's connected floor of a porch volume standing at rooms'
            // ceilings: two houses' terraces joined only by a covered walk below are two storeys.
            var capLevels = new HashSet<int>();
            foreach (var (_, box, porch) in boxes) if (!porch) capLevels.Add(box.Cap);
            var level = new List<int>();
            for (int i = 0; i < boxes.Count; i++)
            {
                if (!boxes[i].Porch) continue;
                for (int z = boxes[i].Box.Floor - StackStep; z <= boxes[i].Box.Floor + StackStep; z++)
                    if (capLevels.Contains(z)) { level.Add(i); break; }
            }
            var root = new Dictionary<int, int>();
            int Root(int i) { while (root[i] != i) i = root[i] = root[root[i]]; return i; }
            foreach (int i in level) root[i] = i;
            for (int m = 0; m < level.Count; m++)
                for (int n = m + 1; n < level.Count; n++)
                {
                    var (va, a, _) = boxes[level[m]]; var (vb, b, _) = boxes[level[n]];
                    if (va != vb || Math.Abs(a.Floor - b.Floor) > StackStep) continue;
                    int x = Overlap(a.X0, a.X1, b.X0, b.X1), y = Overlap(a.Y0, a.Y1, b.Y0, b.Y1);
                    if (x < 0 || y < 0 || x == 0 && y == 0) continue;
                    int ra = Root(level[m]), rb = Root(level[n]);
                    if (ra != rb) root[Math.Max(ra, rb)] = Math.Min(ra, rb);
                }
            ulong Storey(int i) => boxes[i].Volume ^ 0x9E3779B97F4A7C15UL * (ulong)(Root(i) + 1);
            var shared = new Dictionary<(ulong, ulong), long>();
            // A porch over rooms: the floor its storey shares with each room, and that room's ceiling area.
            var porchOver = new Dictionary<(ulong Room, ulong Porch), long>();
            var ceilings = new Dictionary<ulong, long>();
            for (int i = 0; i < boxes.Count; i++)
            {
                var (lower, a, lowerPorch) = boxes[i];
                if (lowerPorch) continue; // a room on a porch's roof is no storey of the porch's building
                ceilings[lower] = (ceilings.TryGetValue(lower, out long ceiling) ? ceiling : 0) + (long)(a.X1 - a.X0) * (a.Y1 - a.Y0);
                for (int z = a.Cap - StackStep; z <= a.Cap + StackStep; z++)
                {
                    if (!floors.TryGetValue(z, out var above)) continue;
                    foreach (int j in above)
                    {
                        var (upper, b, upperPorch) = boxes[j];
                        if (upper == lower) continue;
                        if (upperPorch)
                        {
                            int x = Overlap(a.X0, a.X1, b.X0, b.X1), y = Overlap(a.Y0, a.Y1, b.Y0, b.Y1);
                            if (x <= 0 || y <= 0 || !root.ContainsKey(j)) continue;
                            var storey = (lower, Storey(j));
                            porchOver[storey] = (porchOver.TryGetValue(storey, out long over) ? over : 0) + (long)x * y;
                            continue;
                        }
                        int across = Overlap(a.X0, a.X1, b.X0, b.X1), down = Overlap(a.Y0, a.Y1, b.Y0, b.Y1);
                        if (across <= 0 || down <= 0) continue; // two gaps multiply to a positive area
                        if (groundAt != null && groundAt((Math.Max(a.X0, b.X0) + Math.Min(a.X1, b.X1)) / 2 / EnclosureConstants.Cells,
                            (Math.Max(a.Y0, b.Y0) + Math.Min(a.Y1, b.Y1)) / 2 / EnclosureConstants.Cells, a.Cap)) continue;
                        long area = (long)across * down;
                        var key = lower < upper ? (lower, upper) : (upper, lower);
                        shared[key] = (shared.TryGetValue(key, out long had) ? had : 0) + area;
                    }
                }
            }
            const long stack = (long)StackTiles * EnclosureConstants.Cells * EnclosureConstants.Cells;
            foreach (var pair in shared)
                if (pair.Value >= stack) graph.Union(pair.Key.Item1, pair.Key.Item2);
            // A nook no body lives in, sealed in a building's walls (the hollow of a corner tower, a
            // doorway's sill) is part of the room it touches most, within a wall's thickness.
            var sizes = new Dictionary<ulong, long>();
            foreach (var (volume, box, porch) in boxes)
                if (!porch) sizes[volume] = sizes.GetValueOrDefault(volume) + (long)(box.X1 - box.X0) * (box.Y1 - box.Y0);
            var touching = new Dictionary<(ulong Nook, ulong Room), long>();
            foreach (var (nook, a, nookPorch) in boxes)
                if (!nookPorch && sizes[nook] <= NookArea)
                    foreach (var (room, b, porch) in boxes)
                    {
                        if (porch || sizes[room] <= NookArea || !Doorway(a, b)) continue;
                        const int wall = EnclosureConstants.Cells;
                        int x = Overlap(a.X0 - wall, a.X1 + wall, b.X0, b.X1), y = Overlap(a.Y0 - wall, a.Y1 + wall, b.Y0, b.Y1);
                        if (x > 0 && y > 0) touching[(nook, room)] = touching.GetValueOrDefault((nook, room)) + (long)x * y;
                    }
            foreach (ulong nook in sizes.Keys)
            {
                ulong host = 0; long most = 0;
                foreach (var pair in touching)
                    if (pair.Key.Nook == nook && (pair.Value, pair.Key.Room).CompareTo((most, host)) > 0) (most, host) = (pair.Value, pair.Key.Room);
                if (host != 0) graph.Union(nook, host);
                else if (sizes[nook] <= NookArea) graph.Nooks.Add(nook);
            }
            // A porch storey joins the rooms it covers over half their ceiling: not a walkway
            // clipping a neighbour's corner.
            foreach (var pair in porchOver)
                if (pair.Value >= stack && 2 * pair.Value >= ceilings[pair.Key.Room]) graph.Union(pair.Key.Room, pair.Key.Porch);
            foreach (int i in level)
            {
                ulong storey = Storey(i);
                if (!graph.Holds(storey)) continue;
                graph._porchStoreys.Add((storey, boxes[i].Box));
                graph._porchVolumes[storey] = boxes[i].Volume;
            }
            // A room whose doorway opens onto a building's porch storey is a room of that building:
            // Castle Britain's chambers, behind doors off its open upper storey. A street's arcade
            // stands on no rooms, so it is no storey and joins nothing.
            var joined = new Dictionary<int, ulong>();
            foreach (int i in level) { ulong storey = Storey(i); if (graph.Holds(storey)) joined[i] = storey; }
            if (joined.Count != 0)
                for (int i = 0; i < boxes.Count; i++)
                {
                    var a = boxes[i].Box;
                    for (int face = 0; face < 2; face++)
                    {
                        bool eastFace = face == 0;
                        if (!(eastFace ? west : north).TryGetValue(eastFace ? a.X1 : a.Y1, out var next)) continue;
                        foreach (int j in next)
                        {
                            if (boxes[i].Porch == boxes[j].Porch) continue;
                            int porchBox = boxes[i].Porch ? i : j, roomBox = boxes[i].Porch ? j : i;
                            if (!joined.TryGetValue(porchBox, out ulong storey)) continue;
                            var b = boxes[j].Box;
                            if ((eastFace ? Overlap(a.Y0, a.Y1, b.Y0, b.Y1) : Overlap(a.X0, a.X1, b.X0, b.X1)) <= 0 || !Doorway(a, b)
                                || !Meets(volumeAt, boxes[i].Volume, boxes[j].Volume, a, b, eastFace)) continue;
                            graph.Union(boxes[roomBox].Volume, storey);
                        }
                    }
                }
            return graph;
        }

        // A body passes between the two: their air overlaps a body's height.
        internal static bool Doorway(RoomBox a, RoomBox b) =>
            Math.Min(a.Cap, b.Cap) - Math.Max(a.Floor, b.Floor) >= EnclosureConstants.RoomClearance;

        private static int Overlap(int a0, int a1, int b0, int b1) => Math.Min(a1, b1) - Math.Max(a0, b0);

        // Does A's air (west or north of the face) meet B's across it? Each cell of the shared edge
        // is looked at on both sides, at the height both rooms' air spans.
        internal static bool Meets(Func<int, int, int, ulong> volumeAt, ulong first, ulong second,
            RoomBox a, RoomBox b, bool eastFace)
        {
            if (volumeAt == null) return true;
            int z = Math.Max(a.Floor, b.Floor);
            int from = eastFace ? Math.Max(a.Y0, b.Y0) : Math.Max(a.X0, b.X0);
            int to = eastFace ? Math.Min(a.Y1, b.Y1) : Math.Min(a.X1, b.X1);
            for (int along = from; along < to; along++)
            {
                ulong before = eastFace ? volumeAt(a.X1 - 1, along, z) : volumeAt(along, a.Y1 - 1, z);
                if (before != first) continue;
                ulong after = eastFace ? volumeAt(a.X1, along, z) : volumeAt(along, a.Y1, z);
                if (after == second) return true;
            }
            return false;
        }

        // Boxes of the porch storeys that joined rooms, with their storey's node.
        private readonly List<(ulong Storey, RoomBox Box)> _porchStoreys = new();

        // The building whose porch storey stands over tile (TX, TY) at height CAP (a hall's ceiling
        // under it), 0 for none: Luna's ground-floor hall under its upper floor.
        public ulong StoreyOver(int tx, int ty, int cap)
        {
            int cx = tx * EnclosureConstants.Cells + EnclosureConstants.Cells / 2, cy = ty * EnclosureConstants.Cells + EnclosureConstants.Cells / 2;
            foreach (var (storey, box) in _porchStoreys)
                if (cx >= box.X0 && cx < box.X1 && cy >= box.Y0 && cy < box.Y1 && Math.Abs(box.Floor - cap) <= StackStep)
                    return BuildingOf(storey);
            return 0;
        }

        // The building holding VOLUME; a volume the graph does not hold is a building of its own.
        public ulong BuildingOf(ulong volume) => _parent.ContainsKey(volume) ? Find(volume) : volume;

        public bool SameBuilding(ulong a, ulong b) => a == b || BuildingOf(a) == BuildingOf(b);

        // Whether VOLUME is one of BUILDINGS': one of their rooms, or a porch with a storey of it.
        private readonly Dictionary<ulong, ulong> _porchVolumes = new();
        public bool InBuildings(ulong volume, HashSet<ulong> buildings)
        {
            if (buildings.Contains(BuildingOf(volume))) return true;
            foreach (var pair in _porchVolumes) if (pair.Value == volume && buildings.Contains(BuildingOf(pair.Key))) return true;
            return false;
        }

        public bool Holds(ulong volume) => _parent.ContainsKey(volume);

        private ulong Find(ulong volume)
        {
            if (!_parent.TryGetValue(volume, out ulong parent)) { _parent[volume] = volume; return volume; }
            while (parent != volume)
            {
                ulong grand = _parent[parent];
                _parent[volume] = grand;
                volume = parent; parent = grand;
            }
            return volume;
        }

        private void Union(ulong a, ulong b)
        {
            a = Find(a); b = Find(b);
            if (a == b) return;
            if (a < b) _parent[b] = a; else _parent[a] = b;
        }
    }
}
