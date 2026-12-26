// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

internal static class NativeProductionLifecycleTests
{
    [TestSuite("--native-production-lifecycle-only", IncludeInDefaultRun = false,
        Description = "Twenty market restarts, weekly stock and pricing parity, occupation changes and optional DLL fallback.")]
    public static void Run()
    {
        bool oldProduction = NativeKernelsLoader.EnableProductionStageDefault;
        bool oldMarket = NativeKernelsLoader.EnableMarketDefault;
        bool oldWeek = NativeMarketKernels.EnableWeek;
        bool oldMissing = NativeKernelsLoader.SimulateUnavailableForTests;
        try
        {
            Enable(true);
            NativeKernelsLoader.SimulateUnavailableForTests = false;
            var week = NativeKernelsLoader.TryOptionalExport(NativeKernelsLoader.CapMarket, "dof_market_week_v1", out _);
            var clear = NativeKernelsLoader.TryOptionalExport(NativeKernelsLoader.CapMarket, "dof_market_clear_stock_v1", out _);
            var production = NativeKernelsLoader.HasCapability(NativeKernelsLoader.CapProductionStage);
            if (Environment.GetEnvironmentVariable("DOF_REQUIRE_NATIVE_KERNELS") == "1")
                Check(week && clear && production, NativeKernelsLoader.Diagnostic);

            CheckAllocationReuse();
            CheckAdministrationChanges();
            CheckSeaCommerce();
            CheckOptionalExport(week, clear);
            CheckSuspendedPriceReplacement();
            CheckExpandedCatalogue();
            var closed = new List<WeakReference>();
            for (int i = 0; i < 20; i++) CompareRestart(i, closed);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Check(!closed.Any(w => w.IsAlive), $"closed market still held {closed.Count(w => w.IsAlive)} of {closed.Count} campaigns");
            Console.WriteLine($"PASS production lifecycle restarts=20 worlds={closed.Count} released={closed.Count} market.week={week} clear={clear} production={production}");
        }
        finally
        {
            NativeKernelsLoader.EnableProductionStageDefault = oldProduction;
            NativeKernelsLoader.EnableMarketDefault = oldMarket;
            NativeMarketKernels.EnableWeek = oldWeek;
            NativeKernelsLoader.SimulateUnavailableForTests = oldMissing;
        }
    }

    private static void Enable(bool value)
    {
        NativeKernelsLoader.EnableProductionStageDefault = value;
        NativeKernelsLoader.EnableMarketDefault = value;
        NativeMarketKernels.EnableWeek = value;
    }

    private static Campaign World(int turn)
    {
        var c = ExclaveSupplyTests.Rack();
        c.Defines.SecondaryIndustryEnabled = (turn & 1) != 0;
        c.Defines.OutletEnabled = turn % 5 != 0;
        c.Defines.OutletStockRelease = turn % 3 == 0 ? 1f : .3765f;
        c.States[0].Buildings[BuildingKind.CivilianIndustry] = turn % 4 + 1;
        c.States[1].Buildings[BuildingKind.ArmsIndustry] = 2;
        c.States[2].Buildings[BuildingKind.Agriculture] = 1;
        c.States[2].ResourceDeposits[Commodity.Oil] = 5.1f + turn * .37f;
        var n = c.Nations[0];
        n.ArmsFocus = .35f;
        if ((turn & 1) == 0)
        {
            n.ProductionLines.Add(new ProductionLine { Good = Commodity.ConsumerGoods, Units = 2 });
            n.ProductionLines.Add(new ProductionLine { Good = Commodity.Arms, Units = -1, Share = .412f });
        }
        MarketSystem.Seed(c);
        EconomySystem.CalibrateOutput(c);
        c.RestoreRuntimeState(c.Date, c.Defines.EconomyTickDays - 1, false, c.Random.State, n.Id,
            new[] { n.Id }, 0, c.NextBattleId, c.MapRevision, c.InitialDeploymentCompleted,
            c.ProvinceController, c.ProvinceOccupation, c.ProvinceMap.ProvinceToNation, c.ProvinceMap.ProvinceToState);
        return c;
    }

    private static void ChangeQuotes(Campaign c, int turn)
    {
        var n = c.Nations[0];
        var quotes = n.Market.Values.Reverse().ToArray();
        n.Market.Clear();
        foreach (var q in quotes)
        {
            q.Stock = 0.28125f + turn * .002f;
            q.Price *= 0.55f + ((int)q.Commodity % 9) * .17f;
            n.Market[q.Commodity] = q;
        }
        n.Market[Commodity.Food] = new MarketQuote
        {
            Commodity = Commodity.Food, Price = .119f, Stock = 2.0625f, Demand = 6f, Satisfaction = .351f
        };
        c.Nations[1].Market.Remove(Commodity.Energy);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CompareRestart(int turn, List<WeakReference> closed)
    {
        Enable(false);
        var control = World(turn);
        Enable(true);
        var candidate = World(turn);
        Compare(control, candidate, "calibration");
        ChangeQuotes(control, turn);
        ChangeQuotes(candidate, turn);
        Enable(false);
        control.TickDay();
        Enable(true);
        candidate.TickDay();
        Check(control.ElapsedDays == control.Defines.EconomyTickDays && candidate.ElapsedDays == control.ElapsedDays &&
            candidate.SimulationFault.Length == 0 && control.SimulationFault.Length == 0, "market day did not finish");
        Compare(control, candidate, $"restart {turn}");

        // Half of the closes release a live week directly. The others explicitly
        // re-seed first and have to retire the replaced quotes as well.
        if ((turn & 1) == 0)
        {
            Enable(false);
            MarketSystem.Seed(control);
            Enable(true);
            MarketSystem.Seed(candidate);
            Compare(control, candidate, "reseed");
        }
        closed.Add(new WeakReference(control));
        closed.Add(new WeakReference(candidate));
    }

    private static void Compare(Campaign expected, Campaign actual, string label)
    {
        Check(expected.Random.State == actual.Random.State, label + " random state");
        foreach (var n in expected.Nations)
        {
            var a = actual.NationById(n.Id);
            Check(a.Market.Count == n.Market.Count, label + " catalogue");
            Exact(n.OutputScale, a.OutputScale, label + " calibration scale");
            Exact(n.GrossOutput, a.GrossOutput, label + " gross");
            Exact(n.WeeklyTariffIncome, a.WeeklyTariffIncome, label + " duty");
            Exact(n.WeeklyTradeBalance, a.WeeklyTradeBalance, label + " trade");
            foreach (var (good, q) in n.Market)
            {
                var quote = a.Market[good];
                var tag = $"{label} {n.Tag} {good}";
                Exact(q.Price, quote.Price, tag + " price");
                Exact(q.Satisfaction, quote.Satisfaction, tag + " satisfaction");
                Exact(q.Stock, quote.Stock, tag + " stock");
                Exact(q.Stocked, quote.Stocked, tag + " stocked");
                Exact(q.Drawn, quote.Drawn, tag + " draw");
                Exact(q.Outlet, quote.Outlet, tag + " outlet");
                Exact(q.Production, quote.Production, tag + " production");
                Exact(q.Demand, quote.Demand, tag + " demand");
            }
        }
        Check(CampaignFingerprint.Of(expected) == CampaignFingerprint.Of(actual), label + " fingerprint");
    }

    private static void CheckOptionalExport(bool available, bool clear)
    {
        var c = World(1);
        var n = c.Nations[0];
        var q = n.Market[Commodity.Food];
        q.Demand = 10f;
        q.Production = 2f;
        q.Imports = 1f;
        q.Stock = 4f;
        var buffers = new NativeMarketKernels.WeekBuffers();
        bool Settle() => buffers.TrySettle(c, c.ActiveNations, CommodityCatalog.Snapshot);
        bool Clear(int from, int to) => buffers.TryClear(c, c.ActiveNations, CommodityCatalog.Snapshot, from, to);
        NativeKernelsLoader.SimulateUnavailableForTests = true;
        Check(!Settle() && !Clear(0, 1), "verified export must still respect unavailable library");
        NativeKernelsLoader.SimulateUnavailableForTests = false;
        NativeMarketKernels.EnableWeek = false;
        Check(!Settle() && !Clear(0, 1), "disabled weekly settlement");
        NativeMarketKernels.EnableWeek = true;
        var other = c.Nations[1].Market;
        var removed = other[Commodity.Food];
        other.Remove(Commodity.Food);
        Check(!Settle(), "incomplete last country must reject before any write");
        other[Commodity.Food] = removed;
        Exact(4f, q.Stock, "stock after rejection");
        Check(Settle() == available, "whole-week export availability");
        var draw = available ? 7f * c.Defines.OutletStockRelease : 0f;
        Exact(draw, q.Drawn, "post-trade deficit draw");
        Exact(StableMath.Round(4f - draw, 4), q.Stock, "post-trade stock");
        var saved = available ? buffers.Result(1) : default;
        var price = q.Price;
        Check(Clear(1, 2) == clear, "sliced export availability");
        if (clear && available)
        {
            Exact(saved.Gross, buffers.Result(0).Gross, "partial range gross");
            Exact(saved.Shortage, buffers.Result(0).Shortage, "partial range shortage");
            Exact(saved.StockSales, buffers.Result(0).StockSales, "partial range sales");
            Check(Clear(0, 1), "already-priced country");
            Exact(price, q.Price, "clearing must not adjust prices twice");
            Exact(draw, q.Drawn, "clearing must not draw stock twice");
        }
    }

    private static void CheckAllocationReuse()
    {
        var c = World(1);
        var nation = c.Nations[0];
        var counts = new ProductionProgramme.FactoryCounts();
        foreach (var s in c.StatesOf(nation)) counts.Include(s);
        nation.ProductionLines.Add(new ProductionLine { Good = Commodity.Arms, Units = 0 });
        nation.ProductionLines.Add(new ProductionLine { Good = Commodity.Arms, Units = 5 });
        var scratch = ProductionProgramme.Allocate(counts, nation, new ProductionAllocation());
        Check(scratch.MilitaryUsed == 0, "an earlier zero line still claims its priority");
        nation.ProductionLines.RemoveAt(0);
        ProductionProgramme.Allocate(counts, nation, scratch);
        Check(scratch.Assigned(Commodity.Arms) == 5, "line after duplicate removal");
        var snapshot = ProductionProgramme.Allocate(c, nation);
        nation.ProductionLines.Clear();
        ProductionProgramme.Allocate(counts, nation, scratch);
        Check(scratch.Assigned(Commodity.Arms) == 0 && snapshot.Assigned(Commodity.Arms) == 5, "preview allocation must be independent");
    }

    private static void CheckAdministrationChanges()
    {
        var c = World(2);
        var state = c.States[2];
        c.Defines.HeldRegionsWorkForHolder = true;
        c.Defines.HeldRegionSettleDays = 1;
        var slice = EconomyValueAdded.WeeklyRegions.Begin(c);
        foreach (var (owner, holder) in new[] { (1, 0), (1, -1), (1, 0), (0, -1), (0, 1), (1, -1) })
        {
            state.NationMapIndex = c.Nations[owner].MapIndex;
            state.NationId = c.Nations[owner].Tag;
            state.HeldById = holder;
            state.HeldSinceDay = 0;
            c.InvalidateStateIndex();
            slice.Invalidate();
            foreach (var nation in c.Nations)
                Check(slice.Of(c, nation).SequenceEqual(HeldRegions.EconomyOf(c, nation, refresh: false)), "committed occupation order");
        }
    }

    private static void CheckSuspendedPriceReplacement()
    {
        var old = Campaign.StageOverdueOverride;
        try
        {
            var c = World(3);
            DomesticCrisesTests.Day(c, c.Defines.EconomyTickDays);
            var market = c.Nations[0].Market;
            var first = market[CommodityCatalog.All.First()];
            var last = CommodityCatalog.All.Last();
            var retired = market[last];
            first.Satisfaction = retired.Satisfaction = -1f;
            Campaign.StageOverdueOverride = static () => true;
            using var stages = MarketSystem.TickStages(c).GetEnumerator();
            while (first.Satisfaction == -1f && stages.MoveNext()) { }
            Check(first.Satisfaction >= 0f && retired.Satisfaction == -1f, "expected a paused pricing pass");
            var live = market[last] = new MarketQuote { Commodity = last, Demand = 8f, Price = .125f, Satisfaction = -1f };
            while (stages.MoveNext()) { }
            Exact(0f, live.Satisfaction, "replacement quote in resumed price band");
            Exact(-1f, retired.Satisfaction, "retired quote after resumed price band");
        }
        finally { Campaign.StageOverdueOverride = old; }
    }

    private static void CheckSeaCommerce()
    {
        var c = ExclaveSupplyTests.Rack();
        c.FeatureOverrides["navy"] = true;
        c.Wars.Add(new StrategicWar { Id = 1, AttackerId = 0, DefenderId = 1 });
        c.MarkWarsChanged();
        c.Fleets.Clear();
        var escort = new Fleet { NationId = 0, Hulls = 2, Mission = FleetMission.Escort };
        var raid = new Fleet { NationId = 1, Hulls = 0, Mission = FleetMission.Raid };
        c.Fleets.Add(escort);
        c.Fleets.Add(raid);
        Check(!NavalOperations.BeginCommerceBatch(c).Active, "escort alone gives no trade income");
        raid.Hulls = 3;
        foreach (var mission in new[] { FleetMission.Raid, FleetMission.Blockade })
        {
            raid.Mission = mission;
            var commerce = NavalOperations.BeginCommerceBatch(c);
            Check(commerce.Active && commerce.AreOpposed(0, 1) && commerce.GetGuarded(0) > 0f, "hostile fleet and escort");
        }
        raid.Mission = FleetMission.Patrol;
        Check(!NavalOperations.BeginCommerceBatch(c).Active, "ending a raid clears the next commerce batch");
    }

    private static void CheckExpandedCatalogue()
    {
        try
        {
            Enable(false);
            var control = World(1);
            Enable(true);
            var candidate = World(1);
            for (int i = 0; i < 260; i++)
                Check(CommodityCatalog.Override($"r16_{i}", $"R16 {i}", "", i + .5f, .4f, ""), "mod good");
            var errors = new List<string>();
            ProductionChains.Merge("""
                {"r16_bill":{"good":"r16_259","output":{"population":1.5},"demand":{"population":1}}}
                """, errors);
            Check(errors.Count == 0, string.Join(", ", errors));
            Check(CommodityCatalog.TryParse("r16_259", out var added), "expanded catalogue lookup");
            for (int step = 0; step < 2; step++)
            {
                if (step == 1) CommodityCatalog.Override("r16_259", "", "", 3.25f, .23f, "");
                foreach (var c in new[] { control, candidate })
                {
                    Enable(ReferenceEquals(c, candidate));
                    DomesticCrisesTests.Day(c, c.Defines.EconomyTickDays * (step + 1));
                    MarketSystem.Tick(c);
                }
                Check(candidate.Nations[0].Market.TryGetValue(added, out var quote) &&
                    quote.Production > 0f && quote.Demand > 0f, "late-added good produced and consumed");
                Compare(control, candidate, "mod expansion and price override");
            }
        }
        finally
        {
            CommodityCatalog.ResetCatalog();
            ProductionChains.ResetCatalog();
        }
    }

    private static void Exact(float expected, float actual, string what)
    {
        if (BitConverter.SingleToInt32Bits(expected) != BitConverter.SingleToInt32Bits(actual))
            throw new InvalidOperationException($"{what} {expected:R} vs {actual:R}");
    }

    private static void Check(bool condition, string what)
    {
        if (!condition) throw new InvalidOperationException("Production lifecycle " + what);
    }
}
