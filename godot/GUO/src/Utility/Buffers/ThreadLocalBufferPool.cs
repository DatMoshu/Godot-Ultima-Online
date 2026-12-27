// SPDX-License-Identifier: BSD-2-Clause

using System;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace GUO.Utility.Buffers;

/// <summary>
/// Lock-free per-thread power-of-two array cache for small same-thread buffers (up to 64 KiB).
/// Original BSD 2-Clause implementation for GUO; trims retained slots automatically on Gen2 GC epochs.
/// </summary>
internal sealed class ThreadLocalBufferPool<T>
{
    private const int MinShift = 4; // 16 elements minimum
    private const int BucketCount = 14; // 16 .. 131072 elements (BufferPool caps byte size at 64 KiB)
    private const int SlotsPerBucket = 16;

    [ThreadStatic]
    private static ThreadLocalBufferPool<T> t_instance;

    public static ThreadLocalBufferPool<T> Current
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => t_instance ??= new ThreadLocalBufferPool<T>();
    }

    private readonly T[][] _fast = new T[BucketCount][];
    private readonly T[][][] _stacks = new T[BucketCount][][];
    private readonly int[] _counts = new int[BucketCount];
    private int _gen2Seen = Gen2Epoch.Value;

    public long Rents, Hits, Misses;

    private ThreadLocalBufferPool()
    {
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int BucketOf(int length)
    {
        uint rounded = BitOperations.RoundUpToPowerOf2((uint)Math.Max(16, length));
        return BitOperations.Log2(rounded) - MinShift;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int LengthForBucket(int bucket) => 1 << (bucket + MinShift);

    public T[] Rent(int minimumLength)
    {
        if (minimumLength <= 0)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(minimumLength);
            return Array.Empty<T>();
        }

        int epoch = Gen2Epoch.Value;
        if (_gen2Seen != epoch)
        {
            _gen2Seen = epoch;
            Trim();
        }

        Rents++;
        int bucket = BucketOf(minimumLength);
        if ((uint)bucket < BucketCount)
        {
            T[] fast = _fast[bucket];
            if (fast is not null)
            {
                _fast[bucket] = null;
                Hits++;
                return fast;
            }

            int n = _counts[bucket];
            if (n > 0)
            {
                n--;
                T[][] stack = _stacks[bucket];
                T[] item = stack[n];
                stack[n] = null;
                _counts[bucket] = n;
                Hits++;
                return item;
            }

            Misses++;
            return GC.AllocateUninitializedArray<T>(LengthForBucket(bucket));
        }

        Misses++;
        return GC.AllocateUninitializedArray<T>(minimumLength);
    }

    public void Return(T[] array, bool clearArray = false)
    {
        if (array is null || array.Length == 0 || !BitOperations.IsPow2(array.Length))
        {
            return;
        }

        int bucket = BitOperations.Log2((uint)array.Length) - MinShift;
        if ((uint)bucket >= BucketCount)
        {
            return;
        }

        if (clearArray)
        {
            Array.Clear(array);
        }

        if (_fast[bucket] is null)
        {
            _fast[bucket] = array;
            return;
        }

        int n = _counts[bucket];
        if (n < SlotsPerBucket)
        {
            T[][] stack = _stacks[bucket] ??= new T[SlotsPerBucket][];
            stack[n] = array;
            _counts[bucket] = n + 1;
        }
    }

    public void Trim()
    {
        Array.Clear(_fast);
        for (int i = 0; i < BucketCount; i++)
        {
            if (_counts[i] > 0)
            {
                Array.Clear(_stacks[i], 0, _counts[i]);
                _counts[i] = 0;
            }
        }
    }
}
