using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation.Controls;

// Ordered from lowest to highest priority. Embarkation takes precedence
// even when another division in the same headquarters is fighting.
internal enum ArmyBarStatus { Idle, Moving, Holding, Attacking, Battle, Sea }

internal readonly record struct ArmyBarCard(
    int Id, string Title, string Commander, string Badge, int Count, int Selected,
    long Personnel, ArmyBarStatus Status, float Organisation, float Strength)
{
    internal const int Reserve = -1;
}

/// <summary>Short-lived numbers for the army strip. No campaign or army
/// references survive a refresh, including a change of save or player.</summary>
internal sealed class ArmyBarRoster
{
    private struct Totals
    {
        public int Count, Selected;
        public long Personnel;
        public double Organisation, Strength;
        public ArmyBarStatus Status;
        public string Badge;
        public string Title, Commander;

        public void Add(Army unit, bool selected, ControlGroupTracker groups, bool atSea)
        {
            Count++;
            if (selected) Selected++;
            Organisation += unit.Organisation;
            Strength += unit.Strength;
            Personnel += (long)(unit.Personnel * unit.Strength);
            if (string.IsNullOrEmpty(Badge)) Badge = groups.BadgeForArmy(unit.Id);
            var status = Activity(unit, atSea);
            if (status > Status) Status = status;
        }

        public readonly ArmyBarCard Finish(int id) => new(id, Title, Commander, Badge, Count, Selected, Personnel,
            Status, (float)(Organisation / Count), (float)(Strength / Count));
    }

    private readonly Dictionary<int, Totals> _groups = new();
    private readonly HashSet<int> _sailing = new();
    private readonly HashSet<Army> _selected = new();
    private readonly List<int> _active = new();

    internal int Count => _active.Count;
    internal ArmyBarCard this[int index]
    {
        get
        {
            var id = _active[index];
            return _groups[id].Finish(id);
        }
    }

    internal void Update(Campaign world, int player, List<Army> selection, ControlGroupTracker groups)
    {
        _active.Clear();
        _groups.Clear();
        _sailing.Clear();
        foreach (var group in world.ArmyGroups)
            if (group.NationId == player)
                _groups.TryAdd(group.Id, new Totals { Title = group.Name, Commander = group.Commander });
        _groups[ArmyBarCard.Reserve] = default;
        foreach (var order in world.SeaLifts)
            foreach (var id in order.ArmyIds) _sailing.Add(id);
        foreach (var selected in selection) _selected.Add(selected);
        foreach (var unit in world.Armies)
        {
            if (unit.NationId != player) continue;
            var id = _groups.ContainsKey(unit.ArmyGroupId) ? unit.ArmyGroupId : ArmyBarCard.Reserve;
            var row = _groups[id];
            if (row.Count == 0 && id != ArmyBarCard.Reserve) _active.Add(id);
            row.Add(unit, _selected.Contains(unit), groups, unit.EmbarkedFleetId >= 0 || _sailing.Contains(unit.Id));
            _groups[id] = row;
        }
        _selected.Clear();
        _active.Sort();
        if (_groups[ArmyBarCard.Reserve].Count > 0) _active.Add(ArmyBarCard.Reserve);
    }

    private static ArmyBarStatus Activity(Army unit, bool atSea)
    {
        if (atSea) return ArmyBarStatus.Sea;
        if (unit.InBattle) return ArmyBarStatus.Battle;
        if (unit.PlanActive && unit.OrderKind is ArmyOrder.AdvanceFront or ArmyOrder.Spearhead)
            return ArmyBarStatus.Attacking;
        if (unit.FrontLineId >= 0 || unit.OrderKind == ArmyOrder.DefendFront) return ArmyBarStatus.Holding;
        return unit.IsMoving ? ArmyBarStatus.Moving : ArmyBarStatus.Idle;
    }

    // A previous card can still receive input during a roster change. Resolve
    // the group against the live player, retaining no division list in the UI.
    internal static List<Army> Resolve(Campaign world, int player, int id)
    {
        var result = new List<Army>();
        var owners = new HashSet<int>();
        foreach (var group in world.ArmyGroups)
            if (group.NationId == player && group.Id != ArmyBarCard.Reserve) owners.Add(group.Id);
        if (id != ArmyBarCard.Reserve && !owners.Contains(id)) return result;
        foreach (var army in world.Armies)
        {
            if (army.NationId != player) continue;
            var current = owners.Contains(army.ArmyGroupId) ? army.ArmyGroupId : ArmyBarCard.Reserve;
            if (current == id) result.Add(army);
        }
        return result;
    }
}
