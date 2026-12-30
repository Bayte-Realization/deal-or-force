// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using DealOrForce.Simulation;

internal static class FieldBudgetTests
{
    [TestSuite("--field-budget-only", IncludeInDefaultRun = false,
        Description = "Hidden fighters, evacuation losses, captured wounded and volunteer ownership.")]
    public static void Run()
    {
        Hide(World());
        Surrender(World());
        Evacuate(World());
        Volunteer(World());
    }

    private static Campaign World()
    {
        var c = WarEmergencyTests.Fixture(out var nation, out _, 3, 5);
        c.SetFeature("militia", true);
        c.Defines.ServicePoolEnabled = true;
        c.Defines.GuerrillaGoToGroundEnabled = true;
        c.Defines.GuerrillaGoToGroundShare = 1;
        c.Defines.SurrenderKilledShare = 0;
        c.Defines.PrisonersRepatriatedShare = 1;
        nation.ManpowerReserve = 0;
        nation.SecededFromId = 1;
        c.Homelands[nation.Id] = new List<int> { 1001 };
        Check(MilitiaCore.Found(c, nation, c.States[0]), "district muster");
        return c;
    }

    private static void Hide(Campaign c)
    {
        var n = c.Nations[0];
        var a = c.Armies[0];
        var w = c.Wars[0];
        var room = ServicePool.Room(c, n);
        Check(room > 0 && Partisans.TryGoToGround(c, w, a, a.ProvinceId), "first escape");
        Check(!Partisans.TryGoToGround(c, w, a, a.ProvinceId), "old reference cannot escape twice");
        Check(Partisans.Hidden(n) == a.Personnel && c.Armies.Count == 0, "one hidden roll");
        Check(ServicePool.Room(c, n) == room && ServicePool.Read(c, n).Headroom == room, "same headroom");
        Check(ServicePool.CallUp(c, n, room + a.Personnel) == room, "no second draft");
    }

    private static void Surrender(Campaign c)
    {
        var w = c.Wars[0];
        var a = c.Armies[0];
        a.Personnel = 4500;
        a.MaxPersonnel = 9000;
        a.Strength = .5f;
        a.Recovering = 450;
        WarLosses.Record(w, a.NationId, 0, a.Recovering, 0);
        WarLosses.Surrender(c, a);
        var toll = w.Toll[a.NationId];
        Check(w.DefenderLosses == 4950 && w.DefenderCaptured == 4950, "one casualty per person");
        Check(toll.Wounded == 0 && toll.Captured == 4950, "wounded move columns");
        c.Armies.Remove(a);
        w.Ended = true;
        WarLosses.Repatriate(c);
        WarLosses.Repatriate(c);
        Check(c.Nations[0].ManpowerReserve == 4950, "one repatriation");
    }

    private static void Evacuate(Campaign c)
    {
        var a = c.Armies[0];
        a.Personnel = a.MaxPersonnel = 9000;
        a.BreakingOut = a.CutOff = true;
        Expeditions.Evacuate(c, a, 4, .12f, .2f);
        Check(a.Personnel == 7920 && a.Recovering == 540, "evacuation uses the actual roll");
        Check(c.Wars[0].DefenderKilled == 540 && c.Wars[0].DefenderWounded == 540, "casualties match the roll");
        Check(!a.CutOff && !a.BreakingOut && a.ProvinceId == 4, "arrival clears pocket");
    }

    private static void Volunteer(Campaign c)
    {
        var sponsor = c.AddNation(new Nation { Tag = "CCC", MapIndex = 503,
            Population = 1_000_000, Treasury = 100, PoliticalPoints = 100 });
        var a = c.Armies[0];
        var host = c.Nations[0];
        a.NationId = sponsor.Id;
        a.LentById = c.Nations[1].Id;
        Check(!Expeditions.Lend(c, sponsor, a, host), "borrowed volunteers stay with their lender");
        a.LentById = -1;
        a.Divisions = 2;
        c.Defines.VolunteerShare = .25f;
        Check(!Expeditions.Lend(c, sponsor, a, host), "a corps must fit in the remaining quota");
        Check(sponsor.PoliticalPoints == 100 && sponsor.Treasury == 100, "no cost on refusal");
        a.Divisions = 1;
        Check(Expeditions.Lend(c, sponsor, a, host) && a.LentById == sponsor.Id, "one own company fits");
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new InvalidOperationException("Field budget: " + label);
        Console.WriteLine("PASS field budget " + label);
    }
}
