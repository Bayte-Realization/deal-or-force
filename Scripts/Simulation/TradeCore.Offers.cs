// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Buffers;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using DealOrForce.Simulation.Kernels;

namespace DealOrForce.Simulation;

public static partial class TradeNetwork
{
    // Only uninterrupted weeks can reuse the references gathered during the reset.
    private static Commodity[] ResetQuotes(TradeWorkspace work, int slots, bool synchronous)
    {
        if (synchronous && work.TradingNations.Count >= 32)
        {
            bool native = NativeTradeWeek.TryOffers(out _);
            if (QuotesMatchIds(work, slots)) return IndexQuotes(work, slots, native);
        }
        work.NativeOffersIndexed = false;
        foreach (var n in work.TradingNations) ClearQuotes(n);
        return null;
    }

    private static void ClearQuotes(Nation n)
    {
        foreach (var quote in n.Market.Values)
            quote.Imports = quote.Exports = quote.Relieved = 0f;
    }

    // A row keyed by country id is safe only while each id names the
    // same country. Sliced passes check again after a possible pause.
    private static bool QuotesMatchIds(TradeWorkspace work, int slots)
    {
        foreach (var n in CollectionsMarshal.AsSpan(work.TradingNations))
            if ((uint)n.Id >= (uint)slots || !ReferenceEquals(n, work.NationByIdDense[n.Id])) return false;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static Commodity[] IndexQuotes(TradeWorkspace work, int slots, bool native)
    {
        var catalog = CommodityCatalog.Snapshot;
        int goods = catalog.AllGoods.Length;
        while (work.CommodityBuffers.Count < goods) work.CommodityBuffers.Add(new CommodityBuffer());
        for (int i = 0; i < goods; i++)
        {
            var book = work.CommodityBuffers[i];
            ResetQuoteRow(book, slots);
            book.Candidates = 0;
        }
        work.NativeOffersIndexed = native;
        foreach (var n in CollectionsMarshal.AsSpan(work.TradingNations))
            IndexNation(work, n, catalog.SlotByCommodity, native);
        return catalog.AllGoods;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void IndexNation(TradeWorkspace work, Nation n, int[] byId, bool native)
    {
        bool custom = n.TradeSettings.Count != 0;
        foreach (var (good, quote) in n.Market)
        {
            quote.Imports = quote.Exports = quote.Relieved = 0f;
            if ((uint)good >= (uint)byId.Length) continue;
            int slot = byId[(int)good];
            if (slot < 0) continue;
            var book = work.CommodityBuffers[slot];
            // All quotes can be read by guarantees and the grey market. Only
            // the native selector needs a list of non-flat offers.
            book.NationQuotes[n.Id] = quote;
            if (native && NeedsOffer(custom, quote))
            {
                EnsureBuyerRoom(book, work.TradingNations.Count);
                book.BuyerIds[book.Candidates++] = n.Id;
            }
        }
    }

    private static bool NeedsOffer(bool custom, MarketQuote quote) =>
        custom || quote.Production != quote.Demand || !float.IsFinite(quote.Demand);

    private static void ResetQuoteRow(CommodityBuffer book, int slots)
    {
        if (book.NationQuotes.Length < slots) book.NationQuotes = new MarketQuote[slots + 64];
        else Array.Clear(book.NationQuotes);
    }

    private static void EnsureBuyerRoom(CommodityBuffer book, int count)
    {
        if (book.BuyerIds.Length >= count) return;
        book.BuyerIds = new int[count + 32];
        book.BuyerKeys = new float[count + 32];
    }

    /// <summary>One synchronous preparation range. A worker borrows one
    /// numeric buffer for all its goods, returning it before any yield.</summary>
    private readonly ref struct CommodityPreparation
    {
        private readonly Campaign _campaign;
        private readonly TradeWorkspace _work;
        private readonly int _slots;
        private enum QuoteSource : byte { Lookup, WeekIndex, Range, StandardOffers }
        private readonly QuoteSource _source;
        private readonly bool _quotesById;
        private readonly nint _select;
        private readonly NativeTradeWeek.Offer[] _offers;

        internal CommodityPreparation(Campaign campaign, TradeWorkspace work, int slots, bool indexed,
            int from, ReadOnlySpan<Commodity> goods)
        {
            _campaign = campaign;
            _work = work;
            _slots = slots;
            int count = work.TradingNations.Count;
            if (count >= 32 && NativeTradeWeek.TryOffers(out _select))
                _offers = ArrayPool<NativeTradeWeek.Offer>.Shared.Rent(count);
            // The native selector also needs its candidate ids. If the
            // backend changed, rebuild from the live dictionaries.
            bool reuse = indexed && work.NativeOffersIndexed == (_offers != null);
            _quotesById = reuse || QuotesMatchIds(work, slots);
            if (reuse) _source = QuoteSource.WeekIndex;
            else if (_quotesById && count >= 32 && goods.Length > 1) _source = ReadRows(from, goods);
        }

        // A yield can replace any quote. Read adjacent goods together, touching
        // only this worker's rows and only for the current preparation range.
        private QuoteSource ReadRows(int from, ReadOnlySpan<Commodity> goods)
        {
            var timer = KernelTelemetry.Begin();
            var books = CollectionsMarshal.AsSpan(_work.CommodityBuffers).Slice(from, goods.Length);
            foreach (var book in books) ResetQuoteRow(book, _slots);
            var source = _offers == null ? QuoteSource.Range : QuoteSource.StandardOffers;
            var nations = CollectionsMarshal.AsSpan(_work.TradingNations);
            for (int i = 0; i < nations.Length; i++)
            {
                var country = nations[i];
                source = ReadMarket(country, goods, books, source);
                if (source == QuoteSource.Lookup) return source;
                if (source == QuoteSource.StandardOffers) ReadPolicy(ref _offers[i], country.Id);
            }
            if (_offers != null) KernelTelemetry.EndPack(KernelId.TradeOffers, timer);
            return source;
        }

        private static QuoteSource ReadMarket(Nation nation, ReadOnlySpan<Commodity> goods,
            Span<CommodityBuffer> books, QuoteSource source)
        {
            if (nation.TradeSettings is not { Count: 0 }) source = QuoteSource.Range;
            for (int i = 0; i < goods.Length; i++)
            {
                if (!nation.Market.TryGetValue(goods[i], out var quote))
                {
                    source = QuoteSource.Range;
                    continue;
                }
                if (quote is null) return QuoteSource.Lookup;
                books[i].NationQuotes[nation.Id] = quote;
            }
            return source;
        }

        public void Dispose()
        {
            if (_offers != null) ArrayPool<NativeTradeWeek.Offer>.Shared.Return(_offers);
        }

        internal int Prepare(Commodity good, CommodityBuffer book)
        {
            Reset(book);
            bool native = Select(good, book);
            if (!native) CollectSellers(good, book);

            // The trace describes the original pool. A guarantee gets first
            // claim on that pool, including deliveries from an unlisted seller.
            if (PoolTraceSink is not null)
            {
                book.Good = good;
                book.PoolCapacityAtStart = PoolSize(book);
            }
            if (_work.Guarantees.TryGetValue(good, out var lanes) && lanes.Count != 0)
                RunGuarantees(_campaign, good, _work, book, lanes);
            if (book.SellerIds.Count == 0)
            {
                bool empty = _source == QuoteSource.WeekIndex && native && book.Buyers == 0;
                if (!empty) GreyMarketOnly(good, book);
                return 0;
            }
            ResolveSellers(good, book);

            // An actual delivery can change both queue priority and the
            // amount to ration. Keep the existing Array.Sort tie behavior.
            if (!native || book.GuaranteedTake.Count != 0) CollectBuyers(good, book, native);
            if (book.Buyers > 1) Array.Sort(book.BuyerKeys, book.BuyerIds, 0, book.Buyers);
            return book.Buyers;
        }

        private void Reset(CommodityBuffer book)
        {
            if (_source == QuoteSource.Lookup) ResetQuoteRow(book, _slots);
            book.SellerIds.Clear();
            book.SellerNations.Clear();
            book.SellerQuotes.Clear();
            book.SellerPrices.Clear();
            book.SellerCapacity.Clear();
            book.Deltas.Clear();
            book.Buyers = 0;
            book.SurplusOfAllSellers = 0f;
            book.GuaranteedTake.Clear();
            book.GuaranteeUsed.Clear();
            book.Deliveries.Clear();
        }

        private static float PoolSize(CommodityBuffer book)
        {
            var pool = 0f;
            foreach (float amount in book.SellerCapacity) pool += amount;
            return pool;
        }

        private bool Select(Commodity good, CommodityBuffer book)
        {
            if (_offers == null) return false;
            const KernelId kernel = KernelId.TradeOffers;
            var timer = KernelTelemetry.Begin();
            int count = Pack(good, book);
            if (count > 0) EnsureBuyerRoom(book, count);
            KernelTelemetry.EndPack(kernel, timer);
            if (count < 0)
            {
                KernelTelemetry.RecordFallback(kernel, KernelFallbackReason.InvalidArgs);
                return false;
            }
            if (count == 0) return true;
            NativeTradeWeek.OrderBook result = default;
            if (!result.TryFill(_select, _offers.AsSpan(0, count), book.BuyerIds, book.BuyerKeys)) return false;
            timer = KernelTelemetry.Begin();
            book.SurplusOfAllSellers = result.Surplus;
            book.Buyers = result.BuyerCount;
            book.RationPerWeight = result.Ration;
            for (int i = 0; i < result.SellerCount; i++)
            {
                book.SellerIds.Add(result.Sellers[i].Nation);
                book.SellerCapacity.Add(result.Sellers[i].Capacity);
            }
            KernelTelemetry.EndApply(kernel, timer);
            return true;
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        private int Pack(Commodity good, CommodityBuffer book)
        {
            var defaults = new NativeTradeWeek.Offer
            {
                Reserve = TradeDesk.ForGood(null, good, TradeDesk.ExportReserve),
                ImportLimit = TradeDesk.ForGood(null, good, TradeDesk.ImportCeiling),
                Priority = TradeDesk.ForGood(null, good, TradeDesk.ImportPriority)
            };
            if (_source == QuoteSource.WeekIndex) return PackCandidates(good, book, defaults);
            if (_source == QuoteSource.StandardOffers) return PackStandard(book, defaults);
            int used = 0;
            foreach (var n in CollectionsMarshal.AsSpan(_work.TradingNations))
            {
                if (!TryReadQuote(n, good, book, out var quote)) continue;
                if ((uint)n.Id >= (uint)_slots) return -1;
                _offers[used] = defaults;
                SetOffer(ref _offers[used++], good, n, quote);
            }
            return used;
        }

        // A complete range without country-specific rules has one offer per
        // country. The native selector borrows these offers as read-only inputs.
        private int PackStandard(CommodityBuffer book, NativeTradeWeek.Offer defaults)
        {
            int count = _work.TradingNations.Count;
            for (int i = 0; i < count; i++)
            {
                ref var offer = ref _offers[i];
                var quote = book.NationQuotes[offer.Nation];
                offer.Production = quote.Production;
                offer.Demand = quote.Demand;
                offer.Reserve = defaults.Reserve;
                offer.ImportLimit = defaults.ImportLimit;
                offer.Priority = defaults.Priority;
            }
            return count;
        }

        private int PackCandidates(Commodity good, CommodityBuffer book, NativeTradeWeek.Offer defaults)
        {
            for (int i = 0; i < book.Candidates; i++)
            {
                int id = book.BuyerIds[i];
                _offers[i] = defaults;
                SetOffer(ref _offers[i], good, _work.NationByIdDense[id], book.NationQuotes[id]);
            }
            return book.Candidates;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void ReadPolicy(ref NativeTradeWeek.Offer offer, int id)
        {
            offer.Nation = id;
            offer.ImportAccess = _work.ImportAccessById[id];
            offer.ExportAccess = _work.ExportAccessById[id];
            offer.Ceiling = _work.CeilingById[id];
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void SetOffer(ref NativeTradeWeek.Offer offer, Commodity good, Nation n, MarketQuote quote)
        {
            ReadPolicy(ref offer, n.Id);
            offer.Production = quote.Production;
            offer.Demand = quote.Demand;
            if (n.TradeSettings.Count == 0) return;
            offer.Reserve = TradeDesk.ForGood(n, good, TradeDesk.ExportReserve);
            offer.ImportLimit = TradeDesk.ForGood(n, good, TradeDesk.ImportCeiling);
            offer.Priority = TradeDesk.ForGood(n, good, TradeDesk.ImportPriority);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool TryReadQuote(Nation n, Commodity good, CommodityBuffer book, out MarketQuote quote)
        {
            if (_source != QuoteSource.Lookup)
            {
                quote = book.NationQuotes[n.Id];
                return quote != null;
            }
            if (!n.Market.TryGetValue(good, out quote)) return false;
            if ((uint)n.Id < (uint)book.NationQuotes.Length) book.NationQuotes[n.Id] = quote;
            return true;
        }

        // Without sellers the remaining deficit goes to the grey market.
        private void GreyMarketOnly(Commodity good, CommodityBuffer book)
        {
            float scale = M.Clamp01(GreyMarketAccess * _campaign.Defines.WorldMarketAccess);
            var row = book.NationQuotes;
            foreach (var n in CollectionsMarshal.AsSpan(_work.TradingNations))
            {
                var quote = _quotesById ? row[n.Id] : n.Market.GetValueOrDefault(good);
                if (quote != null) SupplyDeficit(n, good, quote, scale);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void SupplyDeficit(Nation n, Commodity good, MarketQuote quote, float scale)
        {
            var access = _work.ImportAccessById;
            var imp = (uint)n.Id < (uint)access.Length ? access[n.Id] : TradePolicyRules.ImportAccess(n.TradePolicy);
            var deficit = Importable(quote, imp, Ceiling(_campaign, n, _work),
                TradeDesk.ForGood(n, good, TradeDesk.ImportCeiling)) - quote.Imports;
            if (deficit <= 0.0001f) return;
            quote.Imports += deficit * scale;
        }

        private void CollectSellers(Commodity good, CommodityBuffer book)
        {
            bool ordered = true;
            var export = _work.ExportAccessById;
            foreach (var n in CollectionsMarshal.AsSpan(_work.TradingNations))
            {
                if (!TryReadQuote(n, good, book, out var quote)) continue;
                float access = (uint)n.Id < (uint)export.Length ? export[n.Id] : TradePolicyRules.ExportAccess(n.TradePolicy);
                float capacity = Exportable(quote, access, TradeDesk.ForGood(n, good, TradeDesk.ExportReserve));
                if (PoolTraceSink is not null && quote.Production > quote.Demand)
                    book.SurplusOfAllSellers += quote.Production - quote.Demand;
                if (capacity <= .0001f) continue;
                // Keep the original comparisons if a damaged quote produces a NaN.
                if (float.IsNaN(capacity)) ordered = false;
                if (ordered && AtOrBelowCutoff(book, capacity)) continue;
                Insert(book.SellerIds, book.SellerCapacity, n.Id, capacity, SellersPerGood);
            }
        }

        private static bool AtOrBelowCutoff(CommodityBuffer book, float capacity) =>
            book.SellerCapacity.Count == SellersPerGood && book.SellerCapacity[^1] >= capacity;

        private void ResolveSellers(Commodity good, CommodityBuffer book)
        {
            var dense = _work.NationByIdDense;
            foreach (int id in book.SellerIds)
            {
                var seller = (uint)id < (uint)dense.Length ? dense[id] : _campaign.NationById(id);
                var quote = (uint)id < (uint)book.NationQuotes.Length ? book.NationQuotes[id] : null;
                if (quote is null && seller is not null) seller.Market.TryGetValue(good, out quote);
                book.SellerNations.Add(seller);
                book.SellerQuotes.Add(quote);
                book.SellerPrices.Add(quote?.Price ?? 0f);
            }
        }

        private void CollectBuyers(Commodity good, CommodityBuffer book, bool prepaid)
        {
            var nations = CollectionsMarshal.AsSpan(_work.TradingNations);
            int length = prepaid ? book.Buyers : nations.Length;
            EnsureBuyerRoom(book, length);
            int used = 0;
            float weighted = 0f;
            for (int i = 0; i < length; i++)
            {
                // Compact in place, always in the original country order.
                // Guarantees can satisfy a shortage, never create one.
                var n = prepaid ? _work.NationByIdDense[book.BuyerIds[i]] : nations[i];
                float key;
                if (prepaid && !book.GuaranteedTake.ContainsKey(n.Id)) key = book.BuyerKeys[i];
                else if (!TryBuyerKey(n, good, book, out key)) continue;
                book.BuyerIds[used] = n.Id;
                book.BuyerKeys[used++] = key;
                weighted -= key;
            }
            book.Buyers = used;
            float pool = PoolSize(book);
            book.RationPerWeight = weighted > pool && weighted > .0001f ? pool / weighted : float.PositiveInfinity;
        }

        private bool TryBuyerKey(Nation n, Commodity good, CommodityBuffer book, out float key)
        {
            key = 0;
            if ((uint)n.Id >= (uint)book.NationQuotes.Length || book.NationQuotes[n.Id] is not { } quote) return false;
            float access = (uint)n.Id < (uint)_work.ImportAccessById.Length
                ? _work.ImportAccessById[n.Id] : TradePolicyRules.ImportAccess(n.TradePolicy);
            float ceiling = (uint)n.Id < (uint)_work.CeilingById.Length
                ? _work.CeilingById[n.Id] : Ceiling(_campaign, n, _work);
            float shortfall = Importable(quote, access, ceiling, TradeDesk.ForGood(n, good, TradeDesk.ImportCeiling));
            if (book.GuaranteedTake.Count > 0) shortfall -= book.GuaranteedTake.GetValueOrDefault(n.Id);
            if (shortfall <= .0001f) return false;
            key = -shortfall * MathF.Max(.0001f, TradeDesk.ForGood(n, good, TradeDesk.ImportPriority));
            return true;
        }
    }
}
