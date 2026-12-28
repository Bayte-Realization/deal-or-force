// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;

// Opt-in, run alone in a fresh process. Building this small disk save does not open
// a scenario, market or production catalogue before its first AI review.
internal static class ProductionMethodReplayTests
{
    [TestSuite("--production-replay-only", Order = 4778, IncludeInDefaultRun = false,
        Description = "Cold reload and warm replay agree on the first industrial decision, RNG and fingerprint")]
    public static void Run()
    {
        var root = Directory.CreateTempSubdirectory("dof-method-replay-").FullName;
        try
        {
            SaveSystem.Save(root, "review", BeforeReview(), "");
            var cold = Replay(root);
            _ = ProductionMethods.MethodCount;
            var warm = Replay(root);
            if (cold != warm || string.IsNullOrEmpty(cold.Method) || cold.Review != 50)
                throw new InvalidOperationException($"Production replay diverged or skipped its review, cold {cold}, warm {warm}");
            Console.WriteLine($"PASS production replay {cold.Method} on day {cold.Review}, RNG {cold.Random}, FP {cold.After:X16}");
        }
        finally
        {
            SaveSystem.Delete(root, "review");
            Directory.Delete(root);
        }
    }

    private static Campaign BeforeReview()
    {
        var c = new Campaign(42);
        // Day 50 belongs to row 1 in the staggered economy. Nation 1 is due
        // on week seven, before any full market review in the new process.
        c.Nations.Add(new Nation { Id = 0, MapIndex = 2, Tag = "PLY", Name = "Player", Population = 1_000_000, Gdp = 50 });
        c.Nations.Add(new Nation
        {
            Id = 1, MapIndex = 1, Tag = "FAR", Name = "Farms", Population = 10_000_000,
            Gdp = 500, Treasury = 100, Literacy = 1, Productivity = 1, EmployedShare = .82f
        });
        var ai = c.Nations[1];
        // A modern save already has calibrated output and a budget. A legacy
        // repair would open the market before the turn and mask a cold start.
        ai.OutputScale = c.Nations[0].OutputScale = 1;
        ai.Budget.Begin("Weekly balance", "money");
        foreach (var good in CommodityCatalog.All)
            ai.Market[good] = new MarketQuote { Commodity = good, Price = CommodityCatalog.Get(good).BasePrice, Satisfaction = 1 };
        c.States.Add(new ScenarioState { Id = "farm", MapIndex = 1, NationId = ai.Tag, NationMapIndex = 1, Population = ai.Population });
        c.States[0].Buildings[BuildingKind.Agriculture] = 12;
        c.States.Add(new ScenarioState { Id = "port", MapIndex = 2, NationId = "PLY", NationMapIndex = 2, Population = 1_000_000 });
        c.InvalidateStateIndex();
        c.ConfigureSinglePlayer(0);
        c.AttachProvinceTopology(Map());
        c.Armies.Clear();
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours)).SetValue(c, 49 * 24L);
        return c;
    }

    private static ProvinceTopology Map()
    {
        var regions = Enumerable.Range(0, 512).Select(i => (ushort)(i % 32 < 16 ? 1 : 2)).ToArray();
        return ProvinceTopology.Build(regions, (ushort[])regions.Clone(), 32, 16, _ => false);
    }

    private static (ulong Before, ulong After, long Random, int Review, string Method) Replay(string root)
    {
        var loaded = SaveSystem.Load(root, "review", "");
        var c = loaded.Campaign ?? throw new InvalidOperationException(loaded.Warning);
        c.AttachProvinceTopology(Map());
        var before = CampaignFingerprint.Of(c);
        c.IsPaused = false;
        c.TickDay();
        if (c.ElapsedDays != 50 || !string.IsNullOrEmpty(c.SimulationFault))
            throw new InvalidOperationException("Review day failed " + c.SimulationFault);
        var ai = c.NationById(1);
        string method = null;
        ai.ActiveProductionMethods?.TryGetValue(BuildingCatalog.IdOf(BuildingKind.Agriculture), out method);
        return (before, CampaignFingerprint.Of(c), c.Random.State, ai.LastProductionMethodAiDay, method);
    }
}
