// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;

/// <summary>Two contracts across an observed week of the historical clock.</summary>
internal static class EraConstructionContinuityTests
{
    private const BuildingKind Plant = BuildingKind.CivilianIndustry;

    [TestSuite("--construction-era-transition-only", IncludeInDefaultRun = false,
        Description = "Two factory orders across a real era transition, live and restored before it")]
    public static void Run()
    {
        var trace = MoneyLedger.Sources;
        var folder = Directory.CreateTempSubdirectory("dof-era-contract-");
        MoneyLedger.Sources = new();
        try
        {
            Compare(folder.FullName, "1619", 1650, 1720);
            Compare(folder.FullName, "1854", 1870, 1905);
        }
        finally
        {
            MoneyLedger.Sources = trace;
            foreach (var file in folder.EnumerateFiles()) file.Delete();
            folder.Delete();
        }
    }

    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("Construction across eras: " + detail);
    }

    private static Campaign Approach(string scenario, int earliest, int latest)
    {
        var world = ScenarioLibrary.Create(ScenarioLibrary.Find(scenario), 1);
        if (!ScenarioWorldCheck.AttachMap(world, out var error)) throw new InvalidOperationException(error);
        world.ConfigureSinglePlayer(world.NationByTag("FRA").Id);
        world.IsPaused = false;

        // Only the distant approach is accelerated. Keep the weekly observations,
        // including earned signs. The era and its internal clock are never assigned.
        var hours = typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours));
        void CalendarDay()
        {
            world.Date.Advance(24);
            hours.SetValue(world, world.ElapsedHours + 24);
            LateModernEra.Tick(world);
        }
        var era = world.HistoricalEra;
        string original = era.Id;
        while (world.Date.Year < earliest - 1 || world.Date.Month < 11) CalendarDay();
        int firstYear = era.SignalsMet >= era.RequiredSignals ? earliest : latest;
        int wait = 0;
        var date = world.Date;
        while (date.Year < firstYear || (world.ElapsedDays + wait) % 7 != 0)
        {
            date.Advance();
            wait++;
        }
        for (int day = 0; day < wait - 14; day++) CalendarDay();
        Require(world.HistoricalEra.Id == original, "unexpected starting era");
        return world;
    }

    private static ConstructionProject Order(Campaign world, int stateIndex)
    {
        var nation = world.Player;
        var region = world.StateByMapIndex(stateIndex);
        var quote = ConstructionCost.Quote(world, nation, region, Plant);
        var cash = nation.Treasury;
        var jobs = MarketSystem.RegionalJobDemand(world, nation, region);
        int prior = world.Construction.Count;
        world.Commands.Enqueue(new QueueConstructionCommand
        {
            IssuerId = nation.Id, StateMapIndex = stateIndex, Building = Plant
        });
        world.Commands.ApplyAll(world);
        Require(world.Construction.Count == prior + 1, "order refused");
        var project = world.Construction[^1];
        Require(project.Cost == quote.Cost && project.Size == quote.LevelSize &&
            project.DurationDays == ConstructionCost.WorkDays(world, nation, Plant), "quote changed on acceptance");
        Require(project.Paid == 0 && nation.Treasury == cash &&
            MarketSystem.RegionalJobDemand(world, nation, region) == jobs, "an order is not yet a working factory");
        return project;
    }

    private static void Advance(Campaign world)
    {
        int day = world.ElapsedDays;
        MoneyLedger.Sources.Clear();
        world.TickDay();
        Require(world.ElapsedDays == day + 1, "clock stopped on " + world.Date);
    }

    // Signs can be earned by the first real week before the calendar limit.
    // Keep only the save from the eve of the actual transition.
    private static void Cross(Campaign world, ConstructionProject project, string folder, out ulong eve, out double paid)
    {
        var previous = world.HistoricalEra.Id;
        var expected = world.HistoricalEra.NextId;
        for (int week = 0; week < 2; week++)
        {
            for (int day = 0; day < 6; day++) Advance(world);
            Require((world.ElapsedDays + 1) % 7 == 0 && world.HistoricalEra.Id == previous &&
                project.Paid > 0 && project.Paid < project.Cost && world.Construction.Contains(project), "no partly paid site on the eve");
            eve = CampaignFingerprint.ForNetwork(world);
            paid = Credit(project);
            SaveSystem.Save(folder, "eve", world, "tests");
            Advance(world);
            if (world.HistoricalEra.Id == expected) return;
        }
        throw new InvalidOperationException("The historical clock did not cross the intended gate.");
    }

    private static double Credit(ConstructionProject project) =>
        (double)project.Paid + project.WorkshopPaymentRemainder;

    private readonly record struct Terms(float Cost, float Size, int Days)
    {
        public Terms(ConstructionProject project) : this(project.Cost, project.Size, project.DurationDays) { }
    }

    private readonly record struct Reading(int Day, double Debit, double PaidOld, double PaidNew,
        float WorkOld, float WorkNew, float Cash, float Tax, float Workers, long Jobs,
        float Upkeep, int Levels, uint Random, ulong Hash);

    private static Reading Read(Campaign c, ConstructionProject old, ConstructionProject next)
    {
        var n = c.Player;
        var state = c.StateByMapIndex(old.StateMapIndex);
        double debit = -MoneyLedger.Sources.Where(row => row.Key.Nation == n.Id &&
            row.Key.Flow == MoneyFlow.BuildingSites).Sum(row => row.Value);
        return new Reading(c.ElapsedDays, debit, Credit(old), Credit(next), old.ProgressDays,
            next.ProgressDays, n.Treasury, n.WeeklyTaxIncome, MarketSystem.WorkersAvailable(state),
            BuildingEraPresentation.InstalledJobs(c, n, state, Plant),
            EconomyValueAdded.BuildingWeeklyUpkeepOutputUnits(c, n, state, Plant),
            state.Buildings.GetValueOrDefault(Plant), c.Random.State,
            c.ElapsedDays % 14 == 0 ? CampaignFingerprint.ForNetwork(c) : 0);
    }

    private static List<Reading> Complete(Campaign world, ConstructionProject old, Terms original, double paid)
    {
        var next = Order(world, old.StateMapIndex);
        var revised = new Terms(next);
        var results = new List<Reading>();
        int before = world.StateByMapIndex(old.StateMapIndex).Buildings.GetValueOrDefault(Plant);
        Require(next.Id != old.Id && next.StateMapIndex == old.StateMapIndex, "second site identity");
        for (int day = 0; day < 365; day++)
        {
            if (day > 0) Advance(world);
            Require(original == new Terms(old) && revised == new Terms(next), "contract changed after acceptance");
            var row = Read(world, old, next);
            results.Add(row);
            double credit = row.PaidOld + row.PaidNew;
            // Each of the two balance changes is rounded to a float, as are both progress credits.
            double margin = 8d * (MathF.BitIncrement(row.Cash) - row.Cash) + 1e-8;
            Require(credit >= paid && Math.Abs(credit - paid - row.Debit) <= margin,
                "payment repeated or lost on " + world.Date);
            paid = credit;
            if (world.Construction.Contains(old) || world.Construction.Contains(next)) continue;
            Require(old.Progress >= .999f && next.Progress >= .999f && row.Levels == before + 2 &&
                row.Jobs > 0 && row.Upkeep > 0, "both orders must enter service");
            return results;
        }
        throw new InvalidOperationException("The two sites never completed.");
    }

    private static void Compare(string folder, string scenario, int earliest, int latest)
    {
        var world = Approach(scenario, earliest, latest);
        var region = world.StatesOf(world.Player).MaxBy(s => s.Population);
        var old = Order(world, region.MapIndex);
        var terms = new Terms(old);
        Cross(world, old, folder, out var eve, out var paid);
        var live = Complete(world, old, terms, paid);
        ulong final = CampaignFingerprint.ForNetwork(world);

        var result = SaveSystem.Load(folder, "eve", "tests");
        Require(result.Success, result.Warning);
        var copy = result.Campaign;
        // Attach a separate map. Province ownership is mutable during a full replay.
        if (!ScenarioWorldCheck.AttachMap(copy, out var error)) throw new InvalidOperationException(error);
        Require(CampaignFingerprint.ForNetwork(copy) == eve, "the eve did not reload exactly");
        var restored = copy.Construction.Single(p => p.Id == old.Id);
        Advance(copy);
        Require(copy.HistoricalEra.Id == world.HistoricalEra.Id, "wrong era after reload");
        var replay = Complete(copy, restored, terms, paid);
        Require(live.SequenceEqual(replay) && CampaignFingerprint.ForNetwork(copy) == final,
            "daily charges, staffing, tax, upkeep or completion changed after reload");
        Console.WriteLine($"PASS construction across eras {scenario}: {live.Count} daily pairs and both sites complete");
    }
}
