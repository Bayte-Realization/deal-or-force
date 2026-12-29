// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DealOrForce.Simulation;

// A map without a local muster still reads the original story and its saved answers.
internal sealed record MusterRule(float Share, ScriptedTrigger Trigger)
{
    internal static bool Read(CampaignEventDefinition card, JsonElement source, List<string> errors)
    {
        if (!source.TryGetProperty("muster", out var body)) return true;
        if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("worker_share", out var fraction) ||
            fraction.ValueKind != JsonValueKind.Number || !fraction.TryGetSingle(out var share) ||
            !float.IsFinite(share) || share is < 0 or >= 1 ||
            card.Historical || card.Era.Length == 0 || !card.Record || card.ChronicleKind != "era_choice" || card.PortCourt != null ||
            card.Options.Length != 3 || card.Options.Any(o => o.Next.Length == 0 || o.NextDays < 1) ||
            card.Options[1].Effect.Entries.Count(e => ScriptedEffects.IsIncomeShareKey(e.Key)) != 1 ||
            !card.Options[1].Effect.Entries.Any(e => ScriptedEffects.IsIncomeShareKey(e.Key) && e.Value < 0f))
        {
            errors?.Add($"Event '{card.Id}' muster requires worker_share in [0,1), a recorded era_choice, " +
                "three delayed options (leave, hire, guard) and one negative income_share for hire.");
            return false;
        }
        var gate = card.Trigger;
        if (body.TryGetProperty("trigger", out var trigger))
        {
            var issues = new List<string>();
            if (trigger.ValueKind != JsonValueKind.Object) issues.Add($"Event '{card.Id}' muster.trigger must be an object.");
            else gate = ScriptedTrigger.Parse(trigger, $"Event '{card.Id}' muster", issues);
            if (issues.Count > 0) { errors?.AddRange(issues); return false; }
        }
        card.Muster = new(share, gate);
        return true;
    }
}

// Army numbers can be recycled, including by a different country on the same day.
public sealed record SowingRoll(int Owner, int Away = 0);

public sealed partial class Army
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SowingRoll Sowing;
    internal int SowingLeave => Sowing?.Away ?? 0;
    internal float ReplacementRoom => MathF.Min((float)MaxPersonnel - Personnel - MathF.Max(0f, Recovering),
        MaxPersonnel * (1f - M.Clamp01(Strength))) - SowingLeave;
}

public sealed partial class ScenarioState
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int SowingAbsences;
}

public sealed record MusterCase(string Root, int ArmyId, string Unit, int Region, int Province, int War,
    int Men, int Hands, int Choice = -1, int Days = 0, float Paid = 0, int Returned = -1);

/// <summary>One muster, one season. Existing event effects own the treasury and the national
/// consequences. Only the original district and original company carry a temporary commitment.</summary>
internal static class LevyHarvest
{
    private const int Leave = 0, Hire = 1, Guard = 2;

    internal static bool Local(Campaign c, CampaignEventDefinition card) =>
        card.Muster != null && c.IdentityFolder == "1619" && c.ProvinceMap != null;

    private static bool Active(Campaign c) => c.HistoricalEra is { Continuous: true } &&
        c.FeatureEnabled("events") && c.FeatureEnabled("militia") &&
        MechanicFeatures.SystemEnabled(c, nameof(EventSystem)) && MechanicFeatures.SystemEnabled(c, nameof(MilitiaCore));

    internal static bool Eligible(Campaign c, Nation n, CampaignEventDefinition card) =>
        card.Muster is { Share: > 0 } rule && card.Suits(n) &&
        Availability.Verdict(c, n, card.Available, out _) == AvailabilityVerdict.None && rule.Trigger.Matches(c, n);

    // Book the new company on the ordinary event desk. The same day's due pass presents it,
    // or leaves it waiting behind an unrelated question. No re-roll on subsequent days.
    internal static void Consider(Campaign c, Nation n, Army army)
    {
        if (c.IdentityFolder != "1619" || c.ProvinceMap == null || !Active(c) || c.IsRetired(n)) return;
        foreach (var card in EventCatalog.ForEra(c.HistoricalEra.Id))
        {
            if (card.Muster == null || n.EventMemory.ContainsKey(card.Id) || !Eligible(c, n, card)) continue;
            if (c.ScheduledEvents.Exists(s => s.NationId == n.Id && (s.Muster != null || s.EventId == card.Id)) ||
                c.PendingEvents.Exists(p => p.NationId == n.Id && p.Muster != null)) return;
            var state = c.StateByMapIndex(army.StateMapIndex);
            if (state == null || state.SowingAbsences != 0) return;
            int hands = Math.Min((int)(army.Personnel * card.Muster.Share),
                (int)(MarketSystem.WorkersAvailable(state) * 1_000_000f));
            if (hands <= 0 || hands >= army.Personnel) return;
            var war = Warfare.OpenWars(c).FirstOrDefault(w => !w.Ended && w.Involves(n.Id));
            var story = new MusterCase(card.Id, army.Id, army.Name, state.MapIndex, army.ProvinceId,
                war?.Id ?? -1, army.Personnel, hands);
            if (!Held(c, n, story)) return;
            army.Sowing = new(n.Id);
            c.ScheduledEvents.Add(new ScheduledCampaignEvent
                { NationId = n.Id, EventId = card.Id, Day = c.ElapsedDays, Muster = story });
            return;
        }
    }

    private static bool Held(Campaign c, Nation n, MusterCase m) =>
        c.ProvinceMap is { } map && c.ProvinceController is { } control &&
        m.Province > 0 && m.Province <= map.ProvinceCount && m.Province < control.Length &&
        map.ProvinceToState[m.Province] == m.Region && map.ProvinceToNation[m.Province] == n.MapIndex &&
        control[m.Province] == n.MapIndex && c.StateByMapIndex(m.Region)?.NationMapIndex == n.MapIndex;

    private static Army Company(Campaign c, int nation, MusterCase m) =>
        c.Armies.Find(a => a.Id == m.ArmyId && a.NationId == nation && a.Sowing?.Owner == nation);

    private static bool Current(Campaign c, Nation n, MusterCase m, CampaignEventDefinition card)
    {
        if (n == null || c.IsRetired(n) || !Active(c) || card == null || c.HistoricalEra.Id != card.Era ||
            EventCatalog.Find(m.Root) is not { Muster.Share: > 0 } root || !Local(c, root) ||
            root.Era != card.Era || !Held(c, n, m)) return false;
        if (m.Choice >= 0 && ((uint)m.Choice >= (uint)root.Options.Length || root.Options[m.Choice].Next != card.Id))
            return false;
        if (m.Returned >= 0) return true; // An already delivered harvest cannot transfer any more men.
        var a = Company(c, n.Id, m);
        return a is { Personnel: > 0, Strength: > 0, LentById: < 0, ContractUntilDay: < 0 } &&
            m.Hands > 0 && a.MaxPersonnel > m.Hands &&
            (a.TemplateId == MilitiaCore.TemplateId || HistoricalLevy.Is(a.TemplateId)) &&
            a.SowingLeave == (m.Choice == Leave ? m.Hands : 0) &&
            (m.War < 0 || Warfare.WarById(c, m.War) is { Ended: false } war && war.Involves(n.Id)) &&
            (m.Choice >= 0 || card.Id == m.Root && a.Personnel > m.Hands && Eligible(c, n, root));
    }

    private static bool CanMarch(Army a) =>
        a != null && !a.InBattle && !a.CutOff && a.EmbarkedFleetId < 0 && a.SupplyLevel >= .22f;

    private static float Price(Campaign c, Nation n, CampaignEventOption option)
    {
        foreach (var effect in option.Effect.Entries)
            if (ScriptedEffects.IsIncomeShareKey(effect.Key))
                return IncomePenalties.WeeklyBase(c, n) * 52f * -effect.Value;
        return 0f;
    }

    internal static bool Blocked(Campaign c, PendingCampaignEvent p, int index)
    {
        if (p.Muster is not { Choice: < 0 } m) return false;
        if (index == Leave)
        {
            var a = Company(c, p.NationId, m);
            return !CanMarch(a) || a.Strength * a.MaxPersonnel <= m.Hands;
        }
        if (index != Hire) return false;
        var n = c.NationById(p.NationId);
        float bill = Price(c, n, p.Options[index]);
        return !(bill > 0 && bill <= n.Treasury && n.Treasury - bill < n.Treasury);
    }

    internal static void CancelDisabled(Campaign c)
    {
        for (int i = c.ScheduledEvents.Count - 1; i >= 0; i--)
            if (c.ScheduledEvents[i] is { Muster: not null } item)
                Review(c, item, c.NationById(item.NationId), EventCatalog.Find(item.EventId));
        for (int i = c.PendingEvents.Count - 1; i >= 0; i--)
            if (c.PendingEvents[i] is { Muster: not null } pending) CloseIfInvalid(c, pending);
    }

    internal static bool CloseIfInvalid(Campaign c, PendingCampaignEvent p)
    {
        var n = c.NationById(p.NationId);
        if (Current(c, n, p.Muster, EventSystem.PendingEraChoice(n, p))) return false;
        if (p.Muster.Choice < 0) Finish(c, p.NationId, p.Muster, false);
        c.PendingEvents.Remove(p);
        c.DeferredDecisions.CloseReply(c, p, FollowUpState.Changed, "muster.reply_closed");
        c.MarkStrategicChange();
        return true;
    }

    internal static bool Authorize(Campaign c, PendingCampaignEvent p, ref int index, bool expired)
    {
        if (CloseIfInvalid(c, p) || (uint)index >= (uint)p.Options.Length) return false;
        // A queued reply can reach either stage on its deadline, before the daily expiry pass.
        if (!expired && p.ExpiresDay <= c.ElapsedDays) return false;
        var m = p.Muster;
        if (m.Choice >= 0) return true;
        var n = c.NationById(p.NationId);
        if (expired) index = Guard;
        if (Blocked(c, p, index))
        {
            if (n.IsHuman && !c.ObserverMode && !Delegation.Holds(n, Delegation.Cabinet)) return false;
            index = Guard;
        }
        var option = p.Options[index];
        // Never start a physical commitment if a changed mod or an old answer would
        // prevent the scheduler from accepting its one matching receipt.
        if (EventCatalog.Find(option.Next) is not { PortCourt: null, Muster: null } chapter ||
            chapter.Era != c.HistoricalEra.Id || option.NextDays < 1 || n.EventMemory.ContainsKey(chapter.Id) ||
            c.ScheduledEvents.Exists(s => s.NationId == n.Id && s.EventId == chapter.Id))
        {
            Finish(c, p.NationId, m, false);
            c.PendingEvents.Remove(p);
            c.MarkStrategicChange();
            return false;
        }
        var army = Company(c, n.Id, m);
        p.Muster = m with { Choice = index, Days = option.NextDays, Men = army.Personnel,
            Paid = index == Hire ? Price(c, n, option) : 0 };
        if (index == Guard) c.StateByMapIndex(m.Region).SowingAbsences = m.Hands;
        if (index == Leave)
        {
            army.Sowing = new(n.Id, m.Hands);
            army.Personnel -= m.Hands;
            army.Strength = M.Clamp01(army.Strength - m.Hands / (float)army.MaxPersonnel);
        }
        return true;
    }

    // Stop the physical commitment on the due day even when another event owns the desk.
    // The sealed receipt stays in the queue, so loading a busy day cannot pay it twice.
    internal static bool Review(Campaign c, ScheduledCampaignEvent item, Nation n, CampaignEventDefinition card)
    {
        var m = item.Muster;
        if (!Current(c, n, m, card) || n.EventMemory.ContainsKey(item.EventId))
        {
            if (m.Returned < 0) Finish(c, item.NationId, m, false);
            c.ScheduledEvents.Remove(item);
            c.DeferredDecisions.Due(c, item, n, card, null,
                result: m.Returned >= 0 ? "muster.reply_closed" : "muster.closed");
            c.MarkStrategicChange();
            return false;
        }
        if (item.Day > c.ElapsedDays) return false;
        if (m.Choice >= 0 && m.Returned < 0)
        {
            item.Muster = m with { Returned = Finish(c, item.NationId, m, true) };
            c.MarkStrategicChange();
        }
        return true;
    }

    private static int Finish(Campaign c, int nation, MusterCase m, bool harvest)
    {
        if (m.Choice == Guard && c.StateByMapIndex(m.Region) is { } home && home.SowingAbsences == m.Hands)
            home.SowingAbsences = 0;
        var a = c.Armies.Find(a => a.Id == m.ArmyId && a.Sowing?.Owner == nation);
        if (a == null) return 0;
        int away = a.SowingLeave;
        a.Sowing = null;
        if (!harvest || away <= 0 || !CanMarch(a)) return 0;
        int back = Math.Min(away, Math.Max(0, a.MaxPersonnel - a.Personnel - (int)MathF.Ceiling(a.Recovering)));
        a.Personnel += back;
        a.Strength = M.Clamp01(a.Strength + back / (float)a.MaxPersonnel);
        return back;
    }

    internal static string Article(Campaign c, PendingCampaignEvent p)
    {
        var m = p.Muster;
        var district = c.StateByMapIndex(m.Region)?.DisplayName ?? "?";
        var town = CityCatalog.CityIn(c.ProvinceMap, m.Province)?.DisplayName;
        if (!string.IsNullOrEmpty(town) && town != district) district += " · " + town;
        var unit = m.Unit ?? "";
        int serial = unit.IndexOf(". ", StringComparison.Ordinal);
        if (serial > 0 && (unit.EndsWith(" Militia", StringComparison.Ordinal) ||
            unit.EndsWith(" Division", StringComparison.Ordinal)))
            unit = Loc.Format("muster.militia", unit[..serial]);
        var n = c.NationById(p.NationId);
        string country = n?.DisplayName ?? "?";
        if (m.Choice < 0 && n != null && c.FeatureEnabled("rulers"))
            country += " · " + Rulers.HeadOfState(c, n).DisplayName;
        string head = Loc.Format("muster.head", country, district, unit);
        if (m.Choice < 0)
            return head + "\n" + Loc.Format("muster.petition", Company(c, p.NationId, m)?.Personnel ?? 0, m.Hands) +
                "\n" + Loc.Get("muster.terms") + (m.War >= 0 ? " " + Loc.Get("muster.war") : "");
        string receipt = m.Choice switch
        {
            Leave => Loc.Format("muster.back", m.Hands, m.Days, m.Returned),
            Hire => Loc.Format("muster.paid", m.Hands, Fmt.ContractMoney(m.Paid), m.Men),
            _ => Loc.Format("muster.short", m.Men, m.Hands, m.Days, (long)m.Hands * m.Days)
        };
        return head + "\n" + receipt + "\n" + Loc.Get(p.Description);
    }

    internal static string Summary(Campaign c, PendingCampaignEvent p, int index)
    {
        var m = p.Muster;
        var men = Company(c, p.NationId, m)?.Personnel ?? 0;
        int days = p.Options[index].NextDays;
        if (index == Hire)
        {
            var fee = Price(c, c.NationById(p.NationId), p.Options[index]);
            return Loc.Format(Blocked(c, p, index) ? "muster.short_cash" : "muster.hire", m.Hands, Fmt.ContractMoney(fee), days);
        }
        if (index == Leave && Blocked(c, p, index)) return Loc.Get("muster.cut_off");
        return index == Leave ? Loc.Format("muster.leave", m.Hands, men - m.Hands, days) :
            Loc.Format("muster.guard", men, m.Hands, days);
    }
}
