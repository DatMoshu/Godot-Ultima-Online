#if TOOLS
namespace GUO.Editor;

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

/// <summary>
/// An edit hands one checksummed record to the operating system. A log flush and publication
/// of an already flushed prefix can proceed independently. See ADR-0011 for recovery limits.
/// </summary>
public sealed partial class WorldProject
{
    // Publication targets for a flushed prefix, measured from the last edit and the oldest waiting edit.
    private const int QuietMs = 300, LongestWaitMs = 2000;
    // How long another editor's lock on the log, and another program's lock on a block file, are waited for.
    private const int OtherEditorMs = 2000, LockedFileMs = 5000;

    // The editor thread owns the map. Only immutable text and file names cross to the writer.
    private sealed record Edit(long Sequence, long At, BlockSnapshot[] After);
    private readonly object _gate = new();
    private readonly Queue<Edit> _queue = new();
    private readonly Dictionary<(int, int, int), BlockSnapshot> _pending = new();
    private readonly Dictionary<(int, int, int), string> _onDisk = new();
    // Open exactly while the writer runs. Overlapped, or Windows would make an append wait for the writer's flush.
    private SafeFileHandle _log;
    private long _logLength, _written, _flushed, _lastEdit;
    private bool _urgent, _failureTaken, _publishing;
    private Task _writer = Task.CompletedTask;
    private volatile Exception _failure;
    internal Action<string> SaveCheckpoint; // deterministic crash and concurrency probes

    internal sealed class BlockConflictException : IOException
    {
        public BlockConflictException(string message) : base(message) { }
    }

    // A fresh stamp is written under the log lock before each publication. It is only
    // an invalidation hint, never the source of block data or a recovery record.
    private string StampPath => Path.Combine(_root, ".block-version");
    private string _stamp;
    private bool _editing;

    private void MarkPublication()
    {
        string stamp = Guid.NewGuid().ToString("N");
        File.WriteAllText(StampPath, stamp);
        _stamp = stamp;
    }

    // The editor thread pins the exclusive handle across the read set, derivation and append.
    // A busy writer already owns it. No directory walk or per-neighbour IO in the common case.
    internal void BeginEdit()
    {
        lock (_gate)
        {
            ThrowIfFailed();
            if (_editing) throw new IOException("Finish the current edit first.");
            if (_log == null)
            {
                _log = OpenLog();
                try
                {
                    RequireEmpty(_log);
                    _logLength = 0;
                    string stamp = ReadDisk(StampPath);
                    if (_stamp != stamp)
                    {
                        foreach (var scratch in _overlays.Values) scratch.Checked = new();
                        _stamp = stamp;
                    }
                }
                catch
                {
                    ReleaseLog();
                    throw;
                }
            }
            _editing = true;
        }
    }

    internal void EndEdit()
    {
        lock (_gate)
        {
            _editing = false;
            if (_logLength == 0) ReleaseLog();
            Monitor.PulseAll(_gate);
        }
    }

    private string LogPath => Path.Combine(_root, ".block-edits.log");

    /// <summary>The log's length as written: the folder's entry can lag behind an open file.</summary>
    internal long LogBytes
    {
        get
        {
            lock (_gate) return _log != null ? RandomAccess.GetLength(_log) : new FileInfo(LogPath).Length;
        }
    }

    /// <summary>Why the last save did not reach the disk, and what to do; null while saving works.</summary>
    internal string SaveFailure => _failure is { } ex
        ? $"Could not save to disk: {ex.Message} The edits are kept in memory and in {LogPath}. Fix the cause, then press Reload project."
        : null;

    /// <summary><see cref="SaveFailure"/> the first time it is asked for, so it is said once, as soon as it happens.</summary>
    internal string TakeSaveFailure()
    {
        if (_failure == null) return null;
        lock (_gate)
        {
            if (_failureTaken) return null;
            _failureTaken = true;
            return SaveFailure;
        }
    }

    private SafeFileHandle OpenLog()
    {
        var waited = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                // Exporters can lock a read-only project even before it has a log.
                // Serialize creation against their manifest handle. Later writers lock the log itself.
                string manifest = Path.Combine(_root, "project.json");
                using var first = !File.Exists(LogPath) && File.Exists(manifest)
                    ? File.OpenHandle(manifest, FileMode.Open, FileAccess.Read, FileShare.None) : null;
                return File.OpenHandle(LogPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None,
                    FileOptions.Asynchronous);
            }
            catch (IOException ex)
            {
                if (waited.ElapsedMilliseconds >= OtherEditorMs)
                    throw new IOException($"Cannot open {LogPath}. Is another editor saving in this project? {ex.Message}", ex);
                Thread.Sleep(20);
            }
        }
    }

    private static void RequireEmpty(SafeFileHandle log)
    {
        if (RandomAccess.GetLength(log) != 0) throw new IOException("Reopen the world project to recover an unfinished edit.");
    }

    private static string ReadDisk(string path)
    {
        if (!File.Exists(path)) return null;
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        using var reader = new StreamReader(file);
        return reader.ReadToEnd();
    }

    private static BlockConflictException Conflict(BlockSnapshot b) =>
        new($"Block map{b.Facet} {b.Bx},{b.By} changed on disk. Check the project before retrying.");

    private BlockConflictException RecoveryConflict(BlockSnapshot b) =>
        new($"Block file {DiskPath(b.Facet, b.Bx, b.By)} does not match the unsaved edits in {LogPath}: something else "
            + "changed it. Nothing was overwritten. Put that file back as it was and open the project again, or move the log "
            + "out of the project folder to open the project without those edits.");

    private static (int, int, int) Key(BlockSnapshot b) => (b.Facet, b.Bx, b.By);

    // Positive so an old reader stops on unexpected EOF instead of silently skipping a negative count.
    private static int LengthTag(int size) => (size & 0x3fffffff) | 0x40000000;

    private static byte[] Record(BlockSnapshot[] before, BlockSnapshot[] after)
    {
        using var buffer = new MemoryStream();
        using var w = new BinaryWriter(buffer, Encoding.UTF8);
        w.Write(0); // byte length, filled in below
        w.Write(0); // redundant length, outside the range of possible block counts
        w.Write(after.Length);
        for (int i = 0; i < after.Length; i++)
        {
            var b = after[i];
            w.Write(b.Facet);
            w.Write(b.Bx);
            w.Write(b.By);
            w.Write(before[i].Text ?? "");
            w.Write(b.Text ?? "");
        }
        if (buffer.Length >= 0x40000000) throw new IOException("Split this edit into smaller strokes.");
        int length = (int)buffer.Length;
        buffer.Position = 0;
        w.Write(length);
        w.Write(LengthTag(length));
        buffer.Position = length;
        w.Write(SHA256.HashData(buffer.GetBuffer().AsSpan(0, length)));
        return buffer.ToArray();
    }

    /// <summary>
    /// Saves one edit. <paramref name="prepare"/> puts it on the map first: if that or the log write fails, nothing is
    /// saved and the caller takes the map back.
    /// </summary>
    internal void ReplaceBlocks(BlockSnapshot[] before, BlockSnapshot[] after, Action prepare = null)
    {
        byte[] record = Record(before, after);
        lock (_gate)
        {
            ThrowIfFailed();
            bool start = _log == null || _logLength == 0;
            try
            {
                // An exclusive handle spans validation, all queued edits and the final cut.
                // A second editor can neither append to nor recover a live writer's log.
                if (_log == null)
                {
                    _log = OpenLog();
                    _logLength = 0;
                    RequireEmpty(_log);
                }
                if (start && File.Exists(BlockJournal)) throw new IOException("Reload to recover an unfinished block edit.");
                foreach (var b in before)
                {
                    var key = Key(b);
                    if (!_pending.TryGetValue(key, out var latest))
                    {
                        if (ReadDisk(DiskPath(b.Facet, b.Bx, b.By)) != b.Text) throw Conflict(b);
                    }
                    else if (latest.Text != b.Text) throw Conflict(b);
                    // A pending block is still owned by this writer. Recheck the actual file at replacement.
                }

                prepare?.Invoke();
                SaveCheckpoint?.Invoke("prepared");
                try
                {
                    // To the operating system, not to the disk: the writer's thread does that.
                    RandomAccess.Write(_log, record, _logLength);
                    SaveCheckpoint?.Invoke("append");
                }
                catch
                {
                    RandomAccess.SetLength(_log, _logLength);
                    throw;
                }
                _logLength += record.Length;
                for (int i = 0; i < after.Length; i++)
                {
                    _onDisk.TryAdd(Key(after[i]), before[i].Text);
                    _pending[Key(after[i])] = after[i];
                }
                _lastEdit = Environment.TickCount64;
                _queue.Enqueue(new Edit(++_written, _lastEdit, after));
                if (start)
                    _writer = Task.Factory.StartNew(WriteQueue, CancellationToken.None, TaskCreationOptions.LongRunning,
                        TaskScheduler.Default);
                else Monitor.PulseAll(_gate);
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
                long flush;
                lock (_gate)
                {
                    if (_failure != null) break;
                    if (!_publishing && _queue.Count == 0)
                    {
                        if (_editing)
                        {
                            Monitor.Wait(_gate);
                            continue;
                        }
                        RandomAccess.SetLength(_log, 0);
                        ReleaseLog();
                        break;
                    }

                    int wait = Timeout.Infinite;
                    if (!_publishing && _queue.Peek().Sequence <= _flushed)
                    {
                        long due = Math.Min(_lastEdit + QuietMs, _queue.Peek().At + LongestWaitMs);
                        long left = due - Environment.TickCount64;
                        if (_urgent || left <= 0)
                        {
                            var batch = new List<Edit>();
                            while (_queue.TryPeek(out var next) && next.Sequence <= _flushed)
                                batch.Add(_queue.Dequeue());
                            _publishing = true;
                            _ = Task.Run(() => PublishPrefix(batch));
                        }
                        else wait = (int)left;
                    }

                    flush = _written;
                    if (flush == _flushed)
                    {
                        Monitor.Wait(_gate, wait);
                        continue;
                    }
                }

                SaveCheckpoint?.Invoke("flush");
                RandomAccess.FlushToDisk(_log);
                SaveCheckpoint?.Invoke("flushed");
                lock (_gate) _flushed = flush;
            }
            if (_failure == null) SaveCheckpoint?.Invoke("truncated");
        }
        catch (Exception ex)
        {
            lock (_gate) _failure ??= ex;
        }
        finally
        {
            lock (_gate)
            {
                if (_failure != null)
                {
                    while (_publishing) Monitor.Wait(_gate);
                    ReleaseLog();
                }
            }
        }
    }

    private void PublishPrefix(List<Edit> batch)
    {
        try
        {
            SaveCheckpoint?.Invoke("logged");
            Publish(batch);
            SaveCheckpoint?.Invoke("cut");
        }
        catch (Exception ex)
        {
            lock (_gate) _failure ??= ex;
        }
        finally
        {
            lock (_gate)
            {
                _publishing = false;
                Monitor.PulseAll(_gate);
            }
        }
    }

    // The latest text of every block the batch names, replacing what the writer last knew to be on the disk.
    private void Publish(List<Edit> batch)
    {
        var latest = new Dictionary<(int, int, int), BlockSnapshot>();
        foreach (var edit in batch)
            foreach (var b in edit.After) latest[Key(b)] = b;
        var writes = new List<(BlockSnapshot Block, string Expected)>(latest.Count);
        lock (_gate)
            foreach (var (key, b) in latest) writes.Add((b, _onDisk[key]));
        Publish(writes);
    }

    // Stage and flush outside the gate. Recheck the old content immediately before
    // publication, including during recovery. Never replace an unexpected new file.
    private void Publish(IReadOnlyList<(BlockSnapshot Block, string Expected)> writes)
    {
        var temps = new string[writes.Count];
        var files = new FileStream[writes.Count];
        try
        {
            for (int i = 0; i < writes.Count; i++)
            {
                var b = writes[i].Block;
                if (b.Text == null) continue;
                Directory.CreateDirectory(BlockDir(b.Facet));
                temps[i] = DiskPath(b.Facet, b.Bx, b.By) + "." + Guid.NewGuid().ToString("N") + ".tmp";
                files[i] = new FileStream(temps[i], FileMode.CreateNew, FileAccess.Write);
                SaveCheckpoint?.Invoke("stage");
                files[i].Write(Encoding.UTF8.GetBytes(b.Text));
                files[i].Flush();
            }

            // Flushed together: the disk can take them at once.
            Parallel.For(0, writes.Count, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i =>
            {
                if (files[i] == null) return;
                files[i].Flush(true);
                files[i].Dispose();
            });

            if (writes.Count != 0) MarkPublication();
            for (int i = 0; i < writes.Count; i++)
            {
                SaveCheckpoint?.Invoke("replace");
                Replace(writes[i].Block, writes[i].Expected, temps[i]);
                SaveCheckpoint?.Invoke("block");
            }
        }
        finally
        {
            foreach (var file in files) file?.Dispose();
            foreach (string temp in temps)
                if (temp != null && File.Exists(temp)) TryDelete(temp);
        }
    }

    // One block file, retried for a while when a virus scanner, a backup or a sync holds it.
    private void Replace(BlockSnapshot b, string expected, string temp)
    {
        string path = DiskPath(b.Facet, b.Bx, b.By);
        var waited = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                if (ReadDisk(path) != expected) throw Conflict(b);
                if (b.Text == null)
                {
                    if (expected != null) File.Delete(path); // else it was never there, and its folder may not be either
                }
                else File.Move(temp, path, overwrite: expected != null);

                lock (_gate)
                {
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
                return;
            }
            catch (Exception ex) when (ex is (IOException or UnauthorizedAccessException) and not BlockConflictException
                && waited.ElapsedMilliseconds < LockedFileMs)
            {
                SaveCheckpoint?.Invoke("retry");
                Thread.Sleep(50);
            }
        }
    }

    private void ReleaseLog()
    {
        _log?.Dispose();
        _log = null;
        _urgent = false;
    }

    private void ThrowIfFailed()
    {
        if (_failure != null) throw new IOException(SaveFailure, _failure);
    }

    // Has the writer finish now, and waits for it. It never throws: a failure stays in SaveFailure.
    private void WaitForWriter()
    {
        Task writer;
        lock (_gate)
        {
            if (_log != null)
            {
                _urgent = true;
                Monitor.PulseAll(_gate);
            }
            writer = _writer;
        }
        writer.GetAwaiter().GetResult();
    }

    /// <summary>Waits until every saved edit is in its block file, flushed. Not for an edit, undo or redo.</summary>
    internal void Drain()
    {
        WaitForWriter();
        ThrowIfFailed();
    }

    // The saved text the writer has not put into block files yet, for one facet. While another object may own the log
    // (nothing of ours is pending), the lease keeps us from reading past its unfinished save.
    private Dictionary<string, string> Unpublished(int facet, out SafeFileHandle lease)
    {
        lease = null;
        var texts = new Dictionary<string, string>();
        lock (_gate)
        {
            if (_log == null && _failure == null)
            {
                lease = OpenLog();
                if (RandomAccess.GetLength(lease) != 0)
                {
                    lease.Dispose();
                    throw new IOException("Reopen the world project to recover an unfinished edit.");
                }
            }
            foreach (var (key, b) in _pending)
                if (key.Item1 == facet) texts[DiskPath(facet, b.Bx, b.By)] = b.Text;
        }
        return texts;
    }

    private static byte[] ReadLog(SafeFileHandle log)
    {
        var bytes = new byte[checked((int)RandomAccess.GetLength(log))];
        for (int at = 0; at < bytes.Length;)
        {
            int read = RandomAccess.Read(log, bytes.AsSpan(at), at);
            if (read == 0) throw new IOException("The world edit log ended while it was read.");
            at += read;
        }
        return bytes;
    }

    // Whether a whole record's length lies at this place, and whether its checksum fits.
    private static bool RecordAt(byte[] log, int at, out int size, out bool whole)
    {
        whole = false;
        size = log.Length - at >= 4 ? BinaryPrimitives.ReadInt32LittleEndian(log.AsSpan(at)) : 0;
        if (size < 8 || size > log.Length - at - 32) return false;
        whole = SHA256.HashData(log.AsSpan(at, size)).AsSpan().SequenceEqual(log.AsSpan(at + size, 32));
        return true;
    }

    // A bad size must never hide another record. Search every possible start, independently
    // of the suspect header. This slow path runs only for an incomplete or damaged log.
    private void CheckTail(byte[] log, int at, int size)
    {
        int remaining = log.Length - at;
        if (remaining < 4) return; // interrupted first integer
        bool single = size >= 26 && size < 0x40000000 && size >= remaining - 32;
        if (remaining >= 8)
        {
            int marker = BinaryPrimitives.ReadInt32LittleEndian(log.AsSpan(at + 4));
            if (marker != LengthTag(size))
            {
                // A legacy short checksum can still be identified by its matching prefix.
                int available = remaining - size;
                single = size >= 22 && marker > 0 && marker <= (size - 8) / 14 && available is > 0 and < 32
                    && SHA256.HashData(log.AsSpan(at, size)).AsSpan(0, available).SequenceEqual(log.AsSpan(at + size));
            }
        }
        for (int next = at + 1; next <= log.Length - 40; next++)
        {
            int candidate = BinaryPrimitives.ReadInt32LittleEndian(log.AsSpan(next));
            if (candidate < 22 || candidate > log.Length - next - 32) continue;
            int count = BinaryPrimitives.ReadInt32LittleEndian(log.AsSpan(next + 4));
            if (count != LengthTag(candidate) && (count <= 0 || count > (candidate - 8) / 14)) continue;
            if (RecordAt(log, next, out _, out bool good) && good)
            {
                single = false;
                break;
            }
        }
        if (single) return;

        string copy = LogPath + ".damaged-" + Guid.NewGuid().ToString("N");
        try
        {
            using var backup = new FileStream(copy, FileMode.CreateNew, FileAccess.Write);
            backup.Write(log);
            backup.Flush(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new IOException($"Damaged edit log {LogPath}. Cannot save a copy. Keep the original and back up "
                + "the project before attempting recovery.", ex);
        }
        throw new IOException($"Damaged edit log {LogPath}. No blocks were published. A copy is at {copy}. "
            + "Keep both files for recovery. To open without these edits, move the original log out of the project and reload.");
    }

    internal bool RecoverBlockTransaction()
    {
        WaitForWriter();
        using var handle = OpenLog();
        bool legacy = File.Exists(BlockJournal);
        if (legacy)
        {
            RequireEmpty(handle);
            foreach (var b in JsonSerializer.Deserialize<BlockSnapshot[]>(File.ReadAllText(BlockJournal))
                ?? throw new IOException("Missing world block transaction data"))
                WriteDisk(b.Facet, b.Bx, b.By, b.Text);
            MarkPublication();
            File.Delete(BlockJournal);
        }
        byte[] log = ReadLog(handle);

        // The writer can have reached any intermediate value, including an undo
        // of a previous record. Validate the whole chain before publishing anything.
        var states = new Dictionary<(int, int, int), (string Disk, BlockSnapshot Last, bool Seen)>();
        for (int at = 0, size; at < log.Length; at += size + 32)
        {
            if (!RecordAt(log, at, out size, out bool whole) || !whole)
            {
                CheckTail(log, at, size);
                break;
            }
            using var body = new BinaryReader(new MemoryStream(log, at + 4, size - 4), Encoding.UTF8);
            int count = body.ReadInt32();
            if (count == LengthTag(size)) count = body.ReadInt32();
            if (count <= 0 || count > (size - 8) / 14) throw new IOException("Invalid block count in the world edit log.");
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
                else if (state.Last.Text != expected) throw RecoveryConflict(b);
                states[Key(b)] = (state.Disk, b, state.Seen || state.Disk == b.Text);
            }
            if (body.BaseStream.Position != body.BaseStream.Length) throw new IOException("Extra bytes in the world edit log.");
        }
        var writes = new List<(BlockSnapshot, string)>();
        foreach (var state in states.Values)
        {
            if (!state.Seen) throw RecoveryConflict(state.Last);
            if (state.Disk != state.Last.Text) writes.Add((state.Last, state.Disk));
        }
        if (log.Length != 0)
        {
            RandomAccess.FlushToDisk(handle); // the log first, as the writer does
            Publish(writes);
            RandomAccess.SetLength(handle, 0);
        }
        lock (_gate)
        {
            _pending.Clear();
            _onDisk.Clear();
            _queue.Clear();
            _flushed = _written;
            _failureTaken = false;
            _failure = null;
        }
        return legacy || log.Length != 0;
    }

    // Scratch files an editor that was killed left behind. One that is open (another editor's) stays.
    private void RemoveLeftoverScratch()
    {
        string cache = Path.Combine(_root, ".cache");
        if (!Directory.Exists(cache)) return;
        foreach (string file in Directory.GetFiles(cache, "overlay_*.bin"))
        {
            try
            {
                using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None)) { }
                File.Delete(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
#endif
