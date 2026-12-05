// SPDX-License-Identifier: BSD-2-Clause
// GUO addition, not a port: upstream ClassicUO has no gamepad.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Godot;
using GUO.Configuration;
using GUO.Input.Touch;
using GUO.Pregame3D;

namespace GUO.Input.Gamepad
{
    /// <summary>
    /// Per-device stick and trigger calibration: neutral center, measured
    /// positive/negative stick travel (asymmetric range), trigger rest/full
    /// press, deadzone and per-axis inversion. Kept separate from bindings and
    /// palette preferences; hysteresis remains distinct from deadzone and range.
    /// </summary>
    internal sealed class PadDeviceCalibration
    {
        public const float DefaultDeadzone = 0.18f;
        public const float MinDeadzone = 0.05f;
        public const float MaxDeadzone = 0.55f;
        public const float MinValidSpan = 0.25f;

        public string Key { get; set; } = "";
        public string Label { get; set; } = "";

        public float LeftXCenter { get; set; }
        public float LeftYCenter { get; set; }
        public float RightXCenter { get; set; }
        public float RightYCenter { get; set; }

        public float LeftXMin { get; set; } = -1f;
        public float LeftXMax { get; set; } = 1f;
        public float LeftYMin { get; set; } = -1f;
        public float LeftYMax { get; set; } = 1f;
        public float RightXMin { get; set; } = -1f;
        public float RightXMax { get; set; } = 1f;
        public float RightYMin { get; set; } = -1f;
        public float RightYMax { get; set; } = 1f;

        public float TriggerLeftRest { get; set; }
        public float TriggerLeftFull { get; set; } = 1f;
        public float TriggerRightRest { get; set; }
        public float TriggerRightFull { get; set; } = 1f;

        public float Deadzone { get; set; } = DefaultDeadzone;
        public bool InvertLeftX { get; set; }
        public bool InvertLeftY { get; set; }
        public bool InvertRightX { get; set; }
        public bool InvertRightY { get; set; }

        public PadDeviceCalibration Clone() => (PadDeviceCalibration) MemberwiseClone();

        public bool IsValid(out string reason)
        {
            if (float.IsNaN(Deadzone) || float.IsInfinity(Deadzone) || Deadzone < MinDeadzone || Deadzone > MaxDeadzone)
            {
                reason = "dead zone out of range";
                return false;
            }

            if (LeftXMax - LeftXCenter < MinValidSpan || LeftXCenter - LeftXMin < MinValidSpan
                || LeftYMax - LeftYCenter < MinValidSpan || LeftYCenter - LeftYMin < MinValidSpan)
            {
                reason = "left stick range too small";
                return false;
            }

            if (RightXMax - RightXCenter < MinValidSpan || RightXCenter - RightXMin < MinValidSpan
                || RightYMax - RightYCenter < MinValidSpan || RightYCenter - RightYMin < MinValidSpan)
            {
                reason = "right stick range too small";
                return false;
            }

            if (TriggerLeftFull - TriggerLeftRest < MinValidSpan || TriggerRightFull - TriggerRightRest < MinValidSpan)
            {
                reason = "trigger range too small";
                return false;
            }

            reason = "";
            return true;
        }

        public float NormalizeStick(JoyAxis axis, float raw)
        {
            float center, min, max;
            bool invert;

            switch (axis)
            {
                case JoyAxis.LeftX:
                    center = LeftXCenter; min = LeftXMin; max = LeftXMax; invert = InvertLeftX;
                    break;
                case JoyAxis.LeftY:
                    center = LeftYCenter; min = LeftYMin; max = LeftYMax; invert = InvertLeftY;
                    break;
                case JoyAxis.RightX:
                    center = RightXCenter; min = RightXMin; max = RightXMax; invert = InvertRightX;
                    break;
                case JoyAxis.RightY:
                    center = RightYCenter; min = RightYMin; max = RightYMax; invert = InvertRightY;
                    break;
                default:
                    return raw;
            }

            float delta = raw - center;
            float span = delta >= 0f ? Math.Max(MinValidSpan, max - center) : Math.Max(MinValidSpan, center - min);
            float norm = Math.Clamp(delta / span, -1f, 1f);
            float abs = Math.Abs(norm);
            float dz = Math.Clamp(Deadzone, MinDeadzone, MaxDeadzone);

            if (abs <= dz)
            {
                norm = 0f;
            }
            else
            {
                norm = Math.Sign(norm) * Math.Clamp((abs - dz) / Math.Max(0.01f, 1f - dz), 0f, 1f);
            }

            return invert ? -norm : norm;
        }

        public float NormalizeTrigger(JoyAxis axis, float raw)
        {
            float rest = axis == JoyAxis.TriggerLeft ? TriggerLeftRest : TriggerRightRest;
            float full = axis == JoyAxis.TriggerLeft ? TriggerLeftFull : TriggerRightFull;
            float span = Math.Max(MinValidSpan, full - rest);
            return Math.Clamp((raw - rest) / span, 0f, 1f);
        }
    }

    /// <summary>
    /// Device calibration store and interactive calibration UI flow. Available
    /// to both Classic and Layered presets. Saves only on confirmation; cancel,
    /// invalid samples, interrupted calibration or unplug leave prior settings
    /// intact. Reset removes the device's override.
    /// </summary>
    internal static class PadCalibration
    {
        public enum Phase
        {
            Closed,
            Associate,
            Neutral,
            Range,
            Tune,
            Done
        }

        private static Dictionary<string, PadDeviceCalibration> _saved;
        private static readonly Dictionary<int, string> _deviceIdentityOverride = new();
        private static readonly Dictionary<int, string> _deviceProfileOverride = new();

        private static Phase _phase = Phase.Closed;
        private static int _device = -1;
        private static string _targetKey = "";
        private static PadDeviceCalibration _draft;
        private static int _tuneRow;
        private static int _assocPick;
        private static readonly List<string> _assocChoices = new();
        private static readonly float[] _liveRaw = new float[6];
        private static bool _rangeTouched;
        private static double _doneFor;

        /// <summary>For probes: override storage path.</summary>
        public static string PathOverride { get; set; }

        public static string FilePath => PathOverride ??
            Path.Combine(Path.GetDirectoryName(Settings.GetSettingsFilepath()) ?? "", "padcalibration.json");

        public static bool IsOpen => _phase != Phase.Closed;
        public static Phase CurrentPhase => _phase;
        public static int ActiveDevice => _device;
        public static string LastResult { get; private set; } = "";
        public static PadDeviceCalibration Draft => _draft;
        public static bool NeedsAssociation => _phase == Phase.Associate;

        public static event Action Changed;

        /// <summary>For probes: supply a synthetic stable device identity (name|guid).</summary>
        public static void SetTestDeviceIdentity(int device, string identity)
        {
            if (string.IsNullOrEmpty(identity))
            {
                _deviceIdentityOverride.Remove(device);
            }
            else
            {
                _deviceIdentityOverride[device] = identity;
            }
        }

        public static void ClearTestDeviceIdentities()
        {
            _deviceIdentityOverride.Clear();
            _deviceProfileOverride.Clear();
        }

        public static string IdentityKey(int device)
        {
            if (device < 0)
            {
                return "";
            }

            if (_deviceIdentityOverride.TryGetValue(device, out string custom))
            {
                return custom;
            }

            string name = Godot.Input.GetJoyName(device) ?? "";
            string guid = Godot.Input.GetJoyGuid(device) ?? "";
            if (string.IsNullOrWhiteSpace(name) && string.IsNullOrWhiteSpace(guid))
            {
                return $"device:{device}";
            }

            return $"{name.Trim()}|{guid.Trim()}";
        }

        /// <summary>
        /// True when two or more connected/known devices share the exact same
        /// hardware identity (name + guid), so we should prompt for profile
        /// association instead of guessing.
        /// </summary>
        public static bool HasIndistinguishableDevices(int device)
        {
            string key = IdentityKey(device);
            if (string.IsNullOrEmpty(key))
            {
                return false;
            }

            int matches = 0;
            var seen = new HashSet<int>();

            foreach (int id in Godot.Input.GetConnectedJoypads())
            {
                if (seen.Add(id) && IdentityKey(id) == key)
                {
                    matches++;
                }
            }

            foreach (KeyValuePair<int, string> kv in _deviceIdentityOverride)
            {
                if (seen.Add(kv.Key) && kv.Value == key)
                {
                    matches++;
                }
            }

            return matches > 1;
        }

        public static string EffectiveProfileKey(int device)
        {
            if (_deviceProfileOverride.TryGetValue(device, out string assoc) && !string.IsNullOrEmpty(assoc))
            {
                return assoc;
            }

            return IdentityKey(device);
        }

        public static void AssociateDevice(int device, string profileKey)
        {
            if (device < 0 || string.IsNullOrWhiteSpace(profileKey))
            {
                return;
            }

            _deviceProfileOverride[device] = profileKey.Trim();
            Changed?.Invoke();
        }

        private static void EnsureLoaded()
        {
            if (_saved == null)
            {
                Load();
            }
        }

        public static PadDeviceCalibration GetForDevice(int device)
        {
            EnsureLoaded();
            string key = EffectiveProfileKey(device);
            if (string.IsNullOrEmpty(key))
            {
                return null;
            }

            return _saved.TryGetValue(key, out PadDeviceCalibration cal) ? cal : null;
        }

        public static bool HasCalibration(int device) => GetForDevice(device) != null;

        /// <summary>
        /// Normalize a stick axis for <paramref name="device"/>. Without a saved
        /// calibration override, returns <paramref name="raw"/> unchanged so
        /// GUO's existing thresholds are preserved.
        /// </summary>
        public static float NormalizeStick(int device, JoyAxis axis, float raw)
        {
            PadDeviceCalibration cal = GetForDevice(device);
            return cal == null ? raw : cal.NormalizeStick(axis, raw);
        }

        /// <summary>
        /// Normalize a trigger axis for <paramref name="device"/>. Without a saved
        /// calibration override, returns clamped raw [0..1]. Hysteresis remains
        /// separate from deadzone and range measurement.
        /// </summary>
        public static float NormalizeTrigger(int device, JoyAxis axis, float raw)
        {
            PadDeviceCalibration cal = GetForDevice(device);
            return cal == null ? Math.Clamp(raw, 0f, 1f) : cal.NormalizeTrigger(axis, raw);
        }

        /// <summary>
        /// Deadzone threshold for stick walk/input detection. When calibrated,
        /// NormalizeStick already applies deadzone so a small post-deadzone
        /// threshold (0.15f) is used; when uncalibrated, GUO's 0.5f is preserved.
        /// </summary>
        public static float WalkThreshold(int device) => HasCalibration(device) ? 0.15f : 0.5f;

        public static float PointerThreshold(int device) => HasCalibration(device) ? 0.05f : 0.2f;

        // --- Interactive calibration flow --------------------------------------------

        public static void Open(int device = -1)
        {
            EnsureLoaded();
            PadWheel.Close();
            PadRadar.Close();
            PadScreen.Close();
            PadTargetPicker.Close();

            if (device < 0)
            {
                device = InputMode.PadDevice >= 0 ? InputMode.PadDevice : FirstConnectedDevice();
            }

            _device = device;
            _targetKey = EffectiveProfileKey(_device);
            Array.Clear(_liveRaw);
            _rangeTouched = false;
            _tuneRow = 0;
            LastResult = "";

            if (_device >= 0 && HasIndistinguishableDevices(_device) && !_deviceProfileOverride.ContainsKey(_device))
            {
                _assocChoices.Clear();
                string baseKey = IdentityKey(_device);
                _assocChoices.Add($"{baseKey}#slot1");
                _assocChoices.Add($"{baseKey}#slot2");
                foreach (string k in _saved.Keys)
                {
                    if (!_assocChoices.Contains(k))
                    {
                        _assocChoices.Add(k);
                    }
                }

                _assocPick = 0;
                _phase = Phase.Associate;
                View.Show();
                GD.Print($"[GUO] pad calibration: indistinguishable device {_device}, prompting profile association");
                return;
            }

            BeginNeutral();
        }

        private static int FirstConnectedDevice()
        {
            var pads = Godot.Input.GetConnectedJoypads();
            return pads.Count > 0 ? pads[0] : 0;
        }

        private static void BeginNeutral()
        {
            PadDeviceCalibration existing = GetForDevice(_device);
            _draft = existing != null ? existing.Clone() : new PadDeviceCalibration
            {
                Key = _targetKey,
                Label = _device >= 0 ? (Godot.Input.GetJoyName(_device) ?? $"Device {_device}") : "Controller",
            };
            _draft.Key = _targetKey;
            _phase = Phase.Neutral;
            View.Show();
            GD.Print($"[GUO] pad calibration: neutral step for \"{_targetKey}\"");
        }

        /// <summary>Capture the current live axis values as neutral rest.</summary>
        public static void CaptureNeutral()
        {
            if (_draft == null)
            {
                return;
            }

            _draft.LeftXCenter = _liveRaw[0];
            _draft.LeftYCenter = _liveRaw[1];
            _draft.RightXCenter = _liveRaw[2];
            _draft.RightYCenter = _liveRaw[3];
            _draft.TriggerLeftRest = _liveRaw[4];
            _draft.TriggerRightRest = _liveRaw[5];

            // Initialize range bounds around neutral so travel grows outward.
            _draft.LeftXMin = _draft.LeftXMax = _draft.LeftXCenter;
            _draft.LeftYMin = _draft.LeftYMax = _draft.LeftYCenter;
            _draft.RightXMin = _draft.RightXMax = _draft.RightXCenter;
            _draft.RightYMin = _draft.RightYMax = _draft.RightYCenter;
            _draft.TriggerLeftFull = _draft.TriggerLeftRest;
            _draft.TriggerRightFull = _draft.TriggerRightRest;
            _rangeTouched = false;
            _phase = Phase.Range;
            View.Refresh();
            GD.Print("[GUO] pad calibration: neutral captured, measuring range");
        }

        public static void AdvanceToTune()
        {
            if (_draft == null)
            {
                return;
            }

            if (!_draft.IsValid(out string reason))
            {
                LastResult = "invalid:" + reason;
                GD.Print($"[GUO] pad calibration: invalid range ({reason}), keeping previous settings");
                Cancel("Invalid range", reason);
                return;
            }

            _phase = Phase.Tune;
            _tuneRow = 0;
            View.Refresh();
        }

        public static bool ConfirmSave()
        {
            if (_draft == null || string.IsNullOrEmpty(_targetKey))
            {
                Cancel("No device", "");
                return false;
            }

            if (!_draft.IsValid(out string reason))
            {
                LastResult = "invalid:" + reason;
                GD.Print($"[GUO] pad calibration: save rejected ({reason}), previous settings kept");
                Cancel("Invalid calibration", reason);
                return false;
            }

            EnsureLoaded();
            _draft.Key = _targetKey;
            _saved[_targetKey] = _draft.Clone();
            Save();
            Changed?.Invoke();
            LastResult = "saved";
            GD.Print($"[GUO] pad calibration: saved for \"{_targetKey}\" (deadzone {_draft.Deadzone:0.00})");
            Finish("Calibration saved", "");
            return true;
        }

        public static void ResetOverride(int device = -1)
        {
            EnsureLoaded();
            int dev = device >= 0 ? device : _device;
            string key = dev >= 0 ? EffectiveProfileKey(dev) : _targetKey;

            if (!string.IsNullOrEmpty(key) && _saved.Remove(key))
            {
                Save();
                Changed?.Invoke();
                GD.Print($"[GUO] pad calibration: reset override for \"{key}\"");
            }

            LastResult = "reset";

            if (IsOpen)
            {
                Finish("Calibration reset", "Using default thresholds");
            }
        }

        public static void Cancel(string title = "Calibration cancelled", string sub = "Previous settings kept")
        {
            if (_phase is Phase.Closed or Phase.Done)
            {
                return;
            }

            _draft = null;
            if (string.IsNullOrEmpty(LastResult))
            {
                LastResult = "cancelled";
            }

            GD.Print($"[GUO] pad calibration: {LastResult}");
            Finish(title, sub);
        }

        /// <summary>Unplug or focus loss during calibration leaves previous settings intact.</summary>
        public static void OnInterrupted(int disconnectedDevice = -1)
        {
            if (!IsOpen)
            {
                return;
            }

            if (disconnectedDevice >= 0 && disconnectedDevice != _device)
            {
                return;
            }

            LastResult = disconnectedDevice >= 0 ? "disconnected" : "interrupted";
            _draft = null;
            _phase = Phase.Closed;
            View.Hide();
            GD.Print($"[GUO] pad calibration: {LastResult}, previous settings kept");
        }

        private static void Finish(string title, string sub)
        {
            _phase = Phase.Done;
            _doneFor = 0.8;
            View.Done(title, sub);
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

        /// <summary>Consumes every pad event while open so calibration never triggers gameplay actions.</summary>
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

            switch (e)
            {
                case InputEventJoypadMotion m:
                    RecordRaw(m.Axis, m.AxisValue);
                    if (_phase == Phase.Range && _draft != null)
                    {
                        UpdateRange(m.Axis, m.AxisValue);
                    }

                    View.Refresh();
                    return true;

                case InputEventJoypadButton b when b.Pressed:
                    JoyButton printed = GamepadInput.PrintedOrRaw(b.ButtonIndex, b.Device);
                    HandleButton(printed);
                    return true;

                case InputEventJoypadButton:
                    return true;
            }

            return false;
        }

        private static void RecordRaw(JoyAxis axis, float val)
        {
            switch (axis)
            {
                case JoyAxis.LeftX: _liveRaw[0] = val; break;
                case JoyAxis.LeftY: _liveRaw[1] = val; break;
                case JoyAxis.RightX: _liveRaw[2] = val; break;
                case JoyAxis.RightY: _liveRaw[3] = val; break;
                case JoyAxis.TriggerLeft: _liveRaw[4] = val; break;
                case JoyAxis.TriggerRight: _liveRaw[5] = val; break;
            }
        }

        private static void UpdateRange(JoyAxis axis, float val)
        {
            _rangeTouched = true;
            switch (axis)
            {
                case JoyAxis.LeftX:
                    _draft.LeftXMin = Math.Min(_draft.LeftXMin, val);
                    _draft.LeftXMax = Math.Max(_draft.LeftXMax, val);
                    break;
                case JoyAxis.LeftY:
                    _draft.LeftYMin = Math.Min(_draft.LeftYMin, val);
                    _draft.LeftYMax = Math.Max(_draft.LeftYMax, val);
                    break;
                case JoyAxis.RightX:
                    _draft.RightXMin = Math.Min(_draft.RightXMin, val);
                    _draft.RightXMax = Math.Max(_draft.RightXMax, val);
                    break;
                case JoyAxis.RightY:
                    _draft.RightYMin = Math.Min(_draft.RightYMin, val);
                    _draft.RightYMax = Math.Max(_draft.RightYMax, val);
                    break;
                case JoyAxis.TriggerLeft:
                    _draft.TriggerLeftFull = Math.Max(_draft.TriggerLeftFull, val);
                    break;
                case JoyAxis.TriggerRight:
                    _draft.TriggerRightFull = Math.Max(_draft.TriggerRightFull, val);
                    break;
            }
        }

        private const int TuneRows = 7; // Deadzone, InvLX, InvLY, InvRX, InvRY, Reset, Save

        private static void HandleButton(JoyButton btn)
        {
            switch (_phase)
            {
                case Phase.Associate:
                    if (btn == JoyButton.DpadUp) _assocPick = (_assocPick - 1 + _assocChoices.Count) % _assocChoices.Count;
                    else if (btn == JoyButton.DpadDown) _assocPick = (_assocPick + 1) % _assocChoices.Count;
                    else if (btn == JoyButton.A && _assocChoices.Count > 0)
                    {
                        _targetKey = _assocChoices[_assocPick];
                        AssociateDevice(_device, _targetKey);
                        BeginNeutral();
                        return;
                    }
                    else if (btn == JoyButton.B)
                    {
                        Cancel();
                        return;
                    }

                    View.Refresh();
                    break;

                case Phase.Neutral:
                    if (btn == JoyButton.A) CaptureNeutral();
                    else if (btn == JoyButton.B) Cancel();
                    break;

                case Phase.Range:
                    if (btn == JoyButton.A) AdvanceToTune();
                    else if (btn == JoyButton.B) Cancel();
                    break;

                case Phase.Tune:
                    if (btn == JoyButton.DpadUp) _tuneRow = (_tuneRow - 1 + TuneRows) % TuneRows;
                    else if (btn == JoyButton.DpadDown) _tuneRow = (_tuneRow + 1) % TuneRows;
                    else if (btn == JoyButton.DpadLeft && _tuneRow == 0 && _draft != null)
                    {
                        _draft.Deadzone = Math.Clamp(_draft.Deadzone - 0.02f, PadDeviceCalibration.MinDeadzone, PadDeviceCalibration.MaxDeadzone);
                    }
                    else if (btn == JoyButton.DpadRight && _tuneRow == 0 && _draft != null)
                    {
                        _draft.Deadzone = Math.Clamp(_draft.Deadzone + 0.02f, PadDeviceCalibration.MinDeadzone, PadDeviceCalibration.MaxDeadzone);
                    }
                    else if (btn == JoyButton.A && _draft != null)
                    {
                        switch (_tuneRow)
                        {
                            case 0:
                                _draft.Deadzone = _draft.Deadzone >= 0.45f ? 0.10f : Math.Clamp(_draft.Deadzone + 0.05f, PadDeviceCalibration.MinDeadzone, PadDeviceCalibration.MaxDeadzone);
                                break;
                            case 1: _draft.InvertLeftX = !_draft.InvertLeftX; break;
                            case 2: _draft.InvertLeftY = !_draft.InvertLeftY; break;
                            case 3: _draft.InvertRightX = !_draft.InvertRightX; break;
                            case 4: _draft.InvertRightY = !_draft.InvertRightY; break;
                            case 5: ResetOverride(_device); return;
                            case 6: ConfirmSave(); return;
                        }
                    }
                    else if (btn == JoyButton.B)
                    {
                        Cancel();
                        return;
                    }

                    View.Refresh();
                    break;
            }
        }

        // --- Persistence -------------------------------------------------------------

        public static void Load()
        {
            _saved = new Dictionary<string, PadDeviceCalibration>(StringComparer.Ordinal);
            string path = FilePath;

            try
            {
                if (!File.Exists(path))
                {
                    return;
                }

                using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
                JsonElement root = doc.RootElement;
                if (!root.TryGetProperty("devices", out JsonElement devs) || devs.ValueKind != JsonValueKind.Object)
                {
                    return;
                }

                foreach (JsonProperty p in devs.EnumerateObject())
                {
                    if (p.Value.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    JsonElement o = p.Value;
                    var cal = new PadDeviceCalibration
                    {
                        Key = p.Name,
                        Label = Str(o, "label", p.Name),
                        LeftXCenter = Num(o, "lxCenter", 0f),
                        LeftYCenter = Num(o, "lyCenter", 0f),
                        RightXCenter = Num(o, "rxCenter", 0f),
                        RightYCenter = Num(o, "ryCenter", 0f),
                        LeftXMin = Num(o, "lxMin", -1f),
                        LeftXMax = Num(o, "lxMax", 1f),
                        LeftYMin = Num(o, "lyMin", -1f),
                        LeftYMax = Num(o, "lyMax", 1f),
                        RightXMin = Num(o, "rxMin", -1f),
                        RightXMax = Num(o, "rxMax", 1f),
                        RightYMin = Num(o, "ryMin", -1f),
                        RightYMax = Num(o, "ryMax", 1f),
                        TriggerLeftRest = Num(o, "ltRest", 0f),
                        TriggerLeftFull = Num(o, "ltFull", 1f),
                        TriggerRightRest = Num(o, "rtRest", 0f),
                        TriggerRightFull = Num(o, "rtFull", 1f),
                        Deadzone = Num(o, "deadzone", PadDeviceCalibration.DefaultDeadzone),
                        InvertLeftX = Bool(o, "invertLeftX", false),
                        InvertLeftY = Bool(o, "invertLeftY", false),
                        InvertRightX = Bool(o, "invertRightX", false),
                        InvertRightY = Bool(o, "invertRightY", false),
                    };

                    if (cal.IsValid(out _))
                    {
                        _saved[p.Name] = cal;
                    }
                }
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[GUO] pad calibration: {path} unreadable, using defaults: {ex.Message}");
            }
        }

        public static void Save()
        {
            EnsureLoaded();
            string path = FilePath;

            try
            {
                using var stream = new MemoryStream();
                using (var json = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
                {
                    json.WriteStartObject();
                    json.WriteNumber("version", 1);
                    json.WriteStartObject("devices");

                    foreach (KeyValuePair<string, PadDeviceCalibration> kv in _saved)
                    {
                        PadDeviceCalibration c = kv.Value;
                        json.WriteStartObject(kv.Key);
                        json.WriteString("label", c.Label ?? kv.Key);
                        json.WriteNumber("lxCenter", c.LeftXCenter);
                        json.WriteNumber("lyCenter", c.LeftYCenter);
                        json.WriteNumber("rxCenter", c.RightXCenter);
                        json.WriteNumber("ryCenter", c.RightYCenter);
                        json.WriteNumber("lxMin", c.LeftXMin);
                        json.WriteNumber("lxMax", c.LeftXMax);
                        json.WriteNumber("lyMin", c.LeftYMin);
                        json.WriteNumber("lyMax", c.LeftYMax);
                        json.WriteNumber("rxMin", c.RightXMin);
                        json.WriteNumber("rxMax", c.RightXMax);
                        json.WriteNumber("ryMin", c.RightYMin);
                        json.WriteNumber("ryMax", c.RightYMax);
                        json.WriteNumber("ltRest", c.TriggerLeftRest);
                        json.WriteNumber("ltFull", c.TriggerLeftFull);
                        json.WriteNumber("rtRest", c.TriggerRightRest);
                        json.WriteNumber("rtFull", c.TriggerRightFull);
                        json.WriteNumber("deadzone", c.Deadzone);
                        json.WriteBoolean("invertLeftX", c.InvertLeftX);
                        json.WriteBoolean("invertLeftY", c.InvertLeftY);
                        json.WriteBoolean("invertRightX", c.InvertRightX);
                        json.WriteBoolean("invertRightY", c.InvertRightY);
                        json.WriteEndObject();
                    }

                    json.WriteEndObject();
                    json.WriteEndObject();
                }

                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                File.WriteAllBytes(path, stream.ToArray());
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[GUO] pad calibration: could not write {path}: {ex.Message}");
            }
        }

        private static float Num(JsonElement o, string name, float fallback) =>
            o.TryGetProperty(name, out JsonElement v) && v.TryGetSingle(out float f) && !float.IsNaN(f) && !float.IsInfinity(f) ? f : fallback;

        private static bool Bool(JsonElement o, string name, bool fallback) =>
            o.TryGetProperty(name, out JsonElement v) && (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.False) ? v.GetBoolean() : fallback;

        private static string Str(JsonElement o, string name, string fallback) =>
            o.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? fallback : fallback;

        // --- Overlay view ------------------------------------------------------------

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
                    _root = new Control { MouseFilter = Control.MouseFilterEnum.Ignore, Name = "PadCalibration" };
                    layer.Ui.AddChild(_root);
                    _dim = new ColorRect { Color = Overlay.Band, MouseFilter = Control.MouseFilterEnum.Ignore };
                    _root.AddChild(_dim);
                    _card = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Ignore, CustomMinimumSize = new Vector2(360, 0) };
                    _card.AddThemeStyleboxOverride("panel", Overlay.Frame(Overlay.Parchment, 12));
                    _root.AddChild(_card);
                    _col = Overlay.Column(4);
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
                Label title = Overlay.Text("Calibrate controller", UoTheme.Heading, 2);
                title.HorizontalAlignment = HorizontalAlignment.Center;
                _col.AddChild(title);

                switch (_phase)
                {
                    case Phase.Associate:
                        var assocDesc = Overlay.Text("Multiple matching controllers found. Pick a profile slot:", UoTheme.Ink, 1, true);
                        assocDesc.CustomMinimumSize = new Vector2(336, 0);
                        _col.AddChild(assocDesc);
                        for (int i = 0; i < _assocChoices.Count; i++)
                        {
                            bool lit = i == _assocPick;
                            _col.AddChild(Overlay.Text((lit ? "> " : "  ") + _assocChoices[i], lit ? UoTheme.Danger : UoTheme.Ink));
                        }

                        _col.AddChild(Overlay.Text("D-pad: choose   A: select   B: cancel", UoTheme.Muted));
                        break;

                    case Phase.Neutral:
                        var neutDesc = Overlay.Text("Step 1/3: Release both sticks and triggers to rest.", UoTheme.Ink, 1, true);
                        neutDesc.CustomMinimumSize = new Vector2(336, 0);
                        _col.AddChild(neutDesc);
                        _col.AddChild(Overlay.Text($"Raw LS ({_liveRaw[0]:+0.00;-0.00;0.00}, {_liveRaw[1]:+0.00;-0.00;0.00})  RS ({_liveRaw[2]:+0.00;-0.00;0.00}, {_liveRaw[3]:+0.00;-0.00;0.00})", UoTheme.Muted));
                        _col.AddChild(Overlay.Text($"Raw LT {_liveRaw[4]:0.00}   RT {_liveRaw[5]:0.00}", UoTheme.Muted));
                        _col.AddChild(Overlay.Text("A: capture neutral   B: cancel", UoTheme.Heading));
                        break;

                    case Phase.Range:
                        var rangeDesc = Overlay.Text("Step 2/3: Rotate both sticks to full edge and press LT & RT fully.", UoTheme.Ink, 1, true);
                        rangeDesc.CustomMinimumSize = new Vector2(336, 0);
                        _col.AddChild(rangeDesc);
                        if (_draft != null)
                        {
                            _col.AddChild(Overlay.Text($"LS X [{_draft.LeftXMin:+0.00;-0.00}..{_draft.LeftXMax:+0.00;-0.00}]  Y [{_draft.LeftYMin:+0.00;-0.00}..{_draft.LeftYMax:+0.00;-0.00}]", UoTheme.Ink));
                            _col.AddChild(Overlay.Text($"RS X [{_draft.RightXMin:+0.00;-0.00}..{_draft.RightXMax:+0.00;-0.00}]  Y [{_draft.RightYMin:+0.00;-0.00}..{_draft.RightYMax:+0.00;-0.00}]", UoTheme.Ink));
                            _col.AddChild(Overlay.Text($"LT [{_draft.TriggerLeftRest:0.00}..{_draft.TriggerLeftFull:0.00}]   RT [{_draft.TriggerRightRest:0.00}..{_draft.TriggerRightFull:0.00}]", UoTheme.Ink));
                            float nlx = _draft.NormalizeStick(JoyAxis.LeftX, _liveRaw[0]);
                            float nly = _draft.NormalizeStick(JoyAxis.LeftY, _liveRaw[1]);
                            float nlt = _draft.NormalizeTrigger(JoyAxis.TriggerLeft, _liveRaw[4]);
                            float nrt = _draft.NormalizeTrigger(JoyAxis.TriggerRight, _liveRaw[5]);
                            _col.AddChild(Overlay.Text($"Live norm LS ({nlx:+0.00;-0.00;0.00}, {nly:+0.00;-0.00;0.00})  LT {nlt:0.00}  RT {nrt:0.00}", UoTheme.Muted));
                        }

                        _col.AddChild(Overlay.Text(_rangeTouched ? "A: continue to tuning   B: cancel" : "Move sticks and triggers...   B: cancel", UoTheme.Heading));
                        break;

                    case Phase.Tune:
                        _col.AddChild(Overlay.Text("Step 3/3: Dead zone, axis inversion and save.", UoTheme.Ink));
                        if (_draft != null)
                        {
                            string[] rows =
                            {
                                $"Dead zone: {_draft.Deadzone:0.00}  (Left/Right)",
                                $"Invert Left X: {(_draft.InvertLeftX ? "Yes" : "No")}",
                                $"Invert Left Y: {(_draft.InvertLeftY ? "Yes" : "No")}",
                                $"Invert Right X: {(_draft.InvertRightX ? "Yes" : "No")}",
                                $"Invert Right Y: {(_draft.InvertRightY ? "Yes" : "No")}",
                                "Reset override (use defaults)",
                                "Save calibration",
                            };

                            for (int i = 0; i < rows.Length; i++)
                            {
                                bool lit = i == _tuneRow;
                                _col.AddChild(Overlay.Text((lit ? "> " : "  ") + rows[i], lit ? UoTheme.Danger : UoTheme.Ink));
                            }
                        }

                        _col.AddChild(Overlay.Text("D-pad: move   A: toggle/confirm   B: cancel", UoTheme.Muted));
                        break;
                }

                Layout();
            }

            public static void Done(string big, string small)
            {
                if (_root == null || !GodotObject.IsInstanceValid(_root) || !_root.Visible)
                {
                    return;
                }

                Clear();
                Label h = Overlay.Text(big, UoTheme.Heading, 2);
                h.HorizontalAlignment = HorizontalAlignment.Center;
                _col.AddChild(h);
                if (!string.IsNullOrEmpty(small))
                {
                    Label s = Overlay.Text(small, UoTheme.Ink);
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
                _card.Size = Vector2.Zero;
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
