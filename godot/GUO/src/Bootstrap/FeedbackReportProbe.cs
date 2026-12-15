// SPDX-License-Identifier: BSD-2-Clause
// ADR-0061 acceptance: --feedback-report-probe. Logs in, proves the off state
// keeps upstream's PrintScreen, then files one report through the real
// Ctrl+PrintScreen key path and checks the folder it wrote.
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Godot;
using GUO.Configuration;
using GUO.Game;
using GUO.Game.Managers;
using GUO.Game.UI.Gumps;
using GUO.UI.Feedback;

namespace GUO.Host;

internal static class FeedbackReportProbe
{
    public static bool Passed { get; private set; }
    public static string Folder { get; private set; }
    private static int _checks, _failures;

    private static void Check(bool ok, string what)
    {
        _checks++;
        if (ok) return;
        _failures++;
        GD.PrintErr("[feedback report] FAIL: " + what);
    }

    /// <summary>Presses Ctrl+PrintScreen (or plain PrintScreen) through GodotInput's own key-up arm.</summary>
    private static void PressPrintScreen(bool ctrl)
    {
        var keyUp = typeof(GUO.Input.GodotInput).GetMethod("KeyUp", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException("GodotInput.KeyUp not found");
        Type evType = keyUp.GetParameters()[0].ParameterType;
        object ev = Activator.CreateInstance(evType);
        var keyField = evType.GetField("key");
        var modField = evType.GetField("mod");
        var sdl = typeof(GUO.Platform.Sdl.SDL);
        object printScreen = Enum.Parse(sdl.GetNestedType("SDL_Keycode"), "SDLK_PRINTSCREEN");
        keyField.SetValue(ev, Convert.ChangeType(printScreen, keyField.FieldType));
        object mod = Enum.Parse(modField.FieldType, ctrl ? "SDL_KMOD_LCTRL" : "SDL_KMOD_NONE");
        modField.SetValue(ev, mod);
        keyUp.Invoke(null, new[] { ev });
    }

    public static async System.Threading.Tasks.Task Run(Node host)
    {
        await InputProbe.EnterTheWorld(host, 200);
        for (int f = 0; f < 36000 && !(Client.Game?.UO?.World?.InGame ?? false); f++) await InputProbe.Wait(host, 1);
        World world = Client.Game?.UO?.World;
        if (world == null || !world.InGame) { GD.PrintErr("[feedback report] FAIL: never got into the world"); return; }
        await InputProbe.Wait(host, 240);

        Profile profile = ProfileManager.CurrentProfile;
        bool was = profile.FeedbackReports;
        string root = System.Environment.GetEnvironmentVariable("GUO_FEEDBACK_DIR");
        if (string.IsNullOrWhiteSpace(root))
        {
            root = Path.Combine(ProjectSettings.GlobalizePath("user://"), "feedback_probe");
            System.Environment.SetEnvironmentVariable("GUO_FEEDBACK_DIR", root);
        }
        try
        {
            // Off (the default): the key is upstream's screenshot and no report gump opens.
            profile.FeedbackReports = false;
            Check(!FeedbackReport.TryBegin(world), "TryBegin refused with reports off");
            string shots = Path.Combine(CUOEnviroment.ExecutablePath, "Data", "Client", "Screenshots");
            var before = Directory.Exists(shots) ? Directory.GetFiles(shots).ToHashSet() : new();
            PressPrintScreen(ctrl: true);
            await InputProbe.Wait(host, 10);
            Check(UIManager.GetGump<FeedbackReportGump>() == null, "no report gump with reports off");
            var added = Directory.Exists(shots) ? Directory.GetFiles(shots).Where(f => !before.Contains(f)).ToList() : new();
            Check(added.Count == 1, $"off: Ctrl+PrintScreen took upstream's screenshot ({added.Count} new)");
            foreach (var f in added) File.Delete(f); // the probe's own side effect

            // On: the same key opens the gump over a frozen frame.
            profile.FeedbackReports = true;
            int reportsBefore = Directory.Exists(root) ? Directory.GetDirectories(root).Length : 0;
            PressPrintScreen(ctrl: true);
            await InputProbe.Wait(host, 30);
            var gump = UIManager.GetGump<FeedbackReportGump>();
            Check(gump != null, "Ctrl+PrintScreen opened the report gump");
            if (gump == null) return;
            PressPrintScreen(ctrl: true);
            await InputProbe.Wait(host, 5);
            Check(UIManager.Gumps.Count(g => g is FeedbackReportGump && !g.IsDisposed) == 1, "a second press reuses the open gump");

            gump.Notes = "probe: roof edge flickers here";
            gump.Category = "art";
            await InputProbe.Wait(host, 30);
            CaptureGump(host, root);
            Folder = gump.Save();
            await InputProbe.Wait(host, 5);
            Check(Folder != null && Directory.Exists(Folder), "report folder written");
            Check(gump.IsDisposed, "gump closed after save");
            if (Folder == null) return;
            Check(!Directory.GetDirectories(root).Any(d => d.EndsWith(".partial")), "no .partial folder left");
            Check(Directory.GetDirectories(root).Length == reportsBefore + 1, "exactly one new report folder");
            Check(System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(Folder), @"^\d{8}-\d{6}-probe-roof-edge-flickers-here$"),
                "folder named <stamp>-<slug>");
            string png = Path.Combine(Folder, FeedbackReport.ImageName);
            Check(File.Exists(png) && new FileInfo(png).Length > 1000, "shot.png present");
            var img = Image.LoadFromFile(png);
            Check(img != null && img.GetWidth() > 0, "shot.png decodes");

            using var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(Folder, "report.json")));
            var r = doc.RootElement;
            Check(r.GetProperty("schema").GetString() == "org.feedback.v1", "schema org.feedback.v1");
            Check(r.GetProperty("project").GetString() == FeedbackReport.Project, "project");
            Check(r.GetProperty("source").GetString() == FeedbackReport.Source, "source");
            Check(r.GetProperty("category").GetString() == "art", "category art");
            Check(r.GetProperty("notes").GetString() == "probe: roof edge flickers here", "notes round-trip");
            Check(r.GetProperty("image").GetString() == "shot.png", "image named");
            Check(DateTimeOffset.TryParse(r.GetProperty("created").GetString(), out _), "created parses");
            Check(r.GetProperty("status").GetString() == "new"
                && r.GetProperty("history")[0].GetProperty("status").GetString() == "new", "status and history new");
            var c = r.GetProperty("context");
            Check(c.GetProperty("screen_size").GetArrayLength() == 2, "screen size");
            var p = c.GetProperty("world");
            Check(p.GetProperty("x").GetInt32() == world.Player.X && p.GetProperty("y").GetInt32() == world.Player.Y
                && p.GetProperty("z").GetInt32() == world.Player.Z, "position matches the player");
            Check(p.GetProperty("map").GetInt32() == world.MapIndex, "map matches");
            Check(FeedbackReport.Compass.Contains(p.GetProperty("heading").GetString()) && p.TryGetProperty("ship_serial", out _),
                "heading and ship present");
            var b = c.GetProperty("client");
            Check(b.GetProperty("commit").GetString() is { Length: > 0 } commit && commit != "unknown", "build commit stamped");
            var v = c.GetProperty("view");
            Check(v.TryGetProperty("zoom", out var zoom) && zoom.ValueKind == JsonValueKind.Number, "zoom recorded");
            Check(v.GetProperty("lighting").GetString() is "classic" or "enhanced", "lighting mode recorded");
            Check(c.GetProperty("lighting").TryGetProperty("speed_mode", out _), "lighting settings recorded");
            Check(c.GetProperty("nearby").ValueKind == JsonValueKind.Array, "nearby objects recorded");
            Check(c.GetProperty("nearby").EnumerateArray().All(n => n.GetProperty("serial").GetString().StartsWith("0x")),
                "nearby serials are hex strings");
            Check(c.GetProperty("nearby_tiles").GetArrayLength() > 0, "nearby tiles recorded");
            Check(c.GetProperty("log_tail").ValueKind == JsonValueKind.Array, "log tail recorded");
            Check(!c.GetProperty("open_gumps").EnumerateArray().Any(g => g.GetString() == nameof(FeedbackReportGump)),
                "the report gump is not in its own context");
            foreach (string section in new[] { "client", "world", "view", "lighting" })
                Check(!c.GetProperty(section).TryGetProperty("error", out _), section + " section has no error");
            GD.Print($"[feedback report] wrote {Folder}: commit {b.GetProperty("commit").GetString()}, "
                + $"{c.GetProperty("nearby").GetArrayLength()} objects, "
                + $"{c.GetProperty("nearby_tiles").GetArrayLength()} tiles, {c.GetProperty("log_tail").GetArrayLength()} log lines");
        }
        catch (Exception e) { Check(false, "unhandled " + e); }
        finally
        {
            profile.FeedbackReports = was;
            Passed = _failures == 0 && _checks > 0;
            GD.Print($"[feedback report] {(Passed ? "PASS" : "FAIL")} {_checks - _failures}/{_checks} checks");
        }
    }

    /// <summary>Evidence: the gump as the player sees it, beside the report folder.</summary>
    private static void CaptureGump(Node host, string root)
    {
        try
        {
            Directory.CreateDirectory(root);
            host.GetViewport().GetTexture().GetImage().SavePng(Path.Combine(root, "probe_gump_open.png"));
        }
        catch (Exception e) { GD.PrintErr("[feedback report] gump capture: " + e.Message); }
    }
}
