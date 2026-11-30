#if TOOLS
namespace GUO.Editor;

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Godot;

public partial class EditorSmoke
{
    private async Task CheckPaintedDraftAsync()
    {
        Directory.CreateDirectory(_out);
        const int width = 128, height = 64;
        string terrain = Path.Combine(_out, "inlet.terrain.png");
        string altitude = Path.Combine(_out, "inlet.altitude.png");
        using var colors = Image.CreateEmpty(width, height, false, Image.Format.Rgb8);
        using var heights = Image.CreateEmpty(width, height, false, Image.Format.L8);
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            bool water = x < 6 || y < 6 || y > 57 || x > 121 || (x < 32 && y < 18);
            bool peak = !water && x > 83 && y > 36;
            colors.SetPixel(x,y, x == 56 && y == 24 ? Colors.Magenta : water ? Color.Color8(0,0,128)
                : peak ? Color.Color8(128,128,128) : x > 45 && x < 79 && y < 42
                ? Color.Color8(32,128,32) : Color.Color8(96,192,64));
            byte z = peak ? (byte)255 : water ? (byte)0 : (byte)58;
            heights.SetPixel(x,y, Color.Color8(z,z,z));
        }
        colors.SavePng(terrain);
        heights.SavePng(altitude);
        var view = GuoEditorPlugin.MapGenMain;
        EditorInterface.Singleton.SetMainScreenEditor(MapGenView.TabName);
        async Task Wait(Func<bool> ready, string action)
        {
            var clock = Stopwatch.StartNew();
            while (!ready())
            {
                if (clock.Elapsed.TotalSeconds > 90) throw new IOException("Timed out waiting for " + action);
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            }
        }
        await Wait(() => view.PassGroupCount > 0, "MapGen schema");
        Button ButtonWith(string label) => view.FindChildren("*","Button",true,false).OfType<Button>().Single(b => b.Text == label);
        void Press(Button b) => b.EmitSignal(BaseButton.SignalName.Pressed);
        var generate = ButtonWith("Generate");
        var export = ButtonWith("Export map files");
        async Task Generate()
        {
            Press(generate);
            await Wait(() => !generate.Disabled, "Generate");
        }
        // The draft is a path box: its file dialog picks the terrain image, and the line under it names the altitude.
        view.DraftPath.OpenDialog();
        FileDialog dialog = view.DraftPath.LastDialog;
        dialog.CurrentPath = terrain;
        dialog.GetOkButton().EmitSignal(BaseButton.SignalName.Pressed);
        if (!view.BuildRunArgs("trial").Contains("--painted-draft")) throw new IOException("Picker did not select the pair");
        if (view.AltitudeLine != "altitude: inlet.altitude.png") throw new IOException("Altitude line reads: " + view.AltitudeLine);
        view.FindChildren("*","LineEdit",true,false).OfType<LineEdit>()
            .Single(l => l.TooltipText.StartsWith("Signed 64-bit")).Text = "528";
        await Generate();
        string first = view.LastRun ?? throw new IOException("Initial draft failed");
        var spins = view.FindChildren("*","SpinBox",true,false).OfType<SpinBox>().ToArray();
        spins.Single(s => s.TooltipText.Contains("Coast Terrace.TerraceBandWidth")).Value = 12;
        spins.Single(s => s.TooltipText.Contains("Forest Scatter.DensityMultiplier")).Value = 1.8;
        await Generate();
        string tuned = view.LastRun ?? throw new IOException("Tuned draft failed");
        using var run = JsonDocument.Parse(File.ReadAllText(Path.Combine(tuned,"run.json")));
        using var original = JsonDocument.Parse(File.ReadAllText(Path.Combine(first,"run.json")));
        if (run.RootElement.GetProperty("hash").GetString() == original.RootElement.GetProperty("hash").GetString())
            throw new IOException("Coast and scatter tuning did not affect the map");
        var log = view.FindChildren("*","RichTextLabel",true,false).OfType<RichTextLabel>().Single(l => l.Name == "Log");
        if (!log.GetParsedText().Contains("(56, 24)")) throw new IOException("Missing located palette warning");
        using var wrong = Image.CreateEmpty(width, height+8, false, Image.Format.L8);
        wrong.SavePng(altitude);
        await Generate();
        if (view.LastRun != null || !export.Disabled ||
            !view.FindChildren("*","Label",true,false).OfType<Label>().Any(l => l.Text.Contains("dimensions differ")))
            throw new IOException("Mismatched altitude did not produce a recoverable error");
        Press(ButtonWith("Show previous completed run"));
        if (view.LastRun != tuned) throw new IOException("Restored the wrong draft");
        Press(export);
        await Wait(() => !generate.Disabled, "verified export");
        var open = ButtonWith("Open in UO World");
        if (open.Disabled) throw new IOException("Could not export the retained pair. " + log.GetParsedText());
        Press(open);
        await Wait(() => _world.IsBooted && _world.Host.Project != null, "World project");
        string world = _world.Host.Project.Root;
        using var generated = JsonDocument.Parse(File.ReadAllText(Path.Combine(world,"generated.json")));
        if (generated.RootElement.GetProperty("hash").GetString() != run.RootElement.GetProperty("hash").GetString())
            throw new IOException("World opened a different result");
        var data = new WorldData(_world.Host);
        var witnesses = new[] { (X:18,Y:12), (X:103,Y:49) }.Select(c => new
            { x=c.X,y=c.Y, id=data.LandId(c.X,c.Y), z=data.LandZ(c.X,c.Y) }).ToArray();
        using var dump = new BinaryReader(File.OpenRead(Path.Combine(tuned,"map.bin")));
        foreach (var c in witnesses)
        {
            dump.BaseStream.Position = 8 + 4*(c.y*width+c.x);
            if (dump.ReadUInt16() != c.id || dump.ReadSByte() != c.z) throw new IOException($"World differs at {c.x},{c.y}");
        }
        if (witnesses[0].z >= witnesses[1].z) throw new IOException("SE high point lost");
        EditorInterface.Singleton.SetMainScreenEditor(MapGenView.TabName);
        var inspect = ButtonWith("Inspect draft warning");
        if (!inspect.Visible) throw new IOException("Missing warning action after export");
        Press(inspect);
        await Wait(() => _world.Host.X == 56 && _world.Host.Y == 24, "World at draft warning");
        heights.SavePng(altitude);

        // Slice 6: refusal without the altitude image, the stale note, Recent runs, reopening, the replace confirm.
        var checks = new System.Collections.Generic.Dictionary<string, object>();
        void Expect(string name, bool ok, string detail)
        {
            checks[name] = ok;
            if (!ok) _failures.Add($"painted_draft: {name} {detail}");
        }

        EditorInterface.Singleton.SetMainScreenEditor(MapGenView.TabName);
        string aside = altitude + ".aside";
        File.Move(altitude, aside);
        Press(generate);
        await Frames(3);
        Expect("draft_missing_altitude_refused", view.LastRun == tuned && view.AltitudeLine == "missing inlet.altitude.png"
            && view.StatusText.Contains("missing inlet.altitude.png"), $"'{view.AltitudeLine}' / '{view.StatusText}' run {view.LastRun}");
        File.Move(aside, altitude);

        var seedBox = view.FindChildren("*","LineEdit",true,false).OfType<LineEdit>().Single(l => l.TooltipText.StartsWith("Signed 64-bit"));
        view.UpdateStale();
        bool freshNote = view.StaleShown;
        seedBox.Text = "529";
        view.UpdateStale();
        bool changed = view.StaleShown;
        seedBox.Text = "528";
        view.UpdateStale();
        Expect("stale_note", !freshNote && changed && !view.StaleShown, $"fresh {freshNote}, changed {changed}, back {view.StaleShown}");

        // A folder whose run never finished is listed, disabled, with the reason.
        string broken = Path.Combine(MapGenCli.RunsRoot, $"smoke-unfinished-{DateTime.Now:yyyyMMdd-HHmmss}");
        Directory.CreateDirectory(broken);
        File.WriteAllText(Path.Combine(broken, "preset.json"), "{}");
        view.RefreshRecent();
        var listed = view.RecentRuns;
        string Norm(string p) => Path.GetFullPath(p).TrimEnd('\\', '/');
        bool hasTuned = listed.Any(r => Norm(r.Dir) == Norm(tuned) && r.Missing == null && r.Text.Contains("inlet.terrain.png"));
        bool hasFirst = listed.Any(r => Norm(r.Dir) == Norm(first) && r.Missing == null);
        Expect("recent_runs_lists_completed", hasTuned && hasFirst && listed.Count <= 20, $"{listed.Count} listed, tuned {hasTuned}, first {hasFirst}");
        MapGenView.RecentRun brokenEntry = listed.FirstOrDefault(r => Norm(r.Dir) == Norm(broken));
        int brokenIndex = brokenEntry == null ? -1 : listed.ToList().IndexOf(brokenEntry);
        PopupMenu recentMenu = view.RecentMenu.GetPopup();
        bool disabledItem = brokenIndex >= 0 && recentMenu.IsItemDisabled(brokenIndex) && recentMenu.GetItemText(brokenIndex).Contains("no run.json");
        bool refused = !view.ReopenRun(broken) && view.LastRun == tuned;
        Expect("reopen_missing_receipt_disabled", disabledItem && refused, $"entry {brokenEntry?.Missing}, menu disabled {disabledItem}, refused {refused}");

        string brokenManifest = Path.Combine(broken, "run.json");
        File.Copy(Path.Combine(tuned, "radar.png"), Path.Combine(broken, "radar.png"));
        File.WriteAllText(brokenManifest, run.RootElement.GetRawText());
        view.RefreshRecent();
        brokenIndex = view.RecentRuns.ToList().FindIndex(r => Norm(r.Dir) == Norm(broken));
        bool listedBeforeDamage = brokenIndex >= 0 && !recentMenu.IsItemDisabled(brokenIndex);
        bool Preserved() => view.LastRun == tuned && view.LastWorld == world &&
            view.ResultHash == run.RootElement.GetProperty("hash").GetString() &&
            view.StepCount > 0 && view.PreviewShown && view.OpenWorldEnabled;
        if (listedBeforeDamage)
        {
            File.Delete(brokenManifest);
            recentMenu.EmitSignal(PopupMenu.SignalName.IdPressed, (long)brokenIndex);
        }
        Expect("recent_run_deleted_after_listing", listedBeforeDamage && Preserved() && view.StatusText.Contains("no run.json"), view.StatusText);
        var malformed = JsonNode.Parse(run.RootElement.GetRawText());
        malformed["passes"] = "invalid";
        File.WriteAllText(brokenManifest, malformed.ToJsonString());
        if (listedBeforeDamage) recentMenu.EmitSignal(PopupMenu.SignalName.IdPressed, (long)brokenIndex);
        Expect("recent_run_malformed_passes_preserves_result", listedBeforeDamage && Preserved() && view.StatusText.Contains("invalid"), view.StatusText);
        Directory.Delete(broken, true);

        // Captures: the Recent runs menu, and a tile setting shown as an asset field.
        PopupMenu menuPopup = view.RecentMenu.GetPopup();
        view.RecentMenu.ShowPopup();
        await Frames(6);
        menuPopup.GetTexture().GetImage()?.SavePng(Path.Combine(_out, "mapgen_recent_runs_menu.png"));
        GetViewport().GetTexture().GetImage()?.SavePng(Path.Combine(_out, "mapgen_recent_runs.png"));
        menuPopup.Hide();
        var filterBox = view.FindChildren("*","LineEdit",true,false).OfType<LineEdit>().Single(l => l.PlaceholderText == "Filter passes and settings");
        view.FindChildren("*","TabContainer",true,false).OfType<TabContainer>().First().CurrentTab = 1;
        filterBox.Text = "tile id";
        filterBox.EmitSignal(LineEdit.SignalName.TextChanged, "tile id");
        Press(ButtonWith("Open all"));
        await Frames(6);
        GetViewport().GetTexture().GetImage()?.SavePng(Path.Combine(_out, "mapgen_tile_setting_asset_field.png"));
        filterBox.Text = "";
        filterBox.EmitSignal(LineEdit.SignalName.TextChanged, "");
        view.FindChildren("*","TabContainer",true,false).OfType<TabContainer>().First().CurrentTab = 0;

        // A fresh tab reopens the tuned run from its folder alone: same hash, previews, steps and verified export.
        var fresh = new MapGenView { OpenInWorld = (_, _, _, _) => { }, Data = view.Data };
        AddChild(fresh);
        await Frames(2);
        bool reopened = fresh.ReopenRun(tuned);
        Expect("reopen_restores_preview_stats_export_state", reopened && fresh.ResultHash == run.RootElement.GetProperty("hash").GetString()
            && fresh.PreviewShown && fresh.StepCount == view.StepCount && fresh.StepCount > 0 && fresh.LastWorld != null
            && Norm(fresh.LastWorld) == Norm(world) && fresh.OpenWorldEnabled,
            $"reopened {reopened}, hash {fresh.ResultHash}, preview {fresh.PreviewShown}, steps {fresh.StepCount}/{view.StepCount}, world {fresh.LastWorld}, open {fresh.OpenWorldEnabled}");
        fresh.QueueFree();

        var clear = ButtonWith("Clear");
        var import = ButtonWith("Import world…");
        var seeded = view.FindChildren("*", "CheckBox", true, false).OfType<CheckBox>()
            .Single(b => b.Text == "Generate seeded geography");
        var size = view.FindChildren("*", "OptionButton", true, false).OfType<OptionButton>()
            .Single(b => b.TooltipText.StartsWith("Start with 256"));
        Expect("painted_input_controls", seeded.Disabled && !seeded.ButtonPressed && !size.Visible &&
            view.DraftPath.Editable && clear.Visible, "painted input");
        Press(clear);
        var stockArgs = view.BuildRunArgs("trial");
        Expect("stock_input_controls", size.Visible && !size.Disabled && !seeded.Disabled && !seeded.ButtonPressed &&
            !clear.Visible && stockArgs.Contains("--width") && !stockArgs.Contains("--seeded-world") &&
            !stockArgs.Contains("--from-world") && !stockArgs.Contains("--painted-draft"), "stock input");
        size.Select(Enumerable.Range(0, size.ItemCount).Single(i => size.GetItemText(i) == "256 x 256"));
        seedBox.Text = "42";
        seeded.ButtonPressed = true;
        Press(generate);
        Expect("generation_locks_input_controls", generate.Disabled && !view.DraftPath.Editable && import.Disabled &&
            clear.Disabled && seeded.Disabled && size.Disabled, "busy seeded generation");
        await Wait(() => !generate.Disabled, "seeded geography");
        string seededRun = view.LastRun ?? throw new IOException("Seeded geography failed: " + view.StatusText);
        string seedWorld = Path.Combine(seededRun, "world-input", "world.json");
        if (!File.Exists(seedWorld)) throw new IOException("Seeded run did not retain its world");

        Press(import);
        var worldDialog = view.FindChildren("*", "FileDialog", true, false).OfType<FileDialog>()
            .Single(d => d.Title == "Choose a world manifest");
        worldDialog.CurrentPath = seedWorld;
        worldDialog.GetOkButton().EmitSignal(BaseButton.SignalName.Pressed);
        var importArgs = view.BuildRunArgs("trial");
        Expect("import_input_controls", importArgs.Contains("--from-world") && !importArgs.Contains("--seeded-world") &&
            !importArgs.Contains("--painted-draft") && view.DraftPath.Text.Length == 0 &&
            seeded.Disabled && !seeded.ButtonPressed && clear.Visible && !size.Visible, "imported input");
        await Generate();
        string importedRun = view.LastRun ?? throw new IOException("Import failed: " + view.StatusText);
        string retainedLayer = Path.Combine(importedRun, "world-input", "rasters", "rainfall.bin");
        byte[] rainfall = File.ReadAllBytes(retainedLayer);
        try
        {
            byte[] changedRainfall = (byte[])rainfall.Clone();
            changedRainfall[0] ^= 1;
            File.WriteAllBytes(retainedLayer, changedRainfall);
            Press(export);
            await Wait(() => !generate.Disabled, "retained-layer digest refusal");
            Expect("retained_layer_refuses_changed_bytes", view.LastRun == importedRun && view.LastWorld == null &&
                view.StatusText.Contains("Retained world layer rasters.rainfall changed"), view.StatusText);
        }
        finally
        {
            File.WriteAllBytes(retainedLayer, rainfall);
        }
        Press(export);
        await Wait(() => !generate.Disabled, "verified imported export");
        string importedWorld = view.LastWorld ?? throw new IOException("Import export failed: " + view.StatusText);
        using var importedMarker = JsonDocument.Parse(File.ReadAllText(Path.Combine(importedWorld, "generated.json")));
        string importHash = importedMarker.RootElement.GetProperty("hash").GetString();
        var importedView = new MapGenView { OpenInWorld = view.OpenInWorld, Data = view.Data };
        AddChild(importedView);
        await Frames(2);
        bool importedReopened = importedView.ReopenRun(importedRun);
        Expect("fresh_view_reopens_verified_import", importedReopened && importedView.ResultHash == importHash &&
            importedView.LastWorld == importedWorld && importedView.PreviewShown && importedView.OpenWorldEnabled,
            importedView.StatusText);
        var importedOpen = importedView.FindChildren("*", "Button", true, false).OfType<Button>().Single(b => b.Text == open.Text);

        // Keep an edit in the original World, then open the verified imported result from the fresh view.
        EditorInterface.Singleton.SetMainScreenEditor("World");
        await Frames(3);
        var cell = (X: 20, Y: 20);
        _world.Editor.Altitude(_world.Host.Facet, cell.X, cell.Y, 1);
        int undo = _world.Editor.UndoCount;
        int editedHeight = new WorldData(_world.Host).LandZ(cell.X, cell.Y);
        Press(importedOpen);
        await Frames(3);
        ConfirmationDialog confirm = GuoEditorPlugin.PendingWorldReplace;
        bool asked = confirm != null && confirm.Visible && confirm.DialogText.Contains(Path.GetFileName(world));
        if (asked)
        {
            await Frames(4);
            confirm.GetTexture().GetImage()?.SavePng(Path.Combine(_out, "mapgen_replace_confirm.png"));
            confirm.EmitSignal(AcceptDialog.SignalName.Canceled);
            await Frames(3);
        }
        bool unchanged = Norm(_world.Host.Project.Root) == Norm(world) && _world.Editor.UndoCount == undo &&
            new WorldData(_world.Host).LandZ(cell.X, cell.Y) == editedHeight;
        Expect("open_in_world_confirms_when_history", asked && unchanged && undo > 0, $"asked {asked}, unchanged {unchanged}, undo {undo}");
        Press(importedOpen);
        await Frames(3);
        var accept = GuoEditorPlugin.PendingWorldReplace ?? throw new IOException("No confirmation on retry");
        accept.GetOkButton().EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(() => Norm(_world.Host.Project.Root) == Norm(importedWorld), "opening the verified imported World");
        Expect("accept_opens_verified_import", _world.Host.X == 128 && _world.Host.Y == 128 && _world.Editor.UndoCount == 0,
            $"cell {_world.Host.X},{_world.Host.Y}, undo {_world.Editor.UndoCount}");
        await Frames(4);
        GetViewport().GetTexture().GetImage()?.SavePng(Path.Combine(_out, "mapgen_verified_import_world.png"));
        importedView.QueueFree();
        EditorInterface.Singleton.SetMainScreenEditor(MapGenView.TabName);

        _report["painted_draft"] = new { first, tuned, world, witnesses, mismatch_recovered=true,
            inspected_warning = new[] { 56, 24 }, seededRun, importedRun, importedWorld, importHash, checks };
    }
}
#endif
