// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.Generic;
using DealOrForce.Simulation;

namespace DealOrForce;

// One pass serves the header, four gauges and all three groups of order
// buttons. A null value means a mixed selection, including mixed HQs.
internal readonly record struct ArmySelectionMetrics(
    long Personnel, int Headquarters, int? Group, ArmyOrder? Order, ArmyStance? Stance,
    ReinforcementPriority? Priority, float Strength, float Organisation, float Supply,
    float Preparation, bool Offensive)
{
    internal static bool Attacking(Army army) => army?.OrderKind is ArmyOrder.AdvanceFront or ArmyOrder.Spearhead;

    internal static ArmySelectionMetrics Read(List<Army> selected, HashSet<int> groups)
    {
        groups.Clear();
        if (selected.Count == 0) return default;
        var lead = selected[0];
        int? group = lead.ArmyGroupId;
        ArmyOrder? order = lead.OrderKind;
        ArmyStance? stance = lead.Stance;
        ReinforcementPriority? priority = lead.ReinforcementPriority;
        long personnel = 0;
        bool offensive = false;
        // Match Average(float) exactly, including mixed offensive and defensive groups.
        double strength = 0, organisation = 0, supply = 0, planning = 0, entrenchment = 0;
        foreach (var unit in selected)
        {
            personnel += unit.Personnel;
            if (unit.ArmyGroupId >= 0) groups.Add(unit.ArmyGroupId);
            if (group != unit.ArmyGroupId) group = null;
            if (order != unit.OrderKind) order = null;
            if (stance != unit.Stance) stance = null;
            if (priority != unit.ReinforcementPriority) priority = null;
            strength += unit.Strength;
            organisation += unit.Organisation;
            supply += unit.SupplyLevel;
            planning += unit.Planning;
            entrenchment += unit.Entrenchment;
            offensive |= Attacking(unit);
        }
        int count = selected.Count;
        return new(personnel, groups.Count, group >= 0 ? group : null, order, stance, priority,
            (float)(strength / count), (float)(organisation / count), (float)(supply / count),
            (float)((offensive ? planning : entrenchment) / count), offensive);
    }
}
