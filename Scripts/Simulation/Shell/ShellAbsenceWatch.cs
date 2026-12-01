namespace DealOrForce.Simulation.Shell;

/// <summary>What the watch asks of whoever can read the world.</summary>
public enum AbsenceAsk
{
    Nothing,

    /// <summary>An absence begins: count the world and hand the mark over (<see cref="ShellAbsenceWatch.Begin"/>).</summary>
    Count,

    /// <summary>The player is back after long enough: make the report and say so (<see cref="ShellAbsenceWatch.Reported"/>).</summary>
    Report,

    /// <summary>The world runs on at speed: a report still on the screen is about time long past.</summary>
    Dismiss
}

/// <summary>
/// Whether the player has been away.
///
/// Away is a stretch of fast time - speed 7 or 8 - in which they open nothing: a year of it, and
/// then a pause or a slower speed, and there is something to tell. A screen over the map breaks
/// the stretch for as long as it is open. A panel beside the map breaks it when it is opened; one
/// left open from before says nothing about who is looking. A dialog the game itself puts up
/// (an event, an offer of peace) is nobody's decision to look: the clock standing under it is
/// neither away nor back, and the stretch goes on when it closes and time runs again.
///
/// A pause has to last a moment before it counts, so that a stutter of the clock - a save, a tap
/// on the wrong button - does not cut a stretch in two.
///
/// Arithmetic on what it is told, once a frame; it reads nothing itself.
/// </summary>
public sealed class ShellAbsenceWatch
{
    public const int FastSpeed = 7;
    public const int LeastDays = 365;
    public const double SettleSeconds = 0.8;

    private Campaign _world;
    private AbsenceMark _mark;
    private double _slowFor;
    private bool _panelWasOpen;

    /// <summary>The mark the running or just ended absence began with; null when there is none.</summary>
    public AbsenceMark Mark => _mark;

    public AbsenceAsk Step(Campaign world, int day, bool paused, int speed, bool screenOpen, bool panelOpen, bool gameDialogOpen, double delta)
    {
        if (world is null) { Reset(); return AbsenceAsk.Nothing; }
        if (!ReferenceEquals(_world, world))
        {
            Reset();
            _world = world;
            _panelWasOpen = panelOpen;
        }
        var opened = panelOpen && !_panelWasOpen;
        _panelWasOpen = panelOpen;
        if (gameDialogOpen) { _slowFor = 0; return AbsenceAsk.Nothing; }
        if (!paused && speed >= FastSpeed)
        {
            _slowFor = 0;
            if (screenOpen || opened) _mark = null;
            if (screenOpen) return AbsenceAsk.Nothing;
            return _mark is null ? AbsenceAsk.Count : day - _mark.Day >= 1 ? AbsenceAsk.Dismiss : AbsenceAsk.Nothing;
        }
        if (_mark is null) return AbsenceAsk.Nothing;
        // Looking at a screen is being back without needing to be told.
        if (screenOpen) { Reported(); return AbsenceAsk.Nothing; }
        _slowFor += delta;
        if (_slowFor < SettleSeconds) return AbsenceAsk.Nothing;
        if (day - _mark.Day >= LeastDays) return AbsenceAsk.Report;
        Reported();
        return AbsenceAsk.Nothing;
    }

    /// <summary>The answer to <see cref="AbsenceAsk.Count"/>.</summary>
    public void Begin(AbsenceMark mark) => _mark = mark;

    /// <summary>The answer to <see cref="AbsenceAsk.Report"/>: told once. The stretch is over either way.</summary>
    public void Reported()
    {
        _mark = null;
        _slowFor = 0;
    }

    public void Reset()
    {
        _world = null;
        _mark = null;
        _slowFor = 0;
        _panelWasOpen = false;
    }
}
