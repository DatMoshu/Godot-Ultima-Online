// SPDX-License-Identifier: BSD-2-Clause
// Shared by both clients. Edit UltimateProtocol/shared/camera/GameScene.Camera.cs.
using System;
#if GODOT
using GUO.Configuration;
using GUO.Game.Data;
using GUO.Input;
using GUO.Network;
using GUO.Renderer.Uohd;
namespace GUO.Game.Scenes
#else
using ClassicUO.Configuration;
using ClassicUO.Game.Data;
using ClassicUO.Input;
using ClassicUO.Network;
using ClassicUO.Renderer;
using WorldCamera = ClassicUO.Game.WorldModels.WorldModelDebugCamera;
namespace ClassicUO.Game.Scenes
#endif
{
    internal partial class GameScene
    {
        private HeadingLock _headingLock;
        internal const string HeadingLockTooltip =
            "Follow your turns or your ship's heading. Hold right-click to move forward. Start farther away to run. Drag left or right to turn.";
        private bool _turnHeld, _reportedNoBackpedal, _legacyBoatKeys;
        private uint _nextTurn;

        // Camera ownership and walk dispatch differ between the two engines.
#if GODOT
        private float ViewYaw { get => _worldView.Yaw; set => _worldView.Yaw = value; }
        private bool CanFollow(Profile profile) => _worldView != null && profile.UohdFollowHeading &&
            WorldView.Mode(profile) != WorldProjection.Original;
        private float GroundScale => WorldView.Mode(ProfileManager.CurrentProfile) switch
        {
            WorldProjection.Perspective => MathF.Sin(_worldView.Pitch * MathF.PI / 180f),
            WorldProjection.Dimetric => .5f,
            _ => 1f
        };
        private float RequestedOffset => 0;
        private bool WalkCameraDirection(byte facing, bool run, bool turn, bool backward = false) =>
            _world.Player.WalkFine(facing, run, backward);
#else
        private float ViewYaw { get => WorldCamera.Yaw; set => WorldCamera.Yaw = value; }
        private static bool CanFollow(Profile profile) => profile.PerspectiveFollowHeading && !WorldCamera.Enabled;
        private float GroundScale => WorldCamera.Perspective
            ? MathF.Sin(WorldCamera.Pitch * MathF.PI / 180f) : Projection.YScale;
        private float RequestedOffset => _world.Player.RequestedFacingOffset;
        private bool WalkCameraDirection(byte facing, bool run, bool turn, bool backward = false) =>
            _world.Player.Walk(FineDirection.ToLegacy(facing), run, ManualFineStep, facing,
                steerAroundObstacles: !turn && !backward && ManualFineStep > Constants.FINE_STEP_PRECISE, backward: backward);
#endif

        private float DeckYaw => (_world.Ships.Find(_world.Player)?.Yaw ?? 0) * (180f / MathF.PI);

        private void BeginHeadingLock(Profile profile)
        {
            if (!CanFollow(profile) || _world.Player is not { } player)
            {
                _headingLock = null;
                return;
            }
            var helm = _world.Ships.Piloting ? _world.Ships.Find(player) : null;
            uint source = helm?.State.Boat ?? player.Serial;
            if (_headingLock?.Source != source)
            {
                float heading = helm != null ? helm.PoseHeading / 10f :
                    player.RequestedFineFacing * 22.5f + RequestedOffset + DeckYaw;
                _headingLock = new HeadingLock(source, ViewYaw, heading);
            }
            _headingLock.BeginFrame(_rightMousePressed || _continueRunning,
                _flags[0] || _flags[1] || _flags[2] || _flags[3]);
        }

        private void FollowHeading()
        {
            if (_headingLock == null) return;
            var player = _world.Player;
            var helm = _world.Ships.Piloting ? _world.Ships.Find(player) : null;
            float heading = helm != null ? helm.PoseHeading / 10f :
                _headingLock.PlayerHeading(player.RequestedFineFacing, RequestedOffset) + DeckYaw;
            ViewYaw = _headingLock.Advance(ViewYaw, heading, Time.Delta);
        }

        private void SteerMouse(int centerX, int centerY)
        {
            var player = _world.Player;
            bool boat = _world.Ships.Piloting || player.IsDrivingBoat;
            // On foot the press selects walk/run. Crossing the player while
            // turning must neither stop the walk nor change its speed.
            var cursor = boat ? Mouse.Position : Mouse.RClickPosition;
            int dx = cursor.X - centerX, dy = cursor.Y - centerY;
            int rangeSquared = dx * dx + dy * dy;
            bool run = rangeSquared >= 190 * 190;
            if (boat && rangeSquared < 12 * 12)
            {
                if (_world.Ships.Piloting) _world.Ships.Control(0, 0, -1);
                else if (_boatIsMoving)
                {
                    _boatIsMoving = false;
                    _world.BoatMovingManager.MoveRequest(_world.Player.Direction, 0);
                }
                return;
            }

            if (boat)
            {
                var vector = _headingLock.BoatVector(ViewYaw, dx, dy, GroundScale);
                if (_world.Ships.Piloting)
                    _world.Ships.Control(0, 0, Uohd.Ships.ShipClientMath.AimHeadingFromMapDelta(vector.X, vector.Y));
                else
                {
                    float angle = MathF.Atan2(vector.X, -vector.Y) * (180f / MathF.PI) - DeckYaw;
                    DriveLegacyBoat((Direction)((int)MathF.Round(angle / 45f) & 7), run);
                }
                return;
            }

            bool subTile = player.UsesSubTileMovement;
            var (fine, offset) = _headingLock.Steer(_rightMousePressed ? Mouse.RDragOffset.X : null,
                player.RequestedFineFacing, RequestedOffset, subTile);
            if (subTile)
            {
                WalkCameraDirection(fine, run, false);
#if !GODOT
                player.SetMouseFacing(fine, offset);
#endif
            }
            else player.Walk((Direction)(fine / 2), run);
        }

        private void DriveLegacyBoat(Direction direction, bool run)
        {
            if (_boatIsMoving && _boatRun == run && _lastBoatDirection == direction) return;
            _boatRun = run;
            _lastBoatDirection = direction;
            _boatIsMoving = true;
            _world.BoatMovingManager.MoveRequest(direction, (byte)(run ? 2 : 1));
        }

        internal const string RelativeArrowsLabel = "Arrow keys steer the player in Perspective or when the view turns along";

        // A locked parallel view needs the same turn commands as Perspective.
        // A walk macro already specifies its direction and must bypass steering.
        internal static bool UseRelativeArrows(Profile profile, bool headingLocked, bool walkMacro)
        {
#if GODOT
            bool enabled = profile.UohdRelativeArrows;
            bool perspective = WorldView.Mode(profile) == WorldProjection.Perspective;
#else
            bool enabled = profile.PerspectiveRelativeArrowKeys;
            bool perspective = profile.PerspectiveProjection;
#endif
            return enabled && !walkMacro && (headingLocked || perspective);
        }

        private void DriveShip()
        {
            if (_world.Player.Pathfinder.AutoWalking) _world.Player.Pathfinder.StopAutoWalk();
            if (_followingMode) StopFollowing();
            if (!_rightMousePressed || !MoveCharacterByMouseInput())
                _world.Ships.ControlKeys(_flags[0], _flags[2],
                    (_flags[3] ? 1 : 0) - (_flags[1] ? 1 : 0));
        }

        // High Seas takes world directions and auto-turns the hull on fast reverse.
        internal static (Direction Direction, bool Run) LegacyBoatThrust(Direction bow, bool backward, bool run)
        {
            bow &= Direction.Mask;
            return backward ? ((Direction)((int)bow ^ 4), false) : (bow, run);
        }

        private void MoveCharacterByArrows(Profile profile)
        {
            bool mouse = !_world.Ships.Piloting && MoveCharacterByMouseInput();
            bool arrows = !_world.Ships.Piloting && !mouse &&
                !profile.DisableArrowBtn && !_world.Player.Pathfinder.AutoWalking;
            bool relative = arrows && UseRelativeArrows(profile, _headingLock != null, _flags[4]);
            bool legacyPilot = relative && (_flags[0] || _flags[2]) && _world.Player.IsDrivingBoat;
            bool thrust = legacyPilot && (_flags[0] != _flags[2]);
            if (_legacyBoatKeys && !thrust && !mouse && _boatIsMoving)
            {
                _boatIsMoving = false;
                _world.BoatMovingManager.MoveRequest(_lastBoatDirection, 0);
            }
            _legacyBoatKeys = thrust;
            if (legacyPilot)
            {
                if (thrust)
                {
                    var (direction, run) = LegacyBoatThrust(_world.Player.Direction, _flags[2], profile.AlwaysRun);
                    DriveLegacyBoat(direction, run);
                }
                return;
            }
            if (relative)
            {
                SteerPlayer(profile.AlwaysRun);
                return;
            }

            _turnHeld = false;
            if (!arrows) return;
            Direction dir = DirectionHelper.DirectionFromKeyboardArrows(_flags[0], _flags[2], _flags[1], _flags[3]);
            if (dir != Direction.NONE) WalkScreenDirection(dir, profile.AlwaysRun);
        }

        // Keep the facing in the queued step. Only its displacement is reversed.
        internal void SteerPlayer(bool run)
        {
            var player = _world.Player;
            byte facing = player.RequestedFineFacing;
            int turn = (_flags[3] ? 1 : 0) - (_flags[1] ? 1 : 0);
            if (turn == 0) _turnHeld = false;
            else if (!_turnHeld || Time.Ticks >= _nextTurn)
            {
                int step = player.UsesSubTileMovement ? 1 : 2;
                byte heading = (byte)((facing + turn * step) & 15);
                if (WalkCameraDirection(heading, run, true))
                {
                    _nextTurn = Time.Ticks + (_turnHeld ? 90u : 300u);
                    _turnHeld = true;
                    return;
                }
            }
            if (_flags[0] == _flags[2]) return;
            if (_flags[2] && !NetClient.Socket.ServerAllowsBackpedal)
            {
                if (!_reportedNoBackpedal)
                    GameActions.Print(_world, "This shard does not support walking backward.");
                _reportedNoBackpedal = true;
                return;
            }
            WalkCameraDirection(facing, run, false, backward: _flags[2]);
        }
    }
}
