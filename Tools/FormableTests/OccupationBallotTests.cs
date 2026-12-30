// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using DealOrForce.Simulation;

internal static class OccupationBallotTests
{
    [TestSuite("--occupation-ballot-only", IncludeInDefaultRun = false,
        Description = "Check unilateral entries, occupied capitals, parallel annexations and declared votes.")]
    public static void Run()
    {
        ExpiredBasis();
        ContractTakesPriority();
        ProclaimedShare();
        Console.WriteLine("PASS occupation ballots");
    }

    private static void Check(bool valid, string detail)
    {
        if (!valid) throw new InvalidOperationException("Annexation under arms: " + detail);
    }

    private static Campaign Occupied()
    {
        var world = LandArrangementTests.Fixture();
        var area = world.StateByMapIndex(3003);
        Check(LandArrangementSystem.SendTroops(world, world.Nations[0], area, out _), "entry");
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours)).SetValue(world, 369L * 24);
        return world;
    }

    private static void ExpiredBasis()
    {
        var c = Occupied();
        var troop = c.LandArrangements.Single();
        var holder = c.Nations[0];
        var owner = c.Nations[1];
        owner.FoundedCultures.Add("TENANTISH");
        var before = CampaignFingerprint.Of(c);
        Check(!LandArrangementSystem.HoldReferendum(c, holder, troop, out _), "shared culture");
        Check(!LandArrangementSystem.ProclaimRepublic(c, holder, troop, out _), "same test for breakaway");
        Check(CampaignFingerprint.Of(c) == before, "refusal consumes no state");
        LandArrangementSystem.Tick(c);
        Check(!c.LandArrangements.Contains(troop), "withdrawal on the next review");
        foreach (var province in c.ProvinceMap.ProvincesOfState(3003))
            Check(c.ProvinceController[province] == owner.MapIndex, "returned control");
    }

    private static void ContractTakesPriority()
    {
        var c = Occupied();
        var region = c.StateByMapIndex(3003);
        var holder = c.Nations[0];
        var entry = c.LandArrangements.Single();
        region.HeldById = holder.Id;
        region.HeldSinceDay = 0;
        Check(HeldRegions.Administered(c, region), "economic administration is live");
        Check(!HeldRegions.HoldReferendum(c, holder, region, out _), "no second vote by parallel command");
        c.Nations[1].CapitalStateMapIndex = region.MapIndex;
        Check(!LandArrangementSystem.HoldReferendum(c, holder, entry, out _), "capital moved after entry");
        entry.Origin = "armistice";
        c.Nations[1].FoundedCultures.Add("tenantish");
        LandArrangementSystem.Tick(c);
        Check(c.LandArrangements.Contains(entry), "armistice is a different legal basis");
    }

    private static void ProclaimedShare()
    {
        var results = new System.Collections.Generic.HashSet<string>();
        for (var skip = 0; skip < 8; skip++)
        {
            var c = Occupied();
            c.Date = new GameDate(1619, 7, 1);
            for (var i = 0; i < skip; i++) c.Random.NextUInt();
            var entry = c.LandArrangements.Single();
            Check(LandArrangementSystem.HoldReferendum(c, c.Nations[0], entry, out _), "valid mandate");
            var vote = c.Chronicle.Entries.Last(e => e.Kind == "annexed_by_referendum");
            Check(c.StateByMapIndex(3003).NationMapIndex == c.Nations[0].MapIndex, "title transferred");
            results.Add(vote.Subject);
            if (skip == 0) CheckTranslation(c, vote);
        }
        Check(results.Count > 3, "support never forces a fixed percentage");
    }

    private static void CheckTranslation(Campaign c, ChronicleEntry vote)
    {
        var previous = Loc.Language;
        try
        {
            foreach (var language in Loc.Languages)
            {
                Loc.Language = language;
                var text = NewsFeed.TextFor(c, vote);
                Check(text.Contains(vote.Subject), language + " vote result");
                Check(!text.Contains("chronicle."), language + " raw key");
                Check(Loc.Has(OccupationBallot.Label(c)), language + " assembly action");
                var modern = vote with { Date = new GameDate(2024, 7, 1) };
                Check(text != NewsFeed.TextFor(c, modern), language + " use record date");
            }
        }
        finally { Loc.Language = previous; }
    }
}
