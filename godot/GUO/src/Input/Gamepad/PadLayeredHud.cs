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
    /// WoW Forever-inspired floating action bar for the opt-in Layered preset ("Bronze Cast" look).
    /// No backing panel: four button clusters float over the world, laid out as
    /// <c>[LB friendly]  Base  [RB hostile]</c> over <c>LT  LT+RT  RT</c>. Each cluster is a D-pad
    /// diamond of square bronze keys and a face diamond of round buttons; bound slots show the
    /// action's UO art large with the button glyph as a corner badge, empty slots show the glyph.
    /// The live layer is full strength with gold rims and a lit trigger key-cap; the others dim.
    /// A set badge sits at the right, a pop-up names the new set on a swap, and a legend card
    /// (top left) explains the bumpers for a while after the bar appears and whenever LB+RB is held.
    /// </summary>
    internal static partial class PadLayeredHud
    {
        // Bronze Cast palette.
        private static readonly Color Fill = new(0.09f, 0.09f, 0.08f, 0.88f);
        private static readonly Color FillEmpty = new(0.07f, 0.07f, 0.07f, 0.70f);
        private static readonly Color Bronze = new(0.58f, 0.48f, 0.32f, 1f);
        private static readonly Color Gold = new(0.95f, 0.78f, 0.40f, 1f);
        private static readonly Color Unavail = new(0.85f, 0.30f, 0.26f, 1f);
        private static readonly Color Cream = new(0.93f, 0.90f, 0.80f, 1f);
        private static readonly Color Muted = new(0.66f, 0.64f, 0.58f, 1f);
        private static readonly Color Shadow = new(0f, 0f, 0f, 0.65f);
        private static readonly Color Friendly = new(0.40f, 0.86f, 0.42f, 1f);
        private static readonly Color Hostile = new(0.93f, 0.33f, 0.30f, 1f);

        private const float Cell = 38f;         // one slot
        private const float Gap = 3f;
        private const float IconSize = 30f;
        private const double LegendSeconds = 12.0;
        private const double ToastSeconds = 1.8;

        private static Control _root;
        private static Control _group;          // everything bottom-centre, scaled as one
        private static PanelContainer _legend;
        private static Label _legendBody;
        private static Label _toast;
        private static Label _setNumber;
        private static Label _setName;
        private static PanelContainer _setDisc;
        private static readonly Control[] _clusters = new Control[4];
        private static readonly PanelContainer[] _triggerCaps = new PanelContainer[4];
        private static readonly Label[] _triggerText = new Label[4];
        private static readonly PanelContainer[,] _slotFrames = new PanelContainer[4, 8];
        private static readonly TextureRect[,] _slotIcons = new TextureRect[4, 8];
        private static readonly Control[,] _slotGlyphs = new Control[4, 8];
        private static readonly Control[,] _slotCorner = new Control[4, 8];
        private static readonly Label[,] _slotText = new Label[4, 8];

        private static PadLayer _activeLayer = PadLayer.Base;
        private static bool _chordHeld;
        private static bool _dirty = true;
        private static bool _hooked;
        private static double _legendUntil;
        private static double _toastUntil;

        public static bool IsVisible => _root != null && GodotObject.IsInstanceValid(_root) && _root.Visible;

        public static void MarkDirty() => _dirty = true;

        private static double Now => Godot.Time.GetTicksMsec() / 1000.0;

        /// <summary>Pops up the active set's name over the bar (after an LB+RB swap).</summary>
        public static void FlashSet()
        {
            _toastUntil = Now + ToastSeconds;
            _dirty = true;
        }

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

            if (!_root.Visible)
            {
                // Each time the bar (re)appears, explain the bumpers again for a moment.
                _legendUntil = Now + LegendSeconds;
                _root.Visible = true;
                _dirty = true;
            }

            if (_activeLayer != activeLayer || _chordHeld != chordHeld)
            {
                _activeLayer = activeLayer;
                _chordHeld = chordHeld;
                _dirty = true;
            }

            double now = Now;
            bool legend = _chordHeld || now < _legendUntil;
            bool toast = now < _toastUntil;
            if (_legend.Visible != legend || _toast.Visible != toast)
            {
                _dirty = true;
            }

            if (_dirty)
            {
                _dirty = false;
                Refresh(legend, toast);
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

        // ------------------------------------------------------------------ styles

        private static StyleBoxFlat Box(Color bg, Color border, int width, int radius, int pad = 0, bool shadow = true)
        {
            var b = new StyleBoxFlat
            {
                BgColor = bg,
                BorderColor = border,
                AntiAliasing = true,
                ContentMarginLeft = pad,
                ContentMarginRight = pad,
                ContentMarginTop = pad,
                ContentMarginBottom = pad,
            };
            b.SetBorderWidthAll(width);
            b.SetCornerRadiusAll(radius);
            if (shadow)
            {
                b.ShadowColor = Shadow;
                b.ShadowSize = 3;
                b.ShadowOffset = new Vector2(0, 2);
            }

            return b;
        }

        private static bool IsFace(PadSlot s) => s is PadSlot.FaceA or PadSlot.FaceB or PadSlot.FaceX or PadSlot.FaceY;

        private static Color FaceTint(PadSlot s) => s switch
        {
            PadSlot.FaceA => new Color(0.55f, 0.88f, 0.45f),
            PadSlot.FaceB => new Color(0.95f, 0.45f, 0.40f),
            PadSlot.FaceX => new Color(0.50f, 0.70f, 0.98f),
            PadSlot.FaceY => new Color(0.98f, 0.85f, 0.40f),
            _ => Cream,
        };

        private static StyleBoxFlat SlotStyle(PadSlot s, bool empty, bool active, bool unavail)
        {
            Color rim = unavail ? Unavail : active && !empty ? Gold : Bronze;
            int radius = IsFace(s) ? (int) (Cell / 2f) : 5;
            return Box(empty ? FillEmpty : Fill, rim, active ? 2 : 1, radius);
        }

        private static PanelContainer KeyCap(string text, Label[] store = null, int index = 0)
        {
            var cap = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Ignore, SizeFlagsHorizontal = Control.SizeFlags.ShrinkCenter };
            cap.AddThemeStyleboxOverride("panel", Box(Fill, Bronze, 1, 4, 3));
            Label l = Overlay.Text(text, Cream);
            l.HorizontalAlignment = HorizontalAlignment.Center;
            cap.AddChild(l);
            if (store != null)
            {
                store[index] = l;
            }

            return cap;
        }

        // ------------------------------------------------------------------ build

        private static void Build(PadOverlay layer)
        {
            _root = new Control { MouseFilter = Control.MouseFilterEnum.Ignore, Name = "PadLayeredHud" };
            layer.Ui.AddChild(_root);

            _group = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
            _group.AddThemeConstantOverride("separation", 4);
            _root.AddChild(_group);

            _toast = Overlay.Text("", Gold, 2);
            _toast.HorizontalAlignment = HorizontalAlignment.Center;
            _toast.AddThemeColorOverride("font_shadow_color", Shadow);
            _toast.AddThemeConstantOverride("shadow_offset_x", 2);
            _toast.AddThemeConstantOverride("shadow_offset_y", 2);
            _group.AddChild(_toast);

            // Row 1: LB friendly | Base | RB hostile
            HBoxContainer top = Overlay.Row(28);
            top.Alignment = BoxContainer.AlignmentMode.Center;
            top.AddChild(TargetBadge("LB", "Friendly", Friendly));
            top.AddChild(BuildCluster(PadLayer.Base, showCap: false));
            top.AddChild(TargetBadge("RB", "Hostile", Hostile));
            _group.AddChild(top);

            // Row 2: LT | LT+RT | RT, then the set disc
            HBoxContainer bottom = Overlay.Row(30);
            bottom.Alignment = BoxContainer.AlignmentMode.Center;
            bottom.AddChild(BuildCluster(PadLayer.LT, showCap: true));
            bottom.AddChild(BuildCluster(PadLayer.LTRT, showCap: true));
            bottom.AddChild(BuildCluster(PadLayer.RT, showCap: true));
            bottom.AddChild(BuildSetDisc());
            _group.AddChild(bottom);

            // Legend card, top left.
            _legend = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
            _legend.AddThemeStyleboxOverride("panel", Box(new Color(0.08f, 0.08f, 0.07f, 0.88f), Bronze, 2, 4, 8));
            _legendBody = Overlay.Text("", Cream);
            _legend.AddChild(_legendBody);
            _root.AddChild(_legend);
        }

        private static Control TargetBadge(string button, string label, Color tint)
        {
            VBoxContainer col = Overlay.Column(2);
            col.Alignment = BoxContainer.AlignmentMode.Center;
            col.AddChild(KeyCap(button));

            var plate = new PanelContainer
            {
                MouseFilter = Control.MouseFilterEnum.Ignore,
                CustomMinimumSize = new Vector2(48, 40),
                SizeFlagsHorizontal = Control.SizeFlags.ShrinkCenter,
            };
            plate.AddThemeStyleboxOverride("panel", Box(Fill, Bronze, 2, 6));
            plate.AddChild(new Crosshair(tint) { CustomMinimumSize = new Vector2(48, 40) });
            col.AddChild(plate);

            Label name = Overlay.Text(label, tint);
            name.HorizontalAlignment = HorizontalAlignment.Center;
            col.AddChild(name);
            return col;
        }

        private static Control BuildSetDisc()
        {
            VBoxContainer col = Overlay.Column(2);
            col.Alignment = BoxContainer.AlignmentMode.End;
            _setDisc = new PanelContainer
            {
                MouseFilter = Control.MouseFilterEnum.Ignore,
                CustomMinimumSize = new Vector2(34, 34),
                SizeFlagsHorizontal = Control.SizeFlags.ShrinkCenter,
            };
            _setDisc.AddThemeStyleboxOverride("panel", Box(Fill, Gold, 2, 17));
            _setNumber = Overlay.Text("1", Gold, 2);
            _setNumber.HorizontalAlignment = HorizontalAlignment.Center;
            _setDisc.AddChild(_setNumber);
            col.AddChild(_setDisc);
            _setName = Overlay.Text("", Cream);
            _setName.HorizontalAlignment = HorizontalAlignment.Center;
            col.AddChild(_setName);
            Label hint = Overlay.Text("LB+RB", Muted);
            hint.HorizontalAlignment = HorizontalAlignment.Center;
            col.AddChild(hint);
            return col;
        }

        private static Control BuildCluster(PadLayer layer, bool showCap)
        {
            int l = (int) layer;
            VBoxContainer col = Overlay.Column(4);
            col.Alignment = BoxContainer.AlignmentMode.End;

            HBoxContainer pair = Overlay.Row(8);
            pair.Alignment = BoxContainer.AlignmentMode.Center;
            pair.AddChild(BuildDiamond(l, PadSlot.DpadUp, PadSlot.DpadLeft, PadSlot.DpadRight, PadSlot.DpadDown));
            pair.AddChild(BuildDiamond(l, PadSlot.FaceY, PadSlot.FaceX, PadSlot.FaceB, PadSlot.FaceA));
            col.AddChild(pair);

            string capText = layer == PadLayer.LTRT ? "LT + RT" : PadLayeredActions.LayerName(layer);
            PanelContainer cap = KeyCap(capText, _triggerText, l);
            cap.Visible = showCap;
            col.AddChild(cap);
            _triggerCaps[l] = cap;

            _clusters[l] = col;
            return col;
        }

        private static GridContainer BuildDiamond(int layerIdx, PadSlot top, PadSlot left, PadSlot right, PadSlot bottom)
        {
            var grid = new GridContainer { Columns = 3, MouseFilter = Control.MouseFilterEnum.Ignore };
            grid.AddThemeConstantOverride("h_separation", (int) Gap);
            grid.AddThemeConstantOverride("v_separation", (int) Gap);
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

        private static Control Spacer() => new() { CustomMinimumSize = new Vector2(Cell, Cell), MouseFilter = Control.MouseFilterEnum.Ignore };

        private static Control Glyph(PadSlot slot, float size)
        {
            if (IsFace(slot))
            {
                Label l = Overlay.Text(PadLayeredActions.SlotGlyph(slot), FaceTint(slot), size > 14 ? 2 : 1);
                l.HorizontalAlignment = HorizontalAlignment.Center;
                l.VerticalAlignment = VerticalAlignment.Center;
                return l;
            }

            return new Arrow(slot, Cream) { CustomMinimumSize = new Vector2(size, size) };
        }

        private static Control BuildSlot(int layerIdx, PadSlot slot)
        {
            var frame = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Ignore, CustomMinimumSize = new Vector2(Cell, Cell) };
            var stack = new Control { MouseFilter = Control.MouseFilterEnum.Ignore, CustomMinimumSize = new Vector2(Cell, Cell) };
            frame.AddChild(stack);

            // Empty: the glyph, large and centred.
            Control glyph = Glyph(slot, 18);
            glyph.SetAnchorsPreset(Control.LayoutPreset.FullRect);
            stack.AddChild(glyph);

            // Bound with art: the icon.
            TextureRect icon = PadArt.Pic(null);
            icon.ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize;
            icon.StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered;
            icon.Size = new Vector2(IconSize, IconSize);
            icon.Position = new Vector2((Cell - IconSize) / 2f, (Cell - IconSize) / 2f);
            icon.Visible = false;
            stack.AddChild(icon);

            // Bound without art: a short word.
            Label text = Overlay.Text("", Cream);
            text.SetAnchorsPreset(Control.LayoutPreset.FullRect);
            text.HorizontalAlignment = HorizontalAlignment.Center;
            text.VerticalAlignment = VerticalAlignment.Center;
            text.Visible = false;
            stack.AddChild(text);

            // Bound: the button as a small corner badge, like WoW Forever's.
            Control corner = Glyph(slot, 9);
            corner.Size = new Vector2(12, 12);
            corner.Position = new Vector2(Cell - 14, Cell - 15);
            corner.Visible = false;
            stack.AddChild(corner);

            int s = (int) slot;
            _slotFrames[layerIdx, s] = frame;
            _slotIcons[layerIdx, s] = icon;
            _slotGlyphs[layerIdx, s] = glyph;
            _slotCorner[layerIdx, s] = corner;
            _slotText[layerIdx, s] = text;
            return frame;
        }

        // ------------------------------------------------------------------ refresh

        private static void Refresh(bool legend, bool toast)
        {
            int set = PadBindings.ActiveSet;
            string setName = PadBindings.GetSetName(set);
            _setNumber.Text = (set + 1).ToString();
            _setName.Text = setName;
            _toast.Text = $"Set {set + 1}  -  {setName}";
            _toast.Visible = toast;
            _toast.Modulate = toast ? Colors.White : Colors.Transparent;

            _legend.Visible = legend;
            _legendBody.Text = _chordHeld
                ? "LB + RB held\n  let go     next set\n  < / >      previous / next set\n  Menu       action editor\n  A  Backpack    B  Buffs\n  X  Map         Y  Chat"
                : "LB / RB  tap      friendly / hostile target\n"
                + "         hold     pick from a list\n"
                + "         (spell or bandage waiting: aims it)\n"
                + "Radar    hold     everything usable nearby\n"
                + "         let go   use it  (A use, X look, Y menu)\n"
                + "Menu     hold     window wheel   tap: last window\n"
                + "LT / RT           switch action bar\n"
                + "LB + RB  tap      next set\n"
                + "LB + RB + Menu    action editor";

            for (int l = 0; l < 4; l++)
            {
                bool active = (PadLayer) l == _activeLayer;
                _clusters[l].Modulate = active ? Colors.White : new Color(1f, 1f, 1f, 0.55f);

                if (_triggerCaps[l] != null)
                {
                    _triggerCaps[l].AddThemeStyleboxOverride("panel", Box(active ? new Color(0.50f, 0.38f, 0.14f, 0.98f) : Fill, active ? Gold : Bronze, active ? 2 : 1, 4, 3));
                    _triggerText[l]?.AddThemeColorOverride("font_color", active ? Colors.White : Cream);
                }

                for (int k = 0; k < 8; k++)
                {
                    PadSlot slot = (PadSlot) k;
                    bool walks = l == (int) PadLayer.Base && !IsFace(slot) && PadBindings.DpadWalksOnBase;
                    string id = walks ? "" : PadBindings.GetSlot(set, (PadLayer) l, slot);
                    bool empty = string.IsNullOrEmpty(id);
                    PadActionInfo info = empty ? default : PadLayeredActions.Resolve(id);
                    bool unavail = !empty && !info.Available;

                    _slotFrames[l, k].AddThemeStyleboxOverride("panel", SlotStyle(slot, empty, active, unavail));

                    Texture2D tex = !empty && info.IconArt != 0 ? PadArt.Art(info.IconArt) : null;
                    _slotIcons[l, k].Texture = tex;
                    _slotIcons[l, k].Visible = tex != null;
                    _slotIcons[l, k].Modulate = unavail ? new Color(1f, 0.5f, 0.5f, 0.6f) : Colors.White;

                    bool word = !empty && tex == null;
                    _slotText[l, k].Visible = word;
                    _slotText[l, k].Text = word ? (unavail ? "n/a" : Shorten(info.ShortLabel)) : "";
                    _slotText[l, k].AddThemeColorOverride("font_color", unavail ? Unavail : Cream);

                    _slotGlyphs[l, k].Visible = empty;
                    _slotCorner[l, k].Visible = !empty;
                }
            }
        }

        private static string Shorten(string s)
        {
            s = (s ?? "").Trim();
            return s.Length <= 5 ? s : s.Substring(0, 5);
        }

        private static void Layout()
        {
            if (_group == null || !GodotObject.IsInstanceValid(_group))
            {
                return;
            }

            Rect2 view = PadOverlay.WorldRect;
            _group.Scale = Vector2.One;
            _group.ResetSize();
            Vector2 sz = _group.GetCombinedMinimumSize();
            float maxW = Math.Max(160f, view.Size.X - 24f);
            float maxH = Math.Max(80f, view.Size.Y * 0.42f);
            // Grow on big screens (1080p and up), shrink on small ones; whole steps keep pixel art crisp.
            float fit = Math.Min(maxW / Math.Max(1f, sz.X), maxH / Math.Max(1f, sz.Y));
            fit = fit >= 2f ? 2f : fit >= 1.5f ? 1.5f : Math.Clamp(fit, 0.5f, 1f);
            _group.Scale = new Vector2(fit, fit);
            _group.Size = sz;
            Vector2 drawn = sz * fit;
            _group.Position = new Vector2(
                Mathf.Round(view.GetCenter().X - drawn.X / 2f),
                Mathf.Round(view.End.Y - drawn.Y - 10f));

            if (_legend.Visible)
            {
                _legend.ResetSize();
                float ls = fit >= 1.5f ? 1.5f : 1f;
                _legend.Scale = new Vector2(ls, ls);
                _legend.Position = new Vector2(view.Position.X + 12f, view.Position.Y + 12f);
            }
        }

        // ------------------------------------------------------------------ drawn glyphs

        /// <summary>A solid D-pad arrow, drawn (the UI font has no arrow glyphs).</summary>
        private sealed partial class Arrow : Control
        {
            private readonly PadSlot _slot;
            private readonly Color _color;

            public Arrow(PadSlot slot, Color color)
            {
                _slot = slot;
                _color = color;
                MouseFilter = MouseFilterEnum.Ignore;
            }

            public override void _Draw()
            {
                Vector2 c = Size / 2f;
                float r = Math.Min(Size.X, Size.Y) * 0.30f;
                Vector2[] tri = _slot switch
                {
                    PadSlot.DpadUp => new[] { c + new Vector2(0, -r), c + new Vector2(r, r * 0.7f), c + new Vector2(-r, r * 0.7f) },
                    PadSlot.DpadDown => new[] { c + new Vector2(0, r), c + new Vector2(-r, -r * 0.7f), c + new Vector2(r, -r * 0.7f) },
                    PadSlot.DpadLeft => new[] { c + new Vector2(-r, 0), c + new Vector2(r * 0.7f, -r), c + new Vector2(r * 0.7f, r) },
                    _ => new[] { c + new Vector2(r, 0), c + new Vector2(-r * 0.7f, r), c + new Vector2(-r * 0.7f, -r) },
                };
                DrawColoredPolygon(tri, _color);
            }
        }

        /// <summary>A target crosshair for the LB/RB badges.</summary>
        private sealed partial class Crosshair : Control
        {
            private readonly Color _color;

            public Crosshair(Color color)
            {
                _color = color;
                MouseFilter = MouseFilterEnum.Ignore;
            }

            public override void _Draw()
            {
                Vector2 c = Size / 2f;
                float r = Math.Min(Size.X, Size.Y) * 0.30f;
                DrawArc(c, r, 0, Mathf.Tau, 32, _color, 2f, true);
                DrawCircle(c, 2f, _color);
                DrawLine(c + new Vector2(-r - 4, 0), c + new Vector2(-r + 4, 0), _color, 2f);
                DrawLine(c + new Vector2(r - 4, 0), c + new Vector2(r + 4, 0), _color, 2f);
                DrawLine(c + new Vector2(0, -r - 4), c + new Vector2(0, -r + 4), _color, 2f);
                DrawLine(c + new Vector2(0, r - 4), c + new Vector2(0, r + 4), _color, 2f);
            }
        }
    }
}
