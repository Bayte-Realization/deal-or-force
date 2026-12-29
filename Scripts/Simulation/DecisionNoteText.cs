using System.Globalization;

namespace DealOrForce.Simulation;

/// <summary>Format just the answer and its known fate. No access to the next chapter,
/// its costs, hidden conditions or AI decision rules is needed to read the journal.</summary>
internal static class DecisionNoteText
{
    internal static AgendaWorkspace.Entry Describe(Campaign world, DecisionNote note)
    {
        var abroad = note.State == FollowUpState.Delivered && world.PendingEvents.Exists(p =>
            p.Court is { Hearing: true } && p.Id == note.PendingId && p.JournalOwner == note.Owner);
        var state = note.Closed ? AgendaWorkspace.Status.Completed :
            note.State == FollowUpState.Delivered && !abroad ? AgendaWorkspace.Status.Ready : AgendaWorkspace.Status.Active;
        var title = Caption(note.Question, "history.decision.untitled");
        var answer = Loc.Format("history.decision.chosen", DateAt(world, note, note.Day),
            Caption(note.Choice, "history.decision.recorded"));
        var (key, status) = note.State switch
        {
            FollowUpState.Waiting => ("history.decision.waiting", "history.decision.active"),
            FollowUpState.Busy => ("history.decision.busy", world.PendingEvents.Exists(p => p.NationId == note.Owner)
                ? "history.decision.queued" : "history.decision.deferred"),
            FollowUpState.Delivered when abroad => ("port_court.sent", "port_court.wait"),
            FollowUpState.Delivered => ("history.decision.delivered", "history.decision.open"),
            FollowUpState.Answered => ("history.decision.answered", "history.decision.replied"),
            FollowUpState.Expired => ("history.decision.expired", "history.decision.timeout"),
            FollowUpState.EraChanged => ("history.decision.era", "history.decision.new_era"),
            FollowUpState.LandLost => ("history.decision.land", "history.decision.lost_land"),
            FollowUpState.Unavailable => ("history.decision.unavailable", "history.decision.done"),
            _ => ("history.decision.changed", "history.decision.done")
        };
        var day = note.State == FollowUpState.Waiting ? note.Due : note.ChangedDay;
        var reason = Outcome(note, key, DateAt(world, note, day));
        if (note.BusyDay > 0 && note.State != FollowUpState.Busy)
            reason += "\n" + Loc.Format("history.decision.postponed", DateAt(world, note, note.BusyDay));
        return new("choice." + note.Sequence.ToString(CultureInfo.InvariantCulture), title, answer, state, reason)
            { HistoryStatus = Loc.Get(status) };
    }

    private static string Outcome(DecisionNote note, string key, string date)
    {
        if (!note.Closed || string.IsNullOrEmpty(note.Reply)) return Loc.Format(key, date);
        var reply = Caption(note.Reply, "history.decision.recorded");
        // An unanswered port hearing closes without a default ruling. Its receipt already explains the timeout and fee.
        if (note is { State: FollowUpState.Expired, Reply: "port_court.timeout" })
            return Loc.Format("history.decision.chosen", date, reply);
        return Loc.Format(key, date) + "\n" + reply;
    }

    private static string Caption(string key, string fallback)
    {
        if (string.IsNullOrWhiteSpace(key)) return Loc.Get(fallback);
        if (Loc.Has(key)) return Loc.Get(key);
        // Keep literal mod prose. If the language pack was removed, avoid
        // printing an opaque dotted or underscored catalogue key.
        return key.Contains(' ') || (!key.Contains('.') && !key.Contains('_')) ? key : Loc.Get(fallback);
    }

    private static string DateAt(Campaign world, DecisionNote note, int day)
    {
        var date = note.Date;
        if (date.Year is >= -9999 and <= 9999 && date.Month is >= 1 and <= 12 && date.Day is >= 1 and <= 31)
        {
            var start = new HistoricalDate(date.Year, date.Month, date.Day);
            long number = start.DayNumber + (long)day - note.Day;
            if (number >= new HistoricalDate(-9999, 1, 1).DayNumber && number <= new HistoricalDate(9999, 12, 31).DayNumber)
            {
                var value = HistoricalDate.FromDayNumber((int)number);
                return new GameDate(value.Year, value.Month, value.Day).Display(world.Calendar);
            }
        }
        return Loc.Format("history.decision.day", day);
    }
}
