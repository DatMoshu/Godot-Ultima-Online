// SPDX-License-Identifier: BSD-2-Clause

using System;
using GUO.Compat;
using GUO.Configuration;
using GUO.Game.Data;
using GUO.Game.GameObjects;
using GUO.Game.Managers;
using GUO.Game.UI.Gumps;
using GUO.Input;
using GUO.Network;
using GUO.Platform.Sdl;
using GUO.Renderer;
using GUO.Renderer.Uohd;
using GUO.Utility;
using GUO.Utility.Logging;
using Uohd.Ships;

namespace GUO.Game.Scenes
{
    /// <summary>
    ///     PORT DEVIATION (GUO): the scene's side of the UOHD views and connections (ADR-0062): steering,
    ///     the jump key, bed clicks, the roof policy's redraw trigger and the 3D view's lifetime.
    /// </summary>
    /// <remarks>
    ///     <see cref="UsesUohdControls" /> is false in the original view of an ordinary shard, where
    ///     ClassicUO's own mouse and arrow walking in GameScene.cs and GameSceneInputHandler.cs runs.
    /// </remarks>
    internal partial class GameScene
    {
        private WorldView _worldView;
        internal WorldView WorldView => _worldView;

        private bool UsesUohdControls => _worldView != null || NetClient.Socket.PacketsTable?.UsesUohdProtocol == true;

        /// <summary>One update of auto-walk, helm, mouse and arrow movement; false leaves all of it to ClassicUO's code.</summary>
        private bool UpdateUohdControls(Profile profile)
        {
            if (!UsesUohdControls)
            {
                // The arrows were driving a classic boat when the 3D view closed.
                if (_legacyBoatKeys && _boatIsMoving)
                {
                    _boatIsMoving = false;
                    _world.BoatMovingManager.MoveRequest(_lastBoatDirection, 0);
                }

                _legacyBoatKeys = _turnHeld = false;

                return false;
            }

            _world.Ships.Update();
            BeginHeadingLock(profile);

            // While piloting a subtile ship, arrows drive the helm.
            if (_world.Ships.Piloting) DriveShip();
            else _world.Player.Pathfinder.ProcessAutoWalk();

            _world.DelayedObjectClickManager.Update();
            MoveCharacterByArrows(profile);
            FollowHeading();

            return true;
        }

        // The mouse half of UpdateUohdControls: undoes camera rotation and foreshortening for walking and helming.
        private bool MoveCharacterByMouseUohd()
        {
            if (!(_rightMousePressed || _continueRunning) || !_world.InGame)
            {
                return false;
            }

            if (_world.Player.Pathfinder.AutoWalking)
            {
                _world.Player.Pathfinder.StopAutoWalk();
            }

            int x = Camera.Bounds.X + (Camera.Bounds.Width >> 1);
            int y = Camera.Bounds.Y + (Camera.Bounds.Height >> 1);

            if (_headingLock != null)
            {
                SteerMouse(x, y);

                return true;
            }

            double mouseRange = MathHelper.Hypotenuse(x - Mouse.Position.X, y - Mouse.Position.Y);
            bool run = mouseRange >= 190;
            var aimDelta = _worldView?.MovementVector(Mouse.Position.X - x, Mouse.Position.Y - y)
                ?? new Point(Mouse.Position.X - x, Mouse.Position.Y - y);
            int heading = ShipClientMath.AimHeadingFromMapDelta(aimDelta.X + aimDelta.Y, aimDelta.Y - aimDelta.X);

            if (_world.Ships.Piloting)
            {
                _world.Ships.Control(0, 0, mouseRange < 12 ? -1 : heading);

                return true;
            }

            // Pilots steer in world space. Passengers walk on the unrotated server multi.
            heading -= DeckYawTenths();
            Direction direction = _worldView == null
                ? (Direction)((GameCursor.GetMouseDirection(x, y, Mouse.Position.X, Mouse.Position.Y, 1) - 1) & 7)
                : (Direction)((int)MathF.Round(heading / 450f) & 7);

            if (_world.Player.IsDrivingBoat)
            {
                DriveLegacyBoat(direction, run);
            }
            else if (_world.Player.UsesSubTileMovement)
            {
                if (aimDelta != Point.Zero)
                    _world.Player.WalkFine((byte)((int)MathF.Round(heading / 225f) & 15), run);
            }
            else
            {
                _world.Player.Walk(direction, run);
            }

            return true;
        }

        private void WalkScreenDirection(Direction dir, bool run)
        {
            float angle = (int)dir * 45;
            if (!_flags[4])
            {
                float yaw = _worldView?.Yaw ?? 45;
                angle += (_headingLock?.ArrowYaw(yaw) ?? yaw) - 45 - DeckYawTenths() / 10f;
            }
            if (_world.Player.UsesSubTileMovement)
                _world.Player.WalkFine((byte)((int)MathF.Round(angle / 22.5f) & 15), run);
            else
                _world.Player.Walk((Direction)((int)MathF.Round(angle / 45) & 7), run);
        }

        private int DeckYawTenths() => _worldView != null && _world.Ships.Find(_world.Player) is { } track
            ? (int)MathF.Round(track.Yaw * (1800f / MathF.PI)) : 0;

        // Space jumps on a UOHD shard when the player turned it on: claimed before Godot forwards the
        // character to chat. A held press can aim one jump with a world click.
        private bool _jumpKeyHeld, _jumpClickConsumed;

        private bool CanUseJumpKey()
        {
            var chat = UIManager.SystemChat;
            return _world.InGame && NetClient.Socket.PacketsTable?.UsesUohdProtocol == true
                && ProfileManager.CurrentProfile.UohdJumpKey
                && !UIManager.IsModalOpen && !Keyboard.Ctrl && !Keyboard.Alt && !Keyboard.Shift
                && (UIManager.KeyboardFocusControl == null || UIManager.KeyboardFocusControl == chat?.TextBoxControl)
                && (chat == null || chat.Mode == ChatMode.Default && string.IsNullOrEmpty(chat.TextBoxControl.Text)
                    && !(chat.IsActive && ProfileManager.CurrentProfile.ActivateChatAfterEnter))
                && _world.Macros.FindMacro(SDL.SDL_Keycode.SDLK_SPACE, false, false, false) == null;
        }

        internal bool TryArmJumpKey(SDL.SDL_KeyboardEvent e)
        {
            if ((SDL.SDL_Keycode)e.key != SDL.SDL_Keycode.SDLK_SPACE) return false;
            if (e.repeat || _jumpKeyHeld) return _jumpKeyHeld;
            if (!CanUseJumpKey()) return false;
            _jumpClickConsumed = false;
            return _jumpKeyHeld = true;
        }

        internal void CancelJumpKey() => _jumpKeyHeld = _jumpClickConsumed = false;

        internal bool TryDoubleClickBed(GameObject selected)
        {
            var player = _world.Player;
            if (player == null || !player.BedPoseEnabled || !NetClient.Socket.PacketsTable.UsesUohdProtocol ||
                _world.Ships.Piloting || player.JumpBlocksMovement) return false;

            // A seated or reclining player can cover the mattress in the pick buffer.
            if (ReferenceEquals(selected, player))
                selected = player.BedPose == BedPoseKind.Lying ? player.LyingBed : player.SittingBed;
            if (!player.FindReachableBedPiece(selected, out var bed)) return false;

            if (player.BedPose == BedPoseKind.Lying)
            {
                player.ClearBedPose();
                NetClient.Socket.Send(Uohd.BedPose.BedWire.ClearMessage(request: true));
            }
            else
            {
                uint serial = bed is Item item ? item.Serial : 0;
                NetClient.Socket.Send(Uohd.BedPose.BedWire.LieMessage(true, 0, serial, bed.Graphic,
                    bed.X, bed.Y, bed.Z, bed.GroundSubX, bed.GroundSubY));
            }
            _world.DelayedObjectClickManager.Clear();
            return true;
        }

        private bool _localRoofPeeling, _peelFallback, _peelDrawRoofs;

        // Room-aware peeling replaces the height cut, so a change of its policy or of the roofs setting
        // has to redraw without a step. False where the 3D views are not offered.
        private bool RoofPeelingChanged()
        {
            if (!WorldView.Offered) return false;

            bool enabled = _world.RoofPeeling.Enabled, fallback = _world.RoofPeeling.ClassicFallback;
            bool drawRoofs = ProfileManager.CurrentProfile.DrawRoofs;
            bool changed = _localRoofPeeling != enabled || _peelFallback != fallback || enabled && _peelDrawRoofs != drawRoofs;
            (_localRoofPeeling, _peelFallback, _peelDrawRoofs) = (enabled, fallback, drawRoofs);

            return changed;
        }

        // A view that fails gives way to the original one and says so. The saved setting would otherwise leave the
        // world black at every login.
        private bool DrawWorldView(UltimaBatcher2D batcher, RenderTargets targets, WorldProjection projection)
        {
            try
            {
                GetViewPort();
                _worldView ??= new WorldView(targets.WorldRenderTarget.Parent);
                RenderedObjectsCount = _worldView.Draw(_world, Camera, batcher, targets, projection, _maxZ, _maxGroundZ, _noDrawRoofs);
                UpdateWorldViewNames();
                // As in DrawWorld: what the pad's radar has chosen counts as under the mouse.
                if (GUO.Input.Gamepad.PadRadar.Highlight is BaseGameObject choice) SelectedObject.Object = choice;

                return true;
            }
            catch (Exception error)
            {
                Log.Error($"[UOHD] The 3D view failed: {error}");
                ProfileManager.CurrentProfile.UohdView = (int)WorldProjection.Original;
                UIManager.GetGump<OptionsGump>()?.SyncViewMode();
                GameActions.Print(_world, "The 3D view ran into an error. You are back in the original view. Please send a feedback report.", 0x21);
                ReleaseWorldView();

                return false;
            }
        }

        // Names over people and things while Ctrl+Shift is held or names are switched on. The original does this at the
        // start of FillGameObjectList and on its walk over the tiles, which a 3D view does not take.
        private void UpdateWorldViewNames()
        {
            var manager = _world.NameOverHeadManager;
            bool held = Keyboard.Ctrl && Keyboard.Shift, names = manager.IsToggled || held;
            if (names != _useObjectHandles)
            {
                _useObjectHandles = names;
                if (names) manager.Open();
                else manager.Close();
            }
            if (names && manager.IsToggled) manager.SetMenuVisible(held);
            foreach (var mobile in _worldView.People) UpdateObjectHandles(mobile, names);
            foreach (var thing in _worldView.Things) UpdateObjectHandles(thing, names);
        }

        // Rain, snow and the drag-select box lie over the finished picture in every view.
        private void DrawOverWorldView(UltimaBatcher2D batcher, RenderTargets targets)
        {
            batcher.SetRenderTarget(targets.WorldRenderTarget);
            batcher.Begin(WorldView.Canvas(Camera));
            _world.Weather.Draw(batcher, 0, 0, MAX_LAYER_DEPTH - 1);
            DrawSelection(batcher, MAX_LAYER_DEPTH);
            batcher.End();
            batcher.SetRenderTarget(null);
        }

        private void ReleaseWorldView()
        {
            if (_worldView == null) return;
            _headingLock = null;
            _worldView.Dispose();
            _worldView = null;
            UpdateDrawPosition = true;
        }
    }
}
