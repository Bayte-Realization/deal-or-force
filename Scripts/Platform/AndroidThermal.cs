using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Godot;

namespace DealOrForce.Platform;

/// <summary>One sampler for the app. Poll only from live scenes and keep binder work off the UI thread.</summary>
internal static class AndroidThermal
{
    internal static readonly MobileFrameBudget Budget = new();
    private static Task<int> _pending;
    private static ulong _next;
    private static bool _unsupported, _sampled;
    private static readonly bool Android = OS.HasFeature("android");

    // Public NDK thermal API, available since Android 11. Older phones and
    // non-Android exports retain the frame policy without a sensor.
    [DllImport("libandroid.so", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern IntPtr AThermal_acquireManager();
    [DllImport("libandroid.so", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int AThermal_getCurrentThermalStatus(IntPtr manager);
    [DllImport("libandroid.so", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern void AThermal_releaseManager(IntPtr manager);

    private static int ReadStatus()
    {
        try
        {
            var manager = AThermal_acquireManager();
            if (manager == IntPtr.Zero) return -1;
            try { return AThermal_getCurrentThermalStatus(manager); }
            finally { AThermal_releaseManager(manager); }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return -2;
        }
        catch (Exception) { return -1; }
    }

    internal static void Poll(ulong now)
    {
        if (!Android || _unsupported) return;
        if (_pending is not null)
        {
            if (!_pending.IsCompleted) return;
            var level = _pending.GetAwaiter().GetResult();
            _pending = null;
            if (level == -2)
            {
                _unsupported = true;
                BootCrashDiagnostics.Step("thermal_unavailable");
                return;
            }
            if (now >= _next)
            {
                // A long suspend may have happened between requesting and
                // consuming the sample. Ask again before relaxing any limit.
                Budget.Observe(-1, now);
            }
            else
            {
                var previous = Budget.Severity;
                Budget.Observe(level, now);
                if (!_sampled || previous != Budget.Severity)
                {
                    _sampled = true;
                    BootCrashDiagnostics.Step("thermal_sample", $"level={level} applied={Budget.Severity}");
                }
            }
        }
        if (now < _next) return;
        _next = now + 5000;
        _pending = Task.Run(ReadStatus);
    }
}
