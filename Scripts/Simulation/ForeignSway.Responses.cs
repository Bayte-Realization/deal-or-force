// SPDX-License-Identifier: GPL-3.0-only
using System;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    public bool SwayResponsesEnabled { get; set; } = true;
    public float SwayRestrictionPoints { get; set; } = 25f;
    public int SwayRestrictionDays { get; set; } = 365;
    public float SwayRestrictionKept { get; set; } = .7f;
    public float SwayCounterWeeklyPoints { get; set; } = .5f;
    public float SwayCounterDecay { get; set; } = 2f;
    public float SwayAiCounterAt { get; set; } = 30f;
    public float SwayAiRestrictAt { get; set; } = 50f;
    public float SwayMediaLimitsGrowth { get; set; } = .5f;
    public float SwayRegistryGrowth { get; set; } = .6f;
    public float SwayRegistryExposure { get; set; } = 2f;
    public float SwayDirectedGrowth { get; set; } = .3f;
    public float SwayPluralGrowth { get; set; } = 1.1f;
}

/// <summary>One domestic policy per foreign stake. The existing dates travel
/// with the stake in saves and network snapshots. No new list grows over time.</summary>
public static partial class ForeignSway
{
    public static bool ResponsesOn(Campaign c) => ProgrammesOn(c) && c.Defines.SwayResponsesEnabled;

    private static bool IsResponse(SwayAction action) =>
        action is SwayAction.Restrict or SwayAction.Counter or SwayAction.EndCounter;

    public static bool Restricted(Campaign c, SwayStake stake) =>
        stake is { BlockedUntilDay: >= 0 } && stake.BlockedUntilDay > c.ElapsedDays && ResponsesOn(c);

    private static bool CanDisplace(Campaign c, SwayStake row) =>
        row.Programmes == 0 && row.Stake < c.Defines.SwayEvictionFloor && !Restricted(c, row);

    private static float Nonnegative(float value, float fallback) =>
        float.IsFinite(value) ? MathF.Max(0f, value) : fallback;

    public static int RestrictionDays(Defines d) => Math.Clamp(d.SwayRestrictionDays, 1, 36500);
    public static float RestrictionKept(Defines d) => MathF.Min(1f, Nonnegative(d.SwayRestrictionKept, .7f));
    public static float CounterMultiplier(Defines d) => Math.Clamp(Nonnegative(d.SwayCounterDecay, 2f), 1f, 100f);
    public static int CounterPeriod(Defines d) => Math.Clamp(d.SwayReviewDays, 1, 28);
    public static float ResponsePrice(Defines d, SwayAction action) => action switch
    {
        SwayAction.Restrict => Nonnegative(d.SwayRestrictionPoints, 25f),
        SwayAction.Counter => Nonnegative(d.SwayCounterWeeklyPoints, .5f) * (CounterPeriod(d) / 7f),
        _ => 0f
    };

    // Never charge for a counter against a passive floor. Programmes, ties,
    // loans and treaty income are independent and may still move the total.
    public static float ExtraDecay(Defines d, SwayStake row)
    {
        var excess = MathF.Max(0f, row.Stake - row.Passive);
        var decay = Math.Clamp(d.SwayDecay, 0f, 1f) * excess;
        return MathF.Min(excess, decay * CounterMultiplier(d)) - decay;
    }

    private static bool CanPay(Nation home, float price) =>
        float.IsFinite(price) && float.IsFinite(home.PoliticalPoints) && home.PoliticalPoints >= price;

    private static SwayRefusal CheckResponse(Campaign c, Nation home, Nation power, SwayAction action)
    {
        var d = c.Defines;
        if (!d.SwayResponsesEnabled) return SwayRefusal.Off;
        var row = StakeOf(home, power.Id);
        if (row is null) return SwayRefusal.NoPresence;
        switch (action)
        {
            case SwayAction.EndCounter:
                return row.CounteredUntilDay < 0 ? SwayRefusal.CounterAbsent : SwayRefusal.None;
            case SwayAction.Restrict:
                if (Restricted(c, row)) return SwayRefusal.AlreadyRestricted;
                if (row.Tier < 1 && row.Stake < d.SwayPresenceAt) return SwayRefusal.NoPresence;
                break;
            case SwayAction.Counter:
                if (row.CounteredUntilDay >= 0) return SwayRefusal.CounterActive;
                if (!(ExtraDecay(d, row) > .0001f)) return SwayRefusal.NoExcess;
                break;
            default: return SwayRefusal.UnknownProgramme;
        }
        return CanPay(home, ResponsePrice(d, action)) ? SwayRefusal.None : SwayRefusal.ResponsePrice;
    }

    private static string ResponseRefusal(Campaign c, SwayRefusal reason, int issuer, int target, SwayAction action)
    {
        var home = c.NationById(issuer);
        return reason switch
        {
            SwayRefusal.NoPresence => Loc.Format("sway.response.presence", Fmt.Number(c.Defines.SwayPresenceAt, "0.#")),
            SwayRefusal.AlreadyRestricted => Loc.Format("sway.response.remaining",
                Math.Max(0, (StakeOf(home, target)?.BlockedUntilDay ?? 0) - c.ElapsedDays)),
            SwayRefusal.NoExcess => Loc.Get("sway.response.no_excess"),
            SwayRefusal.CounterActive => Loc.Get("sway.response.running"),
            SwayRefusal.CounterAbsent => Loc.Get("sway.response.stopped"),
            _ => Loc.Format("sway.refuse.credit_fmt", Fmt.Number(ResponsePrice(c.Defines, action), "0.###"),
                Fmt.Number(home.PoliticalPoints, "0.###"))
        };
    }

    private static bool Respond(Campaign c, Nation home, Nation power, SwayAction action)
    {
        var row = StakeOf(home, power.Id);
        if (row is null) return false;
        var price = ResponsePrice(c.Defines, action);
        home.PoliticalPoints -= price;
        c.SwayCounters.ResponsePoints += price;
        if (action == SwayAction.Restrict)
        {
            c.SwayCounters.Restrictions++;
            EndProgrammes(c, home, row, -1, null);
            row.BlockedUntilDay = c.ElapsedDays + RestrictionDays(c.Defines);
            var prior = row.Stake;
            row.Stake *= RestrictionKept(c.Defines);
            row.WeeklyDelta += row.Stake - prior;
            Tiers(c.Defines, home.SwayStakes);
            WritePairTerm(c, home, power.Id);
            var relation = CampaignDiplomacy.Get(c, home.Id, power.Id);
            OpinionSystem.Remember(c, relation, "expelled_our_programmes");
            c.Chronicle.Record(c, "sway_restricted", home.Id, power.Id, isPublic: false);
        }
        else
        {
            if (action == SwayAction.Counter) c.SwayCounters.CountersStarted++;
            row.CounteredUntilDay = action == SwayAction.Counter ? c.ElapsedDays + CounterPeriod(c.Defines) : -1;
        }
        c.MarkStrategicChange();
        return true;
    }

    private static bool RenewCounter(Campaign c, Nation home, SwayStake row)
    {
        if (!ResponsesOn(c) || !IsCountry(c, c.NationById(row.Actor)) || !(ExtraDecay(c.Defines, row) > .0001f))
        {
            row.CounteredUntilDay = -1;
            return false;
        }
        // The first payment buys one review, even when the measure was
        // started just after this country's weekly turn. Consume that credit
        // before asking for another payment at the following review.
        if (c.ElapsedDays <= row.CounteredUntilDay)
        {
            row.CounteredUntilDay = c.ElapsedDays;
            return true;
        }
        float price = ResponsePrice(c.Defines, SwayAction.Counter);
        if (!CanPay(home, price))
        {
            row.CounteredUntilDay = -1;
            c.SwayCounters.CounterLapses++;
            c.Chronicle.Record(c, "sway_counter_lapsed", home.Id, row.Actor, isPublic: false);
            return false;
        }
        home.PoliticalPoints -= price;
        c.SwayCounters.CounterRenewals++;
        c.SwayCounters.ResponsePoints += price;
        row.CounteredUntilDay = c.ElapsedDays;
        return true;
    }
}
