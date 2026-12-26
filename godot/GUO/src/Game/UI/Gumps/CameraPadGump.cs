// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Collections;
using GUO.Configuration;
using GUO.Game.Managers;
using GUO.Game.Scenes;
using GUO.Game.UI.Controls;
using GUO.Renderer;
using GUO.Compat;
using GUO.Input;
using GUO.Renderer.Uohd;

namespace GUO.Game.UI.Gumps
{
    internal sealed class CameraPadGump : Gump
    {
        private const int CaseWidth = 268, CaseHeight = 332, PivotY = 206;
        private const int KeyHeight = 23, RowHeight = 28, Split = 78;
        private readonly CameraDial _dial;
        private readonly Checkbox _follow;
        private readonly ResizePic _followRow, _fallback;
        private readonly Texture2D _case;
        private readonly BitArray _caseMask;
        private readonly Label _chooseView;
        private bool _syncing;
        private static bool _wasPerspective;
        private static Point? _position;
        private static CameraDial.Snap _snap;

        internal CameraPadGump(World world) : base(world, 0, 0)
        {
            Width = CaseWidth;
            Height = CaseHeight;
            WantUpdateSize = false;
            CanMove = CanCloseWithRightClick = AcceptMouseInput = true;
            var bar = UIManager.GetGump<TopBarGump>();
            int top = bar is { IsMinimized: false, Y: < 38 } ? Math.Max(38, bar.Y + bar.ExpandedHeight + 6) : 38;
            Location = _position ?? new Point(Client.Game.ClientBounds.Width - Width - 20, top);
            KeepOnScreen();

            // PORT DEVIATION (GUO): the shared art loader handles the case decoration and alpha mask.
            _case = UohdGumpArt.Load("Camera/camera_case.png");
            if (_case != null) _caseMask = UohdGumpArt.Mask(_case);
            else Add(_fallback = new ResizePic(0x13BE) { Width = CaseWidth });

            Add(new DragHandle { X = (Width - DragHandle.GripWidth) / 2 });
            AddRow("View", 22,
                Mode("Classic", 1), Mode("Isometric", 2), Mode("Perspective", 3));
            AddRow("Snap", 50,
                Snap("None", CameraDial.Snap.None, "Drag freely."),
                Snap("Line", CameraDial.Snap.Line, "Hold the nearest elevation ring while turning."),
                Snap("Spot", CameraDial.Snap.Spot, "Use the nearest ring and one of eight compass directions."));
            Add(_followRow = new ResizePic(0x13BE) { X = 7, Y = Split, Width = CaseWidth - 14, Height = 27 });
            Add(_follow = new Checkbox(0x00D2, 0x00D3, WorldView.FollowLabel, 1, 0)
            {
                IsChecked = ProfileManager.CurrentProfile?.UohdFollowHeading == true
            });
            _follow.X = (Width - _follow.Width) / 2;
            _follow.Y = Split + (27 - _follow.Height) / 2;
            _follow.SetTooltip(GameScene.HeadingLockTooltip);
            _follow.ValueChanged += (_, _) =>
            {
                if (_syncing) return;
                ProfileManager.CurrentProfile.UohdFollowHeading = _follow.IsChecked;
                UIManager.GetGump<OptionsGump>()?.SyncHeadingLock();
            };
            Add(_dial = new CameraDial { X = (Width - CameraDial.Size) / 2 });
            if (_fallback != null)
            {
                _dial.Add(new Label("N", true, 0x35, font: 1) { X = 192, Y = 44 });
                _dial.Add(new Label("E", true, 0x35, font: 1) { X = 192, Y = 188 });
                _dial.Add(new Label("S", true, 0x35, font: 1) { X = 48, Y = 188 });
                _dial.Add(new Label("W", true, 0x35, font: 1) { X = 48, Y = 44 });
                _dial.WantUpdateSize = false;
            }
            Add(_chooseView = new Label("Choose a view above", true, 0x35, font: 1));
            _chooseView.X = (Width - _chooseView.Width) / 2;
            _chooseView.Y = PivotY - _chooseView.Height / 2;
            LayoutHeadingRow();
            KeepOnScreen();
        }

        private void LayoutHeadingRow()
        {
            var mode = WorldView.Mode(ProfileManager.CurrentProfile);
            _dial.IsVisible = mode != WorldProjection.Original;
            _chooseView.IsVisible = !_dial.IsVisible;
            bool show = mode != WorldProjection.Original;
            _followRow.IsVisible = _follow.IsVisible = show;
            int extra = show ? RowHeight : 0;
            Height = CaseHeight + extra;
            if (_fallback != null) _fallback.Height = Height;
            _dial.Y = PivotY - CameraDial.Size / 2 + extra;
        }

        public override bool AddToRenderLists(RenderLists lists, int x, int y, ref float depth)
        {
            if (!IsVisible || IsDisposed) return false;
            if (_case == null) return base.AddToRenderLists(lists, x, y, ref depth);
            float layer = depth;
            lists.AddGumpNoAtlas(batcher =>
            {
                var art = _case;
                var tint = ShaderHueTranslator.GetHueVector(0);
                if (!_follow.IsVisible) batcher.Draw(art, new Vector2(x, y), tint, layer);
                else
                {
                    // Extend the brass sides through the extra row without stretching the dial.
                    batcher.Draw(art, new Rectangle(x, y, Width, Split), new Rectangle(0, 0, Width, Split), tint, layer);
                    batcher.Draw(art, new Rectangle(x, y + Split, Width, RowHeight), new Rectangle(0, 50, Width, RowHeight), tint, layer);
                    batcher.Draw(art, new Rectangle(x, y + Split + RowHeight, Width, CaseHeight - Split),
                        new Rectangle(0, Split, Width, CaseHeight - Split), tint, layer);
                }
                return true;
            });
            return base.AddToRenderLists(lists, x, y, ref depth);
        }

        // Follow the actual compass tips, including the transparent corners between them.
        public override bool Contains(int x, int y)
        {
            if (!base.Contains(x, y) || (uint)x >= Width || (uint)y >= Height) return false;
            if (_follow.IsVisible && y >= Split)
                y = y < Split + RowHeight ? y - Split + 50 : y - RowHeight;
            return _caseMask == null || _caseMask[y * CaseWidth + x];
        }

        internal static CameraDial.Snap SnapMode => _snap;

        private void AddRow(string title, int y, params CameraButton[] buttons)
        {
            // Use the top bar's stone backing and the same columns for both sets of keys.
            Add(new ResizePic(0x13BE) { X = 7, Y = y, Width = CaseWidth - 14, Height = 27 });
            var label = new Label(title, true, 0, font: 1);
            label.X = 28 - label.Width / 2;
            label.Y = y + (27 - label.Height) / 2;
            Add(label);

            ReadOnlySpan<int> widths = [59, 67, 82];
            int x = 49;
            for (int i = 0; i < buttons.Length; i++)
            {
                var key = buttons[i];
                key.X = x;
                key.Y = y + 2;
                key.Width = widths[i];
                key.Height = KeyHeight;
                Add(key);
                x += key.Width + 1;
            }
        }

        // Clicking the lit view again goes back to the original one, so one spot flips between the two.
        private CameraButton Mode(string text, int mode) =>
            new(text, () => ProfileManager.CurrentProfile.UohdView == mode,
                () => SelectView(ProfileManager.CurrentProfile.UohdView == mode ? 0 : mode),
                (mode == 3 ? "Drag inward to look down. Scroll to zoom." : "Turn the camera at a fixed elevation.")
                + " Click again for the original view.");

        private static CameraButton Snap(string text, CameraDial.Snap snap, string tooltip) =>
            new(text, () => _snap == snap, () =>
            {
                _snap = snap;
                CameraDial.SnapCurrentView();
            }, tooltip);

        private void SelectView(int mode)
        {
            ProfileManager.CurrentProfile.UohdView = mode;
            CameraDial.SnapCurrentView();
            UIManager.GetGump<OptionsGump>()?.SyncViewMode();
            Client.Game.GetScene<GameScene>()?.UpdateMaxDrawZ(true);
        }

        internal static void Toggle(World world)
        {
            var pad = UIManager.GetGump<CameraPadGump>();
            if (pad == null) UIManager.Add(new CameraPadGump(world));
            else pad.Dispose();
        }

        // Keep the pad open when switching modes. A right-click dismisses it until
        // the player opens it again or enters perspective from another view.
        internal static void Sync(World world)
        {
#if DEBUG
            if (Host.UohdShot.HidePad) return;
#endif
            bool perspective = WorldView.Mode(ProfileManager.CurrentProfile) == WorldProjection.Perspective;
            if (perspective && !_wasPerspective && UIManager.GetGump<CameraPadGump>() == null)
                UIManager.Add(new CameraPadGump(world));
            _wasPerspective = perspective;
        }

        internal static void Reset() => _wasPerspective = false;

        public override void Update()
        {
            base.Update();
            if (IsDisposed) return;
            _syncing = true;
            _follow.IsChecked = ProfileManager.CurrentProfile.UohdFollowHeading;
            _syncing = false;
            LayoutHeadingRow();
            if (!UIManager.IsDragging) KeepOnScreen();
        }

        private void KeepOnScreen()
        {
            var bounds = Client.Game.ClientBounds;
            X = Math.Clamp(X, 0, Math.Max(0, bounds.Width - Width));
            Y = Math.Clamp(Y, 0, Math.Max(0, bounds.Height - Height));
        }

        protected override void OnDragEnd(int x, int y)
        {
            base.OnDragEnd(x, y);
            KeepOnScreen();
            _position = Location;
        }

        // The same UO keys as the top bar. The selection follows the current profile and snap mode.
        private sealed class CameraButton : Control
        {
            private readonly Func<bool> _active;
            private readonly Action _click;
            private readonly Label _caption;

            internal CameraButton(string caption, Func<bool> active, Action click, string tooltip)
            {
                _active = active;
                _click = click;
                AcceptMouseInput = true;
                CanMove = false;
                SetTooltip(tooltip);
                Add(_caption = new Label(caption, true, 0x35, font: 1));
                WantUpdateSize = false;
            }

            protected override void OnMouseUp(int x, int y, MouseButtonType button)
            {
                if (button == MouseButtonType.Left && x >= 0 && y >= 0 && x < Width && y < Height) _click();
            }

            public override bool AddToRenderLists(RenderLists renderLists, int x, int y, ref float layerDepthRef)
            {
                float layerDepth = layerDepthRef;
                bool active = _active(), hover = MouseIsOver, pressed = hover && Mouse.LButtonPressed;
                _caption.Hue = active || pressed ? (ushort)0x35 : (ushort)(hover ? 0x36 : 0);
                _caption.X = (Width - _caption.Width) / 2;
                _caption.Y = (Height - _caption.Height) / 2 + (pressed ? 1 : 0);
                renderLists.AddGumpNoAtlas(batcher =>
                {
                    ushort graphic = (ushort)(active || pressed ? 2062 : hover ? 2444 : Width > 75 ? 2445 : 2443);
                    ref readonly var key = ref Client.Game.UO.Gumps.GetGump(graphic);
                    if (key.Texture != null)
                        batcher.Draw(key.Texture, new Rectangle(x, y, Width, Height), key.UV,
                            ShaderHueTranslator.GetHueVector(0), layerDepth);
                    return true;
                });
                return base.AddToRenderLists(renderLists, x, y, ref layerDepthRef);
            }
        }

        internal sealed class DragHandle : Control
        {
            internal const int GripWidth = 110;

            internal DragHandle()
            {
                Width = GripWidth;
                Height = 20;
                AcceptMouseInput = CanMove = true;
                SetTooltip("Drag to move the camera pad. Right-click to close.");
            }
        }
    }
}
