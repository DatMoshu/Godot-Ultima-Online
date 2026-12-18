// SPDX-License-Identifier: BSD-2-Clause
#if GUO_LABS
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using GUO.Game;
using GUO.Labs.LightExplorer;

namespace GUO.Labs;

internal static partial class LabsRegistration
{
    static partial void RegisterLightExplorer(Context context)
    {
        // CommandManager passes the command name as args[0].
        context.Command("lightexplorer", args => LightExplorerCommands.Dispatch(context.World, args.Length > 0 ? args[1..] : args));
        context.Option("Light Explorer (debug views, light table, house lights)", () => LightExplorerWindow.Open(context.World));
    }
}

internal static class LightExplorerCommands
{
    internal static string LastMessage = "";
    internal const string Usage =
        "usage: lightexplorer [open|close] | view <off|depth|shape|ao|direct|ambient|occlusion|bleed> | select <id>|none | "
        + "isolate on|off | markers on|off | proxy on|off | spill on|off | windows on|off | add [x y z] | delete <id> | set <id> <enabled|intensity|range> <value> | "
        + "revert <id> | undo | redo | save | reload | house preview [all]|accept|clear | list | dump | cost   (needs Lighting speed mode)";

    private static void Say(World world, string text)
    {
        LastMessage = text;
        Godot.GD.Print("[lightexplorer] " + text);
        if (world != null) GameActions.Print(world, "[lightexplorer] " + text);
    }

    internal static void Dispatch(World world, string[] args)
    {
        string verb = args.Length > 0 ? args[0].ToLowerInvariant() : "open";
        string a = args.Length > 1 ? args[1] : "", b = args.Length > 2 ? args[2] : "", c = args.Length > 3 ? args[3] : "";
        bool on = a.Equals("on", StringComparison.OrdinalIgnoreCase);
        switch (verb)
        {
            case "open": LightExplorerWindow.Open(world); Say(world, "window open."); return;
            case "close": LightExplorerWindow.Close(); LightExplorer.LightExplorer.View = LightView.Off; LightExplorer.LightExplorer.ApertureSpill = false; GUO.Renderer.Lights.LightOpenings.WindowWallsCast = false; LightExplorer.LightExplorer.Enabled = false; Say(world, "closed; ordinary frame."); return;
            case "view":
                if (LightExplorer.LightExplorer.TrySetView(a)) Say(world, $"view {LightExplorer.LightExplorer.View}: {LightExplorer.LightExplorer.Legend}");
                else Say(world, Usage);
                return;
            case "select":
                LightExplorer.LightExplorer.Enable();
                LightExplorer.LightExplorer.SelectedId = a is "" or "none" ? null : a;
                Say(world, "selected " + (LightExplorer.LightExplorer.SelectedId ?? "none")); return;
            case "isolate": LightExplorer.LightExplorer.Enable(); LightExplorer.LightExplorer.Isolate = on; Say(world, "isolate " + (on ? "on" : "off")); return;
            case "markers": LightExplorer.LightExplorer.Enable(); LightExplorer.LightExplorer.ShowMarkers = on; Say(world, "markers " + (on ? "on" : "off")); return;
            case "spill": LightExplorer.LightExplorer.Enable(); LightExplorer.LightExplorer.ApertureSpill = on; Say(world, "opening spill " + (on ? "on" : "off")); return;
            case "windows": LightExplorer.LightExplorer.Enable(); GUO.Renderer.Lights.LightOpenings.WindowWallsCast = on; Say(world, "window walls cast " + (on ? "on" : "off")); return;
            case "proxy": LightExplorer.LightExplorer.Enable(); LightExplorer.LightExplorer.ShowProxy = on; Say(world, "proxy shape " + (on ? "on" : "off")); return;
            case "add":
            {
                LightExplorer.LightExplorer.Enable();
                int x, y, z;
                if (int.TryParse(a, out x) && int.TryParse(b, out y) && int.TryParse(c, out z)) { }
                else if (world?.Player != null) { x = world.Player.X; y = world.Player.Y; z = world.Player.Z; }
                else { Say(world, "add needs x y z without a player."); return; }
                LightExplorer.LightExplorer.AddAt(x, y, z); Say(world, LightExplorer.LightExplorer.Status); return;
            }
            case "delete": LightExplorer.LightExplorer.Delete(a); Say(world, LightExplorer.LightExplorer.Status); return;
            case "set":
            {
                bool ok = b.ToLowerInvariant() switch
                {
                    "enabled" => LightExplorer.LightExplorer.Edit(a, enabled: c is "1" or "on" or "true"),
                    "intensity" when float.TryParse(c, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float e)
                        => LightExplorer.LightExplorer.Edit(a, energy: e),
                    "range" when int.TryParse(c, out int r) => LightExplorer.LightExplorer.Edit(a, radius: r),
                    _ => false
                };
                Say(world, ok ? $"set {a} {b} {c}. Not saved yet." : "nothing changed: unknown id, field or value."); return;
            }
            case "revert": Say(world, LightExplorer.LightExplorer.Revert(a) ? "reverted " + a : "no edits on " + a); return;
            case "undo": Say(world, LightExplorer.LightExplorer.Store.Undo() ? "undone." : "nothing to undo."); return;
            case "redo": Say(world, LightExplorer.LightExplorer.Store.Redo() ? "redone." : "nothing to redo."); return;
            case "save": LightExplorer.LightExplorer.Enable(); LightExplorer.LightExplorer.Save(); Say(world, LightExplorer.LightExplorer.Status); return;
            case "reload": LightExplorer.LightExplorer.Reload(); Say(world, LightExplorer.LightExplorer.Status); return;
            case "house":
                LightExplorer.LightExplorer.Enable();
                if (a == "preview") LightExplorer.LightExplorer.PreviewHeuristic(b == "all");
                else if (a == "accept") LightExplorer.LightExplorer.ApplyHeuristic();
                else if (a == "clear") { LightExplorer.LightExplorer.Preview.Clear(); LightExplorer.LightExplorer.Status = "Preview cleared."; }
                else { Say(world, Usage); return; }
                Say(world, LightExplorer.LightExplorer.Status); return;
            case "list":
                LightExplorer.LightExplorer.Enable();
                foreach (var row in LightExplorer.LightExplorer.Rows)
                    Say(world, $"{row.Id} {row.Origin} {row.X},{row.Y},{row.Z} I {row.Energy:0.00} R {row.Radius} {(row.Enabled ? "on" : "off")}"
                        + (row.Bleed >= 0 ? $" bleed {row.Bleed * 100:0}% clip {row.Clip * 100:0}%" : "")
                        + (row.Bleed2 >= 0 ? $" | {LightExplorer.LightExplorer.SecondShapeName}: bleed {row.Bleed2 * 100:0}% clip {row.Clip2 * 100:0}%" : ""));
                Say(world, $"{LightExplorer.LightExplorer.Rows.Count} light(s)."); return;
            case "dump": Say(world, Dump()); return;
            case "cost": Say(world, LightExplorer.LightExplorer.CostReport()); return;
            default: Say(world, Usage); return;
        }
    }

    /// <summary>The table and the proxy shape as JSON, under the external build folder.</summary>
    internal static string Dump()
    {
        try
        {
            string root = Environment.GetEnvironmentVariable("UO_BUILD_DIR");
            if (string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root))
                return "Set an external UO_BUILD_DIR in launchers/_shared/config.local.bat to dump.";
            string directory = Path.Combine(Path.GetFullPath(root), "light_explorer"); Directory.CreateDirectory(directory);
            string stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss");
            string table = Path.Combine(directory, $"lights-{stamp}.json");
            File.WriteAllText(table, JsonSerializer.Serialize(new
            {
                schema = "guo/light-explorer-table@0", facet = LightExplorer.LightExplorer.Facet,
                view = LightExplorer.LightExplorer.View.ToString(),
                units = new { position = "tile x,y; uo z", range = "tiles", intensity = "light energy multiplier (2.2 = classic lamp)", bleed = "share of reach-lit tiles a proxy wall blocks", clip = "share of proxy-visible tiles the reach map leaves dark" },
                lights = LightExplorer.LightExplorer.Rows.Select(r => new
                {
                    id = r.Id, source = r.Origin.ToString().ToLowerInvariant(), x = r.X, y = r.Y, z = r.Z,
                    r = r.Color.R, g = r.Color.G, b = r.Color.B, intensity = r.Energy, range = r.Radius,
                    enabled = r.Enabled, selected = r.Id == LightExplorer.LightExplorer.SelectedId, edited = r.Edited,
                    preview = r.Preview, indoor = r.Indoor, inFrame = r.InFrame, bleed = r.Bleed, clip = r.Clip, litTiles = r.LitTiles,
                    secondShape = LightExplorer.LightExplorer.SecondShapeName, bleed2 = r.Bleed2, clip2 = r.Clip2, note = r.Note
                })
            }, new JsonSerializerOptions { WriteIndented = true }));
            string shape = "";
            if (LightExplorer.LightExplorer.Proxy != null)
            {
                shape = Path.Combine(directory, $"proxy-{stamp}.json");
                File.WriteAllText(shape, LightExplorer.LightExplorer.Proxy.ToJson(LightExplorer.LightExplorer.Facet));
            }
            return "Dumped " + table + (shape == "" ? "" : " and " + shape);
        }
        catch (Exception error) { return "Cannot dump: " + error.Message; }
    }
}
#endif
