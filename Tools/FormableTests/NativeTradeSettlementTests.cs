// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

internal static class NativeTradeSettlementTests
{
    [TestSuite("--native-trade-settlement-only", IncludeInDefaultRun = false,
        Description = "Stable multi-seller purchases, policy edits, guarantees and ordered weekly settlement.")]
    public static void Run()
    {
        var old = (NativeTradeWeek.Enabled, NativeTradeSettlement.Enabled, NativeKernelsLoader.EnableTradeDefault,
            NativeKernelsLoader.SimulateUnavailableForTests, DeterministicParallel.ForceSerial,
            Campaign.StageOverdueOverride, TradeNetwork.BuyerTraceSink, TradeNetwork.PoolTraceSink);
        try
        {
            TradeNetwork.BuyerTraceSink = null;
            TradeNetwork.PoolTraceSink = null;
            Campaign.StageOverdueOverride = static () => false;
            NativeKernelsLoader.SimulateUnavailableForTests = false;
            NativeKernelsLoader.EnableTradeDefault = false;
            NativeTradeWeek.Enabled = NativeTradeSettlement.Enabled = true;
            Require(NativeTradeSettlement.CompatibleLayout, "ABI layout");
            bool available = NativeTradeSettlement.TryEntry(out var entry);
            if (Environment.GetEnvironmentVariable("DOF_REQUIRE_NATIVE_KERNELS") == "1")
                Require(available, NativeKernelsLoader.Diagnostic);
            if (available) CompareQueues(entry);
            var baseline = Route(false, true, false);
            var candidate = Route(true, false, false);
            Compare(baseline, candidate);
            Compare(Route(false, true, true), Route(true, true, true));
            Compare(Route(false, true, false, damaged: true), Route(true, false, false, damaged: true));
            TraceCallbacks();
            SavedWeek(candidate);
            NativeKernelsLoader.SimulateUnavailableForTests = true;
            Require(!NativeTradeSettlement.TryEntry(out _), "missing host");
            Compare(baseline, Route(true, false, false));
            Console.WriteLine($"PASS trade settlement native={available}, queues={(available ? 2000 : 0)}, " +
                "multi-range sales, cross-world pauses, embargoes, tariff cuts, prices, guarantees and save");
        }
        finally
        {
            (NativeTradeWeek.Enabled, NativeTradeSettlement.Enabled, NativeKernelsLoader.EnableTradeDefault,
                NativeKernelsLoader.SimulateUnavailableForTests, DeterministicParallel.ForceSerial,
                Campaign.StageOverdueOverride, TradeNetwork.BuyerTraceSink, TradeNetwork.PoolTraceSink) = old;
        }
    }

    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("trade settlement " + detail);
    }

    private static void Exact(float expected, float actual)
    {
        if (BitConverter.SingleToUInt32Bits(expected) != BitConverter.SingleToUInt32Bits(actual))
            throw new InvalidOperationException($"trade settlement {expected:R} vs {actual:R}");
    }

    // Independent reference for stable matching. Small integer quantities
    // keep the oracle exact. The campaign tests below cover bilateral rules,
    // unrepresentable floats, rationing, saves and changing conditions.
    private static void CompareQueues(nint entry)
    {
        var rng = new Random(1986);
        var batch = new NativeTradeSettlement.Batch();
        int[] left = new int[NativeTradeSettlement.Seats];
        float[] weights = new float[NativeTradeSettlement.MaxBuyers * NativeTradeSettlement.Seats];
        for (int pass = 0; pass < 2000; pass++)
        {
            int buyers = rng.Next(1, batch.Buyers.Length + 1);
            int seats = rng.Next(1, left.Length + 1);
            var frame = new NativeTradeSettlement.Frame
            {
                Buyers = buyers, Sellers = seats, Stride = seats, Cells = seats * buyers,
                AlertFactor = 1, WorldAccess = 1, GreyAccess = .25f,
                BasePrice = 1, Ration = float.PositiveInfinity
            };
            for (int s = 0; s < seats; s++)
            {
                left[s] = rng.Next(64);
                batch.Sellers[s] = new() { Nation = buyers + s, Column = s, Capacity = left[s], Access = 1 };
            }
            for (int i = 0; i < frame.Cells; i++) weights[i] = rng.Next(1, 5);
            for (int b = 0; b < buyers; b++)
                batch.Buyers[b] = new() { Nation = b, Row = b, Demand = rng.Next(1, 24), Access = 1, Ceiling = 1, Limit = 1 };
            Require(batch.TryRun(entry, frame, weights), $"queue {pass}");
            int next = 0;
            for (int b = 0; b < buyers; b++)
            {
                int need = (int)batch.Buyers[b].Demand;
                foreach (int seat in Enumerable.Range(0, seats).OrderByDescending(i => weights[b * seats + i]))
                {
                    if (need == 0) break;
                    int amount = Math.Min(need, left[seat]);
                    if (amount == 0) continue;
                    ref readonly var sale = ref batch.Deliveries[next++];
                    Require(sale.Seat == seat, "stable priority");
                    Exact(amount, sale.Volume);
                    Exact(0, sale.Cut);
                    left[seat] -= amount;
                    need -= amount;
                }
                Require(batch.Receipts[b].DeliveryEnd == next, "receipt boundary");
                Exact(need == 0 ? -1 : .25f * need, batch.Receipts[b].Grey);
            }
        }
    }

    private static Campaign World()
    {
        const int count = 173, width = count * 5;
        var c = new Campaign(719) { ScenarioId = "settlement" };
        var goods = CommodityCatalog.All.Prepend(Commodity.Food).Distinct().Take(12).ToArray();
        for (int i = 0; i < count; i++)
        {
            var n = c.AddNation(new Nation { Tag = "TS" + i, Name = "Settlement " + i,
                MapIndex = 900 + i, Population = 1_000_000, Gdp = 100, Treasury = 30,
                CapitalStateMapIndex = 5001 + i });
            c.States.Add(new ScenarioState
            {
                Id = "ts_" + i, NationId = n.Tag, NationMapIndex = n.MapIndex,
                MapIndex = 5001 + i, Population = 1_000_000,
                Buildings = { [BuildingKind.Infrastructure] = 4 }
            });
            for (int g = 0; g < goods.Length; g++)
            {
                // A rotating set of 24 sellers gives over 64 distinct matrix
                // columns and more than a full native range of buyers per good.
                bool seller = (i + count - (g * 23 % count)) % count < 24;
                var good = goods[g];
                n.Market[good] = new MarketQuote
                {
                    Commodity = good, Price = CommodityCatalog.Get(good).BasePrice * (.8f + i % 7 * .1f),
                    Production = seller ? 28f + i % 4 : 0f, Demand = seller ? 3f : 4f + i % 3
                };
            }
        }
        var states = Enumerable.Range(0, width * 2).Select(i => (ushort)(5001 + i % width / 5)).ToArray();
        var owners = Enumerable.Range(0, width * 2).Select(i => (ushort)(900 + i % width / 5)).ToArray();
        c.AttachProvinceTopology(ProvinceTopology.Build(states, owners, width, 2, _ => false));
        c.SetPlayer(0);
        foreach (var n in c.Nations)
        {
            n.CapitalLatitude = n.Id % 120 - 60;
            n.CapitalLongitude = n.Id * 2 - 170;
        }
        Terms(c);
        return c;
    }

    private static void Terms(Campaign c)
    {
        var good = Commodity.Food;
        var cut = CommodityCatalog.IdOf(good);
        var terms = new TradeTerms { Years = 5, CutA = .25f, CutB = .75f, GuarantorId = 0,
            GuaranteeGood = cut, GuaranteeShare = .5f, GoodsB = new[] { cut } };
        Require(TradeTerms.Sanitize(terms, 0, 25).Length == 0, "valid guarantee");
        var pair = CampaignDiplomacy.Get(c, 0, 25);
        pair.Trade = terms;
        pair.TradeAgreement = true;
        c.Nations[25].Market[good].Demand = 90f;
        c.Nations[3].TradeSettings[TradeDesk.GoodKey(good, TradeDesk.PriceFloor)] = 2f;
        c.Nations[26].TradeSettings[TradeDesk.GoodKey(good, TradeDesk.PriceCeiling)] = .95f;
        c.Nations[27].TradeSettings[TradeDesk.GoodKey(good, TradeDesk.ImportPriority)] = 1.5f;
        c.Nations[28].TradeSettings[TradeDesk.PartnerKey(c.Nations[6].Tag, good, TradeDesk.Forbid)] = 1;
        c.Nations[29].TradeSettings[TradeDesk.PartnerKey(c.Nations[7].Tag, TradeDesk.Preference)] = 2.5f;
        c.Nations[8].TradeSettings[TradeDesk.PartnerKey(c.Nations[31].Tag, good, TradeDesk.Forbid)] = 1;
        for (int id = 32; id < c.Nations.Count; id += 5)
        {
            CampaignDiplomacy.Get(c, id, 11).EmbargoByA = true;
            CampaignDiplomacy.Get(c, id, 12).Stance = DiplomaticStance.AtWar;
            var treaty = CampaignDiplomacy.Get(c, id, 9);
            treaty.TradeAgreement = true;
            treaty.Trade = new TradeTerms { Years = 5, CutA = 1f, CutB = .5f, GoodsB = new[] { cut } };
        }
    }

    private static Campaign Route(bool enabled, bool serial, bool pause, bool damaged = false)
    {
        NativeTradeSettlement.Enabled = enabled;
        DeterministicParallel.ForceSerial = serial;
        var c = World();
        var random = c.Random.State;
        if (damaged)
        {
            // The final buyer has a non-finite custom price limit. A fallback
            // here must not pay the valid, already applied first range twice.
            c.Nations[^1].Market[Commodity.Food].Demand = .05f;
            c.Nations[^1].TradeSettings[TradeDesk.GoodKey(Commodity.Food, TradeDesk.PriceCeiling)] = float.NaN;
        }
        if (pause) Resume(c);
        else TradeNetwork.Route(c);
        Require(c.Random.State == random && TradeNetwork.IndexReady(c), "complete deterministic week");
        Require(c.TradeRoutes.Any(t => t.Commodity == Commodity.Food && t.BuyerId == 25 && t.SellerId == 0),
            "first delivery under the guarantee");
        return c;
    }

    private static void Resume(Campaign c)
    {
        var f = Commodity.Food;
        using var week = TradeNetwork.RouteStages(c).GetEnumerator();
        Require(week.MoveNext(), "suspend after setup");
        c.Nations[6].Market[f].Production += 3;
        c.Nations[36].Market[f] = c.Nations[35].Market[f];
        var treaty = CampaignDiplomacy.Get(c, 32, 9);
        treaty.TradeAgreement = false;
        Require(week.MoveNext(), "suspend before first sale");
        treaty.Trade.CutB = .25f;
        c.Nations[26].TradeSettings[TradeDesk.GoodKey(f, TradeDesk.PriceCeiling)] = .85f;
        c.Nations[3].Market[f].Price *= 1.2f;
        Require(week.MoveNext(), "first buyer group");
        c.Nations[142].TradeSettings[TradeDesk.GoodKey(f, TradeDesk.ImportCeiling)] = .2f;
        TradeNetwork.Route(World());
        while (week.MoveNext()) { }
    }

    private static void Compare(Campaign expected, Campaign actual)
    {
        Require(expected.Random.State == actual.Random.State, "random state");
        Require(CampaignFingerprint.Of(expected) == CampaignFingerprint.Of(actual), "world fingerprint");
        Require(expected.TradeRoutes.Count == actual.TradeRoutes.Count, "route count");
        for (int i = 0; i < expected.TradeRoutes.Count; i++)
        {
            var a = expected.TradeRoutes[i];
            var b = actual.TradeRoutes[i];
            Require(a.BuyerId == b.BuyerId && a.SellerId == b.SellerId && a.Commodity == b.Commodity, "route order");
            Exact(a.Volume, b.Volume);
            Exact(a.Value, b.Value);
        }
        foreach (var n in expected.Nations)
        {
            var other = actual.NationById(n.Id);
            Exact(n.ImportValue, other.ImportValue);
            Exact(n.ExportValue, other.ExportValue);
            Require(n.TradePartners.SequenceEqual(other.TradePartners), "partner ledger");
            Require(TradeNetwork.RoutesTouching(expected, n.Id).Count ==
                TradeNetwork.RoutesTouching(actual, n.Id).Count, "touching index");
            foreach (var (good, quote) in n.Market)
            {
                Exact(quote.Imports, other.Market[good].Imports);
                Exact(quote.Exports, other.Market[good].Exports);
                Exact(quote.Relieved, other.Market[good].Relieved);
            }
        }
    }

    private static void SavedWeek(Campaign source)
    {
        var payload = SaveSystem.ExportNetworkSnapshot(source, "settlement");
        Campaign Restore(bool native)
        {
            var result = SaveSystem.ImportNetworkSnapshot(payload, "settlement");
            Require(result.Success, result.Warning);
            var restored = result.Campaign;
            restored.AttachProvinceTopology(source.ProvinceMap.CloneForOverrides());
            NativeTradeSettlement.Enabled = native;
            TradeNetwork.Route(restored);
            return restored;
        }
        Compare(Restore(false), Restore(true));
    }

    private static void TraceCallbacks()
    {
        Campaign Traced(bool native, List<TradeNetwork.BuyerTrace> events)
        {
            NativeTradeSettlement.Enabled = native;
            DeterministicParallel.ForceSerial = true;
            var c = World();
            TradeNetwork.BuyerTraceSink = trace =>
            {
                events.Add(trace);
                if (events.Count == 1) c.Nations[154].Market[Commodity.Food].Demand += 10;
            };
            try { TradeNetwork.Route(c); }
            finally { TradeNetwork.BuyerTraceSink = null; }
            return c;
        }
        var a = new List<TradeNetwork.BuyerTrace>();
        var b = new List<TradeNetwork.BuyerTrace>();
        Compare(Traced(false, a), Traced(true, b));
        Require(a.Count > 10 && a.Count == b.Count, "diagnostic callback count");
        for (int i = 0; i < a.Count; i++)
        {
            Require(a[i].NationId == b[i].NationId && a[i].Good == b[i].Good, "diagnostic order");
            Exact(a[i].Bought, b[i].Bought);
            Exact(a[i].BlockedFactor, b[i].BlockedFactor);
            Exact(a[i].Rationed, b[i].Rationed);
            Exact(a[i].GreyImported, b[i].GreyImported);
        }
    }
}
