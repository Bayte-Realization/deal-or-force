using System;
using DealOrForce.Simulation;

static class MovementSponsorOrderTests
{
    [TestSuite("--movement-sponsor-order-only", Order = 3598,
        Description = "Landless movement income and GDP survive sponsor dictionary compaction")]
    public static void Run()
    {
        // Day 7492, MJL: seventeen sponsors pay the full rate and one hits the treasury cap.
        // A live dictionary can reuse a removed slot that a save no longer contains.
        const float annual = 0.05f, limited = 0.001401f, initialGdp = 0.90168124f;
        static float Payment(int id) => id == 0 ? limited * 0.01f : annual / 52f;
        static float Gdp(float income) => M.Lerp(initialGdp, income * 52f, 0.3f);
        float ordered = 0f, compacted = 0f;
        for (int i = 0; i < 18; i++)
        {
            ordered += Payment(i);
            compacted += Payment((i + 1) % 18);
        }
        if (ordered == compacted || Gdp(ordered) == Gdp(compacted))
            throw new Exception("The fixture no longer exposes insertion-order rounding");

        foreach (bool reuse in new[] { true, false })
        {
            var c = new Campaign(1130310635);
            for (int i = 0; i < 18; i++)
            {
                var sponsor = c.AddNation(new Nation { Tag = $"S{i:00}", MapIndex = i + 1 });
                sponsor.Treasury = i == 0 ? limited : 1f;
                c.States.Add(new ScenarioState { MapIndex = i + 1, NationMapIndex = sponsor.MapIndex, Population = 1000 });
            }
            var m = new MovementState { Id = "mejlis_of_the_crimean_tatar_people", Landless = true };
            var nation = c.AddNation(new Nation { Tag = "MJL", MapIndex = 946, Movement = m, Gdp = initialGdp });
            c.InvalidateStateIndex();
            if (reuse) m.SponsoredBy.Add(99, annual);
            for (int i = 1; i < 18; i++) m.SponsoredBy.Add(i, annual);
            if (reuse) m.SponsoredBy.Remove(99);
            m.SponsoredBy.Add(0, annual);

            MovementRules.Week(c, nation);
            if (m.SponsoredBy.Count != 18 || m.SponsorsWeekly != ordered || m.IncomeWeekly != ordered ||
                nation.Gdp != Gdp(ordered))
                throw new Exception($"Sponsor order (reuse={reuse}): paid {m.SponsorsWeekly:R}, GDP {nation.Gdp:R}");
            for (int i = 0; i < 18; i++)
                if (c.Nations[i].Treasury != (i == 0 ? limited : 1f) - Payment(i))
                    throw new Exception($"Sponsor {i} paid an unexpected amount");
        }
        Console.WriteLine("PASS movement sponsor order: full and capped payments, weekly income and GDP agree");
    }
}
