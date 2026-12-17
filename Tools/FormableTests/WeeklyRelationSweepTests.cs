using System;
using System.Linq;
using DealOrForce.Simulation;

internal static class WeeklyRelationSweepTests
{
    [TestSuite("--weekly-relation-sweep-only", Order = 3296, IncludeInDefaultRun = false,
        Description = "Weekly relation dormancy checks both halves of a pair and preserves wake order.")]
    public static void Run()
    {
        var c = new Campaign(66006, new Defines { RelationDormancyEnabled = true });
        for (var id = 0; id < 7; id++)
            c.AddNation(new Nation
            {
                Tag = $"T{id:00}", MapIndex = id + 1,
                Population = id is 1 or 3 or 4 ? 0 : 1_000,
                Movement = id == 4 ? new MovementState { Landless = true, Cadres = 1000f } : null
            });

        // Each status appears once on either side of the packed key.
        var goneLeft = CampaignDiplomacy.Get(c, 2, 1);
        var goneRight = CampaignDiplomacy.Get(c, 3, 2);
        goneLeft.NonAggressionPact = goneRight.NonAggressionPact = true;
        var landlessLeft = CampaignDiplomacy.Get(c, 5, 4);
        var landlessRight = CampaignDiplomacy.Get(c, 0, 4);
        var live = CampaignDiplomacy.Get(c, 6, 2);
        var war = CampaignDiplomacy.Get(c, 1, 6);
        war.Stance = DiplomaticStance.AtWar;
        var loan = CampaignDiplomacy.Get(c, 0, 3);
        loan.LoanOutstanding = 10f;
        var trade = CampaignDiplomacy.Get(c, 2, 4);
        trade.TradeAgreement = true;
        CampaignDiplomacy.Get(c, 0, 1); // Gone and empty, so this one leaves both tables.

        var rng = c.Random.State;
        Sweep(7);
        Expect(false, live, war, loan, trade);
        Expect(true, goneLeft, goneRight, landlessLeft, landlessRight);

        c.Nations[1].Population = c.Nations[4].Population = 1_000;
        Sweep(14);
        // The three wakes fill the last three vacancies in reverse removal order.
        Expect(false, landlessRight, landlessLeft, live, war, loan, trade, goneLeft);
        Expect(true, goneRight);

        goneRight.NonAggressionPact = false;
        Sweep(28);
        Expect(false, war, loan, trade, goneLeft);
        Expect(true);
        if (c.Random.State != rng) throw new Exception("Weekly relation sweep advanced the random stream.");
        Console.WriteLine("PASS weekly relation sweep, wake order and monthly pruning");

        void Sweep(int day)
        {
            typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours)).SetValue(c, day * 24L);
            RelationDormancy.Sweep(c);
        }

        void Expect(bool dormant, params DiplomaticRelation[] rows)
        {
            var table = dormant ? c.DormantRelations : c.Relations;
            if (!table.Values.SequenceEqual(rows) || rows.Any(r => r.Dormant != dormant))
                throw new Exception($"Relation order or status differs on day {c.ElapsedDays}, dormant={dormant}.");
        }
    }
}
