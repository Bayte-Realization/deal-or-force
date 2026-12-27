using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation.Shell;

/// <summary>One read-only view for both HUDs. Only own missions and shared programmes are visible.</summary>
public static class DiplomaticWatch
{
    public static IReadOnlyList<ShellOutlinerRow> Rows(Campaign c, Nation player) => Rows(c, player, out _);

    internal static IReadOnlyList<ShellOutlinerRow> Rows(Campaign c, Nation player, out List<ShellOutlinerRow> credit)
    {
        credit = null;
        if (player is null || c is null || c.ObserverMode) return Array.Empty<ShellOutlinerRow>();
        List<ShellOutlinerRow> rows = null;
        // Bound by the roster, not the number of active and dormant relationships.
        foreach (var target in c.Nations)
        {
            if (target == null || target.Id == player.Id) continue;
            var tie = CampaignDiplomacy.Peek(c, player.Id, target.Id);
            if (tie is null) continue;
            if (DiplomaticOutreach.Of(tie, player.Id) is { } mission &&
                DiplomaticOutreach.Forecast(c, player, target) is { } quote)
                (rows ??= new()).Add(Mission(target, tie, mission, quote));
            if (AlliancePrograms.Active(tie))
                (rows ??= new()).Add(Programme(c.ElapsedDays, target, tie));
            if (tie.LoanLender >= 0 && tie.LoanOutstanding > 0)
                (credit ??= new()).Add(CreditWatch.Between(c, player, target, tie));
        }
        CreditWatch.AddFunds(c, player, ref credit);
        return rows is null ? Array.Empty<ShellOutlinerRow>() : rows;
    }

    private static ShellOutlinerRow Mission(Nation target, DiplomaticRelation tie, DiplomaticMission mission, MissionForecast quote)
    {
        var topic = "mission:" + target.Id;
        return new("outliner:" + topic, topic, target.DisplayName,
            Loc.Format("watch.opinion", tie.Opinion),
            quote.ShortOfFunds ? ShellAlertSeverity.Warning : ShellAlertSeverity.Opportunity, "DiplomaticWork", target.Id)
        {
            Detail = Line(quote),
            Hint = DiplomaticOutreach.ForecastHint(quote, mission),
            Fraction = quote.Duration > 0 ? Math.Clamp(quote.Elapsed / (float)quote.Duration, 0, 1) : 0
        };
    }

    internal static string Line(MissionForecast quote)
    {
        var status = quote switch
        {
            { ShortOfFunds: true } => Loc.Get("watch.short"),
            { DaysToLimit: 0 } => Loc.Get("watch.reached"),
            { DaysToLimit: > 0 } => Loc.Format("watch.eta", quote.DaysToLimit),
            _ => Loc.Format("watch.peak", Fmt.Number(quote.Peak, "0.#"))
        };
        return Loc.Format("watch.mission", quote.Elapsed, quote.Duration,
            Fmt.Number(quote.Goodwill, "0.#"), Fmt.Number(quote.Limit, "0.#"), status);
    }

    private static ShellOutlinerRow Programme(int day, Nation target, DiplomaticRelation tie)
    {
        var topic = "alliance_work:" + target.Id;
        var title = Loc.Get(AllianceProgramCatalog.Find(tie.AllianceProgram)?.Name ?? tie.AllianceProgram);
        var duration = Math.Max(1, tie.AllianceProgramDuration);
        var paused = tie.AllianceProgramPausedDay >= 0;
        var elapsed = Math.Clamp((paused ? tie.AllianceProgramPausedDay : day) - tie.AllianceProgramStarted, 0, duration);
        var state = paused ? Loc.Get("watch.paused") : Loc.Format("watch.elapsed", elapsed, duration);
        return new("outliner:" + topic, topic, target.DisplayName, state,
            paused ? ShellAlertSeverity.Warning : ShellAlertSeverity.Important, "DiplomaticWork", target.Id)
        {
            Detail = title, Hint = Loc.Format("watch.joint", elapsed, duration, Fmt.Percent(tie.AllianceCohesion)),
            Fraction = elapsed / (float)duration
        };
    }
}
