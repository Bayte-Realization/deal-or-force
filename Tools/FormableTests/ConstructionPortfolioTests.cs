using System;
using System.Linq;
using DealOrForce.Simulation;

internal static class ConstructionPortfolioTests
{
    [TestSuite("--construction-portfolio-only", Order = 3561, IncludeInDefaultRun = false,
        Description = "AI construction. Grain balances, supply hubs, regional queues and paid contractors.")]
    public static void Run()
    {
        ScenarioHistory.UseBase();
        GrainIsNotFood();
        OneRoadAtTheHub();
        ContractorCostsMoney();
        RejectedProjects();
    }

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new Exception("Construction portfolio: " + detail);
        Console.WriteLine("PASS Construction portfolio: " + detail);
    }

    private static (Campaign C, Nation N, ScenarioState Capital, ScenarioState Hub) Fixture()
    {
        var c = new Campaign(2095) { ScenarioId = "construction_portfolio" };
        var n = new Nation { Id = 0, MapIndex = 501, Tag = "FIS", Population = 28_000_000,
            Gdp = 100, GrossOutput = 144, Treasury = 60, Stability = .8f, EmployedShare = .25f,
            Productivity = 1f, Literacy = .95f, StandardOfLiving = .8f, ConstructionCapacity = 1 };
        c.Nations.Add(n);
        c.Nations.Add(new Nation { Id = 1, MapIndex = 502, Tag = "OTH", Population = 1_000_000, Gdp = 50 });
        ScenarioState Region(int index, int owner, int people) => new()
        {
            Id = "region_" + index, Name = "Region " + index, MapIndex = index, Population = people,
            NationMapIndex = owner, NationId = owner == 501 ? "FIS" : "OTH"
        };
        var capital = Region(3001, 501, 24_000_000);
        var hub = Region(3002, 501, 4_000_000);
        c.States.Add(capital);
        c.States.Add(hub);
        c.States.Add(Region(3003, 502, 1_000_000));
        c.AttachProvinceTopology(ProvinceTopology.Build(new ushort[] { 3001, 3001, 3002, 3003 },
            new ushort[] { 501, 501, 501, 502 }, 4, 1, _ => false));
        c.Defines.BuildingDepreciationPerYear = 0;
        return (c, n, capital, hub);
    }

    private static void GrainIsNotFood()
    {
        var (c, n, capital, hub) = Fixture();
        Check(CommodityCatalog.TryParse("Grain", out var grain), "the base catalogue defines grain");
        n.Market[grain] = new MarketQuote { Commodity = grain, Demand = 299, Production = 87, Satisfaction = .53f, Price = .03f };
        n.Market[Commodity.Food] = new MarketQuote { Commodity = Commodity.Food, Demand = 389, Production = 1705, Satisfaction = 1f, Price = .01f };
        capital.ResourceDeposits[Commodity.Food] = .993f;
        capital.Buildings[BuildingKind.Agriculture] = 28;
        var rng = c.Random.State;
        Check(ProductionChains.ShortageRelief(c, n, capital, BuildingKind.Agriculture, grain) < 0,
            "a farm on a food-only deposit uses more grain than it produces");
        Check(!AiBuilder.Choose(c, n, c.StatesOf(n), out _, out _),
            "the cabinet refuses to compound a grain deficit");
        n.StandardOfLiving = .4f;
        AiStatecraft.PlanConstruction(c, n);
        Check(c.Construction.Count == 0 && c.Random.State == rng,
            "low living standards alone cannot justify surplus food or consume randomness");
        hub.ResourceDeposits[grain] = 100f;
        Check(ProductionChains.ShortageRelief(c, n, hub, BuildingKind.Agriculture, grain) > 0 &&
            AiBuilder.Choose(c, n, c.StatesOf(n), out var kind, out var where) &&
            kind == BuildingKind.Agriculture && where == hub,
            "a productive grain deposit outranks a much larger city");
        AiStatecraft.PlanConstruction(c, n);
        Check(c.Construction.Count == 1 && c.Construction[0].StateMapIndex == hub.MapIndex &&
            c.Construction[0].Building == BuildingKind.Agriculture,
            "one planned farm answers one open shortage when workers are scarce");
    }

    private static void OneRoadAtTheHub()
    {
        var (c, n, capital, hub) = Fixture();
        c.Armies.Add(new Army { Id = 1, NationId = n.Id, SupplySourceStateMapIndex = 3003, SupplyCongestion = .1f });
        c.Armies.Add(new Army { Id = 2, NationId = n.Id, SupplySourceStateMapIndex = capital.MapIndex,
            SupplyCongestion = .2f, SupplyDistance = -1, CutOff = true });
        AiStatecraft.PlanConstruction(c, n);
        Check(c.Construction.Count == 0, "a foreign hub and a cut-off unit do not call for a domestic road");
        c.Armies.Add(new Army { Id = 3, NationId = n.Id, SupplySourceStateMapIndex = hub.MapIndex,
            SupplyDistance = 2, SupplyCongestion = .35f });
        AiStatecraft.PlanConstruction(c, n);
        AiStatecraft.PlanConstruction(c, n);
        Check(c.Construction.Count == 1 && c.Construction[0].Building == BuildingKind.Infrastructure &&
            c.Construction[0].StateMapIndex == hub.MapIndex,
            "the actual depot gets one road across repeated monthly reviews and multiple spending slots");
    }

    private static void ContractorCostsMoney()
    {
        var (c, n, capital, hub) = Fixture();
        foreach (var region in new[] { capital, hub })
            new QueueConstructionCommand { IssuerId = n.Id, StateMapIndex = region.MapIndex, Building = BuildingKind.Infrastructure }.Apply(c);
        Check(c.Construction.Count == ConstructionCost.WorkingSites(c, n), "both base sites are occupied");
        var cash = n.Treasury;
        var gdp = n.Gdp;
        AiStatecraft.PlanConstruction(c, n);
        var ordered = c.Construction.Single(p => p.Building == BuildingKind.CivilianIndustry);
        var cost = c.Construction.Sum(p => p.Cost);
        Check(ordered.Cost > 0 && ordered.Paid == 0 && n.Treasury == cash &&
            ordered.Cost == ConstructionCost.Of(c, n, c.StateByMapIndex(ordered.StateMapIndex), ordered.Building) &&
            ConstructionCost.CivilianIndustry(c, n) == 0, "contractor is a normal priced order, not a free building");
        for (var day = 0; day < 730 && c.Construction.Count > 0; day++) ConstructionSystem.Tick(c);
        Check(c.Construction.Count == 0 && ConstructionCost.CivilianIndustry(c, n) == 1 &&
            Math.Abs((cash - n.Treasury) - cost) < .005 && n.Gdp == gdp,
            "completion pays the real queue, with no one-off GDP grant");
    }

    private static void RejectedProjects()
    {
        var (c, n, _, hub) = Fixture();
        c.Armies.Add(new Army { Id = 1, NationId = n.Id, SupplySourceStateMapIndex = hub.MapIndex, SupplyCongestion = .4f });
        n.Treasury = 0;
        AiStatecraft.PlanConstruction(c, n);
        Check(c.Construction.Count == 0, "treasury and operating reserve are binding");
        n.Treasury = 60;
        c.Defines.AiMaxConcurrentProjects = 0;
        AiStatecraft.PlanConstruction(c, n);
        Check(c.Construction.Count == 0, "the zero project limit specified by a mod stays binding");
    }
}
