// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using DealOrForce.Simulation;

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
            Check(!HistoricalMarkets.UsesHistoricalUnits(c), id + " retains ordinary currency");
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
        var quote = ConstructionCost.Quote(c, customer, region, Plant);
        var jobs = MarketSystem.DirectJobs(c, customer, region, Plant, true);
        Check(jobs > 0 && jobs < (id == "1619" ? .012f : .03f), $"{id} shifts in millions {jobs:R}");
        Check(quote.Cost > 0 && quote.Cost <= customer.Treasury && quote.Cost < .01f,
            id + " project costs a positive amount in the opening treasury");
        c.InheritedIdentity = c.HistoryFolder;
        c.HistoryFolder = "workshop_copy";
        Check(HistoricalMarkets.UsesHistoricalUnits(c) && RecruitmentSystem.UsesHistoricalPrices(c) &&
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
