// SPDX-License-Identifier: BSD-2-Clause
// PORT DEVIATION (GUO): water render modes (ADR-0037). Not upstream's.
using System;
using System.Collections.Generic;
using GUO.Configuration;
using GUO.Game;
using GUO.Game.GameObjects;
using GUO.Utility.Logging;
using Godot;

namespace GUO.Renderer.Water;

/// <summary>
/// One look for water. The client's built-in style is code; a pack style
/// (ADR-0037 decision 6) implements the same interface from a Store
/// component, so nothing outside this file knows where a style's numbers come
/// from.
/// </summary>
internal interface IWaterStyle
{
    /// <summary>The value Profile.WaterStyle holds for this style.</summary>
    string Id { get; }

    /// <summary>The name Options shows.</summary>
    string DisplayName { get; }

    /// <summary>
    /// Pushes this style's uniforms. <paramref name="set"/> reaches every
    /// world material (UltimaBatcher2D.SetOnAllMaterials). Called when the
    /// style becomes active, not every frame.
    /// </summary>
    void Bind(Action<string, Variant> set);

    /// <summary>
    /// The style's ripple settings: how hard things push the water and how
    /// fast it calms. A style without ripples sets Strength to 0.
    /// </summary>
    void BindRipples(WaterRipples ripples);
}

/// <summary>
/// The built-in "uo" model: the tiles' own colours, crossing swells lit from
/// UO's light direction, a few brightness levels so it stays pixel art, and
/// surf where water meets a dry cell.
/// </summary>
internal sealed class UoRealtimeWaterStyle : IWaterStyle
{
    public string Id => "uo";
    public string DisplayName => "Realtime (UO colours)";

    public void Bind(Action<string, Variant> set)
    {
        set("water_model", WaterRender.Model("uo"));
        set("water_environment", false);
        set("water_tint", new Color(0.12f, 0.24f, 0.42f, 1f));
        // speed, scale (1 / world px), wave strength, foam strength
        set("water_params", new Vector4(1.0f, 0.045f, 0.22f, 0.85f));
        // glint, foam width (cells), brightness levels, ripple strength
        set("water_params2", new Vector4(0.35f, 0.22f, 6f, 1.0f));
        // grain (world px per water pixel)
        set("water_params3", new Vector4(1f, 0f, 0f, 0f));
        WaterRender.BindShallows(set);
    }

    public void BindRipples(WaterRipples ripples)
    {
        ripples.Strength = 1f;
        ripples.Damping = 0.985f;
        WaterRipples.WakeTrail = 1f;
    }
}

/// <summary>
/// A style from a Store pack in the active deployment: a guo/water@1 file
/// (StoreWater) that picks one of the shader's built-in models and sets its
/// numbers. Its id is the component's identity, pack-id:component-id.
/// </summary>
internal sealed class PackWaterStyle : IWaterStyle
{
    private readonly GUO.Store.StoreWater _style;

    public PackWaterStyle(string identity, GUO.Store.StoreWater style)
    {
        Id = identity;
        _style = style;
    }

    public string Id { get; }
    public string DisplayName => _style.Name;

    public void Bind(Action<string, Variant> set)
    {
        set("water_model", WaterRender.Model(_style.Model));
        set("water_environment", false);
        set("water_tint", new Color(_style.Tint[0], _style.Tint[1], _style.Tint[2], 1f));
        set("water_params", new Vector4(_style.Speed, _style.Scale, _style.Wave, _style.Foam));
        set("water_params2", new Vector4(_style.Glint, _style.FoamWidth, _style.Levels, _style.RippleStrength > 0f ? 1f : 0f));
        set("water_params3", new Vector4(_style.Grain, 0f, 0f, 0f));
        WaterRender.BindShallows(set);
    }

    public void BindRipples(WaterRipples ripples)
    {
        ripples.Strength = _style.RippleStrength;
        ripples.Damping = _style.RippleDamping;
        WaterRipples.WakeTrail = 1f;
    }
}

/// <summary>Opt-in lighting-mode water; existing styles retain their original shading.</summary>
internal sealed class LightingWaterStyle : IWaterStyle
{
    public string Id => "lighting";
    public string DisplayName => "Lighting (sky, wind and light glints)";

    public void Bind(Action<string, Variant> set)
    {
        set("water_model", WaterRender.Model("realistic"));
        set("water_environment", true);
        set("water_tint", new Color(0.06f, 0.22f, 0.30f, 1f));
        set("water_params", new Vector4(0.65f, 0.025f, 0.16f, 0.72f));
        set("water_params2", new Vector4(0.28f, 0.38f, 0f, 1f));
        set("water_params3", new Vector4(1f, 0f, 0f, 0f));
        WaterRender.BindShallows(set);
    }

    public void BindRipples(WaterRipples ripples)
    {
        WaterRipples.WakeTrail = 1f;
        ripples.Strength = 0.8f;
        ripples.Damping = 0.98f;
    }
}

/// <summary>
/// The water styles the client knows, the profile's choice, and the per-frame
/// work: the mask of wet cells and the uniforms that place water in the world.
/// Classic is no style at all: nothing is bound, no tile carries the water
/// bit, and the world draws as it does without this file.
/// </summary>
internal static class WaterRender
{
    public const string Classic = "classic";

    /// <summary>Bit 6 of the shader mode byte: a Wet tile under a water style (uo_water.gdshaderinc).</summary>
    public const int ModeBit = 0x40;

    private static readonly IWaterStyle[] BuiltIn = { new UoRealtimeWaterStyle(), new LightingWaterStyle() };
    private static readonly HashSet<string> _warned = new HashSet<string>();

    /// <summary>
    /// --water-style NAME: this session's style, ahead of the profile and
    /// never saved. For probes, scenarios and the perf lab.
    /// </summary>
    public static string Override;

    /// <summary>For the capture tools only: uniforms forced after the style's own, every frame (a matched on/off benchmark).</summary>
    internal static Dictionary<string, Variant> CaptureOverrides;
    /// <summary>For capture tools: holds the water clock at this many seconds, so two frames differ only by what moved. Null in play.</summary>
    internal static float? FrozenSeconds;

    /// <summary>
    /// The water clock, in seconds within the hour: UTC, so every client on a shard draws the same
    /// swell at the same moment (to the accuracy of their clocks). The hull pose reads the same value.
    /// </summary>
    internal static float ClockSeconds =>
        (float)(DateTime.UtcNow.Ticks / TimeSpan.TicksPerMillisecond % 3_600_000L) / 1000f;

    // Rain and storms raise the sea: 0 calm .. 1 full storm, eased so a weather packet never pops.
    private static float _storm;
    /// <summary>The Water panel's storm preview, 0..1; null follows the shard's weather. Never saved.</summary>
    internal static float? StormPreview;
    internal static float Storm(World world)
    {
        if (StormPreview is float preview) return _storm = Math.Clamp(preview, 0f, 1f);
        if (float.TryParse(System.Environment.GetEnvironmentVariable("GUO_WATER_STORM"), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out float forced))
        {
            return _storm = Math.Clamp(forced, 0f, 1f);
        }
        float target = 0f;
        var weather = world?.Weather;
        if (weather != null && weather.CurrentWeather is WeatherType.WT_RAIN or WeatherType.WT_STORM_BREWING or WeatherType.WT_STORM_APPROACH)
        {
            target = Math.Clamp(weather.Count / 70f, 0f, 1f);
            if (weather.CurrentWeather != WeatherType.WT_RAIN) target = Math.Max(target, 0.6f);
        }
        _storm += (target - _storm) * 0.01f;
        return _storm;
    }

    // The shard session is created only after the player approves its content.
    // Water consent is separate and never inferred from approving that content.
    internal static GUO.Store.StoreWaterPolicy ShardPolicy => GUO.Host.ShardSession.Active
        && string.Equals(GUO.Host.ShardSession.Current.Host, Settings.GlobalSettings?.IP, StringComparison.OrdinalIgnoreCase)
        && GUO.Host.ShardSession.Current.Port == Settings.GlobalSettings?.Port
        ? GUO.Host.ShardSession.Current.Water : null;
    private static GUO.Host.ShardSession.Data _policySession;
    private static string _consentKey;
    internal static string ShardConsentKey
    {
        get
        {
            var session = GUO.Host.ShardSession.Current;
            if (!ReferenceEquals(session, _policySession))
            {
                _policySession = session;
                _consentKey = session?.Water?.ConsentKey((session.ContentUrl ?? "") + "\n"
                    + (session.Host ?? "").ToLowerInvariant() + ":" + session.Port);
            }
            return ShardPolicy == null ? null : _consentKey;
        }
    }

    internal static bool ShardAccepted(Profile p) => ShardConsentKey is string key && p?.ShardWaterConsent == key;
    internal static string SelectedId(Profile p) => ShardAccepted(p)
        ? ShardPolicy.Select(p.ShardWaterStyle) : p?.WaterStyle ?? Classic;

    internal static void SetPlayerChoice(Profile p, string id)
    {
        if (StageWater != null) return; // the map decides; never rewrite the saved choice
        if (ShardAccepted(p)) p.ShardWaterStyle = ShardPolicy.Select(id);
        else p.WaterStyle = id;
    }

    internal static void AcceptShard(Profile p, bool accept)
    {
        if (!accept) { p.ShardWaterConsent = ""; return; }
        if (ShardConsentKey is not string key) return;
        if (p.ShardWaterConsent != key) p.ShardWaterStyle = ShardPolicy.Default;
        p.ShardWaterConsent = key;
    }

    internal static string ShardDescription => ShardPolicy is { } policy
        ? $"Water set by shard: {policy.Default}. " + (policy.Lock ? "Style choices restricted after consent." : "Players may override.")
        : "";

#if TOOLS
    // L3 water authoring, scoped to the editor's exact world instance. Never
    // persisted to a player profile or compiled into an exported client.
    internal static World EditorWorld;
    internal static IWaterStyle EditorStyle;
    internal static float EditorSeconds;
    /// <summary>The Water panel's guo/water@2 depth and wake draft, drawn in the previewed world only; null draws the defaults.</summary>
    internal static (Vector2 Fade, Vector2 Floor, float WakeFoam, float WakeLength)? EditorShallows;
    private static bool _editorShallowsDrawn;
    internal static bool EditorPaused;
    private static bool _lightingTargetBound;
    private static bool InEditorPreview => EditorWorld != null && ReferenceEquals(EditorWorld, Client.Game?.UO?.World);

    /// <summary>Read-only scene-thread diagnostics for authoring and private interaction proofs.</summary>
    internal static object Inspect(World world)
    {
        if (world?.Player == null) return null;
        var player = world.Player;
        bool wet = _mask.WaterAt(player.X, player.Y, out int z);
        return new
        {
            selectedStyle = Resolve(ProfileManager.CurrentProfile)?.Id ?? Classic,
            boundStyle = _bound?.Id ?? Classic, active = _styled,
            playerWet = wet, surfaceZ = wet ? (int?)z : null,
            playerDisturbs = wet && player.Z <= z + 1,
            rippleStamps = _ripples.Stamps, rippleSteps = _ripples.Steps,
            rainStamps = _ripples.RainStamps,
            lightTargetBound = _lightingTargetBound,
            daylight = Daylight(world, ProfileManager.CurrentProfile),
            wind = Wind(world, ProfileManager.CurrentProfile),
            lastUpdateMs = _ripples.LastUpdateMs
        };
    }
#endif

    private static IWaterStyle _bound;
    private static bool _boundOnce;
    private static readonly WaterMask _mask = new WaterMask();
    private static readonly WaterRipples _ripples = new WaterRipples();
    private static long _lastTicks;
    private static int _lastMap = -1;
    private static Vector4 _styleParams2;
    private static Vector4 _styleParams = new(1f, 0.045f, 0.22f, 0.85f);
    private static bool _ripplesEnabled;

    // ADR-0048: called after the current speed-mode light target is ready.
    // Bounds are target pixels (origin x/y, width/height), not world tiles.
    // The core must clear this binding on every canvas/fallback frame.
    internal static void BindLightTarget(UltimaBatcher2D batcher, Texture2D texture, Vector4 bounds, Vector3 ambient)
    {
        if (_bound is not LightingWaterStyle || !_styled) return;
        batcher.SetWaterUniform("water_light_target", texture);
        batcher.SetWaterUniform("water_light_bounds", bounds);
        batcher.SetWaterUniform("water_light_ambient", ambient);
        batcher.SetWaterUniform("water_has_light_target", true);
#if TOOLS
        _lightingTargetBound = true;
#endif
    }

    internal static void ClearLightTarget(UltimaBatcher2D batcher)
    {
        if (_bound is not LightingWaterStyle) return;
        batcher.SetWaterUniform("water_has_light_target", false);
        batcher.SetWaterUniform("water_light_target", default(Variant));
        batcher.SetWaterUniform("water_has_reflections", false);
        batcher.SetWaterUniform("water_surface_buffer", default(Variant));
        batcher.SetWaterUniform("water_scene_color", default(Variant));
#if TOOLS
        _lightingTargetBound = false;
#endif
    }

    // Same-frame, nearest source buffers for ADR-0048 geometric reflections.
    // The caller validates the borrowed SpeedModeBindings.Current ticket.
    internal static void BindReflectionTargets(UltimaBatcher2D batcher, Texture2D surface,
        Texture2D color, Vector2I size, Vector2I origin, float artScale, bool enabled)
    {
        if (_bound is not LightingWaterStyle || !_styled) return;
        bool valid = enabled && surface != null && color != null && size.X > 0 && size.Y > 0
            && surface.GetWidth() == size.X && surface.GetHeight() == size.Y
            && color.GetWidth() == size.X && color.GetHeight() == size.Y;
        batcher.SetWaterUniform("water_has_reflections", valid);
        batcher.SetWaterUniform("water_surface_buffer", valid ? surface : default(Variant));
        batcher.SetWaterUniform("water_scene_color", valid ? color : default(Variant));
        if (!valid) return;
        batcher.SetWaterUniform("water_reflection_target_size", new Vector2(size.X, size.Y));
        batcher.SetWaterUniform("water_reflection_origin", new Vector2(origin.X, origin.Y));
        batcher.SetWaterUniform("water_reflection_art_scale", float.IsFinite(artScale) ? Math.Clamp(artScale, 0.125f, 8f) : 1f);
    }

    // Shallow shores (L1, off by default): density 0..100 is the strength.
    internal static int? ShallowOverride; // --water-shallow N: this session only
    internal static float ShallowStrength(Profile profile)
    {
        if (Resolve(profile) is null or LightingWaterStyle) return 0f;
        if (ShallowOverride is int forced) return forced / 100f;
        return UoPlusOptions.Enabled(profile, UoPlusFeature.ShallowShores)
            ? UoPlusOptions.Density(profile, UoPlusFeature.ShallowShores) / 100f : 0f;
    }

    /// <summary>
    /// Ripples and wakes run when the player asked for them and either the ambient density or the
    /// wake strength is above zero: the two are separate, so ripples at 0 still leave boat wakes.
    /// </summary>
    internal static bool RipplesEnabled(Profile profile) =>
        IsStyled(profile) && UoPlusOptions.Requested(profile, UoPlusFeature.WaterRipples)
        && (UoPlusOptions.Density(profile, UoPlusFeature.WaterRipples) > 0 || profile.WaterTuneWake > 0);

    // Low motion (Profile.WaterLowMotion): the water clock, the swell and the glints are turned
    // down here; the shader damps the flickering parts that have no number of their own.
    internal const float LowMotionSpeed = 0.4f, LowMotionWave = 0.6f, LowMotionGlint = 0.35f, LowMotionRipple = 0.6f;

    internal static bool LowMotion(Profile profile) => profile?.WaterLowMotion == true;

    /// <summary>The shader's water_model for a model name (uo_water.gdshaderinc); 0 is Classic.</summary>
    public static int Model(string model) => model switch
    {
        "uo" => 1,
        "pixel" => 2,
        "cel" => 3,
        "realistic" => 4,
        "classicplus" => 5,
        _ => 0
    };

    private static GUO.Store.StoreRuntimeContent _packSource;
    private static IWaterStyle[] _packStyles = Array.Empty<IWaterStyle>();

    /// <summary>
    /// The styles of the active deployment's water components, read once per
    /// mounted content (it changes only on a restart). Tests set it directly.
    /// </summary>
    internal static IWaterStyle[] PackStyles
    {
        get
        {
            if (ProbePackStyles != null)
            {
                return ProbePackStyles;
            }
            var content = Client.Game?.UO?.FileManager?.Content;
            if (content != _packSource)
            {
                _packSource = content;
                var styles = new List<IWaterStyle>();
                foreach ((string identity, GUO.Store.StoreWater style) in content?.WaterStyles
                    ?? (IReadOnlyList<(string, GUO.Store.StoreWater)>)Array.Empty<(string, GUO.Store.StoreWater)>())
                {
                    styles.Add(new PackWaterStyle(identity, style));
                }
                _packStyles = styles.ToArray();
            }
            return _packStyles;
        }
    }

    /// <summary>WaterProbe's stand-in for a mounted deployment's styles; null in the client.</summary>
    internal static IWaterStyle[] ProbePackStyles;

    /// <summary>Built-in styles, then the deployment's pack styles.</summary>
    private static IEnumerable<IWaterStyle> Styles()
    {
        foreach (IWaterStyle s in BuiltIn)
        {
            yield return s;
        }
        foreach (IWaterStyle s in PackStyles)
        {
            yield return s;
        }
    }

    /// <summary>Every style Options can offer, Classic first, as (id, name).</summary>
    public static IEnumerable<(string Id, string Name)> Choices()
    {
        yield return (Classic, "Classic tiles");
        foreach (IWaterStyle s in Styles())
        {
            yield return (s.Id, s.DisplayName);
        }
    }

    /// <summary>Choices() as two lists, for a combo box: ids and names, Classic at 0.</summary>
    public static (string[] Ids, string[] Names) ChoiceLists()
    {
        var ids = new List<string>();
        var names = new List<string>();
        foreach ((string id, string name) in Choices())
        {
            ids.Add(id);
            names.Add(name);
        }
        return (ids.ToArray(), names.ToArray());
    }

    internal static (string[] Ids, string[] Names) PlayerChoiceLists(Profile profile)
    {
        if (StageWater is string stage)
        {
            // The map decides; the personal choice is kept in the profile and returns with a stock map.
            IWaterStyle forced = stage == StageArt ? null : Resolve(profile);
            return (new[] { forced?.Id ?? Classic }, new[] { (forced?.DisplayName ?? "Classic tiles") + " (set by this map)" });
        }
        if (!ShardAccepted(profile) || !ShardPolicy.Lock) return ChoiceLists();
        var ids = new List<string>();
        var names = new List<string>();
        foreach (var choice in Choices())
            if (ShardPolicy.Allows(choice.Id)) { ids.Add(choice.Id); names.Add(choice.Name); }
        // Missing packs never download automatically; Classic is the safe fallback.
        if (ids.Count == 0) { ids.Add(Classic); names.Add("Classic tiles (shard style unavailable)"); }
        return (ids.ToArray(), names.ToArray());
    }

    internal static int PlayerChoiceIndex(Profile p)
    {
        int index = Array.FindIndex(PlayerChoiceLists(p).Ids, id => string.Equals(id, SelectedId(p), StringComparison.OrdinalIgnoreCase));
        return Math.Max(0, index);
    }

    internal static string PlayerChoiceId(Profile p, int index)
    {
        var ids = PlayerChoiceLists(p).Ids;
        return index >= 0 && index < ids.Length ? ids[index] : Classic;
    }

    /// <summary>Where a profile's style sits in ChoiceLists(); 0 (Classic) when it is not offered.</summary>
    public static int ChoiceIndex(string id)
    {
        string[] ids = ChoiceLists().Ids;
        for (int i = 0; i < ids.Length; i++)
        {
            if (string.Equals(ids[i], id, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }
        return 0;
    }

    /// <summary>The id at a ChoiceLists() index, Classic when out of range.</summary>
    public static string ChoiceId(int index)
    {
        string[] ids = ChoiceLists().Ids;
        return index >= 0 && index < ids.Length ? ids[index] : Classic;
    }

    internal const string StageShader = "shader", StageArt = "art";
    private static string _stageFile, _stageWater;

    /// <summary>For WaterProbe: the stage.json to read instead of the one beside the files override; null in the client.</summary>
    internal static string ProbeStageFile;

    /// <summary>
    /// The water a staged map was built for: "shader", "art", or null when no stage is in use or
    /// it does not say. Read from stage.json beside the files override (guo/stage@1,
    /// docs/data_formats.md section 58), once per override file. Unknown keys are ignored.
    /// </summary>
    private static float _stageBedAlpha = 1f;
    /// <summary>The alpha of water over a real bed on this stage: below 1 when its stage.json says "bed": "visible".</summary>
    internal static float StageBedAlpha { get { _ = StageWater; return _stageBedAlpha; } }

    internal static string StageWater
    {
        get
        {
            string file = ProbeStageFile;
            if (file == null)
            {
                string over = Settings.GlobalSettings?.OverrideFile;
                file = string.IsNullOrWhiteSpace(over) ? "" : System.IO.Path.Combine(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(over)) ?? "", "stage.json");
            }
            if (file == _stageFile)
            {
                return _stageWater;
            }
            _stageFile = file;
            _stageWater = null;
            _stageBedAlpha = 1f;
            try
            {
                if (file.Length > 0 && System.IO.File.Exists(file))
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllBytes(file));
                    if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
                        && doc.RootElement.TryGetProperty("schema", out var schema) && schema.ValueKind == System.Text.Json.JsonValueKind.String
                        && schema.GetString() == "guo/stage@1"
                        && doc.RootElement.TryGetProperty("water", out var water) && water.ValueKind == System.Text.Json.JsonValueKind.String)
                    {
                        string value = water.GetString();
                        if (value == StageShader || value == StageArt)
                        {
                            _stageWater = value;
                            // "bed": "visible" asks for see-through water over the stage's bed. For a stage whose water
                            // art is opaque and whose bed is made to be seen (sand, decor); one that staged translucent
                            // water art needs nothing.
                            if (value == StageShader && doc.RootElement.TryGetProperty("bed", out var bed)
                                && bed.ValueKind == System.Text.Json.JsonValueKind.String && bed.GetString() == "visible")
                                _stageBedAlpha = 0.55f;
                            Log.Info($"[water] this map was built for {(value == StageShader ? "a water style" : "Classic tiles")}: {file}");
                        }
                        else
                        {
                            Log.Warn($"[water] stage.json names an unknown water '{value}'; ignored: {file}");
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                Log.Warn($"[water] stage.json could not be read ({ex.Message}); ignored: {file}");
            }
            return _stageWater;
        }
    }

    // What a style-built map draws with when the player chose Classic: their last style, else the built-in default.
    // A removed pack or a typo in the saved style falls through Resolve to StageDefaultStyle.
    private static string _lastStyled;
    private static IWaterStyle StageDefaultStyle => BuiltIn[1];
    private static string StageFallbackStyle(Profile profile)
    {
        string chosen = profile?.WaterStyle;
        if (!string.IsNullOrEmpty(chosen) && !string.Equals(chosen, Classic, StringComparison.OrdinalIgnoreCase))
        {
            return _lastStyled = chosen;
        }
        return _lastStyled ?? StageDefaultStyle.Id;
    }

    /// <summary>One line for Options when the map sets the water, else null.</summary>
    internal static string StageDescription(Profile profile)
    {
        string stage = StageWater;
        if (stage == null)
        {
            return null;
        }
        IWaterStyle style = Resolve(profile);
        return stage == StageArt
            ? "This map was built for Classic tiles; it is drawn with them."
            : $"This map was built for a water style; it is drawn with {style?.DisplayName ?? "a style"}.";
    }

    /// <summary>
    /// The style a profile asks for, or null for Classic. An id the client
    /// does not know (a removed pack, a typo in the file) is Classic, logged once.
    /// </summary>
    public static IWaterStyle Resolve(Profile profile)
    {
#if TOOLS
        if (InEditorPreview) return EditorStyle;
#endif
        string id = Override ?? SelectedId(profile);
        // A staged map built for one kind of water is never drawn with the other (data_formats section 58).
        string stage = StageWater;
        if (stage == StageArt)
        {
            return null;
        }
        if (string.IsNullOrEmpty(id) || string.Equals(id, Classic, StringComparison.OrdinalIgnoreCase))
        {
            if (stage != StageShader)
            {
                return null;
            }
            id = StageFallbackStyle(profile);
        }

        // Every frame: two array walks, no iterator to allocate.
        foreach (IWaterStyle s in BuiltIn)
        {
            if (string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase))
            {
                return s;
            }
        }
        foreach (IWaterStyle s in PackStyles)
        {
            if (string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase))
            {
                return s;
            }
        }

        if (_warned.Add(id))
        {
            Log.Warn(stage == StageShader
                ? $"[water] unknown water style '{id}'; this map needs a water style, drawing {StageDefaultStyle.DisplayName}"
                : $"[water] unknown water style '{id}'; drawing classic tiles");
        }
        // A style-built map never draws Classic tiles, whatever the saved style has become.
        return stage == StageShader ? StageDefaultStyle : null;
    }

    /// <summary>Whether Wet tiles carry the water bit for this profile.</summary>
    public static bool IsStyled(Profile profile) => Resolve(profile) != null;

    internal static bool EnvironmentEnabled(Profile profile) => Resolve(profile) is LightingWaterStyle;

    internal static float Wind(World world, Profile profile)
    {
        float weather = (world?.Weather.Wind ?? 0) / 4f;
        return weather + (profile?.WindStrength ?? 0f) * (weather == 0f ? 0.4f : weather);
    }

    // The shard's daylight and the player's explicit light override are the
    // clock available to the renderer; never infer sky time from the PC clock.
    internal static float Daylight(World world, Profile profile)
    {
        if (world == null) return 1f;
        int overall = world.Light.Overall;
        if (profile?.UseCustomLightLevel == true)
            overall = profile.LightLevelType == 1 ? Math.Min(overall, profile.LightLevel) : profile.LightLevel;
        return Math.Clamp(Math.Max(world.Light.Personal, 32 - overall) / 32f, 0f, 1f);
    }

    /// <summary>
    /// Upstream's Animated water effect, which a water style replaces
    /// (ADR-0037 decision 4): on only when the player asked for it and the
    /// water is Classic.
    /// </summary>
    public static bool UpstreamWobble(Profile profile) =>
        profile != null && profile.AnimatedWaterEffect && !IsStyled(profile);

    // Whether this frame draws a style: set once in PrepareFrame, so the
    // per-tile Flag below is a field read, not a lookup by name.
    private static bool _styled;

    /// <summary>
    /// The numbers for translucent water and wakes, set by every style so one style's values
    /// never linger under the next. Every style passes the defaults today; the planned
    /// guo/water@2 depth and wake groups (data_formats W-01) are where a style would set them.
    /// </summary>
    internal static void BindShallows(Action<string, Variant> set, float fadeStart = 9.5f, float fadeEnd = 13f,
        float floorReach = 17f, float sandBars = 0.5f, float wakeFoam = 1f)
    {
        set("water_depth_fade", new Vector2(fadeStart, fadeEnd));
        set("water_floor_look", new Vector2(floorReach, sandBars));
        set("water_wake_look", new Vector2(wakeFoam, 0.33f));
    }

    /// <summary>The mode value to add to a tile's hue vector this frame: the bit, or 0.</summary>
    public static float Flag(bool wet) => wet && _styled ? ModeBit : 0f;

    /// <summary>
    /// Bit 5 of the mode byte, only ever with ModeBit: the tile is a seabed floor, not a surface.
    /// The shader darkens it with the distance from land instead of drawing waves on it.
    /// </summary>
    public const int FloorBit = 0x20;

    /// <summary>
    /// Flag for a static: a Wet static whose tiledata name starts with "seabed" is a seabed floor
    /// (a data contract, docs/data_formats.md section 44; tools/seabed names its floor tiles so).
    /// </summary>
    public static float Flag(bool wet, ushort graphic) =>
        !wet || !_styled || !IsWaterStatic(graphic) ? 0f : IsSeabedFloor(graphic) ? ModeBit + FloorBit : ModeBit;

    /// <summary>Flag for a land tile: Wet, and water by its class (acid and lava land are Wet and are not water).</summary>
    public static float FlagLand(bool wet, ushort graphic) => wet && _styled && IsWaterLand(graphic) ? ModeBit : 0f;

    private static object _floorSource;
    private static bool[] _floor = Array.Empty<bool>();
    // WATER CLASSES, from the tile's own name (data_formats section 44). Wet marks every liquid and a few
    // things that only hold water; a style shades water alone. Blood, acid, stains and swamp keep their art,
    // and so do troughs, sinks, tubs, sunken logs and stumps. A waterfall is not Wet; it churns the water under it.
    private static bool[] _waterStatic = Array.Empty<bool>();
    private static bool[] _fallsStatic = Array.Empty<bool>();
    private static bool[] _waterLand = Array.Empty<bool>();
    private static readonly string[] NotWater =
        { "blood", "acid", "stain", "swamp", "lava", "trough", "sink", "tub", "log", "stump", "barrel", "bucket", "basin" };

    private static bool NamedWater(string name)
    {
        if (string.IsNullOrEmpty(name)) return true;
        foreach (string word in NotWater)
            if (name.Contains(word, StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    private static void LoadClasses()
    {
        var tiles = Client.Game?.UO?.FileManager?.TileData;
        if (ReferenceEquals(tiles, _floorSource)) return;
        _floorSource = tiles;
        var data = tiles?.StaticData;
        int n = data?.Length ?? 0;
        _floor = new bool[n];
        _waterStatic = new bool[n];
        _fallsStatic = new bool[n];
        for (int i = 0; i < n; i++)
        {
            string name = data[i].Name;
            _floor[i] = data[i].IsWet && name is { Length: >= 6 } && name.StartsWith("seabed", StringComparison.OrdinalIgnoreCase);
            _waterStatic[i] = data[i].IsWet && NamedWater(name);
            _fallsStatic[i] = name != null && name.Contains("waterfall", StringComparison.OrdinalIgnoreCase);
        }
        var land = tiles?.LandData;
        _waterLand = new bool[land?.Length ?? 0];
        for (int i = 0; i < _waterLand.Length; i++)
            _waterLand[i] = land[i].IsWet && NamedWater(land[i].Name);
    }

    internal static bool IsSeabedFloor(ushort graphic)
    {
        LoadClasses();
        return graphic < _floor.Length && _floor[graphic];
    }

    /// <summary>A Wet static that is water: sea, river, pond, wave. Until tiledata is loaded, any graphic is.</summary>
    internal static bool IsWaterStatic(ushort graphic)
    {
        LoadClasses();
        return _waterStatic.Length == 0 || graphic < _waterStatic.Length && _waterStatic[graphic];
    }

    internal static bool IsWaterLand(ushort graphic)
    {
        LoadClasses();
        return _waterLand.Length == 0 || graphic < _waterLand.Length && _waterLand[graphic];
    }

    internal static bool IsWaterfall(ushort graphic)
    {
        LoadClasses();
        return graphic < _fallsStatic.Length && _fallsStatic[graphic];
    }

    internal static Vector2 SurfacePoint(int x, int y, float bx, float by)
        => new(x + (bx + by - 22f) / 44f, y + (by - bx + 22f) / 44f);

    /// <summary>
    /// After Profile.WaterStyle changes: Wet land is baked into the chunk
    /// meshes with or without the bit, so every loaded mesh rebuilds.
    /// </summary>
    public static void Changed(World world)
    {
        _mask.Invalidate();
        if (world?.Map == null)
        {
            return;
        }

        foreach (var chunk in world.Map.GetUsedChunks())
        {
            if (chunk?.Mesh != null)
            {
                chunk.Mesh.IsDirty = true;
            }
        }
    }

    /// <summary>
    /// Once per world draw, before any tile is drawn. Binds the style when it
    /// changes, keeps the mask around the player and maps the world target's
    /// pixels back to world pixels: <paramref name="view"/> is the batcher's
    /// view transform and <paramref name="offsetX"/>/<paramref name="offsetY"/>
    /// the offset UpdateRealScreenPosition subtracts.
    /// </summary>
    public static void PrepareFrame(World world, UltimaBatcher2D batcher, Transform2D view, int offsetX, int offsetY)
    {
        IWaterStyle style = Resolve(ProfileManager.CurrentProfile);
        _styled = style != null;
#if GUO_LABS
        batcher.SetWaterUniform("water_harbor", GUO.Labs.HarborWater.HullPose.Enabled);
        bool harborPose = GUO.Labs.HarborWater.HullPose.Enabled && style is LightingWaterStyle && RipplesEnabled(ProfileManager.CurrentProfile);
        if (!harborPose) GUO.Labs.HarborWater.HullPose.Finish();
        batcher.SetWaterUniform("water_harbor_swell", harborPose);
#endif
        if (!_boundOnce || style != _bound)
        {
            // Whatever changed the profile (Options, the editor, a probe),
            // the meshes baked under the old style rebuild here.
            if (_boundOnce)
            {
                Changed(world);
            }
            _boundOnce = true;
            ClearLightTarget(batcher);
            _bound = style;
            if (style == null)
            {
                batcher.SetWaterUniform("water_model", 0);
                _ripples.Reset();
                _ripplesEnabled = false;
                _lastTicks = 0;
                return;
            }
            style.Bind((name, value) =>
            {
                if (name == "water_params2") _styleParams2 = value.AsVector4();
                if (name == "water_params") _styleParams = value.AsVector4();
                batcher.SetWaterUniform(name, value);
            });
            style.BindRipples(_ripples);
            _ripples.Reset();
            batcher.SetWaterUniform("water_debug", int.TryParse(System.Environment.GetEnvironmentVariable("GUO_WATER_DEBUG"), out int debug) ? debug : 0);
            _mask.Invalidate();
        }

        if (style == null)
        {
            if (_ripplesEnabled) _ripples.Reset();
            _ripplesEnabled = false;
            _lastTicks = 0;
            return;
        }

        bool environment = style is LightingWaterStyle;
        batcher.SetWaterUniform("water_environment", environment);
        if (environment)
        {
            if (world != null) SpeedMode.Weather.SpeedModeWeather.Observe(world, ProfileManager.CurrentProfile);
            float daylight = Daylight(world, ProfileManager.CurrentProfile);
            batcher.SetWaterUniform("water_daylight", daylight);
            // Weather.Wind also drives the rain angle. Calm weather still has
            // a gentle swell; storms steepen and advect the same wave field.
            batcher.SetWaterUniform("water_wind", Wind(world, ProfileManager.CurrentProfile));
            batcher.SetWaterUniform("water_storm", Storm(world));
            ClearLightTarget(batcher);
        }

        bool ripplesEnabled = RipplesEnabled(ProfileManager.CurrentProfile);
        var parameters = _styleParams2;
        if (!ripplesEnabled) parameters.W = 0f;
        // The Water panel's tuning, percent of the style's own numbers.
        var tune = ProfileManager.CurrentProfile;
        float Pct(int v) => Math.Clamp(v, 0, 400) / 100f;
        var main = _styleParams;
        if (tune != null)
        {
            main.X *= Pct(tune.WaterTuneSpeed);
            main.Z *= Pct(tune.WaterTuneWave);
            main.W *= Pct(tune.WaterTuneFoam);
            parameters.X *= Pct(tune.WaterTuneGlint);
        }
        bool lowMotion = LowMotion(tune);
        if (lowMotion)
        {
            main.X *= LowMotionSpeed;
            main.Z *= LowMotionWave;
            parameters.X *= LowMotionGlint;
        }
        batcher.SetWaterUniform("water_calm", lowMotion ? 1f : 0f);
        batcher.SetWaterUniform("water_even", StageWater == null ? 1f : 0f);
        float rain = 0f;
        if (environment && ripplesEnabled && world != null)
        {
            rain = RainSurfaceQuery.RainIntensity(world.Weather.CurrentWeather, world.Weather.Count)
                * Math.Min(1f, UoPlusOptions.Density(tune, UoPlusFeature.WaterRipples) / 65f) * (lowMotion ? 0.5f : 1f);
        }
        batcher.SetWaterUniform("water_rain", rain);
        batcher.SetWaterUniform("water_params", main);
        batcher.SetWaterUniform("water_params2", parameters);
        batcher.SetWaterUniform("water_look_tune", tune == null ? Vector3.One
            : new Vector3(Pct(tune.WaterTuneDepth), Pct(tune.WaterTuneShore), Pct(tune.WaterTuneCaustics)));
        if (ripplesEnabled != _ripplesEnabled)
        {
            _ripples.Reset();
            _lastTicks = 0;
            _ripplesEnabled = ripplesEnabled;
        }

        // x strength (0 = off, the shader skips it), y shard daylight for the caustics.
        batcher.SetWaterUniform("water_shallow", new Vector2(ShallowStrength(ProfileManager.CurrentProfile),
            Daylight(world, ProfileManager.CurrentProfile)));
        batcher.SetWaterUniform("water_time", ClockSeconds);
        if (FrozenSeconds is float still) batcher.SetWaterUniform("water_time", still);
        if (CaptureOverrides != null) foreach (var o in CaptureOverrides) batcher.SetWaterUniform(o.Key, o.Value);
#if TOOLS
        if (InEditorPreview) batcher.SetWaterUniform("water_time", EditorSeconds);
        if (InEditorPreview && EditorShallows is { } draft)
        {
            batcher.SetWaterUniform("water_depth_fade", draft.Fade);
            batcher.SetWaterUniform("water_floor_look", draft.Floor);
            batcher.SetWaterUniform("water_wake_look", new Vector2(draft.WakeFoam, 0.33f));
            WaterRipples.WakeTrail = draft.WakeLength;
            _editorShallowsDrawn = true;
        }
        else if (_editorShallowsDrawn)
        {
            // The draft is gone (preview off, or another world): back to what every style draws with.
            BindShallows(batcher.SetWaterUniform);
            WaterRipples.WakeTrail = 1f;
            _editorShallowsDrawn = false;
        }
#endif

        // Canvas-local = inverse(view) * target; world = local + offset, where a
        // cell's centre sits at ((X - Y) * 22, (X + Y) * 22 - 4Z), the space
        // water_cell reads. (The half tile UpdateRealScreenPosition takes off is a
        // sprite's corner, not a pixel's; adding it drew all water a cell off in X.)
        // The view has no rotation or skew, only zoom and translation, so a scale
        // and an offset per axis carry it.
        Transform2D inv = view.AffineInverse();
        batcher.SetWaterUniform(
            "water_target_to_world",
            new Vector4(inv.X.X, inv.Y.Y, inv.Origin.X + offsetX, inv.Origin.Y + offsetY));

        if (world?.Player == null)
        {
            return;
        }

        if (_mask.Update(world, world.Player.X, world.Player.Y))
        {
            batcher.SetWaterUniform("water_mask", _mask.Texture);
            batcher.SetWaterUniform("water_look", _mask.LookTexture);
            batcher.SetWaterUniform("water_bed_clear", StageBedAlpha);
            batcher.SetWaterUniform("water_has_look", System.Environment.GetEnvironmentVariable("GUO_WATER_LOOK") != "0");
            batcher.SetWaterUniform("water_mask_origin", new Vector2(_mask.OriginX, _mask.OriginY));
        }

        // Off means no object scan, stamps or wave simulation; the style still draws.
        if (!ripplesEnabled) return;
        style.BindRipples(_ripples);
        ApplyRippleTuning(_ripples, ProfileManager.CurrentProfile);

        if (world.Map.Index != _lastMap)
        {
            _lastMap = world.Map.Index;
            _ripples.Reset();
        }
        float delta = _lastTicks == 0 ? 0f : Math.Clamp((Time.Ticks - _lastTicks) / 1000f, 0f, 0.25f);
        _lastTicks = Time.Ticks;
#if TOOLS
        if (InEditorPreview && EditorPaused) return;
#endif
        if (_ripples.Update(world, _mask, delta))
        {
            batcher.SetWaterUniform("water_ripples", _ripples.Texture);
            batcher.SetWaterUniform("water_ripples_origin", new Vector2(_ripples.OriginX, _ripples.OriginY));
        }
    }

    /// <summary>
    /// The player's numbers on the style's ripple settings (already bound): the ripple density is
    /// the ambient disturbances, the wake strength is the boats, and low motion calms both.
    /// </summary>
    internal static void ApplyRippleTuning(WaterRipples ripples, Profile profile)
    {
        float authored = ripples.Strength;
        float calm = LowMotion(profile) ? LowMotionRipple : 1f;
        ripples.Strength = authored * calm * UoPlusOptions.Density(profile, UoPlusFeature.WaterRipples) / 100f;
        ripples.WakeAmount = Math.Clamp(profile?.WaterTuneWake ?? 100, 0, 200) / 100f;
        ripples.WakeHeight = authored * calm * WaterRipples.AuthoredWakeShare * ripples.WakeAmount;
    }

    /// <summary>The ripple field, for probes (stamps, steps, cost).</summary>
    internal static WaterRipples Ripples => _ripples;

    /// <summary>For the probe: how long the last mask rebuild took, and how many.</summary>
    public static (double Ms, int Rebuilds) MaskStats => (_mask.LastBuildMs, _mask.Rebuilds);
}

/// <summary>
/// Which cells around the player hold water, and at what height, as a
/// 256 x 256 ring texture in world cells (uo_water.gdshaderinc, THE MASK).
/// Rebuilt when the player has moved a few cells or the loaded chunks change,
/// never every frame.
/// </summary>
/// <remarks>
/// 256 cells, not 128: a 3840-wide view at zoom 1 reaches 67 cells from the
/// player. A cell outside the window is unknown, so the coast it belongs to
/// has to sit inside the window. The long shore distance (A) needs its reach
/// (LongCap) inside the window on every side as well.
/// </remarks>
internal sealed class WaterMask
{
    public const int Size = 256;
    /// <summary>The black land tile that fills a facet past its playable area (tiledata NoName, art all black).</summary>
    private const ushort VoidLand = 0x244;
    private const int Recentre = 8;

    private readonly byte[] _pixels = new byte[Size * Size * 4];
    // THE LOOK MAP (uo_water.gdshaderinc, water_look): per cell, R the water's depth over its bed
    // and G the rounded shore distance. Data, not art, so the shader may filter it.
    private readonly byte[] _look = new byte[Size * Size * 3];
    private readonly short[] _fallsTopZ = new short[Size * Size]; // ring order: top z of waterfall static, NoBed when none
    private readonly short[] _bed = new short[Size * Size];       // ring order: the bed's z under a wet cell, NoBed when it has none
    private readonly ushort[] _chamfer = new ushort[Size * Size]; // window order: shore distance in thirds of a cell
    private readonly float[] _depth = new float[Size * Size];     // window order
    private readonly float[] _blur = new float[Size * Size];
    private const short NoBed = short.MinValue;
    private Image _lookImage;
    private ImageTexture _lookTexture;
    public Texture2D LookTexture => _lookTexture;
    private Image _image;
    private ImageTexture _texture;
    private int _centreX = -100_000, _centreY = -100_000, _map = -1;
    private int _signature, _boundsW, _boundsH;
    private bool _signatureValid;
    private long _nextCount;

    public int OriginX { get; private set; }
    public int OriginY { get; private set; }
    public double LastBuildMs { get; private set; }
    public int Rebuilds { get; private set; }
    public Texture2D Texture => _texture;

    /// <summary>Whether the last build saw water at a cell, and its height. False for unknown, dry, and outside the window. Open sea counts as water at z -5.</summary>
    public bool WaterAt(int x, int y, out int z)
    {
        z = 0;
        if (_texture == null || x < OriginX || y < OriginY || x >= OriginX + Size || y >= OriginY + Size)
        {
            return false;
        }
        int at = Index(x, y);
        if (IsUnknown(at) || _pixels[at] == 0)
        {
            return false;
        }
        z = _pixels[at + 1] - 128;
        return true;
    }

    /// <summary>Shore distance cap, in cells (mask B = distance / cap).</summary>
    public const int ShoreCap = 5;

    /// <summary>
    /// The long shore distance's cap, in cells. Mask A holds 255 - (distance * 8 + post * 4):
    /// distance 0 dry, 1..LongCap wet; post 1 when a submerged dock post stands in the cell. So a
    /// mask written before this channel existed (A 255, or 128 for a post) reads as distance 0.
    /// </summary>
    public const int LongCap = 30;
    private readonly byte[] _far = new byte[Size * Size];

    /// <summary>
    /// A: Chebyshev distance of each wet cell to the nearest dry one, by the usual two sweeps
    /// (each cell takes its eight neighbours' least + 1). Unknown cells are not dry and do not
    /// carry a distance; the shader treats the outside of the window the same way.
    /// </summary>
    private void LongDistance()
    {
        const int M = Size - 1;
        byte[] d = _far;
        for (int y = 0; y < Size; y++)
        {
            int ry = ((OriginY + y) & M) * Size;
            for (int x = 0; x < Size; x++)
            {
                int at = ry + ((OriginX + x) & M);
                int px = at * 4;
                // Unknown stays out of the distance field. Dry is 0. Water and open sea start far.
                d[y * Size + x] = IsUnknown(px) ? (byte)255
                    : _pixels[px] == 0 ? (byte)0 : (byte)LongCap;
            }
        }
        for (int y = 0; y < Size; y++)
        {
            for (int x = 0; x < Size; x++)
            {
                int i = y * Size + x;
                int v = d[i];
                if (v == 0 || v == 255) continue;
                if (x > 0 && d[i - 1] != 255) v = Math.Min(v, d[i - 1] + 1);
                if (y > 0)
                {
                    if (d[i - Size] != 255) v = Math.Min(v, d[i - Size] + 1);
                    if (x > 0 && d[i - Size - 1] != 255) v = Math.Min(v, d[i - Size - 1] + 1);
                    if (x < M && d[i - Size + 1] != 255) v = Math.Min(v, d[i - Size + 1] + 1);
                }
                d[i] = (byte)v;
            }
        }
        for (int y = Size - 1; y >= 0; y--)
        {
            int ry = ((OriginY + y) & M) * Size;
            for (int x = Size - 1; x >= 0; x--)
            {
                int i = y * Size + x;
                int v = d[i];
                if (v == 255) continue;
                if (v != 0)
                {
                    if (x < M && d[i + 1] != 255) v = Math.Min(v, d[i + 1] + 1);
                    if (y < M)
                    {
                        if (d[i + Size] != 255) v = Math.Min(v, d[i + Size] + 1);
                        if (x < M && d[i + Size + 1] != 255) v = Math.Min(v, d[i + Size + 1] + 1);
                        if (x > 0 && d[i + Size - 1] != 255) v = Math.Min(v, d[i + Size - 1] + 1);
                    }
                    d[i] = (byte)v;
                }
                int at = (ry + ((OriginX + x) & M)) * 4 + 3;
                // _pixels A holds only the post flag (4) until here.
                _pixels[at] = (byte)(255 - (v * 8 + (_pixels[at] & 4)));
            }
        }
    }

    /// <summary>For the probe: the long shore distance at a cell, in cells; LongCap outside the window.</summary>
    internal int ShoreDistanceAt(int x, int y)
    {
        if (_texture == null || x < OriginX || y < OriginY || x >= OriginX + Size || y >= OriginY + Size) return LongCap;
        int at = Index(x, y);
        if (IsUnknown(at)) return LongCap;
        return (255 - _pixels[at + 3]) >> 3;
    }

    /// <summary>
    /// B channel: for a wet cell, the distance in cells to the nearest dry
    /// cell found along the eight directions (capped at ShoreCap), scaled to
    /// 0..255; 0 for dry. Unknown is not dry and does not carry shallows.
    /// </summary>
    private void ShoreDistance()
    {
        // The mask is a ring: walk world cells inside the window, wrap at lookup.
        for (int y = 0; y < Size; y++)
        {
            for (int x = 0; x < Size; x++)
            {
                int at = ((((OriginY + y) & (Size - 1)) * Size) + ((OriginX + x) & (Size - 1))) * 4;
                if (IsUnknown(at)) { _pixels[at + 2] = 255; continue; }
                if (_pixels[at] == 0) { _pixels[at + 2] = 0; continue; }
                // No dry cell within ShoreCap in any direction (the long distance, already known):
                // none along the eight rays either. Most of a sea skips the walk.
                if (_far[y * Size + x] >= ShoreCap) { _pixels[at + 2] = 255; continue; }
                int best = ShoreCap;
                for (int dy = -1; dy <= 1 && best > 1; dy++)
                {
                    for (int dx = -1; dx <= 1 && best > 1; dx++)
                    {
                        if (dx == 0 && dy == 0) continue;
                        for (int s = 1; s < best; s++)
                        {
                            int nx = x + dx * s, ny = y + dy * s;
                            if (nx < 0 || ny < 0 || nx >= Size || ny >= Size) break;
                            int n = ((((OriginY + ny) & (Size - 1)) * Size) + ((OriginX + nx) & (Size - 1))) * 4;
                            if (IsUnknown(n)) break;
                            if (_pixels[n] == 0) { best = s; break; }
                        }
                    }
                }
                _pixels[at + 2] = (byte)(best * 255 / ShoreCap);
            }
        }
    }

    public void Invalidate()
    {
        _signatureValid = false;
        _nextCount = 0;
    }

    /// <summary>Rebuilds when needed; true when the texture or origin changed.</summary>
    public bool Update(World world, int x, int y)
    {
        // The loaded-chunk walk is four times a second: soon enough to see ground arrive.
        if (_texture != null && Time.Ticks < _nextCount && !Stale(x, y, world.Map.Index, _boundsW, _boundsH, _signature))
        {
            return false;
        }
        _nextCount = Time.Ticks + 250;

        int mapW = 0, mapH = 0;
        var maps = Client.Game?.UO?.FileManager?.Maps;
        int mapIndex = world.Map.Index;
        if (maps != null && mapIndex >= 0 && mapIndex < maps.MapsDefaultSize.GetLength(0))
        {
            mapW = maps.MapsDefaultSize[mapIndex, 0];
            mapH = maps.MapsDefaultSize[mapIndex, 1];
        }
        int signature = Signature(world);
        if (!Stale(x, y, mapIndex, mapW, mapH, signature))
        {
            return false;
        }

        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        Begin(x, y, mapIndex, mapW, mapH, signature);

        foreach (var chunk in world.Map.GetUsedChunks())
        {
            if (chunk == null)
            {
                continue;
            }

            for (int cx = 0; cx < 8; cx++)
            {
                for (int cy = 0; cy < 8; cy++)
                {
                    int wx = (chunk.X << 3) + cx;
                    int wy = (chunk.Y << 3) + cy;
                    if (wx < OriginX || wy < OriginY || wx >= OriginX + Size || wy >= OriginY + Size)
                    {
                        continue;
                    }

                    int at = Index(wx, wy);
                    if (OutsideMap(wx, wy))
                    {
                        WriteSea(at);
                        continue;
                    }

                    bool wet = false;
                    int z = int.MinValue;
                    int dryZ = int.MinValue;
                    int postBase = int.MinValue;
                    bool drawnDry = false;
                    int landZ = int.MinValue;
                    short fallsTopZ = NoBed;
                    for (GameObject o = chunk.GetHeadObject(cx, cy); o != null; o = o.TNext)
                    {
                        // A bed is dry land under the surface. Water stacked on water (Trinsic bay) has none.
                        if (o is Land ground && !ground.TileData.IsWet) landZ = ground.Z;
                        if (o is Static st)
                        {
                            // A waterfall churns the lower water under it and is not itself a shore.
                            if (WaterRender.IsWaterfall(st.Graphic))
                            {
                                short top = (short)Math.Clamp(st.Z + Math.Max((int)st.ItemData.Height, 1), short.MinValue + 1, short.MaxValue);
                                if (top > fallsTopZ) fallsTopZ = top;
                                continue;
                            }
                            // Blood, a stain, a trough: Wet, not water, and not a shore either.
                            if (st.ItemData.IsWet && !WaterRender.IsWaterStatic(st.Graphic)) continue;
                        }
                        bool w = o switch
                        {
                            Land land => land.TileData.IsWet && WaterRender.IsWaterLand(land.Graphic),
                            Static s => s.ItemData.IsWet,
                            _ => false
                        };
                        if (w)
                        {
                            wet = true;
                            z = Math.Max(z, o.Z);
                        }
                        else if (o is Land voidLand && (voidLand.Graphic <= 2 || voidLand.Graphic == VoidLand))
                        {
                            // Undrawn land and the black void tile are the blank past a facet's content, not a beach:
                            // Felucca's sea ends at x 5120 against a wall of 0x244, and surf was drawn along it.
                        }
                        else if (o is Land || o is Static)
                        {
                            drawnDry = true;
                            dryZ = Math.Max(dryZ, o.Z);
                            // The Britain dock's submerged support is a 10-Z post.
                            // Upper pier caps, planks and cargo never write contact.
                            if (o is Static post && post.Graphic == 0x0738)
                                postBase = Math.Max(postBase, post.Z);
                        }
                    }

                    _fallsTopZ[at >> 2] = fallsTopZ;
                    if (!wet && !drawnDry)
                    {
                        WriteSea(at);
                        continue;
                    }

                    // G is the water's height, or for a dry cell its ground's,
                    // so a style can tell a beach from a cliff.
                    // The bed: land lying under the surface (a staged sea floor, a dug shallow). Open sea is its own land: no bed.
                    _bed[at >> 2] = wet && landZ != int.MinValue && landZ < z ? (short)landZ : NoBed;
                    _pixels[at] = wet ? (byte)255 : (byte)0;
                    _pixels[at + 2] = 0;
                    _pixels[at + 3] = wet && postBase <= z && postBase >= z - 10 ? (byte)4 : (byte)0;
                    _pixels[at + 1] = wet ? (byte)Math.Clamp(z + 128, 0, 255)
                        : dryZ == int.MinValue ? (byte)0 : (byte)Math.Clamp(dryZ + 128, 0, 255);
                }
            }
        }

        Finish(start);
        return true;
    }

    /// <summary>What a probe cell is, without tiledata.</summary>
    internal enum ProbeGround : byte { Wet, Dry, Void }

    internal readonly struct ProbeCell
    {
        public readonly int X, Y, Z;
        public readonly ProbeGround Ground;
        public readonly bool Post;
        public ProbeCell(int x, int y, int z, ProbeGround ground, bool post = false)
        {
            X = x; Y = y; Z = z; Ground = ground; Post = post;
        }
    }

    internal enum MaskKind : byte { Outside, Unknown, Dry, Water }

    /// <summary>
    /// Identity of a loaded chunk set: the count, and the wrapping sum of each chunk's mixed
    /// coordinates. Sum, not XOR, so a pair of changes cannot cancel; the count is folded in so
    /// one arrival and one departure at equal hashes still differ. MixChunk is never 0.
    /// </summary>
    internal struct ChunkSet
    {
        private int _count, _sum;

        public void Add(int x, int y)
        {
            _count++;
            _sum = unchecked(_sum + MixChunk(x, y));
        }

        public readonly int Signature => unchecked(_sum ^ (_count * (int)0x9E3779B1u));
    }

    /// <summary>Signature of the chunk set Update would see for this world.</summary>
    private static int Signature(World world)
    {
        var set = default(ChunkSet);
        foreach (var chunk in world.Map.GetUsedChunks())
        {
            if (chunk != null) set.Add(chunk.X, chunk.Y);
        }
        return set.Signature;
    }

    /// <summary>Signature of a chunk set given by coordinates, as Update computes it.</summary>
    internal static int ChunkSignature(System.Collections.Generic.IEnumerable<(int X, int Y)> chunks)
    {
        var set = default(ChunkSet);
        if (chunks != null)
        {
            foreach (var c in chunks) set.Add(c.X, c.Y);
        }
        return set.Signature;
    }

    /// <summary>
    /// The one rebuild decision, used by Update and by RebuildProbe: a rebuild is due when there
    /// is no texture yet, the player moved past the recentre distance, the map changed or its
    /// size is different, or the loaded-chunk signature differs from the one last built.
    /// </summary>
    private bool Stale(int x, int y, int mapIndex, int mapW, int mapH, int signature)
    {
        bool moved = Math.Abs(x - _centreX) >= Recentre || Math.Abs(y - _centreY) >= Recentre;
        return _texture == null || !_signatureValid || moved || signature != _signature
            || mapIndex != _map || mapW != _boundsW || mapH != _boundsH;
    }

    /// <summary>
    /// The same rebuild Update runs, fed synthetic cells and a chunk set. The decision is
    /// Stale, shared with Update. A listed cell past the map is open sea; an unlisted in-bounds
    /// cell stays unknown.
    /// </summary>
    internal bool RebuildProbe(int x, int y, int mapW, int mapH, System.Collections.Generic.IEnumerable<(int X, int Y)> chunks, ProbeCell[] cells)
    {
        int signature = ChunkSignature(chunks);
        if (!Stale(x, y, 0, mapW, mapH, signature))
            return false;
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        Begin(x, y, 0, mapW, mapH, signature);
        if (cells != null)
        {
            foreach (var c in cells)
            {
                if (c.X < OriginX || c.Y < OriginY || c.X >= OriginX + Size || c.Y >= OriginY + Size)
                    continue;
                int at = Index(c.X, c.Y);
                if (OutsideMap(c.X, c.Y) || c.Ground == ProbeGround.Void)
                {
                    WriteSea(at);
                    continue;
                }
                bool wet = c.Ground == ProbeGround.Wet;
                _pixels[at] = wet ? (byte)255 : (byte)0;
                _pixels[at + 2] = 0;
                _pixels[at + 3] = wet && c.Post ? (byte)4 : (byte)0;
                _pixels[at + 1] = (byte)Math.Clamp(c.Z + 128, 0, 255);
            }
        }
        Finish(start);
        return true;
    }

    internal MaskKind KindAt(int x, int y)
    {
        if (_texture == null || x < OriginX || y < OriginY || x >= OriginX + Size || y >= OriginY + Size)
            return MaskKind.Outside;
        int at = Index(x, y);
        if (IsUnknown(at)) return MaskKind.Unknown;
        return _pixels[at] == 0 ? MaskKind.Dry : MaskKind.Water;
    }

    /// <summary>B channel, 0 on land through 255 in open water.</summary>
    internal int ShoreBandAt(int x, int y)
    {
        if (_texture == null || x < OriginX || y < OriginY || x >= OriginX + Size || y >= OriginY + Size) return 255;
        return _pixels[Index(x, y) + 2];
    }

    private static int MixChunk(int x, int y)
    {
        unchecked
        {
            uint h = (uint)x * 73856093u ^ (uint)y * 19349663u;
            h ^= h >> 16;
            h *= 2246822519u;
            h ^= h >> 13;
            // Never 0: the empty set is 0 and a chunk at the origin must still change the signature.
            return (int)(h | 1u);
        }
    }

    private void Begin(int x, int y, int mapIndex, int mapW, int mapH, int signature)
    {
        _centreX = x;
        _centreY = y;
        _map = mapIndex;
        _boundsW = mapW;
        _boundsH = mapH;
        _signature = signature;
        _signatureValid = true;
        OriginX = x - Size / 2;
        OriginY = y - Size / 2;
        for (int i = 0; i < _pixels.Length; i += 4)
            WriteUnknown(i);
        Array.Fill(_bed, NoBed);
        Array.Fill(_fallsTopZ, NoBed);
        if (mapW <= 0 || mapH <= 0) return;
        for (int row = 0; row < Size; row++)
        {
            for (int col = 0; col < Size; col++)
            {
                int wx = OriginX + col, wy = OriginY + row;
                if (OutsideMap(wx, wy)) WriteSea(Index(wx, wy));
            }
        }
    }

    private bool OutsideMap(int wx, int wy) =>
        _boundsW > 0 && _boundsH > 0 && (wx < 0 || wy < 0 || wx >= _boundsW || wy >= _boundsH);

    private static int Index(int x, int y) => (((y & (Size - 1)) * Size) + (x & (Size - 1))) * 4;

    // R 0, B 255, A 0. Distance encoding never writes A 0, so this survives both passes.
    private bool IsUnknown(int at) => _pixels[at] == 0 && _pixels[at + 2] == 255 && _pixels[at + 3] == 0;

    private void WriteUnknown(int at)
    {
        _pixels[at] = 0;
        _pixels[at + 1] = 0;
        _pixels[at + 2] = 255;
        _pixels[at + 3] = 0;
    }

    private void WriteSea(int at)
    {
        _pixels[at] = 255;
        _pixels[at + 1] = 123;
        _pixels[at + 2] = 255;
        _pixels[at + 3] = 0;
    }

    /// <summary>
    /// The look map. G: distance to the nearest dry cell by a 3-4 chamfer (rounded contours, where
    /// the Chebyshev distance of mask A draws squares), in eighths of a cell, capped at 255.
    /// R: the water's depth over its bed in quarter z units (up to 62 z), smoothed over three cells so
    /// a bed that stops along a tile edge fades instead of stepping. A cell with no bed (open sea,
    /// whose land is the surface) takes a depth that grows with the shore distance. Dry is 0 and 0.
    /// </summary>
    private void BuildLook()
    {
        const int M = Size - 1;
        const ushort Far = 60000;
        ushort[] d = _chamfer;
        for (int y = 0; y < Size; y++)
        {
            int ry = ((OriginY + y) & M) * Size;
            for (int x = 0; x < Size; x++)
            {
                int at = (ry + ((OriginX + x) & M)) * 4;
                // Dry is R 0 with a legal distance in A. Unknown (A 0) is not a shore.
                d[y * Size + x] = _pixels[at] == 0 && _pixels[at + 3] != 0 ? (ushort)0 : Far;
            }
        }
        for (int y = 0; y < Size; y++)
        {
            for (int x = 0; x < Size; x++)
            {
                int i = y * Size + x;
                int v = d[i];
                if (v == 0) continue;
                if (x > 0) v = Math.Min(v, d[i - 1] + 3);
                if (y > 0)
                {
                    v = Math.Min(v, d[i - Size] + 3);
                    if (x > 0) v = Math.Min(v, d[i - Size - 1] + 4);
                    if (x < M) v = Math.Min(v, d[i - Size + 1] + 4);
                }
                d[i] = (ushort)v;
            }
        }
        for (int y = Size - 1; y >= 0; y--)
        {
            int ry = ((OriginY + y) & M) * Size;
            for (int x = Size - 1; x >= 0; x--)
            {
                int i = y * Size + x;
                int v = d[i];
                if (v != 0)
                {
                    if (x < M) v = Math.Min(v, d[i + 1] + 3);
                    if (y < M)
                    {
                        v = Math.Min(v, d[i + Size] + 3);
                        if (x < M) v = Math.Min(v, d[i + Size + 1] + 4);
                        if (x > 0) v = Math.Min(v, d[i + Size - 1] + 4);
                    }
                    d[i] = (ushort)v;
                }
                int ring = ry + ((OriginX + x) & M);
                float cells = v / 3f;
                float depth;
                if (v == 0)
                {
                    depth = 0f;
                }
                else if (_pixels[ring * 4] != 0 && _bed[ring] != NoBed)
                {
                    depth = Math.Clamp(_pixels[ring * 4 + 1] - 128 - _bed[ring], 1, 62);
                }
                else
                {
                    depth = Math.Clamp(3f + cells * 4f, 3f, 62f);
                }
                _depth[i] = depth;
                _look[ring * 3 + 1] = (byte)Math.Min(255, v * 8 / 3);
            }
        }
        // Box blur, radius 3, rows then columns; the window edge repeats its last cell.
        const int R = 3;
        for (int y = 0; y < Size; y++)
        {
            int row = y * Size;
            float sum = 0f;
            for (int k = -R; k <= R; k++) sum += _depth[row + Math.Clamp(k, 0, M)];
            for (int x = 0; x < Size; x++)
            {
                _blur[row + x] = sum;
                sum += _depth[row + Math.Min(x + R + 1, M)] - _depth[row + Math.Max(x - R, 0)];
            }
        }
        const float Norm = 1f / ((2 * R + 1) * (2 * R + 1));
        for (int x = 0; x < Size; x++)
        {
            float sum = 0f;
            for (int k = -R; k <= R; k++) sum += _blur[Math.Clamp(k, 0, M) * Size + x];
            for (int y = 0; y < Size; y++)
            {
                int ring = ((OriginY + y) & M) * Size + ((OriginX + x) & M);
                _look[ring * 3] = d[y * Size + x] == 0 ? (byte)0 : (byte)Math.Clamp(sum * Norm * 4f, 1f, 255f);
                sum += _blur[Math.Min(y + R + 1, M) * Size + x] - _blur[Math.Max(y - R, 0) * Size + x];
            }
        }
        // B: waterfall plunge-pool churn. Only water strictly below a waterfall static's top z
        // receives churn, so the calm upper lake above the lip stays clear while the pool below boils.
        Array.Clear(_depth);
        for (int y = 0; y < Size; y++)
        {
            int ry = ((OriginY + y) & M) * Size;
            for (int x = 0; x < Size; x++)
            {
                short topZ = _fallsTopZ[ry + ((OriginX + x) & M)];
                if (topZ == NoBed) continue;
                int y0 = Math.Max(0, y - R), y1 = Math.Min(M, y + R);
                int x0 = Math.Max(0, x - R), x1 = Math.Min(M, x + R);
                for (int ny = y0; ny <= y1; ny++)
                {
                    int nry = ((OriginY + ny) & M) * Size;
                    int dy = ny - y;
                    for (int nx = x0; nx <= x1; nx++)
                    {
                        int dx = nx - x;
                        int d2 = dx * dx + dy * dy;
                        if (d2 > 10) continue;
                        int nRing = nry + ((OriginX + nx) & M);
                        if (_pixels[nRing * 4] == 0) continue;
                        int surfZ = _pixels[nRing * 4 + 1] - 128;
                        if (surfZ >= topZ) continue;
                        float w = MathF.Max(0f, 1f - MathF.Sqrt(d2) / 3.4f);
                        _depth[ny * Size + nx] += w;
                    }
                }
            }
        }
        for (int y = 0; y < Size; y++)
        {
            int ry = ((OriginY + y) & M) * Size;
            int row = y * Size;
            for (int x = 0; x < Size; x++)
            {
                int ring = ry + ((OriginX + x) & M);
                _look[ring * 3 + 2] = (byte)Math.Clamp(_depth[row + x] * 110f, 0f, 255f);
            }
        }
        if (_lookImage == null)
        {
            _lookImage = Image.CreateFromData(Size, Size, false, Image.Format.Rgb8, _look);
            _lookTexture = ImageTexture.CreateFromImage(_lookImage);
        }
        else
        {
            _lookImage.SetData(Size, Size, false, Image.Format.Rgb8, _look);
            _lookTexture.Update(_lookImage);
        }
    }

    private void Finish(long start)
    {
        LongDistance();
        ShoreDistance();
        BuildLook();
        if (_image == null)
        {
            _image = Image.CreateFromData(Size, Size, false, Image.Format.Rgba8, _pixels);
            _texture = ImageTexture.CreateFromImage(_image);
        }
        else
        {
            _image.SetData(Size, Size, false, Image.Format.Rgba8, _pixels);
            _texture.Update(_image);
        }
        Rebuilds++;
        LastBuildMs = (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
    }
}
