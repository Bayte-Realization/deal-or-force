using System;
using System.Linq;

namespace DealOrForce.Simulation;

/// <summary>One country's paid mission. Goodwill is just one component of the displayed opinion.</summary>
public readonly record struct MissionForecast(int Elapsed, int Duration, float Goodwill, float Limit,
    int NextPaymentIn, int DaysToLimit, float Peak, bool ShortOfFunds)
{
    public int Remaining => Math.Max(0, Duration - Elapsed);
}

public static partial class DiplomaticOutreach
{
    private static float MissionEfficiency(Nation sender, Nation target, DiplomaticRelation relation) =>
        (1 - Math.Clamp(PoliticsCore.IdeologicalDistance(sender, target), 0, 1) * .65f) *
        (1 - Math.Clamp(relation.Tension / 100f, 0, 1) * .6f);

    /// <summary>At today's tension and politics, assuming the next instalments are paid.
    /// No new relationship, reason, simulation tick or random draw is created in the campaign.</summary>
    public static MissionForecast? Forecast(Campaign c, Nation sender, Nation target)
    {
        if (c is null || sender is null || target is null) return null;
        var tie = CampaignDiplomacy.Peek(c, sender.Id, target.Id);
        if (Of(tie, sender.Id) is not { } mission || mission.EndsDay <= c.ElapsedDays) return null;
        var now = c.ElapsedDays;
        var next = Math.Max(1L, (long)mission.LastPaidDay + 7 - now);
        var due = next >= mission.EndsDay - now ? -1 : (int)next;
        var shortfall = due >= 0 && (sender.PoliticalPoints < mission.WeeklyPoliticalCost || sender.Treasury < mission.WeeklyCash);
        var held = tie.Reasons.FirstOrDefault(r => r.Id == "diplomatic_outreach");
        var amount = held is null ? 0f : OpinionSystem.Weight(c, held);
        var limit = mission.OpinionCap;
        var gain = mission.WeeklyOpinion * MissionEfficiency(sender, target, tie);
        var peak = amount;
        var eta = amount >= limit && limit > 0 ? 0 : -1;
        if (eta < 0 && due >= 0 && gain > 0 && limit > 0 && OpinionCatalog.Find("diplomatic_outreach") is { Opinion: > 0 } definition)
            eta = ProjectPayments(now, due, mission, held, definition, gain, ref peak);
        return new(Math.Max(0, now - mission.StartedDay), Math.Max(0, mission.EndsDay - mission.StartedDay),
            amount, limit, due, eta, peak, shortfall);
    }

    private static int ProjectPayments(int now, int due, DiplomaticMission mission, OpinionReason held,
        in OpinionModifierDefinition rule, float gain, ref float peak)
    {
        var projection = new OpinionReason();
        // Advance expires before paying on the end date. Missions last at most 730 days.
        var remaining = Math.Min(730, mission.EndsDay - now);
        for (int wait = due; wait < remaining; wait += 7)
        {
            var day = now + wait;
            var carried = held is null ? 0f : OpinionSystem.WeightAt(day, held, rule);
            var paid = Math.Min(mission.OpinionCap, carried + gain);
            peak = Math.Max(peak, paid);
            if (paid >= mission.OpinionCap) return wait;
            projection.GrantedDay = day;
            projection.ExpiresDay = rule.Days > 0 ? day + rule.Days : 0;
            projection.Scale = paid / rule.Opinion;
            projection.Stacks = rule.MaxStacks > 1 ? Math.Min(rule.MaxStacks, (held?.Stacks ?? 0) + 1) : 1;
            held = projection;
        }
        return -1;
    }

    internal static string ForecastHint(MissionForecast quote, DiplomaticMission mission, bool includeBill = true)
    {
        var result = quote.DaysToLimit switch
        {
            0 => Loc.Get("watch.reached"),
            > 0 => Loc.Format("watch.eta.detail", quote.DaysToLimit),
            _ => Loc.Format("watch.no_limit", quote.Peak)
        };
        if (includeBill && quote.NextPaymentIn >= 0)
            result += "\n" + Loc.Format("watch.bill", quote.NextPaymentIn, Fmt.Money(mission.WeeklyCash), mission.WeeklyPoliticalCost);
        if (quote.ShortOfFunds) result += "\n" + Loc.Get("watch.short.detail");
        return result;
    }
}
