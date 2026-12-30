// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using DealOrForce.Simulation;

internal static class IndustryReportTests
{
    [TestSuite("--industry-report-only", IncludeInDefaultRun = false,
        Description = "Shared production, dated reports, live line estimates and off-programme shortages")]
    public static void Run()
    {
        var language = Loc.Language;
        try
        {
            Loc.Language = "english";
            ProductionProgramme.ResetCatalog();
            Pools();
            Estimate();
            History();
            StockIsNotOutput();
            Supplies();
            Console.WriteLine("PASS industry report");
        }
        finally
        {
            ProductionProgramme.ResetCatalog();
            Loc.Language = language;
        }
    }

    private static Campaign Fixture(out Nation n)
    {
        var c = new Campaign(93);
        n = c.AddNation(new Nation { Tag = "AAA", MapIndex = 1, Population = 100000, ConvertedCivilianUnits = 142 }, true);
        var state = new ScenarioState { Id = "factory", MapIndex = 1, NationId = n.Tag, NationMapIndex = 1, Population = n.Population };
        state.Buildings[BuildingKind.CivilianIndustry] = 60;
        c.States.Add(state);
        c.InvalidateStateIndex();
        return c;
    }

    private static void Pools()
    {
        var c = Fixture(out var n);
        var a = ProductionProgramme.Allocate(c, n);
        Check((a.RawCivilian, a.Converted, a.ConvertedMilitary) == (600, 142, 49), "conversion rounds down");
        Check((a.Civilian, a.Military) == (458, 49), "both totals");
        Check(IndustryReport.Split(a, ProductionPool.Civilian) == "458 shared · 0 on priority lines", "all shared");
        Check(IndustryReport.Split(a, ProductionPool.Military) == "49 shared · 0 on priority lines", "all converted");
        n.ProductionLines.Add(new ProductionLine { Good = Commodity.ConsumerGoods, Units = 18 });
        a = ProductionProgramme.Allocate(c, n);
        Check(IndustryReport.Split(a, ProductionPool.Civilian) == "440 shared · 18 on priority lines", "partly assigned");
        Check(a.Fraction(Commodity.ConsumerGoods, ProductionPool.Civilian) == 1f, "first line keeps its own share");
        Check(a.Fraction(Commodity.Machinery, ProductionPool.Civilian) < 1f, "other shares shrink");
        n.ProductionLines[0].Units = 1000;
        a = ProductionProgramme.Allocate(c, n);
        Check(IndustryReport.Split(a, ProductionPool.Civilian) == "0 shared · 458 on priority lines", "effective allocation only");
    }

    private static MarketQuote Quote(Commodity good, float supply) => new()
    {
        Commodity = good, Production = 100 * supply, Demand = 100, Satisfaction = supply, Price = 1
    };

    private static void Estimate()
    {
        var c = Fixture(out var n);
        var a = ProductionProgramme.Allocate(c, n);
        const ProductionPool pool = ProductionPool.Civilian;
        // A paying factory pool has supplies and surplus output from other recipes.
        foreach (var good in CommodityCatalog.All)
            n.Market[good] = new MarketQuote { Commodity = good, Production = 100f, Demand = 20f, Stock = 80f, Satisfaction = 1f, Price = 1f };
        n.Market[Commodity.Arms] = Quote(Commodity.Arms, .50f);
        var arms = AiStatecraft.InspectIndustry(n, a, ProductionPool.Military);
        var urgent = AiStatecraft.PriorityLine(n, a, a, ProductionPool.Military, true, out var military);
        Check(urgent is not null && (urgent.Good, urgent.Units, military) == (arms.Good, arms.Units, arms.Note),
            "military urgency preserves the within-pool ranking");
        n.Market[Commodity.Arms] = new MarketQuote { Commodity = Commodity.Arms, Production = 100, Demand = 20, Satisfaction = 1, Stock = 80 };
        n.Market[Commodity.ConsumerGoods] = Quote(Commodity.ConsumerGoods, .98f);
        Check(AiStatecraft.InspectIndustry(n, a, pool).Note == "no_shortage", "market shortage too small for a line");
        n.Market[Commodity.ConsumerGoods] = Quote(Commodity.ConsumerGoods, .60f);
        var first = AiStatecraft.InspectIndustry(n, a, pool);
        Check(first is { Note: "line", Good: Commodity.ConsumerGoods, Units: 274 }, "whole units and pool ceiling");
        n.Market[Commodity.Machinery] = new MarketQuote
        {
            Commodity = Commodity.Machinery, Production = 105, Demand = 80, Exports = 20, Satisfaction = 1
        };
        var blocked = AiStatecraft.InspectIndustry(n, a, pool);
        Check(blocked is { Note: "no_room", Constraint: Commodity.Machinery }, "exports and margin can bind");
        var plan = AiStatecraft.PriorityLine(n, a, a, pool, false, out var note);
        Check(plan is null && note == blocked.Note, "minister and estimate agree");
        n.ConvertedCivilianUnits = 599;
        a = ProductionProgramme.Allocate(c, n);
        Check(AiStatecraft.InspectIndustry(n, a, pool) is { Note: "no_room", Constraint: null }, "one unit cannot be divided");
        n.ConvertedCivilianUnits = 600;
        a = ProductionProgramme.Allocate(c, n);
        Check(AiStatecraft.InspectIndustry(n, a, pool).Note == "no_capacity", "fully converted");
    }

    private static void History()
    {
        var c = Fixture(out var n);
        n.IndustryCivilianNote = "line";
        n.IndustryMilitaryNote = "no_room";
        var old = IndustryReport.Decision(n, "15 Apr");
        n.ProductionLines.Add(new ProductionLine { Good = Commodity.Arms, Units = 2 });
        Check(old == IndustryReport.Decision(n, "15 Apr") && old.Contains("15 Apr"), "manual edit does not rename a past decision");
        Check(IndustryReport.Shortages(c, n) is null && IndustryReport.Supply(null).Length > 0, "market pending");
        Check(IndustryReport.Decision(n, "") == Loc.Get("production.review.pending"), "missing review date");
    }

    private static void StockIsNotOutput()
    {
        var q = Quote(Commodity.Arms, .75f);
        q.Drawn = 12f;
        var actual = IndustryReport.Quote(q);
        var sameOutput = Quote(Commodity.Arms, .75f);
        sameOutput.Production = 63f;
        Check(actual == IndustryReport.Quote(sameOutput), "stock helps supply without counting as new output");
    }

    private static void Supplies()
    {
        var c = Fixture(out var n);
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours)).SetValue(c, c.Defines.EconomyTickDays * 24L);
        Check(CommodityCatalog.TryParse("Grain", out var grain), "data-defined grain");
        foreach (var good in new[] { grain, Commodity.Coal, Commodity.Uranium })
            n.Market[good] = Quote(good, .85f);
        foreach (var good in new[] { Commodity.ConsumerGoods, Commodity.Machinery, Commodity.IndustrialMaterials })
            n.Market[good] = Quote(good, .15f);
        var a = ProductionProgramme.Allocate(c, n);
        var before = CampaignFingerprint.Of(c);
        var outside = IndustryReport.Outside(IndustryReport.Shortages(c, n));
        Check(outside.Length == 3 && outside.Any(q => q.Commodity == grain), "filter before taking three");
        var summary = IndustryReport.Supply(outside);
        Check(summary.Contains("Grain") && summary.Contains("Uranium") && summary.Contains("Coal"), "three resources");
        Languages(n, a, outside);
        Check(before == CampaignFingerprint.Of(c) && n.IndustryMonthDay == -1, "read-only review");
        ProductionProgramme.Merge("""{"lines":{"Grain":{"pool":"civilian"}}}""");
        var revised = IndustryReport.Outside(IndustryReport.Shortages(c, n));
        Check(revised.Length == 2 && revised.All(q => q.Commodity != grain), "mod can move grain onto a line");
    }

    private static void Languages(Nation n, ProductionAllocation a, MarketQuote[] outside)
    {
        foreach (var language in new[] { "english", "russian", "french", "german", "spanish", "italian",
            "portuguese", "turkish", "hindi", "chinese_simplified", "chinese_traditional", "cantonese" })
        {
            Loc.Language = language;
            var text = IndustryReport.Details(n, a, outside) + IndustryReport.Decision(n, "15") +
                IndustryReport.Split(a, ProductionPool.Civilian) + IndustryReport.Source(a, ProductionPool.Military);
            Check(!text.Contains("production.") && !text.Contains('{'), "rendered report " + language);
            Check(text.Contains(Loc.Get("production.market.grain")), "grain advice " + language);
        }
        Loc.Language = "english";
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new InvalidOperationException("Industry report " + label);
    }
}
