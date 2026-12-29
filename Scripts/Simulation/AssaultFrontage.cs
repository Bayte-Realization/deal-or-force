using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

/// <summary>One of the player's formations, detached from the campaign.</summary>
public readonly record struct AssaultPosition(int ArmyId, int Personnel, bool AboveBreak);

/// <summary>Opening deployment if the adjacent formations fight together today.</summary>
public sealed record AssaultFrontage(int Directions, float WidthLimit, float LineWidth,
    IReadOnlyList<AssaultPosition> Line, IReadOnlyList<AssaultPosition> Reserve, IReadOnlyList<int> Waiting)
{
    // A later gap beside a surviving line is not filled automatically. Recon,
    // cohesion and the national reinforcement rate affect the coordination check.
    public bool ReinforcementMayBeDelayed => Reserve.Any(unit => unit.AboveBreak);
}

public static partial class Warfare
{
    /// <summary>
    /// Estimate a new direct attack on known terrain, under the campaign read lock.
    /// Assumes a defended target and simultaneous participation. Does not check
    /// access, paths, other troops, current battles at the target or future arrivals.
    /// Waiting lists own units unable to join from adjacent land right now.
    /// Returns null for a missing land target or no current player formations.
    /// Never use the estimate to decide whether there are defenders.
    /// </summary>
    public static AssaultFrontage PreviewAssault(Campaign campaign, int target, IReadOnlyCollection<Army> selected)
    {
        if (campaign?.ProvinceMap is not { } map || !campaign.IsHumanControlled(campaign.Player)) return null;
        if (selected is not { Count: > 0 } || !LandProvince(map, target)) return null;

        var requested = new HashSet<Army>(selected, ReferenceEqualityComparer.Instance);
        var available = AttackersAtHand(campaign, target, requested, out var waiting);
        if (available.Count == 0 && waiting.Count == 0) return null;
        return OpeningLine(campaign.Defines, map.TerrainAt(target), available, waiting);
    }

    private static bool LandProvince(ProvinceTopology map, int id) =>
        id > 0 && id <= map.ProvinceCount && !map.IsWater(id);

    private static List<Army> AttackersAtHand(Campaign campaign, int target, HashSet<Army> requested, out List<int> waiting)
    {
        var available = new List<Army>(requested.Count);
        waiting = new List<int>();
        foreach (var army in campaign.Armies)
        {
            if (!requested.Remove(army) || army.NationId != campaign.Player.Id) continue;
            if (CanAssaultFromHere(campaign, army, target)) available.Add(army);
            else waiting.Add(army.Id);
        }
        return available;
    }

    private static bool CanAssaultFromHere(Campaign campaign, Army army, int target)
    {
        if (army.InBattle || army.EmbarkedFleetId >= 0) return false;
        if (!float.IsFinite(army.Divisions) || army.Divisions < .1f) return false;
        int from = army.ProvinceId;
        var map = campaign.ProvinceMap;
        if (!LandProvince(map, from) || Array.IndexOf(map.Neighbors[from], target) < 0) return false;
        return AssaultReadiness.ReadyForDirectAttack(campaign, army);
    }

    private static AssaultFrontage OpeningLine(Defines defines, TerrainDefinition terrain, List<Army> troops, List<int> waiting)
    {
        var directions = CountAttackDirections(troops);
        var (_, room) = FrontageWidths(defines, terrain, directions);
        var line = new List<Army>();
        var reserve = new List<Army>();
        // No previous line, no reinforcement roll and no access to the live battle's scratch.
        FrontageReady(troops, room, line, reserve, defines.BattleBreakOrganisation, candidates: new List<Army>(troops.Count));
        return new(directions, room, WantedWidth(line), Positions(line, defines.BattleBreakOrganisation),
            Positions(reserve, defines.BattleBreakOrganisation), waiting.AsReadOnly());
    }

    private static IReadOnlyList<AssaultPosition> Positions(List<Army> troops, float threshold)
    {
        var positions = new AssaultPosition[troops.Count];
        for (int i = 0; i < troops.Count; i++)
        {
            var army = troops[i];
            positions[i] = new(army.Id, Math.Max(0, army.Personnel), army.Organisation > threshold);
        }
        return Array.AsReadOnly(positions);
    }
}
