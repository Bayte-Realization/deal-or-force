// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;

namespace DealOrForce.Simulation;

public sealed partial class Campaign
{
    internal TradeNetwork.SupplyLedger TradeLedger;
}

public static partial class TradeNetwork
{
    static partial void TraceSettledWeek(Campaign campaign) => campaign.TradeLedger?.Record();

    // SimBench only. Like --trade-why, the existing buyer sink selects the
    // managed settlement path. Compare the resulting fingerprints to control.
    internal sealed class SupplyLedger : IDisposable
    {
        private readonly Campaign _world;
        private readonly Commodity _good;
        private readonly TradeWorkspace _work;
        private readonly StreamWriter _orders, _offers, _gaps;
        private readonly Dictionary<int, BuyerTrace> _bids = new();
        private readonly Dictionary<(int Buyer, int Seller), float> _direct = new();
        private readonly Dictionary<int, float> _bought = new(), _sold = new();
        private readonly List<Offer> _unsold = new();
        private int _weeks, _purchases, _pairs, _unknown;

        private readonly record struct Offer(Nation Country, float Capacity, float Available, bool Listed);
        private const float Dust = .0001f;

        internal SupplyLedger(Campaign campaign, Commodity good, Func<string, string, StreamWriter> open)
        {
            if (BuyerTraceSink != null || campaign.TradeLedger != null)
                throw new InvalidOperationException("Run the supply ledger separately from other buyer traces.");
            _world = campaign;
            _work = Workspace(campaign);
            _good = good;
            _orders = open("orders", "day,buyer,gap,access,ceiling,desk,allowed,guaranteed,blocked_factor,defcon_factor,rationed,price_rejections,routed,grey,received,missing,reachable");
            _offers = open("offers", "day,seller,spare,access,reserve,retained,capacity,listed,price,sold,unused");
            _gaps = open("gaps", "day,buyer,seller,missing,unused,received_from_seller,cause");
            campaign.TradeLedger = this;
            BuyerTraceSink = Observe;
        }

        // One worker routes a given good. Read its traces only after all
        // workers have joined. The sink also sees other goods on other threads.
        private void Observe(BuyerTrace trace)
        {
            if (trace.Good == _good) _bids.Add(trace.NationId, trace);
        }

        internal void Record()
        {
            int index = Array.IndexOf(CommodityCatalog.Snapshot.AllGoods, _good);
            if (index < 0) throw new InvalidDataException("The selected good left the catalogue.");
            var book = _work.CommodityBuffers[index];
            _direct.Clear();
            _bought.Clear();
            _sold.Clear();
            _unsold.Clear();
            for (int i = 0; i < book.Deltas.Count; i++) RecordTrade(book.Pool[i]);
            foreach (var n in _work.TradingNations)
                if (n.Market.TryGetValue(_good, out var q) && q.Production > q.Demand)
                    RecordSeller(n, q, book);
            foreach (var n in _work.TradingNations)
                if (n.Market.TryGetValue(_good, out var q) && q.Production < q.Demand)
                    RecordBuyer(n, q, book);
            _bids.Clear();
            _weeks++;
        }

        private int Day => _world.ElapsedDays;

        private void RecordTrade(TradeRoute leg)
        {
            var seller = _work.NationByIdDense[leg.SellerId];
            var buyer = _work.NationByIdDense[leg.BuyerId];
            float price = seller.Market[_good].Price;
            if (leg.Commodity != _good || !float.IsFinite(leg.Volume) || leg.Volume <= 0 ||
                leg.Value != leg.Volume * MathF.Max(.0001f, price) || seller == buyer ||
                Blocked(buyer, seller) != null || !TradeDesk.PriceIsAcceptable(buyer, seller, _good, price))
                throw new InvalidDataException($"Invalid delivery {seller.Tag} to {buyer.Tag} at day {Day}.");
            var pair = (buyer.Id, seller.Id);
            _direct[pair] = _direct.GetValueOrDefault(pair) + leg.Volume;
            _bought[buyer.Id] = _bought.GetValueOrDefault(buyer.Id) + leg.Volume;
            _sold[seller.Id] = _sold.GetValueOrDefault(seller.Id) + leg.Volume;
            _purchases++;
        }

        private void RecordSeller(Nation n, MarketQuote q, CommodityBuffer book)
        {
            float spare = q.Production - q.Demand;
            float access = _work.ExportAccessById[n.Id];
            float reserve = TradeDesk.ForGood(n, _good, TradeDesk.ExportReserve);
            float capacity = Exportable(q, access, reserve);
            float retained = Exportable(q, access, 0) - capacity;
            CheckBounds(n, _sold.GetValueOrDefault(n.Id), q.Exports, capacity, spare);
            int seat = book.SellerIds.IndexOf(n.Id);
            float left = MathF.Max(0, capacity - q.Exports);
            if (seat >= 0) Match(n, book.SellerCapacity[seat], left);
            if (spare - q.Exports > Dust) _unsold.Add(new Offer(n, capacity, left, seat >= 0));
            _offers.WriteLine(FormattableString.Invariant(
                $"{Day},{n.Id},{spare:R},{access:R},{reserve:R},{retained:R},{capacity:R},{(seat >= 0 ? 1 : 0)},{q.Price:R},{q.Exports:R},{left:R}"));
        }

        private void RecordBuyer(Nation n, MarketQuote q, CommodityBuffer book)
        {
            float gap = q.Demand - q.Production;
            float access = _work.ImportAccessById[n.Id];
            float ceiling = _work.CeilingById[n.Id];
            float desk = TradeDesk.ForGood(n, _good, TradeDesk.ImportCeiling);
            float allowed = Importable(q, access, ceiling, desk);
            float guaranteed = book.GuaranteedTake.GetValueOrDefault(n.Id);
            float routed = _bought.GetValueOrDefault(n.Id);
            var bid = _bids.GetValueOrDefault(n.Id);
            float grey = bid?.GreyImported ?? 0;
            if (bid != null)
            {
                Match(n, bid.Bought + guaranteed, routed);
                Match(n, bid.Sought + guaranteed, allowed);
            }
            else if (book.SellerIds.Count == 0)
                grey = MathF.Max(0, allowed - guaranteed) * M.Clamp01(GreyMarketAccess * _world.Defines.WorldMarketAccess);
            else if (allowed - guaranteed > Dust) throw new InvalidDataException($"Unrecorded bid {n.Tag} at {Day}.");
            CheckBounds(n, routed + grey, q.Imports, allowed, gap);
            float missing = MathF.Max(0, gap - q.Imports);
            _orders.WriteLine(FormattableString.Invariant(
                $"{Day},{n.Id},{gap:R},{access:R},{ceiling:R},{desk:R},{allowed:R},{guaranteed:R},{bid?.BlockedFactor:R},{bid?.DefconFactor:R},{bid?.Rationed:R},{bid?.PriceRefused:R},{routed:R},{grey:R},{q.Imports:R},{missing:R},{bid?.SellersReachable}"));
            if (missing <= Dust) return;
            foreach (var offer in _unsold) RecordPair(n, bid, allowed - q.Imports, missing, offer);
        }

        private void RecordPair(Nation n, BuyerTrace bid, float room, float missing, Offer offer)
        {
            int seller = offer.Country.Id;
            float received = _direct.GetValueOrDefault((n.Id, seller));
            string cause = FirstBarrier(n, bid, room, offer);
            if (cause == "unresolved") _unknown++;
            _pairs++;
            _gaps.WriteLine(FormattableString.Invariant(
                $"{Day},{n.Id},{seller},{missing:R},{offer.Available:R},{received:R},{cause}"));
        }

        // A pair can have more than one limitation. Keep raw factors in the
        // two ledgers and report the first obstacle, never sum gaps over pairs.
        private string FirstBarrier(Nation buyer, BuyerTrace bid, float room, Offer offer)
        {
            var seller = offer.Country;
            if (Blocked(buyer, seller) is { } stop) return stop;
            if (room <= Dust) return "import_limit";
            if (offer.Capacity <= Dust) return "export_limit";
            if (offer.Available <= Dust) return "sold_out";
            if (!offer.Listed) return "outside_pool";
            if (!TradeDesk.PriceIsAcceptable(buyer, seller, _good, seller.Market[_good].Price)) return "price";
            if (Affinity(_world, buyer, seller, _good, _work) <= Dust) return "preference";
            if (bid == null) return "unresolved";
            float requested = bid.Sought * bid.BlockedFactor * bid.DefconFactor;
            if (requested - bid.Rationed <= Dust) return "below_lot";
            if (bid.Rationed > Dust) return "ration";
            if (bid.BlockedFactor < 1f) return "blocked_share";
            if (bid.DefconFactor < 1f) return "global_limit";
            return "unresolved";
        }

        private string Blocked(Nation buyer, Nation seller)
        {
            var tie = CampaignDiplomacy.Peek(_world, buyer.Id, seller.Id);
            if (tie?.Stance == DiplomaticStance.AtWar) return "war";
            if (tie is { EmbargoByA: true } or { EmbargoByB: true }) return "embargo";
            return PartnerForbidden(buyer, seller, _good, _work) ? "partner_rule" : null;
        }

        private static void Match(Nation n, float expected, float actual)
        {
            if (!float.IsFinite(expected - actual) || MathF.Abs(expected - actual) > Dust * MathF.Max(1f, MathF.Abs(expected)))
                throw new InvalidDataException($"Unbalanced trade account for {n.Tag}: {expected:R} vs {actual:R}.");
        }

        private static void CheckBounds(Nation n, float total, float reported, float allowed, float physical)
        {
            Match(n, total, reported);
            Match(n, total, Math.Clamp(total, 0, allowed));
            Match(n, allowed, Math.Clamp(allowed, 0, physical));
        }

        public void Dispose()
        {
            BuyerTraceSink = null;
            _world.TradeLedger = null;
            _orders.Dispose();
            _offers.Dispose();
            _gaps.Dispose();
            Console.WriteLine($"SUPPLY_AUDIT weeks={_weeks} purchases={_purchases} pairs={_pairs} unresolved={_unknown}");
        }
    }
}
