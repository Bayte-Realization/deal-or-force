using System;
using System.Linq;
using DealOrForce.Simulation;

// A north-south road with a single northern border. Posts 3 and 4 protect
// the most populous region and the capital. The last three are the rear.
static class OrderCirclingTests
{
    static void Check(bool success, string label)
    {
        if (!success) throw new Exception("FAIL posting continuity: " + label);
        Console.WriteLine("PASS posting continuity: " + label);
    }

    static Campaign World(bool twoFronts = false)
    {
        const int width = 32, height = 256;
        var states = new ushort[width * height];
        var owners = new ushort[states.Length];
        var rgb = new byte[states.Length * 3];
        for (var i = 0; i < states.Length; i++)
        {
            int p = i / width / 32 + 1;
            states[i] = (ushort)(twoFronts && p is >= 2 and <= 7 ? 1004 : 1000 + p);
            owners[i] = (ushort)(p == 1 ? 501 : twoFronts && p == 8 ? 502 : 500);
            rgb[i * 3 + 2] = (byte)p;
        }
        var map = ProvinceTopology.FromColorRaster(states, owners, width, height,
            new RgbDataMap(width, height, rgb), Enumerable.Range(1, 8).ToDictionary(p => p, p => p));
        var c = new Campaign(20241111) { ScenarioId = "posting_continuity" };
        c.Defines.HoursPerTick = 24;
        c.Defines.ThreatPostureReviewDays = 1;
        c.Defines.ThreatPostureFloor = c.Defines.ThreatPostureCeiling = .7f;
        c.Defines.ThreatPostureMinimum = .01f;
        c.Defines.DispositionGarrisonShare = .5f;
        c.Defines.ExclaveDefenceWeight = 0;
        c.Defines.RoadSeasonAmplitude = 0;
        for (var i = 0; i < (twoFronts ? 3 : 2); i++)
            c.Nations.Add(new Nation
            {
                Id = i, MapIndex = 500 + i, Tag = "OC" + i, Name = "Country " + i,
                Population = 10_000_000, Gdp = 100, Treasury = 10, CapitalProvinceId = i == 0 ? 4 : i == 1 ? 1 : 8,
                CapitalStateMapIndex = i == 0 ? 1004 : i == 1 ? 1001 : 1008
            });
        for (var p = 1; p <= 8; p++)
        {
            if (twoFronts && p is not (1 or 4 or 8)) continue;
            c.States.Add(new ScenarioState
            {
                Id = "road_" + p, Name = "Road " + p, MapIndex = 1000 + p,
                NationMapIndex = map.ProvinceToNation[p], NationId = "OC" + (map.ProvinceToNation[p] - 500),
                Population = p == 3 ? 4_000_000 : 1_000_000
            });
        }
        c.AttachProvinceTopology(map);
        c.Armies.Clear();
        var relation = CampaignDiplomacy.Get(c, 0, 1);
        relation.Stance = DiplomaticStance.Rival;
        relation.Opinion = -100;
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours)).SetValue(c, 7L * 24);
        return c;
    }

    static Army Unit(Campaign c, int p)
    {
        var centre = c.ProvinceMap.CenterOf(p);
        var army = new Army
        {
            Id = c.Armies.Count + 1, NationId = 0, ProvinceId = p, StateMapIndex = c.ProvinceMap.ProvinceToState[p],
            SupplySourceStateMapIndex = c.ProvinceMap.ProvinceToState[p], Latitude = centre.Latitude, Longitude = centre.Longitude,
            Divisions = 1, OrderKind = ArmyOrder.Manual, PlanActive = false, OrderIssuedDay = -100
        };
        c.Armies.Add(army);
        return army;
    }

    [TestSuite("--posting-militia-only", Phase = ArmySuitePhase.PreCampaign)]
    public static void Militia()
    {
        var c = World(twoFronts: true);
        var north = new StrategicWar { Id = 0, AttackerId = 1, DefenderId = 0 };
        var south = new StrategicWar { Id = 1, AttackerId = 2, DefenderId = 0 };
        north.AttackerFront.Add(1);
        north.DefenderFront.Add(2);
        south.AttackerFront.Add(8);
        south.DefenderFront.Add(7);
        c.Wars.Add(north);
        c.Wars.Add(south);
        c.MarkWarsChanged();
        var guard = Unit(c, 2);
        guard.TemplateId = MilitiaCore.TemplateId;
        var random = c.Random.State;
        FrontManager.Balance(c, south);
        Check(!guard.IsMoving, "another war cannot take the only local guard from a live front");
        var spare = Unit(c, 2);
        spare.TemplateId = MilitiaCore.TemplateId;
        FrontManager.Balance(c, south);
        Check(!guard.IsMoving && spare.OrderProvinceId == 7 && spare.IsMoving,
            "a second local guard can fill the other line");
        for (var look = 0; look < 4; look++)
        {
            FrontManager.Balance(c, north);
            FrontManager.Balance(c, south);
        }
        Check(!guard.IsMoving && spare.OrderProvinceId == 7 && spare.AssignedWarId == -1,
            "the march holds without detaching militia from its home region");
        c.Armies.Remove(guard);
        FrontManager.Balance(c, north);
        Check(spare.OrderProvinceId == 7 && spare.Route[^1] == 7,
            "the north cannot reverse a march committed to the southern front");
        for (int step = 0; step < 90 && spare.IsMoving; step++) MilitaryOperations.Tick(c);
        FrontManager.Balance(c, north);
        Check(spare.ProvinceId == 7 && !spare.IsMoving, "the southern guard stays after arrival");
        south.DefenderFront.Clear();
        south.DefenderFront.Add(6);
        FrontManager.Balance(c, north);
        Check(spare.OrderProvinceId == 2 && spare.IsMoving && c.Random.State == random,
            "a same-size change to a foreign front releases an obsolete posting");
    }

    [TestSuite("--posting-garrison-only", Phase = ArmySuitePhase.PreCampaign)]
    public static void Garrison()
    {
        var c = World();
        var guard = Unit(c, 2);
        var city = Unit(c, 3);
        var capital = Unit(c, 4);
        var spare = Unit(c, 5);
        var random = c.Random.State;
        ThreatPosture.Tick(c);
        Check(spare.OrderProvinceId == 2 && spare.Route.Count > 0 && !spare.DirectOrder,
            "a second border guard comes from the rear reserve");
        Check(guard.Route.Count == 0 && city.Route.Count == 0 && capital.Route.Count == 0,
            "an already covered border cannot keep emptying the capital or a major garrison");
        for (int step = 0; step < 90 && spare.IsMoving; step++) MilitaryOperations.Tick(c);
        Check(spare.ProvinceId == 2, "the reserve completed its posting");
        ArmyDisposition.Tick(c);
        ThreatPosture.Tick(c);
        Check(c.Armies.All(a => !a.IsMoving) && c.Random.State == random,
            "garrison and border reviews agree once all three posts are held");

        var empty = World();
        var only = Unit(empty, 4);
        ThreatPosture.Tick(empty);
        Check(only.OrderProvinceId == 2 && only.IsMoving,
            "an undefended threatened border still receives a guard");
        var manual = World();
        Unit(manual, 2);
        var held = Unit(manual, 3);
        Unit(manual, 4);
        manual.Defines.ArmyDispositionEnabled = false;
        ThreatPosture.Tick(manual);
        Check(held.OrderProvinceId == 2, "a disabled garrison system does not reserve posts");
    }

    [TestSuite("--posting-relief-only", Phase = ArmySuitePhase.PreCampaign)]
    public static void Relief()
    {
        var c = World();
        c.Defines.BaseStateSupplyThroughput = 1.2f;
        c.Defines.SupplyThroughputPerDivision = 1f;
        var column = new[] { Unit(c, 4), Unit(c, 4) };
        foreach (var a in column) a.SupplyCongestion = .6f;
        ArmyDisposition.Tick(c);
        Check(column.Count(a => a.Route.Count > 0) == 1 && column[0].OrderProvinceId == 3,
            "one departure restores depot capacity without evacuating both formations");

        var served = World();
        var hungry = Unit(served, 4);
        hungry.SupplySourceStateMapIndex = 1003;
        hungry.SupplyDistance = 1;
        hungry.SupplyLevel = .45f;
        ArmyDisposition.Tick(served);
        Check(hungry.OrderProvinceId == 5,
            "a region boundary alone cannot move a division off its current supplier");

        var recovering = World();
        var columnAtDepot = Unit(recovering, 4);
        columnAtDepot.SupplyLevel = .2f;
        columnAtDepot.SupplyDistance = 0;
        ArmyDisposition.Tick(recovering);
        Check(!columnAtDepot.IsMoving, "recovering stocks do not make an identical depot an improvement");

        var stranded = World();
        var isolated = Unit(stranded, 4);
        isolated.CutOff = true;
        isolated.SupplyLevel = .1f;
        ArmyDisposition.Tick(stranded);
        Check(!isolated.IsMoving && isolated.OrderProvinceId < 0, "a pocket is left to the breakout planner");
    }
}
