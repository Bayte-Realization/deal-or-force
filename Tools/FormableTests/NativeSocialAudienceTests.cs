// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

internal static class NativeSocialAudienceTests
{
    private const int Day = 14000;
    private const int Movement = 633;

    [TestSuite("--native-social-audience-only", IncludeInDefaultRun = false,
        Description = "Narrative images, dormant ties, aliasing and interrupted reviews.")]
    public static void Run()
    {
        bool enabled = NativeKernelsLoader.EnableSocialAudience;
        bool plan = NativeKernelsLoader.EnableSocialPlan;
        bool images = NativeKernelsLoader.EnableSocialImages;
        bool missing = NativeKernelsLoader.SimulateUnavailableForTests;
        var overdue = Campaign.StageOverdueOverride;
        int workers = DeterministicParallel.MaxThreadsOverride;
        try
        {
            NativeKernelsLoader.EnableSocialAudience = NativeKernelsLoader.EnableSocialPlan =
                NativeKernelsLoader.EnableSocialImages = true;
            NativeKernelsLoader.SimulateUnavailableForTests = false;
            bool available = NativeKernelsLoader.TrySocialAudience(out _);
            if (Environment.GetEnvironmentVariable("DOF_REQUIRE_NATIVE_KERNELS") == "1")
                Check(available, NativeKernelsLoader.Diagnostic);
            NativeKernelsLoader.SimulateUnavailableForTests = true;
            Check(!NativeKernelsLoader.TrySocialAudience(out _), "cached addresses bypassed module guard");
            NativeKernelsLoader.SimulateUnavailableForTests = false;
            VerifyRoster(available);
            Compare(available);
            Console.WriteLine($"PASS social audience native={available}, stories, aliases, suspended edits and dormant contacts. " +
                NativeKernelsLoader.Diagnostic);
        }
        finally
        {
            NativeKernelsLoader.EnableSocialAudience = enabled;
            NativeKernelsLoader.EnableSocialPlan = plan;
            NativeKernelsLoader.EnableSocialImages = images;
            NativeKernelsLoader.SimulateUnavailableForTests = missing;
            DeterministicParallel.MaxThreadsOverride = workers;
            Campaign.StageOverdueOverride = overdue;
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("social audience: " + message);
    }

    private static long Pair(int a, int b) => ((long)a << 32) | (uint)b;

    private static void Remember(Campaign c, int audience)
    {
        var images = c.Nations[audience].PublicImages;
        for (int id = 1; id < c.Nations.Count; id++)
        {
            if (id == audience) continue;
            var target = c.Nations[id];
            images[SocialMemory.NationKey(target)] = new PublicImage
            {
                LastReviewDay = Day - (id % 3 == 0 ? 7300 : 7), LastIncidentDay = Day - 364 - id % 3,
                LastReason = "recalled " + id, Status = id % 3 - 1, ConsistentDays = id,
                Familiarity = .37f, Entrenchment = id / 800f, Incident = -.25f,
                Esteem = (id - 320) / 336f
            };
        }
        var shared = new PublicImage { LastReviewDay = Day - 20, Esteem = -.79f };
        foreach (int i in new[] { 70, 81, 624 }) images[SocialMemory.NationKey(c.Nations[i])] = shared;
        images["nation:missing"] = new PublicImage { Incident = .4f };
    }

    private static Campaign World()
    {
        var c = new Campaign(4055);
        c.FeatureOverrides["public_reputation"] = true;
        c.Defines.SocialReviewDays = 7;
        DomesticCrisesTests.Day(c, Day);
        for (int i = 0; i < 648; i++)
            c.AddNation(new Nation
            {
                Tag = "П" + i, MapIndex = i + 1, Population = i >= Movement ? 0 : 1_000_000,
                Ideology = (i & 1) == 0 ? "liberalism" : "communism",
                StandardOfLiving = i / 649f, Notoriety = i / 4f
            });
        c.Nations[Movement].Movement = new MovementState();
        c.Nations[Movement].Movement.RecognisedBy.Add(0);
        c.Nations[Movement].Movement.DesignatedBy.Add(4);
        for (int i = 1; i < 132; i++)
            for (int j = i + 1; j <= 132; j++)
                CampaignDiplomacy.Get(c, i, j);
        CampaignDiplomacy.Get(c, 0, 202);
        c.DormantRelations.Add(Pair(0, 201), new DiplomaticRelation { A = 0, B = 201 });
        foreach (int id in new[] { 0, 4, 68, 128, 200, 512, 520 }) Remember(c, id);
        return c;
    }

    private static void VerifyRoster(bool available)
    {
        var c = World();
        var subjects = c.Nations.ToDictionary(SocialMemory.NationKey, StringComparer.Ordinal);
        var plan = new NativeSocialPlan();
        Check(plan.BeginNarratives(c) == available, "unexpected roster path");
        if (!available) return;
        foreach (var nation in c.Nations)
            Check(plan.ObserveSubject(nation.Id, nation, SocialMemory.NationKey(nation)), "failed to index subject");
        VerifyResponse(c, plan);
        var image = new PublicImage();
        foreach (int a in new[] { 0, 4, 68, 129, 512 })
        foreach (var n in c.Nations)
        {
            bool live = n.Population > 0 || n.Movement is { Dissolved: false };
            var expected = live && a != n.Id && CampaignDiplomacy.Peek(c, a, n.Id) is null ? n : null;
            var found = plan.Unconnected(c, a, SocialMemory.NationKey(n), image, subjects);
            Check(expected == found, $"incorrect contact {a}/{n.Id}");
        }
    }

    private static void VerifyResponse(Campaign c, NativeSocialPlan plan)
    {
        Check(Marshal.SizeOf<NativeSocialPlan.Story>() == 20, "story layout");
        var stories = new NativeSocialPlan.Story[64];
        var images = new NativeSocialPlan.Belief[stories.Length];
        var audience = c.Nations[0];
        for (int i = 0; i < images.Length; i++)
        {
            var subject = c.Nations[i == 0 ? Movement : i];
            Check(stories[i].Capture(subject, audience.Id), "story capture");
            images[i] = new NativeSocialPlan.Belief { Days = 1, LastIncident = -1, Decay = 1, Response = 1 };
        }
        Check(plan.ReviewStories(c, audience, stories, images), "native story page rejected");
        var movement = c.Nations[Movement];
        float score = Math.Clamp(PoliticsCore.Affinity(c, audience.Id, movement.Id), -100f, 100f) / 100f * .55f;
        score += (movement.StandardOfLiving - .5f) * .15f;
        score -= Math.Clamp(movement.Notoriety / 100f, 0, 1) * .4f;
        score += .25f;
        Check(BitConverter.SingleToInt32Bits(score) == BitConverter.SingleToInt32Bits(images[0].Esteem),
            "recognition arithmetic");
        images[^1].Days = 0;
        Check(!plan.ReviewStories(c, audience, stories, images), "invalid tail accepted");
    }

    private static void Compare(bool available)
    {
        var c = World();
        var reference = World();
        for (int pass = 0; pass < 6; pass++)
        {
            RunDay(reference, pass, false);
            RunDay(c, pass, true);
            Check(Capture(reference).AsSpan().SequenceEqual(Capture(c)), $"image or order mismatch at pass {pass}");
            if (pass == 0)
            {
                PublicImage Memory(int id) => c.Nations[0].PublicImages[SocialMemory.NationKey(c.Nations[id])];
                Check((Memory(202).SubjectSlot == 202) == available, "unexpected narrative scan path");
                Check(Memory(201).LastReviewDay < Day, "dormant relation was treated as a narrative");
                Check(Memory(Movement).LastReviewDay == Day, "a living movement lost its recognition");
                Check(ReferenceEquals(Memory(70), Memory(624)), "shared image object replaced");
            }
        }
    }

    private static void RunDay(Campaign c, int pass, bool enabled)
    {
        NativeKernelsLoader.EnableSocialAudience = enabled;
        DeterministicParallel.MaxThreadsOverride = enabled ? 3 : 1;
        DomesticCrisesTests.Day(c, Day + pass * 28);
        if (pass == 1)
        {
            c.DormantRelations.Remove(Pair(0, 201));
            c.DormantRelations.Add(Pair(0, 204), new DiplomaticRelation { A = 0, B = 204 });
            (c.Nations[35].Tag, c.Nations[166].Tag) = (c.Nations[166].Tag, c.Nations[35].Tag);
            c.Nations[Movement].Movement.Dissolved = true;
        }
        if (pass == 2) c.Nations[12].Tag = c.Nations[22].Tag;
        if (pass == 3)
        {
            c.Nations[12].Tag = "É十二";
            c.Nations[0].PublicImages = new(c.Nations[0].PublicImages, StringComparer.OrdinalIgnoreCase);
            c.Defines.SocialIncidentDecayDays = 1.25f;
            c.Defines.SocialResponseDays = 0;
        }
        if (pass == 4) c.Nations[200].PublicImages["nation:П220"].Familiarity = float.NaN;
        Campaign.StageOverdueOverride = () => pass == 5;
        if (pass != 5) { SocialMemory.Tick(c); return; }

        using var step = SocialMemory.TickStages(c).GetEnumerator();
        Check(step.MoveNext() && step.MoveNext(), "expected a pause between audiences");
        c.DormantRelations.Add(Pair(512, 625), new DiplomaticRelation { A = 512, B = 625 });
        while (step.MoveNext()) { }
        Check(c.Nations[512].PublicImages["nation:П625"].LastReviewDay < c.ElapsedDays,
            "reused a stale contact map after suspension");
    }

    private static byte[] Capture(Campaign c)
    {
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        writer.Write(c.Random.State);
        foreach (var n in c.Nations)
        {
            writer.Write(n.PublicImages.Count);
            foreach (var (key, image) in n.PublicImages)
            {
                writer.Write(key);
                writer.Write(image.Esteem);
                writer.Write(image.Familiarity);
                writer.Write(image.Entrenchment);
                writer.Write(image.Incident);
                writer.Write(image.Target);
                writer.Write(image.Status);
                writer.Write(image.ConsistentDays);
                writer.Write(image.LastIncidentDay);
                writer.Write(image.LastReviewDay);
                writer.Write(image.LastReason);
            }
        }
        return bytes.ToArray();
    }
}
