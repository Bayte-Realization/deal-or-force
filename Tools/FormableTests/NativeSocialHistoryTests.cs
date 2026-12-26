// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using System.Runtime.InteropServices;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

internal static class NativeSocialHistoryTests
{
    private const int Day = 73052;

    [TestSuite("--native-social-history-only", IncludeInDefaultRun = false,
        Description = "Bitwise social history parity, ordered review windows, labels, fading and mod fallbacks.")]
    public static void Run()
    {
        var oldPlan = NativeKernelsLoader.EnableSocialPlan;
        var oldHistory = NativeKernelsLoader.EnableSocialHistory;
        var oldImages = NativeKernelsLoader.EnableSocialImages;
        var oldMissing = NativeKernelsLoader.SimulateUnavailableForTests;
        var oldWorkers = DeterministicParallel.MaxThreadsOverride;
        try
        {
            Enable(true, true, true);
            NativeKernelsLoader.SimulateUnavailableForTests = true;
            Check(!NativeKernelsLoader.TrySocialHistoryPlan(out _) &&
                !NativeKernelsLoader.TrySocialImages(out _), "missing module guard");
            NativeKernelsLoader.SimulateUnavailableForTests = false;
            var plan = NativeKernelsLoader.TrySocialHistoryPlan(out _);
            var review = NativeKernelsLoader.TrySocialImages(out var address);
            if (Environment.GetEnvironmentVariable("DOF_REQUIRE_NATIVE_KERNELS") == "1")
                Check(plan && review, "both history exports required: " + NativeKernelsLoader.Diagnostic);
            NativeKernelsLoader.SimulateUnavailableForTests = true;
            Check(!NativeKernelsLoader.TrySocialHistoryPlan(out _) &&
                !NativeKernelsLoader.TrySocialImages(out _), "cached addresses respect the module guard");
            NativeKernelsLoader.SimulateUnavailableForTests = false;
            Check(Marshal.SizeOf<NativeSocialPlan.Visit>() == 12 && Marshal.SizeOf<NativeSocialPlan.Belief>() == 52,
                "native row sizes");
            if (review) VerifyArithmetic(address);
            CompareWorlds(plan, review);
            Console.WriteLine($"PASS social history plan={plan} review={review}");
        }
        finally
        {
            Enable(oldPlan, oldHistory, oldImages);
            NativeKernelsLoader.SimulateUnavailableForTests = oldMissing;
            DeterministicParallel.MaxThreadsOverride = oldWorkers;
        }
    }

    private static void Enable(bool plan, bool history, bool images)
    {
        NativeKernelsLoader.EnableSocialPlan = plan;
        NativeKernelsLoader.EnableSocialHistory = history;
        NativeKernelsLoader.EnableSocialImages = images;
    }

    private static void VerifyArithmetic(nint address)
    {
        var rules = new Defines();
        var random = new Random(90171);
        var values = new[] { -1f, -.65f, -.40f, -.35f, -.02f, -.01f, -0f, 0f, .01f,
            .02f, .35f, .40f, .65f, 1f, MathF.BitDecrement(.65f), MathF.BitIncrement(.35f) };
        var rows = new NativeSocialPlan.Belief[4096];
        var oracle = new PublicImage[rows.Length];
        var targets = new float[rows.Length];
        for (int i = 0; i < rows.Length; i++)
        {
            int days = (i % 4) switch { 0 => 1, 1 => 7, 2 => 3650, _ => random.Next(1, 3651) };
            float target = targets[i] = i < 256 ? values[i / 16] : random.NextSingle() * 4f - 2f;
            var image = oracle[i] = new PublicImage
            {
                LastReviewDay = Day - days, LastIncidentDay = Day - (364 + i % 3),
                Incident = i < 256 ? 0f : random.NextSingle() * 1.7f - .85f,
                Familiarity = random.NextSingle(), Entrenchment = random.NextSingle(),
                Esteem = values[i % 16], Status = i % 3 - 1,
                ConsistentDays = i % 23 == 0 ? int.MaxValue : random.Next(0, 36501)
            };
            rows[i] = new NativeSocialPlan.Belief
            {
                Days = days, LastIncident = image.LastIncidentDay, Consistent = image.ConsistentDays,
                Status = image.Status, Esteem = image.Esteem, Incident = image.Incident,
                Familiarity = image.Familiarity, Entrenchment = image.Entrenchment, Target = target,
                Decay = MathF.Exp(-days / MathF.Max(1f, rules.SocialIncidentDecayDays)),
                Memory = PublicImage.Step(days, rules.SocialEntrenchmentDays),
                Response = PublicImage.Step(days, rules.SocialResponseDays * (1f + image.Entrenchment))
            };
            image.Review(Day, target, rules);
        }
        Check(!NativeSocialPlan.TryReviewImages(0, rows, Day, 1), "null export");
        var first = rows[0];
        var last = rows[^1];
        rows[^1].Target = float.NaN;
        Check(!NativeSocialPlan.TryReviewImages(address, rows, Day, 1) && rows[0].Equals(first),
            "nonfinite tail rejects the batch before writes");
        rows[^1] = last;
        Check(NativeSocialPlan.TryReviewImages(address, rows, Day, rules.SocialLabelMinimumDays), "review export");
        for (int i = 0; i < rows.Length; i++)
        {
            ref readonly var row = ref rows[i];
            var expected = oracle[i];
            var faded = expected.Status == 0 && MathF.Abs(expected.Esteem) < .01f &&
                MathF.Abs(expected.Incident) < .01f && MathF.Abs(targets[i]) < .02f &&
                Day - expected.LastIncidentDay > 365;
            Check(Bits(row.Esteem, expected.Esteem) && Bits(row.Incident, expected.Incident) &&
                Bits(row.Familiarity, expected.Familiarity) && Bits(row.Entrenchment, expected.Entrenchment) &&
                Bits(row.Target, expected.Target) && row.Consistent == expected.ConsistentDays &&
                row.Status == expected.Status && (row.Forget != 0) == faded, $"review row {i}");
        }
    }

    private static void CompareWorlds(bool hasPlan, bool hasReview)
    {
        var reference = World();
        var candidate = World();
        var byId = new DenseIntTable<Nation>();
        byId.Reset(candidate.Nations.Count);
        foreach (var n in candidate.Nations) byId.TryAdd(n.Id, n);
        var subjects = candidate.Nations.ToDictionary(SocialMemory.NationKey, StringComparer.Ordinal);
        var plan = new NativeSocialPlan();
        Check(plan.TryHistoryPlan(candidate, byId, subjects, 7) == hasPlan, "large fixture takes the available path");
        if (hasPlan)
        {
            Check(plan.Count > 64 && plan.ReviewsImages == hasReview, "live rows and independent reviews");
            var seen = false;
            for (int i = 0; i < plan.Count; i++)
            {
                var visits = plan.VisitsAt(i);
                seen |= visits[0].Window != visits[^1].Window;
            }
            Check(seen, "visits span multiple original table windows");
        }
        for (int pass = 0; pass < 9; pass++)
        {
            foreach (var c in new[] { reference, candidate })
            {
                DomesticCrisesTests.Day(c, Day + (pass == 0 ? 0 : (pass - 1) * 7));
                if (pass == 2) c.Defines.SocialReviewDays = 1;
                if (pass == 3)
                {
                    c.Defines.SocialResponseDays = 0;
                    c.Defines.SocialIncidentDecayDays = 2.25f;
                    c.Defines.SocialLabelMinimumDays = 0;
                }
                if (pass == 4) c.Nations[77].Tag = c.Nations[7].Tag = c.Nations[0].Tag;
                if (pass == 5)
                {
                    c.Nations[77].Tag = "É77";
                    c.Nations[7].Tag = "é77";
                    c.Nations[35].PublicImages = new(StringComparer.OrdinalIgnoreCase);
                }
                if (pass == 6) c.FeatureOverrides["public_reputation"] = false;
                if (pass == 7) c.FeatureOverrides["public_reputation"] = true;
                if (pass == 8) c.Relations.First().Value.B = 2;
            }
            Enable(false, false, false);
            DeterministicParallel.MaxThreadsOverride = 1;
            SocialMemory.Tick(reference);
            Enable(true, pass != 7, true);
            DeterministicParallel.MaxThreadsOverride = pass % 2 == 0 ? 3 : 1;
            SocialMemory.Tick(candidate);
            Check(candidate.Random.State == reference.Random.State, "unchanged random stream");
            for (int i = 0; i < candidate.Nations.Count; i++)
            {
                var expected = reference.Nations[i].PublicImages;
                var actual = candidate.Nations[i].PublicImages;
                Check(expected.Keys.SequenceEqual(actual.Keys), $"image keys/order in pass {pass}, nation {i}");
                foreach (var (key, a) in expected)
                {
                    var b = actual[key];
                    if (!(Bits(a.Esteem, b.Esteem) && Bits(a.Familiarity, b.Familiarity) &&
                        Bits(a.Incident, b.Incident) && Bits(a.Entrenchment, b.Entrenchment) && Bits(a.Target, b.Target) &&
                        a.LastReviewDay == b.LastReviewDay && a.Status == b.Status && a.ConsistentDays == b.ConsistentDays &&
                        a.LastReason == b.LastReason && a.LastIncidentDay == b.LastIncidentDay))
                        throw new Exception($"pass {pass}, nation {i}, mismatched {key}");
                }
            }
        }
    }

    private static Campaign World()
    {
        var c = new Campaign(2191);
        c.Defines.SocialReviewDays = 7;
        c.FeatureOverrides["public_reputation"] = true;
        DomesticCrisesTests.Day(c, Day);
        for (int i = 0; i < 84; i++)
            c.AddNation(new Nation
            {
                Tag = $"М{i}", MapIndex = i + 1, Population = i >= 82 ? 0 : 1_000_000,
                Ideology = i % 2 == 0 ? "liberalism" : "communism",
                StandardOfLiving = i / 83f, Notoriety = i * 1.75f
            });
        c.Nations[82].Movement = new MovementState();
        c.Nations[82].Movement.RecognisedBy.Add(2);
        c.Nations[82].Movement.DesignatedBy.Add(9);
        for (int i = 0; i < c.Nations.Count; i++)
        for (int j = i + 1; j < c.Nations.Count; j++)
        {
            var row = CampaignDiplomacy.Get(c, i, j);
            row.Stance = ((i + j) % 3) switch
            {
                0 => DiplomaticStance.AtWar, 1 => DiplomaticStance.Allied, _ => DiplomaticStance.Neutral
            };
            row.TradeAgreement = (j & 1) == 1;
            if (i % 5 == 0)
                row.Reasons.Add(new OpinionReason { Id = "diplomatic_outreach", GrantedDay = Day - 80,
                    ExpiresDay = Day + 7, Scale = .93f });
            if (j % 4 == 0) continue;
            c.Nations[i].PublicImages[SocialMemory.NationKey(c.Nations[j])] = new PublicImage
            {
                LastReviewDay = Day - (i % 3 == 0 ? 8300 : 7), Incident = -.25f, LastReason = "fixture",
                Esteem = (j - 45) / 47f, Entrenchment = i / 100f, Familiarity = .37f
            };
        }
        var observer = c.Nations[42];
        var shared = new PublicImage { LastReviewDay = Day - 7, Esteem = -.79f };
        foreach (int i in new[] { 0, 7, 77 }) observer.PublicImages[SocialMemory.NationKey(c.Nations[i])] = shared;
        return c;
    }

    private static bool Bits(float a, float b) => BitConverter.SingleToInt32Bits(a) == BitConverter.SingleToInt32Bits(b);
    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new Exception("native social history: " + detail);
    }
}
