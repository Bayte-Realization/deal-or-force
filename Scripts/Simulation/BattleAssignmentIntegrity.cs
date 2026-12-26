using System;
using System.Threading;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

public static partial class Warfare
{
    // Filled and read inside one synchronous reconcile, so it belongs to the stepping thread.
    [ThreadStatic] private static Dictionary<int, LandBattle> _assignmentBattles;
    private static Dictionary<int, LandBattle> AssignmentBattles => _assignmentBattles ??= new();
    // A bench counter shared by every campaign in the process, so it is added to atomically.
    private static int _repairedBattleAssignments;
    public static int RepairedBattleAssignments => Volatile.Read(ref _repairedBattleAssignments);

    /// <summary>Old peace/terrain code ended reports without releasing their formations.
    /// Repair only provably nonexistent assignments, never cancel a live participant.</summary>
    internal static int ReconcileBattleAssignments(Campaign campaign)
    {
        AssignmentBattles.Clear();
        foreach (var battle in campaign.Battles) AssignmentBattles[battle.Id] = battle;
        var repaired = 0;
        var assigned = 0;
        foreach (var army in campaign.Armies)
        {
            if (!army.InBattle) continue;
            if (AssignmentBattles.TryGetValue(army.BattleId, out var battle) && !battle.Ended &&
                (battle.Attackers.Contains(army.Id) || battle.Defenders.Contains(army.Id)))
            {
                var map = campaign.ProvinceMap;
                var attacking = battle.Attackers.Contains(army.Id);
                if (map is null || army.ProvinceId == battle.ProvinceId ||
                    (attacking && army.ProvinceId > 0 && army.ProvinceId < map.Neighbors.Length &&
                     map.Neighbors[army.ProvinceId].Contains(battle.ProvinceId)))
                { assigned++; continue; }
                // Legacy ghost reserves fought from a different province. Release the
                // bogus assignment without teleportation, rest penalty or healing.
                battle.Attackers.Remove(army.Id);
                battle.Defenders.Remove(army.Id);
                army.BattleId = -1;
                repaired++;
                continue;
            }
            army.BattleId = -1;
            army.ReadyDay = Math.Max(army.ReadyDay, campaign.ElapsedDays +
                Math.Max(1, campaign.Defines.RestAfterSpentAttackDays));
            repaired++;
        }
        PruneStaleRosters(campaign, assigned);
        if (repaired > 0)
        {
            Interlocked.Add(ref _repairedBattleAssignments, repaired);
            campaign.MarkStrategicChange();
            DiagnosticLogs.Write("simulation", $"BATTLE_ASSIGNMENT_REPAIR day={campaign.ElapsedDays} formations={repaired}");
        }
        return repaired;
    }

    internal static void EndBattleWithoutVictory(Campaign campaign, LandBattle battle, string outcome) =>
        Close(campaign, battle, -1, outcome);

    // An advancing army still stands at its departure province. If that
    // province comes under attack, defending it ends the outgoing assault.
    // A second war cannot borrow a garrison already defending the same ground.
    private static bool FormGarrison(Campaign campaign, int province, List<Army> defenders)
    {
        bool recalled = false;
        foreach (var army in defenders)
        {
            if (!army.InBattle) continue;
            if (CurrentBattle(campaign, army.BattleId) is not { } previous) continue;
            if (previous.ProvinceId == province) return false;
            recalled = true;
        }
        if (!recalled) return true;
        foreach (var army in defenders)
        {
            if (!army.InBattle || CurrentBattle(campaign, army.BattleId) is not { } previous) continue;
            previous.Attackers.Remove(army.Id);
            previous.Defenders.Remove(army.Id);
        }
        return true;
    }

    private static LandBattle CurrentBattle(Campaign campaign, int id)
    {
        for (int i = campaign.Battles.Count - 1; i >= 0; i--)
            if (campaign.Battles[i] is { Ended: false } battle && battle.Id == id) return battle;
        return null;
    }

    // Every live assignment was checked against its roster above. Matching
    // counts therefore prove there are no extra rows. A legacy save with a
    // stale participant needs the reverse lookup only on its first repair.
    private static void PruneStaleRosters(Campaign campaign, int assigned)
    {
        int listed = 0;
        foreach (var battle in campaign.Battles)
            if (!battle.Ended) listed += battle.Attackers.Count + battle.Defenders.Count;
        if (listed == assigned) return;
        var active = new Dictionary<int, int>(assigned);
        foreach (var army in campaign.Armies)
            if (army.InBattle) active[army.Id] = army.BattleId;
        foreach (var battle in campaign.Battles)
        {
            if (battle.Ended) continue;
            KeepAssigned(battle.Attackers, battle.Id, active);
            KeepAssigned(battle.Defenders, battle.Id, active);
        }
        campaign.MarkStrategicChange();
    }

    private static void KeepAssigned(List<int> ids, int battle, Dictionary<int, int> active)
    {
        int kept = 0;
        for (int i = 0; i < ids.Count; i++)
        {
            int id = ids[i];
            if (!active.TryGetValue(id, out int current) || current != battle) continue;
            active.Remove(id);
            if (kept != i) ids[kept] = id;
            kept++;
        }
        if (kept != ids.Count) ids.RemoveRange(kept, ids.Count - kept);
    }
}
