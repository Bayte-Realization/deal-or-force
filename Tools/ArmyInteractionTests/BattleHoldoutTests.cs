using System;
using System.Linq;
using DealOrForce.Simulation;

static partial class BattleDepthTests
{
    static Campaign LastPost(bool mirror = false, bool surrounded = true, int defenders = 1)
    {
        var c = Fixture(730, 7, defenders, mirror: mirror, equalStaff: true);
        c.ConfigureSinglePlayer(0);
        FixedDamage(c, .08f);
        var b = c.Battles.Single();
        foreach (var unit in c.Armies)
        {
            unit.DirectOrder = true;
            if (unit.NationId == b.DefenderId)
                new SetArmyStanceCommand { IssuerId = b.DefenderId, ArmyId = unit.Id,
                    Stance = ArmyStance.LastStand }.Apply(c);
        }
        if (surrounded) c.SetProvinceController(4, (ushort)c.NationById(b.AttackerId).MapIndex);
        return c;
    }

    static void CheckSupplyTrade()
    {
        var held = LastPost();
        var open = LastPost(surrounded: false);
        var swapped = LastPost(mirror: true);
        Day(held);
        Day(open);
        Day(swapped);
        var a = held.Battles.Single();
        var b = open.Battles.Single();
        var unit = held.Armies[^1];
        var report = a.LastHoldout;
        Check(report.Formations == 1 && report.SupplySpent > 0 && report.OrganisationSaved > 0 &&
              MathF.Abs(report.SupplySpent - (1f - unit.SupplyLevel)) < .00001f &&
              MathF.Abs(report.OrganisationSaved - (unit.Organisation - open.Armies[^1].Organisation)) < .00001f,
            "a supplied home line reports what it actually paid and retained");
        Check(b.LastHoldout.Formations == 0 && open.Armies[^1].SupplyLevel == 1f &&
              a.DefenderLosses == b.DefenderLosses && a.DefenderLosses > 0f,
            "an escape route stops the trade and casualties still reflect full exposure");
        SameRound(held, a, swapped, swapped.Battles.Single());
        Check(swapped.Battles.Single().LastHoldout == report,
            "swapping player, staff and countries keeps the same cost");
        var saved = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(held, "holdout"), "holdout");
        Check(saved.Success, "holdout snapshot round trip");
        var copy = saved.Campaign;
        copy.AttachProvinceTopology(held.ProvinceMap.CloneForOverrides());
        Check(copy.Battles.Single().LastHoldout == default && copy.Armies[^1].SupplyLevel == unit.SupplyLevel,
            "the payment survives a save while the presentation sample is rebuilt");
        Day(held);
        Day(copy);
        SameRound(held, a, copy, copy.Battles.Single());
        Console.WriteLine("PASS paid resistance, escape, country and seat swap, snapshot and replay");
    }

    static void CheckWhoPays()
    {
        var c = LastPost(defenders: 7);
        c.Armies[7].Stance = ArmyStance.Balanced;
        Day(c);
        var b = c.Battles.Single();
        Check(b.LastHoldout.Formations == 3 && c.Armies.All(a =>
            (a.SupplyLevel < 1f) == (a.Stance == ArmyStance.LastStand && b.LastDefenderLine.Contains(a.Id))),
            "only Last Stand formations on the actual home line spend supplies");
        foreach (var mode in new[] { "hungry", "empty", "broken", "abroad", "disabled", "free" })
        {
            var test = LastPost();
            var army = test.Armies[^1];
            switch (mode)
            {
                case "hungry": army.SupplyLevel = .3f; break;
                case "empty": army.CutOff = true; army.PocketStores = 0f; break;
                case "broken": army.Strength = .2f; break;
                case "abroad": test.ProvinceMap.ProvinceToNation[3] = 500; break;
                case "disabled": test.Defines.PocketResistanceEnabled = false; break;
                case "free": test.Defines.LastStandSupplyCost = 0f; break;
            }
            float before = army.SupplyLevel;
            Day(test);
            Check(test.Battles.Single().LastHoldout == default && army.SupplyLevel == before,
                "no free or ineligible holdout, " + mode);
        }
        Console.WriteLine("PASS active line only, supply floor, home ownership and mod guards");
    }

    static void CheckLimits()
    {
        var c = LastPost();
        var a = c.Armies[^1];
        a.CutOff = true;
        a.PocketStores = .20f;
        c.Defines.LastStandOrganisationRetention = 10f;
        Day(c);
        var report = c.Battles.Single().LastHoldout;
        Check(report.Formations == 1 && MathF.Abs(report.OrganisationSaved - .02f) < .00001f &&
            a.PocketStores >= 0f && a.PocketStores < .00001f && a.SupplyLevel < 1f,
            "local stores bound resistance and cannot become negative");
        Day(c);
        Check(c.Battles.Single().LastHoldout == default, "empty local stores end resistance");
        var overrun = LastPost();
        overrun.Defines.LastStandOrganisationRetention = 10f;
        overrun.Armies[^1].Organisation = .07f;
        FixedDamage(overrun, .8f);
        Day(overrun);
        var b = overrun.Battles.Single();
        Check(b.Ended && b.WinnerId == b.AttackerId && b.LastHoldout == default,
            "an overwhelming exchange can still break the post under an excessive mod override");
        Console.WriteLine("PASS local depletion, upper clamp and overrun");
    }

    [TestSuite("--battle-holdout-only", Phase = ArmySuitePhase.PreCampaign)]
    static void HoldoutChecks()
    {
        CheckSupplyTrade();
        CheckWhoPays();
        CheckLimits();
    }
}
