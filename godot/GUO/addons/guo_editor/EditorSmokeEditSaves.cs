#if TOOLS
namespace GUO.Editor;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GUO.Assets;
using GUO.Game.Map;

public partial class EditorSmoke
{
    /// <summary>
    /// How an edit is saved (ADR-0011): no edit, undo or redo waits for the disk, the block files follow once the editing
    /// pauses, a failure is said and locks nobody in, and a failed edit leaves nothing behind.
    /// </summary>
    private void VerifyEditSaves(string root, Action<string, bool> check)
    {
        // One part that throws is reported, and the parts after it still run.
        void Part(string name, Action<string, Action<string, bool>> part)
        {
            try
            {
                part(root, check);
            }
            catch (Exception ex)
            {
                _failures.Add($"edit saves: {name} threw {ex.GetType().Name}: {ex.Message}");
                check($"{name}_ran", false);
            }
        }

        Part("saves_without_waiting", SavesWithoutWaiting);
        Part("saves_in_pauses", SavesInPauses);
        Part("saves_after_trouble", SavesAfterTrouble);
        Part("half_applied_edit", HalfAppliedEdit);
        Part("other_window", OtherWindow);
        Part("independent_saves", IndependentSaves);
        Part("save_io_failures", SaveIoFailures);
        Part("remote_failure", RemoteFailure);
        Part("failed_save_in_the_world", FailedSaveInTheWorld);
    }

    // A project of its own with one block on disk, edited with no game or scene behind it.
    private WorldProject SaveProject(string folder, out WorldEditor editor)
    {
        var project = WorldProject.OpenOrCreate(folder, _data.ClientData, _data.ClientVersion);
        project.WriteBlock(new WorldBlock());
        editor = WorldHost.ScratchEditor(project);
        return project;
    }

    private static string OneBlockFile(string folder) => Path.Combine(folder, "blocks", "0", "0_0.json");
    private static string EditLog(string folder) => Path.Combine(folder, ".block-edits.log");
    private static bool PlaceTree(WorldEditor editor) => editor.Stamp(0, 1, 1, 0, EditTree, 0);

    private static bool SaveArrives(Func<bool> done, int ms)
    {
        var waited = Stopwatch.StartNew();
        while (!done())
        {
            if (waited.ElapsedMilliseconds > ms) return false;
            Thread.Sleep(10);
        }
        return true;
    }

    private static bool Opens(string folder)
    {
        try
        {
            using var project = WorldProject.OpenOrCreate(folder, "", "");
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    private void SavesWithoutWaiting(string root, Action<string, bool> check)
    {
        string folder = Path.Combine(root, "no_wait");
        using (var project = SaveProject(folder, out var editor))
        {
            string initial = File.ReadAllText(OneBlockFile(folder));
            var steps = new ConcurrentQueue<string>();
            using var flushing = new ManualResetEventSlim();
            using var resume = new ManualResetEventSlim();
            project.SaveCheckpoint = step =>
            {
                steps.Enqueue(step);
                if (step != "flush" || flushing.IsSet) return;
                flushing.Set(); // a disk that takes its time
                resume.Wait(10000);
            };
            try
            {
                var clock = Stopwatch.StartNew();
                bool stamped = PlaceTree(editor);
                long returned = clock.ElapsedMilliseconds;
                check("edit_returns_before_the_physical_flush", stamped && returned < 2000 && flushing.Wait(5000)
                    && project.LogBytes > 0 && File.ReadAllText(OneBlockFile(folder)) == initial
                    && project.BlockText(0, 0, 0) != initial);
                clock.Restart();
                check("undo_redo_do_not_wait_for_the_flush", editor.Undo() && editor.Redo()
                    && clock.ElapsedMilliseconds < 2000);
            }
            finally
            {
                resume.Set();
                project.Drain();
                project.SaveCheckpoint = null;
            }

            var order = steps.ToList();
            check("log_flushed_before_the_block_files", order.Contains("flushed") && order.Contains("block")
                && order.IndexOf("flushed") < order.IndexOf("block"));
        }

        folder = Path.Combine(root, "flush_fails");
        using (var project = SaveProject(folder, out var editor))
        {
            string initial = File.ReadAllText(OneBlockFile(folder));
            project.SaveCheckpoint = step =>
            {
                if (step == "flush") throw new IOException("injected flush failure");
            };
            bool stamped = PlaceTree(editor);
            string saved = project.BlockText(0, 0, 0);
            check("failed_flush_is_reported_at_once", stamped && SaveArrives(() => project.SaveFailure != null, 1000)
                && project.TakeSaveFailure() != null && project.TakeSaveFailure() == null);
            check("failed_flush_keeps_the_edit_in_memory_and_log", saved != initial && project.BlockText(0, 0, 0) == saved
                && File.ReadAllText(OneBlockFile(folder)) == initial && project.LogBytes > 0 && !PlaceTree(editor));
            project.SaveCheckpoint = null;
            check("reload_recovers_after_a_failed_flush", project.RecoverBlockTransaction() && project.SaveFailure == null
                && File.ReadAllText(OneBlockFile(folder)) == saved);
        }
    }

    private void SavesInPauses(string root, Action<string, bool> check)
    {
        string folder = Path.Combine(root, "quiet");
        using (var project = SaveProject(folder, out var editor))
        {
            string initial = File.ReadAllText(OneBlockFile(folder));
            int published = 0;
            project.SaveCheckpoint = step =>
            {
                if (step == "block") Interlocked.Increment(ref published);
            };
            bool stamped = true;
            for (int i = 0; i < 5; i++) stamped &= PlaceTree(editor);
            Thread.Sleep(120);
            check("block_files_wait_for_a_pause", stamped && Volatile.Read(ref published) == 0
                && File.ReadAllText(OneBlockFile(folder)) == initial && project.LogBytes > 0);
            check("a_pause_writes_each_block_once_and_cuts_the_log", SaveArrives(() => project.LogBytes == 0, 3000)
                && published == 1 && File.ReadAllText(OneBlockFile(folder)) == project.BlockText(0, 0, 0));
            project.SaveCheckpoint = null;
        }

        folder = Path.Combine(root, "busy");
        using (var project = SaveProject(folder, out var editor))
        {
            var clock = new Stopwatch();
            long first = -1;
            project.SaveCheckpoint = step =>
            {
                if (step == "flush") Thread.Sleep(145); // more edits arrive during every flush
                if (step == "block") Interlocked.CompareExchange(ref first, clock.ElapsedMilliseconds, -1);
            };
            clock.Start();
            bool edited = PlaceTree(editor);
            for (int i = 0; clock.ElapsedMilliseconds < 3000; i++)
            {
                Thread.Sleep(100);
                edited &= i % 2 == 0 ? editor.Undo() : editor.Redo();
            }

            long at = Interlocked.Read(ref first);
            check("editing_without_a_pause_is_written_after_two_seconds", edited && at >= 1800 && at < 2800);
            project.Drain();
            project.SaveCheckpoint = null;
        }
    }

    private void SavesAfterTrouble(string root, Action<string, bool> check)
    {
        // Two edits logged, the writer stopped before the block files.
        string folder = Path.Combine(root, "torn");
        string block = OneBlockFile(folder), log = EditLog(folder), initial, first;
        {
            var project = SaveProject(folder, out var editor);
            initial = File.ReadAllText(block);
            project.SaveCheckpoint = step =>
            {
                if (step == "logged") throw new IOException("stopped before the block files");
            };
            PlaceTree(editor);
            first = project.BlockText(0, 0, 0);
            editor.Stamp(0, 2, 2, 0, EditCrate, 0);
            SaveArrives(() => project.SaveFailure != null, 3000);
            try { project.Dispose(); }
            catch (IOException ex) { _failures.Add($"edit saves: closing a failed project threw: {ex.Message}"); }
        }

        byte[] whole = File.ReadAllBytes(log);
        int second = BitConverter.ToInt32(whole, 0) + 32;
        // A power cut can leave a record at its full length with old bytes or zeros for data.
        byte[] Torn(int at)
        {
            var bytes = (byte[])whole.Clone();
            Array.Clear(bytes, at + 8, BitConverter.ToInt32(whole, at) - 8);
            return bytes;
        }

        foreach (int length in new[] { 0, second - 31, whole.Length, int.MaxValue })
        {
            byte[] damaged = (byte[])whole.Clone();
            BitConverter.GetBytes(length).CopyTo(damaged, 0);
            File.WriteAllBytes(log, damaged);
            check($"damaged_length_{length}_preserves_both_records", !Opens(folder)
                && File.ReadAllText(block) == initial && File.ReadAllBytes(log).SequenceEqual(damaged)
                && Directory.GetFiles(folder, ".block-edits.log.damaged-*").Any(f => File.ReadAllBytes(f).SequenceEqual(damaged)));
        }

        // Rebuild a pre-tag record, including its old checksum.
        byte[] legacy = whole[..(second - 4)];
        Array.Copy(whole, 8, legacy, 4, second - 40);
        BitConverter.GetBytes(legacy.Length - 32).CopyTo(legacy, 0);
        System.Security.Cryptography.SHA256.HashData(legacy.AsSpan(0, legacy.Length - 32)).CopyTo(legacy, legacy.Length - 32);
        File.WriteAllBytes(log, legacy.Concat(legacy[..^1]).ToArray());
        check("legacy_record_and_short_checksum", Opens(folder) && File.ReadAllText(block) == first);
        File.WriteAllText(block, initial);

        byte[] hidden = (byte[])whole.Clone();
        int falseSize = hidden.Length - 32;
        BitConverter.GetBytes(falseSize).CopyTo(hidden, 0);
        BitConverter.GetBytes(falseSize | 0x40000000).CopyTo(hidden, 4);
        File.WriteAllBytes(log, hidden);
        check("good_record_inside_false_frame", !Opens(folder) && File.ReadAllBytes(log).SequenceEqual(hidden)
            && File.ReadAllText(block) == initial);

        File.WriteAllBytes(log, Torn(0));
        check("damaged_record_before_a_good_one_is_refused", !Opens(folder) && File.ReadAllText(block) == initial
            && new FileInfo(log).Length == whole.Length);
        File.WriteAllBytes(log, whole[..^1]);
        check("short_last_record_keeps_first", Opens(folder) && File.ReadAllText(block) == first);
        File.WriteAllText(block, initial);
        File.WriteAllBytes(log, Torn(second));
        check("torn_last_record_of_full_length_is_ignored", Opens(folder) && File.ReadAllText(block) == first
            && new FileInfo(log).Length == 0);

        // A block changed by something else while the edits were waiting.
        File.WriteAllText(block, initial + "external");
        File.WriteAllBytes(log, whole);
        string message = null;
        try { using var project = WorldProject.OpenOrCreate(folder, "", ""); }
        catch (IOException ex) { message = ex.Message; }
        check("recovery_conflict_names_the_files_and_what_to_do", message != null && message.Contains(block)
            && message.Contains(log) && message.Contains("move the log") && File.ReadAllText(block) == initial + "external");
        File.Move(log, log + ".kept");
        check("moving_the_log_aside_opens_the_project", Opens(folder));

        folder = Path.Combine(root, "locked_block");
        using (var project = SaveProject(folder, out var editor))
        {
            bool stamped = PlaceTree(editor);
            var held = new FileStream(OneBlockFile(folder), FileMode.Open, FileAccess.Read, FileShare.None);
            var clock = Stopwatch.StartNew();
            Task release = Task.Delay(800).ContinueWith(_ => held.Dispose());
            bool written;
            try
            {
                project.Drain();
                written = true;
            }
            catch (IOException) { written = false; }
            long took = clock.ElapsedMilliseconds;
            release.Wait();
            check("short_lock_on_a_block_file_is_waited_for", stamped && written && took >= 700
                && File.ReadAllText(OneBlockFile(folder)) == project.BlockText(0, 0, 0));
        }

        folder = Path.Combine(root, "second_editor");
        SaveProject(folder, out _).Dispose();
        {
            var held = new FileStream(EditLog(folder), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            Task release = Task.Delay(500).ContinueWith(_ => held.Dispose());
            check("second_editor_waits_for_a_short_save", Opens(folder));
            release.Wait();
        }

        folder = Path.Combine(root, "scratch_left");
        SaveProject(folder, out _).Dispose();
        {
            string cache = Path.Combine(folder, ".cache");
            Directory.CreateDirectory(cache);
            string left = Path.Combine(cache, "overlay_map0_killed_1.bin");
            string used = Path.Combine(cache, "overlay_map0_other_1.bin");
            File.WriteAllText(left, "x");
            using var other = new FileStream(used, FileMode.Create, FileAccess.ReadWrite, FileShare.ReadWrite);
            check("leftover_scratch_files_are_deleted_on_open", Opens(folder) && !File.Exists(left) && File.Exists(used));
        }
    }

    private void OtherWindow(string root, Action<string, bool> check)
    {
        const int x = OverlayBx, y = OverlayBy;
        WorldEditor editor = _world.Editor;
        var maps = Client.Game.UO.FileManager.Maps;
        string folder = Path.Combine(root, "windows");
        _world.Host.CloseProject();
        _world.GoTo(0, x * 8, y * 8);
        string Shown(int bx) => WorldProject.BlockContents(WorldProject.Capture(maps, 0, bx, y));
        string install = Shown(x);
        WorldProject project = _world.OpenProject(folder);
        bool Stamp(int cell) => editor.Stamp(0, x * 8 + cell, y * 8, 5, EditTree, 0);
        bool first = Stamp(0);
        project.Drain();
        using var other = WorldProject.OpenOrCreate(folder, "", "");
        void Remove(int bx)
        {
            var before = new WorldProject.BlockSnapshot(0, bx, y, other.BlockText(0, bx, y));
            other.ReplaceBlocks(new[] { before }, new[] { before with { Text = null } });
            other.Drain();
        }
        Remove(x);
        string message = "";
        void Notice(string what) => message = what;
        editor.Changed += Notice;
        try
        {
            check("another_undo_refreshes_before_deriving", first && !Stamp(1) && editor.UndoCount == 1
                && editor.RedoCount == 0 && Shown(x) == install && project.BlockText(0, x, y) == null
                && message.Contains("another window") && message.Contains("again"));
            check("retry_never_resurrects_removed_static", Stamp(1) && Shown(x) == project.BlockText(0, x, y)
                && WorldProject.ParseBlock(Shown(x)).Statics.Count == WorldProject.ParseBlock(install).Statics.Count + 1);
            project.Drain();
            string mine = Shown(x);
            var replacement = WorldProject.ParseBlock(mine);
            replacement.LandZ[7] ^= 1;
            other.WriteBlock(replacement);
            int depth = editor.UndoCount;
            check("undo_refreshes_replaced_block", !editor.Undo() && editor.UndoCount == depth
                && Shown(x) == WorldProject.BlockContents(replacement) && !editor.Undo());
            other.SetBlockText(0, x, y, mine);
            check("undo_only_retries_on_matching_history", !editor.Undo() && editor.Undo() && Shown(x) == install);
            project.Drain();
            var border = WorldProject.Capture(maps, 0, x + 1, y);
            border.LandZ[0] ^= 1;
            other.WriteBlock(border);
            check("redo_checks_border", !editor.Redo() && editor.RedoCount == 1 && Shown(x) == install
                && Shown(x + 1) == WorldProject.BlockContents(border) && editor.Redo());
            project.Drain();
            Remove(x + 1);
            bool derived = false;
            check("changed_border_precedes_callback", !editor.Edit(0, x, y, b => { derived = true; b.LandZ[0]++; }, "border")
                && !derived && Shown(x) == mine);

            other.WriteBlock(border);
            const System.Reflection.BindingFlags Hidden = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var label = (Godot.Label)typeof(WorldView).GetField("_status", Hidden)!.GetValue(_world)!;
            var pointer = typeof(WorldHost).GetField("_pointerOnView", Hidden)!;
            object wasOnView = pointer.GetValue(_world.Host);
            WorldTool tool = _world.Tool;
            try
            {
                _world.Tool = WorldTool.Raise;
                pointer.SetValue(_world.Host, true);
                GUO.Game.SelectedObject.Object = Land(_world.Host.World.Map.GetChunk2(x, y, true), 2, 2);
                label.Text = "";
                string answer = _world.ApplyTool();
                check("click_keeps_repeat_message", answer.Contains("another window") && label.Text.Contains("again")
                    && Shown(x) == mine);
            }
            finally
            {
                GUO.Game.SelectedObject.Object = null;
                pointer.SetValue(_world.Host, wasOnView);
                _world.Tool = tool;
            }
            Remove(x + 1);
            label.Text = "";
            _world.ApplyBrushForSmoke(new WorldBrush { Operation = "Flatten", Land = true,
                Height = WorldProject.ParseBlock(mine).LandZ[0] }, new[] { (x * 8, y * 8) });
            check("brush_checks_border_before_noop_plan", label.Text.Contains("another window")
                && label.Text.Contains("again") && Shown(x) == mine);

            // Nobody can look at the map and click again for a block that comes from the shard.
            border = WorldProject.Capture(maps, 0, x + 1, y);
            border.LandZ[0] ^= 1;
            other.WriteBlock(border);
            var incoming = WorldProject.ParseBlock(mine);
            incoming.LandZ[9] ^= 1;
            check("remote_block_beside_another_windows_change", editor.ApplyRemote(incoming, "neighbour")
                && Shown(x) == WorldProject.BlockContents(incoming) && project.BlockText(0, x, y) == Shown(x)
                && Shown(x + 1) == WorldProject.BlockContents(border));
            project.Drain();

            // A block file changed by something that is no editor: the first click shows it, the second one edits it.
            var outside = WorldProject.ParseBlock(project.BlockText(0, x, y));
            outside.LandZ[3] ^= 1;
            File.WriteAllText(project.BlockPath(0, x, y), WorldProject.BlockContents(outside));
            check("a_file_changed_outside_shows_at_the_first_click", !Stamp(2) && message.Contains("again")
                && Shown(x) == WorldProject.BlockContents(outside));
            check("and_can_be_edited_at_the_second", Stamp(2) && Shown(x) == project.BlockText(0, x, y)
                && WorldProject.ParseBlock(Shown(x)).LandZ[3] == outside.LandZ[3]);
            project.Drain();
        }
        finally { editor.Changed -= Notice; }
    }

    private void RemoteFailure(string root, Action<string, bool> check)
    {
        const int x = OverlayBx, y = OverlayBy;
        _world.Host.CloseProject();
        _world.GoTo(0, x * 8, y * 8);
        var maps = Client.Game.UO.FileManager.Maps;
        var project = _world.OpenProject(Path.Combine(root, "remote"));
        WorldEditor editor = _world.Editor;
        var incoming = WorldProject.Capture(maps, 0, x, y);
        string initial = WorldProject.BlockContents(incoming);
        incoming.Statics.Add(new WorldStatic { Id = EditTree });
        int echoes = 0;
        string message = "";
        void Echo(WorldBlock _) => echoes++;
        void Notice(string what) => message = what;
        var connected = editor.LiveConnected;
        editor.LiveConnected = () => true;
        editor.BlockWritten += Echo;
        editor.Changed += Notice;
        string obstruction = project.ScratchPath(0, 1);
        Directory.CreateDirectory(obstruction);
        project.ScratchRead = bytes => bytes[0] ^= 1;
        string Shown() => WorldProject.BlockContents(WorldProject.Capture(maps, 0, x, y));
        try
        {
            bool refused = !editor.ApplyRemote(incoming, "neighbour");
            project.Drain();
            check("remote_failure_keeps_map_and_files", refused && message.Contains("neighbour") && echoes == 0
                && editor.UndoCount == 0 && Shown() == initial && project.BlockText(0, x, y) == null);
            Directory.Delete(obstruction);
            project.ScratchRead = null;
            bool accepted = editor.ApplyRemote(incoming, "neighbour");
            project.Drain();
            check("remote_retry_without_echo_or_history", accepted && echoes == 0 && editor.UndoCount == 0
                && Shown() == WorldProject.BlockContents(incoming) && Shown() == project.BlockText(0, x, y));
            check("local_after_remote", editor.Altitude(0, x * 8 + 16, y * 8, 1) && echoes == 1 && editor.UndoCount == 1
                && Shown() == project.BlockText(0, x, y));
        }
        finally
        {
            editor.LiveConnected = connected;
            editor.BlockWritten -= Echo;
            editor.Changed -= Notice;
            project.ScratchRead = null;
            if (Directory.Exists(obstruction)) Directory.Delete(obstruction);
        }
    }

    private void IndependentSaves(string root, Action<string, bool> check)
    {
        string folder = Path.Combine(root, "slow_publish");
        using var project = SaveProject(folder, out var editor);
        using var started = new ManualResetEventSlim();
        using var later = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        project.SaveCheckpoint = step =>
        {
            if (OperatingSystem.IsWindows() ? step == "retry" : step == "logged")
            {
                started.Set();
                release.Wait(10000);
            }
            if (step == "flushed" && started.IsSet) later.Set();
        };
        try
        {
            using var held = new FileStream(OneBlockFile(folder), FileMode.Open, FileAccess.Read, FileShare.Read);
            bool added = PlaceTree(editor) && started.Wait(5000) && PlaceTree(editor);
            check("new_records_flush_during_slow_publication", added && later.Wait(2000) && project.LogBytes > 0);
        }
        finally { release.Set(); }
        project.Drain();
        check("slow_publication_drains_latest", WorldProject.ReadBlock(OneBlockFile(folder)).Statics.Count == 2);

        // The first edit of a map, taken back before it was ever saved: there is no file to remove, and no folder either.
        using var fresh = WorldProject.OpenOrCreate(Path.Combine(root, "first_edit_undone"), _data.ClientData, _data.ClientVersion);
        var none = new WorldProject.BlockSnapshot(3, 1, 1, null);
        var one = none with { Text = WorldProject.BlockContents(new WorldBlock { Facet = 3, Bx = 1, By = 1 }) };
        fresh.ReplaceBlocks(new[] { none }, new[] { one });
        fresh.ReplaceBlocks(new[] { one }, new[] { none });
        fresh.Drain();
        check("first_edit_undone_before_it_was_saved", fresh.SaveFailure == null && fresh.LogBytes == 0 && fresh.BlockText(3, 1, 1) == null);
    }

    private void SaveIoFailures(string root, Action<string, bool> check)
    {
        foreach (string point in new[] { "append", "stage", "replace" })
        {
            string folder = Path.Combine(root, "io_" + point);
            using var project = SaveProject(folder, out var editor);
            string initial = File.ReadAllText(OneBlockFile(folder));
            project.SaveCheckpoint = step =>
            {
                if (step == point) throw new IOException("injected disk full");
            };
            bool accepted = PlaceTree(editor);
            bool failed = false;
            try { project.Drain(); }
            catch (IOException) { failed = true; }
            project.SaveCheckpoint = null;
            string latest = project.BlockText(0, 0, 0);
            bool intact = File.ReadAllText(OneBlockFile(folder)) == initial;
            if (point == "append")
                check("append_error_rolls_back", !accepted && !failed && intact && project.LogBytes == 0
                    && latest == initial && editor.UndoCount == 0 && PlaceTree(editor));
            else
                check($"{point}_error_recovers", accepted && failed && intact && latest != initial && project.LogBytes > 0
                    && project.RecoverBlockTransaction() && File.ReadAllText(OneBlockFile(folder)) == latest);
        }
    }

    private void FailedSaveInTheWorld(string root, Action<string, bool> check)
    {
        WorldHost host = _world.Host;
        var maps = Client.Game.UO.FileManager.Maps;
        const int x = OverlayBx, y = OverlayBy;
        host.CloseProject();
        _world.GoTo(0, x * 8, y * 8);
        IndexMap install = maps.GetIndex(0, x, y);
        string folder = Path.Combine(root, "failed_writer");
        WorldProject project = _world.OpenProject(folder);
        bool Stamp(ushort art) => _world.Editor.Stamp(0, x * 8 + 2, y * 8 + 3, 5, art, 0);
        bool stamped = Stamp(EditTree);
        string file = project.BlockPath(0, x, y);
        project.SaveCheckpoint = step =>
        {
            if (step == "logged") File.AppendAllText(file, "external");
        };
        stamped &= Stamp(EditCrate);
        SaveArrives(() => project.SaveFailure != null, 3000);

        const System.Reflection.BindingFlags Hidden = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var label = (Godot.Label)typeof(WorldView).GetField("_status", Hidden)!.GetValue(_world)!;
        label.Text = "";
        _world._Process(0);
        check("failed_save_is_on_the_status_line_at_once", stamped && label.Text.StartsWith("Could not save to disk"));

        bool switched;
        try
        {
            _world.GoTo(1, x * 8, y * 8);
            _world.GoTo(0, x * 8, y * 8);
            switched = WorldProject.BlockContents(WorldProject.Capture(maps, 0, x, y)) == project.BlockText(0, x, y);
        }
        catch (IOException) { switched = false; }
        check("facet_switch_after_a_failed_save", switched);

        bool closed;
        try
        {
            host.CloseProject();
            IndexMap now = maps.GetIndex(0, x, y);
            closed = host.Project == null && host.CloseWarning != null && ReferenceEquals(now.MapFile, install.MapFile)
                && now.MapAddress == install.MapAddress && new FileInfo(EditLog(folder)).Length > 0;
        }
        catch (IOException) { closed = false; }
        check("failed_writer_lets_the_project_close", closed);
    }

    // A failure part way through an edit, an undo and a redo: all of it or none, on the map, in the history and on disk.
    private void HalfAppliedEdit(string root, Action<string, bool> check)
    {
        WorldHost host = _world.Host;
        WorldEditor editor = _world.Editor;
        var maps = Client.Game.UO.FileManager.Maps;
        const int x = OverlayBx, y = OverlayBy;
        host.CloseProject();
        _world.GoTo(0, x * 8, y * 8);
        WorldProject project = _world.OpenProject(Path.Combine(root, "half"));
        var blocks = new List<(int, int)> { (x, y), (x + 1, y) };
        Chunk Loaded(int bx, int by) => host.World.Map.GetChunk2(bx, by, load: true);
        string Screen() => SnapshotChunks(blocks, Loaded);
        string Texts() => string.Concat(blocks.Select(b => project.BlockText(0, b.Item1, b.Item2)));
        string Shown() => string.Concat(blocks.Select(b => WorldProject.BlockContents(WorldProject.Capture(maps, 0, b.Item1, b.Item2))));
        bool Change(int cell) => editor.EditBatch(0, Stroke(x, y, 2, 1, b => b.LandZ[cell] += 7), "two blocks");

        // Two edits, so that an undo puts the project's own blocks back and not the install's.
        bool ready = Change(8) && Change(9);
        // Every applied block then takes a new scratch file, and something stands where the second one belongs.
        project.ScratchRead = bytes => bytes[0] ^= 1;
        int announced = 0;
        void Announced(int _, List<int> __) => announced++;
        host.OverlayChanged += Announced;
        bool Refused(Func<bool> act, params int[] ahead)
        {
            string screen = Screen(), texts = Texts(), shown = Shown();
            int undo = editor.UndoCount, redo = editor.RedoCount, told = announced;
            var inTheWay = ahead.Select(n => project.ScratchPath(0, n)).ToList();
            inTheWay.ForEach(path => Directory.CreateDirectory(path));
            bool done = act();
            inTheWay.ForEach(path => Directory.Delete(path));
            if (done || Texts() != texts || editor.UndoCount != undo || editor.RedoCount != redo || announced != told)
                return false;
            project.Drain();
            bool disk = blocks.All(b => project.BlockPath(0, b.Item1, b.Item2) is string file
                && (File.Exists(file) ? File.ReadAllText(file) : null) == project.BlockText(0, b.Item1, b.Item2));
            // With the rollback itself refused the map is read again by the next edit, checked by the caller.
            return disk && (ahead.Length > 1 || (Shown() == shown && Screen() == screen));
        }

        try
        {
            check("half_applied_edit_leaves_nothing", ready && Refused(() => Change(10), 2));
            check("half_applied_undo_leaves_nothing", Refused(editor.Undo, 2));
            check("undo_after_the_failure", editor.Undo() && Shown() == Texts());
            check("half_applied_redo_leaves_nothing", Refused(editor.Redo, 2));
            check("redo_after_the_failure", editor.Redo() && Shown() == Texts());
            bool refused = Refused(() => Change(11), 2, 3);
            check("map_out_of_step_is_read_again_before_the_next_edit", refused && Change(12) && Shown() == Texts());
            string screen = Screen();
            host.ApplyOverlay();
            check("after_failures_the_screen_is_the_project", Screen() == screen);
        }
        finally
        {
            host.OverlayChanged -= Announced;
            project.ScratchRead = null;
        }
    }
}
#endif
