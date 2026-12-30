// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

/// <summary>Show the owner's standing arrangements. No troop positions, estimates
/// of the other side's intentions or new deadlines for the player.</summary>
internal static class PresenceAlerts
{
    internal static void Append(Campaign c, Nation owner, List<SituationItem> items)
    {
        if (c.LandArrangements.Count == 0 || !c.FeatureEnabled("land_arrangements")) return;
        if (owner != c.Player || !c.IsHumanControlled(owner)) return;
        foreach (var pact in c.LandArrangements)
        {
            if (ActiveHolder(c, owner, pact) is { } holder)
                AddRegions(c, holder, pact, items);
        }
    }

    private static Nation ActiveHolder(Campaign c, Nation owner, LandArrangement pact)
    {
        if (pact.Kind != LandArrangementSystem.Presence || pact.OwnerId != owner.Id) return null;
        if (pact.StartDay > c.ElapsedDays || pact.HolderId == owner.Id) return null;
        var holder = c.NationById(pact.HolderId);
        return holder is null || LandArrangementSystem.AtWar(c, owner.Id, holder.Id) ? null : holder;
    }

    private static void AddRegions(Campaign c, Nation holder, LandArrangement pact, List<SituationItem> items)
    {
        var owner = c.Player;
        // The entire package is voted on together. Including the capital blocks it for every member.
        var capital = pact.Regions.Contains(owner.CapitalStateMapIndex);
        long left = (long)pact.StartDay + c.Defines.PresenceReferendumDays - c.ElapsedDays;
        var summary = Summary(capital, left, holder.DisplayName);
        var effect = Loc.Get(capital ? "presence.alert_capital_rule" : "presence.alert_conditions");
        foreach (var index in pact.Regions.Distinct())
        {
            var state = c.StateByMapIndex(index);
            if (state?.NationMapIndex != owner.MapIndex) continue;
            var region = RegionNames.DisplayName(c, state);
            var id = FormattableString.Invariant($"presence:{owner.Id}:{holder.Id}:{pact.Id}:{index}");
            items.Add(new(id, SituationPriority.Warning, SituationArea.Foreign,
                Loc.Format("presence.alert_title", region), summary,
                new[] { Loc.Get("presence.alert_owner") }, new[] { effect },
                Facts(c, region, holder.DisplayName, capital ? 0 : left),
                SituationRoute.Presence, Loc.Get("Open diplomacy"), holder.Id));
        }
    }

    private static string Summary(bool capital, long left, string holder)
    {
        if (capital) return Loc.Format("presence.alert_capital", holder);
        return left > 0 ? Loc.Format("presence.alert_wait", left, holder) : Loc.Format("presence.alert_elapsed", holder);
    }

    private static SituationFact[] Facts(Campaign c, string region, string holder, long left)
    {
        var where = new SituationFact(Loc.Get("Region"), region);
        var who = new SituationFact(Loc.Get("presence.alert_holder"), holder);
        // Keep the remaining days even for modded periods outside the calendar's display range.
        if (left is <= 0 or > 3650000) return new[] { where, who };
        var date = new HistoricalDate(c.Date.Year, c.Date.Month, c.Date.Day).AddDays((int)left);
        var when = new GameDate(date.Year, date.Month, date.Day).Display(c.Calendar);
        return new[] { where, who, new SituationFact(Loc.Get("presence.alert_earliest"), when) };
    }
}
