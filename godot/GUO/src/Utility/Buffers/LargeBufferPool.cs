// SPDX-License-Identifier: BSD-2-Clause
// Copyright (c) 2025, andreakarasho
// Adapted from ModernUO-Client src/Uo.Buffers/LargeBufferPool.cs
// (commit c9680088169f68d082dbd5b43c9c631e7ea2aa98); see docs/upstream/LICENSE-ModernUO-Client-BSD-2.

using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Threading;

namespace GUO.Utility.Buffers;

internal enum LargeUse : byte
{
    General,
    Region,
    Page,
}

/// <summary>
/// Thread-safe pool for large arrays (above <see cref="BufferPool.SmallMaxBytes"/>, mostly LOH):
/// four size classes per octave (2^k x 1, 1.25, 1.5, 1.75) so rents waste at most 25% instead of 100%,
/// bounded per <see cref="LargeUse"/> byte and count cap.
/// </summary>
internal static class LargeBufferPool
{
    public const int MinClassBytes = 64 << 10;
    public const int MaxClassBytes = 64 << 20;

    public const long DefaultGeneralCapBytes = 32L << 20;
    public const long DefaultRegionCapBytes = 32L << 20;
    public const long DefaultPageCapBytes = 6L << 20;
    public const int DefaultRegionCapCount = 8;
    public const int DefaultPageCapCount = 6;
    public const int RegionFitClasses = 2;
    public const long DefaultIdleMs = 180_000;

    private const int MaxPerClass = 32;
    internal const int MaxTypes = 24;
    public const int UseCount = 3;

    private static readonly int MinLog2 = BitOperations.Log2((uint)MinClassBytes);
    internal static readonly int ClassCount = (BitOperations.Log2((uint)MaxClassBytes) - MinLog2) * 4 + 1;
    private static readonly int SlotsPerUse = MaxTypes * ClassCount;

    private static readonly object _lock = new object();
    private static readonly Array[][] _free = new Array[UseCount * MaxTypes * ClassCount][];
    private static readonly long[][] _stamp = new long[UseCount * MaxTypes * ClassCount][];
    private static readonly int[] _count = new int[UseCount * MaxTypes * ClassCount];
    private static readonly int[] _elementBytes = new int[MaxTypes];
    private static int _typeCount;
    private static long _retainedBytes;

    private static readonly long[] _capBytes = { DefaultGeneralCapBytes, DefaultRegionCapBytes, DefaultPageCapBytes };
    private static readonly int[] _capCount = { int.MaxValue, DefaultRegionCapCount, DefaultPageCapCount };
    private static readonly long[] _useFreeBytes = new long[UseCount];
    private static readonly int[] _useFreeCount = new int[UseCount];

    public static long Rents, Hits, Misses, AllocatedBytes, Returns, Dropped, Evicted;

    public static long RetainedBytes => Volatile.Read(ref _retainedBytes);

    public static int ClassOf(long bytes)
    {
        if (bytes <= MinClassBytes)
        {
            return 0;
        }

        if (bytes > MaxClassBytes)
        {
            return -1;
        }

        int log = BitOperations.Log2((ulong)(bytes - 1));
        long baseBytes = 1L << log;
        int quarter = (int)(((bytes - baseBytes) * 4 + baseBytes - 1) / baseBytes);

        return (log - MinLog2) * 4 + quarter;
    }

    public static long ClassBytes(int cls)
    {
        int log = MinLog2 + cls / 4;
        int q = cls % 4;

        return (1L << log) + ((1L << log) * q >> 2);
    }

    public static int PooledLength<T>(int minimumLength)
    {
        int cls = ClassOf((long)minimumLength * Unsafe.SizeOf<T>());
        return cls >= 0 ? (int)(ClassBytes(cls) / Unsafe.SizeOf<T>()) : minimumLength;
    }

    public static T[] Rent<T>(int minimumLength, LargeUse use = LargeUse.General)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(minimumLength);

        int elem = Unsafe.SizeOf<T>();
        int cls = ClassOf((long)minimumLength * elem);
        int slot = TypeSlot<T>.Index;
        int u = (int)use;

        lock (_lock)
        {
            Rents++;

            if (cls >= 0 && slot >= 0)
            {
                int baseIndex = u * SlotsPerUse + slot * ClassCount;
                int top = use == LargeUse.Region ? Math.Min(ClassCount - 1, cls + RegionFitClasses) : cls;

                for (int c = cls; c <= top; c++)
                {
                    int i = baseIndex + c;
                    int n = _count[i];

                    if (n == 0)
                    {
                        continue;
                    }

                    n--;
                    var a = (T[])_free[i][n];
                    _free[i][n] = null;
                    _count[i] = n;
                    long bytes = (long)a.Length * elem;
                    _retainedBytes -= bytes;
                    _useFreeBytes[u] -= bytes;
                    _useFreeCount[u]--;
                    Hits++;
                    return a;
                }
            }

            Misses++;
        }

        int length = cls >= 0 ? (int)(ClassBytes(cls) / elem) : minimumLength;
        T[] fresh = GC.AllocateUninitializedArray<T>(length);

        lock (_lock)
        {
            AllocatedBytes += (long)length * elem;
        }

        return fresh;
    }

    public static void Return<T>(T[] array, LargeUse use = LargeUse.General)
    {
        if (array is null)
        {
            return;
        }

        int elem = Unsafe.SizeOf<T>();
        long bytes = (long)array.Length * elem;
        int cls = ClassOf(bytes);
        int slot = TypeSlot<T>.Index;
        int u = (int)use;

        lock (_lock)
        {
            Returns++;

            if (cls < 0 || slot < 0 || bytes == 0 || ClassBytes(cls) / elem != array.Length || bytes > _capBytes[u] || _capCount[u] == 0)
            {
                Dropped++;
                return;
            }

            while ((_useFreeBytes[u] + bytes > _capBytes[u] || _useFreeCount[u] >= _capCount[u]) && EvictOldestLocked(u))
            {
            }

            int i = u * SlotsPerUse + slot * ClassCount + cls;
            Array[] free = _free[i] ??= new Array[MaxPerClass];
            long[] stamp = _stamp[i] ??= new long[MaxPerClass];
            int n = _count[i];

            if (n == MaxPerClass)
            {
                RemoveBottomLocked(i);
                n--;
            }

            free[n] = array;
            stamp[n] = Environment.TickCount64;
            _count[i] = n + 1;
            _retainedBytes += bytes;
            _useFreeBytes[u] += bytes;
            _useFreeCount[u]++;
        }
    }

    private static bool EvictOldestLocked(int u)
    {
        int best = -1;
        long bestStamp = long.MaxValue;
        int end = (u + 1) * SlotsPerUse;

        for (int i = u * SlotsPerUse; i < end; i++)
        {
            if (_count[i] > 0 && _stamp[i][0] < bestStamp)
            {
                bestStamp = _stamp[i][0];
                best = i;
            }
        }

        if (best < 0)
        {
            return false;
        }

        RemoveBottomLocked(best);
        return true;
    }

    private static void RemoveBottomLocked(int i)
    {
        int n = _count[i];
        Array[] free = _free[i];
        int elem = _elementBytes[i % SlotsPerUse / ClassCount];
        long bytes = (long)free[0].Length * elem;
        int u = i / SlotsPerUse;
        _retainedBytes -= bytes;
        _useFreeBytes[u] -= bytes;
        _useFreeCount[u]--;
        Array.Copy(free, 1, free, 0, n - 1);
        Array.Copy(_stamp[i], 1, _stamp[i], 0, n - 1);
        free[n - 1] = null;
        _count[i] = n - 1;
        Evicted++;
    }

    public static void TrimIdle(long maxIdleMs)
    {
        long cutoff = Environment.TickCount64 - maxIdleMs;

        lock (_lock)
        {
            for (int u = 0; u < UseCount; u++)
            {
                if (u == (int)LargeUse.Region)
                {
                    continue;
                }

                int end = (u + 1) * SlotsPerUse;

                for (int i = u * SlotsPerUse; i < end; i++)
                {
                    while (_count[i] > 0 && _stamp[i][0] < cutoff)
                    {
                        RemoveBottomLocked(i);
                    }
                }
            }
        }
    }

    public static void Trim()
    {
        lock (_lock)
        {
            for (int i = 0; i < _count.Length; i++)
            {
                if (_count[i] > 0)
                {
                    Array.Clear(_free[i]);
                    _count[i] = 0;
                }
            }

            _retainedBytes = 0;
            Array.Clear(_useFreeBytes);
            Array.Clear(_useFreeCount);
        }
    }

    private static class TypeSlot<T>
    {
        public static readonly int Index = Next();

        private static int Next()
        {
            int i = Interlocked.Increment(ref _typeCount) - 1;
            if (i >= MaxTypes)
            {
                return -1;
            }

            _elementBytes[i] = Unsafe.SizeOf<T>();
            return i;
        }
    }
}
