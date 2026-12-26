using System;
using System.Linq;
using DealOrForce.Simulation;

static class FrontReadinessTests
{
    static void Check(bool success, string label)
    {
        if (!success) throw new Exception("FAIL front readiness: " + label);
        Console.WriteLine("PASS front readiness: " + label);
    }

    [TestSuite("--front-pressure-only", Phase = ArmySuitePhase.PreCampaign)]
    public static void Pressure()
    {
        // A neutral column at the western crossing must not draw the sole defender
        // away from two actual enemy approaches further east.
        var (c, a, line) = Line();
        c.Nations.Add(new Nation { Id = 2, MapIndex = 502, Tag = "RT2", Population = 10_000_000 });
        c.ProvinceController[8] = c.ProvinceController[13] = c.ProvinceController[20] = 502;
        c.ProvinceController[10] = c.ProvinceController[17] = 500;
        AdvanceTargetTests.Unit(c, 2, 2, 8, ArmyOrder.DefendFront, 30f);
        a.OrderProvinceId = 14;
        BattlePlanning.Sequence(c, line);
        Check(line.Assignment[a.Id] == 16, "two enemy approaches outrank three neutral neighbours and a neutral army");
        new SetArmyOrderCommand { IssuerId = a.NationId, ArmyId = a.Id, Order = ArmyOrder.DefendFront }.Apply(c);
        Check(a.OrderProvinceId == 16 && a.Route.Count > 0 && a.Route[^1] == 16,
            "a newly drawn assignment takes priority over an old post inside the line");
        var first = a.Route.ToArray();
        BattlePlanning.Sequence(c, line);
        Check(line.Assignment[a.Id] == 16 && a.Route.SequenceEqual(first), "reading the line again never restarts the march");

        c.ProvinceController[13] = 500;
        AdvanceTargetTests.Unit(c, 3, 1, 16, ArmyOrder.DefendFront, 8f);
        line.PostsDay = -1;
        BattlePlanning.Sequence(c, line);
        Check(line.Assignment[a.Id] == 14, "a standing garrison leaves the new defender free to cover an exposed post");

        // A unit marching away cannot be the reason to leave a hole open.
        var leaving = c.Armies.Single(unit => unit.Id == 3);
        leaving.Route.Add(22);
        leaving.OrderProvinceId = 22;
        line.PostsDay = -1;
        BattlePlanning.Sequence(c, line);
        Check(line.Assignment[a.Id] == 16, "a departing garrison no longer counts as cover");

        // An allied army on the border and an enemy stack on a water cell
        // cannot open extra land approaches.
        c.Wars[0].DefenderAllies.Add(2);
        c.ProvinceController[8] = 500;
        c.ProvinceMap.WaterByProvince[8] = true;
        AdvanceTargetTests.Unit(c, 4, 0, 8, ArmyOrder.DefendFront, 20f);
        AdvanceTargetTests.Unit(c, 5, 2, 20, ArmyOrder.DefendFront, 20f);
        line.PostsDay = -1;
        BattlePlanning.Sequence(c, line);
        Check(line.Assignment[a.Id] == 16, "allied forces and water never inflate land pressure");

        // The river is on the north edge of 14. Traversing the open western
        // approach before or after it must have the same tactical meaning.
        (c, a, line) = Line();
        c.ProvinceController[8] = c.ProvinceController[13] = c.ProvinceController[10] = 500;
        AdvanceTargetTests.Unit(c, 2, 0, 10, ArmyOrder.DefendFront, .2f);
        var map = c.ProvinceMap;
        var pixels = new byte[map.Width * map.Height * 2];
        pixels[(31 * map.Width + 23) * 2 + 1] = 255;
        map.AttachHydrology(new HydrologyRaster(map.Width, map.Height, pixels, 1, 0));
        Check(map.RiverCrossingStrength(14, 8) == 1 && map.RiverCrossingStrength(14, 13) == 0,
            "one river and one open approach flank the same post");
        for (var i = 0; i < 2; i++)
        {
            line.PostsDay = -1;
            BattlePlanning.Sequence(c, line);
            Check(line.Assignment[a.Id] == 14, "a river only discounts its own edge regardless of neighbour order");
            Array.Reverse(map.Neighbors[14]);
        }
    }

    static (Campaign, Army, DrawnFrontLine) Line()
    {
        var c = AdvanceTargetTests.Fixture();
        c.ProvinceController[14] = 501;
        var line = new DrawnFrontLine { Id = 11, NationId = 1, Kind = FrontLineKind.Defence };
        line.Provinces.UnionWith(new[] { 14, 16 });
        var a = AdvanceTargetTests.Unit(c, 1, 1, 27, ArmyOrder.DefendFront);
        a.FrontLineId = line.Id;
        line.ArmyIds.Add(a.Id);
        c.FrontLines.Add(line);
        return (c, a, line);
    }

    [TestSuite("--front-field-loss-only", Phase = ArmySuitePhase.PreCampaign)]
    public static void FieldLoss()
    {
        var c = AdvanceTargetTests.Fixture();
        var owner = c.Nations[1];
        owner.IsHuman = false;
        owner.FoundingDivisions = owner.EstablishedDivisions = 4;
        owner.ManpowerReserve = 1_000_000;
        owner.Treasury = 10_000;
        c.Defines.ArmyRebuildIntervalDays = 1;
        var broken = AdvanceTargetTests.Unit(c, 1, 1, 16, ArmyOrder.DefendFront);
        var battered = AdvanceTargetTests.Unit(c, 2, 1, 17, ArmyOrder.DefendFront);
        broken.Strength = c.Defines.DivisionBrokenStrength;
        battered.Strength = MathF.BitIncrement(broken.Strength);
        var money = owner.Treasury;
        var men = owner.ManpowerReserve;
        string why = "";
        void Witness(Campaign world, Army army, string reason, bool lost)
        {
            if (world == c && army == broken && lost) why = reason;
        }
        Attrition.Witness += Witness;
        try { Attrition.Tick(c); }
        finally { Attrition.Witness -= Witness; }
        Check(why == "destroyed: broken in the field" && owner.FormationsLost == 1 &&
            !c.Armies.Contains(broken) && c.Armies.Contains(battered),
            "a division breaks in the open at the strength threshold, its neighbour just above it survives");
        var order = c.Recruitment.FirstOrDefault(o => o.NationId == owner.Id);
        Check(order is not null && order.PaidCost > 0 && owner.Treasury < money && owner.ManpowerReserve < men &&
            c.Armies.Count(a => a.NationId == owner.Id) == 1,
            "replacement pays the depot bill and reserves recruits before training");
        var clock = typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours));
        for (int day = 0; day < order.DurationDays; day++)
        {
            clock.SetValue(c, c.ElapsedHours + 24);
            RecruitmentSystem.Tick(c);
        }
        Check(!c.Recruitment.Contains(order) && c.Armies.Any(a => a.NationId == owner.Id && a != battered &&
            a.ProvinceId > 0 && a.Personnel == order.PersonnelPerDivision) && owner.FormationsLost == 1,
            "the trained replacement reaches its own ground and the loss stays recorded");
    }

    [TestSuite("--front-sealift-only", IncludeInDefaultRun = false)]
    public static void Rendezvous(ProvinceTopology map)
    {
        var c = Campaign.CreateBootstrap(20260927);
        c.AttachProvinceTopology(map);
        c.Wars.Clear();
        c.Battles.Clear();
        var home = c.NationByTag("GBR");
        var enemy = c.NationByTag("FRA");
        home.IsHuman = false;
        var fleet = c.Fleets.First(f => f.NationId == home.Id);
        c.Fleets.RemoveAll(f => f != fleet);
        fleet.Strength = fleet.Organisation = fleet.Supply = 1f;
        c.Defines.AiFleetDecisionInterval = 1;
        var war = new StrategicWar { Id = 71, AttackerId = home.Id, DefenderId = enemy.Id };
        c.Wars.Add(war);
        var port = fleet.HomeProvinceId;
        var inland = Enumerable.Range(1, map.ProvinceCount).First(p => p != port &&
            c.ProvinceController[p] == home.MapIndex && SeaLanes.HarbourOf(map, p) < 0 &&
            map.FindRoute(p, port, (ushort)home.MapIndex, c.ProvinceController).Length > 0);
        c.Armies.Clear();
        var corps = Enumerable.Range(1, 8).Select(id =>
            AdvanceTargetTests.Unit(c, id, home.Id, inland, ArmyOrder.ReserveFront)).ToArray();
        corps[0].FrontLineId = 808;
        corps[1].DirectOrder = true;
        corps[1].OrderProvinceId = inland;
        corps[2].Route.Add(inland);
        corps[2].OrderProvinceId = inland;
        void CallHome()
        {
            fleet.Mission = FleetMission.Patrol;
            fleet.BerthProvinceId = -1;
            fleet.HasOrder = false;
            AiAdmiralty.Tick(c);
        }
        fleet.Hulls = 1;
        CallHome();
        Check(corps.All(a => a.Route.Count == 0 || a.OrderProvinceId == inland),
            "a fleet without room for a division cannot call one to the quay");
        fleet.Hulls = (int)MathF.Ceiling(2f / c.Defines.FleetDivisionsPerHull);
        home.IsHuman = true;
        home.Delegated.Add(Delegation.Navy);
        home.Delegated.Remove(Delegation.Command);
        CallHome();
        Check(corps.All(a => a.OrderProvinceId != port), "naval delegation alone cannot commandeer a player's field army");
        home.Delegated.Add(Delegation.Command);
        CallHome();
        var called = corps.Where(a => a.OrderProvinceId == port).ToArray();
        Check(fleet.HasOrder && fleet.Mission == FleetMission.Anchored && called.Length == 2 &&
            called.All(a => a.DirectOrder && a.Route.Count > 0 && a.Route[^1] == port && a.ProvinceId == inland),
            "an empty fleet returning for an invasion and its next wave set out on the same decision");
        Check(corps.Take(3).All(a => a.OrderProvinceId != port) && corps[1].DirectOrder && corps[2].Route[0] == inland,
            "an assigned line, a direct order and a march are all preserved");
        home.IsHuman = false;
        CallHome();
        Check(corps.Count(a => a.OrderProvinceId == port) == 2,
            "divisions on their way to port already occupy the available places");
        foreach (var a in called)
        {
            a.ProvinceId = port;
            (a.Latitude, a.Longitude) = map.CenterOf(port);
            a.DirectOrder = false;
            a.Route.Clear();
            a.PlannedRoute.Clear();
        }
        CallHome();
        Check(corps.Count(a => a.OrderProvinceId == port) == 2,
            "divisions already waiting at the quay are counted too");
        fleet.HasOrder = false;
        fleet.BerthProvinceId = port;
        fleet.Latitude = fleet.HomeLatitude;
        fleet.Longitude = fleet.HomeLongitude;
        AiAdmiralty.Tick(c);
        Check(called.All(a => a.EmbarkedFleetId == fleet.Id && fleet.Carried.Contains(a.Id)),
            "the next wave boards only after the fleet and troops meet");
    }
}
