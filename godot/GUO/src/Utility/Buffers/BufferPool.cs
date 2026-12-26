// SPDX-License-Identifier: BSD-2-Clause
// Copyright (c) 2025, andreakarasho
// Adapted from ModernUO-Client src/Uo.Buffers/BufferPool.cs
// (commit c9680088169f68d082dbd5b43c9c631e7ea2aa98); see docs/upstream/LICENSE-ModernUO-Client-BSD-2.

using System;
using System.Buffers;
using System.Runtime.CompilerServices;

namespace GUO.Utility.Buffers;

/// <summary>
/// Unified facade for pooled arrays:
/// - Small (&lt;= 64 KiB), same thread: <see cref="ThreadLocalBufferPool{T}"/> (lock-free).
/// - Small (&lt;= 64 KiB), cross-thread: <see cref="ArrayPool{T}.Shared"/>.
/// - Large (&gt; 64 KiB), any thread: <see cref="LargeBufferPool"/> (quarter-octave LOH buckets).
/// Set <c>GUO_BUFFER_POOL=0</c> to disable pooling for A/B comparison.
/// </summary>
internal static class BufferPool
{
    public const int SmallMaxBytes = 64 << 10;

    public static readonly bool Enabled =
        Environment.GetEnvironmentVariable("GUO_BUFFER_POOL") != "0";

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsSmall<T>(long length) => length * Unsafe.SizeOf<T>() <= SmallMaxBytes;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T[] Rent<T>(int minimumLength)
    {
        if (!Enabled)
        {
            return minimumLength <= 0 ? Array.Empty<T>() : new T[minimumLength];
        }

        return IsSmall<T>(minimumLength)
            ? ThreadLocalBufferPool<T>.Current.Rent(minimumLength)
            : LargeBufferPool.Rent<T>(minimumLength);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Return<T>(T[] array, bool clearArray = false)
    {
        if (!Enabled || array is null || array.Length == 0)
        {
            return;
        }

        if (IsSmall<T>(array.Length))
        {
            ThreadLocalBufferPool<T>.Current.Return(array, clearArray);
        }
        else
        {
            if (clearArray)
            {
                Array.Clear(array);
            }

            LargeBufferPool.Return(array);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T[] RentShared<T>(int minimumLength)
    {
        if (!Enabled)
        {
            return minimumLength <= 0 ? Array.Empty<T>() : new T[minimumLength];
        }

        return IsSmall<T>(minimumLength)
            ? ArrayPool<T>.Shared.Rent(minimumLength)
            : LargeBufferPool.Rent<T>(minimumLength);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void ReturnShared<T>(T[] array, bool clearArray = false)
    {
        if (!Enabled || array is null || array.Length == 0)
        {
            return;
        }

        if (IsSmall<T>(array.Length))
        {
            ArrayPool<T>.Shared.Return(array, clearArray);
        }
        else
        {
            if (clearArray)
            {
                Array.Clear(array);
            }

            LargeBufferPool.Return(array);
        }
    }
}
