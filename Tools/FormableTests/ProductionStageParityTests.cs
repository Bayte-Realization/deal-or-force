// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

/// <summary>
/// Standalone hardening &amp; parity tests for <see cref="NativeProductionStage"/>:
/// 1. Bit-exact parity (Native ON vs OFF) on real 2024 and 1986 multi-week worlds
///    (including active ProductionMethods, wartime conversion, ProductionLines, and shortages).
/// 2. Repeated <see cref="MarketSystem.Seed"/> with identical good count replaces cached quote instances.
/// 3. In-place single <see cref="MarketQuote"/> object replacement without changing Market.Count.
/// 4. Concurrent atomic catalog + version publication during <see cref="ProductionChains.Merge"/>
///    and <see cref="ProductionChains.ResetCatalog"/>.
/// 5. Pre-u16 bounds validation for oversized mod expressions (&gt;65,535 term factors and &gt;4,096 slots)
///    with clean C# fallback and zero ushort truncation.
/// </summary>
public static class ProductionStageParityTests
{
    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("ProductionStage: " + detail);
        Console.WriteLine("PASS ProductionStage: " + detail);
    }

    [TestSuite("--production-stage-only", Order = 4150, IncludeInDefaultRun = false,
        Description = "Hardened ProductionStage parity, MarketSystem.Seed quote replacement, atomic catalog & u16 bounds")]
    public static void Run()
    {
        var prevEnable = NativeKernelsLoader.EnableProductionStageDefault;
        try
        {
            Check(NativeKernelsLoader.HasCapability(NativeKernelsLoader.CapProductionStage),
                $"CapProductionStage available (caps=0x{NativeKernelsLoader.Capabilities:X}, path={NativeKernelsLoader.LoadedPath})");

            VerifyScenarioBitExactParity("2024", 42, days: 21);
            VerifyScenarioBitExactParity("1986", 42, days: 21);
            VerifyRepeatedSeedReplacesQuoteReferences();
            VerifyInPlaceQuoteReplacementDetected();
            VerifyConcurrentAtomicCatalogReload();
            VerifyOversizedModExpressionBoundsAndFallback();
        }
        finally
        {
            NativeKernelsLoader.EnableProductionStageDefault = prevEnable;
            ProductionChains.ResetCatalog();
        }
    }

    private static Campaign CreateScenario(string scenarioId, int seed)
    {
        if (scenarioId == "2024") return Campaign.CreateBootstrap(seed);
        var entry = ScenarioLibrary.Discover(Array.Empty<string>(), "").First(e => e.Id == scenarioId);
        return ScenarioLibrary.Create(entry, seed);
    }

    private static void VerifyScenarioBitExactParity(string scenarioId, int seed, int days)
    {
        NativeKernelsLoader.EnableProductionStageDefault = true;
        var nativeWorld = CreateScenario(scenarioId, seed);
        nativeWorld.IsPaused = false;

        NativeKernelsLoader.EnableProductionStageDefault = false;
        var managedWorld = CreateScenario(scenarioId, seed);
        managedWorld.IsPaused = false;

        // Exercise ProductionMethods + war conversion + ProductionLines on the largest active economy.
        ActivateRichProductionFeatures(nativeWorld);
        ActivateRichProductionFeatures(managedWorld);

        for (var d = 0; d < days; d++)
        {
            NativeKernelsLoader.EnableProductionStageDefault = true;
            nativeWorld.TickDay();
            NativeKernelsLoader.EnableProductionStageDefault = false;
            managedWorld.TickDay();
        }

        Check(nativeWorld.States.Count == managedWorld.States.Count, $"{scenarioId} state count matches");
        for (var i = 0; i < nativeWorld.States.Count; i++)
        {
            var a = nativeWorld.States[i];
            var b = managedWorld.States[i];
            if (BitConverter.SingleToInt32Bits(a.RegionalOutputValue) != BitConverter.SingleToInt32Bits(b.RegionalOutputValue) ||
                BitConverter.SingleToInt32Bits(a.RegionalIntermediateBurn) != BitConverter.SingleToInt32Bits(b.RegionalIntermediateBurn))
            {
                throw new InvalidOperationException(
                    $"ProductionStage {scenarioId} state[{i}] '{a.Id}' mismatch: " +
                    $"gross {a.RegionalOutputValue:R} vs {b.RegionalOutputValue:R}, " +
                    $"burn {a.RegionalIntermediateBurn:R} vs {b.RegionalIntermediateBurn:R}");
            }
        }

        for (var i = 0; i < nativeWorld.Nations.Count; i++)
        {
            var na = nativeWorld.Nations[i];
            var nb = managedWorld.Nations[i];
            Check(na.Market.Count == nb.Market.Count, $"{scenarioId} nation {na.Tag} market count matches");
            foreach (var (good, qa) in na.Market)
            {
                var qb = nb.Market[good];
                if (BitConverter.SingleToInt32Bits(qa.Production) != BitConverter.SingleToInt32Bits(qb.Production) ||
                    BitConverter.SingleToInt32Bits(qa.Demand) != BitConverter.SingleToInt32Bits(qb.Demand))
                {
                    throw new InvalidOperationException(
                        $"ProductionStage {scenarioId} {na.Tag} {good} mismatch: " +
                        $"prod {qa.Production:R} vs {qb.Production:R}, dem {qa.Demand:R} vs {qb.Demand:R}");
                }
            }
        }

        var fpNative = CampaignFingerprint.Of(nativeWorld);
        var fpManaged = CampaignFingerprint.Of(managedWorld);
        Check(fpNative == fpManaged && nativeWorld.Random.State == managedWorld.Random.State,
            $"{scenarioId} {days}d bit-exact parity (fp={fpNative}, rng={nativeWorld.Random.State})");
    }

    private static void ActivateRichProductionFeatures(Campaign world)
    {
        var sample = world.ActiveNations.OrderByDescending(n => n.Gdp).FirstOrDefault();
        if (sample is null) return;
        foreach (var method in ProductionMethods.All)
        {
            if (method.IsDefault) continue;
            var key = method.Building.ToString();
            if (!sample.ActiveProductionMethods.ContainsKey(key))
                sample.ActiveProductionMethods[key] = method.Id;
        }
        sample.ProductionLines.Add(new ProductionLine { Good = Commodity.ConsumerGoods, Units = 2 });
        sample.ProductionLines.Add(new ProductionLine { Good = Commodity.Arms, Units = 2 });
        sample.ConvertedCivilianUnits = 4;
    }

    private static void VerifyRepeatedSeedReplacesQuoteReferences()
    {
        NativeKernelsLoader.EnableProductionStageDefault = true;
        var nativeWorld = Campaign.CreateBootstrap(42);
        var managedWorld = Campaign.CreateBootstrap(42);

        // Prime cache on week 1.
        MarketSystem.Prime(nativeWorld);
        NativeKernelsLoader.EnableProductionStageDefault = false;
        MarketSystem.Prime(managedWorld);
        NativeKernelsLoader.EnableProductionStageDefault = true;

        var targetNative = nativeWorld.ActiveNations.OrderByDescending(n => n.Gdp).First();
        var oldRefs = targetNative.Market.ToDictionary(kv => kv.Key, kv => kv.Value);
        var oldSnapshots = oldRefs.ToDictionary(kv => kv.Key, kv => (kv.Value.Production, kv.Value.Demand));
        var countBefore = targetNative.Market.Count;

        // Re-seed both worlds: nation.Market.Clear() + recreate exact same count of MarketQuote objects.
        MarketSystem.Seed(nativeWorld);
        NativeKernelsLoader.EnableProductionStageDefault = false;
        MarketSystem.Seed(managedWorld);
        NativeKernelsLoader.EnableProductionStageDefault = true;

        Check(targetNative.Market.Count == countBefore,
            $"repeated MarketSystem.Seed kept identical good count ({countBefore})");

        var targetManaged = managedWorld.NationById(targetNative.Id)!;
        var anyNonZero = false;
        foreach (var (good, oldQuote) in oldRefs)
        {
            var newQuote = targetNative.Market[good];
            var refQuote = targetManaged.Market[good];
            Check(!ReferenceEquals(oldQuote, newQuote),
                $"repeated Seed replaced MarketQuote reference for {good}");
            Check(BitConverter.SingleToInt32Bits(newQuote.Production) == BitConverter.SingleToInt32Bits(refQuote.Production) &&
                  BitConverter.SingleToInt32Bits(newQuote.Demand) == BitConverter.SingleToInt32Bits(refQuote.Demand),
                $"repeated Seed wrote live MarketQuote for {good} matching C#");
            Check(BitConverter.SingleToInt32Bits(oldQuote.Production) == BitConverter.SingleToInt32Bits(oldSnapshots[good].Production) &&
                  BitConverter.SingleToInt32Bits(oldQuote.Demand) == BitConverter.SingleToInt32Bits(oldSnapshots[good].Demand),
                $"old replaced MarketQuote for {good} was not mutated");
            if (newQuote.Production > 0f || newQuote.Demand > 0f) anyNonZero = true;
        }
        Check(anyNonZero, "repeated Seed produced non-zero market balance on live quotes");
    }

    private static void VerifyInPlaceQuoteReplacementDetected()
    {
        NativeKernelsLoader.EnableProductionStageDefault = true;
        var nativeWorld = Campaign.CreateBootstrap(42);
        var managedWorld = Campaign.CreateBootstrap(42);

        // Warm KernelBatchBuffers quote cache.
        MarketSystem.Prime(nativeWorld);
        NativeKernelsLoader.EnableProductionStageDefault = false;
        MarketSystem.Prime(managedWorld);
        NativeKernelsLoader.EnableProductionStageDefault = true;

        var targetNative = nativeWorld.ActiveNations.OrderByDescending(n => n.Gdp).First();
        var targetManaged = managedWorld.NationById(targetNative.Id)!;

        // Replace one MarketQuote object IN PLACE without changing Market.Count and without calling Seed.
        var staleQuote = targetNative.Market[Commodity.Food];
        var staleProdBefore = staleQuote.Production;
        var staleDemBefore = staleQuote.Demand;

        var replacementNative = new MarketQuote { Commodity = Commodity.Food, Price = 12.5f, Satisfaction = 0.65f };
        var replacementManaged = new MarketQuote { Commodity = Commodity.Food, Price = 12.5f, Satisfaction = 0.65f };
        targetNative.Market[Commodity.Food] = replacementNative;
        targetManaged.Market[Commodity.Food] = replacementManaged;

        MarketSystem.Prime(nativeWorld);
        NativeKernelsLoader.EnableProductionStageDefault = false;
        MarketSystem.Prime(managedWorld);
        NativeKernelsLoader.EnableProductionStageDefault = true;

        Check(BitConverter.SingleToInt32Bits(replacementNative.Production) == BitConverter.SingleToInt32Bits(replacementManaged.Production) &&
              BitConverter.SingleToInt32Bits(replacementNative.Demand) == BitConverter.SingleToInt32Bits(replacementManaged.Demand) &&
              replacementNative.Production > 0f,
            $"in-place MarketQuote replacement updated live Food quote bit-identically (prod={replacementNative.Production:R})");
        Check(BitConverter.SingleToInt32Bits(staleQuote.Production) == BitConverter.SingleToInt32Bits(staleProdBefore) &&
              BitConverter.SingleToInt32Bits(staleQuote.Demand) == BitConverter.SingleToInt32Bits(staleDemBefore),
            "in-place replacement left old Food MarketQuote untouched");
    }

    private static void VerifyConcurrentAtomicCatalogReload()
    {
        NativeKernelsLoader.EnableProductionStageDefault = true;
        const string modPatch = """
        {
          "test_atomic_extra_food": {
            "good": "food",
            "output": { "population": 0.05 }
          }
        }
        """;

        using var cts = new CancellationTokenSource();
        var errors = new List<Exception>();
        var readers = new Task[4];
        for (var r = 0; r < readers.Length; r++)
        {
            readers[r] = Task.Run(() =>
            {
                try
                {
                    var lastVer = -1;
                    while (!cts.IsCancellationRequested)
                    {
                        var snap = ProductionChains.GetCompiledSnapshot();
                        if (snap is null || !snap.IsNativeCompatible)
                            throw new InvalidOperationException("Observed null or incompatible snapshot during standard reload");
                        if (snap.RegionalRecipes.Length == 0)
                            throw new InvalidOperationException("Observed empty half-built RegionalRecipes during ResetCatalog/Merge");
                        if (snap.Version < lastVer)
                            throw new InvalidOperationException($"Non-monotonic catalog version: {snap.Version} < {lastVer}");
                        lastVer = snap.Version;
                    }
                }
                catch (Exception ex)
                {
                    lock (errors) errors.Add(ex);
                }
            });
        }

        using (var doc = JsonDocument.Parse(modPatch))
        {
            var parseErrors = new List<string>();
            for (var i = 0; i < 20; i++)
            {
                var v0 = ProductionChains.CatalogVersion;
                ProductionChains.Merge(doc.RootElement, parseErrors);
                if (parseErrors.Count > 0) throw new InvalidOperationException("Merge parse error: " + parseErrors[0]);
                var v1 = ProductionChains.CatalogVersion;
                if (v1 <= v0) throw new InvalidOperationException("Merge did not advance CatalogVersion");
                ProductionChains.ResetCatalog();
                var v2 = ProductionChains.CatalogVersion;
                if (v2 <= v1) throw new InvalidOperationException("ResetCatalog did not advance CatalogVersion");
            }
        }
        cts.Cancel();
        Task.WaitAll(readers);

        Check(errors.Count == 0,
            errors.Count == 0
                ? "concurrent ResetCatalog/Merge readers observed zero torn catalog+version snapshots"
                : $"concurrent reload error: {errors[0].Message}");

        // Verify native evaluation works seamlessly after repeated reloads.
        var w1 = Campaign.CreateBootstrap(42);
        var w2 = Campaign.CreateBootstrap(42);
        NativeKernelsLoader.EnableProductionStageDefault = true;
        MarketSystem.Prime(w1);
        NativeKernelsLoader.EnableProductionStageDefault = false;
        MarketSystem.Prime(w2);
        NativeKernelsLoader.EnableProductionStageDefault = true;
        Check(CampaignFingerprint.Of(w1) == CampaignFingerprint.Of(w2),
            "post-reload native evaluation matches C# bit-identically");
    }

    private static void VerifyOversizedModExpressionBoundsAndFallback()
    {
        // 1. Direct synthetic > u16 term factor length (65,536 factors) & > MaxNativeSlotCount slots.
        var overFactors = ProductionChains.CompileSyntheticOverflowForTest(ushort.MaxValue + 1);
        Check(!overFactors.IsNativeCompatible && overFactors.FallbackReason == "term_factors_length_exceeds_u16",
            $"synthetic 65,536-factor term rejected cleanly before u16 cast ({overFactors.FallbackReason})");

        var overSlots = ProductionChains.CompileSyntheticOverflowForTest(2, overrideSlotCount: NativeProductionStage.MaxNativeSlotCount + 1);
        Check(!overSlots.IsNativeCompatible && overSlots.FallbackReason == "slot_count_out_of_range",
            $"synthetic >4096 slot count rejected cleanly ({overSlots.FallbackReason})");

        // 2. Real ProductionChains.Merge with a 65,536-factor mod expression: must compile as
        //    IsNativeCompatible=false (no silent u16 truncation!) and fall back cleanly to C# with exact parity.
        var hugeExpr = string.Join("*", Enumerable.Repeat("population", ushort.MaxValue + 1));
        var json = "{\"test_huge_mod_expr\":{\"good\":\"food\",\"output\":{\"" + hugeExpr + "\":0.001}}}";
        try
        {
            var mergeErrors = new List<string>();
            using (var doc = JsonDocument.Parse(json))
                ProductionChains.Merge(doc.RootElement, mergeErrors);
            Check(mergeErrors.Count == 0, "huge 65,536-factor mod recipe parsed cleanly into ProductionChains");

            var snap = ProductionChains.GetCompiledSnapshot();
            Check(!snap.IsNativeCompatible && snap.FallbackReason == "term_factors_length_exceeds_u16",
                $"live Merge with 65,536-factor expression marked IsNativeCompatible=false ({snap.FallbackReason})");

            var wNative = Campaign.CreateBootstrap(42);
            var wManaged = Campaign.CreateBootstrap(42);
            NativeKernelsLoader.EnableProductionStageDefault = true;
            MarketSystem.Prime(wNative);
            NativeKernelsLoader.EnableProductionStageDefault = false;
            MarketSystem.Prime(wManaged);
            NativeKernelsLoader.EnableProductionStageDefault = true;

            Check(CampaignFingerprint.Of(wNative) == CampaignFingerprint.Of(wManaged),
                "oversized mod expression fell back cleanly to pure C# with bit-identical results");
        }
        finally
        {
            ProductionChains.ResetCatalog();
        }
    }
}
