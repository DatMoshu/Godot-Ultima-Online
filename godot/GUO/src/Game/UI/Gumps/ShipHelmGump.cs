// SPDX-License-Identifier: BSD-2-Clause
using System;
using GUO.Compat;
using GUO.Game.Managers;
using GUO.Game.Scenes;
using GUO.Game.UI.Controls;
using GUO.Renderer;
using GUO.Renderer.Uohd;
using Uohd.Ships;
using GUO.Assets;
using GUO.Network;
using GUO.Input;

namespace GUO.Game.UI.Gumps
{
    // PORT DEVIATION (GUO): use the UOHD panel when available. Both layouts
    // share the same standard gump replies and 0xBF/0x0087 ship controls.
    internal sealed class ShipHelmGump : Gump
    {
        internal readonly uint Tiller;
        private readonly NiceButton _tillButton, _anchor;
        private readonly StbTextBox _name;
        private readonly Label _placeholder;
        private NiceButton _turnButton;
        private uint _lastTurn;
        private readonly Label _status;
        private readonly Label _steerHint, _deckHint;
        private readonly Texture2D _hull, _needle;
        private readonly System.Collections.BitArray _mask;

        internal static void OpenNearest(World world)
        {
            if (UIManager.GetGump<ShipHelmGump>() is { } open)
            {
                open.SetInScreen();
                open.BringOnTop();
                return;
            }
            if (!world.Ships.Available)
            {
                // Double-click can seat the pilot or initiate dry docking, so
                // never synthesize it on behalf of a menu action.
                GameActions.Print(world, "Double-click the tillerman while aboard to open the helm.");
                return;
            }
            uint tiller = world.Ships.Find(world.Player)?.State.Tiller ?? 0;
            if (tiller == 0)
            {
                int distance = int.MaxValue;
                foreach (var item in world.Items.Values)
                {
                    if (item.IsDestroyed || !item.OnGround || !ShipClientMath.IsHelmGraphic(item.Graphic) || item.Distance >= distance)
                        continue;
                    tiller = item.Serial;
                    distance = item.Distance;
                }
            }
            if (tiller == 0) GameActions.Print(world, "Board a ship to use its helm.");
            else UltimateShipManager.Send(Helm.Open, tiller);
        }

        internal ShipHelmGump(World world, uint tiller, uint sender = 0, string status = null, string name = null)
            : base(world, sender, sender == 0 ? 0u : (uint)ShipSnapshot.StandardHelmGump)
        {
            Tiller = tiller;
            X = 48;
            Y = 75;
            CanMove = true;
            CanCloseWithRightClick = true;
            AcceptMouseInput = true;
            CanCloseWithEsc = sender != 0;
            IsFromServer = sender != 0;
            if (WorldView.Available)
            {
                _hull = UohdGumpArt.Load("Ships/helm.png");
                _needle = UohdGumpArt.Load("Ships/needle.png");
                if (_hull != null) _mask = UohdGumpArt.Mask(_hull);
            }
            Width = _hull != null ? 364 : 316;
            Height = _hull != null ? 426 : 258;
            WantUpdateSize = false;

            if (_hull == null) Add(new ResizePic(5054) { Width = Width, Height = Height });

            int nameWidth = _hull != null ? 124 : 266;
            Add(_name = new StbTextBox(1, ShipSnapshot.MaxName, nameWidth, hue: 0x0481, align: TEXT_ALIGN_TYPE.TS_CENTER)
            {
                X = (Width - nameWidth) / 2, Y = _hull != null ? 78 : 12, Width = nameWidth, Height = 20, LocalSerial = 1, Multiline = false
            });
            _name.SetTooltip("Edit the ship name and press Enter to save");
            Add(_placeholder = new Label("Unnamed ship", true, 0x0481, font: 1)
                { Y = _name.Y, AcceptMouseInput = false });
            _placeholder.X = (Width - _placeholder.Width) / 2;
            ConfirmName(name ?? "");
            _status = new Label("", true, 0x0035) { X = 18, Y = 34 };
            Add(_status);

            AddButton(0, 0, Helm.Left, "Turn left");
            AddButton(1, 0, Helm.Forward, "Forward");
            AddButton(2, 0, Helm.Right, "Turn right");
            AddButton(0, 1, Helm.Port, "Port");
            AddButton(1, 1, Helm.Stop, "Stop");
            AddButton(2, 1, Helm.Starboard, "Starboard");
            _anchor = AddButton(0, 2, Helm.Lower, "Drop anchor");
            AddButton(1, 2, Helm.Backward, "Backward");
            if (IsFromServer)
            {
                SetStatus(status ?? "Standard sailing");
                SetAnchor(status == "At anchor");
                if (_hull != null) Add(new Label("Standard", true, 0x0481) { X = 251, Y = 247 });
            }
            else
            {
                _tillButton = AddButton(2, 2, Helm.Sit, "Take the till");
                _tillButton.IsEnabled = false;
            }
            if (_hull != null)
            {
                Center("Edit the name above and press Enter", 311);
                _steerHint = Center(IsFromServer ? "Use the buttons to steer" : "Take the till to steer", 356);
                _deckHint = Center("Right-click to close", 376);
            }
            else Add(new Label("Edit the name above and press Enter", true, 0x0481) { X = 24, Y = 210 });

            if (Client.Game != null)
            {
                var bounds = Client.Game.ClientBounds;
                X = System.Math.Clamp(X, 0, System.Math.Max(0, bounds.Width - Width));
                Y = System.Math.Clamp(Y, 0, System.Math.Max(0, bounds.Height - Height));
            }
        }

        public override bool Contains(int x, int y) => base.Contains(x, y) &&
            (_mask == null || (uint)x < Width && (uint)y < Height && _mask[y * Width + x]);

        // The compass follows the interpolated ship heading, independent of camera yaw.
        internal static float? NorthAngle(World world, uint serial)
        {
            if (!world.Items.TryGetValue(serial, out var helm)) return null;
            if (world.Ships.Find(helm) is { } track)
                return ShipClientMath.HeadingToCompassAngle(track.PoseHeading);
            return ShipClientMath.TryGetStandardCompassAngle(helm.Graphic, out float angle) ? angle : null;
        }

        public override bool AddToRenderLists(RenderLists lists, int x, int y, ref float depth)
        {
            if (!IsVisible || IsDisposed) return false;
            if (_hull == null) return base.AddToRenderLists(lists, x, y, ref depth);
            float layer = depth;
            lists.AddGumpNoAtlas(batcher =>
            {
                var tint = ShaderHueTranslator.GetHueVector(0);
                batcher.Draw(_hull, new Vector2(x, y), tint, layer);
                // Both anchor symbols are baked into the wood. Move the down
                // arrow to the left key and replace the right icon with a compass.
                if (_anchor.ButtonParameter == (int)Helm.Lower)
                    batcher.Draw(_hull, new Rectangle(x + 37, y + 233, 94, 46),
                        new Rectangle(233, 233, 94, 46), tint, layer);
                batcher.Draw(_hull, new Rectangle(x + 259, y + 237, 42, 19),
                    new Rectangle(242, 237, 12, 19), tint, layer);
                if (_tillButton != null)
                    batcher.Draw(_hull, new Rectangle(x + 270, y + 236, 20, 20),
                        new Rectangle(151, 10, 62, 62), tint, layer);
                batcher.Draw(_hull, new Rectangle(x + 192, y + 294, 120, 34),
                    new Rectangle(55, 294, 120, 34), tint, layer);
                if (_needle != null && NorthAngle(World, Tiller) is float rotation)
                    batcher.Draw(_needle, new Vector2(x + 182, y + 41), null,
                        tint, rotation, new Vector2(24, 24), 1f, SpriteEffects.None, layer);
                return true;
            });
            return base.AddToRenderLists(lists, x, y, ref depth);
        }

        private Label Center(string text, int y)
        {
            var label = new Label(text, true, 0x0481, font: 1);
            label.X = (Width - label.Width) / 2;
            label.Y = y - label.Height / 2;
            Add(label);
            return label;
        }

        private NiceButton AddButton(int col, int row, Helm op, string text)
        {
            var button = _hull == null
                ? new NiceButton(16 + 96 * col, 60 + 46 * row, 90, 40, ButtonAction.Activate, text, font: 1)
                : new NiceButton(37 + 98 * col, 133 + 50 * row, 94, 46, ButtonAction.Activate, text,
                    font: op == Helm.Sit ? (byte)1 : (byte)0xFF);
            button.ButtonParameter = (int)op;
            button.IsSelectable = false;
            if (_hull != null) button.TextLabel.Y = 32 - button.TextLabel.Height / 2;
            if (!IsFromServer && (op == Helm.Left || op == Helm.Right))
            {
                button.MouseDown += (_, e) =>
                {
                    if (e.Button != MouseButtonType.Left) return;
                    _turnButton = button;
                    _lastTurn = Time.Ticks;
                    UltimateShipManager.Send(op, Tiller);
                };
                button.MouseUp += (_, _) => _turnButton = null;
                button.MouseExit += (_, _) => _turnButton = null;
            }
            Add(button);
            return button;
        }

        public override void Update()
        {
            base.Update();
            _placeholder.IsVisible = !_name.HasKeyboardFocus && _name.Text.Length == 0;
            if (!Mouse.LButtonPressed || IsDisposed) _turnButton = null;
            if (_turnButton != null && Time.Ticks - _lastTurn >= ShipFrame.TickMs)
            {
                _lastTurn = Time.Ticks;
                UltimateShipManager.Send((Helm)_turnButton.ButtonParameter, Tiller);
            }
        }

        internal void ConfirmName(string name)
        {
            if (!_name.HasKeyboardFocus) _name.SetText(name);
        }

        public override void OnKeyboardReturn(int textID, string text)
        {
            UIManager.SystemChat?.TextBoxControl?.SetKeyboardFocus();
            if (IsFromServer) base.OnButtonClick((int)Helm.Rename);
            else NetClient.Socket.Send(ShipSnapshot.NamePacket(Tiller, text.Trim()).AsSpan());
        }

        private void SetAnchor(bool anchored)
        {
            _anchor.ButtonParameter = (int)(anchored ? Helm.Raise : Helm.Lower);
            _anchor.TextLabel.Text = anchored ? "Raise anchor" : "Drop anchor";
        }

        internal void Confirm(ShipSnapshot state, bool pilot)
        {
            SetAnchor(state.Flags.HasFlag(ShipFlags.Anchored));
            if (_steerHint != null && !IsFromServer)
            {
                _steerHint.Text = !pilot && state.Pilot != 0 ? "The till is occupied" :
                    state.Flags.HasFlag(ShipFlags.Anchored) ? "Raise anchor before steering" :
                    pilot ? "Arrows or right mouse to steer" : "Take the till to steer";
                _deckHint.Text = pilot ? "Click the deck to walk" : "Right-click to close";
                _steerHint.X = (Width - _steerHint.Width) / 2;
                _deckHint.X = (Width - _deckHint.Width) / 2;
            }
            if (_tillButton != null)
            {
                _tillButton.ButtonParameter = (int)(pilot ? Helm.Stand : Helm.Sit);
                _tillButton.TextLabel.Text = pilot ? "Release the till" : "Take the till";
                _tillButton.IsEnabled = pilot || state.Pilot == 0;
            }
            SetStatus(state.Flags.HasFlag(ShipFlags.Anchored) ? "At anchor" :
                state.Flags.HasFlag(ShipFlags.Moving) ? "Under way" : "Stopped");
        }

        private void SetStatus(string status)
        {
            _status.Text = status ?? "";
            if (_hull != null)
            {
                _status.X = (Width - _status.Width) / 2;
                _status.Y = 114 - _status.Height / 2;
            }
        }

        public override void OnButtonClick(int buttonID)
        {
            // A button click does not normally release a text box's keyboard focus.
            if (!IsFromServer && buttonID == (int)Helm.Sit && _name.HasKeyboardFocus)
                UIManager.SystemChat?.TextBoxControl?.SetKeyboardFocus();
            if (IsFromServer) base.OnButtonClick(buttonID);
            else if (buttonID == (int)Helm.Stand) World.Ships.Stand();
            else if (buttonID != (int)Helm.Left && buttonID != (int)Helm.Right)
                UltimateShipManager.Send((Helm)buttonID, Tiller);
        }
    }
}
