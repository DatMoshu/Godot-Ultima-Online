#if TOOLS
namespace GUO.Editor;

using System;
using Godot;

/// <summary>
/// The World tab waits first and reads the input then. Godot's loop reads the events, runs <c>_Process</c>, draws (and waits
/// there for a free picture buffer), runs C#'s end-of-frame callback, and starts over: a frame that waits in its draw shows
/// input that was read before the wait. So the wait is taken here, in that callback, before the next events are read
/// (FramePace.cs says how long), and the draw then finds a buffer nearly at once. Work that can wait (loading ahead, freeing blocks) is done in the same place, so
/// it never stands between the hand and the picture. <c>GUO_EDITOR_PACE=0</c> turns the pause off; no editor setting changes.
/// </summary>
public partial class WorldView
{
    private readonly bool _paceOn = System.Environment.GetEnvironmentVariable("GUO_EDITOR_PACE") != "0";
    private readonly FramePace _pace = new();
    private bool _afterFramePosted;
    private ulong _paceEndCpu, _paceEndUsec, _screenReadUsec;
    private bool _paceKnown;
    private int _framesDrawnSeen;
    private long _worldDrawsSeen;
    private double _screenMs;

    /// <summary>The pause taken after the last frame, in milliseconds; 0 when none (the checks and the benchmark).</summary>
    internal double PauseMs => _pace.PauseMs;

    /// <summary>How often the end-of-frame work has run (for the checks).</summary>
    internal long AfterFrames { get; private set; }

    // Once a frame, from _Process: the callback runs after this frame's draw and before the next events are read.
    private void PostAfterFrame()
    {
        if (_afterFramePosted) return;
        _afterFramePosted = true;
        Dispatcher.SynchronizationContext.Post(static view => ((WorldView)view).AfterFrame(), this);
    }

    private void AfterFrame()
    {
        _afterFramePosted = false;
        if (!IsInstanceValid(this) || !IsInsideTree() || !_host.IsBooted) return;

        AfterFrames++;
        ulong start = Time.GetTicksUsec();
        ulong cpu = ThreadTime.UnitsPerMs > 0 ? ThreadTime.Stamp() : 0;
        _host.AfterDraw(); // loading ahead and freeing blocks (WorldHost.Ahead.cs)
        CollectLittle();

        // Only after a frame that drew the world: at rest, or with another view in front, nobody waits for its picture.
        int drawn = Engine.GetFramesDrawn();
        bool moved = drawn != _framesDrawnSeen && _host.DrawCount != _worldDrawsSeen;
        (_framesDrawnSeen, _worldDrawsSeen) = (drawn, _host.DrawCount);
        double pause = 0;
        if (moved && CanPause(start))
        {
            // What this thread worked since the last pause; the rest of that time it waited.
            if (_paceKnown) pause = _pace.Next(_paceEndUsec / 1000.0, start / 1000.0, (cpu - _paceEndCpu) / ThreadTime.UnitsPerMs, _screenMs);
        }
        else
        {
            _pace.Reset(); // at rest, hidden or without vsync: no pause, and the measure starts over
        }

        // Windows sleeps whole milliseconds, and at least one: a shorter pause would end late.
        long left = (long)(start + pause * 1000) - (long)Time.GetTicksUsec();
        if (left > (OperatingSystem.IsWindows() ? 1000 : 0)) OS.DelayUsec((int)left);
        _paceEndUsec = Time.GetTicksUsec();
        _paceEndCpu = ThreadTime.UnitsPerMs > 0 ? ThreadTime.Stamp() : 0;
        _paceKnown = true;
    }

    // .NET collects garbage once some megabytes are new. While the map is dragged most of that is land that stays, and each time
    // all of it is moved, 10 to 20 ms on a Steam Deck in the middle of whichever frame is under way. Asked for often, there is
    // little to move, and here nobody waits for it.
    private const long CollectAfter = 512 * 1024;
    private long _allocatedSeen;
    private int _collectionsSeen;

    /// <summary>How often <see cref="AfterFrame"/> has collected (for the checks).</summary>
    internal int Collected { get; private set; }

    private void CollectLittle()
    {
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        if (GC.CollectionCount(1) == _collectionsSeen)
        {
            if (allocated - _allocatedSeen < CollectAfter) return;
            GC.Collect(1, GCCollectionMode.Forced, blocking: true, compacting: false);
            Collected++;
        }

        (_allocatedSeen, _collectionsSeen) = (allocated, GC.CollectionCount(1));
    }

    private bool CanPause(ulong now)
    {
        if (!_paceOn || ThreadTime.UnitsPerMs <= 0 || !IsVisibleInTree() || _host.CaptureTicks != null) return false;
        int window = GetWindow().GetWindowId();
        if (DisplayServer.WindowGetVsyncMode(window) == DisplayServer.VSyncMode.Disabled || !DisplayServer.WindowCanDraw(window)) return false;

        // The screen's rate is asked of the display server, so not in every frame. Another screen is learnt from the start.
        if (now - _screenReadUsec > 500_000)
        {
            _screenReadUsec = now;
            float hz = DisplayServer.ScreenGetRefreshRate(DisplayServer.WindowGetCurrentScreen(window));
            double screenMs = hz > 0 ? 1000.0 / hz : 0;
            if (Math.Abs(screenMs - _screenMs) > 0.05) _pace.Forget();
            _screenMs = screenMs;
        }

        return true;
    }
}
#endif
