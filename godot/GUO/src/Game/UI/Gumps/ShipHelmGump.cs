// SPDX-License-Identifier: BSD-2-Clause
using System;
using GUO.Compat;
using GUO.Game.Managers;
using GUO.Game.UI.Controls;
using Uohd.Ships;
using GUO.Assets;
using GUO.Network;
using GUO.Input;

namespace GUO.Game.UI.Gumps
{
    // PORT DEVIATION (GUO): minimal controls gump for 0xBF/0x0087 subtile
    // sailing using stock UO gump art (no external SVG/PNG dependency).
    internal sealed class ShipHelmGump : Gump
    {
        internal readonly uint Tiller;
        private readonly NiceButton _tillButton, _anchor;
        private readonly StbTextBox _name;
        private readonly Label _placeholder;
        private NiceButton _turnButton;
        private uint _lastTurn;
        private readonly Label _status;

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
            Width = 316;
            Height = 258;
            WantUpdateSize = false;

            var bg = new ResizePic(5054) { Width = Width, Height = Height };
            Add(bg);

            Add(_name = new StbTextBox(1, ShipSnapshot.MaxName, 266, hue: 0x0481, align: TEXT_ALIGN_TYPE.TS_CENTER)
            {
                X = 25, Y = 12, Width = 266, Height = 20, LocalSerial = 1, Multiline = false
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
            }
            else
            {
                _tillButton = AddButton(2, 2, Helm.Sit, "Take the till");
                _tillButton.IsEnabled = false;
            }
            Add(new Label("Edit the name above and press Enter", true, 0x0481) { X = 24, Y = 210 });

            if (Client.Game != null)
            {
                var bounds = Client.Game.ClientBounds;
                X = System.Math.Clamp(X, 0, System.Math.Max(0, bounds.Width - Width));
                Y = System.Math.Clamp(Y, 0, System.Math.Max(0, bounds.Height - Height));
            }
        }

        private NiceButton AddButton(int col, int row, Helm op, string text)
        {
            var button = new NiceButton(16 + 96 * col, 60 + 46 * row, 90, 40, ButtonAction.Activate, text, font: 1)
            {
                ButtonParameter = (int)op,
                IsSelectable = false
            };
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
        }

        public override void OnButtonClick(int buttonID)
        {
            if (IsFromServer) base.OnButtonClick(buttonID);
            else if (buttonID == (int)Helm.Stand) World.Ships.Stand();
            else if (buttonID != (int)Helm.Left && buttonID != (int)Helm.Right)
                UltimateShipManager.Send((Helm)buttonID, Tiller);
        }
    }
}
