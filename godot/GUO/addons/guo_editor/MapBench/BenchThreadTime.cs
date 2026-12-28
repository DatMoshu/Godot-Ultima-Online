#if TOOLS
namespace GUO.Editor;

using System;
using System.Runtime.InteropServices;

/// <summary>
/// The calling thread's own processor time, so a frame that waited is told apart
/// from a frame that computed. Windows only; elsewhere every value is 0.
/// </summary>
internal static class BenchThreadTime
{
    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentThread();

    [DllImport("kernel32.dll")]
    private static extern bool QueryThreadCycleTime(IntPtr thread, out ulong cycles);

    [DllImport("kernel32.dll")]
    private static extern bool GetThreadTimes(IntPtr thread, out long created, out long exited, out long kernel, out long user);

    /// <summary>The processor's base clock in MHz from the registry (the contract's divisor); 0 if unknown.</summary>
    public static double BaseClockMHz()
    {
        if (!OperatingSystem.IsWindows()) return 0;
        object value = Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "~MHz", null);
        return value is int mhz ? mhz : 0;
    }

    public static ulong Cycles()
    {
        if (!OperatingSystem.IsWindows()) return 0;
        return QueryThreadCycleTime(GetCurrentThread(), out ulong cycles) ? cycles : 0;
    }

    /// <summary>Kernel plus user time, in milliseconds; advances in clock ticks, so use it over seconds.</summary>
    public static double Milliseconds()
    {
        if (!OperatingSystem.IsWindows()) return 0;
        return GetThreadTimes(GetCurrentThread(), out _, out _, out long kernel, out long user) ? (kernel + user) / 10_000.0 : 0;
    }
}
#endif
