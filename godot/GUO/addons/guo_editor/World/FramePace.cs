#if TOOLS
namespace GUO.Editor;

using System;

/// <summary>
/// How long the World tab waits, after a frame is drawn, before the editor reads the input again (WorldView.Pace.cs). What
/// the next frame still waits in its draw is time the pause could have taken. The pause grows in small steps towards that,
/// leaving <see cref="KeepMs"/> of waiting, so the screen's queue stays full; the dearest of the last frames sets the limit;
/// it shrinks at once; after a late frame it is 0.
/// </summary>
internal sealed class FramePace
{
    internal const double KeepMs = 1.5, StepMs = 0.25, BehindMs = 0.25;
    internal const int Frames = 16;

    private readonly double[] _room = new double[Frames];
    private int _count, _at;

    public double PauseMs { get; private set; }

    /// <summary>
    /// One frame's measure, and the pause to take now. <paramref name="tookMs"/> is what the last pause really took (the work
    /// done in it may have been longer), <paramref name="blockedMs"/> what the frame after it waited.
    /// </summary>
    public double Next(double tookMs, double blockedMs, bool late)
    {
        // Nothing left to wait for: the queue gave a buffer at once, so this frame may already have been late.
        if (late || (PauseMs > 0 && blockedMs < BehindMs))
        {
            Reset();
            return 0;
        }

        _room[_at] = tookMs + blockedMs - KeepMs;
        _at = (_at + 1) % Frames;
        _count = Math.Min(Frames, _count + 1);
        double room = _room[0];
        for (int i = 1; i < _count; i++) room = Math.Min(room, _room[i]);
        PauseMs = Math.Max(0, Math.Min(room, PauseMs + StepMs));
        return PauseMs;
    }

    public void Reset()
    {
        PauseMs = 0;
        _count = _at = 0;
    }
}
#endif
