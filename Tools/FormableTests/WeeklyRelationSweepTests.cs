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
        CheckOpinionInputs();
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

    private static void CheckOpinionInputs()
    {
        var c = new Campaign(66007, new Defines
        {
            RelationDormancyEnabled = true, IdeologyOpinionWeight = 40f,
            IdentityOpinionWeight = 0f, SocialOpinionWeight = 1f
        });
        c.Defines.Features["public_reputation"] = false;
        c.Defines.FeatureSystems.Remove(nameof(SocialMemory));
        const string missing = "removed_mod_ideology";
        var first = IdeologyCatalog.All.First(d =>
            PoliticsCore.IdeologicalDistance(d, IdeologyCatalog.Of(missing)) > 0.1f);
        for (var i = 0; i <= 257; i++)
            c.AddNation(new Nation { Tag = $"S{i}", Population = 1_000, Ideology = first.Id });
        for (var i = 1; i <= 257; i++) CampaignDiplomacy.Get(c, 0, i).TradeAgreement = i is > 3 and < 256;
        var sway = CampaignDiplomacy.Get(c, 0, 1);
        sway.SwayOpinion = 0.125f;
        var empty = CampaignDiplomacy.Get(c, 0, 2);
        empty.SwayOpinion = -0f;
        var before = CampaignDiplomacy.Get(c, 0, 3);
        var changed = CampaignDiplomacy.Get(c, 0, 256);
        var image = CampaignDiplomacy.Get(c, 0, 257);
        before.Opinion = changed.Opinion = image.Opinion = PoliticsCore.Affinity(c, 0, 3);
        SocialMemory.Image(c.Nations[0], SocialMemory.NationKey(c.Nations[257]), create: true).Esteem = 20f;
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours)).SetValue(c, 28L * 24);
        var previous = Campaign.StageSliceMilliseconds;
        try
        {
            Campaign.StageSliceMilliseconds = 0;
            using var pass = RelationDormancy.SweepStages(c).GetEnumerator();
            if (!pass.MoveNext()) throw new Exception("Expected a pause before pair 256.");
            c.Nations[0].Ideology = c.Nations[257].Ideology = missing;
            c.Defines.Features["public_reputation"] = true;
            while (pass.MoveNext()) { }
        }
        finally { Campaign.StageSliceMilliseconds = previous; }
        // Same ideology on both sides of 257. Only its newly enabled reputation keeps it.
        if (!c.Relations.Values.Contains(sway) || c.Relations.Values.Contains(empty) ||
            c.Relations.Values.Contains(before) || !c.Relations.Values.Contains(changed) ||
            !c.Relations.Values.Contains(image) || c.Relations.Count != 255)
            throw new Exception("A dormant relation lost sway or used stale ideology or reputation.");
    }
}
