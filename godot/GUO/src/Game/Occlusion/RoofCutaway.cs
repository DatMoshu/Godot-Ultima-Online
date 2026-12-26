// SPDX-License-Identifier: BSD-2-Clause
// Shared by both clients. Edit UltimateProtocol/shared/occlusion/RoofCutaway.cs.
using System;
using System.Collections.Generic;
#if GODOT
using GUO.Game.GameObjects;
namespace GUO.Game.Occlusion
#else
using ClassicUO.Game.GameObjects;
namespace ClassicUO.Game.Occlusion
#endif
{
    // The classic cutaway over the player, shared by every view so they lift roofs at the same
    // moment. The classic pass (GameScene.UpdateMaxDrawZ) decides it each frame: everything at
    // or above MaxZ goes, and with HideRoofs every roof piece goes. Room-aware peeling, where it
    // has verified a room, replaces it (RoomPeeling.ShouldPeel; MaxZ then stays 127 and
    // HideRoofs false); where it has not, or underground, peeling falls back to this cut.
    //
    // The classic and 2:1 views apply it to the whole screen, as classic UO does. The 3D
    // perspective view sees far past the player's building, so there it applies to that building
    // only, all of it at once: the connected tiles holding anything the cut removes, found from
    // the player's tile. Other buildings keep their roofs. There the cut also holds while the player stays inside that building
    // (a stairwell has nothing overhead, so the classic cut lets go there and the roof would pop
    // back over the player on the stairs).
    //
    // Underground (the cut is below the land over the player: a basement) the building is the
    // excavation instead: the connected tiles whose land is cut and that hold something under the
    // cut (the cellar's floor, walls, stairs). Perspective hides that land too, as the classic
    // views do, so the cellar is seen through the hole; the street around it stays. The ground floor's
    // walls standing on the cellar's walls open with it (CellarWalls), as they would in the classic cut.
    internal static class RoofCutaway
    {
        // Bounds of the search for the player's building, in tiles from the player.
        private const int BuildingReach = 40;
        // How far from the player's tile the building may start (a stairwell, a doorway).
        private const int SeedReach = 2;
        private const int Step = 2;

#if GODOT
        // GUO invokes this helper only for a perspective gather. Other views
        // apply the scene's height cut directly.
        private static bool Perspective => true;

        internal static void Reset()
        {
            if (_world == null) return;
            _world = null;
            _buildingKnown = _underground = false;
            MaxZ = 127;
            HideRoofs = false;
            Revision++;
        }
#else
        private static bool Perspective => WorldModels.WorldModelDebugCamera.Active;
#endif
        internal static int MaxZ { get; private set; } = 127;
        internal static bool HideRoofs { get; private set; }
        // Changes whenever the cut does (caches built against it compare this).
        internal static int Revision { get; private set; }
        private static int _playerX, _playerY;
        private static World _world;
        private static readonly HashSet<(int, int)> Building = new();
        private static bool _buildingKnown, _underground;
        private static int _playerZ;
        // Underground: the cellar's own tiles (no margin), whose land and ground-floor contents open.
        private static readonly HashSet<(int, int)> Excavation = new();
        // Underground: the cellar's wall columns beside it (walls founded in the cellar that reach the
        // ground floor). Their ground-floor walls open with it; their land stays.
        private static readonly HashSet<(int, int)> CellarWalls = new();
        private static readonly Queue<(int, int)> Pending = new();

        internal static void Set(int maxZ, bool hideRoofs, World world)
        {
            int px = world.Player.X, py = world.Player.Y;
            bool perspective = Perspective;
            bool active = maxZ < 127 || hideRoofs;
            // Perspective: keep the building lifted while the player is still inside it, under the
            // cut (a stairwell). Once above it (back up from a cellar) the old cut no longer applies.
            // Room peeling, once it has a policy, replaces the cut: holding the cut on then lifted
            // what peeling keeps, so a building looked different after a cold start than after
            // walking in (Luna's bank, 2026-12-19).
            bool peeled = world.RoofPeeling.Enabled && world.RoofPeeling.PeeledTiles > 0;
            if (perspective && !active && Active && !peeled && ReferenceEquals(world, _world) && world.Player.Z < MaxZ && InBuilding(px, py))
            {
                maxZ = MaxZ;
                hideRoofs = HideRoofs;
            }
            bool moved = px != _playerX || py != _playerY;
            // Feet below the land surface over them: in a cellar or on its stairs (the top step,
            // about level with the floor, still counts as the floor).
            bool underground = LandZ(world, px, py) is int land && land > world.Player.Z + Step;
            // Walking out of the building found for the cut finds it again. With no cut and not
            // underground there is no building, wherever the player stands: nothing to redo (each
            // revision makes every wall in view rebuild its roof fill, WorldModelRoofSupport).
            bool cut = maxZ < 127 || hideRoofs || underground;
            if (maxZ != MaxZ || hideRoofs != HideRoofs || underground != _underground || !ReferenceEquals(world, _world)
                || perspective && moved && cut && !InBuilding(px, py))
            {
                Revision++;
                _buildingKnown = false;
            }
            MaxZ = maxZ; HideRoofs = hideRoofs; _underground = underground; _playerZ = world.Player.Z; _playerX = px; _playerY = py; _world = world;
        }

        internal static bool Active => MaxZ < 127 || HideRoofs;

        /// <summary>Whether the cut removes this object (never land or the player).</summary>
        internal static bool Hides(GameObject obj)
        {
            if (obj is Land || ReferenceEquals(obj, obj.World?.Player)) return false;
            bool perspective = Perspective;
            // Perspective, underground: what stands on the ground floor over the cellar opens with it.
            if (perspective && _underground && ReferenceEquals(obj.World, _world) && obj is not Mobile
                && (InExcavation(obj.X, obj.Y) || CellarWalls.Contains((obj.X, obj.Y)))
                && LandZ(_world, obj.X, obj.Y) is int land && obj.Z >= land - 1) return true;
            if (!Active || !Removed(obj)) return false;
            if (!perspective) return true;
            return InBuilding(obj.X, obj.Y);
        }

        /// <summary>Perspective only: whether this land is the ground floor over the player's cellar.</summary>
        internal static bool HidesLand(Land land) =>
            _underground && Perspective && ReferenceEquals(land.World, _world)
            && LandZ(land) > _playerZ + Step && InExcavation(land.X, land.Y);

        private static bool InExcavation(int x, int y)
        {
            if (!_buildingKnown) FindBuilding();
            return Excavation.Contains((x, y));
        }

        // The land's lowest corner: on a slope the player walks at its own height, and stairs or a
        // porch beside a bank stand below its average without being under the ground.
        private static int? LandZ(World world, int x, int y)
        {
            for (var o = world.Map?.GetTile(x, y, false); o != null; o = o.TNext)
                if (o is Land land) return LandZ(land);
            return null;
        }

        private static int LandZ(Land land) => land.IsStretched ? land.MinZ : land.Z;

        // The classic rule for one object, wherever it is.
        private static bool Removed(GameObject obj)
        {
            if (obj.Z >= MaxZ) return true;
            if (!HideRoofs || obj is Mobile) return false;
            ushort graphic = obj is Item item ? item.DisplayedGraphic : obj.Graphic;
            return Client.Game.UO.FileManager.TileData.StaticData[graphic].IsRoof;
        }

        private static bool InBuilding(int x, int y)
        {
            if (!_buildingKnown) FindBuilding();
            return Building.Contains((x, y));
        }

        // The connected tiles (8 ways) holding something the cut removes, reached from the
        // player's tile or within SeedReach of it, plus a tile of margin (walls and eaves).
        private static void FindBuilding()
        {
            _buildingKnown = true;
            Building.Clear();
            Excavation.Clear();
            CellarWalls.Clear();
            Pending.Clear();
            var map = _world?.Map;
            if (map == null || !Active && !_underground) return;
            var covered = new HashSet<(int, int)>();
            bool Covered(int x, int y)
            {
                if (Math.Max(Math.Abs(x - _playerX), Math.Abs(y - _playerY)) > BuildingReach) return false;
                if (_underground)
                {
                    if (LandZ(_world, x, y) is not int land || land <= _playerZ + Step) return false;
                    for (var o = map.GetTile(x, y, false); o != null; o = o.TNext)
                        if (o is Static or Multi or Item && !o.IsDestroyed && o.Z < land - 1
                            && !Client.Game.UO.FileManager.TileData.StaticData[o.Graphic].IsWall) return true; // floor or stairs, not a lone foundation
                    return false;
                }
                for (var o = map.GetTile(x, y, false); o != null; o = o.TNext)
                    if (o is Static or Multi or Item && !o.IsDestroyed && Removed(o)) return true;
                return false;
            }
            for (int dy = -SeedReach; dy <= SeedReach; dy++)
            for (int dx = -SeedReach; dx <= SeedReach; dx++)
            {
                var seed = (_playerX + dx, _playerY + dy);
                if (Covered(seed.Item1, seed.Item2) && covered.Add(seed)) Pending.Enqueue(seed);
            }
            while (Pending.Count > 0)
            {
                var (x, y) = Pending.Dequeue();
                for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    var next = (x + dx, y + dy);
                    if (!covered.Contains(next) && Covered(next.Item1, next.Item2)) { covered.Add(next); Pending.Enqueue(next); }
                }
            }
            if (_underground)
            {
                // A tile of the cellar with nothing on its floor's level (the Salty Sea Dog's has
                // three, by its beds) is still dug out: its ground, drawn at the floor above,
                // showed in the middle of the cellar. One enclosed by the excavation along both
                // axes, within HoleReach, is taken in.
                var holes = new HashSet<(int, int)>();
                foreach (var (x, y) in covered)
                    for (int dy = -HoleReach; dy <= HoleReach; dy++)
                    for (int dx = -HoleReach; dx <= HoleReach; dx++)
                    {
                        var at = (x + dx, y + dy);
                        if (covered.Contains(at) || holes.Contains(at) || LandZ(_world, at.Item1, at.Item2) is not int land
                            || land <= _playerZ + Step) continue;
                        if (Reaches(at, 1, 0) && Reaches(at, -1, 0) && Reaches(at, 0, 1) && Reaches(at, 0, -1)) holes.Add(at);
                    }
                covered.UnionWith(holes);
                Excavation.UnionWith(covered);
                // The cellar's walls stand in the columns around it: founded below the land and
                // reaching it, as the ground floor's walls stand on them.
                foreach (var (x, y) in covered)
                    for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        var next = (x + dx, y + dy);
                        if (covered.Contains(next) || CellarWalls.Contains(next) || LandZ(_world, next.Item1, next.Item2) is not int land) continue;
                        for (var o = map.GetTile(next.Item1, next.Item2, false); o != null; o = o.TNext)
                        {
                            if (o is not (Static or Multi or Item) || o.IsDestroyed) continue;
                            var data = Client.Game.UO.FileManager.TileData.StaticData[o.Graphic];
                            if (data.IsWall && o.Z < land - 1 && o.Z + data.Height >= land - 1) { CellarWalls.Add(next); break; }
                        }
                    }
            }
            foreach (var (x, y) in covered)
                for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                    Building.Add((x + dx, y + dy));
            // The player's own tile (a stairwell, open to the floor above) belongs to it too.
            if (Building.Count > 0) Building.Add((_playerX, _playerY));

            // Whether a covered tile lies within HoleReach of `at` along (dx, dy).
            bool Reaches((int X, int Y) at, int dx, int dy)
            {
                for (int d = 1; d <= HoleReach; d++)
                    if (covered.Contains((at.X + dx * d, at.Y + dy * d))) return true;
                return false;
            }
        }

        // How far a hole in a cellar's floor may reach from the excavation around it (tiles).
        private const int HoleReach = 3;
    }
}
