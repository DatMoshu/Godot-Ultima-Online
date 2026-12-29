#if TOOLS
namespace GUO.Editor;

using System;
using Godot;

/// <summary>
/// The World tab waits first and reads the input then. Godot's loop reads the events, runs <c>_Process</c>, draws (and waits
/// there for a free picture buffer), runs C#'s end-of-frame callback, and starts over: a frame that waits in its draw shows
/// input that was read before the wait. So the wait is taken here, in that callback, before the next events are read, and the
/// draw then finds a buffer nearly at once. Work that can wait (loading ahead, freeing blocks) is done in the same place, so
/// it never stands between the hand and the picture. <c>GUO_EDITOR_PACE=0</c> turns the pause off; no editor setting changes.
/// </summary>
public partial class WorldView
{
    private readonly bool _paceOn = System.Environment.GetEnvironmentVariable("GUO_EDITOR_PACE") != "0";
    private readonly FramePace _pace = new();
    private bool _afterFramePosted;
    private ulong _paceEndUsec, _paceEndCpu, _pacedAtUsec, _screenReadUsec;
    private int _framesDrawnSeen;
    private double _pauseTookMs, _screenMs;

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

        int drawn = Engine.GetFramesDrawn();
        bool moved = drawn != _framesDrawnSeen;
        _framesDrawnSeen = drawn;
        double pause = 0;
        if (moved && CanPause(start))
        {
            if (_paceEndUsec != 0)
            {
                // Since the last pause: the time that passed, less the time this thread worked.
                double wall = (start - _paceEndUsec) / 1000.0;
                double blocked = wall - (cpu - _paceEndCpu) / ThreadTime.UnitsPerMs;
                bool late = _screenMs > 0 && (start - _pacedAtUsec) / 1000.0 > _screenMs * 1.5;
                pause = _pace.Next(_pauseTookMs, Math.Max(0, blocked), late);
            }
        }
        else
        {
            _pace.Reset(); // at rest, hidden or without vsync: no pause, and the measure starts over
        }

        _pacedAtUsec = start;
        long left = (long)(start + pause * 1000) - (long)Time.GetTicksUsec();
        if (pause > 0 && left > 0) OS.DelayUsec((int)left);
        _paceEndUsec = Time.GetTicksUsec();
        _paceEndCpu = ThreadTime.UnitsPerMs > 0 ? ThreadTime.Stamp() : 0;
        _pauseTookMs = (_paceEndUsec - start) / 1000.0;
    }

    private bool CanPause(ulong now)
    {
        if (!_paceOn || ThreadTime.UnitsPerMs <= 0 || !IsVisibleInTree() || _host.CaptureTicks != null) return false;
        int window = GetWindow().GetWindowId();
        if (DisplayServer.WindowGetVsyncMode(window) == DisplayServer.VSyncMode.Disabled || !DisplayServer.WindowCanDraw(window)) return false;

        // The screen's rate is asked of the display server, so not in every frame.
        if (now - _screenReadUsec > 2_000_000)
        {
            _screenReadUsec = now;
            float hz = DisplayServer.ScreenGetRefreshRate(DisplayServer.WindowGetCurrentScreen(window));
            _screenMs = hz > 0 ? 1000.0 / hz : 0;
        }

        return true;
    }
}
#endif
