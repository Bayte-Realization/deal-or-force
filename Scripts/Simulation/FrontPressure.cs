// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

/// <summary>Commitment on multiple active land fronts, independent of national or faction identity.</summary>
internal static class FrontPressure
{
    internal const string Id = "multiple_active_fronts";
    private const int MinimumDays = 28;
    private const int RecentDays = 35;

    internal static void Review(Campaign c, List<StrategicWar> wars)
    {
        if (wars.Count < 2 || c.ProvinceController is null || ModifierCatalog.Get(Id) is null) return;
        Dictionary<int, int> firstOpponent = null;
        foreach (var war in wars)
        {
            if (war.Ended || war.AttackerId == war.DefenderId || c.ElapsedDays - war.StartedDay < MinimumDays ||
                !HasRecentFighting(c, war)) continue;
            firstOpponent ??= new Dictionary<int, int>();
            Count(c, war, firstOpponent, war.AttackerId, war.DefenderId);
            Count(c, war, firstOpponent, war.DefenderId, war.AttackerId);
        }
    }

    private static void Count(Campaign c, StrategicWar war, Dictionary<int, int> firstOpponent, int id, int opponent)
    {
        if (id < 0 || opponent < 0 || c.NationById(id) is not { MapIndex: > 0 } leader) return;
        if (firstOpponent.TryGetValue(id, out int seen) && (seen < 0 || opponent == seen)) return;
        foreach (var p in war.FriendlyFrontSet(id))
        {
            if (p <= 0 || p >= c.ProvinceController.Length || c.ProvinceController[p] != leader.MapIndex) continue;
            if (firstOpponent.TryAdd(id, opponent)) return;
            firstOpponent[id] = -1;
            if (!LegacyActive(leader)) ModifierSystem.Grant(c, leader, Id);
            return;
        }
    }

    private static bool HasRecentFighting(Campaign c, StrategicWar war)
    {
        if (war.FieldResults is { Count: > 0 } r && c.ElapsedDays - r[^1].Day is >= 0 and <= RecentDays)
            return true;
        foreach (var battle in c.Battles)
            if (!battle.Ended && battle.WarId == war.Id &&
                battle.AttackerLosses > 0 && battle.DefenderLosses > 0 &&
                battle.AttackerLosses + battle.DefenderLosses >= 100) return true;
        return false;
    }

    // Old packages may still explicitly request either historical spirit. Never double charge them.
    private static bool LegacyActive(Nation leader) =>
        ModifierSystem.Has(leader, "syrian_army_overstretched") || ModifierSystem.Has(leader, "junta_overstretched");

    internal static bool RetiredOpening(Campaign c, Nation n, ActiveModifier m)
    {
        if (m.GrantedDay != 0 || m.ExpiresDay != c.Defines.FactionSeasonedDays ||
            m.Id is not ("syrian_army_overstretched" or "junta_overstretched") ||
            c.ScenarioId != ScenarioHistory.BaseScenarioId || c.OwnWorld) return false;
        // Limit migration to the two legacy assignments in stock 2024 saves. A mod that
        // explicitly restores a parent_modifier keeps control of the grant and its duration.
        if (n.Tag != (m.Id == "syrian_army_overstretched" ? "SYR" : "MMR")) return false;
        foreach (var faction in Factions.All)
            if (string.Equals(faction.Parent, n.Tag, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(faction.ParentModifier, m.Id, StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }
}
