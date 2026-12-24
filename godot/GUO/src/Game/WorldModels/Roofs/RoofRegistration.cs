// SPDX-License-Identifier: BSD-2-Clause
// Shared by both clients. Edit UltimateProtocol/shared/worldmodels/roofs/RoofRegistration.cs.
using System;
using System.Collections.Generic;

#if GODOT
using GUO.Game.GameObjects;
namespace GUO.Game.WorldModels
{
#else
using ClassicUO.Game.GameObjects;
namespace ClassicUO.Game.WorldModels
{
#endif
    /// <summary>
    ///     Where a roof stands in 3D (building-truth-20261129.md). A building's walls stand on the south
    ///     and east edges of their tiles, and its roof's tiles are the wall tiles moved +1, +1: placed
    ///     as is, a roof is flush with the walls on the north and west and overhangs a whole tile on the
    ///     south and east (the classic art's eave reaches back north-west, which hides this). The
    ///     dimetric and perspective cameras take a roof half a tile north-west of its tile,
    ///     overhanging half a tile on every side. Both clients' Classic views and physics
    ///     use the placed tile for horizontal positioning.
    ///
    ///     A tower's cap is authored the other way: its pieces share the tiles of the walls they stand
    ///     on (the Britain music guild's towers), so its centre is half a tile north-west of the walls'
    ///     and it moves half a tile south-east instead. Each roof assembly (connected pieces of one
    ///     material and pitch) chooses from the walls on its outer rows: those on the cap's own outer
    ///     tiles (a cap), or one tile in from its south-east rows and outside its north-west ones (a
    ///     house). A roof between its walls, outside its north-west rows and on or past its south-east
    ///     ones, stays on its tile (Ilshenar's camp tents).
    /// </summary>
    internal static class RoofRegistration
    {
        /// <summary>Offline comparison control (shot field "roof_registration").</summary>
        internal static bool Enabled = true;

        internal const float House = -.5f, Cap = .5f, Between = 0f;
        // Bounds of one assembly's flood (a large hall's roof is a few hundred pieces).
        private const int MaxPieces = 2048, MaxSpan = 48;
        // Neighbouring pieces of one roof step at most this much (a 3-Z pitch, a ridge cap).
        private const int PitchStep = 6;
        // A wall bears a roof piece when its top reaches within this much below the piece's base and
        // it starts no higher than the piece.
        private const int BearingReach = 10;

        private static readonly Dictionary<(int x, int y, int z, int graphic), (float Offset, int Lift)> Assigned = new();
        private static int _revision = -1;
        private static World _world;

        /// <summary>The offset in tiles (both x and y) at which `obj` stands in 3D: -0.5 for a house's
        ///     roof, +0.5 for a tower's cap, else 0.</summary>
        internal static float Of(GameObject obj) => Resolve(obj).Offset;

        /// <summary>The Z steps the 3D views raise or lower `obj` by so its assembly's slopes keep the
        ///     models' 3-Z pitch across its seams (PitchLifts); 0 for anything else.</summary>
        internal static int PitchLift(GameObject obj) => Resolve(obj).Lift;

        internal static (float Offset, int Lift) Resolve(GameObject obj)
        {
            if (!Enabled || obj is not (Static or Multi or Item { IsMulti: false }) || !IsRoof(obj.Graphic)) return (0, 0);
            var world = obj.World;
            if (world?.Map == null) return (House, 0);
            if (_revision != GameObject.StructureRevision || !ReferenceEquals(world, _world))
            {
                Assigned.Clear();
                _revision = GameObject.StructureRevision;
                _world = world;
            }
            var key = (obj.X, obj.Y, (int)obj.Z, (int)obj.Graphic);
            if (Assigned.TryGetValue(key, out var known)) return known;
            var pieces = Assembly(world.Map, obj);
            float offset = Choose(pieces, (x, y) => Walls(world.Map, x, y));
            var lifts = PitchLifts(pieces);
            foreach (var piece in pieces) Assigned[piece] = (offset, lifts.TryGetValue(piece, out int lift) ? lift : 0);
            if (!Assigned.TryGetValue(key, out known)) Assigned[key] = known = (offset, 0);
            return known;
        }

        internal static bool IsRoof(int graphic)
        {
            var data = Client.Game?.UO?.FileManager?.TileData?.StaticData;
            return data != null && graphic >= 0 && graphic < data.Length && RegistersWithRoof(graphic, data[graphic].IsRoof);
        }

        // Only the main east brick stack carries Roof in tiledata. Moving
        // it with the eaves separates it from both 08D6 and the fire below.
        internal static bool RegistersWithRoof(int graphic, bool roofFlag) => roofFlag && graphic != 0x08D5;

        // Pieces of one roof: one material (tiledata name, singular: ridge pieces are "wooden shingle").
        internal static bool SameRoofMaterial(int a, int b)
        {
            if (a == b) return true;
            var data = Client.Game?.UO?.FileManager?.TileData?.StaticData;
            if (data == null || a < 0 || b < 0 || a >= data.Length || b >= data.Length) return true;
            static string Material(string name) => (name ?? "").Trim().ToLowerInvariant().TrimEnd('s');
            return Material(data[a].Name) == Material(data[b].Name);
        }

        private static bool IsWall(int graphic)
        {
            var data = Client.Game?.UO?.FileManager?.TileData?.StaticData;
            return data != null && graphic >= 0 && graphic < data.Length && data[graphic].IsWall && !data[graphic].IsRoof;
        }

        private static int Height(int graphic)
        {
            var data = Client.Game?.UO?.FileManager?.TileData?.StaticData;
            return data != null && graphic >= 0 && graphic < data.Length ? data[graphic].Height : 0;
        }

        private static bool Placed(GameObject o) => o is Static or Multi or Item { IsMulti: false } && !o.IsDestroyed;

        // The connected roof pieces of `start`'s material and pitch (4-way, bounded).
        private static List<(int x, int y, int z, int graphic)> Assembly(Map.Map map, GameObject start)
        {
            var found = new List<(int x, int y, int z, int graphic)>();
            var seen = new HashSet<(int, int, int, int)>();
            var pending = new Queue<(int x, int y, int z, int graphic)>();
            var first = (start.X, start.Y, (int)start.Z, (int)start.Graphic);
            seen.Add(first); pending.Enqueue(first);
            while (pending.Count > 0 && found.Count < MaxPieces)
            {
                var piece = pending.Dequeue();
                found.Add(piece);
                foreach (var (dx, dy) in Steps)
                {
                    int nx = piece.x + dx, ny = piece.y + dy;
                    if (Math.Abs(nx - start.X) > MaxSpan || Math.Abs(ny - start.Y) > MaxSpan) continue;
                    for (var o = map.GetTile(nx, ny, false); o != null; o = o.TNext)
                    {
                        if (!Placed(o) || !IsRoof(o.Graphic) || Math.Abs(o.Z - piece.z) > PitchStep
                            || !SameRoofMaterial(piece.graphic, o.Graphic)) continue;
                        var next = (nx, ny, (int)o.Z, (int)o.Graphic);
                        if (seen.Add(next)) pending.Enqueue(next);
                    }
                }
            }
            return found;
        }

        private static readonly (int, int)[] Steps = { (1, 0), (-1, 0), (0, 1), (0, -1) };

        // The largest correction a piece may take; an assembly needing more is left as authored.
        private const int MaxLift = 2;

        /// <summary>
        ///     Per-piece Z corrections that give every step between neighbouring pieces of one roof
        ///     the models' pitch (a multiple of 3 Z): the classic art hides a 4-Z step up to a ridge
        ///     or a 2-Z drop to an eave (Britain's thatch), the 3D slopes show it as a ledge. Each
        ///     step moves to its nearest multiple of 3 (a correction of one Z), propagated across
        ///     the assembly from one piece; the most common correction is then taken as none, so the
        ///     smaller side of a seam moves. Corrections that disagree around a loop keep the first.
        /// </summary>
        internal static Dictionary<(int x, int y, int z, int graphic), int> PitchLifts(
            IReadOnlyList<(int x, int y, int z, int graphic)> pieces)
        {
            var lifts = new Dictionary<(int x, int y, int z, int graphic), int>();
            if (pieces.Count < 2) return lifts;
            var byTile = new Dictionary<(int, int), List<(int x, int y, int z, int graphic)>>();
            foreach (var p in pieces)
            {
                if (!byTile.TryGetValue((p.x, p.y), out var list)) byTile[(p.x, p.y)] = list = new();
                list.Add(p);
            }
            var pending = new Queue<(int x, int y, int z, int graphic)>();
            lifts[pieces[0]] = 0; pending.Enqueue(pieces[0]);
            int pitched = 0, off = 0;
            while (pending.Count > 0)
            {
                var p = pending.Dequeue();
                foreach (var (dx, dy) in Steps)
                {
                    if (!byTile.TryGetValue((p.x + dx, p.y + dy), out var next)) continue;
                    foreach (var n in next)
                    {
                        int step = n.z - p.z;
                        if (lifts.ContainsKey(n) || Math.Abs(step) > PitchStep) continue;
                        int correction = (int)MathF.Round(step / 3f) * 3 - step;
                        if (correction != 0) off++; else if (step != 0) pitched++;
                        lifts[n] = lifts[p] + correction;
                        pending.Enqueue(n);
                    }
                }
            }
            // Only a roof built on the 3-Z pitch: one sloped at another pitch is left as authored.
            if (off == 0 || pitched < 2 * off) return new();
            var counts = new Dictionary<int, int>();
            foreach (int lift in lifts.Values) counts[lift] = counts.TryGetValue(lift, out int c) ? c + 1 : 1;
            int common = 0, most = -1;
            foreach (var (lift, count) in counts)
                if (count > most || count == most && Math.Abs(lift) < Math.Abs(common)) { common = lift; most = count; }
            var result = new Dictionary<(int x, int y, int z, int graphic), int>();
            foreach (var (piece, lift) in lifts)
            {
                int corrected = lift - common;
                if (Math.Abs(corrected) > MaxLift) return new();
                if (corrected != 0) result[piece] = corrected;
            }
            return result;
        }

        private static IEnumerable<(int Z, int Top)> Walls(Map.Map map, int x, int y)
        {
            for (var o = map.GetTile(x, y, false); o != null; o = o.TNext)
                if (Placed(o) && IsWall(o.Graphic)) yield return (o.Z, o.Z + Height(o.Graphic));
        }

        /// <summary>
        ///     The assembly's offset from the walls bearing its outer rows. On each axis a cap's walls
        ///     stand on its first and last rows; a house's one row outside the first and one row in from
        ///     the last. A cap only when both axes say so; a roof on posts or with no wall found stays a
        ///     house's.
        /// </summary>
        internal static float Choose(IReadOnlyCollection<(int x, int y, int z, int graphic)> pieces,
            Func<int, int, IEnumerable<(int Z, int Top)>> walls)
        {
            if (pieces.Count == 0) return House;
            var lowest = new Dictionary<(int, int), int>();
            int x0 = int.MaxValue, y0 = int.MaxValue, x1 = int.MinValue, y1 = int.MinValue;
            foreach (var p in pieces)
            {
                lowest[(p.x, p.y)] = lowest.TryGetValue((p.x, p.y), out int z) ? Math.Min(z, p.z) : p.z;
                x0 = Math.Min(x0, p.x); x1 = Math.Max(x1, p.x); y0 = Math.Min(y0, p.y); y1 = Math.Max(y1, p.y);
            }
            if (x1 == x0 || y1 == y0) return House; // a lean-to strip: no opposite rows to compare

            bool Bears(int x, int y, int roofZ)
            {
                foreach (var (z, top) in walls(x, y))
                    if (z <= roofZ && top >= roofZ - BearingReach) return true;
                return false;
            }
            // Walls under the roof row at `edge`, at offset `shift` across it, along each roof tile.
            int Count(bool columns, int edge, int shift)
            {
                int n = 0;
                foreach (var ((x, y), z) in lowest)
                    if (columns ? x == edge : y == edge)
                        n += Bears(columns ? x + shift : x, columns ? y : y + shift, z) ? 1 : 0;
                return n;
            }
            bool CapAlong(bool columns)
            {
                int first = columns ? x0 : y0, last = columns ? x1 : y1;
                int cap = Count(columns, first, 0) + Count(columns, last, 0);
                int house = Count(columns, first, -1) + Count(columns, last, -1);
                return cap > house;
            }
            // The roof between its walls: outside its first row and on or past its last, not one
            // row in (a camp tent's roof covers just the floor inside its cloth walls, and a
            // pyramid tent's cap sits inside its sloped skirt).
            bool BetweenAlong(bool columns)
            {
                int first = columns ? x0 : y0, last = columns ? x1 : y1;
                int outside = Count(columns, first, -1), inside = Count(columns, last, -1);
                return outside > Count(columns, first, 0)
                    && Math.Max(Count(columns, last, 0), Count(columns, last, 1)) > inside;
            }
            if (CapAlong(true) && CapAlong(false)) return Cap;
            return BetweenAlong(true) && BetweenAlong(false) ? Between : House;
        }
    }
}
