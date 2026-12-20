// SPDX-License-Identifier: BSD-2-Clause
using GUO.Compat;
using GUO.Game.Managers;
using GUO.Game.UI.Controls;
using Uohd.Ships;

namespace GUO.Game.UI.Gumps
{
    // PORT DEVIATION (GUO): minimal controls gump for 0xBF/0x0087 subtile
    // sailing using stock UO gump art (no external SVG/PNG dependency).
    internal sealed class ShipHelmGump : Gump
    {
        internal readonly uint Tiller;
        private readonly Checkbox _seat;
        private readonly Label _status;
        private bool _confirming;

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
                _seat = new Checkbox(0xD2, 0xD3, "Take the helm", 1, 0x0481) { X = 18, Y = 210 };
                _seat.ValueChanged += (_, _) =>
                {
                    if (!_confirming)
                        UltimateShipManager.Send(_seat.IsChecked ? Helm.Sit : Helm.Stand, Tiller);
                };
                Add(_seat);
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
            Add(button);
        }

        internal void Confirm(ShipSnapshot state, bool pilot)
        {
            if (_seat != null)
            {
                _confirming = true;
                _seat.IsChecked = pilot;
                _seat.IsEnabled = pilot || state.Pilot == 0;
                _confirming = false;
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
            else UltimateShipManager.Send((Helm)buttonID, Tiller);
        }
    }
}
