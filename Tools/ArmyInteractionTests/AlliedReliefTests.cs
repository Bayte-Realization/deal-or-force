using System;
using System.Linq;
using DealOrForce.Simulation;

static class AlliedReliefTests
{
    static void Check(bool success, string label)
    {
        if (!success) throw new Exception("FAIL allied relief: " + label);
        Console.WriteLine("PASS allied relief: " + label);
    }

    [TestSuite("--allied-relief-only", IncludeInDefaultRun = false)]
    public static void Run(ProvinceTopology map)
    {
        Exercise(map, interleave: false);
        Exercise(map, interleave: true);
    }

    static void Exercise(ProvinceTopology map, bool interleave)
    {
        var c = Campaign.CreateBootstrap(20240707);
        c.AttachProvinceTopology(map);
        c.Armies.Clear();
        c.Wars.Clear();
        c.Battles.Clear();
        var home = c.NationByTag("KOR");
        var ally = c.NationByTag("TWN");
        var enemy = c.NationByTag("CHN");
        var fleet = c.Fleets.First(f => f.NationId == home.Id);
        c.Fleets.RemoveAll(f => f != fleet);
        fleet.Hulls = (int)MathF.Ceiling(6f / c.Defines.FleetDivisionsPerHull);
        fleet.Strength = fleet.Organisation = fleet.Supply = 1f;
        fleet.HasOrder = false;
        fleet.Mission = FleetMission.Anchored;
        fleet.BerthProvinceId = fleet.HomeProvinceId;
        fleet.Latitude = fleet.HomeLatitude;
        fleet.Longitude = fleet.HomeLongitude;
        c.Defines.AiFleetDecisionInterval = 1;
        var war = new StrategicWar { Id = 801, AttackerId = enemy.Id, DefenderId = ally.Id };
        war.DefenderAllies.Add(home.Id);
        c.Wars.Add(war);
        c.MarkWarsChanged();
        var start = home.CapitalProvinceId;
        int basin = SeaLanes.BasinAt(map, fleet.Latitude, fleet.Longitude);
        var target = SeaLanes.CoastalProvinces(map).First(id => c.ProvinceController[id] == ally.MapIndex &&
            SeaLanes.HarbourBasin(map, id) == basin && SeaLanes.TryHarbourPoint(map, id, out _, out _));
        war.DefenderFront.Add(target);
        var units = Enumerable.Range(1, 10).Select(id =>
            AdvanceTargetTests.Unit(c, id, home.Id, start, ArmyOrder.DefendFront)).ToArray();
        foreach (var a in units) a.OrderProvinceId = target;
        units[0].DirectOrder = true;
        units[1].FrontLineId = 99;
        units[2].SupportOnly = true;
        units[3].TemplateId = MilitiaCore.TemplateId;
        Check(MilitaryAccess.Route(c, home.Id, start, target, c.ProvinceController).Length == 0,
            "the home force has no permitted march to its ally");
        home.IsHuman = true;
        AiAdmiralty.Tick(c);
        Check(c.SeaLifts.Count == 0 && units.All(a => !a.IsMoving),
            "human commands and their ships stay untouched");
        home.IsHuman = false;
        if (interleave) ReviewWithInterruption(c, map);
        else AiAdmiralty.Tick(c);
        Check(c.SeaLifts.Count == 1, "another world's peaceful roster cannot cancel an allied lift");
        var order = c.SeaLifts.Single();
        Check(order.TargetProvinceId == target && order.FleetId == fleet.Id &&
              NavalOperations.FriendlyPort(c, home.Id, order.LandingProvinceId),
            "the navy serves the actual allied post with a friendly landing");
        Check(order.ArmyIds.Count == 4 && !units.Take(4).Any(a => order.ArmyIds.Contains(a.Id)),
            "two regulars stay home and no militia, line, support or direct order is taken");
        Check(order.ArmyIds.All(id => units[id-1].ProvinceId == order.PortProvinceId ||
              units[id-1].Route.LastOrDefault() == order.PortProvinceId),
            "the wave marches to a real port before boarding");
        AiAdmiralty.Tick(c);
        Check(c.SeaLifts.Count == 1 && SeaLift.Holds(c, fleet), "the assigned fleet cannot be ordered away");
    }

    static void ReviewWithInterruption(Campaign c, ProvinceTopology map)
    {
        var other = Campaign.CreateBootstrap(730);
        other.AttachProvinceTopology(map);
        other.Wars.Clear();
        other.Fleets.Clear();
        other.MarkWarsChanged();
        using var pass = AiAdmiralty.TickStages(c).GetEnumerator();
        Check(pass.MoveNext(), "the admiralty has prepared the day's roster");
        AiAdmiralty.Tick(other);
        while (pass.MoveNext()) { }
    }
}
