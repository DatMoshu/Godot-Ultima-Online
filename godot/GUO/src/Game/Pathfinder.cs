// SPDX-License-Identifier: BSD-2-Clause

using System;
using System.Collections.Generic;
using GUO.Configuration;
using GUO.Game.Data;
using GUO.Game.GameObjects;
using GUO.Game.Managers;
using GUO.Game.Movement;
using GUO.Network;
using GUO.Assets;
using GUO.Compat;
using Uohd.Movement;
using Uohd.WorldModels;
using MathHelper = GUO.Utility.MathHelper;

namespace GUO.Game
{
    internal sealed class Pathfinder
    {
        private const int PATHFINDER_MAX_NODES = 10000;
        // PORT DEVIATION (GUO): the open and closed lists are indexed (a cost-ordered
        // frontier and position lookups) in place of upstream's linear scans, in
        // OpenNode, FindCheapestNode and the reset in FindPath. Costs and results are upstream's.
        // Equal costs and recycled slots must retain ClassicUO's lowest-index tie break.
        private readonly SortedSet<(int Cost, int Slot)> _frontier = new();
        private readonly SortedSet<int> _freeSlots = new();
        private readonly Dictionary<(int X, int Y, int Z), int> _openIndex = new();
        private readonly HashSet<(int X, int Y, int Z)> _closedIndex = new();
        private int _nextSlot;
        private int _goalNode;
        private bool _goalFound;
        private int _activeCloseNodes, _pathfindDistance;
        private readonly PathNode[] _openList = new PathNode[PATHFINDER_MAX_NODES];
        private readonly PathNode[] _closedList = new PathNode[PATHFINDER_MAX_NODES];
        private readonly PathNode[] _path = new PathNode[PATHFINDER_MAX_NODES];
        private int _pointIndex, _pathSize;
        private bool _run;
        private Point _startPoint, _endPoint;

        private readonly World _world;

        // PORT DEVIATION (GUO): tile walkability is the shared client solver's
        // (Uohd.Movement.ClientSurfaceSolver and TileMovementSolver over ClientColumnSource), in place
        // of upstream's CreateItemList / CalculateMinMaxZ / CalculateNewZ. A stock shard gets the
        // ClientStock profile (upstream's rules: the broad spell-field range is always passable); a
        // UOHD shard gets ClientPrediction (the servers' exact spell-field IDs, outside Felucca only),
        // sub-tile sweeps (Uohd.WorldModels.SubTileWalker) and swimming. The A* search is unchanged.
        internal const int MaxStepHeight = 2;

        // One per pathfinder: the client solver's column buffers, reused between steps (at most
        // ClientSurfaceWorkspace's retention limit of records stay allocated).
        private readonly ClientSurfaceWorkspace _scratch = new ClientSurfaceWorkspace();

        // UOHD: the tile a fine step lands on while it is checked. Impassable items there with a
        // footprint (Shapes) or a 3D walk volume don't block the tile: the step has been swept
        // against them with the body's radius, and the crossing is exact.
        private FineTarget _fineTarget;

        public Pathfinder(World world)
        {
            _world = world;
        }

        public bool AutoWalking { get; set; }

        public bool PathindingCanBeCancelled { get; set; }

        public bool BlockMoving { get; set; }

        public bool FastRotation { get; set; }

        // A UOHD connection: ClientPrediction, footprints and swimming. Stock sessions never load
        // the UOHD collision resources (ClientFootprintSource.Ensure).
        private static bool UsesUohdRules => NetClient.Socket?.PacketsTable?.UsesUohdProtocol == true;

        public void SetFineTarget(int x, int y)
        {
            ClientFootprintSource.Ensure();
            _fineTarget = new FineTarget(x, y);
        }

        public void ClearFineTarget()
        {
            _fineTarget = FineTarget.None;
        }

        private ClientColumnSource Columns()
        {
            PlayerMobile player = _world.Player;
            bool gm = player != null && player.Graphic == 0x03DB;

            return new ClientColumnSource(_world, player != null && (player.IsDead || gm), gm);
        }

        /// <summary>
        ///     UOHD: whether a fine step of (dx, dy) units from (x, y, z) at (subX, subY) is allowed for
        ///     a body of `radius` cells at every point it passes, as the server checks it.
        /// </summary>
        public bool CanSweepFine(int x, int y, int z, int subX, int subY, int dx, int dy, int radius)
        {
            ClientFootprintSource.Ensure();
            ClientColumnSource columns = Columns();
            ClientFootprintSource footprints = default;

            return SubTileWalker.CanSweepFine(ref columns, ref footprints,
                new FineBody(x, y, z, (sbyte)subX, (sbyte)subY, radius, CanSwimFrom(x, y, z)), dx, dy);
        }

        /// <summary>
        ///     UOHD: whether the player swims from (x, y, z): an alive, unmounted, non-flying human that
        ///     isn't steering a boat, on an exact wet support plane (Uohd.Movement.WaterSupport). Always
        ///     false on a stock shard, which has no swimming.
        /// </summary>
        public bool CanSwimFrom(int x, int y, int z)
        {
            PlayerMobile player = _world.Player;

            if (player == null || _world.Map == null || !UsesUohdRules)
            {
                return false;
            }

            var capabilities = new SwimCapabilities(nativeSwimming: false, isPlayer: true, alive: !player.IsDead,
                isHuman: player.IsHuman, mounted: player.IsMounted, flying: player.IsFlying,
                drivingBoat: player.IsDrivingBoat, clientAnimEligible: true);

            if (!WaterSupport.Resolve(capabilities, true, false).PlayerSwimming)
            {
                return false;
            }

            var columns = new ClientColumnSource(_world);

            return WaterSupport.IsWetSupportAt(ref columns, x, y, z);
        }

        // The player's walk as the shared client profile sees it: upstream's step states (dead or
        // GM, flying gargoyle, sea horse), mobile blocking and the house editor's floor and bounds.
        private WalkerCapabilities Capabilities(bool swimming)
        {
            PlayerMobile player = _world.Player;
            Profile profile = ProfileManager.CurrentProfile;
            bool uohd = UsesUohdRules;
            bool gm = player.Graphic == 0x03DB;
            bool deadOrGm = player.IsDead || gm;
            Item mount = player.FindItemByLayer(Layer.Mount);
            bool ignoreCharacters = profile.IgnoreStaminaCheck || deadOrGm || player.IgnoreCharacters ||
                !(player.Stamina < player.StaminaMax && _world.Map.Index == 0);
            ClientHouseBounds house = default;
            HouseCustomizationManager editor = _world.CustomHouseManager;

            if (editor != null)
            {
                // Upstream's rectangle takes EndPos as its size (Rectangle(x, y, w, h)).
                house = new ClientHouseBounds(editor.StartPos.X, editor.StartPos.Y,
                    editor.StartPos.X + editor.EndPos.X, editor.StartPos.Y + editor.EndPos.Y, player.Z);
            }

            return new WalkerCapabilities(
                uohd ? MoveProfile.ClientPrediction : MoveProfile.ClientStock,
                stepHeight: MaxStepHeight,
                personHeight: Constants.DEFAULT_BLOCK_HEIGHT,
                swimState: new SwimState(swimming, swimming, swimming, swimming),
                ignoreSpellFields: true,
                // Upstream passes spell fields on every facet; the UOHD servers only outside Felucca.
                inFelucca: uohd && _world.Map.Index == 0,
                checkMobiles: !ignoreCharacters,
                isFlying: !deadOrGm && player.IsGargoyle && player.IsFlying,
                isDeadOrGhost: deadOrGm,
                onSeaHorse: mount != null && mount.Graphic == 0x3EB3,
                smoothDoors: profile.SmoothDoors,
                house: house);
        }

        private MoveRequest Request(int startX, int startY, int startZ, int direction, bool exactCrossing, FineTarget target) =>
            new MoveRequest(startX, startY, startZ, direction, exactCrossing, target, _scratch);

        public bool CalculateNewZ(int x, int y, ref sbyte z, int direction)
        {
            int reverse = (direction & 7) ^ 4;
            int sx = x, sy = y;
            GetNewXY((byte)reverse, ref sx, ref sy);
            ClientColumnSource columns = Columns();
            ClientFootprintSource footprints = default;
            FineTarget target = _fineTarget.Valid && _fineTarget.X == x && _fineTarget.Y == y ? _fineTarget : FineTarget.None;
            MoveEvalResult result = ClientSurfaceSolver.EvaluateStep(ref columns, ref footprints,
                Request(sx, sy, z, direction, false, target), Capabilities(CanSwimFrom(sx, sy, z)));

            if (!result.Success)
            {
                return false;
            }

            z = (sbyte)result.StandingZ;

            return true;
        }

        public static void GetNewXY(byte direction, ref int x, ref int y)
        {
            FineDelta delta = Uohd.Movement.FineDirection.GetDelta(Uohd.Movement.FineDirection.FromLegacy(direction), 1);
            x += delta.X;
            y += delta.Y;
        }

        // A tile step in `direction` from (x, y, z). A diagonal needs both sides clear; when it isn't,
        // or is blocked, the step slides to a clear neighbouring direction (upstream's rule), except
        // while a UOHD fine step crosses a tile edge: that crossing is exact.
        public bool CanWalk(ref Direction direction, ref int x, ref int y, ref sbyte z)
        {
            ClientColumnSource columns = Columns();
            ClientFootprintSource footprints = default;
            bool exact = _fineTarget.Valid;
            MoveEvalResult result = TileMovementSolver.CheckMovement(ref columns, ref footprints,
                Request(x, y, z, (int)direction, exact, _fineTarget), Capabilities(CanSwimFrom(x, y, z)));

            if (!result.Success)
            {
                return false;
            }

            x = result.DestX;
            y = result.DestY;
            z = (sbyte)result.StandingZ;
            direction = (Direction)result.Direction;

            return true;
        }

        private int GetGoalDistCost(Point point, int cost)
        {
            return Math.Max(Math.Abs(_endPoint.X - point.X), Math.Abs(_endPoint.Y - point.Y));
        }

        private int OpenNode(int direction, int x, int y, int z, PathNode parent, int cost)
        {
            var key = (x, y, z);
            if (_closedIndex.Contains(key))
                return 0;

            int startCost = parent.DistFromStartCost + cost;
            if (_openIndex.TryGetValue(key, out int existing))
            {
                PathNode node = _openList[existing];
                if (node.DistFromStartCost > startCost)
                {
                    _frontier.Remove((node.Cost, existing));
                    node.Parent = parent;
                    // Keep the upstream relaxation rule and resulting paths.
                    node.DistFromStartCost = startCost + cost;
                    node.Cost = node.DistFromGoalCost + node.DistFromStartCost;
                    _frontier.Add((node.Cost, existing));
                }
                return existing;
            }

            int slot;
            if (_freeSlots.Count > 0)
            {
                slot = _freeSlots.Min;
                _freeSlots.Remove(slot);
            }
            else
            {
                if (_nextSlot == PATHFINDER_MAX_NODES)
                    return -1;
                slot = _nextSlot++;
            }

            Point point = new Point(x, y);
            PathNode entry = _openList[slot];
            entry.Used = true;
            entry.Direction = direction;
            entry.X = x;
            entry.Y = y;
            entry.Z = z;
            entry.Parent = parent;
            entry.DistFromGoalCost = GetGoalDistCost(point, cost);
            entry.DistFromStartCost = startCost;
            entry.Cost = entry.DistFromGoalCost + startCost;
            if (MathHelper.GetDistance(_endPoint, point) <= _pathfindDistance)
            {
                _goalFound = true;
                _goalNode = slot;
            }
            _openIndex.Add(key, slot);
            _frontier.Add((entry.Cost, slot));
            return slot;
        }

        private bool OpenNodes(PathNode node)
        {
            bool found = false;

            for (int i = 0; i < 8; i++)
            {
                Direction direction = (Direction) i;
                int x = node.X;
                int y = node.Y;
                sbyte z = (sbyte) node.Z;
                Direction oldDirection = direction;

                if (CanWalk(ref direction, ref x, ref y, ref z))
                {
                    if (direction != oldDirection)
                    {
                        continue;
                    }

                    int diagonal = i % 2;

                    if (diagonal != 0)
                    {
                        Direction wantDirection = (Direction) i;
                        int wantX = node.X;
                        int wantY = node.Y;
                        GetNewXY((byte) wantDirection, ref wantX, ref wantY);

                        if (x != wantX || y != wantY)
                        {
                            diagonal = -1;
                        }
                    }

                    if (diagonal >= 0 && OpenNode
                    (
                        (int) direction,
                        x,
                        y,
                        z,
                        node,
                        diagonal == 0 ? 1 : 2
                    ) != -1)
                    {
                        found = true;
                    }
                }
            }

            return found;
        }

        private int FindCheapestNode()
        {
            if (_frontier.Count == 0 || _activeCloseNodes + 1 >= PATHFINDER_MAX_NODES)
                return -1;
            var first = _frontier.Min;
            if (first.Cost >= 9999999)
                return -1;

            var parent = _openList[first.Slot];
            var key = (parent.X, parent.Y, parent.Z);
            _frontier.Remove(first);
            _freeSlots.Add(first.Slot);
            _openIndex.Remove(key);
            _closedIndex.Add(key);
            parent.Used = false;
            int index = ++_activeCloseNodes;
            var closed = _closedList[index];
            closed.Used = true;
            closed.DistFromGoalCost = parent.DistFromGoalCost;
            closed.DistFromStartCost = parent.DistFromStartCost;
            closed.Cost = parent.Cost;
            closed.Direction = parent.Direction;
            closed.X = parent.X;
            closed.Y = parent.Y;
            closed.Z = parent.Z;
            closed.Parent = parent.Parent;
            return index;
        }

        private bool FindPath(int maxNodes)
        {
            int curNode = 0;

            _closedList[0].Used = true;
            _closedList[0].X = _startPoint.X;
            _closedList[0].Y = _startPoint.Y;
            _closedList[0].Z = _world.Player.Z;
            _closedList[0].Parent = null;
            _closedList[0].DistFromGoalCost = GetGoalDistCost(_startPoint, 0);
            _closedList[0].Cost = _closedList[0].DistFromGoalCost;

            if (GetGoalDistCost(_startPoint, 0) > 14)
            {
                _run = true;
            }

            while (AutoWalking)
            {
                OpenNodes(_closedList[curNode]);

                if (_goalFound)
                {
                    int totalNodes = 0;
                    PathNode goalNode = _openList[_goalNode];

                    while (goalNode.Parent != null && goalNode != goalNode.Parent)
                    {
                        goalNode = goalNode.Parent;
                        totalNodes++;
                    }

                    totalNodes++;
                    _pathSize = totalNodes;
                    goalNode = _openList[_goalNode];

                    while (totalNodes != 0)
                    {
                        totalNodes--;
                        _path[totalNodes] = goalNode;
                        goalNode = goalNode.Parent;
                    }

                    break;
                }

                curNode = FindCheapestNode();

                if (curNode == -1)
                {
                    return false;
                }

                if (_activeCloseNodes >= maxNodes)
                {
                    return false;
                }
            }

            return true;
        }

        public bool WalkTo(int x, int y, int z, int distance)
        {
            if (_world.Player == null /*|| World.Player.Stamina == 0*/ || _world.Player.IsParalyzed)
            {
                return false;
            }

            if (distance == 0 && IsBlocked(x, y, z))
            {
                // Don't do time-consuming computations and freeze the client if the final field is not reachable
                // instead we should just move to a field beside it
                // This is only one edge case but it should be one of the most common ones that we can catch early and cheaply

                // For example pathfinding to a tree, to a treasure chest, to a rock, etc.
                distance = 1;
            }

            for (int i = 0; i < PATHFINDER_MAX_NODES; i++)
            {
                if (_openList[i] == null)
                {
                    _openList[i] = new PathNode();
                }

                _openList[i].Reset();

                if (_closedList[i] == null)
                {
                    _closedList[i] = new PathNode();
                }

                _closedList[i].Reset();
            }


            int playerX = _world.Player.X;
            int playerY = _world.Player.Y;
            //sbyte playerZ = 0;
            //Direction playerDir = Direction.None;

            //World.Player.GetEndPosition(ref playerX, ref playerY, ref playerZ, ref playerDir);
            _startPoint.X = playerX;
            _startPoint.Y = playerY;
            _endPoint.X = x;
            _endPoint.Y = y;
            _goalNode = 0;
            _goalFound = false;
            _frontier.Clear();
            _freeSlots.Clear();
            _openIndex.Clear();
            _closedIndex.Clear();
            _closedIndex.Add((playerX, playerY, _world.Player.Z));
            _nextSlot = 0;
            _activeCloseNodes = 0;
            _pathfindDistance = distance;
            _pathSize = 0;
            PathindingCanBeCancelled = true;
            StopAutoWalk();
            AutoWalking = true;

            if (FindPath(PATHFINDER_MAX_NODES))
            {
                _pointIndex = 1;
                ProcessAutoWalk();
            }
            else
            {
                AutoWalking = false;
            }

            return _pathSize != 0;
        }

        private bool IsBlocked(int x, int y, int z)
        {
            sbyte tempZ = (sbyte)z;

            return !CalculateNewZ(x, y, ref tempZ, (byte)Direction.North);
        }

        public void ProcessAutoWalk()
        {
            if (AutoWalking && _world.InGame && _world.Player.Walker.StepsCount < Constants.MAX_STEP_COUNT && _world.Player.Walker.LastStepRequestTime <= Time.Ticks)
            {
                if (_pointIndex >= 0 && _pointIndex < _pathSize)
                {
                    PathNode p = _path[_pointIndex];

                    _world.Player.GetEndPosition(out int x, out int y, out sbyte z, out Direction dir);

                    if (dir == (Direction) p.Direction && !_world.Player.NeedsUohdTurn)
                    {
                        _pointIndex++;
                    }

                    if (!_world.Player.Walk((Direction) p.Direction, _run, wholeTile: true))
                    {
                        StopAutoWalk();
                    }
                }
                else
                {
                    StopAutoWalk();
                }
            }
        }

        public void StopAutoWalk()
        {
            AutoWalking = false;
            _run = false;
            _pathSize = 0;
        }

        private class PathNode
        {
            public int X { get; set; }

            public int Y { get; set; }

            public int Z { get; set; }

            public int Direction { get; set; }

            public bool Used { get; set; }

            public int Cost { get; set; }

            public int DistFromStartCost { get; set; }

            public int DistFromGoalCost { get; set; }

            public PathNode Parent { get; set; }

            public void Reset()
            {
                Parent = null;
                Used = false;
                X = Y = Z = Direction = Cost = DistFromGoalCost = DistFromStartCost = 0;
            }
        }
    }
}
