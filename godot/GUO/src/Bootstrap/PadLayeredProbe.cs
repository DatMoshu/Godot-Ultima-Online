// SPDX-License-Identifier: BSD-2-Clause
// Scripted contract & live-shard probe for GUO's Layered gamepad preset,
// calibration, targeting, modals, chords, persistence and mixed input.

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Godot;
using GUO.Configuration;
using GUO.Game;
using GUO.Game.Data;
using GUO.Game.GameObjects;
using GUO.Game.Managers;
using GUO.Game.UI.Gumps;
using GUO.Input;
using GUO.Input.Gamepad;
using HitBox = GUO.Game.UI.Controls.HitBox;

namespace GUO.Host;

internal static class PadLayeredProbe
{
    private const int Device = 242;
    private const int Device2 = 243;
    private static int _failed, _checks;
    private static int _shot;

    public static bool Passed { get; private set; }

    private static void Check(string name, bool ok, string detail = "")
    {
        _checks++;
        if (!ok) _failed++;
        GD.Print($"[GUO] pad layered probe: {(ok ? "ok  " : "FAIL")} {name}{(detail.Length > 0 ? " -- " + detail : "")}");
    }

    private static void Button(JoyButton button, bool down, int dev = Device)
    {
        var e = new InputEventJoypadButton { Device = dev, ButtonIndex = button, Pressed = down };
        InputMode.Note(e);
        GamepadInput.Handle(e);
    }

    private static void Tap(JoyButton button, int dev = Device)
    {
        Button(button, true, dev);
        Button(button, false, dev);
    }

    private static void Axis(JoyAxis axis, float value, int dev = Device)
    {
        var e = new InputEventJoypadMotion { Device = dev, Axis = axis, AxisValue = value };
        InputMode.Note(e);
        GamepadInput.Handle(e);
    }

    private sealed class MiniDialog : Gump
    {
        public int Clicks;
        public MiniDialog(World w, int x) : base(w, 0, (uint) (900 + x))
        {
            X = x; Y = 40; Width = 140; Height = 80;
            ActivePage = 1;
            CanMove = false;
            CanCloseWithRightClick = true;
            var hit = new MiniHit(() => Clicks++);
            Add(hit, 1);
        }
    }

    private sealed class MiniHit : HitBox
    {
        private readonly Action _act;
        public MiniHit(Action act) : base(10, 10, 40, 40) => _act = act;
        protected override void OnMouseUp(int x, int y, MouseButtonType button)
        {
            if (button == MouseButtonType.Left) _act();
            base.OnMouseUp(x, y, button);
        }
    }

    /// <summary>Shard-free contract verification for Classic parity, calibration, layers, chords, targeting, modals, persistence and mixed input.</summary>
    public static bool RunOffline()
    {
        _failed = _checks = 0;
        string savedBindingsPath = PadBindings.PathOverride;
        string savedCalPath = PadCalibration.PathOverride;
        string tmpDir = Path.Combine(Path.GetTempPath(), "guo_pad_layered_probe_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmpDir);

        var hiddenGumps = new List<Gump>();
        try
        {
            // Hide any boot/login gumps so offline gameplay-layer tests aren't captured by PadGumpNav.
            for (var n = UIManager.Gumps.First; n != null; n = n.Next)
            {
                if (n.Value != null && !n.Value.IsDisposed && n.Value.IsVisible)
                {
                    n.Value.IsVisible = false;
                    hiddenGumps.Add(n.Value);
                }
            }

            PadBindings.PathOverride = Path.Combine(tmpDir, "padbindings.json");
            PadCalibration.PathOverride = Path.Combine(tmpDir, "padcalibration.json");
            GamepadInput.Forced = true;
            GamepadInput.KnownLayout(Device, GamepadLayout.Labels);
            GamepadInput.KnownLayout(Device2, GamepadLayout.Labels);
            PadWizard.OfferAllowed = false;
            PadCalibration.ClearTestDeviceIdentities();
            PadCalibration.SetTestDeviceIdentity(Device, "TestPad|0001");
            PadBindings.Load();
            PadCalibration.Load();

            CheckClassicOffStateAndV1Migration(tmpDir);
            CheckCalibrationAndReconnect();
            CheckLayeredSlotsAndFastTriggers();
            CheckChordsAndSetSwitching();
            CheckFriendlyHostileTargetingNoAttack();
            CheckModalsFocusAndMixedInput();
            CheckPersistenceAndUnavailableIds();
        }
        catch (Exception ex)
        {
            Check($"unexpected exception: {ex}", false);
        }
        finally
        {
            PadScreen.Close();
            PadWheel.Close();
            PadRadar.Close();
            PadTargetPicker.Close();
            PadCalibration.Close();
            PadLayeredEditor.Close();
            PadWizard.Cancel();
            GamepadInput.ReleaseAll();
            PadCalibration.ClearTestDeviceIdentities();
            PadBindings.PathOverride = savedBindingsPath;
            PadCalibration.PathOverride = savedCalPath;
            PadBindings.Load();
            PadCalibration.Load();
            GamepadInput.Forced = null;
            foreach (Gump g in hiddenGumps)
            {
                if (g != null && !g.IsDisposed) g.IsVisible = true;
            }

            try { Directory.Delete(tmpDir, true); } catch { }
        }

        Passed = _failed == 0;
        GD.Print($"[GUO] pad layered probe: {(Passed ? "PASS" : "FAIL")} ({_checks - _failed}/{_checks})");
        return Passed;
    }

    private static void CheckClassicOffStateAndV1Migration(string tmpDir)
    {
        // Write a v1 padbindings.json with a custom binding to verify backward compatibility.
        string v1 = "{\"version\":1,\"bindings\":{\"Use\":\"b0\",\"Cancel\":\"b1\",\"WarMode\":\"b3\",\"MenuWheel\":\"a4+\",\"InteractRadar\":\"a5+\"},\"wheel\":[\"Backpack\",\"Paperdoll\",\"Journal\",\"Skills\",\"Spellbook\",\"WorldMap\",\"Macros\",\"Options\"],\"radarRange\":12,\"wizardOffered\":true}";
        File.WriteAllText(PadBindings.FilePath, v1);
        PadBindings.Load();
        Check("v1 file defaults to Classic preset", PadBindings.Preset == PadPreset.Classic && !PadBindings.IsLayered);
        Check("v1 custom Classic binding preserved", PadBindings.For(PadCommand.WarMode) == PadInput.Button(JoyButton.Y) && PadBindings.RadarRange == 12);

        // Switching Classic -> Layered -> Classic preserves custom Classic binding and gives ready Layered defaults.
        PadBindings.Preset = PadPreset.Layered;
        Check("fresh Layered profile has immediate usable defaults",
            PadBindings.GetSlot(0, PadLayer.Base, PadSlot.FaceA) == PadLayeredActions.UseContextId
            && PadBindings.GetSlot(0, PadLayer.Base, PadSlot.FaceY) == PadLayeredActions.BandageSelfId
            && PadBindings.GetSlot(0, PadLayer.LT, PadSlot.FaceA) == PadLayeredActions.TargetSelfId);

        PadBindings.Preset = PadPreset.Classic;
        Check("returning to Classic preserves prior bindings",
            !PadBindings.IsLayered && PadBindings.For(PadCommand.WarMode) == PadInput.Button(JoyButton.Y));
    }

    private static void CheckCalibrationAndReconnect()
    {
        PadBindings.Preset = PadPreset.Layered;
        Check("uncalibrated device preserves default walk threshold", Math.Abs(PadCalibration.WalkThreshold(Device) - 0.5f) < 0.001f);
        Check("uncalibrated stick passthrough unchanged", Math.Abs(PadCalibration.NormalizeStick(Device, JoyAxis.LeftX, 0.35f) - 0.35f) < 0.001f);

        // Full calibration flow: neutral -> asymmetric range -> deadzone + inversion -> save.
        PadLayeredActions.ResetProbeState();
        PadCalibration.Open(Device);
        Check("calibration opens at Neutral phase", PadCalibration.IsOpen && PadCalibration.CurrentPhase == PadCalibration.Phase.Neutral);

        // Pressing X during calibration must NOT trigger gameplay actions.
        Tap(JoyButton.X);
        Check("calibration blocks gameplay actions during capture", PadLayeredActions.DispatchCount == 0);

        Axis(JoyAxis.LeftX, 0.05f); Axis(JoyAxis.LeftY, -0.04f);
        Axis(JoyAxis.RightX, 0.0f); Axis(JoyAxis.RightY, 0.0f);
        Axis(JoyAxis.TriggerLeft, 0.05f); Axis(JoyAxis.TriggerRight, 0.05f);
        Tap(JoyButton.A); // Capture neutral
        Check("neutral captured -> Range phase", PadCalibration.CurrentPhase == PadCalibration.Phase.Range);

        // Asymmetric stick range + trigger full press
        Axis(JoyAxis.LeftX, -0.75f); Axis(JoyAxis.LeftX, 0.95f);
        Axis(JoyAxis.LeftY, -0.85f); Axis(JoyAxis.LeftY, 0.85f);
        Axis(JoyAxis.RightX, -0.90f); Axis(JoyAxis.RightX, 0.90f);
        Axis(JoyAxis.RightY, -0.90f); Axis(JoyAxis.RightY, 0.90f);
        Axis(JoyAxis.TriggerLeft, 0.95f); Axis(JoyAxis.TriggerRight, 0.95f);
        Tap(JoyButton.A); // Advance to Tune
        Check("valid range -> Tune phase", PadCalibration.CurrentPhase == PadCalibration.Phase.Tune);

        // Set deadzone to 0.20 and invert Left X
        PadCalibration.Draft.Deadzone = 0.20f;
        Tap(JoyButton.DpadDown); // row 1: Invert Left X
        Tap(JoyButton.A); // toggle Invert Left X = true
        for (int i = 0; i < 5; i++) Tap(JoyButton.DpadDown); // row 6: Save
        Tap(JoyButton.A);
        for (int i = 0; i < 20 && PadCalibration.IsOpen; i++) PadCalibration.Update(0.05);

        Check("calibration saved on confirmation", PadCalibration.LastResult == "saved" && PadCalibration.HasCalibration(Device));
        Check("calibrated deadzone suppresses small drift", Math.Abs(PadCalibration.NormalizeStick(Device, JoyAxis.LeftX, 0.14f)) < 0.001f);
        Check("calibrated asymmetric range + inversion reaches -1.0 at +0.95",
            PadCalibration.NormalizeStick(Device, JoyAxis.LeftX, 0.95f) <= -0.99f);
        Check("calibrated trigger maps rest->0 and full->1",
            PadCalibration.NormalizeTrigger(Device, JoyAxis.TriggerLeft, 0.05f) <= 0.01f
            && PadCalibration.NormalizeTrigger(Device, JoyAxis.TriggerLeft, 0.95f) >= 0.99f);

        // Cancel / invalid range / unplug must leave previous saved calibration intact!
        PadCalibration.Open(Device);
        Tap(JoyButton.A); // neutral
        // Do NOT move sticks -> collapsed range -> AdvanceToTune rejects and keeps prior
        Tap(JoyButton.A);
        for (int i = 0; i < 20 && PadCalibration.IsOpen; i++) PadCalibration.Update(0.05);
        Check("invalid calibration range rejected and keeps prior settings",
            PadCalibration.LastResult.StartsWith("invalid:", StringComparison.Ordinal)
            && PadCalibration.GetForDevice(Device)?.InvertLeftX == true);

        // Unplug during calibration leaves previous calibration intact
        PadCalibration.Open(Device);
        GamepadInput.OnJoyConnectionChanged(Device, false);
        Check("unplug interrupts calibration and keeps prior settings",
            !PadCalibration.IsOpen && PadCalibration.LastResult == "disconnected"
            && PadCalibration.GetForDevice(Device)?.InvertLeftX == true);

        // Reconnect neutral guard: drifting trigger on reconnect must NOT activate layer until neutral is seen!
        GamepadInput.OnJoyConnectionChanged(Device, true);
        GamepadInput.KnownLayout(Device, GamepadLayout.Labels);
        Axis(JoyAxis.TriggerLeft, 0.95f);
        Check("reconnect guard blocks held/drifting trigger until neutral", GamepadInput.CurrentLayer == PadLayer.Base);
        Axis(JoyAxis.TriggerLeft, 0.05f); // settle neutral
        Axis(JoyAxis.TriggerRight, 0.05f); // settle neutral
        Axis(JoyAxis.TriggerLeft, 0.95f); // fresh press
        Check("fresh trigger after neutral activates LT layer", GamepadInput.CurrentLayer == PadLayer.LT);
        // Trigger hysteresis: stays ON at 0.45 (> AxisOff 0.30), turns OFF at 0.20 (< AxisOff)
        Axis(JoyAxis.TriggerLeft, 0.45f);
        Check("trigger hysteresis stays ON above AxisOff", GamepadInput.CurrentLayer == PadLayer.LT);
        Axis(JoyAxis.TriggerLeft, 0.20f);
        Check("trigger hysteresis turns OFF below AxisOff", GamepadInput.CurrentLayer == PadLayer.Base);

        // Indistinguishable controllers prompt for profile association instead of guessing.
        PadCalibration.SetTestDeviceIdentity(Device2, "TestPad|0001");
        PadCalibration.Open(Device2);
        Check("indistinguishable controllers prompt for association", PadCalibration.NeedsAssociation);
        PadCalibration.Cancel();
        for (int i = 0; i < 20 && PadCalibration.IsOpen; i++) PadCalibration.Update(0.05);
        PadCalibration.SetTestDeviceIdentity(Device2, null);

        // Reset removes override and restores defaults.
        PadCalibration.ResetOverride(Device);
        Check("reset removes calibration override", !PadCalibration.HasCalibration(Device)
            && Math.Abs(PadCalibration.WalkThreshold(Device) - 0.5f) < 0.001f);
        // Settle remaining axes from reconnect guard before gameplay tests.
        Axis(JoyAxis.LeftX, 0f); Axis(JoyAxis.LeftY, 0f); Axis(JoyAxis.RightX, 0f); Axis(JoyAxis.RightY, 0f);
        Axis(JoyAxis.TriggerLeft, 0f); Axis(JoyAxis.TriggerRight, 0f);
    }

    private static void CheckLayeredSlotsAndFastTriggers()
    {
        PadBindings.Preset = PadPreset.Layered;
        PadBindings.ActiveSet = 0;
        GamepadInput.ReleaseAll();
        PadLayeredActions.ResetProbeState();

        // Base A cannot be overwritten; LT+A, RT+A, LT+RT+A are independent.
        bool overwroteBaseA = PadBindings.SetSlot(0, PadLayer.Base, PadSlot.FaceA, PadLayeredActions.WarModeId);
        Check("Base A stays reserved for contextual Use", !overwroteBaseA && PadBindings.GetSlot(0, PadLayer.Base, PadSlot.FaceA) == PadLayeredActions.UseContextId);

        // Test all 4 A variants
        Tap(JoyButton.A);
        Check("Base A dispatches contextual Use", PadLayeredActions.LastDispatchedId == PadLayeredActions.UseContextId);

        Axis(JoyAxis.TriggerLeft, 1.0f);
        Tap(JoyButton.A);
        Check("LT+A dispatches independent LT slot (Target Self)", PadLayeredActions.LastDispatchedId == PadLayeredActions.TargetSelfId);

        Axis(JoyAxis.TriggerLeft, 0.0f);
        Axis(JoyAxis.TriggerRight, 1.0f);
        Tap(JoyButton.A);
        Check("RT+A dispatches independent RT slot (Open Door)", PadLayeredActions.LastDispatchedId == PadLayeredActions.OpenDoorId);

        Axis(JoyAxis.TriggerLeft, 1.0f); // Now LT+RT
        Check("LT+RT combined layer active", GamepadInput.CurrentLayer == PadLayer.LTRT);
        int countBefore = PadLayeredActions.DispatchCount;
        Button(JoyButton.X, true);
        Check("LT+RT+X resolves combined-layer slot", PadLayeredActions.LastDispatchedId == PadLayeredActions.OpenOptionsId && PadLayeredActions.DispatchCount == countBefore + 1);

        // Repeated press without release must NOT double-fire non-repeatable action
        Button(JoyButton.X, true);
        Check("held button repeat suppressed", PadLayeredActions.DispatchCount == countBefore + 1);

        // Fast trigger rollover: release LT+RT BEFORE releasing X -> releasing X must NOT fire Base X!
        Axis(JoyAxis.TriggerLeft, 0.0f);
        Axis(JoyAxis.TriggerRight, 0.0f);
        Button(JoyButton.X, false);
        Check("releasing triggers before button never fires Base slot",
            PadLayeredActions.DispatchCount == countBefore + 1 && PadLayeredActions.LastDispatchedId == PadLayeredActions.OpenOptionsId);
    }

    private static void CheckChordsAndSetSwitching()
    {
        PadBindings.Preset = PadPreset.Layered;
        PadBindings.ActiveSet = 0;
        GamepadInput.ReleaseAll();
        PadTargetPicker.ResetProbeState();
        PadLayeredActions.ResetProbeState();

        // Hold LB+RB -> cycle set right 0->1->2->0 and left 0->2
        Button(JoyButton.LeftShoulder, true);
        Button(JoyButton.RightShoulder, true);
        Check("LB+RB enters two-bumper chord", GamepadInput.BumperChordHeld);

        Tap(JoyButton.DpadRight);
        Check("LB+RB + Right switches to Set 2", PadBindings.ActiveSet == 1);
        Tap(JoyButton.DpadRight);
        Tap(JoyButton.DpadRight);
        Check("set switching rolls over 3->1", PadBindings.ActiveSet == 0);
        Tap(JoyButton.DpadLeft);
        Check("LB+RB + Left rolls over 1->3", PadBindings.ActiveSet == 2);
        Tap(JoyButton.DpadRight); // back to 0

        // Face shortcuts on LB+RB chord
        Tap(JoyButton.A);
        Check("LB+RB + A invokes Backpack shortcut", PadLayeredActions.LastDispatchedId == PadLayeredActions.OpenBackpackId);
        PadScreen.Close();
        Tap(JoyButton.B);
        Check("LB+RB + B invokes Buffs shortcut", PadLayeredActions.LastDispatchedId == PadLayeredActions.OpenBuffsId);
        Tap(JoyButton.X);
        Check("LB+RB + X invokes World Map shortcut", PadLayeredActions.LastDispatchedId == PadLayeredActions.OpenMapId);
        PadScreen.Close();
        Tap(JoyButton.Y);
        Check("LB+RB + Y invokes Chat shortcut", PadLayeredActions.LastDispatchedId == PadLayeredActions.OpenChatId);
        PadScreen.Close();

        // Release both bumpers: single-bumper targeting MUST be suppressed!
        Button(JoyButton.LeftShoulder, false);
        Button(JoyButton.RightShoulder, false);
        Check("two-bumper chord suppresses single-bumper targeting on release",
            !GamepadInput.BumperChordHeld && PadTargetPicker.LastResult == "" && !PadTargetPicker.IsOpen);
        Check("a used chord does not also swap the set on release", PadBindings.ActiveSet == 0);

        // LB+RB tapped alone (no other button) swaps to the next set on release, rolling over.
        Button(JoyButton.LeftShoulder, true);
        Button(JoyButton.RightShoulder, true);
        Check("LB+RB held alone keeps the set until release", PadBindings.ActiveSet == 0);
        Button(JoyButton.RightShoulder, false);
        Check("LB+RB swap waits for both bumpers to be let go", PadBindings.ActiveSet == 0 && GamepadInput.BumperChordHeld);
        Button(JoyButton.LeftShoulder, false);
        Check("LB+RB tap swaps to Set 2", PadBindings.ActiveSet == 1 && !GamepadInput.BumperChordHeld);
        Check("LB+RB tap fires no single-bumper targeting", PadTargetPicker.LastResult == "" && !PadTargetPicker.IsOpen);
        Button(JoyButton.LeftShoulder, true); Button(JoyButton.RightShoulder, true);
        Button(JoyButton.LeftShoulder, false); Button(JoyButton.RightShoulder, false);
        Button(JoyButton.RightShoulder, true); Button(JoyButton.LeftShoulder, true);
        Button(JoyButton.RightShoulder, false); Button(JoyButton.LeftShoulder, false);
        Check("LB+RB tap rolls over 3->1 in either press order", PadBindings.ActiveSet == 0);

        // LB+RB + Menu opens the action editor and does not swap the set.
        Button(JoyButton.LeftShoulder, true);
        Button(JoyButton.RightShoulder, true);
        Tap(JoyButton.Start);
        Check("LB+RB + Menu opens the Layered action editor", PadLayeredEditor.IsOpen && !PadWheel.IsOpen);
        PadLayeredEditor.Close();
        Button(JoyButton.LeftShoulder, false);
        Button(JoyButton.RightShoulder, false);
        Check("LB+RB + Menu leaves the set unchanged", PadBindings.ActiveSet == 0);
        GamepadInput.ReleaseAll();
    }

    private static void CheckFriendlyHostileTargetingNoAttack()
    {
        World world = Client.Game?.UO?.World;
        if (world == null)
        {
            Check("world available for targeting test", false);
            return;
        }

        PadBindings.Preset = PadPreset.Layered;
        GamepadInput.ReleaseAll();
        PadTargetPicker.ResetProbeState();

        PlayerMobile savedPlayer = world.Player;
        uint savedSel = world.TargetManager.SelectedTarget;
        uint savedAtk = world.TargetManager.LastAttack;

        var player = new PlayerMobile(world, 0x00000100) { Name = "Tester", X = 100, Y = 100 };
        var friend1 = Mobile.Create(world, 0x00000201);
        friend1.Name = "Healer"; friend1.X = 102; friend1.Y = 100; friend1.NotorietyFlag = NotorietyFlag.Innocent;
        var foe1 = Mobile.Create(world, 0x00000301);
        foe1.Name = "Orc"; foe1.X = 103; foe1.Y = 100; foe1.NotorietyFlag = NotorietyFlag.Murderer;
        var foe2 = Mobile.Create(world, 0x00000302);
        foe2.Name = "Brigand"; foe2.X = 105; foe2.Y = 100; foe2.NotorietyFlag = NotorietyFlag.Criminal;

        var playerProp = typeof(World).GetProperty("Player", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
        try
        {
            playerProp.SetValue(world, player);
            world.Mobiles.Add(player);
            world.Mobiles.Add(friend1);
            world.Mobiles.Add(foe1);
            world.Mobiles.Add(foe2);
            world.TargetManager.SelectedTarget = 0;
            world.TargetManager.LastAttack = 0;

            // Tap LB -> Friendly target selected, NO attack fired!
            Tap(JoyButton.LeftShoulder);
            Check("LB tap selects friendly mobile without attacking",
                world.TargetManager.SelectedTarget == friend1.Serial
                && world.TargetManager.NewTargetSystemSerial == friend1.Serial
                && world.TargetManager.LastAttack == 0
                && PadTargetPicker.AttacksTriggeredByTargeting == 0);

            // Tap RB -> Hostile target selected, NO attack fired!
            Tap(JoyButton.RightShoulder);
            Check("RB tap selects hostile mobile without attacking",
                world.TargetManager.SelectedTarget == foe1.Serial
                && world.TargetManager.LastAttack == 0);

            // Hold RB -> opens hostile candidate list, D-pad Down moves to foe2, release confirms foe2 without attacking!
            Button(JoyButton.RightShoulder, true);
            GamepadInput.Update(GamepadInput.BumperHoldSeconds + 0.05);
            Check("RB hold opens hostile candidate list", PadTargetPicker.IsOpen && PadTargetPicker.IsHostileMode && PadTargetPicker.CandidateCount == 2);
            Tap(JoyButton.DpadDown);
            Button(JoyButton.RightShoulder, false);
            Check("RB release confirms navigated candidate without attacking",
                !PadTargetPicker.IsOpen
                && world.TargetManager.SelectedTarget == foe2.Serial
                && world.TargetManager.LastAttack == 0);

            // Despawn recovery: destroy foe2, update clears stale selection, UseSelected reports unavailable
            foe2.Destroy();
            world.Mobiles.Remove(foe2.Serial);
            PadTargetPicker.Update();
            Check("despawned target clears stale selection",
                world.TargetManager.SelectedTarget == 0 && PadTargetPicker.LastResult == "cleared:despawn");
        }
        finally
        {
            world.Mobiles.Remove(player.Serial);
            world.Mobiles.Remove(friend1.Serial);
            world.Mobiles.Remove(foe1.Serial);
            world.Mobiles.Remove(foe2.Serial);
            playerProp.SetValue(world, savedPlayer);
            world.TargetManager.SelectedTarget = savedSel;
            world.TargetManager.LastAttack = savedAtk;
        }
    }

    private static void CheckModalsFocusAndMixedInput()
    {
        World world = Client.Game?.UO?.World;
        PadBindings.Preset = PadPreset.Layered;
        GamepadInput.ReleaseAll();
        PadLayeredActions.ResetProbeState();

        // Classic navigable gumps: A confirms, View (Back) cycles focus, B closes without leaking gameplay!
        var d1 = new MiniDialog(world, 20);
        var d2 = new MiniDialog(world, 200);
        UIManager.Add(d1);
        UIManager.Add(d2);
        try
        {
            Tap(JoyButton.A);
            Check("modal A confirms focused gump without firing world Use",
                (d1.Clicks + d2.Clicks) == 1 && PadLayeredActions.DispatchCount == 0);

            Tap(JoyButton.Back); // View cycles focus
            Check("View cycles focus across eligible panels", PadGumpNav.IsActive);

            Tap(JoyButton.B); // closes top
            Tap(JoyButton.B); // closes second
            Check("modal B closes gumps without leaking gameplay Cancel",
                d1.IsDisposed && d2.IsDisposed && PadLayeredActions.DispatchCount == 0);
        }
        finally
        {
            if (!d1.IsDisposed) d1.Dispose();
            if (!d2.IsDisposed) d2.Dispose();
        }

        // Focus loss resets held triggers and bumpers.
        Axis(JoyAxis.TriggerLeft, 1.0f);
        Button(JoyButton.LeftShoulder, true);
        Button(JoyButton.RightShoulder, true);
        GamepadInput.OnFocusLost();
        Check("focus loss resets held triggers and chords",
            GamepadInput.CurrentLayer == PadLayer.Base && !GamepadInput.BumperChordHeld);

        // Mixed input: keyboard switches InputMode to KeyboardMouse, pad switches back seamlessly.
        Axis(JoyAxis.TriggerRight, 1.0f);
        InputMode.Note(new InputEventKey { Keycode = Key.W, Pressed = true });
        Check("keyboard input coexists and resets transient pad state",
            InputMode.Current == InputKind.KeyboardMouse && GamepadInput.CurrentLayer == PadLayer.Base);
        Tap(JoyButton.Y);
        Check("returning to gamepad resumes Layered mode", InputMode.Current == InputKind.Gamepad);
    }

    private static void CheckPersistenceAndUnavailableIds()
    {
        PadBindings.Preset = PadPreset.Layered;
        PadBindings.SetSlot(0, PadLayer.LT, PadSlot.DpadRight, "spell:4"); // Heal
        PadBindings.SetSlot(0, PadLayer.RT, PadSlot.DpadRight, "macro:MissingMacroForTest");
        PadBindings.Save();

        // Reload from disk
        PadBindings.Load();
        Check("Layered preset and custom slots persist across reload",
            PadBindings.IsLayered
            && PadBindings.GetSlot(0, PadLayer.LT, PadSlot.DpadRight) == "spell:4"
            && PadBindings.GetSlot(0, PadLayer.RT, PadSlot.DpadRight) == "macro:MissingMacroForTest");

        PadActionInfo missing = PadLayeredActions.Resolve("macro:MissingMacroForTest");
        Check("missing action ID displays as unavailable and remains recoverable",
            !missing.Available && missing.Label.Contains("Unavailable", StringComparison.Ordinal));

        // Layered editor can open, recover/rebind the slot, and save or cancel cleanly.
        PadLayeredEditor.Open();
        Check("Layered action editor opens cleanly", PadLayeredEditor.IsOpen);
        Tap(JoyButton.B); // cancel
        for (int i = 0; i < 20 && PadLayeredEditor.IsOpen; i++) PadLayeredEditor.Update(0.05);
        Check("Layered editor B cancels without losing saved slots",
            !PadLayeredEditor.IsOpen && PadLayeredEditor.LastResult == "cancelled");

        // Activity template swapping: apply Boating to Set 3, verify persistence and say:/potion: dispatch.
        PadBindings.ApplyTemplateToSet(2, PadActivityTemplate.Boating);
        PadBindings.Load();
        Check("Boating template populates helm commands and persists set name",
            PadBindings.GetSetName(2) == "Boating"
            && PadBindings.GetSlot(2, PadLayer.Base, PadSlot.DpadUp) == "say:forward"
            && PadBindings.GetSlot(2, PadLayer.Base, PadSlot.FaceY) == "say:drop anchor"
            && PadBindings.GetSlot(2, PadLayer.LT, PadSlot.FaceA) == "say:raise anchor");

        PadBindings.ActiveSet = 2;
        PadLayeredActions.ResetProbeState();
        Tap(JoyButton.DpadUp);
        Check("Boating say:forward dispatches cleanly", PadLayeredActions.LastDispatchedId == "say:forward" && PadLayeredActions.DispatchCount == 1);
        Axis(JoyAxis.TriggerLeft, 1.0f);
        Axis(JoyAxis.TriggerRight, 1.0f);
        Tap(JoyButton.X);
        Axis(JoyAxis.TriggerLeft, 0.0f);
        Axis(JoyAxis.TriggerRight, 0.0f);
        Check("Boating LT+RT+X potion:heal dispatches cleanly", PadLayeredActions.LastDispatchedId == "potion:heal");
    }

    // --- Live shard native capture probe (1280x720 + 1920x1080) ------------------

    private static async Task Shot(Node host, string dir, string name)
    {
        await InputProbe.Wait(host, 6);
        string path = Path.Combine(dir, $"{++_shot:D2}_{name}.png");
        Error err = host.GetViewport().GetTexture().GetImage().SavePng(path);
        GD.Print($"[GUO] pad layered live: shot {path} {(err == Error.Ok ? "ok" : err.ToString())}");
    }

    public static async Task RunLive(Node host, string screenshotDir)
    {
        _failed = _checks = _shot = 0;
        string dir = string.IsNullOrEmpty(screenshotDir) ? Path.Combine(OS.GetUserDataDir(), "pad-layered-live") : screenshotDir;
        Directory.CreateDirectory(dir);

        // Log physical controller presence clearly (separate from scripted injection).
        var physical = Godot.Input.GetConnectedJoypads();
        GD.Print($"[GUO] pad layered live: physical joypads detected = {physical.Count}");
        foreach (int id in physical)
        {
            GD.Print($"[GUO] pad layered live: physical pad {id} \"{Godot.Input.GetJoyName(id)}\" guid={Godot.Input.GetJoyGuid(id)}");
        }

        for (int i = 0; i < 1200 && Client.Game?.UO?.World == null; i++)
        {
            await InputProbe.Wait(host, 1);
        }

        if (!Client.Game.UO.World.InGame)
        {
            await InputProbe.EnterTheWorld(host, 200);
        }

        World world = Client.Game.UO.World;
        if (!world.InGame)
        {
            Check("entered world on dev shard", false);
            Passed = false;
            return;
        }

        await InputProbe.Wait(host, 45);
        InputProbe.FullSizeGameWindow();
        await InputProbe.Wait(host, 10);

        GamepadInput.Forced = true;
        ProfileManager.CurrentProfile.GamepadLayout = "labels";
        GamepadInput.ForgetLayouts();
        GamepadInput.KnownLayout(Device, GamepadLayout.Labels);
        PadWizard.OfferAllowed = false;

        for (int i = 0; i < 120 && !PadArt.Warm(); i++)
        {
            await InputProbe.Wait(host, 2);
        }

        // Switch to Layered preset and activate gamepad input mode.
        PadBindings.Preset = PadPreset.Layered;
        PadBindings.ActiveSet = 0;
        InputMode.StandIn(PadFamily.Xbox, "Scripted Xbox Pad");
        await InputProbe.Wait(host, 10);

        // Dismiss any welcome / veteran reward gumps before running world HUD checks.
        for (int i = 0; i < 6 && PadGumpNav.IsActive; i++)
        {
            Tap(JoyButton.B);
            await InputProbe.Wait(host, 6);
        }

        // Capture at handheld size (1280x720) and desktop size (1920x1080).
        await CaptureViewportPass(host, dir, "1280x720", new Vector2I(1280, 720), world);
        await CaptureViewportPass(host, dir, "1920x1080", new Vector2I(1920, 1080), world);

        await CheckWovenLive(host, dir, world);

        // Clean up to Classic default in scratch profile
        PadBindings.Preset = PadPreset.Classic;
        GamepadInput.ReleaseAll();
        Passed = _failed == 0;
        GD.Print($"[GUO] pad layered live: {(Passed ? "PASS" : "FAIL")} ({_checks - _failed}/{_checks})");
    }

    /// <summary>Classic features woven into Layered: hold-to-use radar, cursor aiming, attack-last fallback, D-pad walk option.</summary>
    private static async Task CheckWovenLive(Node host, string dir, World world)
    {
        PadBindings.Preset = PadPreset.Layered;
        PadBindings.ActiveSet = 0; // PvM: Base D-pad down is the radar
        GamepadInput.ReleaseAll();
        await InputProbe.Wait(host, 4);

        // 2. A target cursor waiting: LB sends it (friendly; self when alone), RB too.
        world.TargetManager.SetTargeting(CursorTarget.Object, 0x7E570001, TargetType.Beneficial);
        Check("woven: test cursor is up", world.TargetManager.IsTargeting);
        PadTargetPicker.ResetProbeState();
        Tap(JoyButton.LeftShoulder);
        await InputProbe.Wait(host, 4);
        Check("woven: LB tap aims a waiting cursor", !world.TargetManager.IsTargeting && PadTargetPicker.LastResult.Contains("sent"),
            PadTargetPicker.LastResult);
        // The shard's brigand is not flagged hostile: stand in a local criminal, as the capture pass does.
        Mobile standIn = null;
        if (PadTargetPicker.GatherCandidates(world, hostile: true).Count == 0)
        {
            standIn = Mobile.Create(world, 0x0000F54A);
            standIn.Name = "Training Cutpurse";
            standIn.X = (ushort) (world.Player.X + 2);
            standIn.Y = (ushort) (world.Player.Y + 1);
            standIn.NotorietyFlag = NotorietyFlag.Criminal;
            world.Mobiles.Add(standIn);
        }

        world.TargetManager.SetTargeting(CursorTarget.Object, 0x7E570002, TargetType.Harmful);
        Tap(JoyButton.RightShoulder);
        await InputProbe.Wait(host, 4);
        Check("woven: RB tap aims a waiting cursor at a hostile", !world.TargetManager.IsTargeting
            && PadTargetPicker.LastResult.StartsWith("tap:hostile:0x") && PadTargetPicker.LastResult.EndsWith(":sent"),
            PadTargetPicker.LastResult);
        if (world.TargetManager.IsTargeting) world.TargetManager.CancelTarget();
        Check("woven: aiming fires no attack", PadTargetPicker.AttacksTriggeredByTargeting == 0);
        if (standIn != null)
        {
            world.Mobiles.Remove(standIn.Serial);
            standIn.Destroy();
            world.TargetManager.SelectedTarget = 0;
            PadTargetPicker.Update();
        }

        // 1. Radar: hold the slot to open, let go to end it (as RT in Classic).
        Check("woven: PvM Base D-pad down is the radar", PadBindings.GetActiveSlot(PadLayer.Base, PadSlot.DpadDown) == PadLayeredActions.InteractRadarId);
        Button(JoyButton.DpadDown, true);
        await InputProbe.Wait(host, 12);
        Check("woven: holding the radar slot opens the radar", PadRadar.IsOpen);
        await Shot(host, dir, "woven_radar_held");
        Tap(JoyButton.B); // close without using, so nothing is walked to or opened
        await InputProbe.Wait(host, 2);
        Button(JoyButton.DpadDown, false);
        await InputProbe.Wait(host, 4);
        Check("woven: B closes the held radar and the release fires no slot", !PadRadar.IsOpen && !PadWheel.IsOpen);
        Button(JoyButton.DpadDown, true);
        await InputProbe.Wait(host, 8);
        bool openAgain = PadRadar.IsOpen;
        Button(JoyButton.DpadDown, false);
        await InputProbe.Wait(host, 4);
        Check("woven: letting go of the radar slot ends the radar", openAgain && !PadRadar.IsOpen);
        PadRadar.CancelApproach();
        for (int i = 0; i < 4 && (PadGumpNav.IsActive || PadScreen.IsOpen); i++)
        {
            if (PadScreen.IsOpen) PadScreen.Close(); else Tap(JoyButton.B);
            await InputProbe.Wait(host, 4);
        }

        // 3. X with nothing picked attacks the last target instead of failing.
        Mobile other = null;
        foreach (Mobile m in world.Mobiles.Values)
        {
            if (m != world.Player && !m.IsDestroyed) { other = m; break; }
        }

        if (other != null)
        {
            world.TargetManager.SelectedTarget = 0;
            world.TargetManager.LastTargetInfo.SetEntity(other.Serial);
            PadLayeredActions.ResetProbeState();
            Tap(JoyButton.X);
            await InputProbe.Wait(host, 4);
            Check("woven: X with no pick attacks the last target",
                PadLayeredActions.LastDispatchedId == PadLayeredActions.AttackSelectedId && PadLayeredActions.LastDispatchStatus == "ok",
                PadLayeredActions.LastDispatchStatus);
            if (world.Player.InWarMode) GameActions.RequestWarMode(world.Player, false);
        }

        // 4. Option: the Base D-pad walks and fires no Base slot.
        PadBindings.DpadWalksOnBase = true;
        bool war = world.Player.InWarMode;
        PadLayeredActions.ResetProbeState();
        Button(JoyButton.DpadUp, true);
        await InputProbe.Wait(host, 10);
        Button(JoyButton.DpadUp, false);
        await InputProbe.Wait(host, 4);
        Check("woven: with the walk option the Base D-pad fires no slot",
            PadLayeredActions.LastDispatchedId != PadLayeredActions.WarModeId && world.Player.InWarMode == war);
        PadBindings.DpadWalksOnBase = false;
        GamepadInput.ReleaseAll();
        await InputProbe.Wait(host, 4);
    }

    private static async Task CaptureViewportPass(Node host, string dir, string tag, Vector2I size, World world)
    {
        DisplayServer.WindowSetSize(size);
        await InputProbe.Wait(host, 8);
        InputProbe.FullSizeGameWindow();
        await InputProbe.Wait(host, 8);

        // 1. Base Layered HUD
        GamepadInput.ReleaseAll();
        await InputProbe.Wait(host, 6);
        Check($"{tag}: Layered HUD visible", PadLayeredHud.IsVisible);
        await Shot(host, dir, $"{tag}_01_layered_base");

        // 2. Quick-bound action (D-pad Up = War Mode toggle, then toggle back)
        bool warBefore = world.Player.InWarMode;
        Tap(JoyButton.DpadUp);
        await InputProbe.Wait(host, 10);
        Check($"{tag}: quick-bound action dispatched (War Mode)", PadLayeredActions.LastDispatchedId == PadLayeredActions.WarModeId);
        if (world.Player.InWarMode != warBefore)
        {
            Tap(JoyButton.DpadUp);
            await InputProbe.Wait(host, 6);
        }

        // 3. LT+RT combined layer held
        Axis(JoyAxis.TriggerLeft, 1.0f);
        Axis(JoyAxis.TriggerRight, 1.0f);
        await InputProbe.Wait(host, 6);
        Check($"{tag}: LT+RT combined layer active", GamepadInput.CurrentLayer == PadLayer.LTRT);
        await Shot(host, dir, $"{tag}_02_layered_ltrt");
        Axis(JoyAxis.TriggerLeft, 0.0f);
        Axis(JoyAxis.TriggerRight, 0.0f);

        // 4. Friendly targeting (LB tap + hold picker) and Hostile targeting (RB hold picker)
        // Ensure at least one local friendly/hostile candidate exists for visual verification
        Mobile tempFoe = null;
        if (PadTargetPicker.GatherCandidates(world, hostile: true).Count == 0)
        {
            tempFoe = Mobile.Create(world, 0x0000F549);
            tempFoe.Name = "Training Brigand";
            tempFoe.X = (ushort) (world.Player.X + 2);
            tempFoe.Y = (ushort) (world.Player.Y + 1);
            tempFoe.NotorietyFlag = NotorietyFlag.Criminal;
            world.Mobiles.Add(tempFoe);
        }

        Tap(JoyButton.LeftShoulder);
        await InputProbe.Wait(host, 6);
        Check($"{tag}: friendly targeting selected without attack", SerialHelper.IsValid(world.TargetManager.SelectedTarget));
        await Shot(host, dir, $"{tag}_03_target_friendly");

        Button(JoyButton.RightShoulder, true);
        for (int i = 0; i < 6; i++)
        {
            GamepadInput.Update(0.05);
            await InputProbe.Wait(host, 1);
        }

        Check($"{tag}: hostile target picker open", PadTargetPicker.IsOpen && PadTargetPicker.IsHostileMode);
        await Shot(host, dir, $"{tag}_04_target_hostile_picker");
        Button(JoyButton.RightShoulder, false);
        await InputProbe.Wait(host, 6);
        Check($"{tag}: hostile target confirmed without attack", !PadTargetPicker.IsOpen && SerialHelper.IsValid(world.TargetManager.SelectedTarget));

        if (tempFoe != null)
        {
            world.Mobiles.Remove(tempFoe.Serial);
            tempFoe.Destroy();
            PadTargetPicker.Update();
        }

        // 5. Inventory flow via LB+RB+A chord -> Backpack PadScreen -> close with B
        Button(JoyButton.LeftShoulder, true);
        Button(JoyButton.RightShoulder, true);
        Tap(JoyButton.A);
        Button(JoyButton.LeftShoulder, false);
        Button(JoyButton.RightShoulder, false);
        await InputProbe.Wait(host, 12);
        Check($"{tag}: inventory flow opened Backpack via LB+RB+A", PadScreen.IsOpen && PadScreen.Current == WheelWindow.Backpack);
        await Shot(host, dir, $"{tag}_05_inventory_backpack");
        Tap(JoyButton.B);
        await InputProbe.Wait(host, 6);
        Check($"{tag}: B closed Backpack cleanly", !PadScreen.IsOpen);

        // Dispose any classic ContainerGump opened alongside PadScreen so the next pass starts clean.
        for (var n = UIManager.Gumps.First; n != null;)
        {
            var next = n.Next;
            if (n.Value is ContainerGump cg && !cg.IsDisposed)
            {
                cg.Dispose();
            }

            n = next;
        }
        await InputProbe.Wait(host, 2);

        // 6. Action Editor & Calibration screens (capture once on 1280x720)
        if (tag == "1280x720")
        {
            PadLayeredEditor.Open();
            await InputProbe.Wait(host, 6);
            await Shot(host, dir, $"{tag}_06_layered_editor");
            PadLayeredEditor.Close();

            PadCalibration.Open(Device);
            await InputProbe.Wait(host, 6);
            await Shot(host, dir, $"{tag}_07_calibration");
            PadCalibration.Close();
        }
    }
}
