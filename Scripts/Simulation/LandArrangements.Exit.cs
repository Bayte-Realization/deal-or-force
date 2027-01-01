// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.Generic;

namespace DealOrForce.Simulation;

public static partial class LandArrangementSystem
{
    /// <summary>The absolute departure day, or -1 before notice or after the contract ended.</summary>
    public static int PlannedDeparture(Campaign c, LandArrangement lease) =>
        c is not null && lease is { Kind: Lease, LeavingOnDay: >= 0 } && c.LandArrangements.Contains(lease)
            ? lease.LeavingOnDay : -1;

    // Owner and tenant can only act on the record they saw. A military presence
    // created from a lease is a new record, even on exactly the same ground.
    internal static bool MatchesOrder(Campaign c, LandArrangement record, ScenarioState region, LandArrangementCommand cmd)
    {
        if (cmd.Action == "send_troops" && record is null) return cmd.ArrangementId < 0;
        if (cmd.Action is not ("end_lease" or "stay" or "withdraw" or "referendum" or "republic" or "send_troops"))
            return true;
        return record is not null && region is not null && cmd.ArrangementId >= 0 &&
            record.Id == cmd.ArrangementId && c.NationById(record.OwnerId)?.MapIndex == region.NationMapIndex &&
            c.NationById(record.HolderId) is not null && !AtWar(c, record.OwnerId, record.HolderId);
    }

    private static void CloseRenewals(Campaign c, int id)
    {
        foreach (var offer in c.LeaseOffers)
            if (offer.ArrangementId == id && ConcernsContract(offer)) ClosePaper(c, offer, "expired");
    }

    private static bool ConcernsContract(LeaseOffer offer) =>
        offer.State == "pending" && (offer.Renewal || offer.EntryClaim is not null);

    private static LandArrangement Renewable(Campaign c, LeaseOffer offer)
    {
        var lease = c.LandArrangements.Find(a => a.Id == offer.ArrangementId);
        if (lease is not { Kind: Lease, LeavingOnDay: < 0, EndDay: >= 0 } ||
            lease.OwnerId != offer.ToId || lease.HolderId != offer.FromId ||
            lease.EndDay > c.ElapsedDays || !lease.Regions.Contains(offer.Region) ||
            AtWar(c, lease.OwnerId, lease.HolderId)) return null;
        return c.StateByMapIndex(offer.Region) is { } region &&
            region.NationMapIndex == c.NationById(lease.OwnerId)?.MapIndex && c.NationById(lease.HolderId) is not null
            ? lease : null;
    }

    // Rents remain weekly. Resolve the notice in the existing daily control pass.
    private static void ResolveDeparture(Campaign c, LandArrangement lease, Nation owner, Nation holder)
    {
        if (!c.IsHumanControlled(holder) && WouldStay(c, holder, owner, lease)) Stay(c, lease, out _);
        else Withdraw(c, lease, "lease_ended_withdrew");
    }

    private static void ReleaseGround(Campaign c, LandArrangement arrangement, Nation owner, Nation holder)
    {
        var map = c.ProvinceMap;
        var controllers = c.ProvinceController;
        if (map is null || controllers is null || owner is null || holder is null) return;
        var released = new HashSet<int>();
        foreach (var province in Provinces(c, arrangement))
            if (map.ProvinceToNation[province] == owner.MapIndex &&
                controllers[province] == holder.MapIndex &&
                c.SetProvinceController(province, (ushort)owner.MapIndex))
                released.Add(province);
        if (released.Count == 0) return;

        // Re-use the regular rights and safe-home checks, confined to this return.
        // Leave every other march, lift and fleet mission to its normal pass.
        MilitaryAccess.RepatriateNow(c, new HashSet<int> { holder.Id }, released);
        foreach (var fleet in c.Fleets)
            if (fleet.NationId == holder.Id && fleet.InPort && released.Contains(fleet.BerthProvinceId) &&
                !NavalOperations.FriendlyPort(c, holder.Id, fleet.BerthProvinceId))
                NavalOperations.KeepPort(c, fleet, holder);
    }
}
