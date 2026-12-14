using Godot;

namespace DealOrForce;

/// <summary>
/// Throttles heavy HUD and open-modal panel rebuilds to 4-6 Hz (~185 ms minimum gap) during
/// Speed 7-8 fast-forward so the 3D globe camera stays responsive without delaying paused or
/// player-triggered refreshes.
/// </summary>
internal sealed class CampaignHudThrottle
{
    public const ulong FastSpeedHeavyGapMs = 185; // ~5.4 Hz within the 4-6 Hz target band.
    private ulong _lastHeavyRefreshMsec;

    public bool ShouldThrottle(bool fastForward, ulong nowMsec)
    {
        if (!fastForward)
        {
            _lastHeavyRefreshMsec = 0;
            return false;
        }
        if (_lastHeavyRefreshMsec != 0 && nowMsec - _lastHeavyRefreshMsec < FastSpeedHeavyGapMs)
            return true;
        _lastHeavyRefreshMsec = nowMsec;
        return false;
    }

    public ulong ComputeMinGap(bool fastForward, ulong simPolicyGapMs)
    {
        if (!fastForward) return 0;
        return simPolicyGapMs >= FastSpeedHeavyGapMs ? simPolicyGapMs : FastSpeedHeavyGapMs;
    }

    public void Reset() => _lastHeavyRefreshMsec = 0;
}
