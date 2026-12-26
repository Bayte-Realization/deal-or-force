using System;
using System.Linq;
using DealOrForce.Simulation;

static class BattleCommitmentTests
{
    static void Check(bool success, string label)
    {
        if (!success) throw new Exception("FAIL battle commitment: " + label);
        Console.WriteLine("PASS battle commitment: " + label);
    }

    [TestSuite("--battle-commitment-only", Phase = ArmySuitePhase.PreCampaign)]
    public static void Run()
    {
        var c = AdvanceTargetTests.Fixture();
        var war = c.Wars[0];
        var attacking = AdvanceTargetTests.Unit(c, 1, 0, 14, ArmyOrder.AdvanceFront);
        var defending = AdvanceTargetTests.Unit(c, 2, 1, 15, ArmyOrder.DefendFront);
        var counter = AdvanceTargetTests.Unit(c, 3, 1, 14, ArmyOrder.AdvanceFront);
        var outward = new LandBattle { Id = 901, WarId = war.Id, ProvinceId = 15, AttackerId = 0, DefenderId = 1 };
        outward.Attackers.Add(attacking.Id);
        outward.Defenders.Add(defending.Id);
        c.Battles.Add(outward);
        c.NextBattleId = 902;
        attacking.BattleId = defending.BattleId = outward.Id;
        float before = attacking.Organisation;
        Warfare.RebuildArmyIndex(c);
        Warfare.LandInvasion(c, war, 14, new[] { counter });
        var home = c.Battles.Single(b => b.ProvinceId == 14);
        Check(attacking.BattleId == home.Id && home.Defenders.Contains(attacking.Id) &&
              !outward.Attackers.Contains(attacking.Id) && attacking.ProvinceId == 14 &&
              attacking.Organisation == before, "a counterattack recalls the outgoing formation without moving or healing it");

        var spare = AdvanceTargetTests.Unit(c, 4, 0, 1, ArmyOrder.ReserveFront);
        spare.ReadyDay = 9;
        spare.Route.Add(2);
        // Old saves can contain a previous assignment as well as today's one.
        outward.Attackers.Add(attacking.Id);
        outward.Attackers.Add(spare.Id);
        outward.Attackers.Add(999999);
        outward.Defenders.Add(defending.Id);
        var past = new LandBattle { Id = 888, WarId = war.Id, Ended = true };
        past.Attackers.Add(attacking.Id);
        c.Battles.Add(past);
        Warfare.ReconcileBattleAssignments(c);
        Check(outward.Attackers.Count == 0 && outward.Defenders.SequenceEqual(new[] { defending.Id }) &&
              attacking.BattleId == home.Id && home.Defenders.Contains(attacking.Id),
            "legacy stale and repeated participants cannot fight twice");
        Check(!spare.InBattle && spare.ReadyDay == 9 && spare.Route.SequenceEqual(new[] { 2 }) &&
              past.Attackers.SequenceEqual(new[] { attacking.Id }), "unassigned troops keep orders and completed reports keep history");
        Check(Warfare.ReconcileBattleAssignments(c) == 0, "a second reconciliation is harmless");

        c.Nations.Add(new Nation { Id = 2, MapIndex = 502, Tag = "RT2", Name = "Country 2", Population = 1000000 });
        var second = new StrategicWar { Id = 885, AttackerId = 2, DefenderId = 0 };
        c.Wars.Add(second);
        c.MarkWarsChanged();
        var landed = AdvanceTargetTests.Unit(c, 5, 2, 14, ArmyOrder.AdvanceFront);
        landed.AssignedWarId = second.Id;
        Warfare.RebuildArmyIndex(c);
        Warfare.LandInvasion(c, second, 14, new[] { landed });
        Check(c.Battles.Count == 3 && !landed.InBattle && attacking.BattleId == home.Id &&
              c.ProvinceController[14] == 500, "an overlapping war cannot steal the garrison or take a defended province for free");
        Stranded(escape: true);
        Stranded(escape: false);
    }

    static void Stranded(bool escape)
    {
        var c = AdvanceTargetTests.Fixture();
        if (!escape) c.SetProvinceController(14, 501);
        var broken = AdvanceTargetTests.Unit(c, 21, 0, 15, ArmyOrder.AdvanceFront);
        var guard = AdvanceTargetTests.Unit(c, 22, 1, 15, ArmyOrder.DefendFront);
        broken.Organisation = 0f;
        broken.ReadyDay = 20;
        broken.DirectOrder = true;
        broken.OrderProvinceId = 15;
        broken.PlannedRoute.Add(15);
        broken.PostBattleWaypoints.Add(14);
        Warfare.Tick(c);
        Check(c.Battles.Count == 0 && !guard.InBattle && guard.Organisation == 1f && c.ProvinceController[15] == 501,
            "a spent formation on enemy ground cannot start an attack with no organisation");
        if (escape)
            Check(c.Armies.Contains(broken) && broken.ProvinceId == 14 && broken.Organisation == 0f &&
                  broken.ReadyDay >= 20 && !broken.DirectOrder && broken.PlannedRoute.Count == 0 &&
                  broken.PostBattleWaypoints.SequenceEqual(new[] { 14 }),
                "fallback preserves the longer rest and queued orders, with no free recovery");
        else
            Check(!c.Armies.Contains(broken), "a trapped regular with no organisation and no escape still surrenders");
    }
}
