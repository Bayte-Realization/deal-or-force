using System;

namespace DealOrForce.Platform;

/// <summary>Android thermal severity, not a temperature. Keep lower user caps.</summary>
internal sealed class MobileFrameBudget
{
    internal const ulong RestAfterMs = 2000;
    internal const ulong RecoveryMs = 15000;
    internal int Severity { get; private set; }
    private ulong? _coolSince;
    private int _coolestAllowed;

    internal void Observe(int level, ulong now)
    {
        // Missing data is not evidence of cooling. On unsupported devices
        // there is still a normal touch and rest policy.
        if (level is < 0 or > 6) { _coolSince = null; return; }
        if (level >= Severity)
        {
            Severity = level;
            _coolSince = null;
            return;
        }
        if (_coolSince is not { } start || now < start)
        {
            _coolSince = now;
            _coolestAllowed = level;
            return;
        }
        _coolestAllowed = Math.Max(_coolestAllowed, level);
        if (now - start < RecoveryMs) return;
        Severity = _coolestAllowed;
        _coolSince = null;
    }

    internal static int MobileMax(int configured) => configured <= 0 ? 60 : Math.Min(60, configured);

    internal int Limit(int configured, int rest, ulong elapsedMs, bool moving, bool quiet)
    {
        var ceiling = Severity switch { >= 5 => 10, 4 => 15, >= 2 => 30, _ => 60 };
        var target = Math.Min(MobileMax(configured), ceiling);
        if (moving || elapsedMs < RestAfterMs) return target;
        if (rest > 0) target = Math.Min(target, quiet ? Math.Min(30, rest) : rest);
        if (quiet && Severity >= 3) target = Math.Min(target, 20);
        return target;
    }
}
