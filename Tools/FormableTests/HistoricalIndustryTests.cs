// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Eras;

internal static class HistoricalIndustryTests
{
    private const BuildingKind Plant = BuildingKind.CivilianIndustry;

    [TestSuite("--historical-industry-only", Order = 3269, IncludeInDefaultRun = false,
        Description = "Small country ledgers, workshop staffing and construction contracts use the same historical units.")]
    public static void Run()
    {
        try
        {
            foreach (var id in new[] { "1619", "1854", "1986", "2024" })
                Opening(id);
            CreditTerms();
        }
        finally { ScenarioHistory.UseBase(); }
    }

    private static void Opening(string id)
    {
        var c = ScenarioLibrary.Create(ScenarioLibrary.Find(id), 1);
        Check(ScenarioWorldCheck.AttachMap(c, out var error), id + " map " + error);
        int smaller = 0;
        foreach (var (tag, gdp) in ScenarioWorldCheck.AuthoredGdp())
        {
            if (gdp >= .01f || c.NationByTag(tag) is not { } n) continue;
            smaller++;
            Check(gdp > 0 && n.Gdp == gdp, $"{id} {tag} uses its exact authored GDP {gdp:R}");
        }
        if (id == "1619") Check(smaller >= 100 && c.NationByTag("HSD").Gdp == .008f, "opening workshops respect small economies");
        if (id == "1854") Check(smaller >= 40 && c.NationByTag("SMR").Gdp == .001f, "opening industry respects small economies");
        if (id == "1986") Check(c.NationByTag("PCN").Gdp == .005f, "small island retains its actual figure");
        if (id is "1986" or "2024")
        {
            Check(!HistoricalMarkets.UsesHistoricalUnits(c) && ProductionChains.SiteMaterialShare(c) == 1f,
                id + " retains ordinary currency and full-size sites");
            Materials(c, c.NationByTag("LUX"), 1f, id);
            return;
        }
        int small = 0, accepted = 0;
        var before = CampaignFingerprint.Of(c);
        foreach (var country in c.Nations)
        {
            if (country.Population is <= 0 or >= 10_000_000 || !c.HasOwnedLand(country)) continue;
            var site = Largest(c, country);
            small++;
            if (ConstructionAdmission.Refusal(c, country, site, Plant).Length == 0) accepted++;
        }
        Check(accepted > small * .5 && small >= 200, $"{id} can afford their first contract: {accepted}/{small}");
        Check(before == CampaignFingerprint.Of(c), id + " all previews were free of gameplay changes");
        var customer = c.NationByTag(id == "1619" ? "SAV" : "LUX");
        var region = Largest(c, customer);
        float share = CheckBasket(c, id);
        var quote = ConstructionCost.Quote(c, customer, region, Plant);
        var jobs = MarketSystem.DirectJobs(c, customer, region, Plant, true);
        Check(jobs > 0 && jobs < (id == "1619" ? .012f : .03f), $"{id} shifts in millions {jobs:R}");
        Check(quote.Cost > 0 && quote.Cost <= customer.Treasury && quote.Cost < .01f,
            id + " project costs a positive amount in the opening treasury");
        c.InheritedIdentity = c.HistoryFolder;
        c.HistoryFolder = "workshop_copy";
        Check(HistoricalMarkets.UsesHistoricalUnits(c) && ProductionChains.SiteMaterialShare(c) == share &&
            RecruitmentSystem.UsesHistoricalPrices(c) &&
            ConstructionCost.Quote(c, customer, region, Plant) == quote &&
            MarketSystem.DirectJobs(c, customer, region, Plant, true) == jobs,
            id + " native editor copy does not redenominate money or shifts");
        c.HistoryFolder = c.InheritedIdentity;
        c.InheritedIdentity = null;
        c.ConfigureSinglePlayer(customer.Id);
        new QueueConstructionCommand { IssuerId = customer.Id, StateMapIndex = region.MapIndex, Building = Plant }.Apply(c);
        var contract = c.Construction.Single(p => p.NationId == customer.Id && p.Building == Plant);
        Check(contract.Cost == quote.Cost, id + " construction bill matches price preview");
        c.Defines.ConstructionCostScale *= 2f;
        Check(contract.Cost == quote.Cost && ConstructionCost.Quote(c, customer, region, Plant).Standard > quote.Standard,
            id + " accepted contract stays at the old price");
        var micro = c.NationByTag("SMR");
        c.IsPaused = false;
        for (int i = 0; i < 14; i++) c.TickDay();
        Check(c.ElapsedDays == 14 && string.IsNullOrEmpty(c.SimulationFault) && micro.Gdp > 0 && micro.Gdp < .01f,
            id + " a weekly update does not inflate small GDP to ten million");
        Check(contract.Paid > 0 && contract.Paid <= contract.Cost && contract.Cost == quote.Cost,
            id + " work starts at the accepted rate");

        using var buffer = new System.IO.MemoryStream();
        SaveSystem.WriteBinary(buffer, SaveSystem.CampaignSave.Capture(c, ""), null, SaveContainer.BrotliCodec, 1);
        buffer.Position = 0;
        var restored = SaveSystem.ReadBinary(buffer).Restore();
        Check(ProductionChains.SiteMaterialShare(restored) == share && restored.Construction.Any(site =>
            site.Id == contract.Id && site.Cost == contract.Cost && site.Paid == contract.Paid),
            id + " saved project retains its material scale and payments");
        Materials(c, customer, share, id);
        float currentJobs = MarketSystem.DirectJobs(c, customer, region, Plant, true);
        var original = CampaignFingerprint.ForNetwork(c);
        Check(GameDataLoader.DefinesProperties.ContainsKey(nameof(Defines.HistoricalSiteMaterialsEnabled)),
            id + " material rules are available to mods");
        c.Defines.HistoricalSiteMaterialsEnabled = false;
        Check(CampaignFingerprint.ForNetwork(c) != original, id + " custom bill changes the network fingerprint");
        c.Defines.HistoricalSiteMaterialsEnabled = true;
        float old = c.Defines.EraBaselineProductivity1854;
        c.Defines.EraBaselineProductivity1854 = 0.5f;
        Check(CampaignFingerprint.ForNetwork(c) != original, id + " custom era scale changes the network fingerprint");
        c.Defines.EraBaselineProductivity1854 = old;
        Check(CampaignFingerprint.ForNetwork(c) == original, id + " standard construction rules restore the fingerprint");
        c.Defines.HistoricalSiteMaterialsEnabled = false;
        Materials(c, customer, 1f, id + " with custom material rules");
        Check(MarketSystem.DirectJobs(c, customer, region, Plant, true) == currentJobs, id + " custom bill preserves early crews");
        c.Defines.HistoricalSiteMaterialsEnabled = true;
        c.Defines.AdaptiveBuildingScaleEnabled = false;
        Materials(c, customer, 1f, id + " without adaptive scale");
        if (id != "1854") return;
        c.Defines.AdaptiveBuildingScaleEnabled = true;
        float previous = 1f;
        foreach (int day in new[] { 0, 546, 1092 })
        {
            c.RestoreRuntimeState(c.Date, day, true, c.Random.State, customer.Id, null, 0, 1, 0, true,
                null, null, null, null);
            c.HistoricalEra = LateModernEra.Restore(c, new EraClock(4, 0, day, 0, 0));
            float current = CheckBasket(c, $"aluminium opening on day {day}");
            Check(current < previous, "opening a costlier input gradually reduces the required correction");
            previous = current;
        }
    }

    private static float CheckBasket(Campaign c, string label)
    {
        float Cost(float projects, bool applyOpening)
        {
            var buyer = new Nation();
            var catalogue = CommodityCatalog.Snapshot;
            foreach (var good in catalogue.AllGoods)
                buyer.Market[good] = new MarketQuote { Commodity = good, Price = CommodityCatalog.Get(good).BasePrice };
            ProductionChains.RunNation(buyer, projects, 0, 0, false, c.Defines);
            if (applyOpening) HistoricalMarkets.Apply(c.HistoricalEra, new[] { buyer }, 0, 1, catalogue);
            return buyer.Market.Values.Sum(q => q.Demand * q.Price);
        }

        float share = ProductionChains.SiteMaterialShare(c);
        float full = Cost(1f, false) - Cost(0f, false);
        float baseline = Cost(0f, true);
        float want = MathF.Min(Cost(1f, true) - baseline, full * EconomyValueAdded.EraProductivityScale(c));
        float actual = Cost(share, true) - baseline;
        Check(full > 0f && share is > 0f and <= 1f && MathF.Abs(actual - want) < 1e-6f,
            $"{label} material bill accounts for substitutions once, share {share:R}");
        return share;
    }

    // Timber has a direct 0.70-unit site order and no substitutions in these
    // scenarios. Hold the installed industry fixed and vary only active sites.
    private static void Materials(Campaign c, Nation n, float share, string label)
    {
        var site = new ConstructionProject { NationId = n.Id, StateMapIndex = Largest(c, n).MapIndex,
            Building = Plant, Waiting = ConstructionQueue.Queued };
        c.Construction.Add(site);
        MarketSystem.Prime(c);
        float idle = n.Market[Commodity.Timber].Demand;
        site.Waiting = ConstructionQueue.Working;
        MarketSystem.Prime(c);
        float extra = n.Market[Commodity.Timber].Demand - idle;
        c.Construction.Remove(site);
        Check(MathF.Abs(extra - .70f * share) < 1e-5f, $"{label} timber per active site {extra:R}");
    }

    private static ScenarioState Largest(Campaign c, Nation n) =>
        c.StatesOf(n).ToArray().MaxBy(s => s.Population);

    private static void CreditTerms()
    {
        static (float, float, float) Terms(float gdp, float debt)
        {
            EconomyRulesHook.ManagedEvaluateCreditTerms(debt, gdp, .6f, .01f, 0, 0, false, .6f, 1, .2f,
                out var target, out var next, out var spread);
            return (target, next, spread);
        }
        Check(Terms(.002f, .001f) == Terms(200, 100), "credit terms reflect the same ratio in small and large economies");
    }

    private static void Check(bool ok, string description)
    {
        if (!ok) throw new InvalidOperationException(description);
        Console.WriteLine("PASS historical industry: " + description);
    }
}
