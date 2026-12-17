using System;
using DealOrForce.Simulation;

internal static class OutputCalibrationTests
{
    [TestSuite("--output-calibration-only", Order = 2926, IncludeInDefaultRun = true,
        Description = "A settled loss of all domestic output must not rescale residual quotes. Small releases preserve their true share.")]
    public static void Run()
    {
        static void Check(bool ok, string description)
        {
            if (!ok) throw new Exception(description);
            Console.WriteLine("PASS output calibration: " + description);
        }

        var c = new Campaign(1);
        c.Defines.OutputSpinUpDays = 182;
        c.Defines.HeldRegionsWorkForHolder = true;
        c.Defines.HeldRegionSettleDays = 14;
        c.Defines.GdpConvergenceRate = .1f;
        var state = new ScenarioState { MapIndex = 1, NationMapIndex = 23, HeldById = 57, HeldSinceDay = -14 };
        var local = new ScenarioState { MapIndex = 2, NationMapIndex = 23, HeldById = -1 };
        var n = new Nation { Id = 23, MapIndex = 23, Tag = "ESH", Gdp = .2f, OutputScale = .23139611f };
        var before = n.OutputScale;
        EconomySystem.ApplyWeeklyGdp(c, n, new[] { state }, 3.6673042E-05f);
        Check(n.OutputScale == before && n.Gdp < .2f && n.Gdp > .18f,
            "a residual quote cannot reprice the country when the last region is administered elsewhere");
        EconomySystem.ApplyWeeklyGdp(c, n, new[] { state }, .01662f);
        Check(n.OutputScale == before && n.Gdp < .21f, "a recovery cannot turn the residual quote into a windfall");

        c.Defines.PreserveOccupiedOutputScale = true;
        n.Gdp = 52f;
        n.OutputScale = 1f;
        EconomySystem.ApplyWeeklyGdp(c, n, new[] { local, state }, .1f);
        Check(n.OutputScale == 1f && n.Gdp < 52f, "a partial occupation cannot inflate the price of remaining output");
        var reduced = n.Gdp;
        EconomySystem.ApplyWeeklyGdp(c, n, new[] { state, local }, .1f);
        Check(n.OutputScale == 1f && n.Gdp < reduced, "the guard is independent of region order");
        n.Gdp = 52f;
        EconomySystem.ApplyWeeklyGdp(c, n, new[] { local }, .5f);
        Check(n.OutputScale == 2f, "normal calibration resumes with a complete domestic economy");
        c.Defines.PreserveOccupiedOutputScale = false;
        n.Gdp = 52f;
        EconomySystem.ApplyWeeklyGdp(c, n, new[] { state, local }, .5f);
        Check(n.OutputScale == 2f && n.Gdp == 52f, "normal calibration survives with a domestic base");
        state.HeldSinceDay = -13;
        EconomySystem.ApplyWeeklyGdp(c, n, new[] { state }, 1f);
        Check(n.OutputScale == 1f, "transfer must be effective, not merely pending");
        c.Defines.HeldRegionsWorkForHolder = false;
        state.HeldSinceDay = -14;
        EconomySystem.ApplyWeeklyGdp(c, n, new[] { state }, .25f);
        Check(n.OutputScale == 4f, "a mod disabling the transfer keeps normal spin-up");
        c.Defines.OutputSpinUpDays = 0;
        EconomySystem.ApplyWeeklyGdp(c, n, new[] { local }, .5f);
        Check(n.OutputScale == 4f && n.Gdp > 52f, "a disabled spin-up never recalibrates");

        var parent = new Nation { Id = 1, Population = 55948156, Gdp = 601f, Treasury = 30f, PublicDebt = 40f };
        var child = new Nation { Id = 2, Population = 2544 };
        var share = RegionalResourcePartition.ReleasedShare(child.Population, parent.Population);
        RegionalResourcePartition.Transfer(parent, child, share);
        Check(Math.Abs(child.Gdp - .027328f) < .00001f && Math.Abs(share - 2544d / 55948156) < 1E-10,
            "a territory of 2544 residents no longer takes one percent of 55.9 million residents' accounts");
        Check(parent.Gdp + child.Gdp == 601f && parent.PublicDebt + child.PublicDebt == 40f &&
            parent.Treasury + child.Treasury == 30f, "partition preserves GDP, debt and cash");
        Check(RegionalResourcePartition.ReleasedShare(0, 0) == 0f &&
            RegionalResourcePartition.ReleasedShare(99, 100) == .9f &&
            RegionalResourcePartition.ReleasedShare(35, 100) == .35f, "zero, ordinary and capped shares");
    }
}
