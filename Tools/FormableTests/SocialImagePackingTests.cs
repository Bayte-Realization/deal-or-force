// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

internal static class SocialImagePackingTests
{
    private const int Day = 73052;

    [TestSuite("--social-image-packing-only", IncludeInDefaultRun = false,
        Description = "Check social history under interleaved schedules, changing tags and shared images.")]
    public static void Run()
    {
        var enabled = NativeKernelsLoader.EnableSocialPlan;
        var history = NativeKernelsLoader.EnableSocialHistory;
        var images = NativeKernelsLoader.EnableSocialImages;
        var overdue = Campaign.StageOverdueOverride;
        var workers = DeterministicParallel.MaxThreadsOverride;
        try
        {
            NativeKernelsLoader.EnableSocialHistory = NativeKernelsLoader.EnableSocialImages = true;
            DeterministicParallel.MaxThreadsOverride = 2;
            var expected = World(17);
            var actual = World(17);
            var second = World(39);
            var other = World(39);
            for (int pass = 0; pass < 5; pass++)
            {
                foreach (var c in new[] { expected, actual, second, other })
                {
                    DomesticCrisesTests.Day(c, Day + pass * 7);
                    if (pass == 1) c.Defines.SocialReviewDays = 1;
                    if (pass == 2)
                    {
                        c.Nations[61].Tag = "restored-61";
                        // One audience now exceeds the native image batch.
                        for (int i = 1; i < c.Nations.Count; i++)
                            CampaignDiplomacy.Get(c, 0, i).TradeAgreement = true;
                    }
                    if (pass == 3) c.Nations[65].PublicImages = new(StringComparer.OrdinalIgnoreCase);
                    if (pass == 4) c.FeatureOverrides["public_reputation"] = false;
                }
                Campaign.StageOverdueOverride = () => pass == 1;
                NativeKernelsLoader.EnableSocialPlan = false;
                Interleave(expected, second, pass);
                NativeKernelsLoader.EnableSocialPlan = true;
                if (Environment.GetEnvironmentVariable("DOF_REQUIRE_NATIVE_KERNELS") == "1" &&
                    !NativeKernelsLoader.TrySocialImages(out _))
                    throw new Exception(NativeKernelsLoader.Diagnostic);
                if (pass == 1 && NativeKernelsLoader.TrySocialImages(out _)) CheckLongLists(actual);
                Interleave(actual, other, pass);
                Compare(expected, actual, pass);
                Compare(second, other, pass);
                Console.WriteLine($"PASS social image packing, pass {pass}, two interleaved campaigns");
            }
        }
        finally
        {
            NativeKernelsLoader.EnableSocialPlan = enabled;
            NativeKernelsLoader.EnableSocialHistory = history;
            NativeKernelsLoader.EnableSocialImages = images;
            Campaign.StageOverdueOverride = overdue;
            DeterministicParallel.MaxThreadsOverride = workers;
        }
    }

    private static void CheckLongLists(Campaign world)
    {
        var byId = new DenseIntTable<Nation>();
        byId.Reset(world.Nations.Count);
        foreach (var n in world.Nations) byId.TryAdd(n.Id, n);
        var subjects = world.Nations.ToDictionary(SocialMemory.NationKey, StringComparer.Ordinal);
        var plan = new NativeSocialPlan();
        if (!plan.TryHistoryPlan(world, byId, subjects, 1) || !plan.ReviewsImages || plan.Count <= 512)
            throw new Exception("Fixture must enter native image review across multiple batches");
        for (int i = 0; i < plan.Count; i++)
            if (plan.VisitsAt(i).Length is >= 32 and <= 512) return;
        throw new Exception("Fixture must exercise a long image list");
    }

    private static void Interleave(Campaign first, Campaign second, int pass)
    {
        using var a = SocialMemory.TickStages(first).GetEnumerator();
        using var b = SocialMemory.TickStages(second).GetEnumerator();
        int pauses = 0;
        while (a.MoveNext() | b.MoveNext())
        {
            pauses++;
            if (pauses == 2)
            {
                // Both tables have been indexed. Keep their counts but change membership.
                Replace(first, 0, 1, 200);
                Replace(second, 2, 3, 300);
            }
            if (pauses == 5)
            {
                // A command after the plan can change a key before images are read.
                first.Nations[61].Tag = first.Nations[54].Tag;
                second.Nations[63].Tag = "renamed";
            }
        }
        if (pass == 1 && pauses < 6) throw new Exception($"Missing social pauses: {pauses}");
    }

    private static void Replace(Campaign c, int owner, int before, int after)
    {
        var count = c.Relations.Count;
        if (!c.ActiveOrder.Remove(c.Relations, CampaignDiplomacy.PairKey(owner, before), out _))
            throw new Exception("Missing fixture relation");
        CampaignDiplomacy.Get(c, owner, after).TradeAgreement = true;
        if (c.Relations.Count != count) throw new Exception("Fixture size changed");
    }

    private static Campaign World(int seed)
    {
        var c = new Campaign(seed);
        c.FeatureOverrides["public_reputation"] = true;
        c.Defines.SocialReviewDays = 7;
        DomesticCrisesTests.Day(c, Day);
        for (int i = 0; i < 568; ++i)
            c.AddNation(new Nation
            {
                Tag = i == 0 ? "" : $"T{seed}-{i}", MapIndex = i + 1, Population = i < 565 ? 1_000_000 : 0,
                StandardOfLiving = (i % 13) / 15f, Notoriety = i % 92,
                Ideology = (i & 1) == 0 ? "liberalism" : "communism"
            });
        for (int i = 0; i < c.Nations.Count; ++i)
        {
            for (int j = i + 1; j < Math.Min(i + 33, c.Nations.Count); ++j)
            {
                var pair = CampaignDiplomacy.Get(c, i, j);
                pair.TradeAgreement = (i + j + seed) % 4 == 0;
                if (j % 5 == 0) pair.Stance = DiplomaticStance.AtWar;
                if (j % 3 == 0)
                    pair.Reasons.Add(new OpinionReason { Id = "diplomatic_outreach", Scale = .75f });
            }
            var owner = c.Nations[i];
            for (int j = 0; j < 5; j++)
            {
                var key = SocialMemory.NationKey(c.Nations[(i + 1 + j * 7) % c.Nations.Count]);
                owner.PublicImages[key] = new PublicImage
                {
                    Esteem = .61f, Entrenchment = .37f, LastReviewDay = Day - (j == 0 ? 1 : 7),
                    LastReason = "history", Incident = -.04f
                };
            }
            var shared = new PublicImage { LastReviewDay = Day - 7, Esteem = .73f };
            owner.PublicImages[SocialMemory.NationKey(c.Nations[(i + 8) % c.Nations.Count])] = shared;
            owner.PublicImages[SocialMemory.NationKey(c.Nations[(i + 15) % c.Nations.Count])] = shared;
        }
        return c;
    }

    private static void Compare(Campaign expected, Campaign actual, int pass)
    {
        if (expected.Random.State != actual.Random.State || CampaignFingerprint.Of(expected) != CampaignFingerprint.Of(actual))
            throw new Exception($"State mismatch in pass {pass}");
        for (int i = 0; i < expected.Nations.Count; ++i)
        {
            var a = expected.Nations[i].PublicImages;
            var b = actual.Nations[i].PublicImages;
            if (!a.Keys.SequenceEqual(b.Keys)) throw new Exception($"Different key order in pass {pass}, id {i}");
            foreach (var (key, x) in a)
            {
                var y = b[key];
                if (!Bits(x.Esteem, y.Esteem) || !Bits(x.Incident, y.Incident) ||
                    !Bits(x.Familiarity, y.Familiarity) || !Bits(x.Entrenchment, y.Entrenchment) ||
                    !Bits(x.Target, y.Target) || x.LastIncidentDay != y.LastIncidentDay ||
                    x.ConsistentDays != y.ConsistentDays || x.Status != y.Status ||
                    x.LastReviewDay != y.LastReviewDay || x.LastReason != y.LastReason)
                    throw new Exception($"Image mismatch in pass {pass}, id {i}, {key}");
            }
        }
    }

    private static bool Bits(float a, float b) => BitConverter.SingleToInt32Bits(a) == BitConverter.SingleToInt32Bits(b);
}
