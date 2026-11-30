#if TOOLS
namespace GUO.Editor;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Godot;
using GUO.Game.GameObjects;

/// <summary>
/// The controls on the World view (ADR-0027 amendment): the overlay keeps its
/// clicks and wheel off the map, All heights reads, resets and returns, Floor
/// steps by a storey, the context menu hides what is above, the readout
/// follows the pointer, the view-mode slot appears only with a provider and
/// hands centre and zoom back, the overlay folds on a narrow view and stays
/// inside the stage, and none of it writes to the world project.
/// </summary>
public partial class EditorSmoke
{
    public const string ViewOverlayFlag = "--guo-editor-view-overlay";

    private readonly Dictionary<string, object> _viewOverlayReport = new();
    private List<(int Wait, Action Run)> _overlaySteps;
    private int _overlayStep, _overlayWait;

    private void OverlayExpect(bool ok, string what, object detail = null)
    {
        _viewOverlayReport[what] = ok;
        if (detail != null) _viewOverlayReport[what + "_detail"] = detail;
        if (!ok) _failures.Add("view overlay: " + what + (detail != null ? $" ({detail})" : ""));
    }

    private void StepViewOverlay()
    {
        if (_overlaySteps == null)
        {
            if (!_world.IsBooted)
            {
                if (_frames == 2)
                {
                    EditorInterface.Singleton.SetMainScreenEditor(GuoEditorPlugin.WorldTabName);
                    _world.Visible = true;
                    _world.EnsureBooted();
                }

                if (_elapsed > TimeoutSeconds) { _failures.Add("view overlay: the World tab did not boot"); Finish(); }
                return;
            }

            _overlaySteps = OverlaySteps();
            _overlayStep = 0; _overlayWait = 0;
        }

        if (_overlayStep >= _overlaySteps.Count)
        {
            _report["view_overlay"] = _viewOverlayReport;
            Finish();
            return;
        }

        if (++_overlayWait < _overlaySteps[_overlayStep].Wait) return;
        try { _overlaySteps[_overlayStep].Run(); }
        catch (Exception ex) { _failures.Add($"view overlay step {_overlayStep} threw {ex.GetType().Name}: {ex.Message}"); }
        _overlayStep++; _overlayWait = 0;
    }

    private int OverlaySettle => Headless ? 3 : 15;

    private void OverlayShot(string name)
    {
        if (Headless) return;
        using Image shot = EditorInterface.Singleton.GetBaseControl().GetViewport().GetTexture()?.GetImage();
        if (shot == null) return;
        Directory.CreateDirectory(_out);
        shot.SavePng(Path.Combine(_out, $"view_overlay_{name}.png"));
    }

    private static string HashTree(string root)
    {
        if (root == null || !Directory.Exists(root)) return "";
        using var sha = SHA256.Create();
        foreach (string f in Directory.GetFiles(root, "*", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal))
        {
            byte[] name = System.Text.Encoding.UTF8.GetBytes(Path.GetRelativePath(root, f));
            sha.TransformBlock(name, 0, name.Length, null, 0);
            byte[] data = File.ReadAllBytes(f);
            sha.TransformBlock(data, 0, data.Length, null, 0);
        }

        sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        return Convert.ToHexString(sha.Hash);
    }

    private List<(int, Action)> OverlaySteps()
    {
        var steps = new List<(int, Action)>();
        WorldViewState state = _world.ViewState;
        WorldViewOverlay overlay = _world.ViewOverlay;
        string projectRoot = null, projectHash = "";
        Vector2I windowSize = default;
        Window.ModeEnum windowMode = default;
        float scale = (float)EditorInterface.Singleton.GetEditorScale();

        steps.Add((OverlaySettle, () =>
        {
            windowSize = GetWindow().Size; windowMode = GetWindow().Mode;
            GetWindow().Mode = Window.ModeEnum.Windowed;
            GetWindow().Size = new Vector2I((int)(1920 * scale), (int)(1080 * scale));
            EditorInterface.Singleton.SetMainScreenEditor(GuoEditorPlugin.WorldTabName);
            _world.Visible = true;
            _world.SetFixedSize(null);
            _world.GoTo(0, 1323, 1624);
            state.ShowAll(); state.Cutaway = false;
            projectRoot = _world.Host.Project?.Root;
            projectHash = HashTree(projectRoot);
            OverlayExpect(overlay != null && overlay.IsVisibleInTree(), "overlay_present");
        }));
        steps.Add((OverlaySettle, () => OverlayShot("at_rest")));

        // Clicks, a right drag and the wheel on the panel never reach the map.
        int undo = 0, cx = 0, cy = 0; float zoom = 0;
        (int, int)? before = null; bool cut = false, ghost = false;
        steps.Add((1, () =>
        {
            _world.Tool = WorldTool.Brush;
            undo = _world.Editor.UndoCount; cx = _world.Host.X; cy = _world.Host.Y; zoom = _world.Host.Scene.Camera.Zoom;
            before = (state.ZMin, state.ZMax); cut = state.Cutaway; ghost = state.GhostRoofs;
            Vector2 at = overlay.GetGlobalRect().GetCenter();
            Viewport vp = overlay.GetViewport();
            void Push(InputEvent e) { if (e is InputEventMouse m) { m.Position = at; m.GlobalPosition = at; } vp.PushInput(e); }
            Push(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, ButtonMask = MouseButtonMask.Left });
            Push(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = false });
            Push(new InputEventMouseButton { ButtonIndex = MouseButton.Right, Pressed = true, ButtonMask = MouseButtonMask.Right });
            for (int i = 0; i < 6; i++) Push(new InputEventMouseMotion { Relative = new Vector2(20, 10), ButtonMask = MouseButtonMask.Right });
            Push(new InputEventMouseButton { ButtonIndex = MouseButton.Right, Pressed = false });
            Push(new InputEventMouseButton { ButtonIndex = MouseButton.WheelUp, Pressed = true });
            Push(new InputEventMouseButton { ButtonIndex = MouseButton.WheelUp, Pressed = false });
            Push(new InputEventMouseButton { ButtonIndex = MouseButton.WheelDown, Pressed = true });
            Push(new InputEventMouseButton { ButtonIndex = MouseButton.WheelDown, Pressed = false });
        }));
        steps.Add((OverlaySettle, () =>
        {
            bool ok = _world.Editor.UndoCount == undo && _world.Host.X == cx && _world.Host.Y == cy
                && Math.Abs(_world.Host.Scene.Camera.Zoom - zoom) < 0.001f;
            OverlayExpect(ok, "overlay_blocks_map_input",
                $"undo {undo}->{_world.Editor.UndoCount} centre {cx},{cy}->{_world.Host.X},{_world.Host.Y} zoom {zoom}->{_world.Host.Scene.Camera.Zoom}");
            // A click at the centre may have pressed one of the panel's own buttons: put the view back.
            if (before is (int a, int b)) state.SetRange(a, b);
            state.Cutaway = cut; state.GhostRoofs = ghost;
            _world.Tool = WorldTool.Select;
        }));

        // All heights: read, reset, return.
        steps.Add((1, () =>
        {
            state.SetRange(0, 40);
            overlay.AllHeightsButton.EmitSignal(BaseButton.SignalName.Pressed);
            bool full = state.IsFullRange && overlay.AllHeightsButton.ButtonPressed;
            overlay.AllHeightsButton.EmitSignal(BaseButton.SignalName.Pressed);
            bool back = state.ZMin == 0 && state.ZMax == 40 && !overlay.AllHeightsButton.ButtonPressed;
            OverlayExpect(full && back, "all_heights_toggles", $"full:{full} back:{back} now {state.ZMin}..{state.ZMax}");
        }));
        steps.Add((OverlaySettle, () => OverlayShot("slice_active")));

        // Floor steps, by button and by key.
        steps.Add((1, () =>
        {
            int land = _world.Host.World.Map.GetTileZ(_world.Host.X, _world.Host.Y);
            state.ShowAll();
            overlay.FloorDownButton.EmitSignal(BaseButton.SignalName.Pressed);
            bool first = state.ZMin == land && state.ZMax == land + 19;
            overlay.FloorDownButton.EmitSignal(BaseButton.SignalName.Pressed);
            bool second = state.ZMin == land - 20 && state.ZMax == land - 1;
            state.ShowAll();
            _world.FocusMap();
            var vp = overlay.GetViewport();
            vp.PushInput(new InputEventKey { Keycode = Key.Pageup, Pressed = true });
            vp.PushInput(new InputEventKey { Keycode = Key.Pageup, Pressed = false });
            bool keyFirst = state.ZMin == land && state.ZMax == land + 19;
            vp.PushInput(new InputEventKey { Keycode = Key.Pageup, Pressed = true });
            vp.PushInput(new InputEventKey { Keycode = Key.Pageup, Pressed = false });
            bool keyUp = state.ZMin == land + 20;
            vp.PushInput(new InputEventKey { Keycode = Key.Home, Pressed = true });
            vp.PushInput(new InputEventKey { Keycode = Key.Home, Pressed = false });
            bool home = state.IsFullRange;
            OverlayExpect(first && second && keyFirst && keyUp && home, "floor_step",
                $"land {land}: down {first}/{second}, page up {keyFirst}/{keyUp}, home {home}");
            state.ShowAll();
        }));

        // The context menu hides what is above the picked thing.
        steps.Add((1, () => _world.ForcedMouse = _world.CanvasSize / 2));
        steps.Add((OverlaySettle, () =>
        {
            var picked = _world.Host.Picked as GameObject;
            int expect = picked is Static st ? Math.Max(picked.Z, picked.Z + st.ItemData.Height - 1) : picked?.Z ?? int.MinValue;
            _world.ShowMapMenuForSmoke();
            PopupMenu menu = EditorInterface.Singleton.GetBaseControl().GetNodeOrNull<PopupMenu>("WorldMapActions");
            int index = -1;
            for (int i = 0; menu != null && i < menu.ItemCount; i++) if (menu.GetItemText(i).StartsWith("Hide everything above")) index = i;
            if (index >= 0) menu.EmitSignal(PopupMenu.SignalName.IdPressed, (long)menu.GetItemId(index));
            menu?.Hide();
            OverlayExpect(picked != null && index >= 0 && state.ZMax == expect && !state.IsFullRange, "hide_above_from_menu",
                $"picked {picked?.GetType().Name} z {picked?.Z} -> range {state.ZMin}..{state.ZMax}");
            state.ShowAll();
        }));

        // The readout follows the pointer and is empty off the map.
        steps.Add((OverlaySettle, () =>
        {
            string on = _world.Readout.Text;
            _viewOverlayReport["readout_sample"] = on;
            _world.ForcedMouse = null;
            if (!Headless) GetViewport().WarpMouse(new Vector2(2, 2));
            _viewOverlayReport["readout_on"] = on.StartsWith("map0 ") && on.Contains(" · Z ");
        }));
        steps.Add((OverlaySettle, () =>
        {
            bool on = _viewOverlayReport["readout_on"] is true;
            bool off = Headless || _world.Readout.Text.Length == 0;
            OverlayExpect(on && off, "readout_follows_pointer", $"on:{on} off:{off} '{_world.Readout.Text}'");
        }));

        // The view-mode slot: hidden without a provider; a fake one round-trips centre and zoom.
        var fake = new FakeViewMode();
        int rangeMin = 0, rangeMax = 0; bool roofsTick = false;
        steps.Add((1, () =>
        {
            OverlayExpect(!overlay.ModeChoice.Visible, "mode_slot_hidden_without_provider");
            WorldView.RegisterViewMode(fake);
            state.SetRange(-10, 60);
            rangeMin = state.ZMin; rangeMax = state.ZMax; roofsTick = _world.GetToggle("Roofs") ?? true;
        }));
        steps.Add((OverlaySettle, () => OverlayShot("mode_slot")));
        steps.Add((1, () =>
        {
            bool shown = overlay.ModeChoice.Visible && overlay.ModeChoice.ItemCount == 2;
            overlay.ModeChoice.ButtonAt(1).EmitSignal(BaseButton.SignalName.Pressed);
            bool entered = _world.ActiveViewMode == fake && fake.Entered;
            fake.Move = (1400, 1700, 2f);
            overlay.ModeChoice.ButtonAt(0).EmitSignal(BaseButton.SignalName.Pressed);
            bool back = _world.ActiveViewMode == null && _world.Host.X == 1400 && _world.Host.Y == 1700
                && Math.Abs(_world.Host.Scene.Camera.Zoom - 2f) < 0.001f;
            bool kept = state.ZMin == rangeMin && state.ZMax == rangeMax && (_world.GetToggle("Roofs") ?? true) == roofsTick;
            WorldView.UnregisterViewMode(fake);
            bool hidden = !overlay.ModeChoice.Visible;
            OverlayExpect(shown && entered && back && kept && hidden, "mode_slot_round_trip",
                $"shown:{shown} entered:{entered} back:{back} kept:{kept} hidden:{hidden}");
            state.ShowAll();
            _world.Host.Scene.Camera.Zoom = 1f;
            _world.GoTo(0, 1323, 1624);
        }));

        // Narrow: the range folds into one button.
        steps.Add((1, () => _world.SetFixedSize(new Vector2I(480, 400))));
        steps.Add((OverlaySettle, () =>
        {
            overlay.CheckCollapse();
            OverlayExpect(overlay.IsCollapsed && overlay.CollapsedButton.Visible, "narrow_overlay_collapses");
            OverlayShot("narrow");
            _world.SetFixedSize(null);
        }));

        // Every control inside the stage at three editor widths.
        var outside = new List<string>();
        foreach (int width in new[] { 1920, 1366, 1024 })
        {
            int w = width;
            steps.Add((1, () => GetWindow().Size = new Vector2I((int)(w * scale), (int)((w == 1920 ? 1080 : 768) * scale))));
            steps.Add((OverlaySettle * 2, () =>
            {
                overlay.CheckCollapse();
                Rect2 stage = overlay.GetParentControl().GetGlobalRect().Grow(1);
                foreach (Control c in overlay.VisibleControls())
                    if (!stage.Encloses(c.GetGlobalRect())) outside.Add($"{w}:{c.AccessibilityName}{c.Name}");
                OverlayShot($"width_{w}");
            }));
        }
        steps.Add((1, () => OverlayExpect(outside.Count == 0, "overlay_inside_stage", string.Join(", ", outside))));

        steps.Add((1, () =>
        {
            GetWindow().Size = windowSize; GetWindow().Mode = windowMode;
            string after = HashTree(projectRoot);
            OverlayExpect(projectRoot != null && after == projectHash, "project_untouched_by_view_controls", projectRoot == null ? "no project" : null);
        }));
        return steps;
    }

    /// <summary>A stand-in view mode, compiled only into the smoke.</summary>
    private sealed class FakeViewMode : IWorldViewMode
    {
        public bool Entered;
        public (int X, int Y, float Zoom)? Move;

        public string Name => "Fake";
        public string Tooltip => "Smoke test view mode";

        public Control Enter(WorldViewState state, WorldHost host)
        {
            Entered = true;
            return new ColorRect { Color = new Color(0.1f, 0.1f, 0.2f), Name = "FakeViewMode" };
        }

        public void Exit(WorldViewState state)
        {
            if (Move is (int x, int y, float z))
            {
                state.CentreX = x;
                state.CentreY = y;
                state.Zoom = z;
            }
        }
    }
}
#endif
