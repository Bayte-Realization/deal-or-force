// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using DealOrForce.Simulation;

internal static class EmergencyMilitiaTests
{
    [TestSuite("--emergency-militia-only", IncludeInDefaultRun = false,
        Description = "An open post cannot bypass local militia limits or consume the standing army's reserve.")]
    public static void Run()
    {
        var weights = MilitiaCore.Weights;
        int local = weights.PerRegion, national = weights.PerCountry;
        try
        {
            RegionalCeiling(1);
            RegionalCeiling(3);
            RegionalCeiling(5);
            ZeroLimits();
            ExistingGuard();
            OtherRegion();
            Delegate();
            Occupation();
        }
        finally
        {
            weights.PerRegion = local;
            weights.PerCountry = national;
        }
    }

    private static Campaign District(int limit, int country = 40)
    {
        var c = WarEmergencyTests.Fixture(out var nation, out _, 3, 5);
        c.SetFeature("militia", true);
        c.Defines.WarEmergencyRaisesMilitia = true;
        c.Defines.WarEmergencyRushesGaps = false;
        c.Defines.WarEmergencyReinforcementsPerDay = 0;
        nation.ManpowerReserve = 0;
        MilitiaCore.Weights.PerRegion = limit;
        MilitiaCore.Weights.PerCountry = country;
        // A post still needs a guard even if the district has units in another
        // battle. Give the first district a second province with the same flag.
        c.ProvinceMap.ProvinceToState[2] = c.ProvinceMap.ProvinceToState[1];
        c.ProvinceMap.InvalidateStateProvinces();
        var front = c.Wars[0].DefenderFront;
        front.Clear();
        front.Add(1);
        return c;
    }

    private static Army Guard(Campaign c, bool busy)
    {
        var a = WarEmergencyTests.Unit(c, 0, 2);
        a.TemplateId = MilitiaCore.TemplateId;
        if (busy) a.BattleId = 50;
        return a;
    }

    private static void RegionalCeiling(int limit)
    {
        var c = District(limit);
        var nation = c.Nations[0];
        for (int i = 0; i < limit; i++) Guard(c, true);
        var account = (nation.Treasury, nation.ManpowerReserve);
        for (int i = 0; i < 5; i++) WarEmergency.Tick(c);
        Check(c.Armies.Count == limit && c.Armies.All(a => a.BattleId == 50), "regional limit " + limit);
        c.Armies.RemoveAt(0);
        WarEmergency.Tick(c);
        Check(c.Armies.Count == limit && c.Armies[^1].AssignedWarId == c.Wars[0].Id, "vacancy opens " + limit);
        Check(account == (nation.Treasury, nation.ManpowerReserve) && c.Recruitment.Count == 0,
            "no reserve or training charge for a local volunteer");
    }

    private static void ZeroLimits()
    {
        var c = District(3, 0);
        WarEmergency.Tick(c);
        Check(c.Armies.Count == 0, "country disabled");
        c = District(0);
        WarEmergency.Tick(c);
        Check(c.Armies.Count == 0, "region disabled");
    }

    private static void ExistingGuard()
    {
        var c = District(1, 1);
        var paid = Guard(c, true);
        paid.RecruitedMilitia = true;
        var idle = Guard(c, false);
        var other = Guard(c, false);
        c.Armies.Reverse();
        WarEmergency.Tick(c);
        Check(c.Armies.Count == 3 && idle.AssignedWarId == 0 && other.AssignedWarId < 0,
            "over-limit save still reuses the lowest eligible id");
        Check(paid.InBattle && paid.RecruitedMilitia, "paid company keeps its service terms");
    }

    private static void OtherRegion()
    {
        var c = District(1);
        Guard(c, true);
        // The map compiler numbers provinces in seed order, not state order.
        var states = c.ProvinceMap.ProvinceToState;
        int next = Enumerable.Range(1, c.ProvinceMap.ProvinceCount)
            .First(p => c.ProvinceController[p] == c.Nations[0].MapIndex && states[p] != states[1]);
        c.Wars[0].DefenderFront.Add(next);
        WarEmergency.Tick(c);
        Check(c.Armies.Count == 2 && c.Armies[^1].StateMapIndex == states[next],
            "full district leaves another district eligible");
    }

    private static void Delegate()
    {
        var c = District(1);
        c.ConfigureSinglePlayer(0);
        WarEmergency.Tick(c);
        Check(c.Armies.Count == 0, "manual command retained");
        new SetDelegationCommand { IssuerId = 0, Portfolio = Delegation.Command, Delegated = true }.Apply(c);
        WarEmergency.Tick(c);
        Check(c.Armies.Count == 1, "a delegated country can still defend its last post");
    }

    private static void Occupation()
    {
        var c = District(1);
        c.ProvinceController[1] = c.ProvinceController[2] = (ushort)c.Nations[1].MapIndex;
        c.MarkMapChanged();
        WarEmergency.Tick(c);
        Check(c.Armies.Count == 0, "no local formation on lost ground");
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new InvalidOperationException("Emergency militia: " + label);
        Console.WriteLine("PASS emergency militia " + label);
    }
}
