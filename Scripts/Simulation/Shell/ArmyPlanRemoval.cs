// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation.Shell;

/// <summary>A preview of the player's plans, independent of the historical membership lists
/// cached on each line. A division's current order is authoritative. Nothing here pauses a turn.</summary>
internal sealed class ArmyPlanRemoval
{
    internal sealed record Scope(int[] Lines, int[] Members, int[] KeepOrders, int OutsideSelection)
    {
        internal bool SameOrders(Scope other) =>
            Lines.AsSpan().SequenceEqual(other.Lines) &&
            Members.AsSpan().SequenceEqual(other.Members) &&
            KeepOrders.AsSpan().SequenceEqual(other.KeepOrders) &&
            OutsideSelection == other.OutsideSelection;
    }

    private readonly Campaign _world;
    private readonly Nation _player;
    private readonly DrawnFrontLine[] _lines;
    private readonly int[] _selection;
    internal Scope Selected { get; }
    internal Scope Country { get; }
    internal Scope For(bool country) => country ? Country : Selected;

    internal ArmyPlanRemoval(Campaign world, Nation player, IReadOnlyList<Army> selection)
    {
        _world = world;
        _player = player;
        _selection = selection.Where(a => a.NationId == player.Id).Select(a => a.Id).Order().ToArray();
        _lines = world.FrontLines.Where(l => l.NationId == player.Id).OrderBy(l => l.Id).ToArray();
        var selected = _selection.ToHashSet();
        var all = _lines.Select(l => l.Id).ToHashSet();
        var troops = world.Armies.Where(a => a.NationId == player.Id && all.Contains(a.FrontLineId))
            .OrderBy(a => a.Id).ToArray();
        var chosen = troops.Where(a => selected.Contains(a.Id)).Select(a => a.FrontLineId).ToHashSet();
        Country = Describe(all, troops, selected);
        Selected = chosen.Count == all.Count ? Country : Describe(chosen, troops, selected);
    }

    private static Scope Describe(HashSet<int> plans, Army[] troops, HashSet<int> selected)
    {
        var assigned = troops.Where(a => plans.Contains(a.FrontLineId)).ToArray();
        return new Scope(plans.Order().ToArray(), assigned.Select(a => a.Id).ToArray(),
            assigned.Where(PreserveOrders).Select(a => a.Id).ToArray(), assigned.Count(a => !selected.Contains(a.Id)));
    }

    internal static bool PreserveOrders(Army a) =>
        a.DirectOrder || a.OrderKind == ArmyOrder.Manual || a.IsRedeploying || a.PostBattleWaypoints.Count > 0;

    internal string Submit(Campaign world, IReadOnlyList<Army> selection, bool country)
    {
        if (!StillCurrent(world, selection, country)) return "army.plan.changed";
        var scope = For(country);
        return Send(world, _player, scope.Lines, scope.KeepOrders, false);
    }

    internal static string Erase(Campaign world, Nation player, int lineId, bool objectiveOnly)
    {
        var line = world.FrontLines.Find(l => l.NationId == player.Id && l.Id == lineId);
        if (line is null || objectiveOnly && line.Kind != FrontLineKind.Offensive) return "army.plan.changed";
        var members = world.Armies.Where(a => a.NationId == player.Id && a.FrontLineId == lineId).ToArray();
        var keep = members.Where(PreserveOrders).Select(a => a.Id).ToArray();
        if (objectiveOnly && keep.Length == members.Length) return "no eligible divisions.";
        return Send(world, player, new[] { lineId }, keep, objectiveOnly);
    }

    private static string Send(Campaign world, Nation player, int[] ids, int[] keep, bool objectiveOnly)
    {
        if (world.Player != player || !world.IsHumanControlled(player)) return "army.plan.changed";
        if (ids.Length == 0) return "army.plan.none";
        var unlink = new ClearFrontLineCommand { IssuerId = player.Id, ArmyIds = keep };
        var deletions = ids.Select(id => new DeleteBattlePlanCommand
            { IssuerId = player.Id, FrontLineId = id, ObjectiveOnly = objectiveOnly }).ToArray();
        if (keep.Length > 0 && !MechanicFeatures.Allows(world, unlink) ||
            deletions.Any(command => !MechanicFeatures.Allows(world, command)))
            return "This mechanic is disabled in this scenario.";
        if (keep.Length > 0) world.Commands.Enqueue(unlink);
        foreach (var command in deletions) world.Commands.Enqueue(command);
        return "";
    }

    // Run again inside the simulation writer. Reject an intervening campaign/seat change, a
    // redrawn front with a recycled ID or a newly assigned group the confirmation never showed.
    internal bool StillCurrent(Campaign world, IReadOnlyList<Army> selection, bool country)
    {
        if (world != _world || world.Player != _player || !_player.IsHuman || world.ObserverMode) return false;
        var now = new ArmyPlanRemoval(world, _player, selection);
        if (!_selection.AsSpan().SequenceEqual(now._selection) || !For(country).SameOrders(now.For(country))) return false;
        if (country) return _lines.SequenceEqual(now._lines);
        var chosen = Selected.Lines.ToHashSet();
        return _lines.Where(l => chosen.Contains(l.Id)).SequenceEqual(now._lines.Where(l => chosen.Contains(l.Id)));
    }
}
