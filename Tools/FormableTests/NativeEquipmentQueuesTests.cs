// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;
using Claim = DealOrForce.Simulation.Kernels.NativeEquipment.DailyClaim;
using Depot = DealOrForce.Simulation.Kernels.NativeEquipment.Depot;
using Rates = DealOrForce.Simulation.Kernels.NativeEquipment.DeliveryRates;
using Request = DealOrForce.Simulation.Kernels.NativeEquipment.Request;

internal static class NativeEquipmentQueuesTests
{
    [TestSuite("--native-equipment-queues-only", IncludeInDefaultRun = false,
        Description = "Interleaved equipment requests, national ledgers, live stockpile keys and two waves.")]
    public static void Run()
    {
        var old = (NativeKernelsLoader.EnableEquipment, NativeEquipment.EnableQueues,
            NativeKernelsLoader.EnableStockpiles, NativeKernelsLoader.StockpilesAllSizes,
            NativeKernelsLoader.SimulateUnavailableForTests, Campaign.StageOverdueOverride);
        try
        {
            Campaign.StageOverdueOverride = static () => false;
            NativeKernelsLoader.SimulateUnavailableForTests = false;
            NativeKernelsLoader.EnableEquipment = NativeEquipment.EnableQueues = true;
            Require(NativeEquipment.QueueLayout, "ABI layout");
            var available = NativeEquipment.TryQueueExport(out var run);
            if (Environment.GetEnvironmentVariable("DOF_REQUIRE_NATIVE_KERNELS") == "1")
                Require(available, NativeKernelsLoader.Diagnostic);
            if (available)
            {
                RandomQueues(run);
                InvalidRequests(run);
            }
            CompareCampaigns(false, false);
            CompareCampaigns(false, true);
            CompareCampaigns(true, false);
            CompareCampaigns(true, true);
            ChangingGoods();
            NativeKernelsLoader.SimulateUnavailableForTests = true;
            Require(!NativeEquipment.TryQueueExport(out _), "missing library");
            CompareCampaigns(false, false);
            Console.WriteLine($"PASS equipment daily native={available}, queues={(available ? 20000 : 0)}, " +
                "owner isolation, shortage, shared stock, altered goods, second wave and fallback");
        }
        finally
        {
            (NativeKernelsLoader.EnableEquipment, NativeEquipment.EnableQueues,
                NativeKernelsLoader.EnableStockpiles, NativeKernelsLoader.StockpilesAllSizes,
                NativeKernelsLoader.SimulateUnavailableForTests, Campaign.StageOverdueOverride) = old;
        }
    }

    private static void RandomQueues(nint run)
    {
        const int owners = 100;
        var random = new Random(840737);
        var c = new Campaign(452);
        var depots = new Depot[owners];
        var claims = new List<Claim>();
        var requests = new List<Request>();
        var buffer = new Request[owners * 12];
        for (int pass = 0; pass < 200; pass++)
        {
            var rates = new Rates { Daily = random.NextSingle() * .65f,
                Baseline = random.NextSingle() * .17f, Combat = random.NextSingle() * 1.4f };
            claims.Clear();
            for (int i = 0; i < owners; i++)
            {
                ref var d = ref depots[i];
                d = new Depot { NationId = i * 173, Spending = random.NextSingle() * .21f,
                    Electronics = random.NextSingle() * 1.45f - .15f };
                for (int g = 0; g < 4; g++)
                    d.Available[g] = (i + g) % 17 == 0 ? 0d : random.NextDouble() * 1.8d;
                int length = 1 + random.Next(12);
                for (int j = 0; j < length; j++)
                {
                    var r = new Claim
                    {
                        Owner = i, ArmyId = 3 + j * 7, Index = claims.Count, Combat = random.Next(2),
                        Divisions = .1f + random.NextSingle() * 7f, Equipment = random.NextSingle(),
                        Supply = random.NextSingle() * 1.25f, Priority = random.NextSingle() * 1.5f
                    };
                    for (int g = 0; g < 4; g++)
                        r.Kit[g] = random.Next(3) == 0 ? 0 : random.NextSingle() * 2f;
                    r.Kit[j % 4] = .25f;
                    if (c.Armies.Count <= r.Index) c.Armies.Add(new Army());
                    c.Armies[r.Index].Equipment = r.Equipment;
                    claims.Add(r);
                }
            }
            random.Shuffle(CollectionsMarshal.AsSpan(claims));
            var original = (Depot[])depots.Clone();
            Require(NativeEquipment.TryQueues(run, rates, CollectionsMarshal.AsSpan(claims), depots, buffer), "dispatch");
            int offset = 0;
            var spent = new double[4];
            for (int owner = 0; owner < owners; owner++)
            {
                requests.Clear();
                ref var d = ref original[owner];
                for (int g = 0; g < 4; g++) spent[g] = d.Available[g];
                foreach (var r in claims)
                {
                    if (r.Owner != owner) continue;
                    var limit = Math.Max(0f, rates.Daily) *
                        Math.Clamp(d.Spending / MathF.Max(.01f, rates.Baseline), 0f, 2.5f) *
                        Math.Clamp(.35f + .65f * d.Electronics, .35f, 1f) *
                        Math.Clamp(r.Supply, 0f, 1f) * r.Priority *
                        (r.Combat == 1 ? Math.Clamp(rates.Combat, 0f, 1f) : 1f);
                    requests.Add(new Request { ArmyId = r.ArmyId, Index = r.Index, Divisions = r.Divisions,
                        Equipment = r.Equipment, Kit = r.Kit, Left = Math.Min(1f - r.Equipment, limit) });
                }
                requests.Sort(static (a, b) => a.ArmyId.CompareTo(b.ArmyId));
                var rows = CollectionsMarshal.AsSpan(requests);
                EquipmentLogistics.Allocate(rows, spent);
                EquipmentLogistics.ApplyManaged(c, rows, spent);
                Require(depots[owner].NationId == d.NationId && depots[owner].First == offset, "independent prefix");
                foreach (ref readonly var row in rows)
                {
                    var output = buffer[offset++];
                    Require(row.ArmyId == output.ArmyId && row.Index == output.Index, "army order");
                    Exact(row.Left, output.Left, "unfulfilled remainder");
                    Exact(row.Given, output.Given, "issued share");
                    Exact(c.Armies[row.Index].Equipment, output.Equipment, "actual rounded delivery");
                }
                Require(depots[owner].End == offset, "independent end");
                for (int g = 0; g < 4; g++) Exact(spent[g], depots[owner].Available[g], "charged item");
            }
        }
    }

    private static void InvalidRequests(nint run)
    {
        var rates = new Rates { Daily = .5f, Baseline = .05f, Combat = .5f };
        var claims = new Claim[3];
        var depots = new Depot[2];
        var output = new Request[3];
        for (int i = 0; i < depots.Length; i++)
        {
            depots[i] = new Depot { NationId = i, Spending = .06f, Electronics = 1f };
            depots[i].Available[0] = 1 + i;
        }
        for (int i = 0; i < claims.Length; i++)
        {
            claims[i] = new Claim { ArmyId = 1, Owner = i == 0 ? 0 : 1, Divisions = 1, Supply = 1, Priority = 1 };
            claims[i].Kit[0] = 1f;
        }
        void Reject(string reason)
        {
            Require(!NativeEquipment.TryQueues(run, rates, claims, depots, output), reason);
            Require(depots[0].Available[0] == 1 && depots[1].Available[0] == 2, "atomic rejection");
        }
        Reject("duplicate army in the second queue");
        claims[2].ArmyId = 2;
        claims[2].Owner = -1;
        Reject("invalid owner");
        claims[2].Owner = 1;
        claims[2].Kit[0] = 0;
        Reject("free kit");
        claims[2].Kit[0] = 1;
        claims[2].Supply = float.NaN;
        Reject("non-finite supply");
    }

    private static Campaign World(bool shared)
    {
        var c = EquipmentReplenishmentTests.Fixture();
        c.Armies.Clear();
        // Eight eligible rows on one side and six on the other. An old DLL
        // should still issue the first queue, leaving the small one managed.
        for (int i = 17; i >= 0; i--)
            c.Armies.Add(new Army
            {
                Id = 1 + i, NationId = i % 2, ProvinceId = i % 2 == 0 ? 2 : 3,
                StateMapIndex = 1002 + i % 2, TemplateId = "line_infantry",
                Equipment = .21f + .01f * i, Divisions = 1 + i % 3, Strength = 1f,
                Personnel = 15_000, MaxPersonnel = 15_000, SupplyLevel = .8f,
                ReinforcementPriority = (ReinforcementPriority)(i % 3),
                BattleId = i % 4 == 0 ? 42 : -1, CutOff = i is 3 or 7 or 11, EmbarkedFleetId = i == 4 ? 1 : -1
            });
        c.Nations[0].Stockpiles["ARMS"] = .15f;
        c.Nations[1].Stockpiles["arms"] = 0f;
        c.Nations[0].Market[Commodity.Electronics] = new MarketQuote { Commodity = Commodity.Electronics, Satisfaction = .41f };
        if (shared) c.Nations[1].Stockpiles = c.Nations[0].Stockpiles;
        var eligible = c.Armies.Where(a => EquipmentLogistics.DailyLimit(c, a) > 0f);
        Require(eligible.Count(a => a.NationId == 0) == 8 && eligible.Count(a => a.NationId == 1) == 6,
            "mixed legacy dispatch sizes");
        return c;
    }

    private static void CompareCampaigns(bool shared, bool full)
    {
        Campaign Run(bool enabled)
        {
            NativeKernelsLoader.EnableEquipment = NativeEquipment.EnableQueues = enabled;
            NativeKernelsLoader.EnableStockpiles = NativeKernelsLoader.StockpilesAllSizes = enabled;
            var c = World(shared);
            var rng = c.Random.State;
            void Day()
            {
                if (full) StrategicStockpiles.TickDay(c);
                else EquipmentLogistics.ReplenishDay(c);
            }
            Day();
            if (!shared && !full)
            {
                Require(c.Nations[0].DailyEquipmentReplacement.GetValueOrDefault("Arms") > 0, "funded owner");
                Require(c.Nations[1].DailyEquipmentReplacement.Count == 0, "empty owner");
            }
            c.Nations[1].Stockpiles["Arms"] = .24f;
            c.Nations[0].MilitarySpending = .01f;
            c.Defines.EquipmentCombatDeliveryShare = 0f;
            c.Armies.Reverse();
            c.Armies[1].BattleId = -1;
            c.Armies.Add(new Army { Id = 61, NationId = 1, ProvinceId = 3, StateMapIndex = 1003,
                Equipment = .994f, Divisions = 2f, SupplyLevel = 1, TemplateId = "line_infantry" });
            Day();
            Require(c.Random.State == rng, "random state");
            return c;
        }
        var expected = Run(false);
        var actual = Run(true);
        Require(CampaignFingerprint.Of(expected) == CampaignFingerprint.Of(actual), "two-wave fingerprint");
        for (int i = 0; i < actual.Armies.Count; i++)
            Exact(expected.Armies[i].Equipment, actual.Armies[i].Equipment, "two-wave army");
        foreach (var n in expected.Nations)
        {
            var other = actual.NationById(n.Id);
            Compare(n.Stockpiles, other.Stockpiles);
            Compare(n.StockpileCoverage, other.StockpileCoverage);
            Compare(n.DailyStockpileBurn, other.DailyStockpileBurn);
            Compare(n.DailyStockpileGain, other.DailyStockpileGain);
            Compare(n.DailyEquipmentReplacement, other.DailyEquipmentReplacement);
        }
    }

    private static void ChangingGoods()
    {
        var prior = StrategicStockpiles.TrackedGoods[4];
        var slot = EquipmentLogistics.Goods[0];
        var oldClock = Campaign.StageOverdueOverride;
        try
        {
            var c = World(false);
            StrategicStockpiles.TickDay(c);
            c.Defines.StockpileSurplusCaptureShare = 1f;
            for (int i = 2; i < 9; i++)
                c.AddNation(new Nation { Tag = "EQ" + i, MapIndex = 100 + i, Population = 1_000_000,
                    Gdp = 100, MilitarySpending = .06f, StockpilesSeeded = true });
            c.Nations[7].Market[Commodity.Machinery] = new MarketQuote
                { Commodity = Commodity.Machinery, Production = 14f, Satisfaction = 1f };
            Campaign.StageOverdueOverride = static () => true;
            using var paused = StrategicStockpiles.TickDayStages(c).GetEnumerator();
            while (c.Nations[6].DailyStockpileGain.Count == 0)
                Require(paused.MoveNext(), "suspend between storage batches");
            Require(c.Nations[7].DailyStockpileGain.Count == 0, "country 7 has not yet been charged");
            StrategicStockpiles.TrackedGoods[4] = "ma_chine-RY";
            while (paused.MoveNext()) { }
            Exact(2f, c.Nations[7].DailyStockpileGain["ma_chine-RY"], "rebound mod alias");
            StrategicStockpiles.TrackedGoods[4] = prior;
            EquipmentLogistics.Goods[0] = "aRmS";
            CompareCampaigns(false, false);
        }
        finally
        {
            Campaign.StageOverdueOverride = oldClock;
            EquipmentLogistics.Goods[0] = slot;
            StrategicStockpiles.TrackedGoods[4] = prior;
        }
    }

    private static void Compare(Dictionary<string, float> expected, Dictionary<string, float> actual)
    {
        Require(expected.Keys.SequenceEqual(actual.Keys), "goods order");
        foreach (var (key, value) in expected) Exact(value, actual[key], key);
    }

    private static void Exact(double expected, double actual, string label) =>
        Require(BitConverter.DoubleToInt64Bits(expected) == BitConverter.DoubleToInt64Bits(actual), label);

    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("equipment queues " + detail);
    }
}
