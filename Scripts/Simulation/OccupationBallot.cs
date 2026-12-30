// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.Generic;

namespace DealOrForce.Simulation;

/// <summary>A result announced by the occupying force. It is not a measure of rule acceptance.</summary>
internal readonly record struct OccupationBallot(Nation Holder, Nation Owner, float Support)
{
    internal static bool Assembly(int year) => year is > 0 and < 1800;

    internal static string Label(Campaign c) =>
        Assembly(SituationEra.Year(c)) ? "presence.assembly" : "Hold a referendum";

    internal static string Explain(Campaign c, string fallback) =>
        Loc.Get(Assembly(SituationEra.Year(c)) ? "presence.assembly_info" : fallback);

    // One annexation covers the whole agreement. Weight local ties by people, not borders.
    internal static OccupationBallot For(Campaign c, LandArrangement presence)
    {
        var owner = c.NationById(presence.OwnerId);
        var holder = c.NationById(presence.HolderId);
        double total = 0, represented = 0;
        foreach (var id in presence.Regions)
        {
            if (c.StateByMapIndex(id) is not { Population: > 0 } region) continue;
            total += region.Population;
            represented += (double)region.Population * LandArrangementSystem.ProtectedShare(region, holder, owner);
        }
        return new(holder, owner, total > 0 ? (float)(represented / total) : 0f);
    }

    // The occupier declares a majority. Strong local ties raise the reported share
    // without forcing every predominantly allied district to the same maximum.
    internal string Annex(Campaign c, IEnumerable<int> provinces, string place)
    {
        var declared = .55f + .34f * M.Clamp01(Support) + .08f * c.Random.NextFloat();
        var share = $"{declared * 100f:0.0} %";
        StatePartition.Annex(c, provinces, Holder, asConquest: true);
        var relation = CampaignDiplomacy.Get(c, Holder.Id, Owner.Id);
        OpinionSystem.Remember(c, relation, "annexed_by_referendum");
        c.Chronicle.Record(c, "annexed_by_referendum", Holder.Id, Owner.Id,
            subject: share, place: place);
        c.MarkMapChanged();
        var message = Assembly(SituationEra.Year(c)) ? "presence.assembly_result" :
            "{0} votes to join us: {1} in favour, by our count.";
        return Loc.Format(message, place, share);
    }
}
