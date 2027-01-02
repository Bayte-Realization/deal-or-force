using System;
using System.Linq;
using DealOrForce.Simulation;

internal static class OpinionBatchTests
{
    const int Day = 73052; // divisible by seven
    const float Pending = -1234f;

    [TestSuite("--opinion-batch-only", IncludeInDefaultRun = true,
        Description = "Weekly opinion inputs, empty reasons, mission payments and expiring truces across yields.")]
    public static void Run()
    {
        var c = World();
        var reference = World();
        var rng = c.Random.State;
        var due = reference.Relations.Values.Where(Due).ToArray();
        Check(due.Length > 256, "fixture crosses the kernel chunk boundary");

        // The direct kernel entry point uses no prepared country table or regime.
        // Leave the untouched relations in the comparison to detect a changed schedule.
        for (var pass = 0; pass < 5; pass++)
        {
            foreach (var world in new[] { c, reference })
            {
                foreach (var relation in world.Relations.Values) relation.Opinion = Pending;
                world.FeatureOverrides["public_reputation"] = pass != 1;
                // Change keys and declarations between settlements, including
                // arbitrary mod tags, then allow a compact snapshot again.
                world.Nations[7].Tag = pass switch { 2 => "BETA7", 3 => "Б7", _ => "b7" };
                world.Nations[0].DeclaredCulture = "Français";
                world.Nations[7].DeclaredCulture = pass == 4 ? "FRANÇAIS" : "Français";
                world.Nations[0].DeclaredReligion = "sunni";
                world.Nations[7].DeclaredReligion = pass == 1 ? "catholic" : "SUNNI";
                world.Nations[0].Ideology = pass == 1 ? "communism" : "liberalism";
                SocialMemory.Image(world.Nations[0], SocialMemory.NationKey(world.Nations[7]), true)
                    .Esteem = pass == 0 ? .8f : -.6f;
                DomesticCrisesTests.Day(world, Day + (pass == 2 ? 3654 : 0));
            }
            OpinionSystem.SettleInBatch(reference, due);
            Check(OpinionSystem.TickStages(c).Count() == c.Relations.Count / 512, "yield count");
            foreach (var (key, actual) in c.Relations)
            {
                var expected = reference.Relations[key];
                Check(BitConverter.SingleToInt32Bits(actual.Opinion) == BitConverter.SingleToInt32Bits(expected.Opinion)
                    && actual.Reasons.Select(x => x.Id).SequenceEqual(expected.Reasons.Select(x => x.Id)),
                    $"pass {pass}, pair {actual.A}/{actual.B}, {actual.Opinion:R} vs {expected.Opinion:R}");
            }
            var empty = CampaignDiplomacy.Peek(c, 0, 7);
            Check(empty.Reasons.Count == 0 && empty.Opinion != Pending, "empty reasons still score");
            Check(CampaignDiplomacy.Peek(c, 1, 6).Reasons.Count == 1, "expired reason pruned");
        }

        CheckLiveCommitments(c);
        Check(rng == c.Random.State, "unchanged random stream");
        Console.WriteLine($"PASS opinion batch: {due.Length} scheduled pairs, 5 passes, mod tags and live commitments");
    }

    static void CheckLiveCommitments(Campaign c)
    {
        var boundary = c.Relations.Values.Skip(510).Take(3).ToArray();
        var preceding = boundary[0];
        var mission = boundary[1];
        var truce = boundary[2];
        Check(!Due(mission) && !Due(truce), "rows 512 and 513 are off schedule");
        preceding.Stance = DiplomaticStance.Truce;
        preceding.TruceUntil = c.ElapsedDays;
        preceding.Opinion = Pending;
        using (var stages = OpinionSystem.TickStages(c).GetEnumerator())
        {
            Check(stages.MoveNext(), "first pause");
            Check(preceding.Stance == DiplomaticStance.Rival, "row 511 processed before pause");
            // Both commitments appear during the pause, including one on the cursor itself.
            var sender = c.NationById(mission.B);
            var before = sender.PoliticalPoints;
            mission.MissionByB = new DiplomaticMission
            {
                StartedDay = c.ElapsedDays - 7, LastPaidDay = c.ElapsedDays - 7, EndsDay = c.ElapsedDays + 21,
                WeeklyPoliticalCost = 2f, WeeklyCash = .01f, WeeklyOpinion = 1f, OpinionCap = 24f
            };
            truce.Stance = DiplomaticStance.Truce;
            truce.TruceUntil = c.ElapsedDays;
            truce.Opinion = Pending;
            while (stages.MoveNext()) { }
            Check(mission.MissionByB?.PaidWeeks == 1 && sender.PoliticalPoints == before - 2f, "mission paid");
            Check(truce.Stance == DiplomaticStance.Rival && truce.Opinion != Pending, "expired truce settled");
            OpinionSystem.Tick(c);
            Check(mission.MissionByB?.PaidWeeks == 1 && sender.PoliticalPoints == before - 2f, "no double payment");
        }
    }

    static Campaign World()
    {
        var c = new Campaign(72401);
        c.Defines.AiDiplomacyLodMode = "full";
        DomesticCrisesTests.Day(c, Day);
        for (var i = 0; i < 72; i++)
            c.AddNation(new Nation
            {
                Tag = $"B{i}", Name = $"Country{i}", MapIndex = i + 1,
                Population = 1_000_000, Gdp = 100, Treasury = 100, PoliticalPoints = 100,
                Stability = .75f, Ideology = "liberalism", OutputScale = 1
            });
        for (var i = 0; i < c.Nations.Count; i++)
        for (var j = i + 1; j < c.Nations.Count; j++)
            CampaignDiplomacy.Get(c, i, j);
        var mixed = CampaignDiplomacy.Get(c, 1, 6);
        mixed.Reasons.Add(new OpinionReason { Id = "diplomatic_outreach", GrantedDay = Day - 30, ExpiresDay = Day });
        mixed.Reasons.Add(new OpinionReason { Id = "diplomatic_outreach", GrantedDay = Day });
        return c;
    }

    static bool Due(DiplomaticRelation r) => (r.A + r.B) % 7 == 0;
    static void Check(bool ok, string detail)
    {
        if (!ok) throw new Exception("opinion batch: " + detail);
    }
}
