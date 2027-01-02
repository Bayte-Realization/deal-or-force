using System;
using DealOrForce.Simulation;

namespace DealOrForce;

/// <summary>Game days per real second, measured from the same published clock as the date plate.</summary>
internal sealed class CampaignClockRate
{
    // Match FRAME_WINDOW's interval, but count hours so speed 1 need not cross midnight.
    private const ulong WindowMs = 5000;
    private (long Hour, ulong Time)? _start;
    private long _lastHour;
    private ulong _lastTime;
    private double? _rate;

    public double? Observe(GameDate date, ulong now, bool paused, bool reset)
    {
        if (paused)
        {
            _start = null;
            return _rate = null;
        }

        var hour = new HistoricalDate(date.Year, date.Month, date.Day).DayNumber * 24L + date.Hour;
        // A missing window can be the app resuming. Do not mix it into the next reading.
        var interrupted = reset || hour < _lastHour || now - _lastTime > 2 * WindowMs;
        (_lastHour, _lastTime) = (hour, now);
        if (interrupted || _start is not { } start)
        {
            _start = (hour, now);
            return _rate = null;
        }

        var elapsed = now - start.Time;
        if (elapsed < WindowMs) return _rate;
        _start = (hour, now);
        var daysPerSecond = (hour - start.Hour) * 1000d / (24d * elapsed);
        return _rate = Math.Round(daysPerSecond, daysPerSecond < 1 ? 2 : 1);
    }
}
