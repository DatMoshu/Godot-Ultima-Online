#if TOOLS
namespace GUO.Editor;

using System;
using System.Collections.Generic;
using GUO.Renderer;

/// <summary>One route's frames, kept in arrays made before it starts so recording allocates nothing.</summary>
internal sealed class BenchRoute
{
    public readonly string Name;
    public readonly bool Warm;
    /// <summary>Seconds; frames starting after this are not recorded.</summary>
    public double Duration;
    public long Origin;
    public int Count;
    public bool Overflow;
    public readonly double[] T, Work, Interval, Process, Render, Gpu;
    public readonly int[] Land, Statics, X, Y;
    /// <summary>Main-thread processor cycles each frame; turned into milliseconds with the route's own rate.</summary>
    public readonly ulong[] Cycles;
    public ulong CyclesTotal;
    public double MainCpuMs, ProcessCpuMs;
    public readonly List<double> Latency = new(256);
    public readonly List<string> LatencyKind = new(256);
    public int LatencyMissed;
    public readonly int[] Gc = new int[3];
    public readonly double[] WorkingSetMb = new double[2];
    public double CountMsTotal;

    /// <summary>Only for a stage-split run: per frame, each PerfStages stage, the view's own _Process, and allocation.</summary>
    public readonly double[][] Stages;
    public readonly double[] View, AllocKb;

    public BenchRoute(string name, bool warm, int capacity, bool stages)
    {
        Name = name;
        Warm = warm;
        T = new double[capacity];
        Work = new double[capacity];
        Interval = new double[capacity];
        Process = new double[capacity];
        Render = new double[capacity];
        Gpu = new double[capacity];
        Land = new int[capacity];
        Statics = new int[capacity];
        X = new int[capacity];
        Y = new int[capacity];
        Cycles = new ulong[capacity];
        if (stages)
        {
            Stages = new double[(int)PerfStages.Stage.Count][];
            for (int i = 0; i < Stages.Length; i++) Stages[i] = new double[capacity];
            View = new double[capacity];
            AllocKb = new double[capacity];
        }
    }

    public bool Full => Count >= T.Length;
}

internal sealed record BenchJump(int X, int Y, int Pass, double FirstFrameMs, double CompleteMs, int Land, int Statics);

/// <summary>Ms is clock time to the present that shows the edit; CpuMs and CommandCpuMs are main-thread time (0 where unreadable).</summary>
internal sealed record BenchEdit(string Name, string Op, double Ms, double CpuMs, double CommandCpuMs, bool Changed, int LandBefore, int LandAfter,
    int StaticsBefore, int StaticsFirstFrame, int StaticsAfter);
#endif
