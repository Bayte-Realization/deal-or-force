using System;
using System.Collections.Generic;
using DealOrForce.Simulation;

internal static class SocialReviewOrderTests
{
    [TestSuite("--social-review-order-only", Order = 3321, IncludeInDefaultRun = false,
        Description = "Social review interval, same-tag collisions across relation batches, first matching ISO and tag changes.")]
    public static void Run()
    {
        ReviewDates();
        SharedTag(2046, survives: false);
        SharedTag(2047, survives: true);
        OutreachTargets();
    }

    private static Campaign World(int count, int interval)
    {
        var c = new Campaign(42, new Defines { SocialReviewDays = interval, IdeologyOpinionWeight = 0f });
        for (int i = 0; i < count; i++)
            c.Nations.Add(new Nation
            {
                Id = i, Tag = "A" + i, MapIndex = i + 1, Population = 1000,
                StandardOfLiving = .5f, Notoriety = 0f
            });
        return c;
    }

    private static void Day(Campaign c, int day) =>
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, day * 24L);

    private static void ReviewDates()
    {
        var c = World(2, 7);
        var a = c.Nations[0];
        var b = c.Nations[1];
        b.StandardOfLiving = .9f;
        var image = SocialMemory.Image(a, SocialMemory.NationKey(b), true);
        image.Esteem = .4f;

        // An image with no relation is still subject to the initial stagger.
        Day(c, 5);
        SocialMemory.Tick(c);
        Check(image.LastReviewDay == -1, "first review waits for the offset");
        Day(c, 6);
        SocialMemory.Tick(c);
        Check(image.LastReviewDay == 6, "first review happens on the offset");

        // Days 28 and 29 both scan the same narrative image. It becomes due
        // halfway through the scan week, not on the relation's stagger.
        image.LastReviewDay = 22;
        Day(c, 28);
        SocialMemory.Tick(c);
        Check(image.LastReviewDay == 22, "a recent incident does not advance the review");
        Day(c, 29);
        SocialMemory.Tick(c);
        Check(image.LastReviewDay == 29 && c.Relations.Count == 0 && c.DormantRelations.Count == 0,
            "a due image without a relation is updated without inventing a relation");
    }

    private static void SharedTag(int fillers, bool survives)
    {
        var c = World(68, 1);
        Day(c, 1);
        c.Nations[1].Tag = c.Nations[2].Tag = "SAME";
        // A small positive target creates a faint image. The next neutral
        // target can forget it only if both were due in the same initial scan.
        CampaignDiplomacy.Get(c, 0, 1).TradeAgreement = true;
        for (int a = 3; a < 68 && fillers > 0; a++)
            for (int b = a + 1; b < 68 && fillers > 0; b++, fillers--)
                CampaignDiplomacy.Get(c, a, b);
        CampaignDiplomacy.Get(c, 0, 2);
        SocialMemory.Tick(c);
        var image = SocialMemory.Image(c.Nations[0], "nation:SAME");
        Check(survives ? image is { LastReviewDay: 1, Target: .12f } : image is null,
            survives ? "next batch sees the shared image as already reviewed" : "same batch re-reads the newly created image");

        Day(c, 2);
        SocialMemory.Tick(c);
        Check(SocialMemory.Image(c.Nations[1], "nation:A0") is { LastReviewDay: 2, Target: .12f },
            "reverse direction and reused review list");
    }

    private static void OutreachTargets()
    {
        var c = World(3, 7);
        var actor = c.Nations[0];
        var first = c.Nations[1];
        var second = c.Nations[2];
        first.Iso = "Alias";
        second.Tag = "ALIAS";
        var campaign = actor.Outreach["alias"] = new PublicOutreach
        {
            TargetTag = "alias", DurationDays = 70, NationImpulse = .5f, CooldownDays = 10
        };
        var scratch = new Dictionary<string, Nation>(StringComparer.OrdinalIgnoreCase);
        Day(c, 7);
        PublicOutreachActions.Tick(c, scratch);
        Check(c.NationByTag("alias") == first && first.PublicImages["nation:A0"].LastIncidentDay == 7 &&
            second.PublicImages.Count == 0, "earlier ISO beats a later exact tag");
        first.Iso = "different";
        Day(c, 14);
        PublicOutreachActions.Tick(c, scratch);
        Check(second.PublicImages["nation:A0"].LastIncidentDay == 14 && campaign.ProgressDays == 14,
            "a renamed country cannot keep another country's outreach");
        first.Iso = "alias";
        first.Population = 0;
        Day(c, 15);
        PublicOutreachActions.Tick(c, scratch);
        Check(campaign.Cancelled && campaign.CooldownUntilDay == 25 && campaign.ProgressDays == 14,
            "first match can cancel a programme even between review days");
    }

    private static void Check(bool ok, string description)
    {
        if (!ok) throw new InvalidOperationException("Social review: " + description);
        Console.WriteLine("PASS social review " + description);
    }
}
