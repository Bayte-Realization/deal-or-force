using System;
using System.IO;
using DealOrForce.Simulation;

internal static class WeeklySwayReplayTests
{
    [TestSuite("--weekly-sway-replay-only", Order = 3299, IncludeInDefaultRun = false,
        Description = "A change to foreign influence alone must refresh the weekly opinion on both sides of a save.")]
    public static void Run()
    {
        var live = new Campaign(61112);
        live.AddNation(new Nation
        {
            Tag = "ASK", Name = "Asker", MapIndex = 11, Population = 8_000_000, Gdp = 400,
            Stability = .7f, Ideology = "liberalism", AssessedDay = 0, AssessedStrength = 4f
        });
        live.AddNation(new Nation
        {
            Tag = "ANS", Name = "Answer", MapIndex = 12, Population = 2_000_000, Gdp = 40,
            Stability = .7f, Ideology = "liberalism", AssessedDay = 0, AssessedStrength = 4f
        });
        Check(Review(live, out var bond), "first settlement");
        var baseline = bond.Opinion;
        Check(!Review(live, out _), "an unchanged pair remains cheap");

        // ForeignSway runs after AiStatecraft. It writes the input, without settling opinion again.
        // Save in that interval, leaving the original campaign's weekly scan memory intact.
        foreach (var term in new[] { .63940406f, .63950406f, 0f })
        {
            var oldOpinion = bond.Opinion;
            bond.SwayOpinion = term;
            using var file = new MemoryStream();
            SaveSystem.WriteBinary(file, SaveSystem.CampaignSave.Capture(live, ""), null, SaveContainer.BrotliCodec, 1);
            file.Position = 0;
            var loaded = SaveSystem.ReadBinary(file).Restore();
            var copy = CampaignDiplomacy.Peek(loaded, 0, 1);
            Check(copy is not null && copy.SwayOpinion == term && copy.Opinion == oldOpinion,
                $"save keeps influence {term:R} and the preceding opinion");

            var walks = AiStatecraft.WeeklyPairWalks(live);
            Check(Review(loaded, out var cold), "a newly loaded pair settles");
            Check(Review(live, out var warm) && ReferenceEquals(warm, bond), "a changed influence invalidates the remembered pair");
            Check(warm.Opinion == cold.Opinion && warm.Opinion != oldOpinion,
                $"uninterrupted and loaded opinions agree for {term:R} ({warm.Opinion:R}, {cold.Opinion:R})");
            Check(!Review(live, out _) && AiStatecraft.WeeklyPairWalks(live) == walks + 1,
                "one settlement per change, then reuse the updated opinion");
        }
        Check(bond.Opinion == baseline, "removing influence restores the baseline");
    }

    private static bool Review(Campaign c, out DiplomaticRelation relation) =>
        AiStatecraft.ReviewWeeklyPair(c, c.Nations[0], c.Nations[1], false, 50f,
            c.FeatureEnabled("state_identity"), out relation);

    private static void Check(bool success, string label)
    {
        if (!success) throw new InvalidOperationException("Weekly sway replay: " + label);
        Console.WriteLine("PASS weekly sway replay: " + label);
    }
}
