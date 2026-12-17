using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;

/// <summary>
/// "A shortage of everything" from the first week, while the world had almost everything to spare.
///
/// Two rules made it. The import ceiling multiplied a country's shortfall by WorldMarketAccess x
/// transport reach, and 2024 reach runs 0.45-0.72, so every country went looking for 36-58 % of
/// what it lacked and the exporters sat on the rest (SimBench --trade-why: 49 % sought, 530 of 900
/// units of oil unsold). And buyers were served largest first, so when a good was genuinely scarce
/// the giants emptied the pool and the islands got a quarter of their grain from the grey market.
/// ImportReachReference calibrates the ceiling (1.0 is the old rule); a short pool is now shared in
/// proportion to each buyer's weighted shortfall. Grain itself was made 15 % short of what the
/// world asks for; its calibration (Tools/WorldResources/calib.json) now covers it.
/// </summary>
static class MarketShortageTests
{
    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("market shortage: " + label);
        Console.WriteLine("PASS market shortage: " + label);
    }

    [TestSuite("--historical-market-budget-only", Order = 3209, IncludeInDefaultRun = false,
        Description = "Historical market receipts, customs and inflation use the same units as GDP")]
    public static void HistoricalMarketBudget()
    {
        static bool Near(float a, float b) => MathF.Abs(a - b) <= 1e-7f + MathF.Abs(b) * 1e-5f;
        try
        {
            foreach (var year in new[] { "1619", "1854" })
            {
                var c = ScenarioLibrary.Create(ScenarioLibrary.Find(year), 42);
                Check(ScenarioWorldCheck.AttachMap(c, out _), year + " attached");
                var importer = c.NationByTag("FRA");
                var exporter = c.NationByTag("RUS");
                var goods = CommodityCatalog.Snapshot;
                var share = c.Defines.MarketTreasuryTradeShare;
                foreach (var n in new[] { importer, exporter })
                {
                    n.OutputScale = .00625f;
                    n.TradePolicy = TradePolicy.Protectionism;
                    n.Gdp = n.OutputScale * 52f;
                    foreach (var quote in n.Market.Values) quote.Imports = quote.Exports = quote.Relieved = 0f;
                }
                var bought = importer.Market[goods.AllGoods[0]];
                bought.Price = 1f;
                bought.Imports = 2f;
                bought.Relieved = .5f;
                var sold = exporter.Market[goods.AllGoods[0]];
                sold.Price = 1f;
                sold.Exports = 2f;
                // Force the exporter through the sparse-quote path in the same settlement.
                exporter.Market.Remove(goods.AllGoods[^1]);
                void Settle() => MarketSystem.SettleNations(c, new[] { importer, exporter }, 0, 2,
                    NavalOperations.CommerceBatch.Inactive, goods);
                Settle();
                var cost = 2f * share * importer.OutputScale;
                var duties = MarketSystem.DutyOf(importer, bought) * share * importer.OutputScale;
                Check(Near(importer.WeeklyTradeBalance, -cost) && Near(exporter.WeeklyTradeBalance, cost) &&
                    duties > 0 && Near(importer.WeeklyTariffIncome, duties),
                    year + " packed imports, sparse exports and relieved duties use GDP units");
                var output = importer.Gdp / 52f;
                importer.WeeklyBalance = 0;
                var neutral = InflationCore.Target(c, importer, output, false, 0);
                importer.WeeklyBalance = BudgetCore.Amount(importer, BudgetCore.Find("trade"), output, false);
                Check(Near(importer.WeeklyBalance, -cost * .10f) &&
                    Near(InflationCore.Target(c, importer, output, false, 0) - neutral,
                        .10f * 2f * share * InflationCore.Weights.Deficit),
                    year + " deficit pressure follows the treasury's share of physical imports");
                // Customs and taxes each pay half the budget. Forgoing half of
                // duty on the 1.5 unrelieved units costs a quarter of revenue.
                importer.WeeklyTaxIncome = duties;
                var view = TradeTermsValue.Read(c, importer, exporter);
                Array.Clear(view.ImportsFromY);
                view.ImportsFromY[0] = 1.5f;
                view.BasePrice[0] = 1f;
                var terms = new TradeTerms { Renewal = true, CutA = .5f, CutB = .5f, Years = 5 };
                var why = new Breakdown();
                why.Begin("", "");
                TradeTermsValue.Value(view, terms, why);
                var loss = why.Entries.Where(e => e.Source == "Duty we forgo").Sum(e => e.Value);
                Check(Near(loss, -.25f * c.Defines.TradeValueDuty * TradeTermsCatalog.TermFactor(c.Defines, 5, cost: true)),
                    year + " AI weighs actual foregone duty against weekly revenue");
                importer.OutputScale *= 2f;
                MarketSystem.RevalueHistoricalTrade(c);
                MarketSystem.RevalueHistoricalTrade(c);
                Check(Near(importer.WeeklyTradeBalance, -cost * 2f) && Near(importer.WeeklyTariffIncome, duties * 2f),
                    year + " recalibration uses the original quotes exactly once");
                c.HistoricalEra = null;
                Settle();
                Check(Near(importer.WeeklyTradeBalance, -2f * share) && Near(exporter.WeeklyTradeBalance, 2f * share),
                    year + " ordinary non-continuous markets retain their original amounts");
            }
        }
        finally { ScenarioHistory.UseBase(); }
    }

    /// <summary>One market week of a fresh 2024 world, every buyer traced: what it lacked and what it went looking for.</summary>
    static (double Short, double Sought) FirstWeek(float reference)
    {
        var c = Campaign.CreateBootstrap(20240101);
        c.Defines.ImportReachReference = reference;
        var traces = new List<TradeNetwork.BuyerTrace>();
        var gate = new object();
        c.IsPaused = false;
        TradeNetwork.BuyerTraceSink = trace => { lock (gate) traces.Add(trace); };
        try { for (var day = 0; day < 8; day++) c.TickDay(); }
        finally { TradeNetwork.BuyerTraceSink = null; }
        return (traces.Sum(t => (double)t.Shortfall), traces.Sum(t => (double)t.Sought));
    }

    public static void Run()
    {
        CommittedRegionalEconomies();
        var (shortNow, soughtNow) = FirstWeek(0.50f);
        var (shortOld, soughtOld) = FirstWeek(1.0f);
        Check(shortNow > 0 && shortOld > 0, "the 2024 world has importers in its first week");
        Check(soughtNow / shortNow >= 0.85, $"countries go looking for what they lack ({soughtNow / shortNow:P0} of their shortfall)");
        Check(soughtOld / shortOld <= 0.65, $"the old ceiling is what starved them ({soughtOld / shortOld:P0}) - the define is the lever, so this test can fail");

        // A month on, grain is the good the world is closest to short of: the pool is shared, so
        // the small importers are not served last out of it.
        var world = Campaign.CreateBootstrap(20240101);
        world.IsPaused = false;
        for (var day = 0; day < 28; day++) world.TickDay();
        Check(CommodityCatalog.TryParse("Grain", out var grainGood), "grain is a good of the world");
        var grain = world.Nations.Where(n => n.Population > 0 && n.Market.TryGetValue(grainGood, out var q) && q.Demand > 0.01f)
            .Select(n => (n.Tag, n.Market[grainGood].Satisfaction)).ToList();
        var starving = grain.Count(g => g.Satisfaction < 0.65f);
        Check(starving <= grain.Count / 20, $"few countries get under two thirds of their grain ({starving} of {grain.Count})");
        foreach (var island in new[] { "BHS", "BRB", "ISL" })
        {
            var met = grain.FirstOrDefault(g => g.Tag == island);
            if (met.Tag is null) continue;
            Check(met.Satisfaction >= 0.85f, $"{island}, a small importer, is not served last out of a short pool ({met.Satisfaction:P0})");
        }
        var japanOil = world.Nations.First(n => n.Tag == "JPN").Market[Commodity.Oil].Satisfaction;
        Check(japanOil >= 0.95f, $"Japan, which imports its oil, gets it a month in ({japanOil:P0})");
    }

    private static void CommittedRegionalEconomies()
    {
        var c = new Campaign(2042);
        c.Defines.HeldRegionsWorkForHolder = true;
        c.Defines.HeldRegionSettleDays = 14;
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, 20L * 24);
        var holder = c.AddNation(new Nation { Tag = "HLD", MapIndex = 1 });
        var owner = c.AddNation(new Nation { Tag = "OWN", MapIndex = 2 });
        var firstHeld = new ScenarioState { MapIndex = 70, NationMapIndex = 2, HeldById = holder.Id };
        var home = new ScenarioState { MapIndex = 40, NationMapIndex = 1 };
        var recent = new ScenarioState { MapIndex = 20, NationMapIndex = 2, HeldById = holder.Id, HeldSinceDay = 16 };
        var secondHeld = new ScenarioState { MapIndex = 30, NationMapIndex = 2, HeldById = holder.Id };
        c.States.AddRange(new[] { firstHeld, home, recent, secondHeld });

        var administrations = HeldRegions.CommittedAdministrations(c);
        var actual = HeldRegions.FillEconomyOf(c, holder, new List<ScenarioState>(), refresh: false, administrations: administrations);
        Check(actual.SequenceEqual(new[] { home, firstHeld, secondHeld }) &&
              actual.SequenceEqual(HeldRegions.EconomyOf(c, holder, refresh: false)),
            "the market counts owned regions first and keeps original order for settled administrations");
        actual = HeldRegions.FillEconomyOf(c, owner, actual, refresh: false, administrations: administrations);
        Check(actual.SequenceEqual(new[] { recent }), "newly held regions stay in their owner's economy until administration settles");
        c.Defines.HeldRegionsWorkForHolder = false;
        administrations = HeldRegions.CommittedAdministrations(c);
        actual = HeldRegions.FillEconomyOf(c, owner, actual, refresh: false, administrations: administrations);
        Check(actual.SequenceEqual(new[] { firstHeld, recent, secondHeld }), "disabling occupation economics leaves all regions with their owner");
    }
}
