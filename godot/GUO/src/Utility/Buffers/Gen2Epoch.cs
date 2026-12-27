// SPDX-License-Identifier: BSD-2-Clause
// Copyright (c) 2025, andreakarasho
// Adapted from ModernUO-Client src/Uo.Buffers/Gen2Epoch.cs
// (commit c9680088169f68d082dbd5b43c9c631e7ea2aa98); see docs/upstream/LICENSE-ModernUO-Client-BSD-2.

using System;
using System.Runtime.ConstrainedExecution;
using System.Runtime.InteropServices;
using System.Threading;

namespace GUO.Utility.Buffers;

/// <summary>
/// A counter that moves once per gen2 GC. Pools read it on their own thread and trim when it changed,
/// so the GC finalizer thread never touches a single-threaded pool.
/// </summary>
/// <remarks>
/// GUO: the sentinel stops when this assembly's statics are gone. One that always re-registers itself outlives
/// the assembly, and the Godot editor can then never unload the old C# after a build.
/// </remarks>
internal static class Gen2Epoch
{
    private static int _value;

    /// <summary>Changes after each gen2 GC.</summary>
    public static int Value => Volatile.Read(ref _value);

    // Lives as long as the assembly does.
    private static readonly object Owner = new();

    static Gen2Epoch() => _ = new Sentinel(GC.CollectionCount(2), Owner);

    private sealed class Sentinel : CriticalFinalizerObject
    {
        private int _gen2;

        // A bare handle: a WeakReference has a finalizer of its own, which could run before this one.
        private GCHandle _owner;

        public Sentinel(int gen2, object owner)
        {
            _gen2 = gen2;
            _owner = GCHandle.Alloc(owner, GCHandleType.Weak);
        }

        ~Sentinel()
        {
            if (Environment.HasShutdownStarted)
            {
                return;
            }

            if (_owner.Target is null)
            {
                _owner.Free();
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
