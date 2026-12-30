// SPDX-License-Identifier: GPL-3.0-only
using System;

namespace DealOrForce.Simulation;

/// <summary>One live war, from the reader's side. Positive points belong to the leading side.</summary>
internal readonly record struct WarScoreBadge(string Text, int Advantage)
{
    internal static WarScoreBadge Read(Campaign c, StrategicWar war, Nation viewer = null)
    {
        if (war is not { Ended: false }) return default;
        var points = Points(war);
        if (points == 0) return new(Loc.Get("war.badge.even"), 0);
        var amount = Fmt.Pc($"+{Math.Abs(points)}%");
        if (viewer == null || !war.Involves(viewer.Id))
        {
            var leader = c.NationById(points > 0 ? war.AttackerId : war.DefenderId);
            return new($"{leader?.Tag ?? "?"} {amount}", 0);
        }
        var relative = war.IsAttacking(viewer.Id) ? points : -points;
        return new(Loc.Format(relative > 0 ? "war.badge.ours" : "war.badge.theirs", amount), relative);
    }

    private static int Points(StrategicWar war) => (int)MathF.Round(war.WarScore, MidpointRounding.AwayFromZero);

    // Score can move without a new war, changed borders or a new day.
    // Hash only the numbers shown so a fractional tick does not rebuild the column.
    internal static int Revision(Campaign world, Nation viewer)
    {
        var hash = new HashCode();
        foreach (var war in Warfare.OpenWars(world))
        {
            if (war.Ended) continue;
            if (viewer != null && !war.Involves(viewer.Id)) continue;
            hash.Add(war.Id);
            hash.Add(Points(war));
        }
        return hash.ToHashCode();
    }
}
