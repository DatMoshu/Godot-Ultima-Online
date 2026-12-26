// SPDX-License-Identifier: BSD-2-Clause
// Copyright (c) 2025, andreakarasho
// Adapted from ModernUO-Client src/Uo.Buffers/Gen2Epoch.cs
// (commit c9680088169f68d082dbd5b43c9c631e7ea2aa98); see docs/upstream/LICENSE-ModernUO-Client-BSD-2.

using System;
using System.Runtime.ConstrainedExecution;
using System.Threading;

namespace GUO.Utility.Buffers;

/// <summary>
/// A counter that moves once per gen2 GC. Pools read it on their own thread and trim when it changed,
/// so the GC finalizer thread never touches a single-threaded pool.
/// </summary>
internal static class Gen2Epoch
{
    private static int _value;

    /// <summary>Changes after each gen2 GC.</summary>
    public static int Value => Volatile.Read(ref _value);

    static Gen2Epoch() => _ = new Sentinel(GC.CollectionCount(2));

    private sealed class Sentinel : CriticalFinalizerObject
    {
        private int _gen2;

        public Sentinel(int gen2) => _gen2 = gen2;

        ~Sentinel()
        {
            if (Environment.HasShutdownStarted)
            {
                return;
            }

            int now = GC.CollectionCount(2);

            if (now != _gen2)
            {
                _gen2 = now;
                Interlocked.Increment(ref _value);
            }

            GC.ReRegisterForFinalize(this);
        }
    }
}
