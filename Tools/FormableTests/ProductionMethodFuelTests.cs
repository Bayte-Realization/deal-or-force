using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

public static class ProductionMethodFuelTests
{
    private static void Require(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException("Fuel scales: " + reason);
        Console.WriteLine("PASS fuel scales: " + reason);
    }

    private static void Equal(string label, float actual, float expected) =>
        Require(MathF.Abs(actual - expected) < .0001f, $"{label} actual={actual} expected={expected}");

    private static Commodity Good(string id) =>
        CommodityCatalog.TryParse(id, out var good) ? good : throw new InvalidOperationException(id);

    private static void CheckVariableNuclearBill(Nation n, string power)
    {
        var fuel = Good("NuclearFuel");
        var plant = BuildingKind.PowerPlant;
        var isolated = new ScenarioState { Population = 100_000, Urbanization = 0 };
        float Observe(string method, int count)
        {
            if (method == "") n.ActiveProductionMethods.Clear();
            else n.ActiveProductionMethods[power] = method;
            isolated.Buildings[plant] = count;
            foreach (var q in n.Market.Values) q.Production = q.Demand = 0;
            ProductionChains.RunRegion(n, isolated, 1);
            return n.Market[fuel].Demand;
        }
        foreach (int levels in new[] { 1, 40 })
        {
            float normal = Observe("", levels);
            float upgrade = Observe("pm_power_clean_grid", levels);
            Require(normal > 0 && upgrade > normal, "the faster station still buys more fuel");
            Equal("fuel follows effective output once", upgrade, normal * ProductionMethods.EffectiveOutputFactor(n, plant));
            Equal("switching back restores the original order", Observe("", levels), normal);
        }
    }

    private static void CheckExtraOrders()
    {
        const BuildingKind kind = BuildingKind.CivilianIndustry;
        var id = BuildingCatalog.IdOf(kind);
        var n = new Nation { EmployedShare = 1f };
        foreach (var g in CommodityCatalog.All) n.Market[g] = new MarketQuote { Commodity = g };
        var power = n.Market[Commodity.Energy];
        var machines = n.Market[Commodity.Machinery];
        power.Price = 2f;
        machines.Price = 3f;
        machines.Stock = .025f;
        var site = new ScenarioState { NationMapIndex = n.MapIndex };
        var campaign = new Campaign(42);
        campaign.Defines.SecondaryIndustryEnabled = true;
        var regions = new[] { site };
        n.ActiveProductionMethods[id] = "pm_civilian_mechanized";
        void Produce(int count)
        {
            site.Buildings[kind] = count;
            foreach (var q in n.Market.Values) q.Production = q.Demand = 0f;
            ProductionChains.RunRegion(n, site, .75f);
            float bill = site.RegionalIntermediateBurn, energy = power.Demand, orders = machines.Demand;
            foreach (var q in n.Market.Values) q.Production = q.Demand = 0f;
            var allocation = ProductionProgramme.Allocate(regions, n);
            var factors = ProductionChains.PrepareRegions(n, campaign.Defines, secondary: true);
            ProductionChains.RunRegion(n, site, .75f, allocation, factors, campaign.Defines);
            ProductionChains.ApplyDemandScales(campaign, n, regions, .75f, allocation);
            Equal("same bill in the national pass", site.RegionalIntermediateBurn, bill);
            Equal("same power in the national pass", power.Demand, energy);
            Equal("same machines in the national pass", machines.Demand, orders);
        }

        foreach (float availability in new[] { 1f, 0f })
        {
            machines.Satisfaction = availability;
            Produce(0);
            float initial = site.RegionalIntermediateBurn;
            var inputs = new List<(Commodity Good, float Amount)>();
            ProductionChains.Marginal(n, site, kind, .75f, new(), inputs, new(), unfiltered: true);
            float estimate = ProductionChains.MarginalIntermediateBurn(n, site, kind, .75f);
            Produce(1);
            float bill = power.Demand * power.Price + machines.Demand * machines.Price;
            Equal("machines ordered once", machines.Demand, .75f * .14f);
            Equal("preview includes machines", inputs.Single(x => x.Good == Commodity.Machinery).Amount, machines.Demand);
            Equal("preview includes power", inputs.Single(x => x.Good == Commodity.Energy).Amount, power.Demand);
            Equal("both input costs booked once", site.RegionalIntermediateBurn - initial, bill);
            Equal("same bill in ROI", estimate, bill);
            Equal("a quote does not draw from inventory", machines.Stock, .025f);
        }
        site.CivilianLevelSize = .125f;
        Produce(1);
        Equal("workshop machine order", machines.Demand, .75f * .14f * .125f);
        Equal("workshop bill", site.RegionalIntermediateBurn, machines.Demand * machines.Price + power.Demand * power.Price);

        machines.Price = power.Price = 0f;
        Produce(1);
        Equal("missing prices cannot create a charge", site.RegionalIntermediateBurn, 0f);
        power.Price = 2f;

        var errors = new List<string>();
        try
        {
            site.CivilianLevelSize = 0f;
            site.Population = 1_000_000;
            n.ActiveProductionMethods[id] = "lab_efficient";
            ProductionChains.Merge("""
                {"lab_efficient":{"kind":"production_method","building":"CivilianIndustry","energy_multiplier":0.5},
                 "energy_household":{"good":"Energy","demand":{"population":0.3,"CivilianIndustry":0.02}}}
                """, errors);
            Produce(1);
            Equal("cost reduction cannot consume household power", power.Demand, .3f);
            Equal("the energy saving is capped at this factory's bill", site.RegionalIntermediateBurn, 0f);
            ProductionChains.Merge("""{"energy_household":{"good":"Energy","demand":{"population":0.3}}}""", errors);
            Produce(1);
            Equal("no factory input, no credit", power.Demand, .3f);
            ProductionChains.Merge("""{"energy_household":{"good":"Energy","demand":{"population":0.3,"CivilianIndustry":1.0}}}""", errors);
            Produce(0);
            float price = ProductionChains.MarginalIntermediateBurn(n, site, kind, .75f);
            Produce(1);
            float net = .75f * (1f - .814f * .5f);
            Equal("negative adjustment leaves positive purchases", power.Demand, .3f + net);
            Equal("negative adjustment in the real bill", site.RegionalIntermediateBurn, net * power.Price);
            Equal("negative adjustment in ROI", price, net * power.Price);
            Require(errors.Count == 0, "input discounts loaded");
        }
        finally { ProductionChains.ResetCatalog(); }
    }

    [TestSuite("--method-fuel", Order = 4151, Description = "Production method fuel bills, previews, overrides and reload")]
    public static void Run()
    {
        ProductionChains.ResetCatalog();
        var n = new Nation { Id = 1, Tag = "LAB", MapIndex = 1 };
        foreach (var good in CommodityCatalog.All)
            n.Market[good] = new MarketQuote { Commodity = good };
        const BuildingKind plant = BuildingKind.PowerPlant;
        var power = BuildingCatalog.IdOf(plant);
        var state = new ScenarioState { Population = 2000000, Urbanization = .25f };
        var makes = new List<(Commodity Good, float Amount)>();
        var uses = new List<(Commodity Good, float Amount)>();
        var needs = new List<Commodity>();
        foreach (var q in n.Market.Values)
        {
            q.Satisfaction = 1f;
            q.Price = q.Commodity == Commodity.Coal ? 1f : 0f;
        }
        n.EmployedShare = 1;
        n.ActiveProductionMethods.Clear();
        void Check(string method, int count, float load, float ratio)
        {
            if (method != "") n.ActiveProductionMethods[power] = method;
            else n.ActiveProductionMethods.Clear();
            state.Buildings[plant] = count;
            state.Buildings[BuildingKind.CivilianIndustry] = 1;
            foreach (var q in n.Market.Values) q.Production = q.Demand = 0;
            float multiplier = ProductionMethods.EffectiveOutputFactor(n, plant);
            float Cost(int k) => load * EconomyValueAdded.EffectiveBuildingUnits(state, plant, k) * multiplier * ratio;
            var label = $"{method} units={count} bill={load}";
            ProductionChains.RunRegion(n, state, 1);
            var total = Cost(count) + 1.302f;
            Equal(label + " separate civilian demand", n.Market[Commodity.Coal].Demand, total);
            Equal(label + " regional intermediate bill", state.RegionalIntermediateBurn, total);
            ProductionChains.Marginal(n, state, plant, 1f, makes, uses, needs, unfiltered: true);
            Equal(label + " building preview", uses.Where(x => x.Good == Commodity.Coal).Sum(x => x.Amount), Cost(count + 1) - Cost(count));
            Equal(label + " construction ROI", ProductionChains.MarginalIntermediateBurn(n, state, plant, 1), Cost(count + 1) - Cost(count));
        }
        Check("", 1, 1.75f, 1f);
        Check("pm_power_gas_turbine", 1, 1.75f, .45f);
        Check("pm_power_clean_grid", 1, 1.75f, .15f);
        n.Market[Good("Copper")].Satisfaction = .4f;
        Check("pm_power_clean_grid", 1, 1.75f, .15f);
        n.Market[Good("Copper")].Satisfaction = 1f;
        Check("pm_power_clean_grid", 40, 1.75f, .15f);
        CheckVariableNuclearBill(n, power);
        CheckExtraOrders();
        var errors = new List<string>();
        try
        {
            ProductionChains.Merge("""{"coal_mining":{"good":"Coal", "demand":{"PowerPlant":2.5, "CivilianIndustry":1.302}}}""", errors);
            Check("pm_power_clean_grid", 1, 2.5f, .15f);
            ProductionChains.Merge("""{"coal_mining":{"good":"Coal", "demand":{"CivilianIndustry":1.302}}}""", errors);
            Check("pm_power_clean_grid", 1, 0f, .15f);
            ProductionChains.Merge("""{"test_solid":{"good":"Coal", "demand":{"PowerPlant*population":1.25}}}""", errors);
            Check("pm_power_gas_turbine", 1, 2.5f, .45f);
            Equal("parsed catalogue", errors.Count, 0f);
        }
        finally { ProductionChains.ResetCatalog(); }
        Check("pm_power_gas_turbine", 1, 1.75f, .45f);
        var old = NativeKernelsLoader.EnableProductionStageDefault;
        try
        {
            NativeKernelsLoader.EnableProductionStageDefault = false;
            ExerciseMarket();
        }
        finally
        {
            ProductionChains.ResetCatalog();
            NativeKernelsLoader.EnableProductionStageDefault = old;
        }
    }

    // Demand for uranium and lithium is independent of the method's fuel
    // scales. These bills measure the effective slots used in the real market,
    // including the labour and diminishing-return factors.
    private static float[] ExerciseMarket()
    {
        var c = Campaign.CreateBootstrap(42);
        var n = c.NationByTag("DEU");
        var states = c.StatesOf(n);
        foreach (var s in states) s.Buildings.Clear();
        var site = states.First(s => !LakeRegions.IsWaterState(s));
        site.Buildings[BuildingKind.PowerPlant] = 40;
        site.Buildings[BuildingKind.CivilianIndustry] = 2;
        n.ActiveProductionMethods.Clear();
        n.ActiveProductionMethods["PowerPlant"] = "pm_power_clean_grid";
        n.ActiveProductionMethods["CivilianIndustry"] = "pm_civilian_mechanized";
        c.Defines.SecondaryIndustryEnabled = true;
        var samples = new List<float>();
        float Demand(Commodity g) => n.Market[g].Demand;
        void Measure(string phase, float rate)
        {
            MarketSystem.Prime(c);
            float uranium = c.Defines.SecondaryIndustryEnabled ? .125f : .11f;
            float power = (Demand(Commodity.Uranium) - .0105f * Demand(Commodity.Food)) / uranium;
            float civil = Demand(Good("Lithium")) / .04025f;
            Require(power > 0 && civil > 0, "both industries operate during " + phase);
            Equal(phase + " coal", Demand(Commodity.Coal), 1.302f * civil + rate * power * .15f);
            Equal(phase + " gas", Demand(Commodity.NaturalGas), .175f * Demand(Commodity.Food)
                + .216f * civil + .836f * power * .35f);
            samples.Add(site.RegionalIntermediateBurn);
            foreach (var good in CommodityCatalog.All)
            {
                samples.Add(n.Market[good].Production);
                samples.Add(n.Market[good].Demand);
            }
        }
        Measure("initial catalogue", 1.75f);
        var errors = new List<string>();
        ProductionChains.Merge("""{"probe":{"good":"Coal","demand":{"PowerPlant":0.5},"secondary_industry":true}}""", errors);
        Measure("added input", 2.25f);
        c.Defines.SecondaryIndustryEnabled = false;
        Measure("closed secondary industry", 1.75f);
        c.Defines.SecondaryIndustryEnabled = true;
        Measure("reopened secondary industry", 2.25f);
        ProductionChains.Merge("""{"probe":{"remove":true}}""", errors);
        Measure("removed input", 1.75f);
        ProductionChains.Merge("""{"probe":{"good":"Coal","demand":{"PowerPlant":0.75}}}""", errors);
        Measure("reloaded input", 2.5f);
        ProductionChains.Merge("""{"lab_efficient":{"kind":"production_method","building":"CivilianIndustry","energy_multiplier":0.5}}""", errors);
        n.ActiveProductionMethods["CivilianIndustry"] = "lab_efficient";
        Measure("power saving", 2.5f);
        n.ActiveProductionMethods["CivilianIndustry"] = "pm_civilian_mechanized";
        ProductionChains.ResetCatalog();
        Measure("restored catalogue", 1.75f);
        Require(errors.Count == 0, "all input overrides parsed");
        return samples.ToArray();
    }

    [TestSuite("--method-fuel-native", Order = 4152, IncludeInDefaultRun = false,
        Description = "Compare native production and managed fuel orders through a catalogue reload")]
    public static void Native()
    {
        var old = NativeKernelsLoader.EnableProductionStageDefault;
        try
        {
            Require(NativeKernelsLoader.HasCapability(NativeKernelsLoader.CapProductionStage),
                "native production stage is available");
            ProductionChains.ResetCatalog();
            NativeKernelsLoader.EnableProductionStageDefault = false;
            var managed = ExerciseMarket();
            NativeKernelsLoader.EnableProductionStageDefault = true;
            var native = ExerciseMarket();
            Require(managed.SequenceEqual(native), "production, demand and intermediate bills match");
        }
        finally
        {
            ProductionChains.ResetCatalog();
            NativeKernelsLoader.EnableProductionStageDefault = old;
        }
    }
}
