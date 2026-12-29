using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using DealOrForce.Simulation;

internal static class IndustryEraTests
{
    private const string Arsenal = "strategic_aerospace_arsenal";

    [TestSuite("--industry-era-only", Order = 3267, IncludeInDefaultRun = false,
        Description = "Dated industry and air arsenal orders, mod overrides and existing contracts.")]
    public static void Run()
    {
        try
        {
            foreach (var year in new[] { "1619", "1854", "1986", "2024" })
                CheckScenario(year);
        }
        finally { ScenarioHistory.UseBase(); }
    }

    private static void CheckScenario(string year)
    {
        var c = ScenarioLibrary.Create(ScenarioLibrary.Find(year), 42);
        Check(ScenarioWorldCheck.AttachMap(c, out _), year + " map");
        var n = c.Player;
        var state = c.StatesOf(n).First(s => s.Population > 0 && !LakeRegions.IsWaterState(s));
        // Make a rich, literate region with banked air experience, even in old saves.
        // Insufficient resources must not mask a missing rule.
        n.Treasury = 100_000f;
        n.PoliticalPoints = n.AirExperience = 100;
        state.Population = 5_000_000;
        state.Literacy = 0.9f;
        state.WarDamage = 0;
        var modern = year is "1986" or "2024";
        Check(GrandProjects.IsEnabled(c), year + " projects enabled");
        CheckBuilding(c, n, state, "IndustrialPark", year != "1619");
        CheckBuilding(c, n, state, "LogisticsHub", modern);
        CheckBuilding(c, n, state, "SemiconductorFab", modern);
        CheckBuilding(c, n, state, "CleanEnergyPlant", modern);
        CheckBuilding(c, n, state, "Agriculture", true);
        CheckArsenal(c, n, state, modern);
        if (year == "1619")
        {
            c.Date = new GameDate(1630, 1, 1);
            CheckBuilding(c, n, state, "SemiconductorFab", false);
            CheckArsenal(c, n, state, false);
            CheckSavedContracts(c, n, state);
        }
        if (year == "1854")
        {
            var week = 0;
            void Advance(int latest)
            {
                typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, 24L * 7 * ++week);
                c.Date = new GameDate(latest, 1, 1);
                LateModernEra.Tick(c);
            }
            Advance(1905);
            Advance(1925);
            Advance(1960);
            CheckBuilding(c, n, state, "SemiconductorFab", true);
            CheckBuilding(c, n, state, "CleanEnergyPlant", false);
            CheckArsenal(c, n, state, false);
            Advance(1986);
            CheckBuilding(c, n, state, "CleanEnergyPlant", true);
            c.SetFeature("aviation", false);
            CheckArsenal(c, n, state, false);
            c.SetFeature("aviation", true);
            c.SetFeature("drones", false);
            CheckArsenal(c, n, state, false);
            c.SetFeature("drones", true);
            CheckArsenal(c, n, state, true);
        }
    }

    private static void CheckBuilding(Campaign c, Nation n, ScenarioState state, string id, bool open)
    {
        Check(BuildingCatalog.TryParse(id, out var kind), id + " registered");
        var fiscal = new AiFiscalAssessment(AiFiscalReason.Ready, n.Treasury, 0, 0, 0, 0, 0);
        var count = c.Construction.Count;
        var cash = n.Treasury;
        var refusal = ConstructionAdmission.Refusal(c, n, state, kind);
        var ai = AiFiscalPolicy.CanStartProject(c, n, kind, fiscal);
        new QueueConstructionCommand { IssuerId = n.Id, StateMapIndex = state.MapIndex, Building = kind }.Apply(c);
        Check((refusal.Length == 0) == open && ai == open && c.Construction.Count == count + (open ? 1 : 0)
            && n.Treasury == cash, $"{c.Date.Year} {id}: open={open}, AI={ai}, refusal={refusal}");
        if (open) c.Construction.Remove(c.Construction.Last());
    }

    private static void CheckArsenal(Campaign c, Nation n, ScenarioState state, bool open)
    {
        var count = c.GrandProjects.Count;
        var before = (n.Treasury, n.PoliticalPoints, n.AirExperience);
        bool allowed = GrandProjects.CanStart(c, n, state, Arsenal, out var reason);
        new StartGrandProjectCommand(n.Id, Arsenal, state.MapIndex).Apply(c);
        Check(allowed == open && c.GrandProjects.Count == count + (open ? 1 : 0) &&
            (open || (reason.Length > 0 && before == (n.Treasury, n.PoliticalPoints, n.AirExperience))),
            $"{c.Date.Year} arsenal: open={open}, refusal={reason}");
    }

    private static void CheckSavedContracts(Campaign c, Nation n, ScenarioState state)
    {
        // The large balance used to isolate availability cannot represent even the
        // whole 1630 quote. Fund both contracts from a balance that can pay by day.
        // ConstructionFundingTests separately exercises the unrepresentable case.
        n.Treasury = 10f;
        // Simulate a scenario mod allowing two contracts, followed by its removal.
        using var patch = JsonDocument.Parse("""
            {
              "buildings": { "SemiconductorFab": { "remove": true } },
              "grand_projects": { "strategic_aerospace_arsenal": { "remove": true } }
            }
            """);
        var errors = new List<string>();
        Availability.Merge(patch.RootElement, errors);
        try
        {
            Check(errors.Count == 0, "valid availability override");
            CheckBuilding(c, n, state, "SemiconductorFab", true);
            Check(BuildingCatalog.TryParse("SemiconductorFab", out var fab), "fab catalogue id");
            new QueueConstructionCommand { IssuerId = n.Id, StateMapIndex = state.MapIndex, Building = fab }.Apply(c);
            CheckArsenal(c, n, state, true);
        }
        finally { Availability.ResetCatalog(); }

        var site = c.Construction.Last();
        var project = c.GrandProjects.Last();
        Check(BuildingRules.Refusal(c, n, site.Building).Length > 0 &&
            !Availability.Allowed(c, n, Availability.GrandProjects, Arsenal), "restrictions restored");
        CheckExistingSitePayment(c, n, site);
        project.Status = GrandProjectStatus.AwaitingStageFunding;
        new AdvanceGrandProjectStageCommand(n.Id, project.Id).Apply(c);
        Check(project.Stage == 2, "existing project can fund its next stage");
    }

    private static void CheckExistingSitePayment(Campaign c, Nation n, ConstructionProject site)
    {
        double before = n.Treasury;
        c.StepOpensNewDay = true;
        ConstructionSystem.Tick(c);
        Check(site.ProgressDays > 0 && site.Paid > 0, "earlier construction is still funded");
        Check(before - n.Treasury == site.Paid + (double)site.WorkshopPaymentRemainder,
            "a restricted contract credits exactly the amount debited");
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new InvalidOperationException("Industry era: " + label);
        Console.WriteLine("PASS industry era: " + label);
    }
}
