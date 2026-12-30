// SPDX-License-Identifier: BSD-2-Clause
// GUO-owned (owner requests 2026-11-21 and 2026-12-30, ADR-0037): the Water panel.
// Named starting looks, the player's saved Custom look and safe-ranged water settings,
// shown live while you look at the sea. Apply keeps what you see as Custom; Undo goes
// back to how the panel found it (or to the last Apply); Reset is the style's defaults.
// The pad steps a slider or the style list with left and right. Open it with the
// "-water" chat command or the "Water..." button on Options -> GUO.
using System;
using System.Collections.Generic;
using GUO.Compat;
using GUO.Configuration;
using GUO.Game.Managers;
using GUO.Game.Scenes;
using GUO.Game.UI.Controls;
using GUO.Input.Gamepad;
using GUO.Renderer;
using GUO.Renderer.Water;

namespace GUO.Game.UI.Gumps;

internal sealed class WaterQuickGump : Gump, IPadStepper
{
    // 472 wide: four 108-pixel plates with room between them. The height follows the rows
    // and stays under 800, so the whole panel fits a 1280 x 800 screen.
    private const int W = 472, PadStepSize = 5;
    private const int ResetId = 1, CloseId = 2, UndoId = 3, ApplyId = 4, LookId = 10, CustomId = 20, ClassicId = 21;

    private readonly Profile _profile;
    private readonly Combobox _style;
    private readonly string[] _ids;
    private readonly List<(HSliderBar Slider, Label Caption, string Text, Func<int> Read)> _sliders = new();
    private readonly Checkbox _ripples, _lowMotion, _boats, _shallow;
    private readonly HSliderBar _speed, _wave, _glint, _wind, _ripplesDensity, _wake, _foam;
    private readonly (Label Caption, HSliderBar Slider) _shallowStrength, _depth, _shore, _caustics, _stormPreview;
    private readonly Label _showing, _surfaceReason, _depthReason, _note;
    private bool _syncing;
    private Snapshot _undo;

    internal static void Toggle(World world)
    {
        var open = UIManager.GetGump<WaterQuickGump>();
        if (open != null) { open.Dispose(); return; }
        Open(world);
    }

    internal static void Open(World world)
    {
        if (UIManager.GetGump<WaterQuickGump>() == null)
            UIManager.Add(new WaterQuickGump(world));
    }

    private WaterQuickGump(World world) : base(world, 0, 0)
    {
        _profile = ProfileManager.CurrentProfile ?? new Profile();
        _undo = Snapshot.Of(_profile);

        CanMove = true;
        CanCloseWithRightClick = CanCloseWithEsc = true;
        AcceptMouseInput = true;
        WantUpdateSize = false;
        Width = W;

        var background = new ResizePic(0x2436) { Width = W };
        Add(background);
        Add(new Label("Water", true, 0x0035, font: 1) { X = 14, Y = 10 });
        _showing = new Label("", true, 0xFFFF, font: 1) { X = 80, Y = 10 };
        Add(_showing);

        int y = 36;
        Add(new Label("Style", true, 0xFFFF, font: 1) { X = 14, Y = y + 2 });
        var lists = WaterRender.PlayerChoiceLists(_profile);
        _ids = lists.Ids;
        _style = new Combobox(70, y, W - 86, lists.Names, WaterRender.PlayerChoiceIndex(_profile), font: 1);
        _style.OnOptionSelected += (_, i) =>
        {
            if (!_syncing) ChooseStyle(i >= 0 && i < _ids.Length ? _ids[i] : "classic");
        };
        Add(_style);
        y += 30;

        Heading("Looks", ref y);
        for (int i = 0; i < WaterLooks.Named.Length; i++) Add(Plate(LookId + i, Column(i), y, WaterLooks.Named[i].Name));
        y += 26;
        Add(Plate(CustomId, Column(0), y, "Custom"));
        Add(Plate(ClassicId, Column(1), y, "Classic"));
        y += 28;
        // A map or a shard can hold the style; say so where the style is chosen.
        string held = WaterRender.StageWater != null ? "This map sets the style; looks change the tuning." : WaterRender.ShardDescription;
        if (held.Length > 0) Line(held, ref y);

        Heading("Surface", ref y);
        _speed = Slider("Wave speed", ref y, 160, () => _profile.WaterTuneSpeed, v => _profile.WaterTuneSpeed = v).Slider;
        _wave = Slider("Wave height", ref y, 150, () => _profile.WaterTuneWave, v => _profile.WaterTuneWave = v).Slider;
        _glint = Slider("Sun glints", ref y, 150, () => _profile.WaterTuneGlint, v => _profile.WaterTuneGlint = v).Slider;
        _wind = Slider("Wind", ref y, 100, () => (int)MathF.Round(_profile.WindStrength * 100), v => _profile.WindStrength = v / 100f).Slider;
        _lowMotion = Box("Low motion: slower, no flicker", ref y, _profile.WaterLowMotion, on => _profile.WaterLowMotion = on);
        _ripples = Box("Ripples and wakes", ref y, UoPlusOptions.Requested(_profile, UoPlusFeature.WaterRipples),
            on => SetFeature(UoPlusFeature.WaterRipples, on));
        _ripplesDensity = Slider("Ripple density", ref y, 100, () => UoPlusOptions.Density(_profile, UoPlusFeature.WaterRipples),
            v => UoPlusOptions.Set(_profile, UoPlusFeature.WaterRipples, _ripples.IsChecked, v)).Slider;
        _wake = Slider("Boat wake", ref y, 150, () => _profile.WaterTuneWake, v => _profile.WaterTuneWake = v).Slider;
        int boatsY = y;
        _boats = Box("Boats ride the swell, harbour floor", ref boatsY, _profile.WaterBoatsRide, on => _profile.WaterBoatsRide = on);
        bool labs = UoPlusOptions.LabsAvailable; // riding boats and the harbour floor are Labs code
        _boats.IsVisible = labs;
        if (labs) y = boatsY;
        _surfaceReason = Line("", ref y);

        Heading("Shore", ref y);
        _foam = Slider("Surf and foam", ref y, 150, () => _profile.WaterTuneFoam, v => _profile.WaterTuneFoam = v).Slider;
        _shore = Slider("Shore waves", ref y, 150, () => _profile.WaterTuneShore, v => _profile.WaterTuneShore = v);

        Heading("Depth and sea floor", ref y);
        Line(WaterRender.StageWater switch
        {
            "shader" => "This map has a sea floor (set by the map)",
            "art" => "This map draws its own water art",
            _ => "Stock map: depth follows the distance from land",
        }, ref y);
        // Depth colour and caustics belong to Lighting; shallow shores to the other styles. They share the rows.
        int shallowY = y;
        _depth = Slider("Depth colour", ref y, 160, () => _profile.WaterTuneDepth, v => _profile.WaterTuneDepth = v);
        _caustics = Slider("Caustics", ref y, 150, () => _profile.WaterTuneCaustics, v => _profile.WaterTuneCaustics = v);
        _shallow = Box("Shallow shores", ref shallowY, UoPlusOptions.Requested(_profile, UoPlusFeature.ShallowShores),
            on => SetFeature(UoPlusFeature.ShallowShores, on));
        _shallowStrength = Slider("Shore strength", ref shallowY, 100, () => UoPlusOptions.Density(_profile, UoPlusFeature.ShallowShores),
            v => UoPlusOptions.Set(_profile, UoPlusFeature.ShallowShores, _shallow.IsChecked, v));
        _stormPreview = Slider("Storm (preview)", ref y, 100, () => (int)MathF.Round((WaterRender.StormPreview ?? 0f) * 100),
            v => WaterRender.StormPreview = v > 0 ? v / 100f : null);
        _depthReason = Line("", ref y);
        _note = Line("", ref y);
        y += 4;

        Add(Plate(ResetId, Column(0), y, "Reset"));
        Add(Plate(UndoId, Column(1), y, "Undo"));
        Add(Plate(ApplyId, Column(2), y, "Apply"));
        Add(Plate(CloseId, Column(3), y, "Close"));
        y += 36;

        Height = background.Height = y;
        X = Math.Max(0, Client.Game.ClientBounds.Width - W - 20);
        Y = Math.Max(0, Math.Min(40, Client.Game.ClientBounds.Height - Height));

        Refresh();
    }

    private static int Column(int i) => 14 + i * 112;

    private void Heading(string text, ref int y)
    {
        Add(new Label(text, true, 0x0035, font: 1) { X = 14, Y = y });
        y += 20;
    }

    private Label Line(string text, ref int y)
    {
        var label = new Label(text, true, 0xFFFF, W - 28, font: 1) { X = 14, Y = y };
        Add(label);
        y += 20;
        return label;
    }

    private Checkbox Box(string text, ref int y, bool on, Action<bool> write)
    {
        var box = new Checkbox(0xD2, 0xD3, text, 1, 0xFFFF) { X = 14, Y = y, IsChecked = on };
        box.ValueChanged += (_, _) =>
        {
            if (_syncing) return;
            write(box.IsChecked);
            _note.Text = "";
            Refresh();
        };
        Add(box);
        y += 22;
        return box;
    }

    private (Label Caption, HSliderBar Slider) Slider(string text, ref int y, int max, Func<int> read, Action<int> write)
    {
        var caption = new Label($"{text} {read()}%", true, 0xFFFF, font: 1) { X = 26, Y = y };
        var slider = new HSliderBar(214, y + 2, 180, 0, max, Math.Clamp(read(), 0, max), HSliderBarStyle.MetalWidgetRecessedBar);
        slider.ValueChanged += (_, _) =>
        {
            if (_syncing) return;
            write(slider.Value);
            caption.Text = $"{text} {read()}%";
            _note.Text = "";
            Refresh();
        };
        _sliders.Add((slider, caption, text, read));
        Add(caption);
        Add(slider);
        y += 23;
        return (caption, slider);
    }

    private void SetFeature(UoPlusFeature id, bool on) =>
        UoPlusOptions.Set(_profile, id, on, UoPlusOptions.Density(_profile, id));

    private void ChooseStyle(string id)
    {
        WaterRender.SetPlayerChoice(_profile, id); // a staged map keeps its own; a shard's lock limits it
        WaterRender.Changed(World);
        Sync();
    }

    // Every control reads the profile again; nothing is written back, so a stored value
    // above a slider's end (an older profile) stays as it is.
    private void Sync()
    {
        _syncing = true;
        try
        {
            int index = WaterRender.PlayerChoiceIndex(_profile);
            if (_style.SelectedIndex != index) _style.SelectedIndex = index;
            foreach (var (slider, caption, text, read) in _sliders)
            {
                slider.Value = Math.Clamp(read(), slider.MinValue, slider.MaxValue);
                caption.Text = $"{text} {read()}%";
            }
            _lowMotion.IsChecked = _profile.WaterLowMotion;
            _ripples.IsChecked = UoPlusOptions.Requested(_profile, UoPlusFeature.WaterRipples);
            _boats.IsChecked = _profile.WaterBoatsRide;
            _shallow.IsChecked = UoPlusOptions.Requested(_profile, UoPlusFeature.ShallowShores);
        }
        finally
        {
            _syncing = false;
        }
        Refresh();
    }

    private WaterLook Now() => WaterLook.From(_profile) with { Style = WaterRender.SelectedId(_profile) };

    private string Showing()
    {
        if (!WaterRender.IsStyled(_profile)) return "Showing: Classic";
        WaterLook now = Now();
        if (WaterRender.EnvironmentEnabled(_profile))
            foreach (var (name, look) in WaterLooks.Named)
                if (look.SameNumbers(now)) return "Showing: " + name;
        return _profile.WaterCustomLook == now ? "Showing: Custom" : "Showing: your own settings";
    }

    // A named look must not lose the player's own tuning: with no Custom saved yet, keep it there.
    private void KeepOwnSettings()
    {
        if (_profile.WaterCustomLook != null) return;
        WaterLook now = Now();
        foreach (var (_, look) in WaterLooks.Named)
            if (look.SameNumbers(now)) return;
        _profile.WaterCustomLook = now;
    }

    private void ShowLook(string name, WaterLook look)
    {
        KeepOwnSettings();
        if (WaterRender.StageWater == null) ChooseStyle(look.Style);
        look.ApplyNumbers(_profile, whole: false);
        Sync();
        _note.Text = $"{name}. Apply keeps it as Custom; Undo goes back.";
    }

    private void ShowCustom()
    {
        if (_profile.WaterCustomLook is not { } custom)
        {
            _note.Text = "No Custom look yet: Apply saves one.";
            return;
        }
        if (WaterRender.StageWater == null) ChooseStyle(custom.Style);
        custom.ApplyNumbers(_profile, whole: true);
        Sync();
        _note.Text = "Your Custom look.";
    }

    private void ShowClassic()
    {
        if (WaterRender.StageWater != null)
        {
            _note.Text = "This map sets the water style.";
            return;
        }
        ChooseStyle("classic");
        _note.Text = "Classic tiles, as shipped.";
    }

    private void ApplyTuning()
    {
        _profile.WaterCustomLook = Now();
        _undo = Snapshot.Of(_profile);
        Save();
        Refresh();
        _note.Text = "Saved as your Custom look.";
    }

    private void RevertTuning()
    {
        _undo.Restore(_profile);
        WaterRender.StormPreview = null;
        WaterRender.Changed(World);
        Sync();
        _note.Text = "Undone.";
    }

    private void ResetTuning()
    {
        bool lighting = WaterRender.EnvironmentEnabled(_profile);
        Profile defaults = lighting ? Profile.CreatePlayerDefaults() : new Profile();
        _profile.WaterTuneSpeed = defaults.WaterTuneSpeed;
        _profile.WaterTuneWave = defaults.WaterTuneWave;
        _profile.WaterTuneFoam = defaults.WaterTuneFoam;
        _profile.WaterTuneGlint = defaults.WaterTuneGlint;
        _profile.WaterTuneDepth = defaults.WaterTuneDepth;
        _profile.WaterTuneShore = defaults.WaterTuneShore;
        _profile.WaterTuneCaustics = defaults.WaterTuneCaustics;
        _profile.WaterTuneWake = defaults.WaterTuneWake;
        _profile.WindStrength = lighting ? defaults.WindStrength : 1f;
        // Switches stay as they are; low motion is the player's comfort choice, not a look.
        foreach (var id in new[] { UoPlusFeature.WaterRipples, UoPlusFeature.ShallowShores })
            UoPlusOptions.Set(_profile, id, UoPlusOptions.Requested(_profile, id), lighting ? UoPlusOptions.Density(defaults, id) : 100);
        WaterRender.StormPreview = null;
        Sync();
        _note.Text = lighting ? "Lighting player defaults restored." : "Style tuning reset to 100%.";
    }

    private void Refresh()
    {
        bool styled = WaterRender.IsStyled(_profile);
        bool lighting = WaterRender.EnvironmentEnabled(_profile);
        bool ripples = _ripples.IsChecked;
        _speed.IsEnabled = _wave.IsEnabled = _glint.IsEnabled = _foam.IsEnabled = styled;
        _lowMotion.IsEnabled = _ripples.IsEnabled = styled;
        _wind.IsEnabled = lighting;
        _ripplesDensity.IsEnabled = _wake.IsEnabled = styled && ripples;
        _boats.IsEnabled = lighting && ripples && !_profile.WaterLowMotion;

        _shallow.IsVisible = _shallowStrength.Caption.IsVisible = _shallowStrength.Slider.IsVisible = styled && !lighting;
        _shallowStrength.Slider.IsEnabled = _shallow.IsChecked;
        _depth.Caption.IsVisible = _depth.Slider.IsVisible = lighting;
        _caustics.Caption.IsVisible = _caustics.Slider.IsVisible = lighting;
        _shore.Caption.IsVisible = _shore.Slider.IsVisible = lighting;
        _stormPreview.Caption.IsVisible = _stormPreview.Slider.IsVisible = lighting;
        if (!lighting) WaterRender.StormPreview = null;

        _surfaceReason.Text = !styled ? "Classic tiles: pick a look or a style to tune."
            : !ripples ? "Density and wake need Ripples and wakes."
            : !lighting ? "Wind needs the Lighting style."
            : _boats.IsVisible && _profile.WaterLowMotion ? "Low motion keeps boats level." : "";
        _depthReason.Text = styled && !lighting ? "Shore waves, depth and storm need Lighting." : "";
        _showing.Text = Showing();
    }

    internal static Button Plate(int id, int x, int y, string caption) =>
        new(id, 0x098D, 0x098D, caption: caption, font: 1, normalHue: 0, hoverHue: 0x0036)
        {
            X = x, Y = y, FontCenter = true, ContainsByBounds = true, ButtonAction = ButtonAction.Activate,
        };

    public override void OnButtonClick(int buttonID)
    {
        switch (buttonID)
        {
            case ResetId: ResetTuning(); break;
            case CloseId: Dispose(); break;
            case UndoId: RevertTuning(); break;
            case ApplyId: ApplyTuning(); break;
            case CustomId: ShowCustom(); break;
            case ClassicId: ShowClassic(); break;
            default:
                int i = buttonID - LookId;
                if (i >= 0 && i < WaterLooks.Named.Length) ShowLook(WaterLooks.Named[i].Name, WaterLooks.Named[i].Look);
                break;
        }
    }

    bool IPadStepper.PadStep(Control focused, int dir)
    {
        if (focused is HSliderBar slider)
        {
            slider.Value += dir * PadStepSize;
            return true;
        }
        if (focused != _style) return false;
        // The drop-down list cannot be walked with the pad, so left and right choose.
        if (_ids.Length > 1) _style.SelectedIndex = (_style.SelectedIndex + dir + _ids.Length) % _ids.Length;
        return true;
    }

    // A click at a slider's centre would jump it to the middle, and the list would open unusable.
    bool IPadStepper.PadActivate(Control focused) => focused is HSliderBar || focused == _style;

    public override bool AddToRenderLists(RenderLists renderLists, int x, int y, ref float layerDepth)
    {
        bool drawn = base.AddToRenderLists(renderLists, x, y, ref layerDepth);
        if (PadGumpNav.FocusedIn(this) is { } focus)
        {
            // A slider's frame takes in its caption, so the row reads as one.
            int left = focus is HSliderBar ? 22 : focus.X - 3;
            int fx = x + left, fy = y + focus.Y - 4;
            int fw = focus.X + focus.Width + 3 - left, fh = focus.Height + 8;
            float depth = layerDepth + CHILD_LAYER_INCREMENT;
            var solid = SolidColorTextureCache.GetTexture(Color.Yellow);
            var hue = ShaderHueTranslator.GetHueVector(0);
            renderLists.AddGumpNoAtlas(batcher =>
            {
                batcher.DrawRectangle(solid, fx, fy, fw, fh, hue, depth);
                return true;
            });
        }
        return drawn;
    }

    private void Save()
    {
        try { if (!IsDisposed && World?.InGame == true) ProfileManager.CurrentProfile?.Save(World, ProfileManager.ProfilePath); }
        catch (Exception e) { Utility.Logging.Log.Warn("[water panel] save failed: " + e.Message); }
    }

    public override void Dispose()
    {
        WaterRender.StormPreview = null;
        // Keep what was set across sessions, as Options' Okay does.
        Save();
        base.Dispose();
    }

    /// <summary>Every stored value the panel writes, so Undo puts back exactly what was there.</summary>
    private sealed record Snapshot(string Style, string ShardStyle, int Speed, int Wave, int Foam, int Glint, int Depth,
        int Shore, int Caustics, int Wake, float Wind, bool LowMotion, bool Boats, UoPlusFeature Switches,
        int? Ripples, int? Shallow, bool NoDensities, WaterLook Custom)
    {
        private const UoPlusFeature Mine = UoPlusFeature.WaterRipples | UoPlusFeature.ShallowShores;

        public static Snapshot Of(Profile p) => new(p.WaterStyle, p.ShardWaterStyle, p.WaterTuneSpeed, p.WaterTuneWave,
            p.WaterTuneFoam, p.WaterTuneGlint, p.WaterTuneDepth, p.WaterTuneShore, p.WaterTuneCaustics, p.WaterTuneWake,
            p.WindStrength, p.WaterLowMotion, p.WaterBoatsRide, p.UoPlusFlags & Mine,
            Stored(p, UoPlusFeature.WaterRipples), Stored(p, UoPlusFeature.ShallowShores), p.UoPlusDensities == null,
            p.WaterCustomLook);

        public void Restore(Profile p)
        {
            p.WaterStyle = Style;
            p.ShardWaterStyle = ShardStyle;
            p.WaterTuneSpeed = Speed;
            p.WaterTuneWave = Wave;
            p.WaterTuneFoam = Foam;
            p.WaterTuneGlint = Glint;
            p.WaterTuneDepth = Depth;
            p.WaterTuneShore = Shore;
            p.WaterTuneCaustics = Caustics;
            p.WaterTuneWake = Wake;
            p.WindStrength = Wind;
            p.WaterLowMotion = LowMotion;
            p.WaterBoatsRide = Boats;
            p.WaterCustomLook = Custom; // a look may have saved one; a record, so the value is enough
            p.UoPlusFlags = (p.UoPlusFlags & ~Mine) | Switches;
            Put(p, UoPlusFeature.WaterRipples, Ripples);
            Put(p, UoPlusFeature.ShallowShores, Shallow);
            if (NoDensities && p.UoPlusDensities?.Count == 0) p.UoPlusDensities = null;
        }

        private static int? Stored(Profile p, UoPlusFeature id) =>
            p.UoPlusDensities != null && p.UoPlusDensities.TryGetValue(id, out int value) ? value : null;

        private static void Put(Profile p, UoPlusFeature id, int? stored)
        {
            if (stored is int value)
            {
                p.UoPlusDensities ??= new Dictionary<UoPlusFeature, int>();
                p.UoPlusDensities[id] = value;
            }
            else p.UoPlusDensities?.Remove(id);
        }
    }
}
