#if TOOLS
namespace GUO.Editor;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GUO.Assets;
using GUO.Game.GameObjects;
using GUO.Game.Map;

public partial class EditorSmoke
{
    // A tree, and a crate in a hue, so the two are told apart.
    private const ushort EditTree = 0x0CCA, EditCrate = 0x0E3D;

    /// <summary>
    /// An edit costs what it changes, not what the project holds, and keeps its promises: the log is with the operating
    /// system when the edit returns, a crash loses nothing, a block changed on disk in between is noticed, one stroke is one undo step, blocks
    /// the project drops go back to the install's, the live tier sees the same blocks, and what the map shows is what the block
    /// files (and so the export) hold.
    /// </summary>
    private void VerifyEditApply()
    {
        if (!_world.IsBooted) return;
        var report = new Dictionary<string, object>();
        _worldReport["edit_apply"] = report;
        void Check(string name, bool ok)
        {
            report[name] = ok;
            if (!ok) _failures.Add($"edit apply: {name}");
        }

        try
        {
            EditApplyChecks(report, Check);
        }
        catch (Exception ex)
        {
            _failures.Add($"edit apply threw {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}");
        }
        finally
        {
            try
            {
                _world.Host.CloseProject();
                _world.GoTo(0, OverlayBx * 8, OverlayBy * 8);
            }
            catch (System.IO.IOException ex)
            {
                _failures.Add($"edit apply: the project did not close: {ex.Message}");
            }
        }
    }

    private void EditApplyChecks(Dictionary<string, object> report, Action<string, bool> check)
    {
        WorldHost host = _world.Host;
        WorldEditor editor = _world.Editor;
        var maps = Client.Game.UO.FileManager.Maps;
        _world.GoTo(0, OverlayBx * 8, OverlayBy * 8);
        if (CrashProbe(editor, check)) return;
        string root = Path.Combine(_out, $"world_project_edits{Suffix}");
        if (Directory.Exists(root)) Directory.Delete(root, true);
        WorldProject project = _world.OpenProject(root);
        int height = maps.MapBlocksSize[0, 1];
        const int ax = OverlayBx, ay = OverlayBy, farX = ax + 3;
        int Number(int bx, int by) => bx * height + by;
        Chunk Loaded(int bx, int by) => host.World.Map.GetChunk2(bx, by, load: true);
        IndexMap At(int bx, int by) => maps.GetIndex(0, bx, by);
        bool Same(IndexMap a, IndexMap b) => ReferenceEquals(a.MapFile, b.MapFile) && a.MapAddress == b.MapAddress
            && ReferenceEquals(a.StaticFile, b.StaticFile) && a.StaticAddress == b.StaticAddress && a.StaticCount == b.StaticCount;
        string Text(int bx, int by) => project.BlockText(0, bx, by);
        string Shown(int bx, int by) => WorldProject.BlockContents(WorldProject.Capture(maps, 0, bx, by));
        bool Stamp(int bx, int by, ushort art) => editor.Stamp(0, bx * 8 + 2, by * 8 + 3, 5, art, 0);
        void Toggle(WorldBlock b, int cell) => b.LandId[cell] = (ushort)(b.LandId[cell] == 3 ? 4 : 3);
        bool Has(Chunk chunk, ushort art) => Enumerable.Range(0, 64).Any(i =>
        {
            for (GameObject o = chunk.GetHeadObject(i % 8, i / 8); o != null; o = o.TNext)
                if (o is Static && o.Graphic == art) return true;
            return false;
        });

        var install = new Dictionary<(int, int), IndexMap>();
        var installText = new Dictionary<(int, int), string>();
        for (int bx = ax - 2; bx <= farX + 1; bx++)
        for (int by = ay - 2; by <= ay + 2; by++)
        {
            install[(bx, by)] = At(bx, by);
            installText[(bx, by)] = Shown(bx, by);
            Loaded(bx, by);
        }

        check("edit_path_prepared", WorldEditor.EditsPrepared);

        // The NW install tile takes its bottom corner from the first cell of
        // the next block. Compare all its normals and corners through each transition.
        const int edgeX = 1240, edgeY = 1040;
        const int west = (edgeX >> 3) - 1, north = (edgeY >> 3) - 1;
        var neighbours = new List<(int, int)> { (west, north), (west, north + 1), (west + 1, north) };
        string Border() => SnapshotChunks(neighbours, Loaded);
        string original = Border();
        int z = host.World.Map.GetTileZ(edgeX, edgeY);
        bool Corner(int expected) => Land(Loaded(west, north), 7, 7).YOffsets.Bottom == 4 * expected;
        check("install_corner_edit", editor.Altitude(0, edgeX, edgeY, 5) && Corner(z + 5));
        string raised = Border();
        check("install_corner_undo", editor.Undo() && Corner(z) && Border() == original);
        check("install_corner_redo", editor.Redo() && Border() == raised);
        check("install_neighbours_unowned", host.ApplyOverlay() == 1 && project.BlockCount(0) == 1
            && project.BlockKeys(0).Single() == (west + 1, north + 1));
        host.CloseProject();
        check("install_corner_close", Border() == original);
        project = _world.OpenProject(root);
        check("install_corner_open", Border() == raised);
        _world.GoTo(1, edgeX, edgeY);
        _world.GoTo(0, edgeX, edgeY);
        check("install_corner_facet", Corner(z + 5) && Border() == raised);
        host.CloseProject();
        _world.GoTo(0, ax * 8, ay * 8);
        root += "_edits";
        if (Directory.Exists(root)) Directory.Delete(root, true);
        project = _world.OpenProject(root);

        // --- an edit applies and reloads only what it changed -------------------------------------------------------
        List<int> reloaded = null;
        void Overlay(int facet, List<int> blocks) => reloaded = blocks;
        host.OverlayChanged += Overlay;
        try
        {
            check("stamp_a", Stamp(ax, ay, EditTree));
            check("stamp_far", Stamp(farX, ay, EditTree));
            Land Marked() => Land(Loaded(farX, ay), 4, 4);
            Marked().AllowedToDraw = false; // a reload would make this object, or its recycled self, drawable again
            check("file_on_disk_on_return", Stamp(ax, ay, EditCrate) && File.Exists(project.BlockPath(0, ax, ay))
                && WorldProject.ReadBlock(project.BlockPath(0, ax, ay)).Statics.Any(s => s.Id == EditCrate));
            check("one_edit_applies_one_block", reloaded != null && reloaded.SequenceEqual(new[] { Number(ax, ay) }));
            check("far_block_not_reloaded", !Marked().AllowedToDraw);
            Marked().AllowedToDraw = true;
            check("applied_bytes_are_the_file", Shown(ax, ay) == Text(ax, ay));

            // A height at an edge reaches the project's block that shades against it, and nothing else.
            check("stamp_east", Stamp(ax + 1, ay, EditTree));
            editor.Altitude(0, ax * 8 + 7, ay * 8 + 3, 7);
            check("edge_height_reloads_neighbour", reloaded.Count == 2 && reloaded.Contains(Number(ax, ay)) && reloaded.Contains(Number(ax + 1, ay)));
            editor.Altitude(0, ax * 8 + 3, ay * 8 + 3, 4);
            check("middle_height_reloads_one", reloaded.SequenceEqual(new[] { Number(ax, ay) }));
        }
        finally
        {
            host.OverlayChanged -= Overlay;
        }

        // --- what the map shows is what a full apply shows -----------------------------------------------------------
        foreach (var (dx, dy) in new[] { (-1, -1), (0, -1), (1, -1), (-1, 0), (-1, 1), (0, 1), (1, 1) })
            check($"stamp_round_{dx}_{dy}", Stamp(ax + dx, ay + dy, EditTree));
        var around = install.Keys.ToList();
        bool FullAgrees()
        {
            string incremental = SnapshotChunks(around, Loaded);
            var table = around.ToDictionary(k => k, k => Shown(k.Item1, k.Item2));
            host.ApplyOverlay(); // the whole project again, from disk
            return incremental == SnapshotChunks(around, Loaded) && around.All(k => table[k] == Shown(k.Item1, k.Item2));
        }

        // One block's heights change: the project's blocks round it must shade as after a full apply.
        check("raise_middle", editor.EditBatch(0, Stroke(ax, ay, 1, 1, b =>
        {
            for (int i = 0; i < 64; i++) b.LandZ[i] = (sbyte)(b.LandZ[i] + 5 + i % 3);
        }), "raise one block"));
        check("middle_raise_is_full_apply", FullAgrees());
        check("middle_undo_is_full_apply", editor.Undo() && FullAgrees());
        check("middle_redo_is_full_apply", editor.Redo() && FullAgrees());
        check("stroke", editor.EditBatch(0, Stroke(ax - 1, ay - 1, 3, 3, b =>
        {
            for (int i = 0; i < 64; i++) b.LandZ[i] = (sbyte)(b.LandZ[i] - 3 - i % 4);
            Toggle(b, 0);
            b.Statics.Add(new WorldStatic { Id = EditCrate, X = 1, Y = 6, Z = 9 });
        }), "stroke 3x3"));
        check("stroke_is_full_apply", FullAgrees());
        check("stroke_undo_is_full_apply", editor.Undo() && FullAgrees());
        check("shown_is_files", project.Blocks(0).All(b => Shown(b.Bx, b.By) == Text(b.Bx, b.By)));

        // --- one stroke, one undo step; dropped blocks go back to the install's ------------------------------------
        int free = ay + 6; // a row the project has nothing on
        var before = new Dictionary<(int, int), IndexMap>();
        for (int bx = ax; bx < ax + 8; bx++)
        for (int by = free; by < free + 8; by++)
        {
            before[(bx, by)] = At(bx, by);
            installText[(bx, by)] = Shown(bx, by);
            Loaded(bx, by);
        }

        int undoBefore = editor.UndoCount;
        check("big_stroke", editor.EditBatch(0, Stroke(ax, free, 8, 8, b => Toggle(b, 9)), "paint 64 blocks"));
        check("one_stroke_one_undo_step", editor.UndoCount == undoBefore + 1);
        check("big_stroke_files", before.Keys.All(k => Text(k.Item1, k.Item2) != null
            && WorldProject.ParseBlock(Text(k.Item1, k.Item2)).LandId[9] != WorldProject.ParseBlock(installText[k]).LandId[9]
            && Shown(k.Item1, k.Item2) == Text(k.Item1, k.Item2)));
        check("big_stroke_undone", editor.Undo() && editor.UndoCount == undoBefore);
        check("dropped_blocks_are_the_installs", before.All(k => Text(k.Key.Item1, k.Key.Item2) == null && Same(At(k.Key.Item1, k.Key.Item2), k.Value)
            && Shown(k.Key.Item1, k.Key.Item2) == installText[k.Key]));

        // --- a block changed on disk in between is noticed and kept ------------------------------------------------
        check("edit_before_foreign_change", Stamp(ax, free, EditTree) && editor.EditBatch(0, Stroke(ax + 1, free, 2, 1,
            b => Toggle(b, 1)), "two blocks"));
        string foreign = Text(ax + 2, free).Replace("\"statics\": [", "\"statics\": [ ");
        string mine = Text(ax + 1, free);
        File.WriteAllText(project.BlockPath(0, ax + 2, free), foreign);
        int count = editor.UndoCount;
        check("foreign_change_refuses_stroke_undo", !editor.Undo() && editor.UndoCount == count && Text(ax + 2, free) == foreign && Text(ax + 1, free) == mine);
        check("foreign_change_on_one_block", editor.Stamp(0, ax * 8, free * 8, 5, EditTree, 0) && editor.UndoCount == count + 1);
        File.AppendAllText(project.BlockPath(0, ax, free), "\n");
        check("foreign_change_refuses_one_block_undo", !editor.Undo() && Text(ax, free).EndsWith("\n\n"));

        string journal = Path.Combine(project.Root, ".block-transaction.json");
        string log = Path.Combine(root, ".block-edits.log");
        check("one_block_needs_no_journal", Stamp(ax, free + 1, EditTree) && !File.Exists(journal));
        project.Drain();

        // Pause publication in a project without UI or live readers. Those readers
        // may legitimately drain before a callback returns to this test.
        string pendingRoot = Path.Combine(root, "pending");
        using (var delayed = WorldProject.OpenOrCreate(pendingRoot, _data.ClientData, _data.ClientVersion))
        {
            var isolated = WorldHost.ScratchEditor(delayed);
            string path = delayed.WriteBlock(new WorldBlock());
            string initial = File.ReadAllText(path);
            string pendingLog = Path.Combine(pendingRoot, ".block-edits.log");
            using var paused = new System.Threading.ManualResetEventSlim();
            using var resume = new System.Threading.ManualResetEventSlim();
            delayed.SaveCheckpoint = step =>
            {
                if (step != "logged") return;
                paused.Set();
                resume.Wait(30000);
            };
            try
            {
                bool stamped = isolated.Stamp(0, 0, 0, 0, EditTree, 0);
                string savedText = delayed.BlockText(0, 0, 0);
                check("logged_before_return", stamped && paused.Wait(5000) && new FileInfo(pendingLog).Length > 0
                    && File.ReadAllText(path) == initial && savedText != initial);
                bool refused = false;
                try { using var competing = WorldProject.OpenOrCreate(pendingRoot, "", ""); }
                catch (IOException) { refused = true; }
                check("second_editor_refused_while_writing", refused);
                check("pending_undo_redo", isolated.Undo() && delayed.BlockText(0, 0, 0) == initial
                    && isolated.Redo() && delayed.BlockText(0, 0, 0) == savedText);
            }
            finally
            {
                resume.Set();
                delayed.Drain();
                delayed.SaveCheckpoint = null;
            }
            check("drain_publishes_latest", File.ReadAllText(path) == delayed.BlockText(0, 0, 0)
                && new FileInfo(pendingLog).Length == 0);
        }
        using (new FileStream(log, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            string two = Text(ax, free + 2);
            check("stroke_needs_journal", !editor.EditBatch(0, Stroke(ax, free + 2, 2, 1, b => Toggle(b, 2)), "locked log")
                && Text(ax, free + 2) == two && Text(ax + 1, free + 2) == null);
        }

        // Simulate a failed save after preparation. No history, notification or
        // changed map may escape.
        string saved = Text(ax, ay);
        int history = editor.UndoCount, announced = 0;
        void Announced(int _, List<int> __) => announced++;
        host.OverlayChanged += Announced;
        project.SaveCheckpoint = step =>
        {
            if (step == "prepared") throw new IOException("injected save failure");
        };
        try
        {
            check("failed_save_rolls_back_preparation", !Stamp(ax, ay, EditTree) && Shown(ax, ay) == saved
                && editor.UndoCount == history && announced == 0 && Text(ax, ay) == saved && new FileInfo(log).Length == 0);
        }
        finally
        {
            project.SaveCheckpoint = null;
            host.OverlayChanged -= Announced;
        }

        // Change a block after the save returned but before the worker can publish it.
        string conflictRoot = Path.Combine(root, "conflict");
        using (var conflict = WorldProject.OpenOrCreate(conflictRoot, _data.ClientData, _data.ClientVersion))
        {
            var beforeSave = new WorldProject.BlockSnapshot(0, ax, ay, Text(ax, ay));
            var afterSave = beforeSave with { Text = beforeSave.Text + " " };
            string path = conflict.BlockPath(0, ax, ay);
            conflict.SetBlockText(0, ax, ay, beforeSave.Text);
            conflict.SaveCheckpoint = step =>
            {
                if (step == "logged") File.AppendAllText(path, "external");
            };
            conflict.ReplaceBlocks(new[] { beforeSave }, new[] { afterSave });
            bool failed = false;
            try { conflict.Drain(); }
            catch (IOException) { failed = true; }
            check("writer_preserves_foreign_text", failed && File.ReadAllText(path) == beforeSave.Text + "external");
            failed = false;
            try { conflict.RecoverBlockTransaction(); }
            catch (IOException) { failed = true; }
            check("recovery_preserves_foreign_text", failed && File.ReadAllText(path) == beforeSave.Text + "external");
            File.WriteAllText(path, beforeSave.Text);
            check("recovery_after_conflict", conflict.RecoverBlockTransaction() && File.ReadAllText(path) == afterSave.Text);
        }

        // Older projects can still have a rollback journal.
        check("stamp_for_recovery", Stamp(ax, free + 1, EditCrate));
        project.Drain();
        string oldA = Text(ax, free + 1);
        File.WriteAllText(journal, System.Text.Json.JsonSerializer.Serialize(new[]
        {
            new WorldProject.BlockSnapshot(0, ax, free + 1, oldA),
            new WorldProject.BlockSnapshot(0, ax + 1, free + 1, null),
        }));
        // A stroke cut off half way: one file new, one not yet written.
        File.WriteAllText(project.BlockPath(0, ax, free + 1), oldA.Replace("0x0CCA", "0x0CCB"));
        File.WriteAllText(project.BlockPath(0, ax + 1, free + 1), oldA);
        project = _world.OpenProject(root);
        check("crash_recovered_on_open", !File.Exists(journal) && Text(ax, free + 1) == oldA && Text(ax + 1, free + 1) == null);
        check("recovered_shown", Shown(ax, free + 1) == oldA);

        // --- the live tier gets the blocks as written -----------------------------------------------------------------
        var sent = new List<WorldBlock>();
        void Sent(WorldBlock b) => sent.Add(b);
        Func<bool> connected = editor.LiveConnected;
        editor.BlockWritten += Sent;
        editor.LiveConnected = () => true;
        try
        {
            check("live_stroke", editor.EditBatch(0, Stroke(ax + 3, free, 2, 2, b => Toggle(b, 3)), "live stroke"));
            check("live_sees_the_blocks", sent.Count == 4 && sent.All(b => WorldProject.BlockContents(b) == Text(b.Bx, b.By)));
            editor.LiveConnected = () => false;
            sent.Clear();
            check("live_not_connected_edit", Stamp(ax + 3, free + 3, EditTree) && sent.Count == 0);
        }
        finally
        {
            editor.BlockWritten -= Sent;
            editor.LiveConnected = connected;
        }

        // --- another editor's block, on this facet and on another -------------------------------------------------
        WorldBlock remote = WorldProject.Capture(maps, 0, ax + 2, free + 3);
        remote.Statics.Add(new WorldStatic { Id = EditCrate, X = 4, Y = 4, Z = 3 });
        check("remote_block_shown", editor.ApplyRemote(remote, "smoke") && Shown(ax + 2, free + 3) == Text(ax + 2, free + 3)
            && Has(Loaded(ax + 2, free + 3), EditCrate));
        WorldBlock other = WorldProject.Capture(maps, 1, ax, ay);
        Toggle(other, 0);
        check("remote_other_facet", editor.ApplyRemote(other, "smoke") && WorldProject.Capture(maps, 1, ax, ay).LandId[0] != other.LandId[0]);
        _world.GoTo(1, ax * 8, ay * 8);
        check("remote_other_facet_shown_there", WorldProject.Capture(maps, 1, ax, ay).LandId[0] == other.LandId[0]);
        _world.GoTo(0, ax * 8, ay * 8);
        check("back_and_edit", Stamp(ax, ay, EditTree) && Shown(ax, ay) == Text(ax, ay));

        if (GUO.IO.MMFileReader.UseMemoryMap)
        {
            string stale = At(ax, ay).MapFile.FilePath;
            project.ScratchRead = bytes => bytes[0] ^= 1;
            try
            {
                check("stale_mapping_replaced", Stamp(ax, ay, EditTree) && At(ax, ay).MapFile.FilePath != stale
                    && !File.Exists(stale) && Shown(ax, ay) == Text(ax, ay) && Shown(farX, ay) == Text(farX, ay));
            }
            finally { project.ScratchRead = null; }
        }

        // --- a full scratch file is replaced, with the current bytes only ------------------------------------------
        string first = At(ax, ay).MapFile.FilePath;
        WorldBlock heavy = WorldProject.Capture(maps, 0, ax, free + 4);
        for (int i = 0; i < 1000; i++) heavy.Statics.Add(new WorldStatic { Id = EditTree, X = (byte)(i % 8), Y = (byte)(i / 8 % 8), Z = (sbyte)(i % 100) });
        for (int n = 0; n < 160; n++)
        {
            heavy.LandId[0] = (ushort)(3 + n % 2);
            editor.ApplyRemote(heavy, "smoke");
        }

        check("full_scratch_replaced", At(ax, ay).MapFile.FilePath != first && Shown(ax, ay) == Text(ax, ay)
            && Shown(ax, free + 4) == Text(ax, free + 4) && !File.Exists(first));

        // --- the status line counts the project's blocks without reading one -----------------------------------------
        const System.Reflection.BindingFlags Hidden = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var label = (Godot.Label)typeof(WorldView).GetField("_status", Hidden)!.GetValue(_world)!;
        System.Reflection.MethodInfo refresh = typeof(WorldView).GetMethod("UpdateStatus", Hidden)!;
        bool counted;
        using (new FileStream(project.BlockPath(0, ax, ay), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            label.Text = ""; // or another message's four-second hold skips the count
            try { refresh.Invoke(_world, null); counted = label.Text.Contains("blocks here"); }
            catch (System.Reflection.TargetInvocationException) { counted = false; }
        }

        check("status_line_reads_no_block_file", counted);

        // --- the frame after an edit draws the reloaded block --------------------------------------------------------
        System.Reflection.FieldInfo fade = typeof(GUO.Game.Scenes.GameScene).GetField("_alphaTimer", Hidden)!;
        fade.SetValue(_world.Host.Scene, long.MaxValue); // as if the fade had only just stepped
        check("stamp_for_fade", Stamp(ax, ay, EditTree));
        check("next_frame_draws_the_reloaded_block", (long)fade.GetValue(_world.Host.Scene)! == 0);
        fade.SetValue(_world.Host.Scene, 0L);

        // --- the cost of one edit does not grow with the project ----------------------------------------------------
        string costRoot = Path.Combine(_out, $"world_project_cost{Suffix}");
        if (Directory.Exists(costRoot)) Directory.Delete(costRoot, true);
        project = _world.OpenProject(costRoot);
        check("cost_project_one_block", Stamp(ax, ay, EditTree));
        double one = PlaceOneCost(ax, ay, report, "one_block");
        Directory.CreateDirectory(Path.GetDirectoryName(project.BlockPath(0, 0, 0)));
        for (int i = 0; i < 2000; i++)
        {
            int bx = 300 + i % 45, by = 100 + i / 45;
            File.WriteAllText(project.BlockPath(0, bx, by), WorldProject.BlockContents(WorldProject.Capture(maps, 0, bx, by)));
        }

        host.ApplyOverlay();
        double many = PlaceOneCost(ax, ay, report, "2001_blocks");
        report["place_one_ratio_2001_to_1"] = Math.Round(many / one, 2);
        check("cost_does_not_grow_with_project", many <= one * 1.5 + 0.3);

        VerifyEditSaves(root, check);
    }

    // tools/editor_smoke/save_crash.py launches a dedicated headless editor for each kill point.
    private bool CrashProbe(WorldEditor editor, Action<string, bool> check)
    {
        string[] args = Godot.OS.GetCmdlineUserArgs();
        int at = Array.IndexOf(args, "--guo-save-crash");
        if (at < 0 || !Headless) return false;
        string target = args[at + 1];
        string folder = Path.Combine(_out, "crash-project");
        var project = _world.OpenProject(folder);
        const int x = OverlayBx, y = OverlayBy;
        if (target == "verify")
        {
            for (int i = 0; i < 2; i++)
                check($"crash_block_{i}", project.BlockText(0, x + i, y) == File.ReadAllText(Path.Combine(_out, $"expected{i}")));
            check("cut_after_recovery", new FileInfo(Path.Combine(folder, ".block-edits.log")).Length == 0);
            return true;
        }
        using var returned = new System.Threading.ManualResetEventSlim();
        project.SaveCheckpoint = step =>
        {
            if (step != target || !returned.Wait(15000)) return;
            File.WriteAllText(Path.Combine(_out, "reached"), step);
            System.Diagnostics.Process.GetCurrentProcess().Kill();
        };
        var edits = Stroke(x, y, 2, 1, b => b.LandZ[0] ^= 7);
        if (!editor.EditBatch(0, edits, "crash test")) throw new IOException("Crash edit refused.");
        for (int i = 0; i < 2; i++)
            File.WriteAllText(Path.Combine(_out, $"expected{i}"), WorldProject.BlockContents(
                WorldProject.Capture(Client.Game.UO.FileManager.Maps, 0, x + i, y)));
        if (target == "returned") // the edit has just returned: the writer has not been waited for
        {
            File.WriteAllText(Path.Combine(_out, "reached"), target);
            System.Diagnostics.Process.GetCurrentProcess().Kill();
        }
        returned.Set();
        project.Drain();
        throw new IOException("Crash checkpoint was not reached.");
    }

    // The main thread's processor time for one stamp, the median of 15, each taken back again.
    private double PlaceOneCost(int bx, int by, Dictionary<string, object> report, string name)
    {
        WorldEditor editor = _world.Editor;
        double perMs = BenchThreadTime.UnitsPerMs();
        if (perMs <= 0) perMs = 4_000_000;
        var costs = new List<double>();
        for (int i = 0; i < 18; i++)
        {
            ulong start = BenchThreadTime.Stamp();
            editor.Stamp(0, bx * 8 + 4, by * 8 + 4, 5, EditTree, 0);
            ulong end = BenchThreadTime.Stamp();
            if (i >= 3) costs.Add((end - start) / perMs);
            editor.Undo();
        }

        costs.Sort();
        double median = costs[costs.Count / 2];
        report[$"place_one_cpu_ms_{name}"] = Math.Round(median, 3);
        return median;
    }

    private static Dictionary<(int, int), Action<WorldBlock>> Stroke(int bx, int by, int w, int h, Action<WorldBlock> change)
    {
        var edits = new Dictionary<(int, int), Action<WorldBlock>>();
        for (int x = bx; x < bx + w; x++)
        for (int y = by; y < by + h; y++) edits[(x, y)] = change;
        return edits;
    }

    private static Land Land(Chunk chunk, int x, int y)
    {
        for (GameObject o = chunk.GetHeadObject(x, y); o != null; o = o.TNext)
            if (o is Land land) return land;
        return null;
    }

    // Every loaded object of these blocks as the renderer sees it: what two ways of applying must agree on.
    private static string SnapshotChunks(List<(int, int)> blocks, Func<int, int, Chunk> load)
    {
        var all = new System.Text.StringBuilder();
        foreach (var (bx, by) in blocks)
        {
            Chunk chunk = load(bx, by);
            all.Append($"block {bx},{by}\n");
            for (int x = 0; x < 8; x++)
            for (int y = 0; y < 8; y++)
            for (GameObject o = chunk.GetHeadObject(x, y); o != null; o = o.TNext)
            {
                all.Append($"{o.GetType().Name} {o.Graphic} {o.Hue} {o.X},{o.Y},{o.Z}");
                if (o is Land land)
                    all.Append($" {land.IsStretched} {land.AverageZ} {land.MinZ} {land.YOffsets.Top} {land.YOffsets.Right} {land.YOffsets.Left} {land.YOffsets.Bottom} {land.NormalTop} {land.NormalRight} {land.NormalLeft} {land.NormalBottom}");
                all.Append('\n');
            }
        }

        return all.ToString();
    }
}
#endif
