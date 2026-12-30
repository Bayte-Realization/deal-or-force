// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using DealOrForce.Simulation;

internal sealed class ConstructionDelegateTests
{
    private readonly bool _verify;
    private ConstructionDelegateTests(bool verify) => _verify = verify;
    private sealed record Table(Campaign World, Nation Investor, ScenarioState City, ScenarioState Centre);

    [TestSuite("--construction-delegate-only", IncludeInDefaultRun = false,
        Description = "Delegated peacetime construction, local hiring and scarce materials")]
    public static void Run() => new ConstructionDelegateTests(true).CheckOrders();

    internal static void Observe() => new ConstructionDelegateTests(false).CheckOrders();

    private void CheckOrders()
    {
        ScenarioHistory.UseBase();
        Hiring();
        Materials();
        Restrictions();
    }

    private void Hiring()
    {
        var ordinary = Fixture();
        Order(ordinary, "idle workers", "CivilianIndustry@3002");

        var tight = Fixture();
        tight.Centre.EmploymentTarget = 1;
        Order(tight, "no uncommitted workers", "none");

        var promised = Fixture();
        promised.Centre.EmploymentTarget = .999f;
        new QueueConstructionCommand
        {
            IssuerId = promised.Investor.Id, StateMapIndex = promised.Centre.MapIndex, Building = BuildingKind.Hospital
        }.Apply(promised.World);
        Order(promised, "workers already promised", "Hospital@3002");

        var first = Fixture();
        first.Centre.EmploymentTarget = 1;
        first.City.Buildings.Clear();
        first.Centre.Buildings.Clear();
        Order(first, "first domestic workshop", "CivilianIndustry@3001");
    }

    private void Materials()
    {
        var shortage = Fixture();
        shortage.Investor.EmployedShare = .25f;
        PowerCut(shortage);
        Order(shortage, "labour shortage and power cut", "PowerPlant@3002");

        var urgent = Fixture();
        urgent.Centre.EmploymentTarget = 1;
        PowerCut(urgent);
        Order(urgent, "power cut in fully employed country", "PowerPlant@3001");

        var poorReturn = FactoryBid(.01f);
        Order(poorReturn, "costly inputs and surplus abroad", "none");
        var alternative = FactoryBid(.01f);
        alternative.World.Nations[1].Market.Clear();
        Order(alternative, "choose power before the losing plant", "PowerPlant@3002");
        Order(FactoryBid(10f), "domestic sales pay for scarce inputs", "CivilianIndustry@3002");
        var fuel = Fixture();
        PowerCut(fuel);
        fuel.Investor.Market[Commodity.Coal] = new MarketQuote
        {
            Commodity = Commodity.Coal, Demand = .1f, Satisfaction = 0, Price = 100
        };
        Order(fuel, "coal bill exceeds available sales", "CleanEnergyPlant@3002");
    }

    private void Restrictions()
    {
        var treasury = Fixture();
        treasury.Investor.Treasury = 0;
        Order(treasury, "fiscal protection", "none");
        var legacy = Fixture();
        legacy.World.HouseholdStaffingEnabled = false;
        Order(legacy, "legacy workforce", "CivilianIndustry@3001");
        var war = Fixture();
        war.World.Wars.Add(new StrategicWar { Id = 812, AttackerId = 0, DefenderId = 1 });
        war.World.MarkWarsChanged();
        Order(war, "wartime priorities untouched", "CivilianIndustry@3001");
        Order(Fixture(false), "computer government unchanged", "CivilianIndustry@3001");
        var restricted = Fixture();
        restricted.World.Defines.HeldRegionsWorkForHolder = true;
        restricted.Centre.HeldById = 1;
        restricted.Centre.HeldSinceDay = -10000;
        PowerCut(restricted);
        Order(restricted, "no investment for an outside administrator", "PowerPlant@3001");
        try
        {
            using var rule = JsonDocument.Parse("""{"CivilianIndustry":{"enabled":false}}""");
            var problems = new List<string>();
            BuildingRules.Merge(rule.RootElement, problems);
            if (problems.Count != 0) throw new Exception(string.Join(", ", problems));
            Order(Fixture(), "unavailable in the scenario", "none");
        }
        finally { BuildingRules.ResetCatalog(); }
    }

    private static void PowerCut(Table t) =>
        t.Investor.Market[Commodity.Energy] = new MarketQuote
        {
            Commodity = Commodity.Energy, Demand = 20, Production = 1, Satisfaction = .05f, Price = 4
        };

    private static Table FactoryBid(float price)
    {
        var t = Fixture();
        PowerCut(t);
        t.Investor.Market[Commodity.Textiles] = new MarketQuote
        {
            Commodity = Commodity.Textiles, Demand = 10000, Production = 1000, Satisfaction = .1f, Price = price
        };
        t.World.Nations[1].Market[Commodity.Energy] = new MarketQuote
        {
            Commodity = Commodity.Energy, Demand = 10, Production = 100, Satisfaction = 1, Price = 4
        };
        return t;
    }

    private void Order(Table t, string name, string expected)
    {
        var (world, owner, _, _) = t;
        var random = world.Random.State;
        float cash = owner.Treasury;
        if (owner.IsHuman) Delegation.Tick(world, owner, scheduled: true);
        else AiStatecraft.PlanConstruction(world, owner);
        string actual = string.Join(",", world.Construction.Select(p => $"{BuildingCatalog.IdOf(p.Building)}@{p.StateMapIndex}"));
        if (actual == "") actual = "none";
        Console.WriteLine($"ORDER {name} => {actual}");
        if (random != world.Random.State || cash != owner.Treasury)
            throw new Exception("Planning took money or consumed randomness");
        if (_verify && expected != actual) throw new Exception(name + " expected " + expected);
    }

    private static Table Fixture(bool delegated = true)
    {
        var c = new Campaign(2095) { ScenarioId = "construction_delegate" };
        var n = new Nation
        {
            Id = 0, MapIndex = 501, Tag = "FIS", Population = 28_000_000, Gdp = 100, GrossOutput = 1,
            Treasury = 60, Stability = .8f, EmployedShare = 1, Productivity = 1, Literacy = .95f,
            StandardOfLiving = .8f, ConstructionCapacity = 1
        };
        c.Nations.Add(n);
        c.Nations.Add(new Nation { Id = 1, MapIndex = 502, Tag = "OTH", Population = 1_000_000, Gdp = 50 });
        var city = Centre(3001, 24_000_000, 1);
        var centre = Centre(3002, 4_000_000, .8f);
        c.States.Add(city);
        c.States.Add(centre);
        c.States.Add(new ScenarioState { Id = "rest", MapIndex = 3003, NationMapIndex = 502, NationId = "OTH", Population = 1_000_000 });
        c.AttachProvinceTopology(ProvinceTopology.Build(new ushort[] { 3001, 3001, 3002, 3003 },
            new ushort[] { 501, 501, 501, 502 }, 4, 1, _ => false));
        if (delegated)
        {
            c.ConfigureSinglePlayer(n.Id);
            Delegation.Set(n, Delegation.Construction, true);
        }
        return new Table(c, n, city, centre);
    }

    private static ScenarioState Centre(int id, int population, float target)
    {
        var s = new ScenarioState
        {
            Id = "centre_" + id, Name = "Centre " + id, MapIndex = id, NationMapIndex = 501,
            NationId = "FIS", Population = population, EmploymentTarget = target
        };
        s.Buildings[BuildingKind.CivilianIndustry] = 1;
        s.NonBuildingJobs = MathF.Max(0, HouseholdEconomy.Labour(s) * target - .072f);
        return s;
    }
}
