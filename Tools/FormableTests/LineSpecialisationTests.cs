// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

internal static class LineSpecialisationTests
{
    const Commodity Target = Commodity.IndustrialMaterials;
    const ProductionPool Pool = ProductionPool.Civilian;

    static void Check(bool success, string label)
    {
        if (!success) throw new InvalidOperationException("line: " + label);
        Console.WriteLine("PASS line " + label);
    }

    static Campaign World(string era = null)
    {
        var c = new Campaign(563);
        if (era != null)
        {
            c.ScenarioMeta = new ScenarioMetadata { EraSet = EraSets.DefaultSetId, Era = era };
            c.ScenarioFlags = new HashSet<string> { ScenarioWorld.AuthoritativeProvinces };
            LateModernEra.Start(c);
        }
        c.Defines.OutletStockRelease = 1f;
        var n = c.AddNation(new Nation { Tag = "TST", MapIndex = 1, Population = 20_000_000,
            Gdp = 100, OutputScale = 1, ConvertedCivilianUnits = 0, Productivity = 1, EmployedShare = 1 }, true);
        var s = new ScenarioState { Id = "factory", MapIndex = 1, NationId = n.Tag, NationMapIndex = 1,
            Population = n.Population, StandardOfLiving = .1f, Urbanization = .90f };
        s.Buildings[BuildingKind.CivilianIndustry] = 1;
        s.Buildings[BuildingKind.ArmsIndustry] = 1;
        c.States.Add(s);
        c.InvalidateStateIndex();
        c.ConfigureSinglePlayer(n.Id);
        foreach (var g in CommodityCatalog.All)
            n.Market[g] = new MarketQuote { Commodity = g, Demand = 100, Production = 400, Stock = 400,
                Satisfaction = 1, Price = CommodityCatalog.Get(g).BasePrice };
        var q = n.Market[Target];
        q.Production = 5;
        q.Demand = 9;
        q.Stock = 0;
        q.Satisfaction = 5f / 9f;
        if (era != null) HistoricalMarkets.Apply(c.HistoricalEra, new[] {n}, 0, 1, CommodityCatalog.Snapshot);
        return c;
    }

    static void Order(Campaign c, params ProductionLine[] lines)
    {
        c.Commands.Enqueue(new SetProductionProgrammeCommand
        {
            IssuerId = c.Player.Id, ConvertedCivilianUnits = 0, Lines = new List<ProductionLine>(lines)
        });
        c.Commands.ApplyAll(c);
    }

    static void NoBenefit(string label, Action<Nation> prepare)
    {
        var c = World();
        var n = c.Player;
        prepare(n);
        var a = ProductionProgramme.Allocate(c, n);
        Check(AiStatecraft.InspectIndustry(n, a, Pool).Units == 0, label + " minister declines");
        Check(!ProductionChains.LinePlan.Worthwhile(new(c), n, Target, 5), label + " no extra output");
    }

    static void Guards()
    {
        NoBenefit("no workers", n => n.EmployedShare = 0);
        NoBenefit("legacy employment floor", n => n.EmployedShare = .25f);
        NoBenefit("no orders", n => n.Market[Target].Demand = 0);
        NoBenefit("imported", n => n.Market[Target].Imports = 4);
        NoBenefit("drawn only", n => n.Market[Target].Drawn = 5);
        NoBenefit("scarce coal", n => n.Market[Commodity.Coal].Satisfaction = .98f);
        NoBenefit("no power", n => n.Market[Commodity.Energy].Production = 0);
        NoBenefit("recipe method input", n =>
        {
            n.ActiveProductionMethods[BuildingCatalog.IdOf(BuildingKind.CivilianIndustry)] = "pm_civilian_mechanized";
            n.Market[Commodity.Machinery].Satisfaction = .98f;
        });
        NoBenefit("covered", n => n.Market[Target].Satisfaction = 1);
        NoBenefit("no waste", n => Others(n, q => q.Stock = 0));
        NoBenefit("export commitments", n => Others(n, q => q.Exports = 300));
    }

    static void Others(Nation n, Action<MarketQuote> edit)
    {
        foreach (var q in n.Market.Values)
            if (q.Commodity != Target) edit(q);
    }

    static void Minister()
    {
        var c = World();
        var n = c.Player;
        var before = CampaignFingerprint.Of(c);
        var report = AiStatecraft.InspectIndustry(n, ProductionProgramme.Allocate(c, n), Pool);
        Check(report is { Good: Target, Units: > 0 } && CampaignFingerprint.Of(c) == before, "read-only review");
        Check(n.ProductionLines.Count == 0, "no automatic start without delegation");
        new SetDelegationCommand { IssuerId = n.Id, Portfolio = Delegation.Industry, Delegated = true }.Apply(c);
        Check(n.IndustryCivilianNote == "line" && n.ProductionLines.Any(l => l.Good == Target), "delegate recorded decision");
        new SetDelegationCommand { IssuerId = n.Id, Portfolio = Delegation.Industry, Delegated = false }.Apply(c);
        Check(!Delegation.Holds(n, Delegation.Industry) && n.ProductionLines.Count > 0, "handback preserves order");
        Order(c, new ProductionLine { Good = Target, Units = 6 }, new ProductionLine { Good = Commodity.ConsumerGoods, Units = 3 });
        var a = ProductionProgramme.Allocate(c, n);
        Check(a.DeferSingle(Pool) is null && a.Fraction(Target, Pool) == .7f, "competing orders retain hard shares");
    }

    enum Plan { Plain, Half, Delegated, Blocked }

    static Campaign Produce(string era, Plan plan, bool native)
    {
        var c = World(era);
        if (plan == Plan.Blocked)
        {
            var power = c.Player.Market[Commodity.Energy];
            power.Stock = 0;
            power.Production = power.Demand;
        }
        if (plan == Plan.Delegated)
            new SetDelegationCommand { IssuerId = c.Player.Id, Portfolio = Delegation.Industry, Delegated = true }.Apply(c);
        if (plan is Plan.Half or Plan.Blocked) Order(c, new ProductionLine { Good = Target, Units = 5 });
        NativeKernelsLoader.EnableProductionStageDefault = native;
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours)).SetValue(c, c.Defines.EconomyTickDays * 24L);
        MarketSystem.Tick(c);
        return c;
    }

    static void Parity(Campaign a, Campaign b)
    {
        Check(CampaignFingerprint.Of(a) == CampaignFingerprint.Of(b), "managed/native fingerprint");
        foreach (var g in CommodityCatalog.All)
        {
            var q = a.Player.Market[g];
            var r = b.Player.Market[g];
            if ((q.Made, q.Demand, q.Satisfaction) != (r.Made, r.Demand, r.Satisfaction))
                throw new InvalidOperationException("native market mismatch " + g);
        }
        Check(a.States[0].RegionalOutputValue == b.States[0].RegionalOutputValue &&
            a.States[0].RegionalIntermediateBurn == b.States[0].RegionalIntermediateBurn, "managed/native regional accounts");
    }

    static double Value(Nation n) => n.Market.Values.Sum(q => (double)q.Made * CommodityCatalog.Get(q.Commodity).BasePrice);

    static void Review(string era, Campaign baseline, Campaign assigned)
    {
        var a = baseline.Player;
        var b = assigned.Player;
        var x = a.Market[Target];
        var y = b.Market[Target];
        Console.WriteLine(FormattableString.Invariant($"A/B {era ?? "modern"} target {x.Made:R} {y.Made:R} gross {a.GrossOutput:R} {b.GrossOutput:R} delivered {x.Satisfaction:R} {y.Satisfaction:R} base change {Value(b)-Value(a):F9}"));
        Check(y.Made > x.Made && y.Satisfaction > x.Satisfaction, "actual shortage output increases");
        Check(b.GrossOutput > a.GrossOutput, "realised sales increase");
        Check(Math.Abs(Value(a)-Value(b)) < .00001, "no extra raw value");
        foreach (var g in CommodityCatalog.All)
        {
            var old = a.Market[g];
            var q = b.Market[g];
            if (!Protected(q, old)) throw new InvalidOperationException("impaired market " + g);
        }
    }

    static bool Protected(MarketQuote q, MarketQuote other) =>
        (q.Stock, q.Imports, q.Exports, q.Price, q.Demand) ==
        (other.Stock, other.Imports, other.Exports, other.Price, other.Demand) &&
        q.Satisfaction >= other.Satisfaction;

    // The first experimental hard split sacrificed sales and lowered real
    // output in this economy. Protect deliveries even after the forecast changes.
    static Campaign Tight(bool assigned)
    {
        var c = World();
        var n = c.Player;
        c.Defines.OutletStockRelease = .75f;
        n.Population = c.States[0].Population = 60_000_000;
        c.States[0].Urbanization = .25f;
        c.States[0].StandardOfLiving = .60f;
        c.States[0].Buildings[BuildingKind.CivilianIndustry] = 2;
        foreach (var q in n.Market.Values)
        {
            q.Production = 100;
            q.Demand = 20;
            q.Stock = 0;
        }
        n.Market[Target].Production = 10;
        n.Market[Target].Demand = 26;
        n.Market[Target].Satisfaction = 10f/26;
        if (assigned) Order(c, new ProductionLine { Good = Target, Units = 10 });
        NativeKernelsLoader.EnableProductionStageDefault = false;
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours)).SetValue(c, c.Defines.EconomyTickDays * 24L);
        MarketSystem.Tick(c);
        return c;
    }

    static void ProtectSales()
    {
        var a = Tight(false).Player;
        var b = Tight(true).Player;
        Console.WriteLine(FormattableString.Invariant($"TIGHT gross {a.GrossOutput:R} {b.GrossOutput:R} target {a.Market[Target].Made:R} {b.Market[Target].Made:R}"));
        Check(b.GrossOutput >= a.GrossOutput, "no loss under multiple shortages");
        foreach (var g in CommodityCatalog.All)
            if (!Protected(b.Market[g], a.Market[g])) throw new InvalidOperationException("lost sales " + g);
    }

    static void Market(string era)
    {
        var basic = Produce(era, Plan.Plain, false);
        var manual = Produce(era, Plan.Half, false);
        var automatic = Produce(era, Plan.Delegated, false);
        var limited = Produce(era, Plan.Blocked, false);
        Review(era, basic, manual);
        Review(era, basic, automatic);
        Check(limited.Player.Market[Target].Made == basic.Player.Market[Target].Made, "energy shortage removes the premium");
        if (era != null)
        {
            CommodityCatalog.TryParse("AdvancedChips", out var chips);
            var q = automatic.Player.Market[chips];
            Check(q.Made == 0 && q.Demand == 0 && q.Stock == basic.Player.Market[chips].Stock, "unopened market untouched");
            Check(!ProductionChains.LinePlan.Worthwhile(new(automatic), automatic.Player, Commodity.Electronics, 5), "unopened line unavailable");
        }
        if (!NativeKernelsLoader.HasCapability(NativeKernelsLoader.CapProductionStage)) return;
        Parity(manual, Produce(era, Plan.Half, true));
        Parity(automatic, Produce(era, Plan.Delegated, true));
        Parity(limited, Produce(era, Plan.Blocked, true));
    }

    static void ReadHistoricalRules()
    {
        foreach (var file in new[] { "00_modern_history.json", "12_market_opening.json" })
        {
            string path = GameDataLoader.FindDataFile("scenarios", "_eras", EraSets.DefaultSetId, "content", "common", "eras", file);
            using var json = JsonDocument.Parse(File.ReadAllText(path), GameDataLoader.ForgivingJson);
            EraSets.Merge(json.RootElement);
        }
    }

    [TestSuite("--line-specialisation-only", IncludeInDefaultRun = false,
        Description = "Factory line scarcity, historical supply, paid conversion and evaluator parity")]
    public static void Run()
    {
        bool native = NativeKernelsLoader.EnableProductionStageDefault;
        try
        {
            ReadHistoricalRules();
            Guards();
            Minister();
            ProtectSales();
            Market(null);
            Market("confessional");
            Market("industrial");
        }
        finally
        {
            NativeKernelsLoader.EnableProductionStageDefault = native;
            EraSets.ResetCatalog();
        }
    }
}
