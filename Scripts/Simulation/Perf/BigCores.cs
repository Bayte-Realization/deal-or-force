using System;
using System.IO;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation;

/// <summary>
/// Keeps the simulation's threads on a phone's fast cores.
///
/// A phone has two or three kinds of core and the scheduler puts a thread by how busy it has been.
/// The simulation's own thread is always busy and lands on a fast one; the pool's workers wake for
/// half a millisecond, sleep, and look idle, so on the Galaxy S22 every one of them was kept on the
/// four slow in-order cores (ps, 1 December 2026: workers on 0-3 in 90 samples of 90, the simulation
/// and the frame on 4-7). A loop split four ways then waits for its slowest quarter, and that quarter
/// took longer than the whole loop had to. A worker says once which cores it wants, and the kernel
/// remembers it for as long as the thread lives.
///
/// Wall time only: the world is the same wherever a loop's parts are computed.
/// </summary>
public static class BigCores
{
    /// <summary>With fewer fast cores than this the frame, the driver and the simulation need them all.</summary>
    public const int FewestFastCores = 3;

    [ThreadStatic] private static bool t_claimed;

    private static readonly ulong Wanted =
        OperatingSystem.IsAndroid() && Environment.GetEnvironmentVariable("DOF_BIG_CORES") != "0" ? ReadMask() : 0UL;

    /// <summary>The cores asked for, one bit each; zero when threads are left to the scheduler.</summary>
    public static ulong Mask => Wanted;

    /// <summary>Asks for the fast cores on behalf of this thread, once. Costs a test of a flag after that.</summary>
    public static void Claim()
    {
        if (t_claimed) return;
        t_claimed = true;
        if (Wanted == 0UL) return;
        try
        {
            var mask = Wanted;
            SetAffinity(0, sizeof(ulong), ref mask);
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
        {
            // A system without the call keeps the scheduler's choice.
        }
    }

    /// <summary>
    /// Which cores are fast, from each core's top frequency: all but the slowest kind, when there are
    /// at least <see cref="FewestFastCores"/> of them. Zero when the cores are alike, unknown, or the
    /// fast ones are too few to share.
    /// </summary>
    internal static ulong MaskOf(ReadOnlySpan<long> topFrequencies)
    {
        if (topFrequencies.Length is 0 or > 64) return 0UL;
        var slowest = long.MaxValue;
        foreach (var frequency in topFrequencies)
        {
            if (frequency <= 0) return 0UL;
            slowest = Math.Min(slowest, frequency);
        }
        var mask = 0UL;
        var count = 0;
        for (var core = 0; core < topFrequencies.Length; core++)
        {
            if (topFrequencies[core] == slowest) continue;
            mask |= 1UL << core;
            count++;
        }
        return count >= FewestFastCores ? mask : 0UL;
    }

    /// <summary>
    /// The share of their top clock the phone allows its fast cores now: 1 when cool, about a third when the system
    /// has throttled a hot phone, -1 where it cannot be read. For the performance log.
    /// </summary>
    public static double ClockAllowance()
    {
        if (!OperatingSystem.IsAndroid()) return -1;
        try
        {
            double top = 0, allowed = 0;
            var cores = Math.Min(Environment.ProcessorCount, 64);
            for (var core = 0; core < cores; core++)
            {
                if (Wanted != 0UL && (Wanted & (1UL << core)) == 0UL) continue;
                var folder = $"/sys/devices/system/cpu/cpu{core}/cpufreq/";
                if (!long.TryParse(File.ReadAllText(folder + "cpuinfo_max_freq").AsSpan().Trim(), out var most) ||
                    !long.TryParse(File.ReadAllText(folder + "scaling_max_freq").AsSpan().Trim(), out var now)) return -1;
                top += most;
                allowed += now;
            }
            return top > 0 ? allowed / top : -1;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return -1;
        }
    }

    private static ulong ReadMask()
    {
        try
        {
            var frequencies = new long[Math.Min(Environment.ProcessorCount, 64)];
            for (var core = 0; core < frequencies.Length; core++)
            {
                var path = $"/sys/devices/system/cpu/cpu{core}/cpufreq/cpuinfo_max_freq";
                if (!File.Exists(path) || !long.TryParse(File.ReadAllText(path).AsSpan().Trim(), out frequencies[core])) return 0UL;
            }
            return MaskOf(frequencies);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return 0UL;
        }
    }

    [DllImport("libc", EntryPoint = "sched_setaffinity")]
    private static extern int SetAffinity(int thread, nint size, ref ulong mask);
}
