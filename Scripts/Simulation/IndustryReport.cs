// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

// Read-only presentation. The ministry saves a date and two outcomes. Neither
// today's lines nor a new estimate can identify the goods it saw on that day.
internal static class IndustryReport
{
    internal static string Decision(Nation n, string date) =>
        string.IsNullOrEmpty(date) ? Loc.Get("production.review.pending") :
        Loc.Format("production.review.date", date, Reason(n.IndustryCivilianNote), Reason(n.IndustryMilitaryNote));

    private static string Reason(string note) => Loc.Get(note switch
    {
        "line" => "production.review.line",
        "no_shortage" => "production.review.covered",
        "no_room" => "production.review.room",
        "no_capacity" => "production.review.empty",
        _ => "production.review.unknown"
    });

    internal static string Split(ProductionAllocation a, ProductionPool pool)
    {
        var shared = a.Free(pool);
        return Loc.Format("production.pool.split", shared, a.Capacity(pool) - shared);
    }

    internal static string Source(ProductionAllocation a, ProductionPool pool) =>
        pool == ProductionPool.Civilian
            ? Loc.Format("production.pool.civilian", a.CivilianFactories, a.RawCivilian, a.Converted)
            : Loc.Format("production.pool.military", a.MilitaryFactories, a.Military - a.ConvertedMilitary, a.ConvertedMilitary);

    // Keep the order and cutoff of the existing shortage list. Filter for
    // goods outside the programme before choosing three for the headline.
    internal static MarketQuote[] Shortages(Campaign c, Nation n)
    {
        if (c.ElapsedDays < c.Defines.EconomyTickDays || n.Market.Count == 0) return null;
        return HistoricalMarkets.Shortages(c, n, .985f)
            .OrderByDescending(q => (1f - q.Satisfaction) * CommodityCatalog.Get(q.Commodity).EssentialWeight)
            .ToArray();
    }

    internal static MarketQuote[] Outside(MarketQuote[] shortages) =>
        shortages?.Where(q => !ProductionProgramme.IsLineable(q.Commodity)).ToArray();

    private static string Name(Commodity good) => Loc.Get(CommodityCatalog.Get(good).Name);

    internal static string Supply(MarketQuote[] outside)
    {
        if (outside is null) return Loc.Get("production.market.pending");
        if (outside.Length == 0) return "";
        var parts = new List<string>(4);
        foreach (var q in outside.Take(3))
            parts.Add(Name(q.Commodity) + " " + q.Satisfaction.ToString("P0", Loc.Culture));
        if (outside.Length > 3) parts.Add("+" + (outside.Length - 3).ToString(Loc.Culture));
        return Loc.Format("production.market.outside", string.Join(" · ", parts));
    }

    internal static string Quote(MarketQuote q) =>
        Loc.Format("{0} · supplied {1:P0} · made {2:0.0}, wanted {3:0.0}, bought in {4:0.0}",
            Name(q.Commodity), q.Satisfaction, q.Made, q.Demand, q.Imports);

    private static string Estimate(Nation n, ProductionAllocation a, ProductionPool pool)
    {
        var choice = AiStatecraft.InspectIndustry(n, a, pool);
        if (choice.Good is not { } good) return Reason(choice.Note);
        if (choice.Units > 0) return Loc.Format("production.estimate.line", Name(good), choice.Units);
        return choice.Constraint is { } other
            ? Loc.Format("production.estimate.limit", Name(good), Name(other)) : Reason(choice.Note);
    }

    internal static string Details(Nation n, ProductionAllocation a, MarketQuote[] outside)
    {
        var lines = new List<string> { Loc.Get("production.pool.effect") };
        if (outside is null) return lines[0];
        lines.Add(Loc.Format("production.estimate.rule", AiStatecraft.IndustryLineThreshold, AiStatecraft.IndustryLineLimit));
        lines.Add(Loc.Format("production.estimate.current", Estimate(n, a, ProductionPool.Civilian),
            Estimate(n, a, ProductionPool.Military)));
        if (outside.Length > 0) AddSupplies(lines, outside);
        return string.Join("\n", lines);
    }

    private static void AddSupplies(List<string> lines, IEnumerable<MarketQuote> outside)
    {
        bool grain = false, mines = false;
        foreach (var q in outside)
        {
            lines.Add(Quote(q));
            grain |= string.Equals(CommodityCatalog.IdOf(q.Commodity), "Grain", StringComparison.OrdinalIgnoreCase);
            mines |= q.Commodity is Commodity.Coal or Commodity.Uranium;
        }
        if (grain) lines.Add(Loc.Get("production.market.grain"));
        if (mines) lines.Add(Loc.Get("production.market.extraction"));
    }
}
