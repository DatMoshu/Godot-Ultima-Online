#if TOOLS
namespace GUO.Editor;

using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

public sealed partial class WorldProject
{
    // The editor thread owns the map. Only immutable text and file names cross to the writer.
    private sealed record Edit(BlockSnapshot[] Before, BlockSnapshot[] After);
    private readonly object _gate = new();
    private readonly Queue<Edit> _queue = new();
    private readonly Dictionary<(int, int, int), BlockSnapshot> _pending = new();
    private readonly Dictionary<(int, int, int), string> _onDisk = new();
    private FileStream _log;
    private Task _writer = Task.CompletedTask;
    private Exception _failure;
    internal Action<string> SaveCheckpoint; // deterministic crash and concurrency probes

    private FileStream OpenLog() => new(Path.Combine(_root, ".block-edits.log"), FileMode.OpenOrCreate,
        FileAccess.ReadWrite, FileShare.None);

    private static void RequireEmpty(FileStream log)
    {
        if (log.Length != 0) throw new IOException("Reopen the world project to recover an unfinished edit.");
    }

    private static string ReadDisk(string path)
    {
        if (!File.Exists(path)) return null;
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        using var reader = new StreamReader(file);
        return reader.ReadToEnd();
    }

    private static IOException Conflict(BlockSnapshot b) =>
        new($"Block map{b.Facet} {b.Bx},{b.By} changed on disk. Check the project before retrying.");

    private static (int, int, int) Key(BlockSnapshot b) => (b.Facet, b.Bx, b.By);

    private static byte[] Record(Edit edit)
    {
        using var buffer = new MemoryStream();
        using var w = new BinaryWriter(buffer, Encoding.UTF8);
        w.Write(0); // byte length, filled in below
        w.Write(edit.After.Length);
        for (int i = 0; i < edit.After.Length; i++)
        {
            var b = edit.After[i];
            w.Write(b.Facet);
            w.Write(b.Bx);
            w.Write(b.By);
            w.Write(edit.Before[i].Text ?? "");
            w.Write(b.Text ?? "");
        }
        int length = checked((int)buffer.Length);
        buffer.Position = 0;
        w.Write(length);
        buffer.Position = length;
        w.Write(SHA256.HashData(buffer.GetBuffer().AsSpan(0, length)));
        return buffer.ToArray();
    }

    internal void ReplaceBlocks(BlockSnapshot[] before, BlockSnapshot[] after, Action prepare = null)
    {
        var edit = new Edit(before, after);
        byte[] record = Record(edit);
        lock (_gate)
        {
            ThrowIfFailed();
            bool start = _log == null;
            try
            {
                // An exclusive handle spans validation, all queued edits and the final cut.
                // A second editor can neither append to nor recover a live writer's log.
                if (start)
                {
                    _log = OpenLog();
                    RequireEmpty(_log);
                }
                if (File.Exists(BlockJournal)) throw new IOException("Reload to recover an unfinished block edit.");
                foreach (var b in before)
                {
                    var key = Key(b);
                    string disk = ReadDisk(DiskPath(b.Facet, b.Bx, b.By));
                    if (_pending.TryGetValue(key, out var latest)
                        ? latest.Text != b.Text || _onDisk[key] != disk
                        : disk != b.Text) throw Conflict(b);
                }
                long offset = _log.Position;
                try
                {
                    _log.Write(record);
                    if (prepare == null) _log.Flush(true);
                    else
                    {
                        // Only the I/O thread touches the stream. During this wait
                        // the main thread can prepare the map from immutable text.
                        Task flush = Task.Run(() => _log.Flush(true));
                        try { prepare(); }
                        finally { flush.GetAwaiter().GetResult(); }
                        SaveCheckpoint?.Invoke("prepared");
                    }
                }
                catch
                {
                    _log.SetLength(offset);
                    _log.Position = offset;
                    throw;
                }
                for (int i = 0; i < after.Length; i++)
                {
                    _onDisk.TryAdd(Key(after[i]), before[i].Text);
                    _pending[Key(after[i])] = after[i];
                }
                _queue.Enqueue(edit);
                if (start) _writer = Task.Run(WriteQueue);
            }
            catch
            {
                if (start) ReleaseLog();
                throw;
            }
        }
    }

    private void WriteQueue()
    {
        try
        {
            while (true)
            {
                Edit edit;
                lock (_gate)
                {
                    if (!_queue.TryDequeue(out edit))
                    {
                        _log.SetLength(0);
                        ReleaseLog();
                        break;
                    }
                }
                SaveCheckpoint?.Invoke("logged");
                for (int i = 0; i < edit.After.Length; i++)
                {
                    Publish(edit.After[i], edit.Before[i].Text);
                    SaveCheckpoint?.Invoke("block");
                }
                SaveCheckpoint?.Invoke("cut");
            }
            SaveCheckpoint?.Invoke("truncated");
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                _failure = ex;
                ReleaseLog();
            }
        }
    }

    // Stage and flush outside the gate. Recheck the old content immediately before
    // publication, including during recovery. Never replace an unexpected new file.
    private void Publish(BlockSnapshot b, string expected)
    {
        string path = DiskPath(b.Facet, b.Bx, b.By);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            if (b.Text != null)
            {
                Directory.CreateDirectory(BlockDir(b.Facet));
                using var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write);
                output.Write(Encoding.UTF8.GetBytes(b.Text));
                output.Flush(true);
            }
            lock (_gate)
            {
                if (ReadDisk(path) != expected) throw Conflict(b);
                if (b.Text == null) File.Delete(path);
                else File.Move(temp, path, overwrite: expected != null);

                var key = Key(b);
                if (_pending.TryGetValue(key, out var latest))
                {
                    if (ReferenceEquals(latest, b))
                    {
                        _pending.Remove(key);
                        _onDisk.Remove(key);
                    }
                    else _onDisk[key] = b.Text;
                }
            }
        }
        finally
        {
            if (File.Exists(temp)) TryDelete(temp);
        }
    }

    private void ReleaseLog()
    {
        _log?.Dispose();
        _log = null;
    }

    private void ThrowIfFailed()
    {
        if (_failure != null) throw new IOException($"Saved edits remain in .block-edits.log. {_failure.Message}", _failure);
    }

    internal void Drain()
    {
        _writer.GetAwaiter().GetResult();
        ThrowIfFailed();
    }

    internal bool RecoverBlockTransaction()
    {
        _writer.GetAwaiter().GetResult();
        using var log = OpenLog();
        bool legacy = File.Exists(BlockJournal);
        if (legacy)
        {
            RequireEmpty(log);
            foreach (var b in JsonSerializer.Deserialize<BlockSnapshot[]>(File.ReadAllText(BlockJournal))
                ?? throw new IOException("Missing world block transaction data"))
                WriteDisk(b.Facet, b.Bx, b.By, b.Text);
            File.Delete(BlockJournal);
        }
        if (log.Length == 0) return legacy;

        // The writer can have reached any intermediate value, including an undo
        // of a previous record. Validate the whole chain before publishing anything.
        var states = new Dictionary<(int, int, int), (string Disk, BlockSnapshot Last, bool Seen)>();
        using var reader = new BinaryReader(log, Encoding.UTF8, leaveOpen: true);
        while (log.Length - log.Position >= 4)
        {
            long start = log.Position;
            int size = reader.ReadInt32();
            if (size < 8 || size > log.Length - start - 32) break;
            log.Position = start;
            byte[] data = reader.ReadBytes(size);
            if (!SHA256.HashData(data).AsSpan().SequenceEqual(reader.ReadBytes(32)))
            {
                throw new IOException("Damaged world edit log. Keep it for recovery.");
            }
            using var body = new BinaryReader(new MemoryStream(data, 4, size - 4));
            int count = body.ReadInt32();
            for (int n = 0; n < count; n++)
            {
                int facet = body.ReadInt32(), x = body.ReadInt32(), y = body.ReadInt32();
                string old = body.ReadString(), next = body.ReadString();
                var b = new BlockSnapshot(facet, x, y, next == "" ? null : next);
                string expected = old == "" ? null : old;
                if (!states.TryGetValue(Key(b), out var state))
                {
                    state.Disk = ReadDisk(DiskPath(facet, x, y));
                    state.Seen = state.Disk == expected;
                }
                else if (state.Last.Text != expected) throw Conflict(b);
                states[Key(b)] = (state.Disk, b, state.Seen || state.Disk == b.Text);
            }
        }
        foreach (var state in states.Values)
            if (!state.Seen) throw Conflict(state.Last);
        foreach (var state in states.Values)
            if (state.Disk != state.Last.Text) Publish(state.Last, state.Disk);
        log.SetLength(0);
        _pending.Clear();
        _onDisk.Clear();
        _queue.Clear();
        _failure = null;
        return true;
    }
}
#endif
