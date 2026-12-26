// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;
using Offer = DealOrForce.Simulation.Kernels.NativeTradeWeek.Offer;
using Book = DealOrForce.Simulation.Kernels.NativeTradeWeek.OrderBook;
using Endpoint = DealOrForce.Simulation.Kernels.NativeTradeWeek.Endpoint;

internal static class NativeTradeWeekTests
{
    [TestSuite("--native-trade-week-only", IncludeInDefaultRun = false,
        Description = "Seller ties, rationing, guaranteed deliveries, partner scores and paused trade weeks.")]
    public static void Run()
    {
        var old = (NativeTradeWeek.Enabled, NativeKernelsLoader.EnableTradeDefault,
            NativeKernelsLoader.SimulateUnavailableForTests, DeterministicParallel.ForceSerial,
            Campaign.StageOverdueOverride);
        try
        {
            NativeKernelsLoader.SimulateUnavailableForTests = false;
            NativeKernelsLoader.EnableTradeDefault = false;
            NativeTradeWeek.Enabled = true;
            Campaign.StageOverdueOverride = static () => false;
            Require(NativeTradeWeek.CompatibleLayout, "ABI layout");
            var offers = NativeTradeWeek.TryOffers(out var offerEntry);
            var affinity = NativeTradeWeek.TryAffinity(out var scoreEntry);
            if (Environment.GetEnvironmentVariable("DOF_REQUIRE_NATIVE_KERNELS") == "1")
                Require(offers && affinity, NativeKernelsLoader.Diagnostic);
            if (offers) OrderBooks(offerEntry);
            if (affinity) Scoring(scoreEntry);
            for (int i = 0; i < 8; i++)
                Require(CommodityCatalog.Override("ntw_good_" + i, "Export " + i, "", 1f, 0f, ""),
                    "additional commodity");
            Require(CommodityCatalog.All.Count() > 64, "multiple goods sharing a mask bit");
            TestCampaigns();
            NativeKernelsLoader.SimulateUnavailableForTests = true;
            Require(!NativeTradeWeek.TryOffers(out _) && !NativeTradeWeek.TryAffinity(out _), "missing host");
            Compare(Route(false, true, false), Route(true, false, false));
            Console.WriteLine($"PASS trade week offers={offers} affinity={affinity}, books={(offers ? 3000 : 0)}, " +
                "equal bids, tariffs, bans, 65+ goods, customs, save and resumed steps");
        }
        finally
        {
            (NativeTradeWeek.Enabled, NativeKernelsLoader.EnableTradeDefault,
                NativeKernelsLoader.SimulateUnavailableForTests, DeterministicParallel.ForceSerial,
                Campaign.StageOverdueOverride) = old;
            CommodityCatalog.ResetCatalog();
        }
    }

    private static void OrderBooks(nint run)
    {
        var random = new Random(63061);
        var offers = new Offer[127];
        var ids = new int[offers.Length];
        var keys = new float[offers.Length];
        Book book = default;
        for (int sample = 0; sample < 3000; sample++)
        {
            int length = 1 + random.Next(offers.Length);
            for (int j = 0; j < length; j++) offers[j] = Next(random, j, sample % 21 == 0);
            var rows = offers.AsSpan(0, length);
            Require(book.TryFill(run, rows, ids, keys), "order book call");
            VerifyBook(rows, book, ids, keys);
        }
        Require(!book.TryFill(run, offers, ids.AsSpan(1), keys), "short IDs");
        Require(!book.TryFill(run, offers, ids, MemoryMarshal.Cast<int, float>(ids.AsSpan())), "overlap");
        offers[^1].Demand = float.NaN;
        Require(!book.TryFill(run, offers, ids, keys), "nonfinite demand");
    }

    private static Offer Next(Random rng, int seat, bool tie) => new()
    {
        Nation = 3119 - seat * 11,
        Production = tie ? 3f : rng.NextSingle() * 7f,
        Demand = tie ? 0f : rng.NextSingle() * 7f,
        ExportAccess = tie ? 1f : rng.NextSingle() * 1.6f,
        ImportAccess = rng.NextSingle() * 1.8f,
        Ceiling = rng.NextSingle() * 1.3f,
        Reserve = tie ? 0f : rng.NextSingle(),
        ImportLimit = rng.NextSingle(),
        Priority = rng.NextSingle() * 1.5f
    };

    private static void VerifyBook(ReadOnlySpan<Offer> rows, Book book, int[] ids, float[] keys)
    {
        float weighted = 0, surplus = 0, pool = 0;
        int buyers = 0, index = 0;
        var quote = new MarketQuote();
        var sellers = new List<(int Id, float Amount)>();
        foreach (var row in rows)
        {
            quote.Production = row.Production;
            quote.Demand = row.Demand;
            if (quote.Production > quote.Demand) surplus += quote.Production - quote.Demand;
            float amount = TradeNetwork.Exportable(quote, row.ExportAccess, row.Reserve);
            if (amount > .0001f) sellers.Add((row.Nation, amount));
            float need = TradeNetwork.Importable(quote, row.ImportAccess, row.Ceiling, row.ImportLimit);
            if (need <= .0001f) continue;
            var key = -need * MathF.Max(.0001f, row.Priority);
            weighted -= key;
            Require(ids[buyers] == row.Nation, "buyer sequence");
            Exact(key, keys[buyers++]);
        }
        foreach (var (id, amount) in sellers.OrderByDescending(s => s.Amount).Take(24))
        {
            Require(id == book.Sellers[index].Nation, "stable seller sequence");
            Exact(amount, book.Sellers[index++].Capacity);
            pool += amount;
        }
        Require(index == book.SellerCount && buyers == book.BuyerCount, "book lengths");
        Exact(pool, book.Pool);
        Exact(surplus, book.Surplus);
        Exact(weighted > pool && weighted > .0001f ? pool / weighted : float.PositiveInfinity, book.Ration);
    }

    private static void Scoring(nint run)
    {
        var random = new Random(82442);
        var members = Enumerable.Range(0, 79).Select(i => new Endpoint
        {
            Slot = i, Reach = random.NextSingle() * 2f, Customs = i % 3 == 0 ? 0UL : 1UL << (i % 7)
        }).ToArray();
        int cells = members.Length * members.Length;
        var distance = new float[cells];
        var flags = new byte[cells];
        var scores = new float[cells];
        var expected = new float[cells];
        for (int i = 0; i < cells; i++)
        {
            distance[i] = random.NextSingle() * 21221f;
            flags[i] = (byte)random.Next(32);
            scores[i] = random.NextSingle() * 440f - 220f;
            var buyer = members[i / members.Length];
            var seller = members[i % members.Length];
            expected[i] = Score(buyer, seller, flags[i], scores[i], distance[i]);
        }
        var batch = new NativeTradeWeek.AffinitySlice
        {
            Buyers = members, Sellers = members, Distances = distance, DistanceStride = members.Length,
            Flags = flags, Scores = scores, Inside = 1.21f, Outside = .81f, HalfReach = 4200f
        };
        Require(batch.TryScore(run), "partner scores");
        for (int i = 0; i < cells; i++) Exact(expected[i], scores[i]);
        Require(!(batch with { Scores = distance }).TryScore(run), "aliased distances");
        Require(!(batch with { Scores = scores.AsSpan(1) }).TryScore(run), "short score buffer");
        members[^1].Slot = -1;
        Require(!batch.TryScore(run), "negative distance slot");
    }

    private static float Score(Endpoint buyer, Endpoint seller, byte flags, float opinion, float km)
    {
        if ((flags & NativeTradeWeek.Unused) != 0) return 0f;
        if ((flags & NativeTradeWeek.Blocked) != 0) return -1f;
        var score = M.Clamp(1f + opinion / 160f, .35f, 1.65f);
        if ((flags & NativeTradeWeek.Allied) != 0) score *= 1.30f;
        else if ((flags & NativeTradeWeek.Rival) != 0) score *= .68f;
        if (buyer.Customs != 0) score *= (buyer.Customs & seller.Customs) != 0 ? 1.21f : .81f;
        if ((flags & NativeTradeWeek.Border) != 0) return score;
        float span = km / 4200f;
        return score * ((1f / (1f + span * span)) * ((buyer.Reach + seller.Reach) * .5f));
    }

    private static Campaign World()
    {
        const int count = 52, width = count * 6;
        var c = new Campaign(45331) { ScenarioId = "trade_week" };
        var goods = CommodityCatalog.All.ToArray();
        for (int i = 0; i < count; i++)
        {
            var n = c.AddNation(new Nation { Tag = "TW" + i, Name = "Port " + i, MapIndex = 701 + i,
                Population = 1_000_000, Gdp = 100, Treasury = 30, CapitalStateMapIndex = 3001 + i });
            c.States.Add(new ScenarioState { Id = "tw_" + i, NationId = n.Tag, NationMapIndex = n.MapIndex,
                MapIndex = 3001 + i, Population = 1_000_000 });
            for (int g = 0; g < goods.Length; g++)
            {
                bool seller = (i + g) % 3 == 0;
                if (goods[g] == Commodity.Food) seller = i % 2 == 1;
                n.Market[goods[g]] = new MarketQuote { Commodity = goods[g], Price = 1f + i % 5,
                    Production = seller ? 12 : 0, Demand = seller ? 2 : 5 + i % 4 };
            }
        }
        var states = Enumerable.Range(0, width * 2).Select(i => (ushort)(3001 + i % width / 6)).ToArray();
        var owners = Enumerable.Range(0, width * 2).Select(i => (ushort)(701 + i % width / 6)).ToArray();
        c.AttachProvinceTopology(ProvinceTopology.Build(states, owners, width, 2, _ => false));
        c.SetPlayer(0);
        foreach (var n in c.Nations)
        {
            n.CapitalLatitude = n.Id - 25;
            n.CapitalLongitude = n.Id * 4 - 110;
        }
        ConfigureTrade(c);
        return c;
    }

    private static void ConfigureTrade(Campaign c)
    {
        var f = Commodity.Food;
        var terms = new TradeTerms { Years = 5, CutA = 1, GuarantorId = 1,
            GuaranteeGood = CommodityCatalog.IdOf(f), GuaranteeShare = .5f };
        Require(TradeTerms.Sanitize(terms, 0, 1).Length == 0, "valid guarantee");
        var pair = CampaignDiplomacy.Get(c, 0, 1);
        pair.TradeAgreement = true;
        pair.Trade = terms;
        CampaignDiplomacy.Get(c, 0, 3).EmbargoByA = true;
        CampaignDiplomacy.Get(c, 2, 5).Stance = DiplomaticStance.AtWar;
        CampaignDiplomacy.Get(c, 6, 11).Stance = DiplomaticStance.Allied;
        CampaignDiplomacy.Get(c, 7, 8).Opinion = -50;
        c.Nations[1].TradeSettings[TradeDesk.GoodKey(f, TradeDesk.ExportReserve)] = .35f;
        c.Nations[2].TradeSettings[TradeDesk.PartnerKey(c.Nations[3].Tag, f, TradeDesk.Forbid)] = 1;
        c.Nations[4].TradeSettings[TradeDesk.GoodKey(f, TradeDesk.ImportPriority)] = 1.45f;
        c.Nations[6].TradeSettings[TradeDesk.GoodKey(f, TradeDesk.PriceCeiling)] = .25f;
        c.Organizations.Add(new InternationalOrganization
        {
            Id = 101, DoctrineId = c.Defines.CustomsUnionDoctrine, Members = new List<int> { 2, 3, 5 }
        });
    }

    private static Campaign Route(bool enabled, bool serial, bool pause)
    {
        NativeTradeWeek.Enabled = enabled;
        DeterministicParallel.ForceSerial = serial;
        var c = World();
        var rng = c.Random.State;
        if (!pause) TradeNetwork.Route(c);
        else
        {
            using var flow = TradeNetwork.RouteStages(c).GetEnumerator();
            Require(flow.MoveNext(), "suspend after preparation");
            c.Nations[3].Market[Commodity.Food].Production += 44;
            CampaignDiplomacy.Get(c, 0, 3).EmbargoByA = false;
            c.Nations[0].TradeSettings[TradeDesk.GoodKey(Commodity.Food, TradeDesk.ImportCeiling)] = .4f;
            TradeNetwork.Route(World());
            while (flow.MoveNext()) { }
        }
        Require(c.TradeRoutes.Count > 10 && c.Random.State == rng, "deterministic trade routes");
        Require(c.TradeRoutes.Any(r => r.Commodity == Commodity.Food && r.BuyerId == 0 && r.SellerId == 1),
            "guarantee accounted for before the public queue");
        return c;
    }

    private static void TestCampaigns()
    {
        var legacy = Route(false, true, false);
        var rust = Route(true, false, false);
        Compare(legacy, rust);
        Compare(Route(false, false, true), Route(true, true, true));
        var payload = SaveSystem.ExportNetworkSnapshot(rust, "trade-week");
        Campaign Restore(bool native)
        {
            var restored = SaveSystem.ImportNetworkSnapshot(payload, "trade-week");
            Require(restored.Success, restored.Warning);
            var next = restored.Campaign;
            next.AttachProvinceTopology(rust.ProvinceMap.CloneForOverrides());
            NativeTradeWeek.Enabled = native;
            TradeNetwork.Route(next);
            return next;
        }
        Compare(Restore(false), Restore(true));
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
            foreach (var (good, quote) in n.Market)
            {
                Exact(quote.Imports, other.Market[good].Imports);
                Exact(quote.Exports, other.Market[good].Exports);
                Exact(quote.Relieved, other.Market[good].Relieved);
            }
        }
    }

    private static void Exact(float expected, float actual)
    {
        if (BitConverter.SingleToInt32Bits(expected) != BitConverter.SingleToInt32Bits(actual))
            throw new InvalidOperationException($"trade value {expected:R} vs {actual:R}");
    }

    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("trade week " + detail);
    }
}
