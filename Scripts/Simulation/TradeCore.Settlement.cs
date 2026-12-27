// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using DealOrForce.Simulation.Kernels;

namespace DealOrForce.Simulation;

public static partial class TradeNetwork
{
    // One numeric workspace per active worker, detached while borrowed so
    // even a reentrant script cannot overwrite another campaign's plans.
    [ThreadStatic] private static SettlementScratch _freeSettlement;

    private sealed class SettlementScratch
    {
        internal readonly NativeTradeSettlement.Batch Batch = new();
        internal readonly uint[] SeatsByBucket = new uint[64];
    }

    private static void RunBuyers(Campaign campaign, Commodity good, TradeWorkspace work,
        CommodityBuffer book, int from, int to)
    {
        if (from >= to) return;
        if (work.Partners.SettlementRows != 0 && BuyerTraceSink is null &&
            NativeTradeSettlement.TryEntry(out var entry))
        {
            var scratch = _freeSettlement ?? new SettlementScratch();
            _freeSettlement = null;
            try
            {
                var range = new SettlementRange(campaign, good, work, book, scratch);
                while (from < to)
                {
                    int end = from + Math.Min(to - from, NativeTradeSettlement.MaxBuyers);
                    if (!range.TryClear(entry, from, end)) break;
                    from = end;
                }
            }
            finally { _freeSettlement = scratch; }
        }
        // Diagnostic callbacks can change the next buyer's policy. They and
        // unsupported inputs retain the ordinary per-buyer decision path.
        if (from < to) RunBuyersManaged(campaign, good, work, book, from, to);
    }

    private static float BlockedReach(Campaign campaign, Nation buyer, Nation seller, TradeWorkspace work) =>
        CampaignDiplomacy.SharesLandBorder(campaign, buyer.MapIndex, seller.MapIndex)
            ? 1f
            : 1f / (1f + MathF.Pow(Kilometres(campaign, buyer, seller, work) / HalfReachKilometres, 2f));

    private ref struct SettlementRange
    {
        private const KernelId Kernel = KernelId.TradeSettlement;
        private readonly Campaign _campaign;
        private readonly Commodity _good;
        private readonly TradeWorkspace _work;
        private readonly CommodityBuffer _book;
        private readonly NativeTradeSettlement.Batch _batch;
        private readonly uint[] _seats;
        private ulong _columns;
        private uint _regulated;

        internal SettlementRange(Campaign campaign, Commodity good, TradeWorkspace work,
            CommodityBuffer book, SettlementScratch scratch)
        {
            _campaign = campaign;
            _good = good;
            _work = work;
            _book = book;
            _batch = scratch.Batch;
            _seats = scratch.SeatsByBucket;
        }

        internal bool TryClear(nint entry, int from, int to)
        {
            var timer = KernelTelemetry.Begin();
            var rules = _campaign.Defines;
            var frame = new NativeTradeSettlement.Frame
            {
                Buyers = to - from, Sellers = _book.SellerIds.Count,
                Stride = _work.AffinityStride, Cells = _work.Partners.SettlementRows * _work.AffinityStride,
                Ration = _book.RationPerWeight, AlertFactor = M.Clamp01(_work.GlobalTradeMultiplier),
                GreyAccess = GreyMarketAccess, WorldAccess = rules.WorldMarketAccess,
                PartnerWeight = rules.TradeAgreementPartnerAffinity, ReliefWeight = rules.TradeAgreementReliefAffinity,
                BasePrice = MathF.Max(.0001f, CommodityCatalog.Get(_good).BasePrice)
            };
            bool ready = PackSellers(frame.Sellers) && PackBuyers(ref frame, from);
            KernelTelemetry.EndPack(Kernel, timer);
            if (!ready)
            {
                KernelTelemetry.RecordFallback(Kernel, KernelFallbackReason.InvalidArgs, elements: frame.Buyers);
                return false;
            }
            if (!_batch.TryRun(entry, frame, _work.AffinityValues)) return false;
            timer = KernelTelemetry.Begin();
            Apply(from, to);
            KernelTelemetry.EndApply(Kernel, timer);
            return true;
        }

        // A seller slot indexes the affinity matrix, while a seat indexes this
        // commodity's (at most 24) sellers. Only the latter may index capacity.
        private bool PackSellers(int count)
        {
            if (count is <= 0 or > NativeTradeSettlement.Seats) return false;
            Array.Clear(_seats);
            _columns = 0;
            _regulated = 0;
            float floor = TradeDesk.ForGood(null, _good, TradeDesk.PriceFloor);
            for (int seat = 0; seat < count; seat++)
            {
                int id = _book.SellerIds[seat];
                var seller = _book.SellerNations[seat];
                if (!ValidSeller(seller, id, seat)) return false;
                int column = _work.SellerSlots[id];
                if ((uint)column >= (uint)_work.AffinityStride) return false;
                bool custom = seller.TradeSettings.Count != 0;
                _batch.Sellers[seat] = new NativeTradeSettlement.Seller
                {
                    Nation = id, Column = column, HasSettings = custom ? 1u : 0u,
                    Price = _book.SellerPrices[seat], Capacity = _book.SellerCapacity[seat],
                    Access = _work.ExportAccessById[id],
                    MinPrice = custom ? TradeDesk.ForGood(seller, _good, TradeDesk.PriceFloor) : floor
                };
                int bucket = column & 63;
                _seats[bucket] |= 1u << seat;
                _columns |= 1UL << bucket;
                if (_work.HasPartnerRules[id]) _regulated |= 1u << seat;
            }
            return true;
        }

        private bool ValidSeller(Nation seller, int id, int seat) =>
            seller is not null && seller.Id == id && _book.SellerQuotes[seat] is not null &&
            (uint)id < (uint)_work.SellerSlots.Length && ReferenceEquals(seller, _work.NationByIdDense[id]);

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        private bool PackBuyers(ref NativeTradeSettlement.Frame frame, int from)
        {
            var defaults = new NativeTradeSettlement.Buyer
            {
                Limit = TradeDesk.ForGood(null, _good, TradeDesk.ImportCeiling),
                Priority = TradeDesk.ForGood(null, _good, TradeDesk.ImportPriority),
                MaxPrice = TradeDesk.ForGood(null, _good, TradeDesk.PriceCeiling)
            };
            bool prepaid = _book.GuaranteedTake.Count > 0;
            for (int i = 0; i < frame.Buyers; i++)
            {
                int id = _book.BuyerIds[from + i];
                if ((uint)id >= (uint)_work.BuyerSlots.Length || _work.NationByIdDense[id] is not { } buyer ||
                    buyer.Id != id || _book.NationQuotes[id] is not { } quote) return false;
                int row = _work.BuyerSlots[id];
                if ((uint)row >= (uint)_work.Partners.SettlementRows) return false;
                ref var order = ref _batch.Buyers[i];
                order = defaults;
                order.Nation = id;
                order.Row = row;
                order.Production = quote.Production;
                order.Demand = quote.Demand;
                order.Access = _work.ImportAccessById[id];
                order.Ceiling = _work.CeilingById[id];
                if (prepaid) order.Guaranteed = _book.GuaranteedTake.GetValueOrDefault(id);
                if (buyer.TradeSettings.Count != 0) ReadLimits(buyer, ref order);
                uint mask = AffectedSeats(id, row, frame.Sellers);
                if (mask != 0) order.Conditions = ReadConditions(ref frame, buyer, row, mask);
            }
            return true;
        }

        private void ReadLimits(Nation buyer, ref NativeTradeSettlement.Buyer order)
        {
            order.HasSettings = 1;
            order.Limit = TradeDesk.ForGood(buyer, _good, TradeDesk.ImportCeiling);
            order.Priority = TradeDesk.ForGood(buyer, _good, TradeDesk.ImportPriority);
            order.MaxPrice = TradeDesk.ForGood(buyer, _good, TradeDesk.PriceCeiling);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private uint AffectedSeats(int id, int row, int sellers)
        {
            if (_work.HasPartnerRules[id]) return (1u << sellers) - 1;
            ulong columns = _work.Partners.Conditions(row) & _columns;
            uint mask = _regulated;
            while (columns != 0)
            {
                mask |= _seats[BitOperations.TrailingZeroCount(columns)];
                columns &= columns - 1;
            }
            return mask;
        }

        private uint ReadConditions(ref NativeTradeSettlement.Frame frame, Nation buyer, int row, uint mask)
        {
            uint result = 0;
            while (mask != 0)
            {
                int seat = BitOperations.TrailingZeroCount(mask);
                mask &= mask - 1;
                ref readonly var offer = ref _batch.Sellers[seat];
                if (offer.Capacity <= .0001f || offer.Nation == buyer.Id) continue;
                float score = _work.AffinityValues[row * frame.Stride + offer.Column];
                if (!Condition(buyer, _book.SellerNations[seat], score, out var control)) continue;
                _batch.AddCondition(ref frame, control);
                result |= 1u << seat;
            }
            return result;
        }

        private bool Condition(Nation buyer, Nation seller, float score, out NativeTradeSettlement.Condition control)
        {
            control = default;
            if (score < 0f || PartnerForbidden(buyer, seller, _good, _work))
            {
                control.Flags = NativeTradeSettlement.Blocked;
                control.BlockedReach = BlockedReach(_campaign, buyer, seller, _work);
                return true;
            }
            control.Preference = PartnerPreferenceBetween(buyer, seller, _good, _work);
            if (!_work.PairTerms.TryGetValue(PairKey(buyer.Id, seller.Id), out var terms))
                return control.Preference != 1f;
            control.Flags = NativeTradeSettlement.Agreement;
            control.Cut = terms.CutFor(buyer.Id, seller.Id, _good);
            return true;
        }

        // Apply in the original sequence, including the grey-market addition
        // after each buyer. Aliased quote objects keep their ordered float fold.
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        private void Apply(int from, int to)
        {
            int next = 0;
            for (int i = from; i < to; i++)
            {
                int id = _book.BuyerIds[i];
                var buyer = _work.NationByIdDense[id];
                var quote = _book.NationQuotes[id];
                ref readonly var receipt = ref _batch.Receipts[i - from];
                while (next < receipt.DeliveryEnd)
                {
                    ref readonly var sale = ref _batch.Deliveries[next++];
                    int seat = sale.Seat;
                    _book.SellerCapacity[seat] -= sale.Volume;
                    Record(_book, _book.SellerNations[seat], buyer, _book.SellerQuotes[seat],
                        quote, _good, sale.Volume, sale.Cut);
                }
                if (receipt.Grey >= 0f) quote.Imports += receipt.Grey;
            }
        }
    }
}
