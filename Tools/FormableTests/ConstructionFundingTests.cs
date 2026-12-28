using System;
using System.Collections.Generic;
using DealOrForce.Simulation;

static class ConstructionFundingTests
{
    private static int failures;
    private static void Check(bool ok, string message)
    {
        Console.WriteLine((ok ? "PASS " : "FAIL ") + "construction funding: " + message);
        if (!ok) failures++;
    }

    private static (Campaign C, Nation N, ConstructionProject Project) Fixture(float capacity, float cash, float cost = 4)
    {
        var c = new Campaign(20261015) { ScenarioId = "construction_funding_fixture" };
        var n = new Nation { Id = 0, Tag = "CFD", MapIndex = 501, Population = 1000000,
            Treasury = cash, ConstructionCapacity = capacity };
        c.Nations.Add(n);
        c.States.Add(new ScenarioState { Id = "funded_site", MapIndex = 3001, NationMapIndex = 501,
            NationId = "CFD", Population = 1000000 });
        var project = new ConstructionProject { Id = 1, NationId = n.Id, StateMapIndex = 3001,
            Building = BuildingKind.CivilianIndustry, Cost = cost, DurationDays = 20 };
        c.Construction.Add(project);
        return (c, n, project);
    }

    public static void Run()
    {
        failures = 0;
        // Construction capacity is the speed of the work (ConstructionCost.Pace): capacity 2 works
        // a site 1.25 days a day and pays it 1.25 days of its price a day. Until 1 November 2026 it
        // paid early and finished on the same date, which is what the old checks here pinned.
        var (c, n, project) = Fixture(2, 10);
        for (var day = 0; day < 10; day++) ConstructionSystem.Tick(c);
        Check(c.Construction.Count == 1 && MathF.Abs(project.ProgressDays - 12.5f) < .0001f && MathF.Abs(project.Paid - 2.5f) < .0001f,
            $"high capacity works and pays a site 1.25 days a day (work {project.ProgressDays:0.###}, paid {project.Paid:0.###})");
        for (var day = 0; day < 6; day++) ConstructionSystem.Tick(c);
        Check(c.Construction.Count == 0,
            "high capacity finishes a 20-day site in 16 days");
        Check(MathF.Abs(n.Treasury - 6) < .0001f && project.Paid <= 4.0001f,
            "building faster costs exactly the contract price, no more");
        Check(c.States[0].Buildings.GetValueOrDefault(BuildingKind.CivilianIndustry) == 1,
            "one fully paid completed site delivers exactly one real building");

        (c, n, project) = Fixture(1, 10);
        for (var day = 0; day < 19; day++) ConstructionSystem.Tick(c);
        Check(c.Construction.Count == 1, "capacity one still needs the catalogue's full build time");
        ConstructionSystem.Tick(c);
        Check(c.Construction.Count == 0 && MathF.Abs(n.Treasury - 6) < .0001f, "capacity one finishes on the catalogue's day");

        var d = new Defines();
        Check(ConstructionCost.Pace(d, 0.1f) == 0.25f && ConstructionCost.Pace(d, 0.6f) == 0.6f && ConstructionCost.Pace(d, 1f) == 1f,
            "below one, capacity slows the work as it always did, never under a quarter");
        Check(ConstructionCost.Pace(d, 3f) > ConstructionCost.Pace(d, 2f) &&
              ConstructionCost.Pace(d, 3f) - ConstructionCost.Pace(d, 2f) < ConstructionCost.Pace(d, 2f) - ConstructionCost.Pace(d, 1f) &&
              ConstructionCost.Pace(d, 1000f) <= d.ConstructionPaceCeiling,
            "above one, every point of capacity is worth less than the last, up to the ceiling");
        d.ConstructionPaceCeiling = 1f;
        Check(ConstructionCost.Pace(d, 5f) == 1f, "a ceiling of one turns the capacity bonus off");

        (c, n, project) = Fixture(1, 0); project.Paid = project.Cost; project.ProgressDays = 4;
        ConstructionSystem.Tick(c);
        Check(project.ProgressDays == 5 && n.Treasury == 0 && project.Paid == project.Cost,
            "a fully funded site continues working when the national cash account later reaches zero");
        for (var day = 5; day < 20; day++) ConstructionSystem.Tick(c);
        Check(c.Construction.Count == 0, "a prefunded cashless site can actually finish instead of blocking the queue forever");

        (c, n, project) = Fixture(.25f, 10);
        for (var day = 0; day < 79; day++) ConstructionSystem.Tick(c);
        Check(c.Construction.Count == 1, "low capacity still cannot complete before its bill is funded");
        ConstructionSystem.Tick(c);
        Check(c.Construction.Count == 0 && MathF.Abs(n.Treasury - 6) < .0001f && project.Paid <= 4,
            "low capacity finishes after the same total contract price, not a discounted building");

        (c, n, project) = Fixture(1, 0);
        ConstructionSystem.Tick(c);
        Check(project.ProgressDays == 0 && project.Paid == 0 && c.Construction.Count == 1,
            "an unpaid cashless site remains suspended");
        // Since 15 November 2026 the work follows the money: half a day's payment is half a day's
        // work, so a queue held to a weekly ceiling is not promised a date it cannot keep.
        n.Treasury = .1f; ConstructionSystem.Tick(c);
        Check(MathF.Abs(project.ProgressDays - .5f) < .000001f && MathF.Abs(project.Paid - .1f) < .000001f && n.Treasury == 0,
            "partial daily funding buys that part of a day's work");

        (c, n, project) = Fixture(1, 0, 0);
        for (var day = 0; day < 20; day++) ConstructionSystem.Tick(c);
        Check(c.Construction.Count == 0 && n.Treasury == 0,
            "a modded zero-price project needs its work time but not a fabricated cash charge");

        (c, n, project) = Fixture(1, 0); project.Paid = 5;
        ConstructionSystem.Tick(c);
        Check(n.Treasury == 0 && project.Paid == 5 && project.ProgressDays == 1,
            "an old overpaid save resumes work without minting a retrospective refund");
        (c, n, project) = Fixture(1, 10, -4);
        ConstructionSystem.Tick(c);
        Check(n.Treasury == 10 && project.Paid == 0 && project.ProgressDays == 0,
            "an invalid negative-price saved project cannot mint a construction refund");
        (c, n, project) = Fixture(1, 10); project.Paid = float.NaN;
        ConstructionSystem.Tick(c);
        Check(n.Treasury == 10 && project.ProgressDays == 0,
            "non-finite project accounting does not poison the national cash account");
        // A large float balance rounds each daily debit. The two prices round
        // in opposite directions and both are exactly representable in total.
        foreach (float price in new[] { 2f, 3f })
        {
            (c, n, project) = Fixture(1, 2048f, price);
            for (int day = 0; day < 20; day++) ConstructionSystem.Tick(c);
            Check(c.Construction.Count == 0 && n.Treasury == 2048f - price && project.Paid == price,
                $"a standard site collects its actual {price} in a large treasury");
        }

        (c, n, project) = Fixture(1, 10000f, .28065f);
        for (int day = 0; day < 20; day++) ConstructionSystem.Tick(c);
        double actual = 10000d - n.Treasury;
        Check(c.Construction.Count == 0 && project.Paid == project.Cost && actual > 0d &&
            actual == project.Paid + (double)project.WorkshopPaymentRemainder,
            "a final debit below the treasury precision is not billed endlessly");

        (c, n, project) = Fixture(1, 10000f, .0001f);
        ConstructionSystem.Tick(c);
        Check(c.Construction.Count == 1 && project.Paid == 0 && project.ProgressDays == 0 &&
            project.Waiting == ConstructionQueue.Invalid && n.Treasury == 10000f,
            "an unrepresentable price cannot deliver a free project");
        n.Treasury = 1f;
        for (int day = 0; day < 20; day++) ConstructionSystem.Tick(c);
        Check(c.Construction.Count == 0 && n.Treasury < 1f && project.Paid == project.Cost,
            "work resumes when the price can be debited");

        (c, n, project) = Fixture(1, 1, 2);
        project.ProgressDays = 18.99f;
        project.Paid = 1.899f;
        ConstructionSystem.Tick(c);
        Check(c.Construction.Count == 0 && MathF.Abs(n.Treasury - .899f) < .000001f && project.Paid == 2,
            "the last fraction of work does not forgive the last fraction of the bill");
        (c, n, project) = Fixture(1, 10);
        project.WorkshopPaymentRemainder = float.NaN;
        ConstructionSystem.Tick(c);
        Check(n.Treasury == 10 && project.Paid == 0 && project.ProgressDays == 0,
            "a non-finite saved payment remainder cannot poison the treasury");
        (c, n, project) = Fixture(1, 2048f, 4f);
        c.Defines.ConstructionBudgetShare = .5f;
        c.Defines.ConstructionTreasuryDrawWeeks = 0f;
        c.Defines.ConstructionSitesInParallel = true;
        c.Defines.ConstructionSitesBase = 2;
        n.LedgerBudgetLastWeek = new float[BudgetCore.All.Count];
        n.LedgerBudgetLastWeek[0] = .7f;
        project.DurationDays = 100;
        var second = new ConstructionProject { Id = 2, NationId = n.Id, StateMapIndex = 3001,
            Building = BuildingKind.ArmsIndustry, Cost = 4f, DurationDays = 100 };
        c.Construction.Add(second);
        double daily = ConstructionQueue.WeeklyCeiling(c, n) / 7d;
        ConstructionSystem.Tick(c);
        double debit = 2048d - n.Treasury;
        Check(project.Paid > 0 && second.Paid > 0 && debit > 0 && debit <= daily &&
            debit == (double)project.Paid + second.Paid,
            "the combined real debits of two sites never exceed the daily budget");
        if (failures > 0) throw new Exception($"construction funding: {failures} failed checks");
    }
}
