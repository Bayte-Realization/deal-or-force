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
    // On a bounded step the next command can change individual quotes
    // before preparation resumes. Leave them to the live per-good pass.
    private static Commodity[] ResetQuotes(TradeWorkspace work, int slots, bool synchronous)
    {
        if (synchronous && work.TradingNations.Count >= 32 && NativeTradeWeek.TryOffers(out _))
            return IndexQuotes(work, slots);
        foreach (var n in work.TradingNations)
            foreach (var quote in n.Market.Values)
                quote.Imports = quote.Exports = quote.Relieved = 0f;
        return null;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static Commodity[] IndexQuotes(TradeWorkspace work, int slots)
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
        bool usable = true;
        var byId = catalog.SlotByCommodity;
        foreach (var n in CollectionsMarshal.AsSpan(work.TradingNations))
        {
            if ((uint)n.Id >= (uint)slots || !ReferenceEquals(n, work.NationByIdDense[n.Id]))
                usable = false;
            bool custom = n.TradeSettings.Count != 0;
            foreach (var (good, quote) in n.Market)
            {
                quote.Imports = quote.Exports = quote.Relieved = 0f;
                if (!usable || (uint)good >= (uint)byId.Length) continue;
                int slot = byId[(int)good];
                if (slot < 0 || !custom && quote.Production == quote.Demand && float.IsFinite(quote.Demand))
                    continue;
                var book = work.CommodityBuffers[slot];
                EnsureBuyerRoom(book, work.TradingNations.Count);
                book.NationQuotes[n.Id] = quote;
                book.BuyerIds[book.Candidates++] = n.Id;
            }
        }
        return usable ? catalog.AllGoods : null;
    }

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
        private readonly bool _indexed;
        private readonly nint _select;
        private readonly NativeTradeWeek.Offer[] _offers;

        internal CommodityPreparation(Campaign campaign, TradeWorkspace work, int slots, bool indexed)
        {
            _campaign = campaign;
            _work = work;
            _slots = slots;
            int count = work.TradingNations.Count;
            if (count >= 32 && NativeTradeWeek.TryOffers(out _select))
                _offers = ArrayPool<NativeTradeWeek.Offer>.Shared.Rent(count);
            _indexed = indexed && _offers != null;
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
                if (!_indexed || !native || book.Buyers > 0) GreyMarketOnly(_campaign, good, _work);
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
            if (!_indexed) ResetQuoteRow(book, _slots);
            book.SellerIds.Clear();
            book.SellerNations.Clear();
            book.SellerQuotes.Clear();
            book.SellerPrices.Clear();
            book.SellerCapacity.Clear();
            book.Deltas.Clear();
            book.Used = 0;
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
            if (_indexed)
            {
                for (int i = 0; i < book.Candidates; i++)
                {
                    int id = book.BuyerIds[i];
                    _offers[i] = defaults;
                    SetOffer(ref _offers[i], good, _work.NationByIdDense[id], book.NationQuotes[id]);
                }
                return book.Candidates;
            }
            int used = 0;
            foreach (var n in CollectionsMarshal.AsSpan(_work.TradingNations))
            {
                if (!n.Market.TryGetValue(good, out var quote)) continue;
                int id = n.Id;
                if ((uint)id >= (uint)_slots) return -1;
                book.NationQuotes[id] = quote;
                _offers[used] = defaults;
                SetOffer(ref _offers[used++], good, n, quote);
            }
            return used;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void SetOffer(ref NativeTradeWeek.Offer offer, Commodity good, Nation n, MarketQuote quote)
        {
            offer.Nation = n.Id;
            offer.Production = quote.Production;
            offer.Demand = quote.Demand;
            offer.ImportAccess = _work.ImportAccessById[n.Id];
            offer.ExportAccess = _work.ExportAccessById[n.Id];
            offer.Ceiling = _work.CeilingById[n.Id];
            if (n.TradeSettings.Count == 0) return;
            offer.Reserve = TradeDesk.ForGood(n, good, TradeDesk.ExportReserve);
            offer.ImportLimit = TradeDesk.ForGood(n, good, TradeDesk.ImportCeiling);
            offer.Priority = TradeDesk.ForGood(n, good, TradeDesk.ImportPriority);
        }

        private void CollectSellers(Commodity good, CommodityBuffer book)
        {
            bool ordered = true;
            var export = _work.ExportAccessById;
            foreach (var n in CollectionsMarshal.AsSpan(_work.TradingNations))
            {
                if (!n.Market.TryGetValue(good, out var quote)) continue;
                if ((uint)n.Id < (uint)book.NationQuotes.Length) book.NationQuotes[n.Id] = quote;
                float access = (uint)n.Id < (uint)export.Length ? export[n.Id] : TradePolicyRules.ExportAccess(n.TradePolicy);
                float capacity = Exportable(quote, access, TradeDesk.ForGood(n, good, TradeDesk.ExportReserve));
                if (PoolTraceSink is not null && quote.Production > quote.Demand)
                    book.SurplusOfAllSellers += quote.Production - quote.Demand;
                if (capacity <= .0001f) continue;
                // Keep the original comparisons if a damaged quote produces a NaN.
                if (float.IsNaN(capacity)) ordered = false;
                if (ordered && book.SellerCapacity.Count == SellersPerGood && book.SellerCapacity[^1] >= capacity)
                    continue;
                Insert(book.SellerIds, book.SellerCapacity, n.Id, capacity, SellersPerGood);
            }
        }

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
