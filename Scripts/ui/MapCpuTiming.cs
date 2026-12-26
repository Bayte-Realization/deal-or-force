// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Runtime.InteropServices;
using System.Text;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>Optional CPU observations for the thread that moves the camera.
/// A long wall interval can include a driver wait, suspension or preemption.
/// Sampling is off in normal play; no polling thread or timer is created.</summary>
internal static class MapCpuTiming
{
    private struct Bucket
    {
        public string Name;
        public double Wall, Cpu, WorstWall, CpuAtWorstWall;
        public int Count;
    }

    private static Bucket[] _observations;
    private static long _lastNs;
    private static bool _windows;
    internal static bool Active { get; private set; }

    internal static void Configure(int count)
    {
        if (Active || !System.Environment.Is64BitProcess) return;
        if (Array.IndexOf(OS.GetCmdlineUserArgs(), "--map-thread-timing") < 0 &&
            System.Environment.GetEnvironmentVariable("DOF_MAP_THREAD_TIMING") != "1") return;
        var platform = OS.GetName();
        _windows = platform == "Windows";
        if (!_windows && platform is not ("Android" or "Linux")) return;
        try
        {
            if (Now() < 0) return;
            _observations = new Bucket[count];
            Active = true;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            GD.PushWarning("Optional map CPU clock unavailable.");
        }
    }

    internal static void Begin() => _lastNs = Now();

    internal static double Record(string name, double elapsedMs)
    {
        var stamp = Now();
        var previous = _lastNs;
        _lastNs = stamp;
        if (previous < 0 || stamp < previous) return -1;
        double cpu = (stamp - previous) / 1_000_000d;
        for (int i = 0; i < _observations.Length; i++)
        {
            ref var row = ref _observations[i];
            if (row.Name is not null && row.Name != name) continue;
            row.Name = name;
            row.Count++;
            row.Wall += elapsedMs;
            row.Cpu += cpu;
            if (row.WorstWall < elapsedMs) (row.WorstWall, row.CpuAtWorstWall) = (elapsedMs, cpu);
            break;
        }
        return cpu;
    }

    internal static void Flush()
    {
        if (!Active) return;
        var line = new StringBuilder(640).Append("MAP_TIMING units=ms fields=count,wall,cpu,max_wall,cpu_at_max");
        foreach (var row in _observations)
        {
            if (row.Count == 0) continue;
            line.Append(' ').Append(row.Name).Append('=').Append(row.Count).Append(',')
                .Append(DiagnosticLogs.N(row.Wall)).Append(',').Append(DiagnosticLogs.N(row.Cpu)).Append(',')
                .Append(DiagnosticLogs.N(row.WorstWall)).Append(',').Append(DiagnosticLogs.N(row.CpuAtWorstWall));
        }
        Array.Clear(_observations);
        DiagnosticLogs.Write("performance", line.ToString());
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Timespec { public long Seconds, Nanoseconds; }

    [DllImport("libc", EntryPoint = "clock_gettime")]
    private static extern int GetTime(int clock, out Timespec value);
    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentThread();
    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetThreadTimes(IntPtr handle, out long creation, out long exit,
        out long kernelTime, out long userTime);

    private static long Now()
    {
        if (_windows)
            return GetThreadTimes(GetCurrentThread(), out _, out _, out var kernel, out var user)
                ? (kernel + user) * 100 : -1;
        const int ThreadCpuTimeId = 3; // CLOCK_THREAD_CPUTIME_ID on 64-bit Android and Linux.
        return GetTime(ThreadCpuTimeId, out var t) == 0 ? t.Seconds * 1_000_000_000L + t.Nanoseconds : -1;
    }
}
