#if TOOLS
namespace GUO.Editor;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Godot;

/// <summary>
/// Pushes prepared input events into Godot's input queue from a thread of its own, at the times of a schedule, so they
/// arrive at random moments of a frame, as a user's input does. One sample at a time: the next one waits until the frame
/// that shows the last has been seen. Nothing on this thread touches a node.
/// </summary>
internal sealed class BenchInjector
{
    /// <summary>The device id of sample 0; sample i carries DeviceBase + i, so the view's handler can tell which.</summary>
    public const int DeviceBase = 0x5B000;

    private readonly double[] _offsetMs;
    private readonly InputEvent[][] _events;
    private readonly Random _jitter;
    private Thread _thread;
    private volatile bool _stop;
    private volatile int _sent, _resolved;

    /// <summary>When each sample went into the queue (Stopwatch ticks); 0 until it has.</summary>
    public readonly long[] SentAt;

    public int Count => _offsetMs.Length;
    /// <summary>When each sample is meant to go, milliseconds from the origin.</summary>
    public IReadOnlyList<double> DueMs => _offsetMs;
    public int Sent => _sent;
    public int Resolved => _resolved;

    /// <summary>The outstanding sample was shown, or given up.</summary>
    public void Resolve() => _resolved++;

    public BenchInjector(double[] offsetMs, InputEvent[][] events, int seed)
    {
        _offsetMs = offsetMs;
        _events = events;
        _jitter = new Random(seed);
        SentAt = new long[offsetMs.Length];
    }

    public void Start(long origin, double endMs)
    {
        _thread = new Thread(() => Run(origin, endMs)) { IsBackground = true, Name = "GuoBenchInput", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    public void Stop()
    {
        _stop = true;
        _thread?.Join();
        _thread = null;
    }

    private void Run(long origin, double endMs)
    {
        double perMs = Stopwatch.Frequency / 1000.0;
        for (int i = 0; i < _offsetMs.Length && !_stop; i++)
        {
            long due = origin + (long)(_offsetMs[i] * perMs);
            while (!_stop && due - Stopwatch.GetTimestamp() > 2 * perMs) Thread.Sleep(1);
            while (!_stop && Stopwatch.GetTimestamp() < due) Thread.SpinWait(64);
            if (_resolved < i)
            {
                while (!_stop && _resolved < i) Thread.Sleep(1);
                Thread.Sleep(_jitter.Next(0, 17)); // still a random moment of the frame
            }

            if (_stop || (Stopwatch.GetTimestamp() - origin) / perMs >= endMs) break;
            Volatile.Write(ref SentAt[i], Stopwatch.GetTimestamp());
            _sent = i + 1;
            foreach (InputEvent e in _events[i]) Input.ParseInputEvent(e);
        }
    }
}
#endif
