// SPDX-License-Identifier: BSD-2-Clause

using System;
using System.Linq;
using GUO.Configuration;
using GUO.Game.Data;
using GUO.Game.GameObjects;
using GUO.Game.Managers;
using GUO.Game.UI.Gumps;
using GUO.Input;
using GUO.Renderer;
using GUO.Assets;
using GUO.Network;
using GUO.Resources;
using GUO.Utility;
using GUO.Compat;
using GUO.Platform.Sdl;
using MathHelper = GUO.Utility.MathHelper;

namespace GUO.Game.Scenes
{
    internal partial class GameScene
    {
        private bool _boatRun,
            _boatIsMoving;
        private readonly bool[] _flags = new bool[5];
        private bool _followingMode;
        private uint _followingTarget;
        private uint _holdMouse2secOverItemTime;
        private bool _isMouseLeftDown;
        private bool _isSelectionActive;
        private Direction _lastBoatDirection;
        private bool _requestedWarMode;
        private bool _rightMousePressed,
            _continueRunning;
        private Point _selectionStart,
            _selectionEnd;
        private int AnchorOffset => ProfileManager.CurrentProfile.DragSelectAsAnchor ? 0 : 2;

        // PORT DEVIATION (GUO): claim Space before Godot forwards its Unicode
        // character to chat. A held press can aim one jump with a world click.
        private bool _jumpKeyHeld, _jumpClickConsumed;

        private bool CanUseJumpKey()
        {
            var chat = UIManager.SystemChat;
            return _world.InGame && NetClient.Socket.PacketsTable?.UsesUohdProtocol == true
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

        private bool MoveCharacterByMouseInput()
        {
            if ((_rightMousePressed || _continueRunning) && _world.InGame) // && !Pathfinder.AutoWalking)
            {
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

                // PORT DEVIATION (GUO): undo camera rotation and foreshortening for walking and helming.
                var aimDelta = _worldView?.MovementVector(Mouse.Position.X - x, Mouse.Position.Y - y)
                    ?? new Point(Mouse.Position.X - x, Mouse.Position.Y - y);
                int heading = Uohd.Ships.ShipClientMath.AimHeadingFromMapDelta(
                    aimDelta.X + aimDelta.Y, aimDelta.Y - aimDelta.X);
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
                else _world.Player.Walk(direction, run);

                return true;
            }

            return false;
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

        private bool CanDragSelectOnObject(GameObject obj)
        {
            return obj is null
                || obj is Static
                || obj is Land
                || obj is Multi
                || obj is Item tmpitem && tmpitem.IsLocked;
        }

        private bool DragSelectModifierActive()
        {
            // src: https://github.com/andreakarasho/ClassicUO/issues/621
            // drag-select should be disabled when using nameplates
            if (Keyboard.Ctrl && Keyboard.Shift)
            {
                return false;
            }

            if (ProfileManager.CurrentProfile.DragSelectModifierKey == 0)
            {
                return true;
            }

            if (ProfileManager.CurrentProfile.DragSelectModifierKey == 1 && Keyboard.Ctrl)
            {
                return true;
            }

            if (ProfileManager.CurrentProfile.DragSelectModifierKey == 2 && Keyboard.Shift)
            {
                return true;
            }

            return false;
        }

        private void DoDragSelect()
        {
            if (_selectionStart.X > Mouse.Position.X)
            {
                _selectionEnd.X = _selectionStart.X;
                _selectionStart.X = Mouse.Position.X;
            }
            else
            {
                _selectionEnd.X = Mouse.Position.X;
            }

            if (_selectionStart.Y > Mouse.Position.Y)
            {
                _selectionEnd.Y = _selectionStart.Y;
                _selectionStart.Y = Mouse.Position.Y;
            }
            else
            {
                _selectionEnd.Y = Mouse.Position.Y;
            }

            _rectangleObj.X = _selectionStart.X - Camera.Bounds.X;
            _rectangleObj.Y = _selectionStart.Y - Camera.Bounds.Y;
            _rectangleObj.Width = _selectionEnd.X - Camera.Bounds.X - _rectangleObj.X;
            _rectangleObj.Height = _selectionEnd.Y - Camera.Bounds.Y - _rectangleObj.Y;

            int finalX = ProfileManager.CurrentProfile.DragSelectStartX;
            int finalY = ProfileManager.CurrentProfile.DragSelectStartY;

            bool useCHB = ProfileManager.CurrentProfile.CustomBarsToggled;

            Rectangle rect;

            if (useCHB)
            {
                rect = new Rectangle(
                    0,
                    0,
                    HealthBarGumpCustom.HPB_BAR_WIDTH,
                    HealthBarGumpCustom.HPB_HEIGHT_MULTILINE
                );
            }
            else
            {
                rect = Client.Game.UO.Gumps.GetGump(0x0804).UV;
            }

            foreach (Mobile mobile in _world.Mobiles.Values)
            {
                if (ProfileManager.CurrentProfile.DragSelectHumanoidsOnly && !mobile.IsHuman)
                    continue;

                // Skip if is Renamable (follower), or non-hostile notoriety
                if (ProfileManager.CurrentProfile.DragSelectHostileOnly && (mobile.IsRenamable || mobile.NotorietyFlag is NotorietyFlag.Ally or NotorietyFlag.Innocent or NotorietyFlag.Invulnerable))
                    continue;

                Point p = mobile.RealScreenPosition;

                p.X += (int)mobile.Offset.X + 22 + 5;
                p.Y += (int)(mobile.Offset.Y - mobile.Offset.Z) + 12 * AnchorOffset;
                p.X -= mobile.FrameInfo.X;
                p.Y -= mobile.FrameInfo.Y;

                Point size = new Point(p.X + mobile.FrameInfo.Width, p.Y + mobile.FrameInfo.Height);

                p = Camera.WorldToScreen(p);
                _rectanglePlayer.X = p.X;
                _rectanglePlayer.Y = p.Y;

                size = Camera.WorldToScreen(size);
                _rectanglePlayer.Width = size.X - p.X;
                _rectanglePlayer.Height = size.Y - p.Y;

                if (_rectangleObj.Intersects(_rectanglePlayer))
                {
                    if (mobile != _world.Player)
                    {
                        if (UIManager.GetGump<BaseHealthBarGump>(mobile) != null)
                        {
                            continue;
                        }

                        BaseHealthBarGump hbgc;

                        if (useCHB)
                        {
                            hbgc = new HealthBarGumpCustom(_world, mobile);
                        }
                        else
                        {
                            hbgc = new HealthBarGump(_world, mobile);
                        }

                        if (finalY >= Camera.Bounds.Bottom - 20)
                        {
                            finalY = ProfileManager.CurrentProfile.DragSelectStartY;
                            finalX += rect.Width + 2;
                        }

                        if (finalX >= Camera.Bounds.Right - 20)
                        {
                            finalX = ProfileManager.CurrentProfile.DragSelectStartX;
                        }

                        hbgc.X = finalX;
                        hbgc.Y = finalY;

                        foreach (
                            BaseHealthBarGump bar in UIManager.Gumps
                                .OfType<BaseHealthBarGump>()
                                //.OrderBy(s => mobile.NotorietyFlag)
                                //.OrderBy(s => s.ScreenCoordinateX) ///testing placement SYRUPZ SYRUPZ SYRUPZ
                                .OrderBy(s => s.ScreenCoordinateX)
                                .ThenBy(s => s.ScreenCoordinateY)
                        )
                        {
                            if (bar.Bounds.Intersects(hbgc.Bounds))
                            {
                                finalY = bar.Bounds.Bottom + AnchorOffset;

                                if (finalY >= Camera.Bounds.Bottom - 100)
                                {
                                    finalY = ProfileManager.CurrentProfile.DragSelectStartY;
                                    finalX = bar.Bounds.Right + AnchorOffset;
                                }

                                if (finalX >= Camera.Bounds.Right - 100)
                                {
                                    finalX = ProfileManager.CurrentProfile.DragSelectStartX;
                                }

                                hbgc.X = finalX;
                                hbgc.Y = finalY;
                                if (ProfileManager.CurrentProfile.DragSelectAsAnchor)
                                    hbgc.TryAttacheToExist();
                            }
                        }

                        if (!ProfileManager.CurrentProfile.DragSelectAsAnchor)
                            finalY += rect.Height + 2;

                        UIManager.Add(hbgc);

                        hbgc.SetInScreen();
                    }
                }
            }

            _isSelectionActive = false;
        }

        internal override bool OnMouseDown(MouseButtonType button)
        {
            if (OverviewActive) return true; // PORT DEVIATION (GUO): overview is view-only, ADR-0045
            switch (button)
            {
                case MouseButtonType.Left:
                    return OnLeftMouseDown();
                case MouseButtonType.Right:
                    return OnRightMouseDown();
                case MouseButtonType.Middle:
                case MouseButtonType.XButton1:
                case MouseButtonType.XButton2:
                    return OnExtraMouseDown(button);
            }

            return false;
        }

        internal override bool OnMouseUp(MouseButtonType button)
        {
            // PORT DEVIATION (GUO): still deliver right-button release to stop prior movement.
            if (OverviewActive && button != MouseButtonType.Right) return true;
            switch (button)
            {
                case MouseButtonType.Left:
                    return OnLeftMouseUp();
                case MouseButtonType.Right:
                    return OnRightMouseUp();
                case MouseButtonType.Middle:
                case MouseButtonType.XButton1:
                case MouseButtonType.XButton2:
                    return OnExtraMouseUp(button);
            }

            return false;
        }

        internal override bool OnMouseDoubleClick(MouseButtonType button)
        {
            if (OverviewActive) return true; // PORT DEVIATION (GUO): overview is view-only, ADR-0045
            switch (button)
            {
                case MouseButtonType.Left:
                    return OnLeftMouseDoubleClick();
                case MouseButtonType.Right:
                    return OnRightMouseDoubleClick();
            }

            return false;
        }

        private bool OnLeftMouseDown()
        {
            if (
                UIManager.PopupMenu != null
                && !UIManager.PopupMenu.Bounds.Contains(Mouse.Position.X, Mouse.Position.Y)
            )
            {
                UIManager.ShowGamePopup(null);
            }

            if (!UIManager.IsMouseOverWorld)
            {
                return false;
            }

            if (_jumpKeyHeld && !_jumpClickConsumed && CanUseJumpKey() && !_world.TargetManager.IsTargeting
                && _world.CustomHouseManager == null && !Client.Game.UO.GameCursor.ItemHold.Enabled
                && SelectedObject.Object is GameObject tile && _world.Player.RequestJump(tile.X, tile.Y))
            {
                _jumpClickConsumed = true;
                return true;
            }

            if (_world.CustomHouseManager != null)
            {
                _isMouseLeftDown = true;

                if (
                    _world.TargetManager.IsTargeting
                    && _world.TargetManager.TargetingState == CursorTarget.MultiPlacement
                    && (
                        _world.CustomHouseManager.SelectedGraphic != 0
                        || _world.CustomHouseManager.Erasing
                        || _world.CustomHouseManager.SeekTile
                    )
                    && SelectedObject.Object is GameObject obj
                )
                {
                    _world.CustomHouseManager.OnTargetWorld(obj);
                    _lastSelectedMultiPositionInHouseCustomization.X = obj.X;
                    _lastSelectedMultiPositionInHouseCustomization.Y = obj.Y;
                }
            }
            else
            {
                SelectedObject.LastLeftDownObject = SelectedObject.Object;

                if (ProfileManager.CurrentProfile.EnableDragSelect && DragSelectModifierActive())
                {
                    if (CanDragSelectOnObject(SelectedObject.Object as GameObject))
                    {
                        _selectionStart = Mouse.Position;
                        _isSelectionActive = true;
                    }
                }
                else
                {
                    _isMouseLeftDown = true;
                    _holdMouse2secOverItemTime = Time.Ticks;
                }
            }

            return true;
        }

        private bool OnLeftMouseUp()
        {
            if (_jumpClickConsumed)
            {
                if (!_jumpKeyHeld) _jumpClickConsumed = false;
                return true;
            }
            if (
                UIManager.PopupMenu != null
                && !UIManager.PopupMenu.Bounds.Contains(Mouse.Position.X, Mouse.Position.Y)
            )
            {
                UIManager.ShowGamePopup(null);
            }

            if (_isMouseLeftDown)
            {
                _isMouseLeftDown = false;
                _holdMouse2secOverItemTime = 0;
            }

            //  drag-select code comes first to allow selection finish on mouseup outside of viewport
            if (_selectionStart.X == Mouse.Position.X && _selectionStart.Y == Mouse.Position.Y)
            {
                _isSelectionActive = false;
            }

            if (_isSelectionActive)
            {
                DoDragSelect();

                return true;
            }

            if (!UIManager.IsMouseOverWorld)
            {
                return false;
            }

            if (UIManager.SystemChat != null && !UIManager.SystemChat.IsFocused)
            {
                UIManager.KeyboardFocusControl = null;
                UIManager.SystemChat.SetFocus();
            }

            if (!ProfileManager.CurrentProfile.DisableAutoMove && _rightMousePressed)
            {
                _continueRunning = true;
            }

            BaseGameObject lastObj = SelectedObject.Object;
            SelectedObject.LastLeftDownObject = null;

            if (_world.Ships.Piloting && !UIManager.IsDragging && !_world.TargetManager.IsTargeting
                && !Client.Game.UO.GameCursor.ItemHold.Enabled && lastObj is Multi deck && _world.Ships.ClickDeck(deck))
            {
                _continueRunning = false;
                _world.DelayedObjectClickManager.Clear();
                return true;
            }

            if (UIManager.IsDragging)
            {
                return false;
            }

            if (
                Client.Game.UO.GameCursor.ItemHold.Enabled
                && !Client.Game.UO.GameCursor.ItemHold.IsFixedPosition
            )
            {
                uint drop_container = 0xFFFF_FFFF;
                bool can_drop = false;
                ushort dropX = 0;
                ushort dropY = 0;
                sbyte dropZ = 0;

                GameObject gobj = SelectedObject.Object as GameObject;

                if (gobj is Entity obj)
                {
                    can_drop = obj.Distance <= Constants.DRAG_ITEMS_DISTANCE;

                    if (can_drop)
                    {
                        if (obj is Item it && it.ItemData.IsContainer || obj is Mobile)
                        {
                            dropX = 0xFFFF;
                            dropY = 0xFFFF;
                            dropZ = 0;
                            drop_container = obj.Serial;
                        }
                        else if (
                            obj is Item it2
                            && (
                                it2.ItemData.IsSurface
                                || it2.ItemData.IsStackable
                                    && it2.Graphic == Client.Game.UO.GameCursor.ItemHold.Graphic
                            )
                        )
                        {
                            dropX = obj.X;
                            dropY = obj.Y;
                            dropZ = obj.Z;

                            if (it2.ItemData.IsSurface)
                            {
                                dropZ += (sbyte)(
                                    it2.ItemData.Height == 0xFF ? 0 : it2.ItemData.Height
                                );
                            }
                            else
                            {
                                drop_container = obj.Serial;
                            }
                        }
                    }
                    else
                    {
                        Client.Game.Audio.PlaySound(0x0051);
                    }
                }
                else if (gobj is Land || gobj is Static || gobj is Multi)
                {
                    can_drop = gobj.Distance <= Constants.DRAG_ITEMS_DISTANCE;

                    if (can_drop)
                    {
                        dropX = gobj.X;
                        dropY = gobj.Y;
                        dropZ = gobj.Z;

                        if (gobj is Land land) { }
                        else
                        {
                            ref StaticTiles itemData = ref Client.Game.UO.FileManager.TileData.StaticData[
                                gobj.Graphic
                            ];

                            if (itemData.IsSurface)
                            {
                                dropZ += (sbyte)(itemData.Height == 0xFF ? 0 : itemData.Height);
                            }
                        }
                    }
                    else
                    {
                        Client.Game.Audio.PlaySound(0x0051);
                    }
                }

                if (can_drop)
                {
                    if (drop_container == 0xFFFF_FFFF && dropX == 0 && dropY == 0)
                    {
                        can_drop = false;
                    }

                    if (can_drop)
                    {
                        GameActions.DropItem(
                            Client.Game.UO.GameCursor.ItemHold.Serial,
                            dropX,
                            dropY,
                            dropZ,
                            drop_container
                        );
                    }
                }
            }
            else if (_world.TargetManager.IsTargeting)
            {
                switch (_world.TargetManager.TargetingState)
                {
                    case CursorTarget.Grab:
                    case CursorTarget.SetGrabBag:
                    case CursorTarget.Position:
                    case CursorTarget.Object:
                    case CursorTarget.MultiPlacement when _world.CustomHouseManager == null:
                    case CursorTarget.CallbackTarget:
                    {
                            BaseGameObject obj = lastObj;

                            if (obj is TextObject ov)
                            {
                                obj = ov.Owner;
                            }

                            switch (obj)
                            {
                                case Entity ent:
                                    _world.TargetManager.Target(ent.Serial);

                                    break;

                                case Land land:
                                    _world.TargetManager.Target(
                                        0,
                                        land.X,
                                        land.Y,
                                        land.Z,
                                        land.TileData.IsWet
                                    );

                                    break;

                                case GameObject o:
                                    _world.TargetManager.Target(o.Graphic, o.X, o.Y, o.Z);

                                    break;
                            }
                        }

                        Mouse.LastLeftButtonClickTime = 0;

                        break;

                    case CursorTarget.SetTargetClientSide:

                        {
                            BaseGameObject obj = lastObj;

                            if (obj is TextObject ov)
                            {
                                obj = ov.Owner;
                            }
                            else if (obj is GameEffect eff && eff.Source != null)
                            {
                                obj = eff.Source;
                            }

                            switch (obj)
                            {
                                case Entity ent:
                                    _world.TargetManager.Target(ent.Serial);
                                    UIManager.Add(new InspectorGump(_world, ent));

                                    break;

                                case Land land:
                                    _world.TargetManager.Target(0, land.X, land.Y, land.Z);
                                    UIManager.Add(new InspectorGump(_world, land));

                                    break;

                                case GameObject o:
                                    _world.TargetManager.Target(o.Graphic, o.X, o.Y, o.Z);
                                    UIManager.Add(new InspectorGump(_world, o));

                                    break;
                            }

                            Mouse.LastLeftButtonClickTime = 0;
                        }

                        break;

                    case CursorTarget.HueCommandTarget:

                        if (SelectedObject.Object is Entity selectedEntity)
                        {
                            _world.CommandManager.OnHueTarget(selectedEntity);
                        }

                        break;
                    case CursorTarget.IgnorePlayerTarget:
                        if (SelectedObject.Object is Entity pmEntity)
                        {
                            _world.IgnoreManager.AddIgnoredTarget(pmEntity);
                        }
                        _world.TargetManager.CancelTarget();
                        break;
                }
            }
            else
            {
                GameObject obj = lastObj as GameObject;

                switch (obj)
                {
                    case Static st:
                        string name = StringHelper.GetPluralAdjustedString(
                            st.Name,
                            st.ItemData.Count > 1
                        );

                        if (string.IsNullOrEmpty(name))
                        {
                            name = Client.Game.UO.FileManager.Clilocs.GetString(
                                1020000 + st.Graphic,
                                st.ItemData.Name
                            );
                        }

                        _world.MessageManager.HandleMessage(
                            null,
                            name,
                            string.Empty,
                            0x03b2,
                            MessageType.Label,
                            3,
                            TextType.CLIENT
                        );

                        obj.AddMessage(MessageType.Label, name, 3, 0x03b2, false, TextType.CLIENT);

                        if (obj.TextContainer != null && obj.TextContainer.MaxSize != 1)
                        {
                            obj.TextContainer.MaxSize = 1;
                        }

                        break;

                    case Multi multi:
                        name = multi.Name;

                        if (string.IsNullOrEmpty(name))
                        {
                            name = Client.Game.UO.FileManager.Clilocs.GetString(
                                1020000 + multi.Graphic,
                                multi.ItemData.Name
                            );
                        }

                        _world.MessageManager.HandleMessage(
                            null,
                            name,
                            string.Empty,
                            0x03b2,
                            MessageType.Label,
                            3,
                            TextType.CLIENT
                        );

                        obj.AddMessage(MessageType.Label, name, 3, 0x03b2, false, TextType.CLIENT);

                        if (obj.TextContainer != null && obj.TextContainer.MaxSize == 5)
                        {
                            obj.TextContainer.MaxSize = 1;
                        }

                        break;

                    case Entity ent:

                        if (Keyboard.Alt && ent is Mobile)
                        {
                            _world.MessageManager.HandleMessage(
                                _world.Player,
                                ResGeneral.NowFollowing,
                                string.Empty,
                                0,
                                MessageType.Regular,
                                3,
                                TextType.CLIENT
                            );

                            _followingMode = true;
                            _followingTarget = ent;
                        }
                        else if (!_world.DelayedObjectClickManager.IsEnabled)
                        {
                            _world.DelayedObjectClickManager.Set(
                                ent.Serial,
                                Mouse.Position.X,
                                Mouse.Position.Y,
                                Time.Ticks + Mouse.MOUSE_DELAY_DOUBLE_CLICK
                            );
                        }

                        break;
                }
            }

            return true;
        }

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

        private bool OnLeftMouseDoubleClick()
        {
            if (_jumpKeyHeld) return OnLeftMouseDown();
            bool result = false;

            if (!UIManager.IsMouseOverWorld)
            {
                result = _world.DelayedObjectClickManager.IsEnabled;

                if (result)
                {
                    _world.DelayedObjectClickManager.Clear();

                    return false;
                }

                return false;
            }

            BaseGameObject obj = SelectedObject.Object;
            if (_world.Ships.Piloting && ReferenceEquals(obj, _world.Player))
            {
                _world.DelayedObjectClickManager.Clear();
                _world.Ships.Stand();
                return true;
            }

            if (obj is GameObject target && TryDoubleClickBed(target)) return true;

            switch (obj)
            {
                case Item item:
                    result = true;

                    if (!GameActions.OpenCorpse(_world, item))
                    {
                        GameActions.DoubleClick(_world, item);
                    }

                    break;

                case Mobile mob:
                    result = true;

                    if (_world.Player.InWarMode && _world.Player != mob)
                    {
                        GameActions.Attack(_world, mob);
                    }
                    else
                    {
                        GameActions.DoubleClick(_world, mob);
                    }

                    break;

                case TextObject msg when msg.Owner is Entity entity:
                    result = true;
                    GameActions.DoubleClick(_world, entity);

                    break;

                default:
                    _world.LastObject = 0;

                    break;
            }

            if (result)
            {
                _world.DelayedObjectClickManager.Clear();
            }

            return result;
        }

        private bool OnRightMouseDown()
        {
            if (
                UIManager.PopupMenu != null
                && !UIManager.PopupMenu.Bounds.Contains(Mouse.Position.X, Mouse.Position.Y)
            )
            {
                UIManager.ShowGamePopup(null);
            }

            if (!UIManager.IsMouseOverWorld)
            {
                return false;
            }

            _rightMousePressed = true;
            _headingLock?.StartMouse();
            _continueRunning = false;
            StopFollowing();
            if (_world.Ships.Piloting) DriveShip();

            return true;
        }

        private bool OnRightMouseUp()
        {
            if (
                UIManager.PopupMenu != null
                && !UIManager.PopupMenu.Bounds.Contains(Mouse.Position.X, Mouse.Position.Y)
            )
            {
                UIManager.ShowGamePopup(null);
            }

            _rightMousePressed = false;
            if (_world.Ships.Piloting) DriveShip();

            if (_boatIsMoving)
            {
                _boatIsMoving = false;
                _world.BoatMovingManager.MoveRequest(_world.Player.Direction, 0);
            }

            return UIManager.IsMouseOverWorld;
        }

        private bool OnRightMouseDoubleClick()
        {
            // Let GodotInput dispatch a normal down/up pair instead of starting pathfinding.
            if (_world.Ships.Piloting) return false;
            if (!UIManager.IsMouseOverWorld)
            {
                return false;
            }

            if (ProfileManager.CurrentProfile.EnablePathfind && !_world.Player.Pathfinder.AutoWalking)
            {
                if (ProfileManager.CurrentProfile.UseShiftToPathfind && !Keyboard.Shift)
                {
                    return false;
                }

                if (SelectedObject.Object is GameObject obj)
                {
                    if (obj is Static || obj is Multi || obj is Item)
                    {
                        // previously we only triggered the pathfinder if the target was a surface
                        // now we trigger it always and the pathfinder decides if the target is blocked and then only walks next to it
                        if (_world.Player.Pathfinder.WalkTo(obj.X, obj.Y, obj.Z, 0))
                        {
                            _world.Player.AddMessage(
                                MessageType.Label,
                                ResGeneral.Pathfinding,
                                3,
                                0,
                                false,
                                TextType.CLIENT
                            );

                            return true;
                        }
                    }
                    else if (obj is Land && _world.Player.Pathfinder.WalkTo(obj.X, obj.Y, obj.Z, 0))
                    {
                        _world.Player.AddMessage(
                            MessageType.Label,
                            ResGeneral.Pathfinding,
                            3,
                            0,
                            false,
                            TextType.CLIENT
                        );

                        return true;
                    }
                }

                //if (SelectedObject.Object is Land || GameObjectHelper.TryGetStaticData(SelectedObject.Object as GameObject, out var itemdata) && itemdata.IsSurface)
                //{
                //    if (SelectedObject.Object is GameObject obj && Pathfinder.WalkTo(obj.X, obj.Y, obj.Z, 0))
                //    {

                //    }
                //}
            }

            return false;
        }

        private bool OnExtraMouseDown(MouseButtonType button)
        {
            if (CanExecuteMacro())
            {
                Macro macro = _world.Macros.FindMacro(button, Keyboard.Alt, Keyboard.Ctrl, Keyboard.Shift);

                if (macro != null && button != MouseButtonType.None)
                {
                    if (macro.Items is MacroObject mac)
                    {
                        if (mac.Code == MacroType.LookAtMouse)
                        {
                            Client.Game.Scene.Camera.PeekingToMouse = true;

                            if (mac.SubCode == MacroSubType.LookBackwards)
                            {
                                Client.Game.Scene.Camera.PeekBackwards = true;
                            }

                            return true;
                        }

                        ExecuteMacro(mac);

                        return true;
                    }
                }
            }

            return false;
        }

        private bool OnExtraMouseUp(MouseButtonType button)
        {
            if (Client.Game.Scene.Camera.PeekingToMouse)
            {
                Macro macro = _world.Macros.FindMacro(button, Keyboard.Alt, Keyboard.Ctrl, Keyboard.Shift);

                if (
                    macro != null
                    && macro.Items is MacroObject mac
                    && mac.Code == MacroType.LookAtMouse
                )
                {
                    Client.Game.Scene.Camera.PeekingToMouse = Client
                        .Game
                        .Scene
                        .Camera
                        .PeekBackwards = false;
                }

                return true;
            }

            return false;
        }

        internal override bool OnMouseWheel(bool up)
        {
            if (_worldView != null && UIManager.IsMouseOverWorld && Keyboard.Alt)
            {
                _worldView.Orbit(up, Keyboard.Shift);
                return true;
            }

            if (Keyboard.Ctrl && Client.Game.UO.GameCursor.ItemHold.Enabled)
            {
                if (!up && !Client.Game.UO.GameCursor.ItemHold.IsFixedPosition)
                {
                    Client.Game.UO.GameCursor.ItemHold.IsFixedPosition = true;
                    Client.Game.UO.GameCursor.ItemHold.IgnoreFixedPosition = true;
                    Client.Game.UO.GameCursor.ItemHold.FixedX = Mouse.Position.X;
                    Client.Game.UO.GameCursor.ItemHold.FixedY = Mouse.Position.Y;
                }

                if (Client.Game.UO.GameCursor.ItemHold.IgnoreFixedPosition)
                {
                    return true;
                }
            }

            if (CanExecuteMacro())
            {
                Macro macro = _world.Macros.FindMacro(up, Keyboard.Alt, Keyboard.Ctrl, Keyboard.Shift);

                if (macro != null)
                {
                    if (macro.Items is MacroObject mac)
                    {
                        ExecuteMacro(mac);

                        return true;
                    }
                }
            }

            if (!UIManager.IsMouseOverWorld)
            {
                return false;
            }

            if (Keyboard.Ctrl && ProfileManager.CurrentProfile.EnableMousewheelScaleZoom)
            {
                // PORT DEVIATION (GUO): ADR-0045, accelerate only the explicit overview range.
                if (OverviewEnabled)
                {
                    EnsureOverviewZoomRange();
                    Camera.Zoom = WorldOverview.WheelZoom(Camera.Zoom, up, Camera.ZoomStep);
                    return true;
                }
                if (up)
                {
                    Camera.ZoomIn();
                }
                else
                {
                    Camera.ZoomOut();
                }

                return true;
            }

            return false;
        }

        internal override bool OnMouseDragging()
        {
            if (OverviewActive) return true; // PORT DEVIATION (GUO): overview is view-only, ADR-0045
            if (!UIManager.IsMouseOverWorld)
            {
                return false;
            }

            bool ok = true;

            if (Mouse.LButtonPressed && !Client.Game.UO.GameCursor.ItemHold.Enabled)
            {
                Point offset = Mouse.LDragOffset;

                if (
                    !Client.Game.UO.GameCursor.IsDraggingCursorForced
                    && // don't trigger "sallos ez grab" when dragging wmap or skill
                    !_isSelectionActive
                    && // and ofc when selection is enabled
                    (
                        Math.Abs(offset.X) > Constants.MIN_PICKUP_DRAG_DISTANCE_PIXELS
                        || Math.Abs(offset.Y) > Constants.MIN_PICKUP_DRAG_DISTANCE_PIXELS
                    )
                )
                {
                    Entity obj;

                    if (
                        ProfileManager.CurrentProfile.SallosEasyGrab
                        && SelectedObject.Object is Entity ent
                        && SelectedObject.LastLeftDownObject == null
                    )
                    {
                        obj = ent;
                    }
                    else
                    {
                        obj = SelectedObject.LastLeftDownObject as Entity;
                    }

                    if (obj != null)
                    {
                        if (SerialHelper.IsMobile(obj.Serial) || obj is Item it && it.IsDamageable)
                        {
                            BaseHealthBarGump customgump = UIManager.GetGump<BaseHealthBarGump>(
                                obj
                            );
                            customgump?.Dispose();

                            if (obj == _world.Player && ProfileManager.CurrentProfile.StatusGumpBarMutuallyExclusive)
                            {
                                StatusGumpBase.GetStatusGump()?.Dispose();
                            }

                            if (ProfileManager.CurrentProfile.CustomBarsToggled)
                            {
                                Rectangle rect = new Rectangle(
                                    0,
                                    0,
                                    HealthBarGumpCustom.HPB_WIDTH,
                                    HealthBarGumpCustom.HPB_HEIGHT_SINGLELINE
                                );

                                UIManager.Add(
                                    customgump = new HealthBarGumpCustom(_world, obj)
                                    {
                                        X = Mouse.LClickPosition.X - (rect.Width >> 1),
                                        Y = Mouse.LClickPosition.Y - (rect.Height >> 1)
                                    }
                                );
                            }
                            else
                            {
                                var bounds = Client.Game.UO.Gumps.GetGump(0x0804).UV;

                                UIManager.Add(
                                    customgump = new HealthBarGump(_world, obj)
                                    {
                                        X = Mouse.LClickPosition.X - (bounds.Width >> 1),
                                        Y = Mouse.LClickPosition.Y - (bounds.Height >> 1)
                                    }
                                );
                            }

                            UIManager.AttemptDragControl(customgump, true);
                            ok = false;
                        }
                        else if (obj is Item item)
                        {
                            GameActions.PickUp(_world, item, Mouse.Position.X, Mouse.Position.Y);
                        }
                    }

                    SelectedObject.LastLeftDownObject = null;
                }
            }

            return ok;
        }

        internal override void OnKeyDown(SDL.SDL_KeyboardEvent e)
        {
            SDL.SDL_Keycode keycode = (SDL.SDL_Keycode)e.key;

            if (keycode == SDL.SDL_Keycode.SDLK_TAB && e.repeat)
            {
                return;
            }

            // PORT DEVIATION (GUO): Esc stands up from the subtile ship helm.
            if (keycode == SDL.SDL_Keycode.SDLK_ESCAPE && _world.Ships.Piloting)
            {
                _world.Ships.Stand();
                return;
            }

            if (keycode == SDL.SDL_Keycode.SDLK_ESCAPE && _world.TargetManager.IsTargeting)
            {
                _world.TargetManager.CancelTarget();
            }

            if (UIManager.KeyboardFocusControl != UIManager.SystemChat.TextBoxControl)
            {
                return;
            }

            switch (keycode)
            {
                case SDL.SDL_Keycode.SDLK_ESCAPE:

                    if (_world.Player.Pathfinder.AutoWalking && _world.Player.Pathfinder.PathindingCanBeCancelled)
                    {
                        _world.Player.Pathfinder.StopAutoWalk();
                    }

                    break;

                case SDL.SDL_Keycode.SDLK_TAB when !ProfileManager.CurrentProfile.DisableTabBtn:

                    if (ProfileManager.CurrentProfile.HoldDownKeyTab)
                    {
                        if (!_requestedWarMode)
                        {
                            _requestedWarMode = true;

                            if (!_world.Player.InWarMode)
                            {
                                NetClient.Socket.Send_ChangeWarMode(true);
                            }
                        }
                    }

                    break;

                // chat system activation

                case SDL.SDL_Keycode.SDLK_1 when Keyboard.Shift: // !
                case SDL.SDL_Keycode.SDLK_BACKSLASH when Keyboard.Shift: // \

                    if (
                        ProfileManager.CurrentProfile.ActivateChatAfterEnter
                        && ProfileManager.CurrentProfile.ActivateChatAdditionalButtons
                        && !UIManager.SystemChat.IsActive
                    )
                    {
                        UIManager.SystemChat.IsActive = true;
                    }

                    break;

                case SDL.SDL_Keycode.SDLK_EXCLAIM: // !
                case SDL.SDL_Keycode.SDLK_SEMICOLON: // ;
                case SDL.SDL_Keycode.SDLK_COLON: // :
                case SDL.SDL_Keycode.SDLK_SLASH: // /
                case SDL.SDL_Keycode.SDLK_BACKSLASH: // \
                case SDL.SDL_Keycode.SDLK_PERIOD: // .
                case SDL.SDL_Keycode.SDLK_KP_PERIOD: // .
                case SDL.SDL_Keycode.SDLK_COMMA: // ,
                case SDL.SDL_Keycode.SDLK_LEFTBRACKET: // [
                case SDL.SDL_Keycode.SDLK_MINUS: // -
                case SDL.SDL_Keycode.SDLK_KP_MINUS: // -
                    if (
                        ProfileManager.CurrentProfile.ActivateChatAfterEnter
                        && ProfileManager.CurrentProfile.ActivateChatAdditionalButtons
                        && !UIManager.SystemChat.IsActive
                    )
                    {
                        if (!Keyboard.Shift && !Keyboard.Alt && !Keyboard.Ctrl)
                        {
                            UIManager.SystemChat.IsActive = true;
                        }
                        else if (Keyboard.Shift && keycode == SDL.SDL_Keycode.SDLK_SEMICOLON)
                        {
                            UIManager.SystemChat.IsActive = true;
                        }
                    }

                    break;

                case SDL.SDL_Keycode.SDLK_RETURN:
                case SDL.SDL_Keycode.SDLK_KP_ENTER:

                    if (UIManager.KeyboardFocusControl == UIManager.SystemChat.TextBoxControl)
                    {
                        if (ProfileManager.CurrentProfile.ActivateChatAfterEnter)
                        {
                            if (UIManager.SystemChat.IsActive && Keyboard.Shift && ProfileManager.CurrentProfile.ActivateChatShiftEnterSupport)
                            {
                                // Shift+Enter keeps the chat the way it is
                                return;
                            }

                            if (UIManager.SystemChat.IsComposing)
                            {
                                // still text left to be sent, do nothing
                                return;
                            }
                            UIManager.SystemChat.ToggleChatVisibility();
                        }
                        // everything else is handled in the system chat control
                        return;
                    }

                    break;
            }

            if (
                UIManager.KeyboardFocusControl == UIManager.SystemChat.TextBoxControl
                && UIManager.SystemChat.IsActive
                && ProfileManager.CurrentProfile.ActivateChatAfterEnter
            )
            {
                return;
            }

            if (CanExecuteMacro())
            {
                Macro macro = _world.Macros.FindMacro(
                    keycode,
                    Keyboard.Alt,
                    Keyboard.Ctrl,
                    Keyboard.Shift
                );

                if (macro != null && keycode != SDL.SDL_Keycode.SDLK_UNKNOWN)
                {
                    if (macro.Items is MacroObject mac)
                    {
                        if (mac.Code == MacroType.LookAtMouse)
                        {
                            Client.Game.Scene.Camera.PeekingToMouse = true;

                            if (mac.SubCode == MacroSubType.LookBackwards)
                            {
                                Client.Game.Scene.Camera.PeekBackwards = true;
                            }
                        }
                        else if (mac.Code == MacroType.Walk)
                        {
                            _flags[4] = true;

                            switch (mac.SubCode)
                            {
                                case MacroSubType.NW:
                                    _flags[0] = true;

                                    break;

                                case MacroSubType.SW:
                                    _flags[1] = true;

                                    break;

                                case MacroSubType.SE:
                                    _flags[2] = true;

                                    break;

                                case MacroSubType.NE:
                                    _flags[3] = true;

                                    break;

                                case MacroSubType.N:
                                    _flags[0] = true;
                                    _flags[3] = true;

                                    break;

                                case MacroSubType.S:
                                    _flags[1] = true;
                                    _flags[2] = true;

                                    break;

                                case MacroSubType.E:
                                    _flags[3] = true;
                                    _flags[2] = true;

                                    break;

                                case MacroSubType.W:
                                    _flags[0] = true;
                                    _flags[1] = true;

                                    break;
                            }
                        }
                        else
                        {
                            ExecuteMacro(mac);
                        }
                    }
                }
                else
                {
                    if (string.IsNullOrEmpty(UIManager.SystemChat.TextBoxControl.Text))
                    {
                        // PORT DEVIATION (GUO): bound macros and text fields take priority over the camera.
                        if (_worldView != null && Keyboard.Alt && !Keyboard.Ctrl && !Keyboard.Shift &&
                            keycode is SDL.SDL_Keycode.SDLK_LEFT or SDL.SDL_Keycode.SDLK_RIGHT or
                                SDL.SDL_Keycode.SDLK_UP or SDL.SDL_Keycode.SDLK_DOWN or SDL.SDL_Keycode.SDLK_HOME)
                        {
                            (_worldView.Yaw, _worldView.Pitch) = CameraDial.KeyAngles(keycode, _worldView.Yaw,
                                _worldView.Pitch, ProfileManager.CurrentProfile.UohdView == 3, CameraPadGump.SnapMode, 5f, e.repeat);
                            return;
                        }
                        switch (keycode)
                        {
                            case SDL.SDL_Keycode.SDLK_UP:
                                _flags[0] = true;

                                break;

                            case SDL.SDL_Keycode.SDLK_LEFT:
                                _flags[1] = true;

                                break;

                            case SDL.SDL_Keycode.SDLK_DOWN:
                                _flags[2] = true;

                                break;

                            case SDL.SDL_Keycode.SDLK_RIGHT:
                                _flags[3] = true;

                                break;
                        }
                    }
                }
                // A press and release can both arrive before the next Godot update.
                if (_world.Ships.Piloting && !e.repeat) DriveShip();
            }
        }

        internal override void OnKeyUp(SDL.SDL_KeyboardEvent e)
        {
            if ((SDL.SDL_Keycode)e.key == SDL.SDL_Keycode.SDLK_SPACE && _jumpKeyHeld)
            {
                _jumpKeyHeld = false;
                if (!_jumpClickConsumed && CanUseJumpKey())
                    _world.Player.RequestJump(movementInputHeld: _rightMousePressed || _continueRunning ||
                        _flags[0] || _flags[1] || _flags[2] || _flags[3]);
                if (!Mouse.LButtonPressed) _jumpClickConsumed = false;
                return;
            }
            if (!_world.InGame)
            {
                return;
            }

            if (
                ProfileManager.CurrentProfile.EnableMousewheelScaleZoom
                && ProfileManager.CurrentProfile.RestoreScaleAfterUnpressCtrl
                && !Keyboard.Ctrl
            )
            {
                Camera.Zoom = ProfileManager.CurrentProfile.DefaultScale;
            }

            SDL.SDL_Keycode keycode = (SDL.SDL_Keycode)e.key;

            if (_flags[4] || Client.Game.Scene.Camera.PeekingToMouse)
            {
                Macro macro = _world.Macros.FindMacro(
                    keycode,
                    Keyboard.Alt,
                    Keyboard.Ctrl,
                    Keyboard.Shift
                );

                if (macro != null && keycode != SDL.SDL_Keycode.SDLK_UNKNOWN)
                {
                    if (macro.Items is MacroObject mac)
                    {
                        if (mac.Code == MacroType.LookAtMouse)
                        {
                            Client.Game.Scene.Camera.PeekingToMouse = Client
                                .Game
                                .Scene
                                .Camera
                                .PeekBackwards = false;
                        }
                        else if (mac.Code == MacroType.Walk)
                        {
                            _flags[4] = false;

                            switch (mac.SubCode)
                            {
                                case MacroSubType.NW:
                                    _flags[0] = false;

                                    break;

                                case MacroSubType.SW:
                                    _flags[1] = false;

                                    break;

                                case MacroSubType.SE:
                                    _flags[2] = false;

                                    break;

                                case MacroSubType.NE:
                                    _flags[3] = false;

                                    break;

                                case MacroSubType.N:
                                    _flags[0] = false;
                                    _flags[3] = false;

                                    break;

                                case MacroSubType.S:
                                    _flags[1] = false;
                                    _flags[2] = false;

                                    break;

                                case MacroSubType.E:
                                    _flags[3] = false;
                                    _flags[2] = false;

                                    break;

                                case MacroSubType.W:
                                    _flags[0] = false;
                                    _flags[1] = false;

                                    break;
                            }

                            _world.Macros.SetMacroToExecute(mac);
                            _world.Macros.WaitForTargetTimer = 0;
                            _world.Macros.Update();

                            for (int i = 0; i < 4; i++)
                            {
                                if (_flags[i])
                                {
                                    _flags[4] = true;

                                    break;
                                }
                            }
                        }
                    }
                }
            }

            switch (keycode)
            {
                case SDL.SDL_Keycode.SDLK_UP:
                    _flags[0] = false;

                    break;

                case SDL.SDL_Keycode.SDLK_LEFT:
                    _flags[1] = false;
                    _turnHeld = false;

                    break;

                case SDL.SDL_Keycode.SDLK_DOWN:
                    _flags[2] = false;

                    break;

                case SDL.SDL_Keycode.SDLK_RIGHT:
                    _flags[3] = false;
                    _turnHeld = false;

                    break;
            }
            if (_world.Ships.Piloting) DriveShip();

            if (
                keycode == SDL.SDL_Keycode.SDLK_TAB
                && !ProfileManager.CurrentProfile.DisableTabBtn
            )
            {
                if (ProfileManager.CurrentProfile.HoldDownKeyTab)
                {
                    if (_requestedWarMode)
                    {
                        NetClient.Socket.Send_ChangeWarMode(false);
                        _requestedWarMode = false;
                    }
                }
                else
                {
                    GameActions.ToggleWarMode(_world.Player);
                }
            }
        }

        private bool CanExecuteMacro()
        {
            return UIManager.KeyboardFocusControl == UIManager.SystemChat.TextBoxControl
                && UIManager.SystemChat.Mode >= ChatMode.Default;
        }

        private void ExecuteMacro(MacroObject macro)
        {
            _world.Macros.SetMacroToExecute(macro);
            _world.Macros.WaitingBandageTarget = false;
            _world.Macros.WaitForTargetTimer = 0;
            _world.Macros.Update();
        }
    }
}
