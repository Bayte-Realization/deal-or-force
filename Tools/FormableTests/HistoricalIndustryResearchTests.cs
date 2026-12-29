using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using DealOrForce.Simulation;

internal static class HistoricalIndustryResearchTests
{
    [TestSuite("--historical-industry-research-only", Order = 3185, IncludeInDefaultRun = false,
        Description = "Check that energy shortages can guide historical research without granting technology.")]
    public static void Run()
    {
        foreach (var id in new[] { "1619", "1854" }) Historical(id);
        var modern = ScenarioLibrary.Create(ScenarioLibrary.Find("2024"), 42);
        var country = Resident(modern);
        country.Market[Commodity.Energy].Satisfaction = .5f;
        var normal = ResearchSystem.Choose(modern, country);
        Check(normal != null && HistoricalIndustryResearch.Choose(modern, country, normal, false) == normal,
            "a contemporary start keeps its original research");
    }

    private static Nation Resident(Campaign world) => world.Nations.First(n =>
        !n.IsHuman && n.Population > 0 && !n.Landless && !AiFiscalPolicy.AtWar(world, n) &&
        n.Market.TryGetValue(Commodity.Energy, out var quote) && quote.Demand > .05f);

    private static void Historical(string id)
    {
        var world = ScenarioLibrary.Create(ScenarioLibrary.Find(id), 42);
        Check(ScenarioWorldCheck.AttachMap(world, out _), id + " map attached");
        var country = Resident(world);
        var initial = country.Technologies.ToArray();
        AdvanceCalendar(world);
        Check(country.Technologies.SequenceEqual(initial), id + " calendar grants no knowledge");

        var power = country.Market[Commodity.Energy];
        power.Satisfaction = 1f;
        var normal = FirstModernChoice(world, country);
        var route = ResearchRoute.Build(TechnologyCatalog.All, country, "electrification");
        Check(route.Valid && route.Next != null && route.Steps.Length > 1, id + " needs earlier discoveries");
        power.Satisfaction = .5f;
        var priority = ReadChoice(world, country);
        Check(priority == route.Next && ResearchSystem.Available(world, country, priority),
            id + " follows the ministry's first eligible step during a shortage");
        Check(BuildingRules.Refusal(world, country, BuildingKind.PowerPlant).Length > 0,
            id + " the actual building remains locked");
        Check(HistoricalIndustryResearch.Choose(world, country, normal, true) == normal,
            id + " wartime choices are preserved");
        var dated = ResearchSystem.AvailableTo(world, country).First(t => t.Era.Length > 0 && t != priority);
        Check(HistoricalIndustryResearch.Choose(world, country, dated, false) == dated,
            id + " a dated project is preserved");
        power.Satisfaction = world.Defines.AiBuildShortage;
        Check(ResearchSystem.Choose(world, country) == normal, id + " enough power restores the ordinary choice");
        power.Satisfaction = .5f;
        CheckRestrictions(world, country, normal);
        KeepManualProject(world, country, normal);
    }

    private static TechnologyDefinition ReadChoice(Campaign world, Nation country)
    {
        var before = CampaignFingerprint.Of(world);
        var topic = country.CurrentResearch;
        var known = country.Technologies.ToArray();
        var points = country.ResearchProgress.ToArray();
        var choice = ResearchSystem.Choose(world, country);
        Check(before == CampaignFingerprint.Of(world), "the suggestion preserves the campaign fingerprint");
        Check(topic == country.CurrentResearch && known.SequenceEqual(country.Technologies),
            "the suggestion neither switches the current project nor grants a discovery");
        Check(points.SequenceEqual(country.ResearchProgress), "the suggestion preserves every invested point");
        return choice;
    }

    private static void AdvanceCalendar(Campaign world)
    {
        var weeks = (2054 - world.Date.Year) * 52;
        world.Date = new GameDate(2054, 1, 1);
        for (int step = 0; step < 10; step++)
        {
            SetDay(world, (weeks + step) * 7);
            LateModernEra.Tick(world);
            if (step < 9) world.Date.Advance(168);
        }
        Check(world.HistoricalEra.Id == "multipolar", "calendar reached the final historical era");
    }

    // Pay for all earlier choices with ordinary weekly science. Do not give the
    // test country any preselected knowledge or alter any research prices.
    private static TechnologyDefinition FirstModernChoice(Campaign world, Nation country)
    {
        for (int week = 0; week < 5200; week++)
        {
            if (string.IsNullOrEmpty(country.CurrentResearch) &&
                ResearchSystem.Choose(world, country) is { Era.Length: 0 } modern) return modern;
            NextWeek(world);
        }
        throw new InvalidOperationException("The research fixture never offered an undated project.");
    }

    private static void NextWeek(Campaign world)
    {
        int day = world.ElapsedDays + (world.ElapsedDays % 7 == 0 ? 2 : 7);
        world.Date.Advance(24 * (day - world.ElapsedDays));
        SetDay(world, day);
        ResearchSystem.Tick(world);
    }

    private static void SetDay(Campaign world, int day) =>
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(world, 24L * day);

    private static void CheckRestrictions(Campaign world, Nation country, TechnologyDefinition normal)
    {
        world.SetFeature("construction", false);
        Check(ResearchSystem.Choose(world, country) == normal, "disabled construction keeps the ordinary choice");
        world.SetFeature("construction", true);

        var rule = Availability.RuleOf(Availability.Buildings, BuildingCatalog.IdOf(BuildingKind.PowerPlant));
        var goals = rule.RequiresTechnologies;
        try
        {
            rule.RequiresTechnologies = new[] { "unknown_research_fixture" };
            Check(ResearchSystem.Choose(world, country) == normal, "a missing mod goal is ignored");
        }
        finally { rule.RequiresTechnologies = goals; }

        using var change = JsonDocument.Parse("""{"PowerPlant":{"enabled":false}}""");
        var errors = new List<string>();
        try
        {
            BuildingRules.Merge(change.RootElement, errors);
            Check(errors.Count == 0 && ResearchSystem.Choose(world, country) == normal,
                "a scenario ban is respected even when the era table requests a technology");
        }
        finally { BuildingRules.ResetCatalog(); }
    }

    private static void KeepManualProject(Campaign world, Nation country, TechnologyDefinition normal)
    {
        world.SetPlayer(country.Id);
        if (!country.IsHuman) world.AddHumanSeat(country.Id);
        var command = new SetResearchCommand { IssuerId = country.Id, TechnologyId = normal.Id };
        command.Apply(world);
        Check(country.IsHuman && command.Set, "the player can still choose the cheaper project");
        NextWeek(world);
        Check(country.CurrentResearch == normal.Id && country.ResearchProgress.GetValueOrDefault(normal.Id) > 0f,
            "a current project receives real weekly research and is not interrupted");
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
        Console.WriteLine("PASS historical industry " + message);
    }
}
