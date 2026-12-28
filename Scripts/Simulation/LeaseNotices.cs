// SPDX-License-Identifier: GPL-3.0-only
namespace DealOrForce.Simulation;

/// <summary>The countdown lives on the lease. A reload, a change of seat and
/// a remote reply all see the same terms without saving another timer.</summary>
internal static class LeaseNotices
{
    internal static PlayerLetter? For(Campaign c, int seat, LandArrangement lease)
    {
        if (lease.HolderId != seat || lease.LeavingOnDay <= c.ElapsedDays) return null;
        if (lease.Kind != LandArrangementSystem.Lease || lease.Regions.Count == 0) return null;
        if (!c.FeatureEnabled("land_arrangements") || LandArrangementSystem.AtWar(c, seat, lease.OwnerId)) return null;
        var owner = c.NationById(lease.OwnerId);
        if (owner is null) return null;
        foreach (var region in lease.Regions)
            if (c.StateByMapIndex(region)?.NationMapIndex != owner.MapIndex) return null;
        // A live lease can lose regions but cannot add any. A smaller scope
        // changes the letter so that an earlier confirmation no longer applies.
        return new(LetterKind.LeaseNotice, lease.Id, lease.OwnerId, lease.StartDay,
            lease.LeavingOnDay, lease.Regions.Count);
    }

    internal static LandArrangement Find(Campaign c, int seat, PlayerLetter notice)
    {
        foreach (var lease in c.LandArrangements)
            if (lease.Id == notice.Id && For(c, seat, lease) == notice) return lease;
        return null;
    }

    internal static LandArrangementCommand Reply(Campaign c, int seat, PlayerLetter notice, bool leave)
    {
        var lease = Find(c, seat, notice);
        if (lease is null) return null;
        return new LandArrangementCommand { IssuerId = seat, ArrangementId = lease.Id,
            RegionMapIndex = lease.Regions[0], ReviewedRegions = notice.Detail, Action = leave ? "withdraw" : "stay" };
    }
}
