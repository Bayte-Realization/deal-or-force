// SPDX-License-Identifier: GPL-3.0-only
using System;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

internal static class ClashRallyTests
{
    [TestSuite("--clash-rally-only", IncludeInDefaultRun = false,
        Description = "One national rally per escalation review across all pairs, slices and human seats")]
    internal static void Run()
    {
        bool previous = NativeKernelsLoader.EnableEscalationReview;
        try
        {
            foreach (bool native in new[] { false, true })
            {
                NativeKernelsLoader.EnableEscalationReview = native;
                Check(false, 0);
                Check(true, 140);
            }
        }
        finally { NativeKernelsLoader.EnableEscalationReview = previous; }
        Console.WriteLine("PASS one clash rally per review for the player and AI");
    }

    private static void Check(bool player, int centre)
    {
        var c = new Campaign(353);
        c.Defines.EscalationReviewDays = 7;
        c.Defines.TensionFallRate = 0f;
        c.Defines.TensionClashesAt = 70f;
        c.Defines.TensionHysteresis = 6f;
        c.Defines.QuarrelStep = false;
        c.Defines.IncidentChance = 0;
        c.Defines.BorderWarChancePerWeek = 0;
        c.Defines.ClashWarSupportPerWeek = .003f;
        c.Defines.ClashLossesPerWeek = 10f;
        for (int id = 0; id <= 140; id++)
            c.AddNation(new Nation
            {
                Id = id, Tag = $"C{id}", Name = $"Country {id}", MapIndex = id + 1,
                Population = 1000000, Gdp = 100, IsHuman = player && id == centre,
                ManpowerReserve = 10000, WarSupport = .35f, Ideology = "liberalism"
            });

        if (player) c.SetPlayer(centre);
        float expected = .35f;
        for (int pass = 0; pass < 2; pass++)
        {
            typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, (2 + 7 * pass) * 24L);
            float prior = c.Nations[centre].ManpowerReserve;
            for (int id = 0; id <= 140; id++)
            {
                if (id == centre) continue;
                var row = CampaignDiplomacy.Get(c, centre, id);
                // An ongoing clash in the hysteresis band, with no new war or incident.
                row.Tension = 69f;
                row.TensionStage = (int)TensionStage.Clashes;
                row.ClashLosses = 0;
            }
            // The first 128 pairs fit a native slice. The remaining twelve use the ordinary loop.
            Escalation.Tick(c);
            expected += c.Defines.ClashWarSupportPerWeek;
            float lost = 0;
            for (int id = 0; id <= 140; id++)
            {
                if (id == centre) continue;
                var pair = CampaignDiplomacy.Peek(c, centre, id);
                if (pair is null || pair.ClashLosses <= 0 || c.Nations[id].WarSupport != expected)
                    throw new Exception($"Missing clash for {id} on pass {pass}");
                lost += pair.ClashLosses * .5f;
            }
            if (prior - c.Nations[centre].ManpowerReserve != lost)
                throw new Exception("Each active pair must still lose its own people.");
            if (c.Nations[centre].WarSupport != expected)
                throw new Exception($"Rally counted more than once for seat {centre} on pass {pass}.");
        }
    }
}
