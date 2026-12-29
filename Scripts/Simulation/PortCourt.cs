// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

/// <summary>A captain held in a leased port. The owner refers a case, then the holder
/// replies on a different day. No court action can grant land, renew a lease or collect rent.</summary>
internal static class PortCourt
{
    private const string Changed = "port_court.closed";
    private const string Local = "port_court.local";
    private const string NoFunds = "port_court.unfunded";
    private const string NoReply = "port_court.timeout";

    // Called after this week's ordinary settlement and term review. In particular,
    // a final missed payment has already started notice and cannot open a hearing.
    internal static void Consider(Campaign c, LandArrangement lease, Nation owner, Nation holder)
    {
        if (lease.Kind != LandArrangementSystem.Lease || !InTerm(c, lease) || !c.FeatureEnabled("events") ||
            !MechanicFeatures.SystemEnabled(c, nameof(EventSystem)) || c.HistoricalEra is not { } era) return;
        foreach (var card in EventCatalog.ForEra(era.Id))
        {
            if (card.PortCourt is not { Hearing: false } rule || owner.EventMemory.ContainsKey(card.Id) ||
                !card.Eligible(c, owner)) continue;
            if (c.ScheduledEvents.Exists(e => e.Court?.LeaseId == lease.Id) ||
                c.PendingEvents.Exists(e => e.Court?.LeaseId == lease.Id)) return;
            if (card.Chance < 1f && HistoricalTimeline.StableRoll(card.Id, owner.Id,
                unchecked(c.ElapsedDays + 31 * c.Seed)) >= card.Chance) continue;
            foreach (var index in lease.Regions)
            {
                var state = c.StateByMapIndex(index);
                bool arrears = lease.UnpaidWeeks > 0;
                if (!ControlledPort(c, state, owner, holder) ||
                    !arrears && TerritorialClaims.TitleOf(c, holder, state) == TerritorialTitle.None) continue;

                // A rent-free concession uses the existing fair rent of the port, never a fictitious debt.
                float annual = lease.RentPerYear > 0 ? lease.RentPerYear : LandArrangementSystem.FairRent(c, new[] { state });
                float fee = annual / 52f * rule.Weeks;
                if (!float.IsFinite(fee) || rule.PaidOption >= 0 && fee <= 0) continue;
                var court = new PortCourtCase(lease.Id, index, owner.Id, holder.Id, lease.StartDay, lease.EndDay,
                    era.Id, arrears, false, rule.PaidOption, fee, rule.Weeks);
                EventSystem.RaiseEraChoice(c, owner, card, court: court);
                return;
            }
        }
    }

    private static bool InTerm(Campaign c, LandArrangement lease) =>
        lease.LeavingOnDay < 0 && lease.StartDay <= c.ElapsedDays &&
        (lease.EndDay < 0 || c.ElapsedDays < lease.EndDay);

    private static bool ControlledPort(Campaign c, ScenarioState port, Nation owner, Nation holder)
    {
        if (port is null || port.Unclaimed || port.NationMapIndex != owner.MapIndex ||
            port.Buildings.GetValueOrDefault(BuildingKind.Port) <= 0 ||
            c.ProvinceMap is not { } map || c.ProvinceController is null) return false;
        bool land = false;
        foreach (int p in map.ProvincesOfState(port.MapIndex))
        {
            if (map.IsWater(p)) continue;
            // Do not treat the whole harbour as held by the tenant when a third army is present.
            if (map.ProvinceToNation[p] != owner.MapIndex || c.ProvinceController[p] != holder.MapIndex) return false;
            land = true;
        }
        return land;
    }

    internal static string Closure(Campaign c, PortCourtCase court, int recipient, CampaignEventDefinition card)
    {
        if (!c.FeatureEnabled("land_arrangements") || !c.FeatureEnabled("events") ||
            !string.Equals(c.HistoricalEra?.Id, court.Era, StringComparison.OrdinalIgnoreCase) ||
            card?.PortCourt is not { } rule || card.Era != court.Era || rule.Hearing != court.Hearing ||
            rule.PaidOption != court.PaidOption || rule.Weeks != court.Weeks ||
            recipient != (court.Hearing ? court.HolderId : court.OwnerId)) return Changed;
        var owner = c.NationById(court.OwnerId);
        var holder = c.NationById(court.HolderId);
        var port = c.StateByMapIndex(court.Region);
        if (owner is null || holder is null || owner == holder || c.IsRetired(owner) || c.IsRetired(holder) ||
            port is null || port.NationMapIndex != owner.MapIndex ||
            LandArrangementSystem.AtWar(c, owner.Id, holder.Id)) return Changed;
        var lease = LandArrangementSystem.Covering(c, court.Region);
        if (lease is null) return ControlledPort(c, port, owner, owner) ? Local : Changed;
        if (lease.Id != court.LeaseId || lease.Kind != LandArrangementSystem.Lease ||
            lease.StartDay != court.StartDay || lease.OwnerId != owner.Id || lease.HolderId != holder.Id) return Changed;
        if (!ControlledPort(c, port, owner, holder)) return Changed;
        return lease.EndDay != court.EndDay || !InTerm(c, lease) ? Local : null;
    }

    // Recheck even when another event blocks delivery. It is not a waiting room
    // in which an expired lease can acquire a new term.
    internal static bool CloseIfInvalid(Campaign c, ScheduledCampaignEvent booking, CampaignEventDefinition card)
    {
        var court = booking.Court;
        string why = Closure(c, court, booking.NationId, card);
        if (why is null && card.Eligible(c, c.NationById(booking.NationId))) return false;
        if (!c.ScheduledEvents.Remove(booking)) return true;
        c.DeferredDecisions.Due(c, booking, c.NationById(court.OwnerId), card, null, result: why ?? Changed);
        Record(c, court, why ?? Changed);
        c.MarkStrategicChange();
        return true;
    }

    internal static bool CloseIfInvalid(Campaign c, PendingCampaignEvent item)
    {
        var card = EventSystem.PendingEraChoice(c.NationById(item.NationId), item);
        var why = Closure(c, item.Court, item.NationId, card);
        if (why is not null) return Close(c, item, why);
        return c.ElapsedDays >= item.ExpiresDay && Close(c, item, NoReply);
    }

    private static bool Close(Campaign c, PendingCampaignEvent item, string reason)
    {
        if (!c.PendingEvents.Remove(item)) return true;
        var state = reason == NoReply ? FollowUpState.Expired :
            c.HistoricalEra?.Id != item.Court.Era ? FollowUpState.EraChanged : FollowUpState.Changed;
        c.DeferredDecisions.CloseReply(c, item, state, reason);
        Record(c, item.Court, reason);
        c.MarkStrategicChange();
        return true;
    }

    // The existing command supplies one index, never a recipient, amount or lease id.
    // Validate before ScriptedEffects: an invalid answer cannot apply even the side effects.
    internal static bool Authorize(Campaign c, PendingCampaignEvent item, int index)
    {
        if ((uint)index >= (uint)item.Options.Length || CloseIfInvalid(c, item)) return false;
        var court = item.Court;
        bool charge = index == court.PaidOption;
        if (!court.Hearing)
        {
            var option = item.Options[index];
            var next = EventCatalog.Find(option.Next);
            if (option.NextDays <= 0 || next?.PortCourt is not { Hearing: true } rule ||
                next.Era != court.Era || rule.Weeks != (charge ? court.Weeks : 0f))
            {
                Close(c, item, Changed);
                return false;
            }
            return true;
        }
        if (!charge) return true;
        var owner = c.NationById(court.OwnerId);
        var holder = c.NationById(court.HolderId);
        if (!CanPay(owner, court.Fee) || !CanPay(holder, court.Fee))
        {
            Close(c, item, NoFunds);
            return false;
        }
        Pay(owner, court.Fee);
        Pay(holder, court.Fee);
        OpinionSystem.Remember(c, CampaignDiplomacy.Get(c, owner.Id, holder.Id), "joint_port_court");
        return true;
    }

    private static bool CanPay(Nation n, float fee) => fee > 0 && float.IsFinite(fee) &&
        float.IsFinite(n.Treasury) && n.Treasury >= fee && n.Treasury - fee < n.Treasury;

    private static void Pay(Nation n, float fee)
    {
        float before = n.Treasury;
        n.Treasury -= fee;
        MoneyLedger.Book(n, MoneyFlow.EventsAndDecisions, n.Treasury - before);
    }

    internal static void Record(Campaign c, PortCourtCase court, string result)
    {
        string port = c.StateByMapIndex(court.Region)?.Name ?? "";
        c.Chronicle.Record(c, "port_court", court.OwnerId, court.HolderId, result, port, isPublic: false);
        if (court.Hearing)
            c.Chronicle.Record(c, "port_court", court.HolderId, court.OwnerId, result, port, isPublic: false);
    }

    // The owner knows it has made a referral. A tenant sees no hint of a case
    // still waiting behind another question on the tenant's desk.
    internal static bool AffectedByExit(Campaign c, LandArrangement lease, string action)
    {
        if (lease.LeavingOnDay >= 0) return false;
        if (action == "end_lease" && c.Player?.Id == lease.OwnerId)
            return c.ScheduledEvents.Exists(e => e.Court?.LeaseId == lease.Id) ||
                c.PendingEvents.Exists(e => e.Court?.LeaseId == lease.Id);
        return action == "withdraw" && c.Player?.Id == lease.HolderId &&
            c.PendingEvents.Exists(e => e.NationId == lease.HolderId && e.Court?.LeaseId == lease.Id);
    }

    internal static string Article(Campaign world, PendingCampaignEvent item)
    {
        var text = Loc.Get(item.Description);
        if (item.Court is not { } court) return text;
        var region = world.StateByMapIndex(court.Region)?.DisplayName ?? "?";
        var parties = Loc.Format("port_court.parties", region,
            world.NationById(court.OwnerId)?.DisplayName ?? "?", world.NationById(court.HolderId)?.DisplayName ?? "?");
        string reason = Loc.Get(court.Arrears ? "port_court.arrears" : "port_court.claim");
        string terms = Loc.Get("port_court.notice");
        if (court.PaidOption >= 0 && OpinionCatalog.Find("joint_port_court") is { Opinion: not 0 } opinion)
            terms += " " + Loc.Format(opinion.Decays ? "port_court.fading" : "port_court.relations",
                opinion.Opinion.ToString("+0.##;-0.##;0"), opinion.Days);
        return parties + "\n" + reason + "\n\n" + text + "\n\n" + terms;
    }
}
