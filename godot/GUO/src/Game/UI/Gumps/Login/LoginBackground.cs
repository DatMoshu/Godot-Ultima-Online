// SPDX-License-Identifier: BSD-2-Clause

using GUO.Game.UI.Controls;
using GUO.Utility;

namespace GUO.Game.UI.Gumps.Login
{
    internal class LoginBackground : Gump
    {
        private readonly GumpPicTiled _tile;

        public LoginBackground(World world) : base(world, 0, 0)
        {
            if (Client.Game.UO.Version >= ClientVersion.CV_706400)
            {
                // Background
                Add
                (
                    _tile = new GumpPicTiled
                    (
                        0,
                        0,
                        640,
                        480,
                        0x0150
                    ) { AcceptKeyboardInput = false }
                );

                // UO Flag
                Add(new GumpPic(0, 4, 0x0151, 0) { AcceptKeyboardInput = false });
            }
            else
            {
                // Background
                Add
                (
                    _tile = new GumpPicTiled
                    (
                        0,
                        0,
                        640,
                        480,
                        0x0E14
                    ) { AcceptKeyboardInput = false }
                );

                // Border
                Add(new GumpPic(0, 0, 0x157C, 0) { AcceptKeyboardInput = false });
                // UO Flag
                Add(new GumpPic(0, 4, 0x15A0, 0) { AcceptKeyboardInput = false });

                // Quit Button
                Add
                (
                    new Button(0, 0x1589, 0x158B, 0x158A)
                    {
                        X = 555,
                        Y = 4,
                        ButtonAction = ButtonAction.Activate,
                        AcceptKeyboardInput = false
                    }
                );
            }


            CanCloseWithEsc = false;
            CanCloseWithRightClick = false;
            AcceptKeyboardInput = false;

            LayerOrder = UILayer.Under;
        }


        // PORT DEVIATION (GUO): carry the native tile into the margins of
        // a wide/tall desktop. A chosen canvas background still shows there.
        public override void Update()
        {
            var area = Client.Game.Area;
            if (Client.Game.DesktopLayout && area.Scale > 0 && !GUO.Pregame3D.Pregame3DSettings.Enabled)
            {
                bool fill = Client.Game.CanvasBackground?.Active != true;
                _tile.X = fill ? -X : 0;
                _tile.Y = fill ? -Y : 0;
                _tile.Width = fill ? area.Width : 640;
                _tile.Height = fill ? area.Height : 480;
            }
            base.Update();
        }

        public override void OnButtonClick(int buttonID)
        {
            Client.Game.Exit();
        }
    }
}