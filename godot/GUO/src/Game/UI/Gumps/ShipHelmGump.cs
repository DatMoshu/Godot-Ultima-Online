// SPDX-License-Identifier: BSD-2-Clause
using GUO.Compat;
using GUO.Game.Managers;
using GUO.Game.UI.Controls;
using Uohd.Ships;
using GUO.Input;

namespace GUO.Game.UI.Gumps
{
    // PORT DEVIATION (GUO): minimal controls gump for 0xBF/0x0087 subtile
    // sailing using stock UO gump art (no external SVG/PNG dependency).
    internal sealed class ShipHelmGump : Gump
    {
        internal readonly uint Tiller;
        private readonly NiceButton _tillButton;
        private NiceButton _turnButton;
        private uint _lastTurn;
        private readonly Label _status;

        internal ShipHelmGump(World world, uint tiller, uint sender = 0, string status = null)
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

            var title = new Label("Ship's helm", true, 0x0481, font: 1) { X = 18, Y = 14 };
            Add(title);
            _status = new Label("", true, 0x0035) { X = 18, Y = 34 };
            Add(_status);

            AddButton(0, 0, Helm.Left, "Turn left");
            AddButton(1, 0, Helm.Forward, "Forward");
            AddButton(2, 0, Helm.Right, "Turn right");
            AddButton(0, 1, Helm.Port, "Port");
            AddButton(1, 1, Helm.Stop, "Stop");
            AddButton(2, 1, Helm.Starboard, "Starboard");
            AddButton(0, 2, Helm.Raise, "Raise");
            AddButton(1, 2, Helm.Backward, "Backward");
            AddButton(2, 2, Helm.Lower, "Drop");

            Add(new NiceButton(180, 206, 118, 30, ButtonAction.Activate, "Rename ship")
            {
                ButtonParameter = (int)Helm.Rename,
                IsSelectable = false
            });

            if (IsFromServer)
            {
                SetStatus(status ?? "Standard sailing");
            }
            else
            {
                Add(_tillButton = new NiceButton(16, 206, 152, 30, ButtonAction.Activate, "Take the till")
                    { ButtonParameter = (int)Helm.Sit, IsSelectable = false, IsEnabled = false });
            }

            if (Client.Game != null)
            {
                var bounds = Client.Game.ClientBounds;
                X = System.Math.Clamp(X, 0, System.Math.Max(0, bounds.Width - Width));
                Y = System.Math.Clamp(Y, 0, System.Math.Max(0, bounds.Height - Height));
            }
        }

        private void AddButton(int col, int row, Helm op, string text)
        {
            var button = new NiceButton(16 + 96 * col, 60 + 46 * row, 90, 40, ButtonAction.Activate, text)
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
        }

        public override void Update()
        {
            base.Update();
            if (!Mouse.LButtonPressed || IsDisposed) _turnButton = null;
            if (_turnButton != null && Time.Ticks - _lastTurn >= ShipFrame.TickMs)
            {
                _lastTurn = Time.Ticks;
                UltimateShipManager.Send((Helm)_turnButton.ButtonParameter, Tiller);
            }
        }

        internal void Confirm(ShipSnapshot state, bool pilot)
        {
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
