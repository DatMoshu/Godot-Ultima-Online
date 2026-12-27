// SPDX-License-Identifier: BSD-2-Clause
// Copyright (c) 2025, andreakarasho
// Adapted from ModernUO-Client src/ClassicUO.Client/Network/OplRequestQueue.cs
// (commit c9680088169f68d082dbd5b43c9c631e7ea2aa98); see docs/upstream/LICENSE-ModernUO-Client-BSD-2.

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace GUO.Network
{
    internal enum OplRequestKind : byte
    {
        Revision,
        Hover,
        Gump
    }

    internal delegate void OplBatchSink(ReadOnlySpan<uint> serials);

    /// <summary>
    /// Deduplicated, distance-ordered, token-budgeted queue for Object Property List (0xD6 / 0xBF.10)
    /// requests. Hovered and gump requests jump to the urgent bucket (up to one packet per frame
    /// outside the budget); 0xDC revision requests are deduplicated while pending or in flight and
    /// drained nearest-first at <see cref="Budget"/> serials/second. GUO_OPL_BUDGET=0 disables.
    /// </summary>
    internal sealed class OplRequestQueue
    {
        public const int MaxPerPacket = 15;
        public const int NearBuckets = 18;
        public const int UrgentBucket = 0;
        public const int FarBucket = NearBuckets + 1;
        public const int BucketCount = NearBuckets + 2;
        public const uint RetryMs = 10000;
        public const int DefaultBudgetPerSecond = 300;

        private struct Entry
        {
            public uint Revision;
            public uint SentTick;
            public uint Seq;
            public byte Bucket;
            public bool Pending;
            public bool HasRevision;
        }

        private struct Slot
        {
            public uint Serial;
            public uint Seq;
        }

        private readonly Dictionary<uint, Entry> _entries = new Dictionary<uint, Entry>(1024);
        private readonly Slot[][] _rings = new Slot[BucketCount][];
        private readonly int[] _head = new int[BucketCount];
        private readonly int[] _count = new int[BucketCount];
        private readonly uint[] _batch = new uint[MaxPerPacket];
        private double _tokens = MaxPerPacket;
        private uint _lastTick;
        private bool _started;
        private int _pending;
        private uint _seq;

        public Func<uint, int> DistanceOf;

        public long Queued, Merged, Sent, Packets, Dropped, Satisfied, Skipped;

        private static readonly int s_budget =
            int.TryParse(Environment.GetEnvironmentVariable("GUO_OPL_BUDGET"), out int parsed)
                ? Math.Max(0, parsed)
                : DefaultBudgetPerSecond;

        internal static int? BudgetOverride;

        public static int Budget => BudgetOverride ?? s_budget;

        public OplRequestQueue()
        {
            for (int i = 0; i < BucketCount; i++)
            {
                _rings[i] = new Slot[i == FarBucket ? 1024 : 64];
            }
        }

        public int PendingCount => _pending;

        public bool Request(uint serial, OplRequestKind kind, uint revision, uint now)
        {
            ref Entry e = ref CollectionsMarshal.GetValueRefOrAddDefault(_entries, serial, out bool exists);
            bool urgent = kind != OplRequestKind.Revision;

            if (exists)
            {
                if (e.Pending)
                {
                    if (kind == OplRequestKind.Revision)
                    {
                        e.Revision = revision;
                        e.HasRevision = true;
                    }

                    if (urgent && e.Bucket != UrgentBucket)
                    {
                        e.Bucket = UrgentBucket;
                        e.Seq = ++_seq;
                        Push(UrgentBucket, serial, e.Seq);
                    }

                    Merged++;
                    return false;
                }

                if (kind == OplRequestKind.Revision
                    ? e.HasRevision && SameRevision(e.Revision, revision)
                    : now - e.SentTick < RetryMs)
                {
                    Merged++;
                    return false;
                }
            }

            if (kind == OplRequestKind.Revision)
            {
                e.Revision = revision;
                e.HasRevision = true;
            }
            else if (!exists)
            {
                e.HasRevision = false;
            }

            e.Pending = true;
            e.Bucket = (byte)(urgent ? UrgentBucket : BucketFor(serial));
            e.Seq = ++_seq;
            Push(e.Bucket, serial, e.Seq);
            _pending++;
            Queued++;

            return true;
        }

        public void Answered(uint serial, uint revision)
        {
            ref Entry e = ref CollectionsMarshal.GetValueRefOrNullRef(_entries, serial);
            if (Unsafe.IsNullRef(ref e))
            {
                return;
            }

            if (!e.Pending)
            {
                _entries.Remove(serial);
            }
            else if (!e.HasRevision || SameRevision(e.Revision, revision))
            {
                _entries.Remove(serial);
                _pending--;
                Satisfied++;
            }
        }

        public static bool SameRevision(uint a, uint b) => a == b || (a & ~0x40000000u) == (b & ~0x40000000u);

        public void Remove(uint serial)
        {
            if (_entries.Remove(serial, out Entry e) && e.Pending)
            {
                _pending--;
                Dropped++;
            }
        }

        public void Clear()
        {
            _entries.Clear();
            Array.Clear(_head);
            Array.Clear(_count);
            _pending = 0;
            _tokens = MaxPerPacket;
            _started = false;
        }

        public int Drain(uint now, int perSecond, OplBatchSink sink, out int packets)
        {
            if (!_started)
            {
                _started = true;
                _lastTick = now;
            }

            uint dt = now - _lastTick;
            _lastTick = now;
            double cap = Math.Max(MaxPerPacket, perSecond / 10.0);
            _tokens = Math.Min(cap, _tokens + perSecond * (dt / 1000.0));

            packets = 0;

            if (_pending == 0)
            {
                Array.Clear(_count);
            }

            int n = 0;
            int sent = 0;

            while (n < MaxPerPacket && TryPop(UrgentBucket, now, out uint serial))
            {
                _batch[n++] = serial;
            }

            if (n != 0)
            {
                sent += Flush(sink, ref n, ref packets);
            }

            int allowance = (int)_tokens;
            if (allowance < _pending)
            {
                allowance -= allowance % MaxPerPacket;
            }

            if (_pending != 0 && allowance != 0)
            {
                int taken = 0;

                for (int b = 1; b < BucketCount && taken < allowance; b++)
                {
                    while (taken < allowance && TryPop(b, now, out uint serial))
                    {
                        _batch[n++] = serial;
                        taken++;

                        if (n == MaxPerPacket)
                        {
                            sent += Flush(sink, ref n, ref packets);
                        }
                    }
                }

                if (n != 0)
                {
                    sent += Flush(sink, ref n, ref packets);
                }

                _tokens -= taken;
            }

            return sent;
        }

        private int Flush(OplBatchSink sink, ref int n, ref int packets)
        {
            int count = n;
            sink(new ReadOnlySpan<uint>(_batch, 0, count));
            n = 0;
            packets++;
            Packets++;
            Sent += count;
            return count;
        }

        private bool TryPop(int bucket, uint now, out uint serial)
        {
            Slot[] ring = _rings[bucket];
            int mask = ring.Length - 1;

            while (_count[bucket] != 0)
            {
                Slot slot = ring[_head[bucket]];
                _head[bucket] = (_head[bucket] + 1) & mask;
                _count[bucket]--;
                serial = slot.Serial;

                ref Entry e = ref CollectionsMarshal.GetValueRefOrNullRef(_entries, serial);
                if (IsLive(ref e, bucket, slot.Seq))
                {
                    e.Pending = false;
                    e.SentTick = now;
                    _pending--;
                    return true;
                }

                Skipped++;
            }

            serial = 0;
            return false;
        }

        private static bool IsLive(ref Entry e, int bucket, uint seq) =>
            !Unsafe.IsNullRef(ref e) && e.Pending && e.Bucket == bucket && e.Seq == seq;

        private void Compact(int bucket)
        {
            Slot[] ring = _rings[bucket];
            int mask = ring.Length - 1;
            int head = _head[bucket];
            int count = _count[bucket];
            int w = 0;

            for (int i = 0; i < count; i++)
            {
                Slot slot = ring[(head + i) & mask];
                if (IsLive(ref CollectionsMarshal.GetValueRefOrNullRef(_entries, slot.Serial), bucket, slot.Seq))
                {
                    ring[(head + w) & mask] = slot;
                    w++;
                }
            }

            Skipped += count - w;
            _count[bucket] = w;
        }

        private void Push(int bucket, uint serial, uint seq)
        {
            Slot[] ring = _rings[bucket];

            if (_count[bucket] == ring.Length)
            {
                Compact(bucket);

                if (_count[bucket] > ring.Length / 2)
                {
                    Slot[] bigger = new Slot[ring.Length * 2];

                    for (int i = 0; i < _count[bucket]; i++)
                    {
                        bigger[i] = ring[(_head[bucket] + i) & (ring.Length - 1)];
                    }

                    _rings[bucket] = ring = bigger;
                    _head[bucket] = 0;
                }
            }

            ring[(_head[bucket] + _count[bucket]) & (ring.Length - 1)] = new Slot { Serial = serial, Seq = seq };
            _count[bucket]++;
        }

        private int BucketFor(uint serial)
        {
            int d = DistanceOf?.Invoke(serial) ?? -1;
            return d < 0 || d >= NearBuckets ? FarBucket : 1 + d;
        }
    }
}
