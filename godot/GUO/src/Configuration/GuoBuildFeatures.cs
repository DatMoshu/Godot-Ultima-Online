// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Godot;

namespace GUO.Configuration;

/// <summary>
/// Compile-time and export-time optional feature manifest (#3858). Core
/// client, network, classic renderer, fonts and third-party notices are
/// always required and cannot be deselected.
/// </summary>
internal static class GuoBuildFeatures
{
    public const string PresetSchema = "guo/build-preset@1";
    public const string PresetFileName = "guo_build_preset.json";

#if GUO_NO_UOHD
    public const bool Uohd3DIncluded = false;
#else
    public const bool Uohd3DIncluded = true;
#endif

#if GUO_NO_BACKGROUNDS
    public const bool BackgroundsIncluded = false;
#else
    public const bool BackgroundsIncluded = true;
#endif

#if GUO_NO_SCREENSAVERS
    public const bool ScreensaversIncluded = false;
#else
    public const bool ScreensaversIncluded = true;
#endif

#if GUO_NO_POSTFX_PRESETS
    public const bool PostFxPresetsIncluded = false;
#else
    public const bool PostFxPresetsIncluded = true;
#endif

    internal sealed class Preset
    {
        [JsonPropertyName("schema")] public string Schema { get; set; } = PresetSchema;
        [JsonPropertyName("name")] public string Name { get; set; } = "custom";
        [JsonPropertyName("uohd_3d")] public bool Uohd3D { get; set; } = true;
        [JsonPropertyName("backgrounds")] public bool Backgrounds { get; set; } = true;
        [JsonPropertyName("screensavers")] public bool Screensavers { get; set; } = true;
        [JsonPropertyName("postfx_presets")] public bool PostFxPresets { get; set; } = true;

        public Preset Clone() => new()
        {
            Schema = Schema,
            Name = Name,
            Uohd3D = Uohd3D,
            Backgrounds = Backgrounds,
            Screensavers = Screensavers,
            PostFxPresets = PostFxPresets,
        };

        public bool Matches(Preset other) => other != null
            && Uohd3D == other.Uohd3D
            && Backgrounds == other.Backgrounds
            && Screensavers == other.Screensavers
            && PostFxPresets == other.PostFxPresets;
    }

    internal sealed record ComponentInfo(
        string Id,
        string Title,
        string Description,
        bool Required,
        bool CompiledIn,
        long EstimatedBytes,
        Func<Preset, bool> Get,
        Action<Preset, bool> Set);

    private static long MeasureBytes(string resRelativeFolder, long fallbackBytes)
    {
        try
        {
            string abs = ProjectSettings.GlobalizePath("res://" + resRelativeFolder);
            if (Directory.Exists(abs))
            {
                long total = 0;
                foreach (string file in Directory.EnumerateFiles(abs, "*", SearchOption.AllDirectories))
                {
                    if (!file.EndsWith(".import", StringComparison.OrdinalIgnoreCase) && !file.EndsWith(".uid", StringComparison.OrdinalIgnoreCase))
                        total += new FileInfo(file).Length;
                }
                if (total > 0) return total;
            }
        }
        catch (Exception) { }
        return fallbackBytes;
    }

    public static IReadOnlyList<ComponentInfo> OptionalComponents()
    {
        long uohdBytes = MeasureBytes("src/Render/Uohd", 721_800) + MeasureBytes("src/Resources/embedded/uohd", 874_714) + 1_300_000;
        long bgBytes = MeasureBytes("assets/backgrounds", 23_163_822);
        long ssBytes = MeasureBytes("assets/screensavers", 4_471_523);
        long fxBytes = MeasureBytes("postfx", 64_000);

        return new[]
        {
            new ComponentInfo(
                "uohd_3d",
                "Foo's 3D world & SharpGLTF runtime",
                "Opt-in Classic/Isometric/Perspective 3D views, sky dome, lighting, and SharpGLTF loader.",
                Required: false,
                CompiledIn: Uohd3DIncluded,
                EstimatedBytes: uohdBytes,
                p => p.Uohd3D,
                (p, v) => p.Uohd3D = v),
            new ComponentInfo(
                "backgrounds",
                "Login & canvas background gallery",
                "Optional curated backdrop art for Classic/Modern pregame and world canvas.",
                Required: false,
                CompiledIn: BackgroundsIncluded,
                EstimatedBytes: bgBytes,
                p => p.Backgrounds,
                (p, v) => p.Backgrounds = v),
            new ComponentInfo(
                "screensavers",
                "Screensaver loops",
                "Optional .ogv screensaver clips shown while idle.",
                Required: false,
                CompiledIn: ScreensaversIncluded,
                EstimatedBytes: ssBytes,
                p => p.Screensavers,
                (p, v) => p.Screensavers = v),
            new ComponentInfo(
                "postfx_presets",
                "Built-in PostFX presets",
                "Optional curated screen-effect shaders and presets.",
                Required: false,
                CompiledIn: PostFxPresetsIncluded,
                EstimatedBytes: fxBytes,
                p => p.PostFxPresets,
                (p, v) => p.PostFxPresets = v),
        };
    }

    public static Preset CurrentBuild() => new()
    {
        Name = Uohd3DIncluded && BackgroundsIncluded && ScreensaversIncluded && PostFxPresetsIncluded ? "full" : "reduced",
        Uohd3D = Uohd3DIncluded,
        Backgrounds = BackgroundsIncluded,
        Screensavers = ScreensaversIncluded,
        PostFxPresets = PostFxPresetsIncluded,
    };

    public static long SelectedOptionalBytes(Preset preset)
    {
        long total = 0;
        foreach (ComponentInfo c in OptionalComponents())
        {
            if (c.Get(preset)) total += c.EstimatedBytes;
        }
        return total;
    }

    public static string FormatBytes(long bytes)
    {
        long abs = Math.Abs(bytes);
        string sign = bytes < 0 ? "-" : bytes > 0 ? "+" : "";
        if (abs < 1024) return $"{sign}{abs} B";
        if (abs < 1024 * 1024) return $"{sign}{abs / 1024.0:F1} KB";
        return $"{sign}{abs / 1048576.0:F1} MB";
    }

    public static string SavePreset(string folder, Preset preset)
    {
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, PresetFileName);
        preset.Schema = PresetSchema;
        preset.Name = preset.Uohd3D && preset.Backgrounds && preset.Screensavers && preset.PostFxPresets ? "3d-enabled" : "reduced";
        string json = JsonSerializer.Serialize(preset, new JsonSerializerOptions { WriteIndented = true });
        GUO.Workspace.Workspace.WriteAtomic(path, json + "\n");
        return path;
    }
}
