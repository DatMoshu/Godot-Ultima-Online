#if TOOLS
namespace GUO.Editor;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Godot;

/// <summary>
/// The smoke stage for the map tab (ADR-0030). It makes maps with tools/mapgen the way the tab does: one seed twice
/// gives the same map, another slider a different one; an export writes the client's files and a world project; bad
/// input is refused. Then the tab shows the finished map. Every folder is under the smoke's own output folder.
/// </summary>
public partial class EditorSmoke
{
    private readonly Dictionary<string, object> _mapgenReport = new();
    private readonly Stopwatch _mapgenClock = new();
    private CancellationTokenSource _mapgenCancellation;
    private Task _mapgenTask;
    private string _mapgenRun;

    private void MapGenCheck(string name, bool ok, string detail = "")
    {
        _mapgenReport[name] = ok;
        if (!ok)
        {
            _mapgenReport["ok"] = false;
            _failures.Add($"MapGen: {name} {detail}".Trim());
            GD.Print($"[GUO editor] smoke MapGen FAIL: {name} {detail}");
        }
    }

    // CLI checks use their own scratch directories and can run during the
    // service probes. Load and check the MapGen UI later.
    private void StartMapGenCli()
    {
        if (_mapgenTask != null || System.Environment.GetEnvironmentVariable("GUO_MAPGEN_SKIP") != null)
        {
            return;
        }

        _mapgenReport["ok"] = true;
        _mapgenCancellation = new CancellationTokenSource(TimeSpan.FromSeconds(300));
        TreeExiting += _mapgenCancellation.Cancel;
        _mapgenClock.Restart();
        SmokeStage("MapGen CLI start");
        _mapgenTask = RunMapGenAsync(_mapgenCancellation.Token);
    }

    /// <summary>One tick of the stage; true when it is finished.</summary>
    private bool StepMapGen()
    {
        if (System.Environment.GetEnvironmentVariable("GUO_MAPGEN_SKIP") != null)
        {
            return true;
        }

        StartMapGenCli();

        if (_mapgenTask.IsCompleted)
        {
            TreeExiting -= _mapgenCancellation.Cancel;
            _mapgenCancellation.Dispose();
            if (_mapgenTask.IsCanceled)
            {
                MapGenCheck("finished_in_time", false, "the stage did not finish within 300 s");
            }
            else if (_mapgenTask.IsFaulted)
            {
                MapGenCheck("threw", false, $"{_mapgenTask.Exception?.GetBaseException().GetType().Name}: {_mapgenTask.Exception?.GetBaseException().Message}");
            }
            else if (_mapgenRun != null && GuoEditorPlugin.MapGenMain is MapGenView view)
            {
                view.Choose("archipelago", 512, 9);
                view.SetSlider("forest", 80);
                List<string> args = view.BuildRunArgs("x");
                MapGenCheck("tab_args", view.SliderCount == 9 && string.Join(' ', args) == "generate --land archipelago --edge sea --snow north --size 512x512 --seed 9 --sea 50 --coast 50 --mountains 50 --rivers 50 --forest 80 --warmth 50 --beaches 50 --roads 50 --towns 50 --out x", string.Join(' ', args));
                MapGenCheck("tab_shows_map", view.ShowRun(_mapgenRun) && view.PreviewShown && view.ResultHash == (string)_mapgenReport["hash"], view.StatusText);
                MapGenCheck("tab_refuses_other_folder", !view.ShowRun(Path.GetDirectoryName(_mapgenRun)) && view.LastRun == _mapgenRun);
                view.SetSlider("forest", 50);
                view.Choose("drawing", 512, 9);
                view.Board.Stroke(new Vector2(200, 200), new Vector2(300, 300), 60, true);
                string drawn = view.Board.HasLand ? view.Board.Save(Path.Combine(Path.GetFullPath(_out), "mapgen" + Suffix)) : null;
                using (Image back = drawn == null ? null : Image.LoadFromFile(drawn))
                    MapGenCheck("tab_drawing", back != null && back.GetPixel(250, 250).R > 0.9f && back.GetPixel(20, 480).R < 0.1f && view.Board.Open(drawn) == null && view.Board.HasLand);
                view.Choose("island", 256 * 2, 9);
                MapGenCheck("tab_places", view.PlaceCount == JsonDocument.Parse(File.ReadAllText(Path.Combine(_mapgenRun, "towns.json"))).RootElement.GetProperty("towns").GetArrayLength());
                bool walked = _world != null && _world.ShowGenerated(Path.Combine(_mapgenRun, "map"), "smoke", new Vector2I(256, 256), new Vector2I(128, 128));
                bool there = walked && _world.ShowingGenerated && _world.Host.X == 128;
                _world?.LeaveGenerated();
                MapGenCheck("walk_and_return", there && !_world.ShowingGenerated && _world.Host.Project != null);
            }
            else
            {
                MapGenCheck("tab_present", false, "no finished map or no map tab");
            }

            _report["mapgen"] = _mapgenReport;
            return true;
        }

        if (_mapgenClock.Elapsed.TotalSeconds > 300 * Patience)
        {
            _mapgenCancellation.Cancel();
        }

        return false;
    }

    private async Task RunMapGenAsync(CancellationToken cancel)
    {
        string root = Path.Combine(Path.GetFullPath(_out), "mapgen" + Suffix);
        Directory.CreateDirectory(root);

        var common = new[] { "--size", "256", "--seed", "42", "--land", "island" };
        string a = Path.Combine(root, "run-a");
        string hash = await Make(a, common, cancel);
        string again = await Make(Path.Combine(root, "run-b"), common, cancel);
        string bare = await Make(Path.Combine(root, "run-c"), common.Concat(new[] { "--forest", "0" }).ToArray(), cancel);
        _mapgenReport["hash"] = hash;
        MapGenCheck("made", hash != null && new[] { "preview.png", "relief.png", "check.json", "world/world.json", "map/map0.mul" }.All(f => File.Exists(Path.Combine(a, f))));
        MapGenCheck("same_seed_same_map", hash != null && hash == again, $"{hash} vs {again}");
        MapGenCheck("slider_changes_map", bare != null && bare != hash, bare);
        if (hash == null) return;
        _mapgenRun = a;

        MapGenCheck("bad_size_refused", await Run(new[] { "generate", "--size", "250", "--out", Path.Combine(root, "bad") }, cancel) is null && !Directory.Exists(Path.Combine(root, "bad")));
        string world = Path.Combine(root, "world-a"), files = Path.Combine(root, "files-a");
        MapGenCheck("bad_origin_refused", await Run(new[] { "export", "--run", a, "--out", files + "-bad", "--project", world, "--origin", "1,0" }, cancel) is null);
        bool exported = await Run(new[] { "export", "--run", a, "--out", files, "--project", world }, cancel) is not null;
        MapGenCheck("export_files", exported && new[] { "map0.mul", "staidx0.mul", "statics0.mul", "files_override.txt", "stage.json" }.All(f => File.Exists(Path.Combine(files, f))));
        if (!exported) return;
        using var marker = JsonDocument.Parse(File.ReadAllText(Path.Combine(world, "generated.json")));
        int blocks = Directory.GetFiles(Path.Combine(world, "blocks", "0"), "*.json").Length;
        MapGenCheck("world_project", blocks == 32 * 32 && marker.RootElement.GetProperty("hash").GetString() == hash, $"{blocks} blocks");
    }

    private async Task<string> Make(string folder, string[] settings, CancellationToken cancel) =>
        await Run(new[] { "generate", "--out", folder }.Concat(settings).ToArray(), cancel) is JsonElement done ? done.GetProperty("hash").GetString() : null;

    /// <summary>One command; its "done" line, or null when it refused or failed.</summary>
    private async Task<JsonElement?> Run(string[] args, CancellationToken cancel)
    {
        JsonElement? done = null;
        int code = await MapGenCli.RunAsync(args, j => { if (j.TryGetProperty("event", out JsonElement e) && e.GetString() == "done") done = j; },
            line => GD.Print($"[mapgen] {line}"), cancel);
        cancel.ThrowIfCancellationRequested();
        SmokeStage($"MapGen {args[0]} finished");
        return code == 0 ? done : null;
    }
}
#endif
