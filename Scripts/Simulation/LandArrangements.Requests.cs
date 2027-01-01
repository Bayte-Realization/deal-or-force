// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

public static partial class LandArrangementSystem
{
    internal const int EntryReplyDays = 7;
    internal const int EntryRetryDays = 90;
    internal const string EntryDelayPrefix = "presence_request/";

    // A government with a credible defence, including allies, can resist. A stable government
    // concedes only under much heavier pressure and with both trust and a local connection.
    private static bool WouldPermitEntry(Campaign c, Nation holder, Nation owner, ScenarioState region)
    {
        float pressure = AiStatecraft.StrengthOf(c, holder) * c.Defines.AiPresenceDeterrence;
        float defence = OwnerSide(c, owner, holder);
        if (defence >= pressure) return false;
        if (owner.Stability < c.Defines.PresenceCollapseStability) return true;
        if (defence * 2f >= pressure) return false;
        if (!TrustedForEntry(c, owner, holder)) return false;
        return ActiveLease(c, holder, region) || ProtectedShare(region, holder, owner) >= c.Defines.AiPresenceKinMajority;
    }

    private static bool TrustedForEntry(Campaign c, Nation owner, Nation holder) =>
        CampaignDiplomacy.Peek(c, owner.Id, holder.Id) is { Stance: not DiplomaticStance.Rival } tie &&
        tie.Opinion >= c.Defines.LeaseOpinionNeeded;

    private readonly record struct EntryTarget(int Owner, int Region)
    {
        private string GovernmentKey => EntryDelayPrefix + "owner/" + Owner;
        private string RegionKey => EntryDelayPrefix + "region/" + Region;

        private bool Overlaps(LeaseOffer paper, int holder) =>
            paper.Region == Region || (paper.FromId == holder && paper.ToId == Owner);

        public string Wait(Campaign c, Nation holder)
        {
            foreach (var paper in c.LeaseOffers)
            {
                if (!AwaitingEntry(paper, c.ElapsedDays)) continue;
                if (Overlaps(paper, holder.Id)) return Loc.Get("presence.request.pending");
            }
            int remaining = CooldownUntil(holder) - c.ElapsedDays;
            return remaining > 0 ? Loc.Format("presence.request.cooldown", remaining) : "";
        }

        private int CooldownUntil(Nation holder) =>
            Math.Max(holder.DecisionAvailableDay.GetValueOrDefault(GovernmentKey),
                holder.DecisionAvailableDay.GetValueOrDefault(RegionKey));

        public void Delay(Campaign c, Nation holder, int days)
        {
            holder.DecisionAvailableDay[GovernmentKey] = c.ElapsedDays + days;
            holder.DecisionAvailableDay[RegionKey] = c.ElapsedDays + days;
            c.MarkStrategicChange();
        }
    }

    private static bool AwaitingEntry(LeaseOffer paper, int day) =>
        paper is { EntryClaim: not null, State: "pending" } && paper.ExpiresDay > day;

    private static string RequestEntry(Campaign c, Nation holder, Nation owner, ScenarioState region)
    {
        c.LeaseOffers.Add(new LeaseOffer
        {
            Id = c.NextLeaseOfferId++, FromId = holder.Id, ToId = owner.Id,
            Region = region.MapIndex, EntryRegionId = region.Id, EntryClaim = PresenceClaim(c, holder, region),
            ArrangementId = Covering(c, region.MapIndex, holder.Id)?.Id ?? -1,
            CreatedDay = c.ElapsedDays, ExpiresDay = c.ElapsedDays + EntryReplyDays
        });
        // The deadline applies even if the player issues another command before the daily sweep.
        new EntryTarget(owner.Id, region.MapIndex).Delay(c, holder, EntryReplyDays + EntryRetryDays);
        c.DealInboxRevision++;
        return Loc.Format("presence.request.sent", owner.DisplayName, region.DisplayName, EntryReplyDays);
    }

    private static void ClosePaper(Campaign c, LeaseOffer paper, string state)
    {
        paper.State = state;
        c.DealInboxRevision++;
        c.MarkStrategicChange();
    }

    // Invalidate before any map index can be reused, including a return to the same owner.
    internal static void CancelEntry(Campaign c, int region)
    {
        foreach (var paper in c.LeaseOffers)
            if (paper is { EntryClaim: not null, State: "pending" } && paper.Region == region)
                ClosePaper(c, paper, "expired");
    }

    private static void ExpireEntryRequests(Campaign c)
    {
        // Old lease papers follow their annual cleanup. A closed entry need not keep
        // a defunct party alive once the deadline passes, even with leases switched off.
        for (int i = c.LeaseOffers.Count - 1; i >= 0; i--)
        {
            var paper = c.LeaseOffers[i];
            if (paper.EntryClaim is null) continue;
            if (paper.State == "pending" && EntryEnvelope(c, paper) is null) ClosePaper(c, paper, "expired");
            if (paper.ExpiresDay < c.ElapsedDays) c.LeaseOffers.RemoveAt(i);
        }
    }

    /// <summary>A pending request addressed to this government. No campaign writes on inspection.</summary>
    public static LeaseOffer EntryRequest(Campaign c, int ownerId, int offerId)
    {
        var paper = c?.LeaseOffers.Find(o => o.Id == offerId && o.ToId == ownerId);
        return EntryEnvelope(c, paper).HasValue ? paper : null;
    }

    internal static PlayerLetter? EntryEnvelope(Campaign c, LeaseOffer paper)
    {
        if (paper is not { EntryClaim.Length: > 0, State: "pending", Renewal: false }) return null;
        if (paper.CreatedDay > c.ElapsedDays || paper.ExpiresDay <= c.ElapsedDays) return null;
        if (!c.FeatureEnabled("land_arrangements") || !EntryParties(c, paper)) return null;
        if (!SameGround(c, paper)) return null;
        return new(LetterKind.TroopEntry, paper.Id, paper.FromId, paper.CreatedDay, paper.ExpiresDay, paper.Region);
    }

    private static bool EntryParties(Campaign c, LeaseOffer paper)
    {
        var owner = c.NationById(paper.ToId);
        var holder = c.NationById(paper.FromId);
        if (owner is not { Population: > 0 } || !c.IsHumanControlled(owner)) return false;
        if (holder is not { Population: > 0 } || holder == owner) return false;
        return c.StatesOf(holder).Length > 0 && !AtWar(c, holder.Id, owner.Id);
    }

    private static bool SameGround(Campaign c, LeaseOffer paper)
    {
        var region = c.StateByMapIndex(paper.Region);
        if (region is null || region.Id != paper.EntryRegionId) return false;
        if (region.NationMapIndex != c.NationById(paper.ToId).MapIndex) return false;
        var lease = Covering(c, paper.Region);
        if (lease is null) return paper.ArrangementId < 0;
        return (lease.Kind, lease.Id, lease.OwnerId, lease.HolderId) ==
            (Lease, paper.ArrangementId, paper.ToId, paper.FromId);
    }

    private static LeaseOffer MatchingEntry(Campaign c, Nation owner, LandArrangementCommand reply)
    {
        if (reply.EntryLetter is not { } letter) return null;
        var paper = c.LeaseOffers.Find(o => o.Id == letter.Id && o.ToId == owner.Id);
        return EntryEnvelope(c, paper) == letter ? paper : null;
    }

    internal static bool ReplyToEntry(Campaign c, Nation owner, LandArrangementCommand reply, out string result)
    {
        result = Loc.Get("presence.request.changed");
        var paper = MatchingEntry(c, owner, reply);
        if (paper is null) return false;
        bool allow = reply.Action == "permit_entry";
        var holder = c.NationById(paper.FromId);
        var region = c.StateByMapIndex(paper.Region);
        if (allow && !StillEligible(c, holder, region, paper))
        {
            ClosePaper(c, paper, "expired");
            return false;
        }
        if (allow)
        {
            ClosePaper(c, paper, "accepted");
            EnterRegion(c, holder, owner, region);
            result = Loc.Format("presence.request.allowed", holder.DisplayName, region.DisplayName);
        }
        else
        {
            ClosePaper(c, paper, "refused");
            new EntryTarget(owner.Id, region.MapIndex).Delay(c, holder, EntryRetryDays);
            result = Loc.Format("presence.request.refused", holder.DisplayName, region.DisplayName);
        }
        return true;
    }

    private static bool StillEligible(Campaign c, Nation holder, ScenarioState region, LeaseOffer paper) =>
        EntryRefusal(c, holder, region, replying: true).Length == 0 &&
        PresenceClaim(c, holder, region) == paper.EntryClaim;
}
