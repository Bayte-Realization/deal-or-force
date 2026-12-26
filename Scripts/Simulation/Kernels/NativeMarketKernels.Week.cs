// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation.Kernels;

public static partial class NativeMarketKernels
{
    internal static bool EnableWeek { get; set; } =
        Environment.GetEnvironmentVariable("DOF_NATIVE_MARKET_WEEK")?.ToLowerInvariant() is not ("0" or "false");

    // Reserve room for new countries without doubling a large table. Tiny
    // worlds and unusually wide mod catalogues should not pay for 16 full rows.
    internal static int CellCapacity(int cells, int goods)
    {
        var spare = Math.Min(1024, cells / 4);
        var padding = Math.Min(16L * goods, Math.Min(spare, Array.MaxLength - cells));
        return cells + (int)padding;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WeekQuote
    {
        public float Production, Demand, Imports, Exports, Price;
        // The kernel consumes relief before returning satisfaction in this slot.
        public float RelievedToSatisfaction, Stock, Drawn;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WeekGood
    {
        public float Base, Weight;
        public uint Traded;
        public float Demand, Production, Wanted, Spare, WorldPrice;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct WeekNation
    {
        public float Tariff, Gross, Real, Shortage, Trade, Duties, StockSales;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WeekRules
    {
        public float Release, Markup, Relief, Speed, GdpShare, GdpBand, TradeShare;
    }

    /// <summary>Reusable, campaign-owned storage for one whole step or a range of priced countries.
    /// No game objects or pins survive a call. A changed dictionary or catalogue of the same
    /// size is read afresh, including changed prices on existing definitions.</summary>
    internal sealed class WeekBuffers
    {
        private WeekQuote[] _quotes = Array.Empty<WeekQuote>();
        private WeekGood[] _goods = Array.Empty<WeekGood>();
        private WeekNation[] _countries = Array.Empty<WeekNation>();
        private float[] _satisfaction = Array.Empty<float>();
        private readonly List<int> _reordered = new();

        internal ref readonly WeekNation Result(int index) => ref _countries[index];

        private bool Pack(IReadOnlyList<Nation> active, CommodityCatalog.SnapshotData catalog,
            int from, int nations, int count, bool priced)
        {
            var goods = catalog.AllGoods;
            var slots = catalog.SlotByCommodity;
            if (_goods.Length < goods.Length) _goods = new WeekGood[goods.Length];
            if (_countries.Length < nations) _countries = new WeekNation[nations + 16];
            if (priced && _satisfaction.Length < count) _satisfaction = new float[count];
            if (_quotes.Length < count) _quotes = new WeekQuote[CellCapacity(count, goods.Length)];
            for (int i = 0; i < goods.Length; i++)
            {
                var definition = catalog.ByIndex[(int)goods[i]];
                _goods[i].Base = definition.BasePrice;
                _goods[i].Weight = definition.EssentialWeight;
                _goods[i].Traded = definition.TradedWorldPrice ? 1u : 0u;
            }
            _reordered.Clear();
            for (int n = 0; n < nations; n++)
            {
                var nation = active[from + n];
                if (nation.Market.Count != goods.Length) return false;
                var row = n * goods.Length;
                var position = 0;
                var reordered = false;
                foreach (var (key, quote) in nation.Market)
                {
                    if ((uint)key >= (uint)slots.Length || quote is null || key != quote.Commodity) return false;
                    int slot = slots[(int)key];
                    if (slot < 0) return false;
                    reordered |= slot != position++;
                    ref var dst = ref _quotes[row + slot];
                    dst.Production = quote.Production;
                    dst.Demand = quote.Demand;
                    dst.Imports = quote.Imports;
                    dst.Exports = quote.Exports;
                    dst.Price = quote.Price;
                    dst.RelievedToSatisfaction = quote.Relieved;
                    if (priced)
                    {
                        _satisfaction[row + slot] = quote.Satisfaction;
                        dst.Drawn = quote.Drawn;
                    }
                    else dst.Stock = quote.Stock;
                }
                if (reordered) _reordered.Add(n);
                _countries[n].Tariff = TradePolicyRules.TariffRate(nation.TradePolicy);
            }
            return true;
        }

        internal bool TrySettle(Campaign campaign, IReadOnlyList<Nation> active, CommodityCatalog.SnapshotData catalog) =>
            TryCalculate(campaign, active, catalog, 0, active.Count, priced: false);

        internal bool TryClear(Campaign campaign, IReadOnlyList<Nation> active, CommodityCatalog.SnapshotData catalog,
            int from, int to) => TryCalculate(campaign, active, catalog, from, to - from, priced: true);

        private unsafe bool TryCalculate(Campaign campaign, IReadOnlyList<Nation> active, CommodityCatalog.SnapshotData catalog,
            int from, int nations, bool priced)
        {
            var kernel = priced ? KernelId.MarketClearNations : KernelId.MarketWeek;
            var goods = catalog.AllGoods.Length;
            var cells = (long)nations * goods;
            if (!EnableWeek || !NativeKernelsLoader.EnableMarketDefault)
            {
                // The legacy clearing kernel records its own attempt when it takes this range.
                if (!priced) KernelTelemetry.RecordFallback(kernel, KernelFallbackReason.FlagDisabled, 0, cells);
                return false;
            }
            var export = priced ? "dof_market_clear_stock_v1" : "dof_market_week_v1";
            if (!NativeKernelsLoader.TryOptionalExport(NativeKernelsLoader.CapMarket, export, out var address))
            {
                if (!priced) KernelTelemetry.RecordFallback(kernel, KernelFallbackReason.NoCapability, 0, cells);
                return false;
            }
            var t = KernelTelemetry.Begin();
            if (cells <= 0 || cells > Array.MaxLength || from < 0 || from > active.Count - nations ||
                !Pack(active, catalog, from, nations, (int)cells, priced))
            {
                KernelTelemetry.EndPack(kernel, t);
                KernelTelemetry.RecordFallback(kernel, KernelFallbackReason.InvalidArgs, 0, cells);
                return false;
            }
            var d = campaign.Defines;
            var rules = new WeekRules
            {
                Release = d.OutletEnabled ? d.OutletStockRelease : 0f,
                Markup = d.ImportMarkup,
                Relief = d.TradeAgreementMarkupRelief,
                Speed = d.PriceAdjustSpeed,
                GdpShare = d.GdpPriceShare,
                GdpBand = d.GdpPriceBand,
                TradeShare = d.MarketTreasuryTradeShare
            };
            KernelTelemetry.EndPack(kernel, t);
            t = KernelTelemetry.Begin();
            int rc;
            fixed (WeekGood* g = _goods)
            fixed (WeekNation* n = _countries)
            fixed (WeekQuote* q = _quotes)
            {
                if (priced)
                {
                    var clear = (delegate* unmanaged[Cdecl]<WeekRules*, WeekGood*, uint, WeekNation*, uint, WeekQuote*, uint, float*, int>)address;
                    fixed (float* sat = _satisfaction)
                        rc = clear(&rules, g, (uint)goods, n, (uint)nations, q, (uint)cells, sat);
                }
                else
                {
                    var settle = (delegate* unmanaged[Cdecl]<WeekRules*, WeekGood*, uint, WeekNation*, uint, WeekQuote*, uint, int>)address;
                    rc = settle(&rules, g, (uint)goods, n, (uint)nations, q, (uint)cells);
                }
            }
            if (rc != 0)
            {
                KernelTelemetry.RecordFallback(kernel, KernelFallbackReason.NativeError, t, cells);
                return false;
            }
            KernelTelemetry.RecordSuccess(kernel, t, cells);

            t = KernelTelemetry.Begin();
            if (!priced) ApplyPrices(active, catalog);
            // StockSales historically sums in insertion order. Loaded and modded dictionaries
            // can use an order different from the catalogue used for national clearing.
            foreach (var n in _reordered)
                _countries[n].StockSales = ProductionOutlet.StockSales(campaign, active[from + n]);
            KernelTelemetry.EndApply(kernel, t);
            return true;
        }

        private void ApplyPrices(IReadOnlyList<Nation> active, CommodityCatalog.SnapshotData catalog)
        {
            var slots = catalog.SlotByCommodity;
            for (int n = 0; n < active.Count; n++)
            {
                int row = n * catalog.AllGoods.Length;
                foreach (var quote in active[n].Market.Values)
                {
                    ref readonly var src = ref _quotes[row + slots[(int)quote.Commodity]];
                    quote.Price = src.Price;
                    quote.Satisfaction = src.RelievedToSatisfaction;
                    // CloseWeek already reset Drawn, including when outlets are disabled.
                    if (src.Drawn > 0f)
                    {
                        quote.Production = src.Production;
                        quote.Drawn = src.Drawn;
                        quote.Stock = src.Stock;
                    }
                }
            }
        }
    }
}
