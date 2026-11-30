// SPDX-License-Identifier: BSD-2-Clause
// GUO-owned (owner request 2026-11-21): one small window with every water
// setting, applied live while you look at the sea. Open it with the "-water"
// chat command or the "Water..." button on the Options GUO page. Writes the
// player's profile, with a temporary storm preview.
using System;
using GUO.Configuration;
using GUO.Game.Managers;
using GUO.Game.UI.Controls;
using GUO.Renderer.Water;

namespace GUO.Game.UI.Gumps;

internal sealed class WaterQuickGump : Gump
{
    private const int W = 405;
    private readonly Profile _profile;
    private readonly Combobox _style;
    private readonly string[] _ids;
    private readonly Checkbox _ripples, _shallow, _boats;
    private readonly HSliderBar _ripplesDensity, _wind, _speed, _wave, _foam, _glint;
    private readonly (Label Caption, HSliderBar Slider) _shallowStrength, _depth, _shore, _caustics, _stormPreview;
    private readonly Label _note;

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
        CanMove = true;
        CanCloseWithRightClick = CanCloseWithEsc = true;
        AcceptMouseInput = true;
        WantUpdateSize = false;
        Width = W;
        Height = 514;
        X = Math.Max(0, Client.Game.ClientBounds.Width - W - 20);
        Y = 60;

        Add(new ResizePic(0x2436) { Width = W, Height = Height });
        Add(new Label("Water", true, 0x0035, font: 1) { X = 14, Y = 10 });

        int y = 40;
        Add(new Label("Style", true, 0xFFFF, font: 1) { X = 14, Y = y + 2 });
        var lists = WaterRender.PlayerChoiceLists(_profile);
        _ids = lists.Ids;
        _style = new Combobox(110, y, W - 130, lists.Names, WaterRender.PlayerChoiceIndex(_profile), font: 1);
        _style.OnOptionSelected += (_, i) =>
        {
            WaterRender.SetPlayerChoice(_profile, i >= 0 && i < _ids.Length ? _ids[i] : "classic");
            WaterRender.Changed(World);
            Refresh();
        };
        Add(_style);
        y += 34;

        Heading("Surface", ref y);
        _speed = Slider("Wave speed", ref y, 300, _profile.WaterTuneSpeed, v => _profile.WaterTuneSpeed = v).Slider;
        _wave = Slider("Wave height", ref y, 300, _profile.WaterTuneWave, v => _profile.WaterTuneWave = v).Slider;
        _glint = Slider("Sun glints", ref y, 300, _profile.WaterTuneGlint, v => _profile.WaterTuneGlint = v).Slider;
        _wind = Slider("Wind", ref y, 100, (int)MathF.Round(_profile.WindStrength * 100),
            v => _profile.WindStrength = v / 100f).Slider;
        _ripples = new Checkbox(0xD2, 0xD3, "Ripples and wakes", 1, 0xFFFF)
            { X = 14, Y = y, IsChecked = UoPlusOptions.Enabled(_profile, UoPlusFeature.WaterRipples) };
        _ripples.ValueChanged += (_, _) => SetFeature(UoPlusFeature.WaterRipples, _ripples.IsChecked);
        Add(_ripples);
        y += 22;
        _ripplesDensity = Slider("Ripple density", ref y, 100, UoPlusOptions.Density(_profile, UoPlusFeature.WaterRipples),
            v => UoPlusOptions.Set(_profile, UoPlusFeature.WaterRipples, _ripples.IsChecked, v)).Slider;
        _boats = new Checkbox(0xD2, 0xD3, "Boats ride the swell, harbour floor", 1, 0xFFFF)
            { X = 14, Y = y, IsChecked = _profile.WaterBoatsRide };
        _boats.ValueChanged += (_, _) => _profile.WaterBoatsRide = _boats.IsChecked;
        Add(_boats);
        y += 24;

        Heading("Shore", ref y);
        _foam = Slider("Surf and foam", ref y, 300, _profile.WaterTuneFoam, v => _profile.WaterTuneFoam = v).Slider;
        _shore = Slider("Shore waves", ref y, 300, _profile.WaterTuneShore, v => _profile.WaterTuneShore = v);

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
        _depth = Slider("Depth colour", ref y, 250, _profile.WaterTuneDepth, v => _profile.WaterTuneDepth = v);
        _caustics = Slider("Caustics", ref y, 300, _profile.WaterTuneCaustics, v => _profile.WaterTuneCaustics = v);
        _shallow = new Checkbox(0xD2, 0xD3, "Shallow shores", 1, 0xFFFF)
            { X = 14, Y = depthY, IsChecked = UoPlusOptions.Enabled(_profile, UoPlusFeature.ShallowShores) };
        _shallow.ValueChanged += (_, _) => SetFeature(UoPlusFeature.ShallowShores, _shallow.IsChecked);
        Add(_shallow);
        depthY += 22;
        _shallowStrength = Slider("Shore strength", ref depthY, 100, UoPlusOptions.Density(_profile, UoPlusFeature.ShallowShores),
            v => UoPlusOptions.Set(_profile, UoPlusFeature.ShallowShores, _shallow.IsChecked, v));

        _stormPreview = Slider("Storm (preview)", ref y, 100, 0,
            v => WaterRender.StormPreview = v > 0 ? v / 100f : null);

        _note = new Label("", true, 0xFFFF, W - 28, font: 1) { X = 14, Y = y };
        Add(_note);

        Add(Plate(1, 14, Height - 36, "Reset tuning"));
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
        var slider = new HSliderBar(175, y + 2, 167, 0, max, Math.Clamp(value, 0, max),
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

    private void ResetTuning()
    {
        bool lighting = WaterRender.EnvironmentEnabled(_profile);
        Profile defaults = lighting ? Profile.CreatePlayerDefaults() : new Profile();
        _speed.Value = defaults.WaterTuneSpeed;
        _wave.Value = defaults.WaterTuneWave;
        _foam.Value = defaults.WaterTuneFoam;
        _glint.Value = defaults.WaterTuneGlint;
        _depth.Slider.Value = defaults.WaterTuneDepth;
        _shore.Slider.Value = defaults.WaterTuneShore;
        _caustics.Slider.Value = defaults.WaterTuneCaustics;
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
        if (buttonID == 1) ResetTuning();
        if (buttonID == 2) Dispose();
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
