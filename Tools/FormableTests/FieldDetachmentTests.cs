// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using DealOrForce.Simulation;

internal static class FieldDetachmentTests
{
    [TestSuite("--field-detachments-only", IncludeInDefaultRun = false,
        Description = "A split or partial withdrawal preserves the roll and the lender.")]
    public static void Run()
    {
        CheckDetachment(false);
        CheckDetachment(true);
    }

    private static void CheckDetachment(bool underFire)
    {
        var c = WarEmergencyTests.Fixture(out _, out _, 3, 5);
        var lender = c.AddNation(new Nation { Tag = "CCC", MapIndex = 503, Population = 1_000_000 });
        var a = new Army
        {
            Id = 1, NationId = 0, ProvinceId = 1, StateMapIndex = 1001,
            Divisions = 2, Personnel = 13001, MaxPersonnel = 18000, Recovering = 601,
            LentById = lender.Id, LentDay = 3, TemplateId = MilitiaCore.TemplateId, RecruitedMilitia = true
        };
        c.Armies.Add(a);
        if (underFire) Withdraw(c, a);
        else new SplitArmyCommand { IssuerId = 0, ArmyId = a.Id, DetachDivisions = 1 }.Apply(c);

        VerifyRoll(c, a, lender, underFire);
    }

    private static void VerifyRoll(Campaign c, Army a, Nation lender, bool underFire)
    {
        var b = c.Armies[^1];
        int total = a.Personnel + b.Personnel;
        int capacity = a.MaxPersonnel + b.MaxPersonnel;
        float wounded = a.Recovering + b.Recovering;
        Console.WriteLine($"underFire={underFire} count={c.Armies.Count} total={total} capacity={capacity} wounded={wounded} lender={b.LentById} loanDay={b.LentDay}");
        Check(c.Armies.Count == 2 && a.Divisions + b.Divisions == 2, "two divisions");
        Check((total, capacity, wounded) == (13001, 18000, 601f), "one roll");
        Check((a.Personnel, b.Personnel, b.Recovering) == (6501, 6500, 300.5f), "fractional split");
        Check(c.Armies.All(x => x.LentById == lender.Id && x.LentDay == 3 && x.RecruitedMilitia), "same lender and service");
        var disband = new DisbandArmiesCommand { IssuerId = 0, ArmyIds = new[] { b.Id } };
        disband.Apply(c);
        Check(disband.StoodDown == 0 && c.Armies.Count == 2, "the host cannot cash in a loan");
    }

    private static void Withdraw(Campaign c, Army army)
    {
        var battle = new LandBattle { Id = 7, WarId = 0, ProvinceId = 3, AttackerId = 0, DefenderId = 1 };
        battle.Attackers.Add(army.Id);
        army.BattleId = battle.Id;
        c.Battles.Add(battle);
        var order = new WithdrawArmyFromBattleCommand { IssuerId = army.NationId, ArmyId = army.Id, Share = .5f };
        order.Apply(c);
        Check(order.Withdrawn, "partial withdrawal");
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new InvalidOperationException("Detachment: " + label);
        Console.WriteLine("PASS detachment " + label);
    }
}
