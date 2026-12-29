#if TOOLS
namespace GUO.Editor;

using System;
using System.Runtime.InteropServices;

/// <summary>
/// The calling thread's own processor time, so time that was waited is told apart from time that was computed: what the
/// load-ahead budget and the frame pace count with. Windows counts the thread's cycles over the processor's base clock; Linux
/// reads CLOCK_THREAD_CPUTIME_ID. Elsewhere <see cref="UnitsPerMs"/> is 0. (The map benchmark keeps a clock of its own, so
/// that it can be laid over any commit.)
/// </summary>
internal static class ThreadTime
{
    private const int ThreadCpuClock = 3; // CLOCK_THREAD_CPUTIME_ID, linux/time.h

    [StructLayout(LayoutKind.Sequential)]
    private struct Timespec
    {
        public nint Seconds;
        public nint Nanoseconds;
    }

    [DllImport("libc.so.6", EntryPoint = "clock_gettime")]
    private static extern int ClockGetTime(int clock, out Timespec time);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentThread();

    [DllImport("kernel32.dll")]
    private static extern bool QueryThreadCycleTime(IntPtr thread, out ulong cycles);

    /// <summary>How many units of <see cref="Stamp"/> are a millisecond; 0 where the thread's time cannot be read.</summary>
    public static readonly double UnitsPerMs = ReadUnitsPerMs();

    /// <summary>This thread's processor time so far. Take two and divide the difference by <see cref="UnitsPerMs"/>.</summary>
    public static ulong Stamp()
    {
        if (OperatingSystem.IsWindows()) return QueryThreadCycleTime(GetCurrentThread(), out ulong cycles) ? cycles : 0;
        if (!OperatingSystem.IsLinux() || ClockGetTime(ThreadCpuClock, out Timespec t) != 0) return 0;
        return (ulong)t.Seconds * 1_000_000_000UL + (ulong)t.Nanoseconds;
    }

    private static double ReadUnitsPerMs()
    {
        if (!OperatingSystem.IsWindows()) return OperatingSystem.IsLinux() ? 1_000_000 : 0;
        object mhz = Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "~MHz", null);
        return mhz is int value ? value * 1000.0 : 0;
    }
}
#endif
