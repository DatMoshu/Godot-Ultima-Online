#if TOOLS
namespace GUO.Editor;

using System;
using System.Diagnostics;
using System.Threading;
using Godot;

/// <summary>
/// Pushes prepared input events into Godot's input queue from a thread of its
/// own, at the times of a schedule, so they arrive at random moments of a
/// frame, as a user's input does. The engine delivers them with its next input
/// flush; nothing on this thread touches a node.
/// </summary>
internal sealed class BenchInjector
{
    /// <summary>The device id of sample 0; sample i carries DeviceBase + i, so the view's handler can tell which.</summary>
    public const int DeviceBase = 0x5B000;

    private readonly double[] _offsetMs;
    private readonly InputEvent[][] _events;
    private Thread _thread;
    private volatile bool _stop;

    /// <summary>When each sample went into the queue (Stopwatch ticks); 0 until it has.</summary>
    public readonly long[] SentAt;

    public int Count => _offsetMs.Length;

    public BenchInjector(double[] offsetMs, InputEvent[][] events)
    {
        _offsetMs = offsetMs;
        _events = events;
        SentAt = new long[offsetMs.Length];
    }

    public void Start(long origin)
    {
        _thread = new Thread(() => Run(origin)) { IsBackground = true, Name = "GuoBenchInput", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    public void Stop()
    {
        _stop = true;
        _thread?.Join();
        _thread = null;
    }

    private void Run(long origin)
    {
        double perMs = Stopwatch.Frequency / 1000.0;
        for (int i = 0; i < _offsetMs.Length && !_stop; i++)
        {
            long due = origin + (long)(_offsetMs[i] * perMs);
            while (!_stop && due - Stopwatch.GetTimestamp() > 2 * perMs) Thread.Sleep(1);
            while (!_stop && Stopwatch.GetTimestamp() < due) Thread.SpinWait(64);
            if (_stop) break;
            Volatile.Write(ref SentAt[i], Stopwatch.GetTimestamp());
            foreach (InputEvent e in _events[i]) Input.ParseInputEvent(e);
        }
    }
}
#endif
