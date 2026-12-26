using System.Globalization;

namespace DealOrForce.Simulation;

/// <summary>Format just the answer and its known fate. No access to the next chapter,
/// its costs, hidden conditions or AI decision rules is needed to read the journal.</summary>
internal static class DecisionNoteText
{
    internal static AgendaWorkspace.Entry Describe(Campaign world, DecisionNote note)
    {
        var state = note.Closed ? AgendaWorkspace.Status.Completed :
            note.State == FollowUpState.Delivered ? AgendaWorkspace.Status.Ready : AgendaWorkspace.Status.Active;
        var title = Caption(note.Question, "history.decision.untitled");
        var answer = Loc.Format("history.decision.chosen", DateAt(world, note, note.Day),
            Caption(note.Choice, "history.decision.recorded"));
        string key = note.State switch
        {
            FollowUpState.Waiting => "history.decision.waiting",
            FollowUpState.Busy => "history.decision.busy",
            FollowUpState.Delivered => "history.decision.delivered",
            FollowUpState.Answered => "history.decision.answered",
            FollowUpState.Expired => "history.decision.expired",
            FollowUpState.EraChanged => "history.decision.era",
            FollowUpState.LandLost => "history.decision.land",
            FollowUpState.Unavailable => "history.decision.unavailable",
            _ => "history.decision.changed"
        };
        var day = note.State == FollowUpState.Waiting ? note.Due : note.ChangedDay;
        var reason = Loc.Format(key, DateAt(world, note, day));
        if (note.State is FollowUpState.Answered or FollowUpState.Expired && !string.IsNullOrEmpty(note.Reply))
            reason += "\n" + Caption(note.Reply, "history.decision.recorded");
        return new("choice." + note.Sequence.ToString(CultureInfo.InvariantCulture), title, answer, state, reason);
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
