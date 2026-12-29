// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using DealOrForce.Simulation;

internal static class SmallWorkshopStaffingTests
{
    private const BuildingKind Plant = BuildingKind.CivilianIndustry;

    [TestSuite("--small-workshop-staffing-only", Order = 3274, IncludeInDefaultRun = false,
        Description = "Opening cash and local crews for first workshops across changes of era.")]
    public static void Run()
    {
        try
        {
            Sample("1619", 1720, "SMR");
            Sample("1854", 1905, "LIE", "SMR");
            Sample("1986", 2005, "LIE", "SMR");
            Sample("2024", 0, "LIE", "SMR", "PSE");
        }
        finally { ScenarioHistory.UseBase(); }
    }

    private readonly record struct Site(Nation Owner, ScenarioState Region, ConstructionCost.SitePrice Price);

    private static Site Inspect(Campaign world, string tag)
    {
        var owner = world.NationByTag(tag);
        var region = world.StatesOf(owner).MaxBy(s => s.Population);
        var price = ConstructionCost.Quote(world, owner, region, Plant);
        var jobs = BuildingEraPresentation.PreviewJobs(world, owner, region, Plant);
        var staff = MarketSystem.StaffRegion(world, region);
        string label = $"{world.Date.Year} {tag}";
        Require(price.Cost > 0 && price.Cost <= owner.Treasury && jobs.Installed == 0,
            $"{label} first order costs {price.Cost:R}, cash {owner.Treasury:R}");
        Require(jobs.Filled > 0 && jobs.Filled <= jobs.Added && jobs.Filled <= staff.Employed * 1_000_000 + 1,
            $"{label} local crew {jobs.Filled}/{jobs.Added}, employed {staff.Employed:R} million");
        Require(jobs.Added <= HouseholdEconomy.Labour(region) * 200_000d + 1,
            $"{label} new workshop exceeds a fifth of the single region's labour");
        Console.WriteLine($"PASS {label} first order {price.Cost:R}, size {price.LevelSize:R}, " +
            $"local crew {jobs.Filled}/{jobs.Added}, unemployed {jobs.Unemployed}");
        return new Site(owner, region, price);
    }

    private static void Sample(string start, int gate, params string[] tags)
    {
        var world = ScenarioLibrary.Create(ScenarioLibrary.Find(start), 1);
        Require(ScenarioWorldCheck.AttachMap(world, out var error), start + " map " + error);
        world.Defines.BuildingDepreciationPerYear = 0f;
        var target = world.HistoricalEra?.NextId;
        if (gate != 0)
        {
            Require(!string.IsNullOrEmpty(target), $"{start} historical clock has no next stage");
            foreach (var tag in tags) Inspect(world, tag);
            // Keep the opening workforce and treasury. Only the calendar skips to the last
            // day before the gate. The historical clock itself must cross on a weekly tick.
            var date = new DateOnly(world.Date.Year, world.Date.Month, world.Date.Day);
            world.Date = new GameDate(gate - 1, 12, 31);
            DomesticCrisesTests.Day(world, new DateOnly(gate - 1, 12, 31).DayNumber - date.DayNumber);
        }

        var orders = tags.Select(tag => Inspect(world, tag)).ToArray();
        foreach (var site in orders) Order(world, site);
        for (int day = 0; day < 365 && world.Construction.Count > 0; day++) Advance(world, orders);
        if (gate != 0) Require(world.HistoricalEra?.Id == target, $"{start} expected {target}");
        foreach (var site in orders) VerifyOpening(world, site);
    }

    private static void Order(Campaign world, Site site)
    {
        int count = world.Construction.Count;
        new QueueConstructionCommand { IssuerId = site.Owner.Id, StateMapIndex = site.Region.MapIndex,
            Building = Plant }.Apply(world);
        Require(world.Construction.Count == count + 1 && world.Construction[^1].Cost == site.Price.Cost,
            $"{site.Owner.Tag} could not place the quoted order in {world.Date.Year}");
    }

    private static void Advance(Campaign world, Site[] orders)
    {
        world.Date.Advance();
        DomesticCrisesTests.Day(world, world.ElapsedDays + 1);
        LateModernEra.Tick(world);
        ConstructionSystem.Tick(world);
        if (world.ElapsedDays % world.Defines.EconomyTickDays != 0) return;
        // Household reviews without migration, births, deaths or supply shocks.
        foreach (var site in orders)
        {
            float shifts = MarketSystem.RegionalJobDemand(world, site.Owner, site.Region);
            Require(HouseholdEconomy.ReviewGroupsForBatch(world, site.Owner, site.Region, 0f, 1f, 1f, 1f, shifts),
                $"{site.Owner.Tag} household review skipped on {world.Date}");
        }
    }

    private static void VerifyOpening(Campaign world, Site site)
    {
        var (owner, region, price) = site;
        string label = $"{world.Date.Year} {owner.Tag}";
        var units = EconomyValueAdded.EffectiveBuildingUnits(region, Plant);
        Require(MathF.Abs(units - price.LevelSize) < 1e-6f,
            $"{label} installed {units:R} units for a {price.LevelSize:R} contract");
        var staff = MarketSystem.StaffRegion(world, region);
        var jobs = BuildingEraPresentation.InstalledJobs(world, owner, region, Plant);
        var filled = (long)Math.Round(jobs * (double)staff.PlantCoverage);
        Require(filled > 0 && filled <= staff.PlantWorkers * 1_000_000 + 1 &&
            staff.PlantWorkers + staff.ServiceWorkers <= staff.Employed + 1e-6f && staff.Employed <= staff.Labour,
            $"{label} invalid local allocation {filled}/{jobs}");
        Console.WriteLine($"PASS {label} installed {units:R} units, {filled}/{jobs} shifts filled by residents");
    }

    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("Workshop staffing " + detail);
    }
}
