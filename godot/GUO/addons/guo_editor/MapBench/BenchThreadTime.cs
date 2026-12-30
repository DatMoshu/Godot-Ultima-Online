#if TOOLS
namespace GUO.Editor;

using System;
using System.Runtime.InteropServices;

/// <summary>
/// The calling thread's own processor time, so a frame that waited is told apart
/// from a frame that computed. Windows counts the thread's cycles over the
/// processor's base clock; Linux reads CLOCK_THREAD_CPUTIME_ID. Elsewhere every
/// value is 0.
/// </summary>
internal static class BenchThreadTime
{
    private const int ProcessCpuClock = 2; // CLOCK_PROCESS_CPUTIME_ID, linux/time.h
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
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll")]
    private static extern bool GetProcessTimes(IntPtr process, out long created, out long exited, out long kernel, out long user);

    [DllImport("kernel32.dll")]
    private static extern bool QueryThreadCycleTime(IntPtr thread, out ulong cycles);

    [DllImport("kernel32.dll")]
    private static extern bool GetThreadTimes(IntPtr thread, out long created, out long exited, out long kernel, out long user);

    /// <summary>The processor's base clock in MHz from the registry (the contract's divisor on Windows); 0 if unknown or not Windows.</summary>
    public static double BaseClockMHz()
    {
        if (!OperatingSystem.IsWindows()) return 0;
        object value = Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "~MHz", null);
        return value is int mhz ? mhz : 0;
    }

    /// <summary>How many units of <see cref="Stamp"/> are a millisecond (cycles at the base clock on Windows, nanoseconds on Linux); 0 where cpu cannot be measured.</summary>
    public static double UnitsPerMs()
    {
        if (OperatingSystem.IsWindows()) return BaseClockMHz() * 1000;
        return OperatingSystem.IsLinux() ? 1_000_000 : 0;
    }

    /// <summary>This thread's processor time so far. Take two and divide the difference by <see cref="UnitsPerMs"/>.</summary>
    public static ulong Stamp()
    {
        if (OperatingSystem.IsWindows()) return QueryThreadCycleTime(GetCurrentThread(), out ulong cycles) ? cycles : 0;
        return OperatingSystem.IsLinux() ? Nanoseconds() : 0;
    }

    /// <summary>Kernel plus user time, in milliseconds; on Windows it advances in clock ticks, so use it over seconds.</summary>
    public static double Milliseconds()
    {
        if (OperatingSystem.IsWindows())
            return GetThreadTimes(GetCurrentThread(), out _, out _, out long kernel, out long user) ? (kernel + user) / 10_000.0 : 0;
        return OperatingSystem.IsLinux() ? Nanoseconds() / 1_000_000.0 : 0;
    }

    /// <summary>The whole process' processor time so far, in seconds; cheap enough to read at every frame's end.</summary>
    public static double ProcessSeconds()
    {
        if (OperatingSystem.IsWindows())
            return GetProcessTimes(GetCurrentProcess(), out _, out _, out long kernel, out long user) ? (kernel + user) / 1e7 : 0;
        if (!OperatingSystem.IsLinux()) return 0;
        return ClockGetTime(ProcessCpuClock, out Timespec t) == 0 ? t.Seconds + t.Nanoseconds / 1e9 : 0;
    }

    private static ulong Nanoseconds() =>
        ClockGetTime(ThreadCpuClock, out Timespec t) == 0 ? (ulong)t.Seconds * 1_000_000_000UL + (ulong)t.Nanoseconds : 0;
}
#endif
