// SPDX-License-Identifier: BSD-2-Clause
// GUO addition, not a port: upstream ClassicUO has no gamepad.

using System;
using Godot;
using GUO.Game;
using GUO.Input.Touch;
using GUO.Pregame3D;

namespace GUO.Input.Gamepad
{
    /// <summary>
    /// WoW Forever-inspired four-cluster native action bar for the opt-in
    /// Layered preset. Shows Base, LT, RT and LT+RT clusters with persistent
    /// trigger badges, D-pad arrows and face letters on empty slots, UO art
    /// icons on bound slots, active set indicator, and the LB+RB chord strip.
    /// Drawn on PadOverlay (nearest-neighbour) and scales cleanly for 1280x720
    /// and 1920x1080 viewports without colliding with modals or inventory.
    /// </summary>
    internal static class PadLayeredHud
    {
        private static readonly Color BgDark = new(0.08f, 0.09f, 0.11f, 0.90f);
        private static readonly Color SlotBg = new(0.12f, 0.13f, 0.16f, 0.96f);
        private static readonly Color SlotEmptyBg = new(0.09f, 0.10f, 0.12f, 0.85f);
        private static readonly Color BorderIdle = new(0.36f, 0.31f, 0.24f, 0.95f); // Britannian bronze muted
        private static readonly Color BorderActive = new(0.86f, 0.68f, 0.34f, 1.00f); // Highlighted bronze/gold
        private static readonly Color BorderUnavail = new(0.82f, 0.28f, 0.26f, 0.95f);
        private static readonly Color BadgeIdleBg = new(0.14f, 0.15f, 0.19f, 0.96f);
        private static readonly Color BadgeActiveBg = new(0.54f, 0.39f, 0.14f, 0.98f);
        private static readonly Color TextMain = new(0.95f, 0.93f, 0.88f);
        private static readonly Color TextMuted = new(0.64f, 0.66f, 0.72f);

        private static Control _root;
        private static PanelContainer _bar;
        private static HBoxContainer _clustersRow;
        private static Label _setBadge;
        private static Label _chordHint;
        private static readonly PanelContainer[] _clusterPanels = new PanelContainer[4];
        private static readonly PanelContainer[] _triggerBadges = new PanelContainer[4];
        private static readonly Label[] _triggerLabels = new Label[4];
        private static readonly PanelContainer[,] _slotPanels = new PanelContainer[4, 8];
        private static readonly TextureRect[,] _slotIcons = new TextureRect[4, 8];
        private static readonly Label[,] _slotGlyphs = new Label[4, 8];
        private static readonly Label[,] _slotNames = new Label[4, 8];

        private static PadLayer _activeLayer = PadLayer.Base;
        private static bool _chordHeld;
        private static bool _dirty = true;
        private static bool _hooked;

        public static bool IsVisible => _root != null && GodotObject.IsInstanceValid(_root) && _root.Visible;

        public static void MarkDirty() => _dirty = true;

        public static void Update(PadLayer activeLayer, bool chordHeld)
        {
            if (!_hooked)
            {
                _hooked = true;
                PadBindings.Changed += MarkDirty;
            }

            World world = Client.Game?.UO?.World;
            bool shouldShow = PadBindings.IsLayered
                && InputMode.Current == InputKind.Gamepad
                && world != null && world.InGame && world.Player != null
                && Client.Game.Scene is Game.Scenes.GameScene
                && !PadScreen.IsOpen
                && !PadWheel.IsOpen
                && !PadRadar.IsOpen
                && !PadWizard.IsOpen
                && !PadCalibration.IsOpen
                && !PadLayeredEditor.IsOpen
                && !Touch.WindowMenu.IsOpen;

            if (!shouldShow)
            {
                Hide();
                return;
            }

            PadOverlay layer = PadOverlay.Get();
            if (layer == null || !PadArt.Warm())
            {
                return;
            }

            if (_root == null || !GodotObject.IsInstanceValid(_root))
            {
                Build(layer);
                _dirty = true;
            }

            if (_activeLayer != activeLayer || _chordHeld != chordHeld)
            {
                _activeLayer = activeLayer;
                _chordHeld = chordHeld;
                _dirty = true;
            }

            _root.Visible = true;
            if (_dirty)
            {
                _dirty = false;
                Refresh();
            }

            Layout();
        }

        public static void Hide()
        {
            if (_root != null && GodotObject.IsInstanceValid(_root))
            {
                _root.Visible = false;
            }
        }

        private static StyleBoxFlat Box(Color bg, Color border, int borderWidth = 1, int padH = 4, int padV = 3) => new()
        {
            BgColor = bg,
            BorderColor = border,
            BorderWidthLeft = borderWidth,
            BorderWidthRight = borderWidth,
            BorderWidthTop = borderWidth,
            BorderWidthBottom = borderWidth,
            CornerRadiusTopLeft = 3,
            CornerRadiusTopRight = 3,
            CornerRadiusBottomLeft = 3,
            CornerRadiusBottomRight = 3,
            ContentMarginLeft = padH,
            ContentMarginRight = padH,
            ContentMarginTop = padV,
            ContentMarginBottom = padV,
        };

        private static void Build(PadOverlay layer)
        {
            _root = new Control { MouseFilter = Control.MouseFilterEnum.Ignore, Name = "PadLayeredHud" };
            layer.Ui.AddChild(_root);

            _bar = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
            _bar.AddThemeStyleboxOverride("panel", Box(BgDark, BorderIdle, 2, 6, 5));
            _root.AddChild(_bar);

            VBoxContainer outer = Overlay.Column(4);
            _bar.AddChild(outer);

            // Header strip: Set indicator + LB/RB targeting & LB+RB chord legend
            HBoxContainer top = Overlay.Row(10);
            top.Alignment = BoxContainer.AlignmentMode.Center;
            _setBadge = Overlay.Text("Set 1/3", BorderActive);
            _chordHint = Overlay.Text("", TextMuted);
            top.AddChild(_setBadge);
            top.AddChild(_chordHint);
            outer.AddChild(top);

            // Four clusters side by side: Base | LT | RT | LT+RT
            _clustersRow = Overlay.Row(6);
            _clustersRow.Alignment = BoxContainer.AlignmentMode.Center;
            outer.AddChild(_clustersRow);

            for (int l = 0; l < 4; l++)
            {
                var panel = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
                VBoxContainer col = Overlay.Column(3);
                panel.AddChild(col);

                // Persistent physical trigger badge
                var badge = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Ignore, SizeFlagsHorizontal = Control.SizeFlags.ShrinkCenter };
                Label badgeLbl = Overlay.Text(PadLayeredActions.LayerName((PadLayer) l), TextMain);
                badgeLbl.HorizontalAlignment = HorizontalAlignment.Center;
                badge.AddChild(badgeLbl);
                col.AddChild(badge);
                _triggerBadges[l] = badge;
                _triggerLabels[l] = badgeLbl;

                // Two diamond/cross mini-clusters: D-pad (left) and Face (right)
                HBoxContainer pair = Overlay.Row(4);
                pair.Alignment = BoxContainer.AlignmentMode.Center;
                pair.AddChild(BuildDiamond(l, PadSlot.DpadUp, PadSlot.DpadLeft, PadSlot.DpadRight, PadSlot.DpadDown));
                pair.AddChild(BuildDiamond(l, PadSlot.FaceY, PadSlot.FaceX, PadSlot.FaceB, PadSlot.FaceA));
                col.AddChild(pair);

                _clustersRow.AddChild(panel);
                _clusterPanels[l] = panel;
            }
        }

        private static GridContainer BuildDiamond(int layerIdx, PadSlot top, PadSlot left, PadSlot right, PadSlot bottom)
        {
            var grid = new GridContainer { Columns = 3, MouseFilter = Control.MouseFilterEnum.Ignore };
            grid.AddThemeConstantOverride("h_separation", 2);
            grid.AddThemeConstantOverride("v_separation", 2);

            grid.AddChild(Spacer());
            grid.AddChild(BuildSlot(layerIdx, top));
            grid.AddChild(Spacer());

            grid.AddChild(BuildSlot(layerIdx, left));
            grid.AddChild(Spacer());
            grid.AddChild(BuildSlot(layerIdx, right));

            grid.AddChild(Spacer());
            grid.AddChild(BuildSlot(layerIdx, bottom));
            grid.AddChild(Spacer());

            return grid;
        }

        private static Control Spacer() => new() { CustomMinimumSize = new Vector2(26, 20), MouseFilter = Control.MouseFilterEnum.Ignore };

        private static PanelContainer BuildSlot(int layerIdx, PadSlot slot)
        {
            var cell = new PanelContainer
            {
                MouseFilter = Control.MouseFilterEnum.Ignore,
                CustomMinimumSize = new Vector2(44, 30),
            };
            VBoxContainer inner = Overlay.Column(0);
            inner.Alignment = BoxContainer.AlignmentMode.Center;

            HBoxContainer topRow = Overlay.Row(2);
            topRow.Alignment = BoxContainer.AlignmentMode.Center;
            TextureRect icon = PadArt.Pic(null);
            icon.CustomMinimumSize = new Vector2(14, 14);
            icon.ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize;
            icon.StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered;
            icon.Visible = false;

            Label glyph = Overlay.Text(PadLayeredActions.SlotGlyph(slot), TextMuted);
            glyph.HorizontalAlignment = HorizontalAlignment.Center;
            topRow.AddChild(icon);
            topRow.AddChild(glyph);

            Label name = Overlay.Text("", TextMain);
            name.HorizontalAlignment = HorizontalAlignment.Center;
            name.ClipText = true;
            name.CustomMinimumSize = new Vector2(40, 0);

            inner.AddChild(topRow);
            inner.AddChild(name);
            cell.AddChild(inner);

            int s = (int) slot;
            _slotPanels[layerIdx, s] = cell;
            _slotIcons[layerIdx, s] = icon;
            _slotGlyphs[layerIdx, s] = glyph;
            _slotNames[layerIdx, s] = name;
            return cell;
        }

        private static void Refresh()
        {
            int set = PadBindings.ActiveSet;
            _setBadge.Text = $"Set {set + 1}/3: {PadBindings.GetSetName(set)}";
            _chordHint.Text = _chordHeld
                ? "LB+RB:  < > Set  |  A Bag  |  B Buffs  |  X Map  |  Y Chat"
                : "LB: Friendly   RB: Hostile   LB+RB: Set/Shortcuts   Menu: Wheel   View: Focus";
            _chordHint.AddThemeColorOverride("font_color", _chordHeld ? BorderActive : TextMuted);

            for (int l = 0; l < 4; l++)
            {
                bool active = (PadLayer) l == _activeLayer;
                _clusterPanels[l].AddThemeStyleboxOverride("panel", Box(
                    active ? new Color(0.13f, 0.12f, 0.10f, 0.95f) : new Color(0.08f, 0.09f, 0.11f, 0.78f),
                    active ? BorderActive : BorderIdle,
                    active ? 2 : 1, 4, 3));

                _triggerBadges[l].AddThemeStyleboxOverride("panel", Box(
                    active ? BadgeActiveBg : BadgeIdleBg,
                    active ? BorderActive : BorderIdle,
                    1, 6, 1));
                _triggerLabels[l].AddThemeColorOverride("font_color", active ? Colors.White : TextMain);

                for (int k = 0; k < 8; k++)
                {
                    PadLayer layer = (PadLayer) l;
                    PadSlot slot = (PadSlot) k;
                    string id = PadBindings.GetSlot(set, layer, slot);
                    bool empty = string.IsNullOrEmpty(id);
                    PadActionInfo info = empty ? default : PadLayeredActions.Resolve(id);
                    bool unavail = !empty && !info.Available;

                    _slotPanels[l, k].AddThemeStyleboxOverride("panel", Box(
                        empty ? SlotEmptyBg : SlotBg,
                        unavail ? BorderUnavail : (active && !empty ? BorderActive : BorderIdle),
                        1, 2, 1));

                    _slotGlyphs[l, k].Text = PadLayeredActions.SlotGlyph(slot);
                    _slotGlyphs[l, k].AddThemeColorOverride("font_color", empty ? TextMuted : BorderActive);

                    if (!empty && info.Available && info.IconArt != 0)
                    {
                        Texture2D tex = PadArt.Art(info.IconArt);
                        _slotIcons[l, k].Texture = tex;
                        _slotIcons[l, k].Visible = tex != null;
                    }
                    else
                    {
                        _slotIcons[l, k].Visible = false;
                    }

                    if (empty)
                    {
                        _slotNames[l, k].Text = "";
                    }
                    else if (unavail)
                    {
                        _slotNames[l, k].Text = "Unavail";
                        _slotNames[l, k].AddThemeColorOverride("font_color", BorderUnavail);
                    }
                    else
                    {
                        _slotNames[l, k].Text = info.ShortLabel;
                        _slotNames[l, k].AddThemeColorOverride("font_color", TextMain);
                    }
                }
            }
        }

        private static void Layout()
        {
            if (_bar == null || !GodotObject.IsInstanceValid(_bar))
            {
                return;
            }

            Rect2 view = PadOverlay.WorldRect;
            _bar.Scale = Vector2.One;
            _bar.ResetSize();
            Vector2 sz = _bar.GetCombinedMinimumSize();
            float maxW = Math.Max(120f, view.Size.X - 16f);
            float maxH = Math.Max(60f, view.Size.Y * 0.32f);
            float fit = Math.Clamp(Math.Min(maxW / Math.Max(1f, sz.X), maxH / Math.Max(1f, sz.Y)), 0.45f, 1f);
            _bar.Scale = new Vector2(fit, fit);
            _bar.Size = sz;
            Vector2 drawn = sz * fit;
            _bar.Position = new Vector2(
                Mathf.Round(view.GetCenter().X - drawn.X / 2f),
                Mathf.Round(view.End.Y - drawn.Y - 8f));
        }
    }
}
