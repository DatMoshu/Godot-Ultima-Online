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
/// Written as one folder (screenshot.png + report.json), data_formats section 61.
/// </summary>
internal sealed class FeedbackReport
{
    internal const string Schema = "guo/feedback-report@1";
    internal static readonly string[] Categories = { "bug", "art", "idea" };
    internal const int NearbyRadius = 6;
    internal const int StaticRadius = 2;
    internal const int MaxNearby = 64;
    internal const int LogLines = 40;

    internal DateTime CreatedUtc { get; private set; }
    internal Image Frame { get; private set; }
    internal string Category { get; set; } = "bug";
    internal string Notes { get; set; } = "";
    private byte[] _context;

    /// <summary>The folder reports go to: GUO_FEEDBACK_DIR, else Data/Client/Reports beside Screenshots.</summary>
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
        var report = new FeedbackReport { CreatedUtc = DateTime.UtcNow };
        try { report.Frame = Client.Game.GetViewport().GetTexture().GetImage(); }
        catch (Exception ex) { Log.Warn("feedback report: no frame: " + ex.Message); }
        report._context = BuildContext(world, report.CreatedUtc);
        return report;
    }

    /// <summary>Writes the folder; returns its path. The JSON is complete before the folder is visible.</summary>
    internal string Save()
    {
        string category = Array.IndexOf(Categories, Category) >= 0 ? Category : "bug";
        string root = RootDirectory;
        Directory.CreateDirectory(root);
        string name = $"{CreatedUtc:yyyyMMdd-HHmmss}_{category}";
        string folder = Path.Combine(root, name);
        for (int n = 2; Directory.Exists(folder); n++) folder = Path.Combine(root, $"{name}_{n}");
        string staging = folder + ".partial";
        Directory.CreateDirectory(staging);
        bool shot = false;
        if (Frame != null && !Frame.IsEmpty())
            shot = Frame.SavePng(Path.Combine(staging, "screenshot.png")) == Error.Ok;
        File.WriteAllBytes(Path.Combine(staging, "report.json"), Compose(category, shot ? "screenshot.png" : null));
        Directory.Move(staging, folder);
        return folder;
    }

    private byte[] Compose(string category, string screenshot)
    {
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            w.WriteString("schema", Schema);
            w.WriteString("created_utc", CreatedUtc.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"));
            w.WriteString("category", category);
            w.WriteString("notes", Notes ?? "");
            if (screenshot != null) w.WriteString("screenshot", screenshot); else w.WriteNull("screenshot");
            w.WriteString("status", "new");
            using (var context = JsonDocument.Parse(_context ?? Encoding.UTF8.GetBytes("{}")))
                foreach (var property in context.RootElement.EnumerateObject()) property.WriteTo(w);
            w.WriteEndObject();
        }
        return buffer.ToArray();
    }

    private static byte[] BuildContext(World world, DateTime created)
    {
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            Safe(w, "build", s => WriteBuild(s));
            Safe(w, "player", s => WritePlayer(world, s));
            Safe(w, "view", s => WriteView(s));
            Safe(w, "lighting", s => WriteLighting(world, s));
            Safe(w, "nearby", s => WriteNearby(world, s));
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
        w.WriteString("guo_version", CUOEnviroment.Version);
        w.WriteString("commit", commit);
        w.WriteString("branch", branch);
        w.WriteString("godot", $"{godot["major"]}.{godot["minor"]}.{godot["patch"]}-{godot["status"]}");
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
        w.WriteNumber("heading", (int)p.Direction & 7);
        w.WriteString("heading_name", ((Direction)((int)p.Direction & 7)).ToString());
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

    private static void WriteNearby(World world, Utf8JsonWriter w)
    {
        var p = world.Player;
        var entities = new List<(Entity e, bool mobile)>();
        foreach (var m in world.Mobiles.Values)
            if (m != null && !m.IsDestroyed && m.Serial != p.Serial && m.Distance <= NearbyRadius) entities.Add((m, true));
        foreach (var i in world.Items.Values)
            if (i != null && !i.IsDestroyed && i.OnGround && i.Distance <= NearbyRadius) entities.Add((i, false));
        entities.Sort((a, b) => a.e.Distance.CompareTo(b.e.Distance));

        var tiles = new List<(string kind, ushort graphic, ushort hue, int x, int y, int z)>();
        var map = world.Map;
        if (map != null)
            for (int dy = -StaticRadius; dy <= StaticRadius; dy++)
            for (int dx = -StaticRadius; dx <= StaticRadius; dx++)
            {
                int x = p.X + dx, y = p.Y + dy;
                if (x < 0 || y < 0) continue;
                for (var o = map.GetTile(x, y, false); o != null; o = o.TNext)
                {
                    string kind = o switch { Land => "land", Static => "static", Multi => "multi", _ => null };
                    if (kind != null) tiles.Add((kind, o.Graphic, o.Hue, o.X, o.Y, o.Z));
                }
            }

        w.WriteStartObject();
        w.WriteNumber("radius", NearbyRadius);
        w.WriteStartArray("entities");
        foreach (var (e, mobile) in entities.Take(MaxNearby))
        {
            w.WriteStartObject();
            w.WriteString("kind", mobile ? "mobile" : "item");
            w.WriteNumber("serial", e.Serial);
            w.WriteNumber("graphic", e.Graphic);
            w.WriteNumber("hue", e.Hue);
            w.WriteNumber("x", e.X); w.WriteNumber("y", e.Y); w.WriteNumber("z", e.Z);
            w.WriteNumber("distance", e.Distance);
            if (!string.IsNullOrEmpty(e.Name)) w.WriteString("name", e.Name);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteNumber("entities_total", entities.Count);
        w.WriteNumber("tile_radius", StaticRadius);
        w.WriteStartArray("tiles");
        foreach (var t in tiles)
        {
            w.WriteStartObject();
            w.WriteString("kind", t.kind);
            w.WriteNumber("graphic", t.graphic);
            if (t.hue != 0) w.WriteNumber("hue", t.hue);
            w.WriteNumber("x", t.x); w.WriteNumber("y", t.y); w.WriteNumber("z", t.z);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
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
