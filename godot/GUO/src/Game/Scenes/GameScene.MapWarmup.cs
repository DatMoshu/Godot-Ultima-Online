// SPDX-License-Identifier: BSD-2-Clause
// PORT DEVIATION (GUO): idea from ModernUO Client's MapWarmup
// (modernuo/ModernUO-Client, branch poc/modern-client-clean at c9680088,
// BSD-2-Clause, Copyright (c) 2025, andreakarasho; see
// docs/upstream/LICENSE-ModernUO-Client-BSD-2). That one fills a fixed number of
// chunks before the first world frame. GUO fills after it, so the amount
// follows the view: a phone does not pay for a 4K window.

using System;
using System.Diagnostics;
using GUO.Game.GameObjects;
using GUO.Game.Map;

namespace GUO.Game.Scenes;

internal partial class GameScene
{
    /// <summary>
    /// How many views of map to keep ready. What a view needs comes back about
    /// four seconds after the player left it, so two cover a second trip
    /// before that.
    /// </summary>
    private const int WarmViews = 2;

    /// <summary>
    /// Views the resident Depth World holds at once: the current one, and those it
    /// keeps for 600 frames, which is ten seconds of walking at 60 fps.
    /// </summary>
    private const int WarmResidentViews = 4;

    /// <summary>At most 27 MB for them; a very large window grows further as before.</summary>
    private const int MaxWarmQuads = 131072;

    /// <summary>Statics a prefilled chunk has room for; almost every block fits, and a busier one grows as before.</summary>
    private const int WarmStaticsCapacity = 256;

    private static readonly string _mapWarmupMode = Environment.GetEnvironmentVariable("GUO_MAP_WARMUP");

    /// <summary>This scene has drawn a frame in the world.</summary>
    private bool _worldDrawn;

    /// <summary>
    /// Once per login, when the first world frame is built but not shown yet.
    /// The first arrivals would otherwise allocate their chunks, and all of it
    /// survives: the collector copies it in a frame that is travelling. Here the
    /// pools are filled and everything the login allocated moves to the oldest
    /// generation at once, inside a frame that is long anyway.
    /// </summary>
    /// <remarks>
    /// GUO_MAP_WARMUP=0 turns it off, GUO_MAP_WARMUP=fill skips the collection.
    /// It needs the recycler, so GUO_MAP_RECYCLE=0 turns it off as well.
    /// </remarks>
    private void WarmMap(GUO.Renderer.UltimaBatcher2D batcher)
    {
        if (_mapWarmupMode == "0" || _world.MapRecycler == null)
        {
            return;
        }

        long start = Stopwatch.GetTimestamp();
        int chunks = 0, statics = 0;

        foreach (Chunk chunk in _world.Map.GetUsedChunks())
        {
            chunks++;

            foreach (GameObject anchor in chunk.Tiles)
            {
                for (GameObject obj = anchor; obj != null; obj = obj.TNext)
                {
                    if (obj is Static) statics++;
                }
            }
        }

        batcher.ReserveResidentWorld(Math.Clamp((chunks * 64 + statics) * WarmResidentViews, 1, MaxWarmQuads));
        Chunk.Prefill(_world, chunks * WarmViews, WarmStaticsCapacity);
        _world.MapRecycler.Prefill(chunks * 64 * WarmViews, statics * WarmViews, Time.Ticks);
        double filled = Stopwatch.GetElapsedTime(start).TotalMilliseconds;

        // The first moves what is one collection old to the oldest generation,
        // the second what was new. Mono has no such middle generation: there
        // this would collect everything.
        if (_mapWarmupMode != "fill" && GC.MaxGeneration >= 2)
        {
            GC.Collect(1, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.Collect(1, GCCollectionMode.Forced, blocking: true, compacting: true);
        }

        Godot.GD.Print($"[GUO] map warm-up: {chunks} chunks with {statics} statics in view, pools filled in {filled:F1} ms, done in {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F1} ms");
    }
}
