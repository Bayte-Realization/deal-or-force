// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

// A battle attacker may be defending in the war. Store costs in WAR order, never in battle order.
public readonly record struct FieldEngagement(
    int Day, bool AttackersWon, int HomeWinnerId, float AttackerLosses, float DefenderLosses);

public sealed partial class StrategicWar
{
    // Null on old saves and on fronts where no significant engagement has concluded.
    public List<FieldEngagement> FieldResults;
}

public sealed partial class Defines
{
    public int FieldVictoryWindowDays { get; set; } = 180;
    public int FieldVictoryHoldDays { get; set; } = 30;
    public int FieldVictoryMinimumWins { get; set; } = 3;
    public float FieldVictoryLossShare { get; set; } = .08f;
    public float FieldVictoryHomeShare { get; set; } = .85f;
}

public static class FieldVictory
{
    private const int Capacity = 16;
    public readonly record struct Report(int Wins, int Fought, int HomeWins, int DaysHeld,
        float OwnLosses, float EnemyLosses, float RequiredLosses, string Barrier)
    {
        public bool Ready => Barrier == "";
    }

    internal static void Record(Campaign c, LandBattle battle, int winnerId)
    {
        if (winnerId < 0 || c.WarById(battle.WarId) is not { Ended: false } war ||
            !war.Opposes(battle.AttackerId, battle.DefenderId) ||
            winnerId != battle.AttackerId && winnerId != battle.DefenderId) return;

        var a = battle.AttackerLosses;
        var b = battle.DefenderLosses;
        if (!(a > 0 && b > 0 && a + b >= 100) || !float.IsFinite(a + b)) return;
        if (!war.IsAttacking(battle.AttackerId)) (a, b) = (b, a);
        var map = c.ProvinceMap;
        var home = map is not null && battle.ProvinceId > 0 && battle.ProvinceId <= map.ProvinceCount &&
            c.NationById(winnerId)?.MapIndex == map.ProvinceToNation[battle.ProvinceId];
        var results = war.FieldResults ??= new(4);
        if (results.Count >= Capacity) results.RemoveRange(0, results.Count - Capacity + 1);
        results.Add(new(c.ElapsedDays, war.IsAttacking(winnerId), home ? winnerId : -1, a, b));
    }

    public static Report Read(Campaign c, StrategicWar war, int leader)
    {
        if (c is null || war is null || war.Ended || leader < 0 || leader != war.AttackerId && leader != war.DefenderId)
            return default(Report) with { Barrier = "field_victory.leader" };
        var d = c.Defines;
        var now = c.ElapsedDays;
        var since = Math.Max(war.StartedDay, now - Math.Clamp(d.FieldVictoryWindowDays, 1, 3650));
        var attackers = leader == war.AttackerId;
        int fought = 0, wins = 0, home = 0, first = now, last = -1;
        float own = 0, enemy = 0;
        if (war.FieldResults is { } results)
        {
            foreach (var e in results)
            {
                if (e.Day < since || e.Day > now) continue;
                fought++;
                own += attackers ? e.AttackerLosses : e.DefenderLosses;
                enemy += attackers ? e.DefenderLosses : e.AttackerLosses;
                if (attackers != e.AttackersWon) continue;
                wins++;
                if (e.HomeWinnerId != leader) continue;
                home++;
                first = Math.Min(first, e.Day);
                last = Math.Max(last, e.Day);
            }
        }
        var smaller = MathF.Min(war.AttackerStartStrength, war.DefenderStartStrength);
        var required = Math.Clamp(smaller * MilitaryBootstrap.DivisionSize * d.FieldVictoryLossShare, 500, 60_000);
        var report = new Report(wins, fought, home, Math.Max(0, last - first), own, enemy, required, "");
        return report with { Barrier = Barrier(c, war, leader, report, last) };
    }

    private static string Barrier(Campaign c, StrategicWar war, int leader, Report r, int last)
    {
        var d = c.Defines;
        var days = c.ElapsedDays - war.StartedDay;
        if (days < PeaceTermCatalog.Of(PeaceTerms.FieldVictory).MinimumDays) return "field_victory.early";
        if (r.Wins < Math.Clamp(d.FieldVictoryMinimumWins, 3, Capacity) || r.Wins * 3 < r.Fought * 2)
            return "field_victory.contests";
        if (r.HomeWins < 2 || r.DaysHeld < Math.Max(1, d.FieldVictoryHoldDays))
            return "field_victory.home";
        if (c.ElapsedDays - last > 45) return "field_victory.stale";
        if (!(r.EnemyLosses >= r.RequiredLosses && r.EnemyLosses >= 1.15f * r.OwnLosses))
            return "field_victory.cost";
        if (!HoldsHome(c, c.NationById(leader))) return "field_victory.occupation";
        return "";
    }

    public static string Requirement(Campaign c, Report report) => report.Barrier switch
    {
        "field_victory.early" => Loc.Format(report.Barrier, PeaceTermCatalog.Of(PeaceTerms.FieldVictory).MinimumDays),
        "field_victory.contests" => Loc.Format(report.Barrier, Math.Clamp(c.Defines.FieldVictoryMinimumWins, 3, Capacity)),
        "field_victory.home" => Loc.Format(report.Barrier, Math.Max(1, c.Defines.FieldVictoryHoldDays)),
        "field_victory.cost" => Loc.Format(report.Barrier, report.EnemyLosses, Math.Max(report.RequiredLosses, 1.15f * report.OwnLosses)),
        "field_victory.occupation" => Loc.Format(report.Barrier, Fmt.Percent(Math.Clamp(c.Defines.FieldVictoryHomeShare, .5f, 1f))),
        "" => "",
        _ => Loc.Get(report.Barrier)
    };

    // Only the leader's own land counts. A powerful ally cannot mask the loss of the homeland.
    private static bool HoldsHome(Campaign c, Nation leader)
    {
        if (leader is null || c.ProvinceMap is not { } map || c.ProvinceController is not { } control) return false;
        int owned = 0, held = 0;
        foreach (var state in c.StatesOf(leader))
        foreach (var p in map.ProvincesOfState(state.MapIndex))
        {
            if (map.ProvinceToNation[p] != leader.MapIndex || map.IsWater(p)) continue;
            owned++;
            if (p < control.Length && control[p] == leader.MapIndex) held++;
        }
        return owned > 0 && held >= Math.Clamp(c.Defines.FieldVictoryHomeShare, .5f, 1f) * owned;
    }
}

public static partial class AiStatecraft
{
    private static bool OfferFieldVictory(Campaign c, Nation n, StrategicWar war)
    {
        if (war.FieldResults is not { Count: >= 3 } || war.PendingOfferFromId >= 0 ||
            c.IsHumanControlled(n) || c.ElapsedDays - war.LastPeaceProposalDay < c.Defines.AiPeaceProposalInterval)
            return false;
        // An army that has occupied a substantial part of its opponent still pursues its war goals.
        var advance = war.IsAttacking(n.Id) ? war.DefenderOccupiedValue : war.AttackerOccupiedValue;
        if (advance > .1f || !FieldVictory.Read(c, war, n.Id).Ready) return false;
        return PeaceOffers.Put(c, war, n, c.NationById(war.EnemyLeaderOf(n.Id)), PeaceTerms.FieldVictory);
    }
}
