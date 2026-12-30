// SPDX-License-Identifier: GPL-3.0-only
using System;
using DealOrForce.Simulation;

internal static class FleetQueueMergeTests
{
    [TestSuite("--fleet-queue-merge-only", IncludeInDefaultRun = false,
        Description = "Fleet merges preserve paid work, reject incompatible terms and cannot duplicate hulls.")]
    public static void Run()
    {
        Duplicate();
        Compatible();
        Incompatible();
        Limit();
    }

    private static void Check(bool success, string detail)
    {
        if (!success) throw new InvalidOperationException("Fleet merge: " + detail);
        Console.WriteLine("PASS fleet merge: " + detail);
    }

    private static (Campaign Campaign, Fleet First, Fleet Other) Pair()
    {
        var c = ExclaveSupplyTests.Rack();
        c.ConfigureSinglePlayer(0);
        c.Date = new GameDate(2024, 1, 1);
        c.Defines.AiNavalAmbition = 0;
        c.Defines.AiNavalReviewDays = 1;
        for (int i = 0; i < 2; i++)
            new CommissionNewFleetCommand { IssuerId = 0, ProvinceId = 1, Hulls = 1,
                Mode = MobilisationMode.Standard }.Apply(c);
        return (c, c.Fleets[0], c.Fleets[1]);
    }

    private static void Duplicate()
    {
        var (c, first, other) = Pair();
        new OrderHullsCommand { IssuerId = 0, FleetId = other.Id, Count = 2,
            Mode = MobilisationMode.RapidCallUp }.Apply(c);
        Shipbuilding.Tick(c);
        var paid = other.HullProgress;
        var cmd = new MergeFleetsCommand { IssuerId = 0, FleetIds = new[] { first.Id, other.Id, other.Id } };
        cmd.Apply(c);
        Check((cmd.Merged, c.Fleets.Count, first.Hulls, first.HullsOrdered) == (1, 1, 2, 2), "one source, once");
        Check(paid > 0 && (first.HullProgress, first.HullOrderMode) == (paid, MobilisationMode.RapidCallUp),
            "the surviving queue has its paid fraction and original mode");
        Check(FleetGroups.Merge(c, first, new[] { other }) == 0 && first.Hulls == 2, "stale identities cannot be used again");
    }

    private static void Compatible()
    {
        var (c, first, other) = Pair();
        first.HullsOrdered = other.HullsOrdered = 2;
        first.HullProgress = other.HullProgress = .75f;
        var n = c.Nations[0];
        var payment = (n.Treasury, n.Stability);
        FleetGroups.Merge(c, first, new[] { other });
        Check((first.Hulls, first.HullsOrdered, first.HullProgress) == (3, 3, .5f),
            "two paid three-quarter hulls transfer exactly 1.5 units of work");
        Check((n.Treasury, n.Stability) == payment, "merging does not pay for completed work again");
    }

    private static void Incompatible()
    {
        var (c, first, other) = Pair();
        first.HullsOrdered = other.HullsOrdered = 1;
        other.HullOrderMode = MobilisationMode.TotalMobilisation;
        Check(FleetGroups.Merge(c, first, new[] { other }) == 0, "joining cannot silently reprice an existing queue");
        other.HullOrderMode = MobilisationMode.Standard;
        first.HullsOrdered = 2000;
        Check(FleetGroups.Merge(c, first, new[] { other }) == 0 && c.Fleets.Count == 2,
            "a merger cannot bypass the 2000 limit");
    }

    private static void Limit()
    {
        var (c, first, _) = Pair();
        c.ConfigureSinglePlayer(1);
        first.Establishment = 4000;
        Shipbuilding.Tick(c);
        Check(first.HullsOrdered == 2000, "the monthly review obeys the same order cap");
        first.HullsOrdered = 2900;
        new OrderHullsCommand { IssuerId = 0, FleetId = first.Id, Count = -1 }.Apply(c);
        Check(first.HullsOrdered == 2899, "cancelling one legacy hull cannot erase the remainder");
    }
}
