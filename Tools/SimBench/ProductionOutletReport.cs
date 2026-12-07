using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

/// <summary>
/// `--production [TAG ...]`: what the world's plants do with a covered home market, every 91 days.
///
/// The owner asked (7 December 2026) why a country with factories and a covered home market
/// seems to make nothing more. This report is the before and after of the answer, and it is a
/// measurement, not a smoke test: every figure is a sum over every country with a market.
///
///   util     plants' output against their rating, weighted by output at base price - the
///            factor ProductionChains.SupplyResponse applies, worked out on this week's quotes;
///   sold     the share of what was made that was used at home or exported (the rest was lost,
///            or, with the outlet rule, went into the country's stock);
///   lost     the share that went nowhere at all: not used, not exported, not stocked;
///   export   world exports a week, at base prices;
///   stock    goods held in national stocks, at base prices, and in weeks of home use;
///   price    the world's demand-weighted price against base prices;
///   short    the demand-weighted share of home needs not met;
///   treasury the sum of every treasury, and how many are below zero;
///   gdp      the world's GDP.
/// "mfg" repeats util and sold for the goods a production line can be opened for.
/// The tags named after the flag get one line each at the end: their own util, sold, export and stock.
/// </summary>
internal static class ProductionOutletReport
{
    private static readonly string[] Default = { "USA", "CHN", "DEU", "RUS", "IND", "BRA" };

    public static int Run(Campaign c, int days, string[] args)
    {
        var at = Array.IndexOf(args, "--production");
        var tags = new List<string>();
        for (var i = at + 1; i < args.Length && !args[i].StartsWith("--"); i++) tags.Add(args[i]);
        if (tags.Count == 0) tags.AddRange(Default);

        c.IsPaused = false;
        var samples = new List<Sample>();
        for (var day = 1; day <= days; day++)
        {
            c.TickDay();
            if (day % 91 == 0 || day == days)
            {
                var s = Measure(c, c.Nations);
                s.Day = day;
                samples.Add(s);
                Print("PROD", s);
            }
        }

        // The averages over the whole run: one number per measure for the before/after table.
        var mean = new Sample
        {
            Day = days,
            Util = samples.Average(s => s.Util), Sold = samples.Average(s => s.Sold), Lost = samples.Average(s => s.Lost),
            Export = samples.Average(s => s.Export), Stock = samples.Average(s => s.Stock),
            StockWeeks = samples.Average(s => s.StockWeeks), Price = samples.Average(s => s.Price),
            Short = samples.Average(s => s.Short), Treasury = samples.Average(s => s.Treasury),
            Negative = (int)Math.Round(samples.Average(s => s.Negative)), Gdp = samples.Average(s => s.Gdp),
            MfgUtil = samples.Average(s => s.MfgUtil), MfgSold = samples.Average(s => s.MfgSold)
        };
        Print("PROD_MEAN", mean);
        foreach (var tag in tags)
        {
            var nation = c.Nations.FirstOrDefault(n => n.Tag == tag && n.Population > 0);
            if (nation is null) continue;
            var s = Measure(c, new[] { nation });
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "PROD_NATION {0} util={1:0.000} sold={2:0.000} lost={3:0.000} export={4:0.0} stock={5:0.0} ({6:0.0} wk) treasury={7:0.0} gdp={8:0}",
                tag, s.Util, s.Sold, s.Lost, s.Export, s.Stock, s.StockWeeks, s.Treasury, s.Gdp));
        }
        return 0;
    }

    private sealed class Sample
    {
        public int Day;
        public double Util, Sold, Lost, Export, Stock, StockWeeks, Price, Short, Treasury, Gdp, MfgUtil, MfgSold;
        public int Negative;
    }

    private static void Print(string label, Sample s) => Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
        "{0} day={1} util={2:0.000} sold={3:0.000} lost={4:0.000} export={5:0.0} stock={6:0.0} ({7:0.00} wk) " +
        "price={8:0.000} short={9:0.0000} treasury={10:0.0} neg={11} gdp={12:0} | mfg util={13:0.000} sold={14:0.000}",
        label, s.Day, s.Util, s.Sold, s.Lost, s.Export, s.Stock, s.StockWeeks, s.Price, s.Short, s.Treasury, s.Negative,
        s.Gdp, s.MfgUtil, s.MfgSold));

    private static Sample Measure(Campaign c, IEnumerable<Nation> nations)
    {
        double made = 0, rated = 0, sold = 0, lost = 0, exports = 0, stock = 0, use = 0, priced = 0, based = 0,
            unmet = 0, wanted = 0, treasury = 0, gdp = 0, mfgMade = 0, mfgRated = 0, mfgSold = 0;
        var negative = 0;
        foreach (var nation in nations)
        {
            if (nation.Population <= 0 || nation.Market.Count == 0) continue;
            treasury += nation.Treasury;
            if (nation.Treasury < 0f) negative++;
            gdp += nation.Gdp;
            foreach (var (good, quote) in nation.Market)
            {
                var basePrice = CommodityCatalog.Get(good).BasePrice;
                if (basePrice <= 0f) continue;
                var factor = Math.Max(0.01f, ProductionChains.SupplyResponse(nation, quote, c.Defines));
                // What the plants made, without what came out of the stock this week.
                var made1 = Math.Max(0f, quote.Made) * basePrice;
                var used = Math.Min(Math.Max(0f, quote.Made),
                    Math.Max(0f, quote.Demand - quote.Imports - quote.Drawn) + Math.Max(0f, quote.Exports)) * basePrice;
                var stocked = ProductionOutlet.WillStock(c, quote) * basePrice;
                made += made1;
                rated += made1 / factor;
                sold += used;
                lost += Math.Max(0f, made1 - used - stocked);
                exports += Math.Max(0f, quote.Exports) * basePrice;
                stock += ProductionOutlet.Stock(nation, good) * basePrice;
                use += Math.Max(0f, quote.Demand) * basePrice;
                priced += Math.Max(0f, quote.Demand) * quote.Price;
                based += Math.Max(0f, quote.Demand) * basePrice;
                unmet += Math.Max(0f, quote.Demand) * (1f - Math.Clamp(quote.Satisfaction, 0f, 1f)) * basePrice;
                wanted += Math.Max(0f, quote.Demand) * basePrice;
                if (ProductionProgramme.IsLineable(good))
                {
                    mfgMade += made1;
                    mfgRated += made1 / factor;
                    mfgSold += used;
                }
            }
        }
        return new Sample
        {
            Util = rated > 0 ? made / rated : 0, Sold = made > 0 ? sold / made : 0, Lost = made > 0 ? lost / made : 0,
            Export = exports, Stock = stock, StockWeeks = use > 0 ? stock / use : 0,
            Price = based > 0 ? priced / based : 0, Short = wanted > 0 ? unmet / wanted : 0,
            Treasury = treasury, Negative = negative, Gdp = gdp,
            MfgUtil = mfgRated > 0 ? mfgMade / mfgRated : 0, MfgSold = mfgMade > 0 ? mfgSold / mfgMade : 0
        };
    }
}
