using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    /// <summary>Allow recovery output and the paired intermediate bills when markets are open.</summary>
    public bool SecondaryIndustryEnabled { get; set; }

    /// <summary>
    /// The outlet rule (ProductionOutlet): a plant whose home market is covered keeps working
    /// while what it makes still pays and has somewhere to go - abroad, or into the country's
    /// stock - instead of idling and losing what nobody took. False runs the old price response
    /// alone and keeps no stocks.
    /// </summary>
    public bool OutletEnabled { get; set; } = true;

    /// <summary>The stock a country keeps of a good, in weeks of its own home use.</summary>
    public float OutletStockWeeks { get; set; } = 4f;

    /// <summary>The share of a stock lost each week to storage, spoilage and obsolescence.</summary>
    public float OutletStockSpoilage { get; set; } = 0.02f;

    /// <summary>The share of what the plants and the imports left short in a week that the stock covers.</summary>
    public float OutletStockRelease { get; set; } = 0.75f;

    /// <summary>
    /// The share of a good's base price its inputs cost when they are at their own base prices:
    /// what a unit must sell for before it pays. 0.6 leaves forty per cent of a good's value to
    /// the plant that makes it.
    /// </summary>
    public float OutletInputShare { get; set; } = 0.6f;

    /// <summary>
    /// The margin - the price less what the inputs cost, over the price - from which a plant keeps
    /// working at its rating while its output has an outlet. Below it the plant follows the price
    /// down as it always did (SupplyResponseMinimum), and that is the only way it stops.
    /// </summary>
    public float OutletMinimumMargin { get; set; } = 0.10f;

    /// <summary>The output, against its rating, a paying plant with an outlet is held at.</summary>
    public float OutletKeepWorking { get; set; } = 1.0f;

    /// <summary>
    /// The share of what an importer pays that never reaches the exporter: freight, duty and the
    /// importer's markup. What is left is the export price the plant compares with the home price.
    /// </summary>
    public float OutletExportCost { get; set; } = 0.15f;

    /// <summary>Goods that cannot be kept: comma-separated IDs. Electricity is most of Energy.</summary>
    public string OutletUnstorableGoods { get; set; } = "Energy";
}

public sealed partial class MarketQuote
{
    /// <summary>What the country holds of the good in its stock (ProductionOutlet).</summary>
    public float Stock;

    /// <summary>What last week's unsold output put into the stock.</summary>
    public float Stocked;

    /// <summary>
    /// What the stock gave towards this week's home shortfall. Part of <see cref="Production"/>
    /// for the week - it is supply the country has, and meets what the imports left short - and not
    /// part of what its plants made (<see cref="Made"/>), nor of its output and income.
    /// </summary>
    public float Drawn;

    /// <summary>
    /// The plants' output against their rating this week, set by the outlet rule; 0 until it has
    /// run, when the old price response is used.
    /// </summary>
    public float Outlet;

    /// <summary>What the country's plants made this week, without what came out of the stock.</summary>
    public float Made => Production - Drawn;
}

/// <summary>Why a good's plants run as they do this week (ProductionOutlet.Why).</summary>
public enum OutletReason
{
    /// <summary>Nothing of it is made here.</summary>
    None,
    /// <summary>The home market takes everything made.</summary>
    Home,
    /// <summary>More is wanted abroad than is offered, and it pays: the plants keep working for export.</summary>
    Export,
    /// <summary>The home market is covered and it pays: the surplus goes into the stock.</summary>
    Stock,
    /// <summary>The price no longer covers what the inputs cost: the plants follow it down.</summary>
    NoMargin,
    /// <summary>The stock is full and nobody abroad wants more: the plants make only what sells.</summary>
    StockFull
}

/// <summary>
/// What a country's plants do once the home market is covered - the same rule for every country,
/// whoever runs it: the computer, a player, or a player's industry ministry.
///
/// The owner asked (7 December 2026) why a country with factories and a covered home market
/// seemed to make nothing more for export or for a stock. What the week did until now:
///
///   - a plant's output followed its own country's price, (price / base) ^ 0.5 between 0.5 and
///     1.15 of its rating (ProductionChains.SupplyResponse). A covered home market does not lower
///     that price - local scarcity bottoms out at one - so the plant idled only as the WORLD's
///     price fell, when sellers everywhere offered more than buyers wanted;
///   - whatever was made and neither used at home nor exported was simply lost: it was not sold,
///     so it was not in GDP, and there was nowhere to keep it. SimBench 730 days, seeds 20260830
///     and 7: a sixth of everything the world made (0.168 and 0.165 of it at base prices);
///   - the production screen showed units no line had claimed as "free", and a ministry that
///     opened no line - correctly, a line only takes capacity from the other goods of its pool -
///     said "nothing is short". Factories that were working looked idle.
///
/// The rule now, good by good, once a market week:
///
///   1. STOCK. What was made last week and found no use at home or abroad goes into the
///      country's stock, up to <see cref="Defines.OutletStockWeeks"/> of home use; a stock loses
///      <see cref="Defines.OutletStockSpoilage"/> a week. When the plants and the imports fall
///      short of home demand, the stock covers <see cref="Defines.OutletStockRelease"/> of the gap:
///      a reserve, drawn after the week's trade, so it takes no sale from anybody's exporters.
///   2. MARGIN. A unit pays while the better of the home price and the export price - what the
///      world's importers pay, less <see cref="Defines.OutletExportCost"/> - is above what its
///      inputs cost (<see cref="Defines.OutletInputShare"/> of the base price, at the inputs' own
///      prices) by <see cref="Defines.OutletMinimumMargin"/>.
///   3. OUTLET. Where the country's own plants already cover its home market, a plant that pays
///      is held at <see cref="Defines.OutletKeepWorking"/> of its rating at least while the world
///      wants more than it is offered: the extra goes abroad. Otherwise it follows the price as
///      before, and what the home market leaves goes into the stock while it has room. It never
///      makes less than the old rule did: the price response is a floor, not a target. An
///      importer is not lifted: it would make at home what it buys abroad, and the world's
///      exporters would lose the sale. Nor is anything made on purpose for the stock: it was
///      offered to the world too, and lowered every price.
///
/// Prices are protected by the same rule: extra output raises the world's offer, which lowers the
/// world's price, which lowers the margin - a glut ends the extra by itself - and a stock only
/// ever fills its own weeks. Every knob is a define (common/defines/04_country.json).
///
/// Measured (SimBench 730 --production, seeds 20260830 / 7, means of eight readings, before ->
/// after): output lost 0.168 -> 0.146 / 0.165 -> 0.138; stocks 0 -> 1.3 / 1.2 weeks of home use;
/// plant utilisation 0.935 -> 0.931 / 0.940 -> 0.941; exports 412.8 -> 404.0 / 385.3 -> 379.2;
/// price index 0.941 -> 0.929 / 0.960 -> 0.960; shortage 0.0266 -> 0.0252 / 0.0335 -> 0.0337;
/// treasuries 4617 -> 4678 / 4420 -> 4304; GDP 123060 -> 122553 / 120233 -> 118994. A perturbation
/// of the supply elasticity (0.5 -> 0.501) moves world GDP 0.15 % and exports 0.1 %: the GDP
/// cost is real and comes from the stock (without the floor: 122422 / 118649) - a stock drawn
/// in a shortage lowers the price there, and the plants follow it.
/// </summary>
public static class ProductionOutlet
{
    /// <summary>What the world's importers paid for each good last week, and whether they wanted
    /// more than was offered. Worked out from the saved quotes at the start of each market week,
    /// so a loaded game reads the same numbers as the one it was saved from.</summary>
    private sealed class Week
    {
        public float[] ImportPrice = Array.Empty<float>();
        public byte[] Wanted = Array.Empty<byte>();
        public bool[] Unstorable = Array.Empty<bool>();
        public string UnstorableList;
        public Commodity[][] Inputs = Array.Empty<Commodity[]>();
        public CommodityCatalog.SnapshotData Catalog;
        public double[] LargeTotals = Array.Empty<double>();

        public void EnsureCapacity(int size)
        {
            if (ImportPrice.Length >= size) return;
            ImportPrice = new float[size];
            Wanted = new byte[size];
            Unstorable = new bool[size];
            UnstorableList = null;
        }
    }

    private static readonly ConditionalWeakTable<Campaign, Week> Weeks = new();

    /// <summary>The start of a market week, before any country's balance: the world's import prices.</summary>
    internal static void PrepareWeek(Campaign campaign, IReadOnlyList<Nation> nations)
    {
        if (campaign is null) return;
        var week = Weeks.GetValue(campaign, _ => new Week());
        var d = campaign.Defines;
        var catalog = CommodityCatalog.Snapshot;
        var size = catalog.ByIndex.Length;
        week.EnsureCapacity(size);
        if (!d.OutletEnabled) return;

        if (!ReferenceEquals(week.Catalog, catalog) || !ReferenceEquals(week.UnstorableList, d.OutletUnstorableGoods))
        {
            week.Catalog = catalog;
            Array.Clear(week.Unstorable);
            foreach (var id in (d.OutletUnstorableGoods ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                if (CommodityCatalog.TryParse(id, out var good) && (int)good < week.Unstorable.Length) week.Unstorable[(int)good] = true;
            week.UnstorableList = d.OutletUnstorableGoods;
        }
        week.Inputs = ProductionChains.InputsByGood(size, ProductionChains.Secondary(campaign));

        // The common case fits on the stack. Large mod catalogues share one
        // campaign-owned array instead of allocating four arrays every week.
        var length = checked(size * 4);
        if (size > 256 && week.LargeTotals.Length < length) week.LargeTotals = new double[length];
        Span<double> totals = size <= 256 ? stackalloc double[length] : week.LargeTotals.AsSpan(0, length);
        totals.Clear();
        var paid = totals[..size];
        var bought = totals.Slice(size, size);
        var wanted = totals.Slice(size * 2, size);
        var spare = totals[(size * 3)..];
        for (var i = 0; i < nations.Count; i++)
        {
            foreach (var quote in nations[i].Market.Values)
            {
                if (quote is null || (uint)quote.Commodity >= (uint)size) continue;
                var g = (int)quote.Commodity;
                if (quote.Imports > 0f && float.IsFinite(quote.Price))
                {
                    paid[g] += quote.Imports * quote.Price;
                    bought[g] += quote.Imports;
                }
                var made = quote.Production;
                if (quote.Demand > made) wanted[g] += quote.Demand - made;
                else spare[g] += made - quote.Demand;
            }
        }
        for (var g = 0; g < size; g++)
        {
            week.ImportPrice[g] = bought[g] > 0.0001 ? (float)(paid[g] / bought[g]) : 0f;
            week.Wanted[g] = wanted[g] > spare[g] && wanted[g] > 0.0001 ? (byte)1 : (byte)0;
        }
    }

    /// <summary>
    /// The end of a country's market week, read at the start of the next before its quotes are
    /// cleared: last week's unsold output into the stock, and this week's output factor for each
    /// good. A mod can leave an empty slot. Remove only that slot while visiting the country's
    /// own dictionary. The balance pass then recreates any missing goods still in the catalogue.
    /// </summary>
    internal static void CloseWeek(Campaign campaign, Nation nation)
    {
        var d = campaign.Defines;
        if (!d.OutletEnabled)
        {
            ResetWeek(nation);
            return;
        }
        var week = Weeks.GetValue(campaign, _ => new Week());
        var keep = 1f - M.Clamp01(d.OutletStockSpoilage);
        foreach (var (good, quote) in nation.Market)
        {
            if (quote is null) { nation.Market.Remove(good); continue; }
            var g = (int)quote.Commodity;
            var storable = (uint)g >= (uint)week.Unstorable.Length || !week.Unstorable[g];
            // What last week left over: everything the country had of it, less what it used at
            // home and sold abroad. A shortfall the stock covered leaves nothing over.
            var unsold = MathF.Max(0f, quote.Production + quote.Imports - quote.Demand - quote.Exports);
            var target = storable ? MathF.Max(0f, d.OutletStockWeeks) * MathF.Max(0f, quote.Demand) : 0f;
            var stock = MathF.Max(0f, quote.Stock) * keep;
            var stocked = MathF.Min(unsold, MathF.Max(0f, target - stock));
            if (!float.IsFinite(stocked)) stocked = 0f;
            quote.Stock = StableMath.Round(stock + stocked, 4);
            quote.Stocked = stocked;
            quote.Drawn = 0f;
            quote.Outlet = Factor(campaign, nation, quote, week, target, out _, explain: false);
        }
    }

    private static void ResetWeek(Nation nation)
    {
        foreach (var (good, quote) in nation.Market)
        {
            if (quote is null) { nation.Market.Remove(good); continue; }
            quote.Outlet = 0f;
            quote.Drawn = 0f;
            quote.Stocked = 0f;
        }
    }

    /// <summary>
    /// After this week's trade: the stock covers its share of what the plants and the imports left
    /// short. Drawn before imports, it bought less abroad and the world's exporters sold less -
    /// SimBench 730 days, seed 20260830: exports 412.8 -> 372.8 a week and GDP 2.2 % lower; as
    /// a reserve it leaves the world's trade alone and meets only the shortage.
    /// </summary>
    internal static void DrawStock(Campaign campaign, Nation nation)
    {
        var d = campaign.Defines;
        if (!d.OutletEnabled) return;
        var share = M.Clamp01(d.OutletStockRelease);
        foreach (var quote in nation.Market.Values)
        {
            if (quote.Stock <= 0f) continue;
            var gap = quote.Demand - quote.Production - quote.Imports;
            if (gap <= 0f) continue;
            var drawn = MathF.Min(quote.Stock, gap * share);
            if (!(drawn > 0f)) continue;
            quote.Drawn = drawn;
            quote.Production += drawn;
            quote.Stock = StableMath.Round(quote.Stock - drawn, 4);
        }
    }

    /// <summary>
    /// What the country sold out of its stock this week, valued as the market values sold output
    /// (MarketSystem: the base price, moved a share of the way to the price within a band).
    /// </summary>
    internal static float StockSales(Campaign campaign, Nation nation)
    {
        var d = campaign.Defines;
        if (!d.OutletEnabled) return 0f;
        var share = M.Clamp01(d.GdpPriceShare);
        var band = MathF.Max(0f, d.GdpPriceBand);
        var total = 0f;
        foreach (var quote in nation.Market.Values)
        {
            if (quote.Drawn <= 0f) continue;
            var basePrice = CommodityCatalog.Get(quote.Commodity).BasePrice;
            var price = M.Clamp(quote.Price, basePrice * MathF.Max(0f, 1f - band), basePrice * (1f + band));
            total += quote.Drawn * (basePrice + share * (price - basePrice));
        }
        return float.IsFinite(total) ? total : 0f;
    }

    /// <summary>The old rule: output follows the country's price against the base.</summary>
    internal static float PriceResponse(Defines d, MarketQuote quote)
    {
        if (d is null || d.SupplyResponseElasticity <= 0f) return 1f;
        var basePrice = CommodityCatalog.Get(quote.Commodity).BasePrice;
        if (basePrice <= 0f || quote.Price <= 0f || !float.IsFinite(quote.Price)) return 1f;
        var factor = StableMath.Pow(quote.Price / basePrice, d.SupplyResponseElasticity);
        return float.IsFinite(factor)
            ? M.Clamp(factor, MathF.Min(1f, d.SupplyResponseMinimum), MathF.Max(1f, d.SupplyResponseMaximum))
            : 1f;
    }

    private static float Factor(Campaign campaign, Nation nation, MarketQuote quote, Week week, float target,
        out OutletReason reason, bool explain = true)
    {
        var d = campaign.Defines;
        var response = PriceResponse(d, quote);
        var keepWorking = MathF.Max(0f, d.OutletKeepWorking);
        var g = (int)quote.Commodity;
        var exportOpen = (uint)g < (uint)week.Wanted.Length && week.Wanted[g] != 0;
        // The weekly calculation only needs the multiplier. An input-price walk
        // can affect it only when the export floor can raise actual production.
        // The screen still asks for the precise reason, including a poor margin.
        if (!explain && (!exportOpen || response >= keepWorking))
        {
            reason = OutletReason.None;
            return response;
        }

        if (quote.Production <= 0.0001f && quote.Demand <= 0.0001f) { reason = OutletReason.None; return response; }
        // Only where the country's own plants already cover its home market. An importer lifted
        // too made at home what it used to buy, and the world's exporters lost the sale: SimBench
        // 730 days, seed 20260830, the United States' exports fell by a third and its GDP by 6.6 %.
        if (!OwnCovered(quote)) { reason = OutletReason.Home; return response; }
        if (Margin(d, nation, quote, week) < d.OutletMinimumMargin) { reason = OutletReason.NoMargin; return response; }
        if (exportOpen) { reason = OutletReason.Export; return MathF.Max(response, keepWorking); }
        // Nobody abroad wants more: the plant follows the price, and what the home market leaves
        // goes into the stock while it has room - it used to be lost. Made on purpose for the
        // stock, it was offered to the world as well and lowered every price: SimBench 730 days,
        // seed 20260830, the world's price index 1-2 points lower all through, GDP 1.4 % lower.
        reason = target - quote.Stock > 0.0001f ? OutletReason.Stock : OutletReason.StockFull;
        return response;
    }

    /// <summary>Whether the country's own plants met all its home market wanted last week.</summary>
    private static bool OwnCovered(MarketQuote quote) => quote.Demand <= 0.0001f || quote.Made >= quote.Demand * 0.985f;

    /// <summary>
    /// The better of the home and the export price, less what the inputs cost, over that price.
    /// The inputs are the goods the good's recipes need (ProductionChains), at their prices here.
    /// </summary>
    private static float Margin(Defines d, Nation nation, MarketQuote quote, Week week)
    {
        var basePrice = CommodityCatalog.Get(quote.Commodity).BasePrice;
        if (basePrice <= 0f) return 1f;
        var g = (int)quote.Commodity;
        var export = (uint)g < (uint)week.ImportPrice.Length ? week.ImportPrice[g] * (1f - M.Clamp01(d.OutletExportCost)) : 0f;
        var price = MathF.Max(float.IsFinite(quote.Price) ? quote.Price : 0f, export);
        if (price <= 0f) return -1f;
        var index = 1f;
        if ((uint)g < (uint)week.Inputs.Length && week.Inputs[g] is { Length: > 0 } inputs)
        {
            var sum = 0f;
            var count = 0;
            foreach (var input in inputs)
            {
                if (nation.Market.GetValueOrDefault(input) is not { } used) continue;
                var inputBase = CommodityCatalog.Get(input).BasePrice;
                if (inputBase <= 0f || !float.IsFinite(used.Price) || used.Price <= 0f) continue;
                sum += used.Price / inputBase;
                count++;
            }
            if (count > 0) index = sum / count;
        }
        var cost = basePrice * M.Clamp01(d.OutletInputShare) * index;
        return (price - cost) / price;
    }

    /// <summary>Why the good's plants run as they do this week, for the production screen.</summary>
    public static OutletReason Why(Campaign campaign, Nation nation, Commodity good)
    {
        if (campaign is null || nation is null || !campaign.Defines.OutletEnabled ||
            !nation.Market.TryGetValue(good, out var quote)) return OutletReason.None;
        var week = Weeks.GetValue(campaign, _ => new Week());
        // Read only: the week is prepared by the market, never by a screen.
        if (week.Wanted.Length == 0) return OutletReason.None;
        var storable = (uint)good < (uint)week.Unstorable.Length && !week.Unstorable[(int)good];
        var target = storable ? MathF.Max(0f, campaign.Defines.OutletStockWeeks) * MathF.Max(0f, quote.Demand) : 0f;
        Factor(campaign, nation, quote, week, target, out var reason);
        return reason;
    }

    /// <summary>The stock a country holds of a good.</summary>
    public static float Stock(Nation nation, Commodity good) =>
        nation is not null && nation.Market.TryGetValue(good, out var quote) ? quote.Stock : 0f;

    /// <summary>What last week's unsold output put into the stock.</summary>
    public static float StockedLastWeek(Nation nation, Commodity good) =>
        nation is not null && nation.Market.TryGetValue(good, out var quote) ? quote.Stocked : 0f;

    /// <summary>What this week's leftovers will put into the stock when the week closes.</summary>
    public static float WillStock(Campaign campaign, MarketQuote quote)
    {
        if (campaign is null || quote is null || !campaign.Defines.OutletEnabled) return 0f;
        var d = campaign.Defines;
        var week = Weeks.GetValue(campaign, _ => new Week());
        var g = (int)quote.Commodity;
        if ((uint)g < (uint)week.Unstorable.Length && week.Unstorable[g]) return 0f;
        var unsold = MathF.Max(0f, quote.Production + quote.Imports - quote.Demand - quote.Exports);
        var target = MathF.Max(0f, d.OutletStockWeeks) * MathF.Max(0f, quote.Demand);
        return MathF.Min(unsold, MathF.Max(0f, target - MathF.Max(0f, quote.Stock) * (1f - M.Clamp01(d.OutletStockSpoilage))));
    }

    /// <summary>The stock target in weeks of home use, for the screen.</summary>
    public static float StockWeeks(Nation nation, Commodity good) =>
        nation is not null && nation.Market.TryGetValue(good, out var quote) && quote.Demand > 0.0001f ? quote.Stock / quote.Demand : 0f;
}
