// SPDX-License-Identifier: BSD-2-Clause
// GUO-owned (owner request 2026-11-21): one small window with curated presets
// and safe-ranged water settings, applied live while you look at the sea. Open
// it with the "-water" chat command or the "Water..." button on Options -> GUO.
using System;
using GUO.Configuration;
using GUO.Game.Managers;
using GUO.Game.UI.Controls;
using GUO.Renderer.Water;

namespace GUO.Game.UI.Gumps;

internal sealed class WaterQuickGump : Gump
{
    private const int W = 420;
    private readonly Profile _profile;
    private readonly Combobox _style;
    private readonly string[] _ids;
    private readonly Checkbox _ripples, _shallow, _boats;
    private readonly HSliderBar _ripplesDensity, _wind, _speed, _wave, _foam, _glint;
    private readonly (Label Caption, HSliderBar Slider) _shallowStrength, _depth, _shore, _caustics, _stormPreview;
    private readonly Label _note;

    // Non-destructive revert snapshot taken when the panel opens.
    private readonly string _origStyle;
    private readonly int _origSpeed, _origWave, _origFoam, _origGlint, _origDepth, _origShore, _origCaustics;
    private readonly int _origWind, _origRipplesDensity, _origShallowStrength;
    private readonly float _origWindStrength;
    private readonly bool _origRipples, _origShallow, _origBoats;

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
        _origStyle = _profile.WaterStyle ?? "classic";
        _origSpeed = _profile.WaterTuneSpeed;
        _origWave = _profile.WaterTuneWave;
        _origFoam = _profile.WaterTuneFoam;
        _origGlint = _profile.WaterTuneGlint;
        _origDepth = _profile.WaterTuneDepth;
        _origShore = _profile.WaterTuneShore;
        _origCaustics = _profile.WaterTuneCaustics;
        _origWindStrength = _profile.WindStrength;
        _origWind = (int)MathF.Round(_origWindStrength * 100);
        _origRipples = UoPlusOptions.Enabled(_profile, UoPlusFeature.WaterRipples);
        _origRipplesDensity = UoPlusOptions.Density(_profile, UoPlusFeature.WaterRipples);
        _origShallow = UoPlusOptions.Enabled(_profile, UoPlusFeature.ShallowShores);
        _origShallowStrength = UoPlusOptions.Density(_profile, UoPlusFeature.ShallowShores);
        _origBoats = _profile.WaterBoatsRide;

        CanMove = true;
        CanCloseWithRightClick = CanCloseWithEsc = true;
        AcceptMouseInput = true;
        WantUpdateSize = false;
        Width = W;
        Height = 562;
        X = Math.Max(0, Client.Game.ClientBounds.Width - W - 20);
        Y = 50;

        Add(new ResizePic(0x2436) { Width = W, Height = Height });
        Add(new Label("Water", true, 0x0035, font: 1) { X = 14, Y = 10 });

        int y = 38;
        Add(new Label("Style", true, 0xFFFF, font: 1) { X = 14, Y = y + 2 });
        var lists = WaterRender.PlayerChoiceLists(_profile);
        _ids = lists.Ids;
        _style = new Combobox(110, y, W - 126, lists.Names, WaterRender.PlayerChoiceIndex(_profile), font: 1);
        _style.OnOptionSelected += (_, i) =>
        {
            WaterRender.SetPlayerChoice(_profile, i >= 0 && i < _ids.Length ? _ids[i] : "classic");
            WaterRender.Changed(World);
            Refresh();
        };
        Add(_style);
        y += 32;

        // Curated presets: artist-validated starting points before fine-tuning.
        Heading("Presets", ref y);
        Add(Plate(10, 14, y, "Calm Harbor"));
        Add(Plate(11, 114, y, "Clear Coast"));
        Add(Plate(12, 214, y, "Choppy Sea"));
        Add(Plate(13, 314, y, "Classic"));
        y += 32;

        Heading("Surface", ref y);
        _speed = Slider("Wave speed", ref y, 160, _profile.WaterTuneSpeed, v => _profile.WaterTuneSpeed = v).Slider;
        _wave = Slider("Wave height", ref y, 150, _profile.WaterTuneWave, v => _profile.WaterTuneWave = v).Slider;
        _glint = Slider("Sun glints", ref y, 150, _profile.WaterTuneGlint, v => _profile.WaterTuneGlint = v).Slider;
        _wind = Slider("Wind", ref y, 100, _origWind, v => _profile.WindStrength = v / 100f).Slider;
        _ripples = new Checkbox(0xD2, 0xD3, "Ripples and wakes", 1, 0xFFFF)
            { X = 14, Y = y, IsChecked = _origRipples };
        _ripples.ValueChanged += (_, _) => SetFeature(UoPlusFeature.WaterRipples, _ripples.IsChecked);
        Add(_ripples);
        y += 22;
        _ripplesDensity = Slider("Ripple density", ref y, 100, _origRipplesDensity,
            v => UoPlusOptions.Set(_profile, UoPlusFeature.WaterRipples, _ripples.IsChecked, v)).Slider;
        _boats = new Checkbox(0xD2, 0xD3, "Boats ride the swell, harbour floor", 1, 0xFFFF)
            { X = 14, Y = y, IsChecked = _origBoats };
        _boats.ValueChanged += (_, _) => _profile.WaterBoatsRide = _boats.IsChecked;
        Add(_boats);
        y += 24;

        Heading("Shore", ref y);
        _foam = Slider("Surf and foam", ref y, 150, _profile.WaterTuneFoam, v => _profile.WaterTuneFoam = v).Slider;
        _shore = Slider("Shore waves", ref y, 150, _profile.WaterTuneShore, v => _profile.WaterTuneShore = v);

        Heading("Depth and sea floor", ref y);
        string mapText = WaterRender.StageWater switch
        {
            "shader" => "This map has a sea floor (set by the map)",
            "art" => "This map draws its own water art",
            _ => "Stock map: depth follows the distance from land",
        };
        Add(new Label(mapText, true, 0xFFFF, font: 1) { X = 14, Y = y });
        y += 22;
        int depthY = y;
        _depth = Slider("Depth colour", ref y, 160, _profile.WaterTuneDepth, v => _profile.WaterTuneDepth = v);
        _caustics = Slider("Caustics", ref y, 150, _profile.WaterTuneCaustics, v => _profile.WaterTuneCaustics = v);
        _shallow = new Checkbox(0xD2, 0xD3, "Shallow shores", 1, 0xFFFF)
            { X = 14, Y = depthY, IsChecked = _origShallow };
        _shallow.ValueChanged += (_, _) => SetFeature(UoPlusFeature.ShallowShores, _shallow.IsChecked);
        Add(_shallow);
        depthY += 22;
        _shallowStrength = Slider("Shore strength", ref depthY, 100, _origShallowStrength,
            v => UoPlusOptions.Set(_profile, UoPlusFeature.ShallowShores, _shallow.IsChecked, v));

        _stormPreview = Slider("Storm (preview)", ref y, 100, 0,
            v => WaterRender.StormPreview = v > 0 ? v / 100f : null);

        _note = new Label("", true, 0xFFFF, W - 28, font: 1) { X = 14, Y = y };
        Add(_note);

        Add(Plate(1, 14, Height - 36, "Reset"));
        Add(Plate(3, 118, Height - 36, "Revert"));
        var close = Plate(2, 0, Height - 36, "Close");
        close.X = W - close.Width - 14;
        Add(close);

        Refresh();
    }

    private void Heading(string text, ref int y)
    {
        Add(new Label(text, true, 0x0035, font: 1) { X = 14, Y = y });
        y += 21;
    }

    private (Label Caption, HSliderBar Slider) Slider(string text, ref int y, int max, int value, Action<int> write)
    {
        var caption = new Label("", true, 0xFFFF, font: 1) { X = 26, Y = y };
        var slider = new HSliderBar(185, y + 2, 175, 0, max, Math.Clamp(value, 0, max),
            HSliderBarStyle.MetalWidgetRecessedBar);
        void UpdateCaption() => caption.Text = $"{text} {slider.Value}%";
        UpdateCaption();
        slider.ValueChanged += (_, _) =>
        {
            write(slider.Value);
            UpdateCaption();
        };
        Add(caption);
        Add(slider);
        y += 24;
        return (caption, slider);
    }

    private void SetFeature(UoPlusFeature id, bool on)
    {
        UoPlusOptions.Set(_profile, id, on, UoPlusOptions.Density(_profile, id));
        Refresh();
    }

    private void SelectStyleId(string styleId)
    {
        int idx = Array.FindIndex(_ids, id => string.Equals(id, styleId, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0) _style.SelectedIndex = idx;
        WaterRender.SetPlayerChoice(_profile, styleId);
        WaterRender.Changed(World);
    }

    private void ApplyPreset(string name, string styleId, int speed, int wave, int glint, int wind,
        int foam, int shore, int depth, int caustics, int storm)
    {
        if (WaterRender.StageWater == null) SelectStyleId(styleId);
        _speed.Value = speed;
        _wave.Value = wave;
        _glint.Value = glint;
        _wind.Value = wind;
        _profile.WindStrength = wind / 100f;
        _foam.Value = foam;
        _shore.Slider.Value = shore;
        _depth.Slider.Value = depth;
        _caustics.Slider.Value = caustics;
        _stormPreview.Slider.Value = storm;
        Refresh();
        _note.Text = $"Preset applied: {name}.";
    }

    private void RevertTuning()
    {
        if (WaterRender.StageWater == null) SelectStyleId(_origStyle);
        _speed.Value = Math.Clamp(_origSpeed, 0, _speed.MaxValue);
        _wave.Value = Math.Clamp(_origWave, 0, _wave.MaxValue);
        _foam.Value = Math.Clamp(_origFoam, 0, _foam.MaxValue);
        _glint.Value = Math.Clamp(_origGlint, 0, _glint.MaxValue);
        _depth.Slider.Value = Math.Clamp(_origDepth, 0, _depth.Slider.MaxValue);
        _shore.Slider.Value = Math.Clamp(_origShore, 0, _shore.Slider.MaxValue);
        _caustics.Slider.Value = Math.Clamp(_origCaustics, 0, _caustics.Slider.MaxValue);
        _wind.Value = Math.Clamp(_origWind, 0, 100);
        // Restore exact snapshot values after slider clamping so legacy above-max tuning is preserved.
        _profile.WaterTuneSpeed = _origSpeed;
        _profile.WaterTuneWave = _origWave;
        _profile.WaterTuneFoam = _origFoam;
        _profile.WaterTuneGlint = _origGlint;
        _profile.WaterTuneDepth = _origDepth;
        _profile.WaterTuneShore = _origShore;
        _profile.WaterTuneCaustics = _origCaustics;
        _profile.WindStrength = _origWindStrength;
        _ripples.IsChecked = _origRipples;
        _ripplesDensity.Value = Math.Clamp(_origRipplesDensity, 0, 100);
        UoPlusOptions.Set(_profile, UoPlusFeature.WaterRipples, _origRipples, _origRipplesDensity);
        _shallow.IsChecked = _origShallow;
        _shallowStrength.Slider.Value = Math.Clamp(_origShallowStrength, 0, 100);
        UoPlusOptions.Set(_profile, UoPlusFeature.ShallowShores, _origShallow, _origShallowStrength);
        _boats.IsChecked = _origBoats;
        _profile.WaterBoatsRide = _origBoats;
        _stormPreview.Slider.Value = 0;
        Refresh();
        _note.Text = "Reverted to settings when window opened.";
    }

    private void ResetTuning()
    {
        bool lighting = WaterRender.EnvironmentEnabled(_profile);
        Profile defaults = lighting ? Profile.CreatePlayerDefaults() : new Profile();
        _speed.Value = Math.Clamp(defaults.WaterTuneSpeed, 0, _speed.MaxValue);
        _wave.Value = Math.Clamp(defaults.WaterTuneWave, 0, _wave.MaxValue);
        _foam.Value = Math.Clamp(defaults.WaterTuneFoam, 0, _foam.MaxValue);
        _glint.Value = Math.Clamp(defaults.WaterTuneGlint, 0, _glint.MaxValue);
        _depth.Slider.Value = Math.Clamp(defaults.WaterTuneDepth, 0, _depth.Slider.MaxValue);
        _shore.Slider.Value = Math.Clamp(defaults.WaterTuneShore, 0, _shore.Slider.MaxValue);
        _caustics.Slider.Value = Math.Clamp(defaults.WaterTuneCaustics, 0, _caustics.Slider.MaxValue);
        _ripplesDensity.Value = lighting ? UoPlusOptions.Density(defaults, UoPlusFeature.WaterRipples) : 100;
        _shallowStrength.Slider.Value = lighting ? UoPlusOptions.Density(defaults, UoPlusFeature.ShallowShores) : 100;
        _wind.Value = lighting ? (int)MathF.Round(defaults.WindStrength * 100) : 100;
        _profile.WindStrength = _wind.Value / 100f;
        _stormPreview.Slider.Value = 0;
        _note.Text = lighting ? "Lighting player defaults restored." : "Style tuning reset to 100%.";
    }

    private void Refresh()
    {
        bool styled = WaterRender.IsStyled(_profile);
        bool lighting = WaterRender.EnvironmentEnabled(_profile);
        _ripples.IsEnabled = _speed.IsEnabled = _wave.IsEnabled = _foam.IsEnabled = _glint.IsEnabled = styled;
        _wind.IsEnabled = lighting;
        _ripplesDensity.IsEnabled = styled && _ripples.IsChecked;
        _boats.IsEnabled = lighting && _ripples.IsChecked;

        _shallow.IsVisible = _shallowStrength.Caption.IsVisible = _shallowStrength.Slider.IsVisible = styled && !lighting;
        _shallowStrength.Slider.IsEnabled = _shallow.IsChecked;
        _depth.Caption.IsVisible = _depth.Slider.IsVisible = lighting;
        _caustics.Caption.IsVisible = _caustics.Slider.IsVisible = lighting;
        _shore.Caption.IsVisible = _shore.Slider.IsVisible = lighting;
        _stormPreview.Caption.IsVisible = _stormPreview.Slider.IsVisible = lighting;
        if (!lighting) _stormPreview.Slider.Value = 0;
        _note.Text = styled ? "" : "Choose a water style to enable tuning.";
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
            case 1: ResetTuning(); break;
            case 2: Dispose(); break;
            case 3: RevertTuning(); break;
            case 10: ApplyPreset("Calm Harbor", "lighting", 75, 65, 45, 25, 65, 60, 110, 75, 0); break;
            case 11: ApplyPreset("Clear Coast", "lighting", 90, 80, 70, 40, 80, 85, 130, 110, 0); break;
            case 12: ApplyPreset("Choppy Sea", "lighting", 125, 120, 95, 85, 115, 115, 100, 65, 45); break;
            case 13: ApplyPreset("Classic", "classic", 100, 100, 100, 0, 100, 100, 100, 100, 0); break;
        }
    }

    public override void Dispose()
    {
        WaterRender.StormPreview = null;
        // Keep what was set across sessions, as Options' Okay does.
        try { if (!IsDisposed && World?.InGame == true) ProfileManager.CurrentProfile?.Save(World, ProfileManager.ProfilePath); }
        catch (Exception e) { Utility.Logging.Log.Warn("[water panel] save failed: " + e.Message); }
        base.Dispose();
    }
}
