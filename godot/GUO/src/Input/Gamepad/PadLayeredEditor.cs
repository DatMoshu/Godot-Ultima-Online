// SPDX-License-Identifier: BSD-2-Clause
// GUO addition, not a port: upstream ClassicUO has no gamepad.

using System;
using System.Collections.Generic;
using Godot;
using GUO.Input.Touch;
using GUO.Pregame3D;

namespace GUO.Input.Gamepad
{
    /// <summary>
    /// Controller-navigable action editor for the Layered preset: edits all
    /// 3 sets x 4 layers x 8 slots (Base A stays fixed as Contextual Use),
    /// shows unavailable/missing IDs for recovery, resets Layered defaults,
    /// switches back to Classic layout, or opens controller calibration.
    /// Saves only on explicit Save; B discards unsaved changes.
    /// </summary>
    internal static class PadLayeredEditor
    {
        private enum Phase { Closed, Slots, Picker, Template, Done }

        private static Phase _phase = Phase.Closed;
        private static string[,,] _draft;
        private static string[] _draftNames;
        private static int _set;
        private static PadLayer _layer;
        private static int _row; // 0..7 slots, 8 Load Activity Template, 9 Reset, 10 Switch to Classic, 11 Calibrate, 12 Save
        private static int _pickIndex;
        private static int _templateIndex;
        private static readonly List<PadActionInfo> _catalog = new();
        private static readonly PadActivityTemplate[] Templates = Enum.GetValues<PadActivityTemplate>();
        private static double _doneFor;

        public static bool IsOpen => _phase != Phase.Closed;
        public static string LastResult { get; private set; } = "";
        public static int EditingSet => _set;
        public static PadLayer EditingLayer => _layer;
        public static int SelectedRow => _row;

        public static void Open()
        {
            PadWheel.Close();
            PadRadar.Close();
            PadScreen.Close();
            PadTargetPicker.Close();

            _draft = new string[3, 4, 8];
            _draftNames = new string[3];
            for (int s = 0; s < 3; s++)
            {
                _draftNames[s] = PadBindings.GetSetName(s);
                for (int l = 0; l < 4; l++)
                {
                    for (int k = 0; k < 8; k++)
                    {
                        _draft[s, l, k] = PadBindings.GetSlot(s, (PadLayer) l, (PadSlot) k);
                    }
                }
            }

            _set = PadBindings.ActiveSet;
            _layer = PadLayer.Base;
            _row = 0;
            _phase = Phase.Slots;
            LastResult = "";
            View.Show();
            GD.Print("[GUO] pad layered editor: open");
        }

        public static void Close()
        {
            _phase = Phase.Closed;
            _draft = null;
            View.Hide();
        }

        public static void Update(double delta)
        {
            if (_phase == Phase.Done)
            {
                _doneFor -= delta;
                if (_doneFor <= 0)
                {
                    Close();
                }
            }
        }

        public static bool Handle(InputEvent e)
        {
            if (!IsOpen)
            {
                return false;
            }

            if (_phase == Phase.Done)
            {
                return e is InputEventJoypadButton or InputEventJoypadMotion;
            }

            if (e is InputEventJoypadMotion m)
            {
                // LT / RT switch layers directly in the slot list.
                if (_phase == Phase.Slots && m.AxisValue >= PadBindings.AxisOn)
                {
                    if (m.Axis == JoyAxis.TriggerLeft)
                    {
                        _layer = (PadLayer) (((int) _layer + 3) % 4);
                        View.Refresh();
                    }
                    else if (m.Axis == JoyAxis.TriggerRight)
                    {
                        _layer = (PadLayer) (((int) _layer + 1) % 4);
                        View.Refresh();
                    }
                }

                return true;
            }

            if (e is InputEventJoypadButton b)
            {
                if (!b.Pressed)
                {
                    return true;
                }

                JoyButton btn = GamepadInput.PrintedOrRaw(b.ButtonIndex, b.Device);
                HandleButton(btn);
                return true;
            }

            return false;
        }

        private const int TotalSlotRows = 13; // 8 slots + 5 footer actions

        private static void HandleButton(JoyButton btn)
        {
            if (_phase == Phase.Slots)
            {
                switch (btn)
                {
                    case JoyButton.LeftShoulder:
                        _set = (_set + 2) % 3;
                        break;
                    case JoyButton.RightShoulder:
                        _set = (_set + 1) % 3;
                        break;
                    case JoyButton.DpadLeft:
                        _layer = (PadLayer) (((int) _layer + 3) % 4);
                        break;
                    case JoyButton.DpadRight:
                        _layer = (PadLayer) (((int) _layer + 1) % 4);
                        break;
                    case JoyButton.DpadUp:
                        _row = (_row - 1 + TotalSlotRows) % TotalSlotRows;
                        break;
                    case JoyButton.DpadDown:
                        _row = (_row + 1) % TotalSlotRows;
                        break;
                    case JoyButton.A:
                        ActivateSlotRow();
                        return;
                    case JoyButton.B:
                        LastResult = "cancelled";
                        Finish("Not saved", "Previous Layered bindings kept");
                        return;
                }

                View.Refresh();
                return;
            }

            if (_phase == Phase.Template)
            {
                int count = Templates.Length;
                switch (btn)
                {
                    case JoyButton.DpadUp:
                        _templateIndex = (_templateIndex - 1 + count) % count;
                        break;
                    case JoyButton.DpadDown:
                        _templateIndex = (_templateIndex + 1) % count;
                        break;
                    case JoyButton.A:
                        PadActivityTemplate chosenTemplate = Templates[_templateIndex];
                        string[,] grid = PadLayeredActions.BuildTemplate(chosenTemplate);
                        for (int l = 0; l < 4; l++)
                        {
                            for (int k = 0; k < 8; k++)
                            {
                                _draft[_set, l, k] = (l == (int) PadLayer.Base && k == (int) PadSlot.FaceA)
                                    ? PadLayeredActions.UseContextId
                                    : (grid[l, k] ?? "");
                            }
                        }

                        _draftNames[_set] = PadLayeredActions.TemplateName(chosenTemplate);
                        _phase = Phase.Slots;
                        break;
                    case JoyButton.B:
                        _phase = Phase.Slots;
                        break;
                }

                View.Refresh();
                return;
            }

            if (_phase == Phase.Picker)
            {
                int total = _catalog.Count + 1; // 0 = Clear slot
                switch (btn)
                {
                    case JoyButton.DpadUp:
                        _pickIndex = (_pickIndex - 1 + total) % total;
                        break;
                    case JoyButton.DpadDown:
                        _pickIndex = (_pickIndex + 1) % total;
                        break;
                    case JoyButton.A:
                        string chosen = _pickIndex == 0 ? "" : _catalog[_pickIndex - 1].Id;
                        if (!(_layer == PadLayer.Base && _row == (int) PadSlot.FaceA))
                        {
                            _draft[_set, (int) _layer, _row] = chosen;
                        }

                        _phase = Phase.Slots;
                        break;
                    case JoyButton.B:
                        _phase = Phase.Slots;
                        break;
                }

                View.Refresh();
            }
        }

        private static void ActivateSlotRow()
        {
            if (_row < 8)
            {
                if (_layer == PadLayer.Base && _row == (int) PadSlot.FaceA)
                {
                    // Base A is reserved for native contextual Use.
                    View.Refresh();
                    return;
                }

                _catalog.Clear();
                _catalog.AddRange(PadLayeredActions.Catalog());
                string cur = _draft[_set, (int) _layer, _row] ?? "";
                _pickIndex = 0;
                for (int i = 0; i < _catalog.Count; i++)
                {
                    if (_catalog[i].Id == cur)
                    {
                        _pickIndex = i + 1;
                        break;
                    }
                }

                _phase = Phase.Picker;
                View.Refresh();
                return;
            }

            switch (_row)
            {
                case 8: // Load Activity Template
                    _templateIndex = 0;
                    _phase = Phase.Template;
                    View.Refresh();
                    break;
                case 9: // Reset Layered defaults
                    _draft = PadLayeredActions.DefaultSets();
                    _draftNames = PadLayeredActions.DefaultSetNames();
                    View.Refresh();
                    break;
                case 10: // Return to Classic layout
                    PadBindings.Preset = PadPreset.Classic;
                    LastResult = "switched_classic";
                    Finish("Classic layout active", "Your Classic bindings are intact");
                    break;
                case 11: // Calibrate controller
                    Close();
                    PadCalibration.Open();
                    break;
                case 12: // Save
                    PadBindings.ReplaceLayeredSets(_draft, _draftNames);
                    PadBindings.ActiveSet = _set;
                    LastResult = "saved";
                    GD.Print("[GUO] pad layered editor: saved");
                    Finish("Layered controls saved", "");
                    break;
            }
        }

        private static void Finish(string title, string sub)
        {
            _phase = Phase.Done;
            _doneFor = 0.8;
            View.Done(title, sub);
        }

        private static class View
        {
            private static Control _root;
            private static ColorRect _dim;
            private static PanelContainer _card;
            private static VBoxContainer _col;

            public static void Show()
            {
                PadOverlay layer = PadOverlay.Get();
                if (layer == null || !PadArt.Warm())
                {
                    return;
                }

                if (_root == null || !GodotObject.IsInstanceValid(_root))
                {
                    _root = new Control { MouseFilter = Control.MouseFilterEnum.Ignore, Name = "PadLayeredEditor" };
                    layer.Ui.AddChild(_root);
                    _dim = new ColorRect { Color = Overlay.Band, MouseFilter = Control.MouseFilterEnum.Ignore };
                    _root.AddChild(_dim);
                    _card = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Ignore, CustomMinimumSize = new Vector2(360, 0) };
                    _card.AddThemeStyleboxOverride("panel", Overlay.Frame(Overlay.Parchment, 12));
                    _root.AddChild(_card);
                    _col = Overlay.Column(3);
                    _card.AddChild(_col);
                }

                _root.Visible = true;
                Refresh();
            }

            public static void Hide()
            {
                if (_root != null && GodotObject.IsInstanceValid(_root))
                {
                    _root.Visible = false;
                }
            }

            private static void Clear()
            {
                if (_col == null || !GodotObject.IsInstanceValid(_col))
                {
                    return;
                }

                foreach (Node n in _col.GetChildren())
                {
                    _col.RemoveChild(n);
                    n.QueueFree();
                }
            }

            public static void Refresh()
            {
                if (_root == null || !GodotObject.IsInstanceValid(_root) || !_root.Visible)
                {
                    return;
                }

                Clear();

                if (_phase == Phase.Slots)
                {
                    string setName = _draftNames != null && _set < _draftNames.Length ? _draftNames[_set] : $"Set {_set + 1}";
                    Label h = Overlay.Text($"Layered Editor - Set {_set + 1}/3 ({setName}) [{PadLayeredActions.LayerName(_layer)}]", UoTheme.Heading);
                    h.HorizontalAlignment = HorizontalAlignment.Center;
                    _col.AddChild(h);
                    _col.AddChild(Overlay.Text("LB/RB: Set   Left/Right or LT/RT: Layer   A: Edit   B: Cancel", UoTheme.Muted));

                    for (int k = 0; k < 8; k++)
                    {
                        bool lit = _row == k;
                        PadSlot slot = (PadSlot) k;
                        string id = _draft[_set, (int) _layer, k] ?? "";
                        string desc;
                        if (_layer == PadLayer.Base && slot == PadSlot.FaceA)
                        {
                            desc = "Use (Contextual) [Fixed]";
                        }
                        else if (string.IsNullOrEmpty(id))
                        {
                            desc = "(empty)";
                        }
                        else
                        {
                            PadActionInfo info = PadLayeredActions.Resolve(id);
                            desc = info.Available ? info.Label : $"[Unavailable] {id}";
                        }

                        _col.AddChild(Overlay.Text($"{(lit ? "> " : "  ")}{PadLayeredActions.SlotGlyph(slot),-2}  {desc}", lit ? UoTheme.Danger : UoTheme.Ink));
                    }

                    string[] footer = { "Load Activity Template...", "Reset Layered defaults", "Switch back to Classic layout", "Calibrate controller...", "Save Layered controls" };
                    for (int i = 0; i < footer.Length; i++)
                    {
                        bool lit = _row == 8 + i;
                        _col.AddChild(Overlay.Text($"{(lit ? "> " : "  ")}{footer[i]}", lit ? UoTheme.Danger : UoTheme.Heading));
                    }
                }
                else if (_phase == Phase.Template)
                {
                    Label h = Overlay.Text($"Load Activity Template into Set {_set + 1}/3", UoTheme.Heading);
                    h.HorizontalAlignment = HorizontalAlignment.Center;
                    _col.AddChild(h);

                    for (int i = 0; i < Templates.Length; i++)
                    {
                        bool lit = i == _templateIndex;
                        string name = PadLayeredActions.TemplateName(Templates[i]);
                        _col.AddChild(Overlay.Text((lit ? "> " : "  ") + name, lit ? UoTheme.Danger : UoTheme.Ink));
                    }

                    _col.AddChild(Overlay.Text("D-pad: choose   A: load into set   B: back", UoTheme.Muted));
                }
                else if (_phase == Phase.Picker)
                {
                    Label h = Overlay.Text($"Bind Set {_set + 1} {PadLayeredActions.LayerName(_layer)} {PadLayeredActions.SlotGlyph((PadSlot) _row)}", UoTheme.Heading);
                    h.HorizontalAlignment = HorizontalAlignment.Center;
                    _col.AddChild(h);

                    int total = _catalog.Count + 1;
                    int maxShow = Math.Min(12, total);
                    int start = Math.Max(0, Math.Min(_pickIndex - 5, total - maxShow));

                    for (int i = start; i < start + maxShow; i++)
                    {
                        bool lit = i == _pickIndex;
                        string label = i == 0 ? "(Clear slot)" : $"[{_catalog[i - 1].Category}] {_catalog[i - 1].Label}";
                        _col.AddChild(Overlay.Text((lit ? "> " : "  ") + label, lit ? UoTheme.Danger : UoTheme.Ink));
                    }

                    _col.AddChild(Overlay.Text("D-pad: browse   A: assign   B: back", UoTheme.Muted));
                }

                Layout();
            }

            public static void Done(string title, string sub)
            {
                if (_root == null || !GodotObject.IsInstanceValid(_root) || !_root.Visible)
                {
                    return;
                }

                Clear();
                Label h = Overlay.Text(title, UoTheme.Heading, 2);
                h.HorizontalAlignment = HorizontalAlignment.Center;
                _col.AddChild(h);
                if (!string.IsNullOrEmpty(sub))
                {
                    Label s = Overlay.Text(sub, UoTheme.Ink);
                    s.HorizontalAlignment = HorizontalAlignment.Center;
                    _col.AddChild(s);
                }

                Layout();
            }

            private static void Layout()
            {
                Rect2 client = PadOverlay.ClientRect;
                _root.Position = Vector2.Zero;
                _root.Size = client.Size;
                _dim.Position = Vector2.Zero;
                _dim.Size = client.Size;
                _card.Scale = Vector2.One;
                _card.ResetSize();
                Vector2 sz = _card.GetCombinedMinimumSize();
                float fit = Math.Clamp(Math.Min((client.Size.X - 16f) / Math.Max(1f, sz.X), (client.Size.Y - 16f) / Math.Max(1f, sz.Y)), 0.5f, 1f);
                _card.Scale = new Vector2(fit, fit);
                _card.Size = sz;
                _card.Position = ((client.Size - sz * fit) / 2f).Round();
            }
        }
    }
}
