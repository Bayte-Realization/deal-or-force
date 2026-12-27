// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using DealOrForce.Simulation;

static partial class BattleDepthTests
{
    [TestSuite("--battle-return-only", Phase = ArmySuitePhase.PreCampaign)]
    static void CheckReturn()
    {
        RecoveryQuote();
        foreach (bool attacking in new[] { false, true })
        foreach (float share in new[] { 1f, .5f })
            ReturnToLine(attacking, share);
    }

    private static void RecoveryQuote()
    {
        var c = Fixture(730, 7, 7);
        var u = c.Armies[0];
        int Ready() => BattleWithdrawalPreview.Read(c, u.NationId, u.Id).ReadyDay;
        var fresh = Ready();
        u.Organisation = .1f;
        Check(fresh == 2 && Ready() == 7, "an exhausted assault needs longer than a voluntary handover");
        c.Defines.RestAfterSpentAttackDays = 1;
        Check(Ready() == 1, "modded spent-attack rest caps the voluntary delay");
        u.ReadyDay = 9;
        Check(Ready() == 9, "a withdrawal cannot shorten a previous recovery");
    }

    private static void ReturnToLine(bool attacking, float share)
    {
        var c = Fixture(730, 7, 7);
        var seat = attacking ? 0 : 1;
        Commanders(c, seat);
        var b = c.Battles.Single();
        var original = c.Armies.First(u => u.NationId == seat);
        if (share < 1f)
        {
            original.Divisions = 2;
            original.Personnel = original.MaxPersonnel = 30_000;
        }
        for (int i = 0; i < 5; i++) FieldDay(c);
        var org = original.Organisation;
        var withdraw = new WithdrawArmyFromBattleCommand
        {
            IssuerId = seat, ArmyId = original.Id, Share = share, TargetProvinceId = attacking ? 2 : 4
        };
        withdraw.Apply(c);
        var unit = c.Armies.Single(u => u.Id == withdraw.WithdrawnArmyId);
        Check(withdraw.Withdrawn && !unit.InBattle && !b.Ended && org == unit.Organisation,
            "disengagement is real and never resets organisation");
        var ready = unit.ReadyDay;
        Check(ready >= c.ElapsedDays + 2, "stopping an attack also requires regrouping");
        var origin = unit.ProvinceId;
        // Repeat the order on each day. It should stay queued without
        // shortening recovery or sending the detachment back too soon.
        while (c.ElapsedDays + 1 < ready)
        {
            new MoveArmyCommand { IssuerId = seat, ArmyId = unit.Id, TargetProvinceId = 3 }.Apply(c);
            FieldDay(c);
            Check(!unit.InBattle && unit.ProvinceId == origin && unit.ReadyDay == ready &&
                !b.Attackers.Contains(unit.Id) && !b.Defenders.Contains(unit.Id),
                $"no early return seat={seat} share={share} day={c.ElapsedDays} ready={ready}");
            if (share < 1f) Check(original.InBattle, "the remaining formation stays in the line");
        }
        while (!unit.InBattle && c.ElapsedDays < ready + 5) FieldDay(c);
        Check(unit.BattleId == b.Id && !b.Ended, "the standing order resumes without an extra click");
        var membership = attacking ? b.Attackers : b.Defenders;
        var absent = attacking ? b.WithdrawnAttackers : b.WithdrawnDefenders;
        Check(membership.Count(id => id == unit.Id) == 1 && !absent.Contains(unit.Id),
            "a returned unit is counted exactly once");
        Console.WriteLine($"PASS return attack={attacking} share={share} ready={ready} rejoined={c.ElapsedDays}");
    }
}
