#if TOOLS
namespace GUO.Editor;

using System;
using System.Collections.Generic;
using GUO.Renderer;

/// <summary>One route's presented frames, kept in arrays made before it starts so recording allocates nothing.</summary>
internal sealed class BenchRoute
{
    public readonly string Name;
    public readonly int Pass;
    /// <summary>Seconds; frames starting after this are not recorded.</summary>
    public double Duration;
    public long Origin, LastPresent;
    /// <summary>Where the route's measured span begins: the end of the frame before its first recorded one.</summary>
    public long Start, CpuStartAt, ObserverStartAt;
    public double ProcessStartS, ProcessEndS;
    public int Count;
    public bool Overflow;
    public readonly double[] T, X, Y, Interval, Inside, Work, Process, Render, Gpu;
    public readonly bool[] Drawn;
    public readonly int[] Land, Statics;
    /// <summary>Main-thread processor time in BenchThreadTime.Stamp units: end to end, inside the frame, and the instrument's.</summary>
    public readonly long[] Cpu, CpuInside, Observer;
    public readonly List<double> Latency = new(256);
    /// <summary>For each latency sample: its id, the recorded frame it ended in, and the displacement that frame showed, in screen pixels.</summary>
    public readonly List<int> SampleIds = new(256), SampleFrames = new(256);
    public readonly List<double> Displacement = new(256);
    public double[] Due = Array.Empty<double>(), SentMs = Array.Empty<double>();
    public int Planned, Unresolved;
    public readonly List<double> LatencyDrag = new(64);
    public int Late, Missed, Sent;
    public readonly int[] Gc = new int[3];
    public readonly double[] WorkingSetMb = new double[2];

    /// <summary>Only for a stage-split run: per frame, each PerfStages stage, the view's own _Process, and allocation.</summary>
    public readonly double[][] Stages;
    public readonly double[] View, AllocKb;

    public BenchRoute(string name, int pass, int capacity, bool stages)
    {
        Name = name;
        Pass = pass;
        T = new double[capacity];
        X = new double[capacity];
        Y = new double[capacity];
        Interval = new double[capacity];
        Inside = new double[capacity];
        Work = new double[capacity];
        Process = new double[capacity];
        Render = new double[capacity];
        Gpu = new double[capacity];
        Drawn = new bool[capacity];
        Land = new int[capacity];
        Statics = new int[capacity];
        Cpu = new long[capacity];
        CpuInside = new long[capacity];
        Observer = new long[capacity];
        if (stages)
        {
            Stages = new double[(int)PerfStages.Stage.Count][];
            for (int i = 0; i < Stages.Length; i++) Stages[i] = new double[capacity];
            View = new double[capacity];
            AllocKb = new double[capacity];
        }
    }

    public bool Full => Count >= T.Length;

    /// <summary>The share of drawn frames that repeat the camera position of the drawn frame before them.</summary>
    public double RepeatedShare()
    {
        int drawn = 0, same = 0;
        double x = double.NaN, y = double.NaN;
        for (int i = 0; i < Count; i++)
        {
            if (!Drawn[i]) continue;
            double nx = Math.Round(X[i], 3), ny = Math.Round(Y[i], 3);
            if (drawn++ > 0 && nx == x && ny == y) same++;
            (x, y) = (nx, ny);
        }

        return drawn > 1 ? (double)same / (drawn - 1) : 0;
    }
}

/// <summary>A jump; times in milliseconds from the command, NaN where the event never came.</summary>
internal sealed record BenchJump(int X, int Y, int Pass, double First, double Visible, double Complete, double Cpu, int Land, int Statics,
    int Cells, string CellsSha256, int NoDrawLand);

internal sealed record BenchEdit(string Name, string Op, double Visible, double Done, double Cpu, bool Changed, int Cells,
    string CellsSha256, int NoDrawLand, long JitMethods, double JitMs);

/// <summary>What one jump or edit waits for: the frames after its command.</summary>
internal sealed class BenchWatch
{
    public long Issued, IssuedCpu, First, Visible, VisibleCpu;
    /// <summary>Null when the program's data, as just drawn, shows what the command asked for.</summary>
    public Func<string> Pending;
    public string Why = "no frame was presented";
    public readonly List<(long At, int Land, int Statics)> Frames = new(4096);
}
#endif
