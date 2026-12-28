// SPDX-License-Identifier: BSD-2-Clause
// PORT DEVIATION (GUO): ADR-0061 feedback reports. Upstream has no equivalent;
// with Profile.FeedbackReports off (the default) nothing here runs.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Godot;
using GUO.Configuration;
using GUO.Game;
using GUO.Game.GameObjects;
using GUO.Game.Managers;
using GUO.Game.Scenes;
using GUO.Game.UI.Gumps;
using GUO.Game.Data;
using GUO.Utility.Logging;

namespace GUO.UI.Feedback;

/// <summary>
/// One feedback report: the frame as it was when the player pressed the key,
/// the game state that explains it, and the player's note and category.
/// Written as one folder (shot.png + report.json) in the fleet feedback format org.feedback.v1, data_formats section 61.
/// </summary>
internal sealed class FeedbackReport
{
    internal const string Schema = "org.feedback.v1";
    internal const string ImageName = "shot.png";
    internal static readonly string[] Categories = { "bug", "art", "idea" };
    internal const int NearbyRadius = 6;
    internal const int StaticRadius = 2;
    internal const int MaxNearby = 64;
    internal const int LogLines = 40;

    internal DateTimeOffset Created { get; private set; }
    internal Image Frame { get; private set; }
    internal string Category { get; set; } = "bug";
    internal string Notes { get; set; } = "";
    private byte[] _context;

    /// <summary>The project key written into each report: GUO_FEEDBACK_PROJECT, else "guo".</summary>
    internal static string Project => Env("GUO_FEEDBACK_PROJECT", "guo");

    /// <summary>Who filed it: GUO_FEEDBACK_SOURCE, else "guo-client" (a fork sets e.g. "eras-client").</summary>
    internal static string Source => Env("GUO_FEEDBACK_SOURCE", "guo-client");

    private static string Env(string name, string fallback)
    {
        string v = System.Environment.GetEnvironmentVariable(name);
        return string.IsNullOrWhiteSpace(v) ? fallback : v.Trim();
    }

    /// <summary>The folder reports go to: GUO_FEEDBACK_DIR (one project's inbox folder), else Data/Client/Reports beside Screenshots.</summary>
    internal static string RootDirectory
    {
        get
        {
            string env = System.Environment.GetEnvironmentVariable("GUO_FEEDBACK_DIR");
            if (!string.IsNullOrWhiteSpace(env)) return env;
            return Path.Combine(CUOEnviroment.ExecutablePath, "Data", "Client", "Reports");
        }
    }

    internal static bool Enabled => ProfileManager.CurrentProfile?.FeedbackReports == true;

    /// <summary>The capture key: Ctrl+PrintScreen with reports on. Plain PrintScreen stays upstream's screenshot.</summary>
    internal static bool TryBegin(World world)
    {
        if (!Enabled || world == null || !world.InGame || world.Player == null) return false;
        if (UIManager.GetGump<FeedbackReportGump>() != null) return true;
        var report = Capture(world);
        UIManager.Add(new FeedbackReportGump(world, report));
        return true;
    }

    /// <summary>Freezes the frame and the context now, before the report gump draws over it.</summary>
    internal static FeedbackReport Capture(World world)
    {
        var report = new FeedbackReport { Created = DateTimeOffset.Now };
        try { report.Frame = Client.Game.GetViewport().GetTexture().GetImage(); }
        catch (Exception ex) { Log.Warn("feedback report: no frame: " + ex.Message); }
        report._context = BuildContext(world);
        return report;
    }

    /// <summary>Writes the folder; returns its path. The JSON is complete before the folder is visible.</summary>
    internal string Save()
    {
        string category = Array.IndexOf(Categories, Category) >= 0 ? Category : "bug";
        string root = RootDirectory;
        Directory.CreateDirectory(root);
        string first = (Notes ?? "").Replace("\r", "").Split('\n')[0];
        string name = $"{Created:yyyyMMdd-HHmmss}-{Slug(first.Trim().Length > 0 ? first : category)}";
        string folder = Path.Combine(root, name);
        for (int n = 2; Directory.Exists(folder); n++) folder = Path.Combine(root, $"{name}-{n}");
        string staging = folder + ".partial";
        Directory.CreateDirectory(staging);
        bool shot = false;
        if (Frame != null && !Frame.IsEmpty())
            shot = Frame.SavePng(Path.Combine(staging, ImageName)) == Error.Ok;
        File.WriteAllBytes(Path.Combine(staging, "report.json"), Compose(category, shot ? ImageName : null));
        Directory.Move(staging, folder);
        return folder;
    }

    /// <summary>The fleet tool's slug: lower case, runs of anything but a-z0-9 become "-", at most 40 characters.</summary>
    internal static string Slug(string text)
    {
        var sb = new StringBuilder();
        bool dash = false;
        foreach (char ch in (text ?? "").ToLowerInvariant())
        {
            if ((ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9')) { sb.Append(ch); dash = false; }
            else if (!dash) { sb.Append('-'); dash = true; }
        }
        string s = sb.ToString().Trim('-');
        if (s.Length > 40) s = s[..40];
        s = s.TrimEnd('-');
        return s.Length == 0 ? "capture" : s;
    }

    private byte[] Compose(string category, string image)
    {
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            string created = Created.ToString("yyyy-MM-ddTHH:mm:sszzz", System.Globalization.CultureInfo.InvariantCulture);
            w.WriteString("schema", Schema);
            w.WriteString("project", Project);
            w.WriteString("category", category);
            w.WriteString("notes", Notes ?? "");
            w.WriteString("created", created);
            w.WriteString("source", Source);
            if (image != null) w.WriteString("image", image); else w.WriteNull("image");
            w.WritePropertyName("context");
            w.WriteRawValue(_context ?? Encoding.UTF8.GetBytes("{}"), skipInputValidation: false);
            w.WriteString("status", "new");
            w.WriteStartArray("history");
            w.WriteStartObject();
            w.WriteString("at", created); w.WriteString("by", Source); w.WriteString("status", "new");
            w.WriteEndObject();
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return buffer.ToArray();
    }

    private static byte[] BuildContext(World world)
    {
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("window_title", Client.Game.GetWindow()?.Title ?? "");
            var screen = DisplayServer.ScreenGetSize(DisplayServer.WindowGetCurrentScreen());
            w.WriteStartArray("screen_size"); w.WriteNumberValue(screen.X); w.WriteNumberValue(screen.Y); w.WriteEndArray();
            Safe(w, "client", s => WriteBuild(s));
            Safe(w, "world", s => WritePlayer(world, s));
            Safe(w, "view", s => WriteView(s));
            Safe(w, "lighting", s => WriteLighting(world, s));
            Safe(w, "nearby", s => WriteNearby(world, s, objects: true));
            Safe(w, "nearby_tiles", s => WriteNearby(world, s, objects: false));
            Safe(w, "open_gumps", s => WriteGumps(s));
            Safe(w, "log_tail", s => WriteLogTail(s));
            w.WriteEndObject();
        }
        return buffer.ToArray();
    }

    /// <summary>Each section is written on its own; a failing one becomes {"error": ...} and the rest still save.</summary>
    private static void Safe(Utf8JsonWriter w, string name, Action<Utf8JsonWriter> write)
    {
        w.WritePropertyName(name);
        try
        {
            using var section = new MemoryStream();
            using (var s = new Utf8JsonWriter(section)) write(s);
            w.WriteRawValue(section.ToArray(), skipInputValidation: true);
        }
        catch (Exception ex)
        {
            w.WriteStartObject(); w.WriteString("error", ex.GetType().Name + ": " + ex.Message); w.WriteEndObject();
        }
    }

    internal static string AssemblyMetadata(string key) =>
        typeof(FeedbackReport).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == key)?.Value ?? "unknown";

    private static void WriteBuild(Utf8JsonWriter w)
    {
        string commit = AssemblyMetadata("GuoCommit"), branch = AssemblyMetadata("GuoBranch");
        string clientVersion = Client.Game?.UO?.Version.ToString() ?? "";
        var godot = Engine.GetVersionInfo();
        w.WriteStartObject();
        w.WriteString("build", $"GUO {CUOEnviroment.Version} {(OS.IsDebugBuild() ? "debug" : "release")}");
        w.WriteString("guo_version", CUOEnviroment.Version);
        w.WriteString("commit", commit);
        w.WriteString("branch", branch);
        // Typed on purpose: turning a number Variant into text crashes the web build
        // ("function signature mismatch"; godotsharp_variant_as_string returns a small struct by value).
        w.WriteString("godot", $"{(int)godot["major"]}.{(int)godot["minor"]}.{(int)godot["patch"]}-{(string)godot["status"]}");
        w.WriteString("client_version", clientVersion);
        w.WriteString("os", OS.GetName());
        w.WriteString("renderer", RenderingServer.GetCurrentRenderingDriverName());
        w.WriteBoolean("debug_build", OS.IsDebugBuild());
#if GUO_LABS
        w.WriteBoolean("labs_build", true);
#else
        w.WriteBoolean("labs_build", false);
#endif
        w.WriteEndObject();
    }

    private static void WritePlayer(World world, Utf8JsonWriter w)
    {
        var p = world.Player;
        var (hull, deck) = Ship(world);
        w.WriteStartObject();
        w.WriteNumber("serial", p.Serial);
        w.WriteNumber("map", world.MapIndex);
        w.WriteNumber("x", p.X); w.WriteNumber("y", p.Y); w.WriteNumber("z", p.Z);
        int facing = (int)p.Direction & 7;
        w.WriteString("heading", Compass[facing]);
        w.WriteNumber("heading_index", facing);
        if (hull == null) w.WriteNull("ship_serial"); else w.WriteString("ship_serial", Hex(hull.Serial, 8));
        w.WriteNull("region");
        w.WriteBoolean("running", (p.Direction & Direction.Running) != 0);
        w.WriteNumber("graphic", p.Graphic);
        w.WriteBoolean("dead", p.IsDead);
        w.WriteBoolean("hidden", p.IsHidden);
        w.WriteBoolean("war_mode", p.InWarMode);
        if (hull == null) w.WriteNull("ship");
        else
        {
            w.WriteStartObject("ship");
            w.WriteNumber("serial", hull.Serial);
            w.WriteNumber("graphic", hull.Graphic);
            w.WriteNumber("x", hull.X); w.WriteNumber("y", hull.Y); w.WriteNumber("z", hull.Z);
            if (world.BoatMovingManager.TryGetPresentationPose(hull.Serial, out var pose)) w.WriteNumber("facing", (int)pose.Facing);
            if (deck.HasValue)
            {
                w.WriteStartArray("deck_offset");
                w.WriteNumberValue(deck.Value.X); w.WriteNumberValue(deck.Value.Y); w.WriteNumberValue(deck.Value.Z);
                w.WriteEndArray();
            }
            w.WriteEndObject();
        }
        w.WriteEndObject();
    }

    /// <summary>UO's Direction 0-7 (North, Right, East, Down, South, Left, West, Up) as compass points.</summary>
    internal static readonly string[] Compass = { "N", "NE", "E", "SE", "S", "SW", "W", "NW" };

    internal static string Hex(uint value, int digits) => "0x" + value.ToString("X" + digits);

    /// <summary>The boat hull the player is a member of, if any: the hull's own member list says so.</summary>
    private static (Item hull, (int X, int Y, int Z)? deck) Ship(World world)
    {
        var p = world.Player;
        foreach (var item in world.Items.Values)
        {
            if (item == null || item.IsDestroyed || !item.IsMulti || item.Distance > 32) continue;
            if (world.BoatMovingManager.TryGetPresentationMember(item.Serial, p.Serial, out var member))
                return (item, (member.X, member.Y, member.Z));
        }
        return (null, null);
    }

    private static void WriteView(Utf8JsonWriter w)
    {
        var scene = Client.Game.GetScene<GameScene>();
        var window = DisplayServer.WindowGetSize();
        var profile = ProfileManager.CurrentProfile;
        w.WriteStartObject();
        if (scene != null) w.WriteNumber("zoom", Math.Round(scene.Camera.Zoom, 3)); else w.WriteNull("zoom");
        w.WriteString("lighting", profile == null ? "unknown" : profile.LightingSpeedMode ? "enhanced" : "classic");
        w.WriteString("settings_profile", Env("GUO_SETTINGS_PROFILE", "player"));
        w.WriteStartArray("window"); w.WriteNumberValue(window.X); w.WriteNumberValue(window.Y); w.WriteEndArray();
        if (profile != null)
        {
            w.WriteStartArray("game_window");
            w.WriteNumberValue(profile.GameWindowSize.X); w.WriteNumberValue(profile.GameWindowSize.Y);
            w.WriteEndArray();
            w.WriteBoolean("world_overview", profile.ExperimentalWorldOverview);
            w.WriteBoolean("enhanced_hd", profile.EnhancedHD);
            w.WriteString("hd_filter", profile.HdFilter.ToString());
        }
        w.WriteEndObject();
    }

    private static void WriteLighting(World world, Utf8JsonWriter w)
    {
        var profile = ProfileManager.CurrentProfile;
        w.WriteStartObject();
        w.WriteNumber("overall", world.Light.Overall);
        w.WriteNumber("personal", world.Light.Personal);
        w.WriteString("season", world.Season.ToString());
        if (profile != null)
        {
            w.WriteBoolean("speed_mode", profile.LightingSpeedMode);
            w.WriteBoolean("sun_shadows", profile.SpeedModeSunShadows);
            w.WriteNumber("lamp_shadows", profile.SpeedModeLampShadows);
            w.WriteBoolean("weather", profile.SpeedModeWeather);
            w.WriteBoolean("fog", profile.SpeedModeFog);
            w.WriteString("water_style", profile.WaterStyle ?? "");
            w.WriteBoolean("use_custom_light_level", profile.UseCustomLightLevel);
            w.WriteNumber("light_level", profile.LightLevel);
        }
        w.WriteEndObject();
    }

    /// <summary>
    /// objects: mobiles and ground items within NearbyRadius tiles, closest first, at most MaxNearby.
    /// Otherwise: land, statics and multi pieces within StaticRadius tiles. Ids are hex strings, as in the fleet format.
    /// </summary>
    private static void WriteNearby(World world, Utf8JsonWriter w, bool objects)
    {
        var p = world.Player;
        w.WriteStartArray();
        if (objects)
        {
            var entities = new List<(Entity e, bool mobile)>();
            foreach (var m in world.Mobiles.Values)
                if (m != null && !m.IsDestroyed && m.Serial != p.Serial && m.Distance <= NearbyRadius) entities.Add((m, true));
            foreach (var i in world.Items.Values)
                if (i != null && !i.IsDestroyed && i.OnGround && i.Distance <= NearbyRadius) entities.Add((i, false));
            entities.Sort((x, y) => x.e.Distance.CompareTo(y.e.Distance));
            foreach (var (e, mobile) in entities.Take(MaxNearby))
            {
                w.WriteStartObject();
                w.WriteString("serial", Hex(e.Serial, 8));
                w.WriteString("graphic", Hex(e.Graphic, 4));
                w.WriteNumber("x", e.X); w.WriteNumber("y", e.Y); w.WriteNumber("z", e.Z);
                w.WriteString("kind", mobile ? "mobile" : "item");
                if (e.Hue != 0) w.WriteString("hue", Hex(e.Hue, 4));
                w.WriteNumber("distance", e.Distance);
                if (!string.IsNullOrEmpty(e.Name)) w.WriteString("name", e.Name);
                w.WriteEndObject();
            }
        }
        else if (world.Map is { } map)
        {
            for (int dy = -StaticRadius; dy <= StaticRadius; dy++)
            for (int dx = -StaticRadius; dx <= StaticRadius; dx++)
            {
                int x = p.X + dx, y = p.Y + dy;
                if (x < 0 || y < 0) continue;
                for (var o = map.GetTile(x, y, false); o != null; o = o.TNext)
                {
                    string kind = o switch { Land => "land", Static => "static", Multi => "multi", _ => null };
                    if (kind == null) continue;
                    w.WriteStartObject();
                    w.WriteString("kind", kind);
                    w.WriteString("graphic", Hex(o.Graphic, 4));
                    if (o.Hue != 0) w.WriteString("hue", Hex(o.Hue, 4));
                    w.WriteNumber("x", o.X); w.WriteNumber("y", o.Y); w.WriteNumber("z", o.Z);
                    w.WriteEndObject();
                }
            }
        }
        w.WriteEndArray();
    }

    private static void WriteGumps(Utf8JsonWriter w)
    {
        var names = UIManager.Gumps.Where(g => !g.IsDisposed && g.IsVisible && g is not FeedbackReportGump)
            .Select(g => g.GetType().Name).ToList();
        w.WriteStartArray();
        foreach (var n in names) w.WriteStringValue(n);
        w.WriteEndArray();
    }

    /// <summary>The last lines of Godot's own log file (the client log goes there), when file logging is on.</summary>
    private static void WriteLogTail(Utf8JsonWriter w)
    {
        var lines = ReadLogTail(LogLines);
        w.WriteStartArray();
        foreach (var line in lines) w.WriteStringValue(line);
        w.WriteEndArray();
    }

    internal static List<string> ReadLogTail(int count)
    {
        var result = new List<string>();
        string setting = ProjectSettings.GetSetting("debug/file_logging/log_path", "user://logs/godot.log").AsString();
        string path = ProjectSettings.GlobalizePath(setting);
        if (!File.Exists(path)) return result;
        using var stream = new FileStream(path, FileMode.Open, System.IO.FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        const int window = 64 * 1024;
        if (stream.Length > window) stream.Seek(-window, SeekOrigin.End);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var all = reader.ReadToEnd().Replace("\r\n", "\n").Split('\n');
        int start = stream.Length > window ? 1 : 0; // the first line of a window is partial
        var kept = new Queue<string>();
        for (int i = start; i < all.Length; i++)
        {
            if (all[i].Length == 0) continue;
            kept.Enqueue(all[i].Length > 400 ? all[i][..400] : all[i]);
            if (kept.Count > count) kept.Dequeue();
        }
        result.AddRange(kept);
        return result;
    }
}
