// SPDX-License-Identifier: BSD-2-Clause

using System;
using GUO.Configuration;
using Uohd.Movement;
using GUO.Game.Data;
using GUO.Network;
using Uohd.Physics;

namespace GUO.Game.GameObjects
{
    internal partial class Mobile
    {
        private const int JumpRequestTimeoutMs = 1500;
        private CharacterJump _jump;
        private uint _jumpStarted, _jumpRequested, _jumpRecoveryStarted;
        private string _jumpRequest;
        private bool _jumpRequestSent;
        private bool _jumpRecovering;

        internal byte JumpFacing => _jump.Facing;
        internal bool JumpBlocksMovement => _jumpRequest != null || IsJumping && !_jumpRecovering;
        private bool CanJump => IsHuman && !IsDead && (!IsMounted || IsOnJumpingMount) && !IsFlying && !IsParalyzed &&
            !IsDrivingBoat && World.Ships.Find(this)?.State.Pilot != Serial;

        // Jump eligibility is independent of the mount's available animation clips.
        internal bool IsOnJumpingMount => FindItemByLayer(Layer.Mount) is Item mount && JumpWire.IsJumpingMount(mount.Graphic);
        internal bool IsJumping => _jump.Ticks != 0;
        private int MovingRecoveryMs => _jump.Mounted ? 190 : _jump.Running ? 160 : 220;

        // Follow the ground between the endpoints so the jump rises inside the view.
        internal float CameraVerticalOffset
        {
            get
            {
                if (!IsJumping || _jumpRecovering)
                    return Offset.Z;

                float elapsed = (int)(Time.Ticks - _jumpStarted) - _jump.PreparationMs;
                float progress = Math.Clamp(elapsed / _jump.FlightMs, 0f, 1f);
                return 4f * (_jump.Start.Z - Z + (_jump.End.Z - _jump.Start.Z) * progress);
            }
        }
        private JumpPoint JumpPosition => new(X * CharacterJump.TileDistance + SubTileX,
            Y * CharacterJump.TileDistance + SubTileY, Z);

        // PORT DEVIATION (GUO): only negotiated UOHD connections accept jump emotes.
        internal bool JumpAvailable => this is PlayerMobile && CanJump &&
            NetClient.Socket.PacketsTable?.UsesUohdProtocol == true &&
            !JumpBlocksMovement && !IsInWater && BedPose == BedPoseKind.None && !TryGetSittingInfo(out _);

        private bool IsInWater => this is PlayerMobile player && player.Pathfinder.CanSwimFrom(X, Y, Z);
        private static bool Connected => NetClient.Socket.IsConnected
#if DEBUG
            || Host.UohdShot.CheckingInput
#endif
            ;

        internal bool RequestJump(int targetX = -1, int targetY = -1, bool movementInputHeld = false)
        {
            if (this is not PlayerMobile player || !JumpAvailable || !Connected)
            {
                return false;
            }

            int reach = CharacterJump.TravelLimit(running: true, drop: CharacterJump.MaxDownhillDrop, mounted: IsMounted) /
                CharacterJump.TileDistance;
            int startX = Steps.Count == 0 ? X : Steps.Back().X;
            int startY = Steps.Count == 0 ? Y : Steps.Back().Y;
            if (targetX >= 0 && (Math.Abs(targetX - startX) > reach || Math.Abs(targetY - startY) > reach))
            {
                GameActions.Print(World, $"Choose a landing tile within {reach} tiles.");
                return true;
            }

            bool moving = movementInputHeld || player.Pathfinder.AutoWalking;
            for (int i = 0; i < Steps.Count && !moving; i++)
            {
                Step step = Steps[i];
                moving = step.X != X || step.Y != Y || step.SubTileX != SubTileX || step.SubTileY != SubTileY;
            }

            if (targetX >= 0)
                player.Pathfinder.StopAutoWalk();
            if (_jumpRecovering)
                ClearJump();
            StopDance();
            _jumpRequested = Time.Ticks;
            _jumpRequest = targetX >= 0 ? JumpWire.Request(targetX, targetY) : JumpWire.Request(moving);
            _jumpRequestSent = false;
            SendPendingJump(player);
            return true;
        }

        private void SendPendingJump(PlayerMobile player)
        {
            if (_jumpRequest == null) return;
            if (!CanJump || IsInWater || !Connected)
            {
                _jumpRequest = null;
            }
            else if (Time.Ticks - _jumpRequested >= JumpRequestTimeoutMs)
            {
                GameActions.Print(World, _jumpRequestSent
                    ? "The server did not reply to the jump request."
                    : "The jump timed out while waiting for movement to be confirmed.");
                _jumpRequest = null;
            }
            else if (!_jumpRequestSent && Steps.Count == 0 && player.Walker.StepsCount == 0)
            {
                GameActions.EmoteAction(_jumpRequest);
                _jumpRequestSent = true;
            }
        }

        internal void StartJump(CharacterJump jump)
        {
            if (jump.Ticks == 0)
            {
                if (this is PlayerMobile && _jumpRequest != null)
                    GameActions.Print(World, "You cannot jump there.");
                ClearJump();
                return;
            }

            if (!CanJump || !jump.ValidPlayback ||
                jump.Start.TileX is < 0 or > ushort.MaxValue || jump.Start.TileY is < 0 or > ushort.MaxValue ||
                jump.End.TileX is < 0 or > ushort.MaxValue || jump.End.TileY is < 0 or > ushort.MaxValue)
            {
                RejectPendingJump("The server sent an invalid jump.");
                return;
            }

            _jumpRequest = null;
            StopDance();
            ClearSteps();
            _jump = jump;
            _jumpStarted = Time.Ticks;
            _jumpRecovering = false;
            ApplyJumpPosition(jump.Start, FineFacing);
        }

        internal void RejectPendingJump(string message)
        {
            if (this is PlayerMobile && _jumpRequestSent && _jumpRequest != null)
            {
                ClearJump();
                GameActions.Print(World, message);
            }
        }

        private void ApplyJumpPosition(JumpPoint point, byte facing)
        {
            Direction = (Direction)FineDirection.ToLegacy(facing);
            _fineFacing = facing;
            SetSubTilePosition((sbyte)point.SubX, (sbyte)point.SubY);
            Offset.Z = 0;
            SetInWorldTile((ushort)point.TileX, (ushort)point.TileY, (sbyte)point.Z);
        }

        private static bool SameJumpPoint(JumpPoint a, JumpPoint b) => a.X == b.X && a.Y == b.Y && a.Z == b.Z;

        private bool ReceiveJumpStep(int x, int y, sbyte z, sbyte subX, sbyte subY, byte facing)
        {
            if (_jump.Ticks == 0 || _jumpRecovering) return false;

            var target = new JumpPoint(x * CharacterJump.TileDistance + subX,
                y * CharacterJump.TileDistance + subY, z);
            if (SameJumpPoint(target, _jump.End))
            {
                ApplyJumpPosition(target, facing);
                return true;
            }

            if (SameJumpPoint(target, _jump.Start) && SameJumpPoint(JumpPosition, _jump.Start))
                return true;

            ClearJump();
            return false;
        }

        private void ResetJumpOffset()
        {
            SetSubTilePosition(SubTileX, SubTileY);
            Offset.Z = 0;
        }

        private void ClearJump()
        {
            if (_jump.Ticks != 0 && !_jumpRecovering)
                ResetJumpOffset();
            _jump = default;
            _jumpRequest = null;
            _jumpRecovering = false;
        }

        private void UpdateJump()
        {
            if (this is PlayerMobile player)
                SendPendingJump(player);
            if (_jump.Ticks == 0) return;

            if (_jumpRecovering)
            {
                if (!CanJump || IsInWater || Time.Ticks - _jumpRecoveryStarted >= MovingRecoveryMs)
                    ClearJump();
                return;
            }

            int elapsed = (int)(Time.Ticks - _jumpStarted);
            bool atEnd = SameJumpPoint(JumpPosition, _jump.End);
            if (CanJump && atEnd && elapsed >= _jump.LandingMs && _jump.Moving)
            {
                if (!IsInWater)
                {
                    ResetJumpOffset();
                    _jumpRecoveryStarted = Time.Ticks;
                    _jumpRecovering = true;
                }
                else
                    ClearJump();

                return;
            }

            if (!CanJump || (!atEnd && !SameJumpPoint(JumpPosition, _jump.Start)) ||
                elapsed >= _jump.LandingMs + _jump.PostLandingMs + (atEnd ? 0 : 450))
            {
                ClearJump();
                return;
            }

            _jump.Sample(elapsed - _jump.PreparationMs, out long x, out long y, out long z);
            float dx = (x - X * SpherePhysics.One) / (float)SpherePhysics.FineUnit;
            float dy = (y - Y * SpherePhysics.One) / (float)SpherePhysics.FineUnit;
            Offset.X = dx - dy;
            Offset.Y = dx + dy;
            Offset.Z = (z - SpherePhysics.ZToQ(Z)) * (4f * 70 / (SpherePhysics.One * 9));
        }

        internal bool TryGetJumpFrame(out byte action, out byte frame)
        {
            action = frame = 0;
            if (_jump.Ticks == 0 || ProfileManager.CurrentProfile?.UohdMobileModels != true) return false;

            int elapsed = (int)(Time.Ticks - _jumpStarted);
            if (_jump.Moving)
            {
                if (_jump.Mounted)
                {
                    action = _jump.Running ? JumpWire.HorseRunAction : JumpWire.HorseWalkAction;
                    int apex = Math.Max(1, _jump.ApexMs);
                    if (_jumpRecovering)
                        frame = (byte)Math.Min(15, 10 + (Time.Ticks - _jumpRecoveryStarted) * 6 / MovingRecoveryMs);
                    else if (elapsed >= _jump.FlightMs)
                        frame = 9;
                    else
                        frame = (byte)(elapsed < apex ? elapsed * 5 / apex :
                            5 + (elapsed - apex) * 4 / (_jump.FlightMs - apex));
                    return true;
                }

                bool walking = !_jump.Running;
                byte landingAction = walking ? JumpWire.WalkLandingAction : JumpWire.LandingAction;
                if (_jumpRecovering)
                {
                    action = landingAction;
                    frame = (byte)Math.Min(6, 1 + (Time.Ticks - _jumpRecoveryStarted) * 6 / MovingRecoveryMs);
                    return true;
                }

                int takeoff = Math.Min(_jump.FlightMs / 6, 80);
                if (elapsed < takeoff)
                {
                    action = walking ? JumpWire.WalkTakeoffAction : JumpWire.TakeoffAction;
                    frame = (byte)(elapsed * 4 / takeoff);
                }
                else if (elapsed < _jump.FlightMs)
                {
                    action = walking ? JumpWire.WalkAirAction : JumpWire.AirAction;
                    frame = AirborneFrame(_jump, elapsed, takeoff);
                }
                else
                {
                    action = landingAction;
                }
                return true;
            }

            int air = elapsed - _jump.PreparationMs;
            int recovery = air - _jump.FlightMs;
            action = JumpWire.StandingAction;
            const int recoveryFrames = 7;
            frame = (byte)(air < 0 ? elapsed * 3 / _jump.PreparationMs :
                recovery < 0 ? 3 + air * 10 / _jump.FlightMs :
                13 + Math.Min(recoveryFrames - 1, recovery * recoveryFrames / _jump.PostLandingMs));
            return true;
        }

        internal static byte AirborneFrame(CharacterJump jump, int elapsed, int takeoff)
        {
            int flight = jump.FlightMs;
            if (flight - takeoff < 2)
                return 18;

            int apex = Math.Clamp(jump.ApexMs, takeoff + 1, flight - 1);
            int loopRadius = Math.Min(Math.Min(apex - takeoff, flight - apex) / 2, flight / 5);
            if (flight <= 450 || loopRadius < 30)
            {
                return (byte)(elapsed < apex ? (elapsed - takeoff) * 5 / (apex - takeoff) :
                    14 + (elapsed - apex) * 5 / (flight - apex));
            }

            int loopStart = apex - loopRadius;
            int fallStart = apex + loopRadius;
            if (elapsed < loopStart)
                return (byte)((elapsed - takeoff) * 5 / (loopStart - takeoff));
            if (elapsed >= fallStart)
                return (byte)(14 + (elapsed - fallStart) * 5 / (flight - fallStart));

            int loopMs = fallStart - loopStart;
            int cycles = Math.Max(1, (loopMs + 100) / 250);
            return (byte)(5 + (elapsed - loopStart) * (cycles * 8) / loopMs % 8);
        }
    }
}
