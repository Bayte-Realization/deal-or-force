// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using System.Runtime.InteropServices;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;
using static DealOrForce.Simulation.Kernels.NativeEscalationReview;

internal static class NativeEscalationReviewTests
{
    private const int Day = 73054;

    [TestSuite("--native-escalation-review-only", IncludeInDefaultRun = false,
        Description = "Weekly pressure, incidents and staging against managed play across war changes and pauses.")]
    public static void Run()
    {
        var oldEnabled = NativeKernelsLoader.EnableEscalationReview;
        var oldOrder = NativeKernelsLoader.EnableEscalationOrder;
        var oldDiplomacy = NativeKernelsLoader.EnableDiplomacyDefault;
        var oldMissing = NativeKernelsLoader.SimulateUnavailableForTests;
        var oldPause = Campaign.StageOverdueOverride;
        try
        {
            NativeKernelsLoader.EnableDiplomacyDefault = true;
            NativeKernelsLoader.EnableEscalationReview = true;
            NativeKernelsLoader.EnableEscalationOrder = true;
            NativeKernelsLoader.SimulateUnavailableForTests = false;
            var available = NativeKernelsLoader.TryEscalationReview(out var address);
            var keys = Enumerable.Range(0, 4096).Select(i => ((long)(i % 7 - 3) << 32) | (uint)(i % 103)).Reverse().ToArray();
            var expectedOrder = keys.Distinct().OrderBy(key => key).ToArray();
            var ordered = TryOrder(keys, out int count);
            if (ordered) Check(keys.AsSpan(0, count).SequenceEqual(expectedOrder), "signed candidate order");
            if (Environment.GetEnvironmentVariable("DOF_REQUIRE_NATIVE_KERNELS") == "1")
                Check(ordered && available, "required export missing: " + NativeKernelsLoader.Diagnostic);
            NativeKernelsLoader.SimulateUnavailableForTests = true;
            Check(!NativeKernelsLoader.TryEscalationReview(out _), "cached export respects unavailable library");
            NativeKernelsLoader.SimulateUnavailableForTests = false;
            NativeKernelsLoader.EnableDiplomacyDefault = false;
            Check(!NativeKernelsLoader.TryEscalationReview(out _), "diplomacy switch disables escalation");
            NativeKernelsLoader.EnableDiplomacyDefault = true;
            Check(Marshal.SizeOf<Rules>() == 128 && Marshal.SizeOf<Pair>() == 92 &&
                  Marshal.SizeOf<Incident>() == 16 && Marshal.SizeOf<Outcome>() == 80, "ABI layout");
            if (available) CheckDecisions(address);
            Campaign.StageOverdueOverride = static () => true;
            CompareWorlds();
            Console.WriteLine($"PASS native escalation review available={available}");
        }
        finally
        {
            NativeKernelsLoader.EnableEscalationReview = oldEnabled;
            NativeKernelsLoader.EnableEscalationOrder = oldOrder;
            NativeKernelsLoader.EnableDiplomacyDefault = oldDiplomacy;
            NativeKernelsLoader.SimulateUnavailableForTests = oldMissing;
            Campaign.StageOverdueOverride = oldPause;
        }
    }

    private static void CheckDecisions(nint address)
    {
        var rules = new Rules
        {
            Day = Day, Days = 7, Seed = -9317, GrievanceFade = 1, BaselineFade = 1,
            Friction = 25, Crisis = 50, Clashes = 70, Hysteresis = 6, Border = 1,
            Incident = .72f, Era = 1, BorderChance = .4123f, BorderAfter = 60,
            Losses = 12f, Support = .001f
        };
        var entries = new[]
        {
            new Incident { Stage = 1, MaxStage = 3, Weight = 1, Flags = 1 },
            new Incident { Stage = 1, MaxStage = 3, Weight = 3, Flags = 2 }
        };
        var pairs = new Pair[2048];
        var answers = new Outcome[pairs.Length];
        for (int i = 0; i < pairs.Length; i++)
            pairs[i] = new Pair
            {
                A = 5, B = 7 + i, Stage = 3, StageDay = Day - 60, Tension = 80f, Anchor = -1,
                Flags = Facts.Border, GrievanceA = i % 23, GrievanceB = i % 17, AuthorityA = .35f
            };
        Check(!TryRun(0, rules, pairs, entries, answers), "null export");
        Check(!TryRun(address, rules, pairs, entries, answers.AsSpan(1)), "short output");
        answers[0].Cause = 99;
        pairs[^1].Tension = float.NaN;
        Check(!TryRun(address, rules, pairs, entries, answers) && answers[0].Cause == 99, "invalid last row");
        pairs[^1].Tension = 80;
        Check(TryRun(address, rules, pairs, entries, answers), "native decision batch");
        for (int i = 0; i < pairs.Length; i++)
        {
            ref readonly var input = ref pairs[i];
            ref readonly var result = ref answers[i];
            var a = input.A;
            var b = input.B;
            Check(result.Normal.Stage == TensionStage.Clashes && result.CheckDeterrence == 1 &&
                result.Deterred.Stage == TensionStage.Crisis && Bits(result.Deterred.Tension, 69.5f),
                "live deterrence alternatives");
            Check(((result.Normal.Actions & Actions.BorderWar) != 0) ==
                (Escalation.Roll(rules.Seed, a, b, Day, 0x60D) < rules.BorderChance), "border eligibility");
            Check(Bits(result.Normal.Losses, 12f * (1f + 10f / 25f)) && Bits(result.Normal.Support, .001f),
                "clash consequences");
            var pick = Escalation.Roll(rules.Seed, a, b, Day, 23);
            var weightA = 5f + input.GrievanceA + input.AuthorityA * 10f;
            var weightB = 5f + input.GrievanceB;
            var byA = Escalation.Roll(rules.Seed, a, b, Day, 37) * (weightA + weightB) < weightA;
            void Match(NativeEscalationReview.Path path)
            {
                var heat = path.Tension / 100f;
                var chance = rules.Incident * heat * heat * rules.Days / 7f;
                var hit = Escalation.Roll(rules.Seed, a, b, Day, 11) < chance;
                Check(path.Ordinary == (hit ? 1 : 0) && path.Naval == (hit ? pick * 4f <= 1f ? 1 : 2 : 0),
                    $"incident choice {i}");
                Check(!hit || ((path.Actions & Actions.ByA) != 0) == byA, $"initiator {i}");
            }
            Match(result.Normal);
            Match(result.Deterred);
        }
    }

    private static Campaign World()
    {
        var c = new Campaign(5721);
        c.Defines.EscalationReviewDays = 7;
        c.Defines.IncidentChance = .92f;
        c.Defines.QuarrelStepCooldownDays = 14;
        c.Defines.BorderWarChancePerWeek = 0;
        for (int i = 0; i < 36; i++)
        {
            c.AddNation(new Nation
            {
                Tag = i == 0 ? "É" : $"МоД{i}", Id = i, Name = $"Country{i}", MapIndex = i + 1,
                Population = 1_000_000 + i * 10_000, Gdp = 100 + i, Stability = .7f,
                IsHuman = i is 1 or 2, MilitarySpending = .03f, ManpowerReserve = 300f + i,
                Ideology = (i & 1) == 1 ? "communism" : "liberalism"
            });
            if ((i & 1) == 0) c.Fleets.Add(new Fleet { Id = i + 1, NationId = i, Hulls = 2 });
        }
        for (int i = 0; i < 36; i++)
        for (int j = i + 1; j < 36; j++)
        {
            var row = CampaignDiplomacy.Get(c, i, j);
            int code = i * 37 + j;
            row.Tension = code % 100 + .125f;
            row.GrievanceA = code % 17 == 0 ? .0101f : code % 21;
            row.GrievanceB = code % 19;
            row.TensionStage = code % 5;
            row.TensionStageDay = Day - 180;
            row.StructuralTension = (code % 9) * 5.125f;
            row.TensionAnchor = code % 7 == 0 ? 56.75f : -1f;
            row.TensionBaseline = code % 8 == 0 ? -.05001f : code % 23 - 11.5f;
            row.TalksUntilDay = code % 11 == 0 ? Day + 7 : -1;
            row.Opinion = code % 201 - 100;
            row.Stance = (DiplomaticStance)(code % 6);
            row.NonAggressionPact = code % 13 == 0;
            row.TradeAgreement = code % 3 == 0;
            row.GuaranteeByB = code % 17 == 0;
            if (code % 4 == 0) row.Reasons.Add(new OpinionReason { Id = "TOOK_OUR_LAND" });
            if (code % 9 == 0) row.Reasons.Add(new OpinionReason { Id = "refused_our_ultimatum" });
            if (code % 11 == 0) row.QuarrelClaimDay = Day - 8;
        }
        c.Wars.Add(new StrategicWar { Id = 1, AttackerId = 0, DefenderId = 1, StartedDay = Day - 1 });
        return c;
    }

    private static void CompareWorlds()
    {
        var expected = World();
        var actual = World();
        for (int pass = 0; pass < 6; pass++)
        {
            int Run(Campaign c, bool native)
            {
                NativeKernelsLoader.EnableEscalationReview = native;
                DomesticCrisesTests.Day(c, Day + pass * 7);
                c.ObserverMode = pass == 2;
                c.Defines.QuarrelStep = pass != 3;
                c.Defines.TensionHysteresis = pass == 4 ? -1f : 6f;
                int pauses = 0;
                foreach (var _ in Escalation.TickStages(c))
                {
                    if (++pauses == 1 && pass == 0)
                    {
                        c.Wars[0].DefenderAllies.Add(7);
                        c.MarkWarsChanged();
                    }
                    if (pauses == 2 && pass == 1) c.Wars[0].Ended = true;
                    if (pauses == 3 && pass == 2) c.Nations[25].Ideology = "liberalism";
                }
                return pauses;
            }
            int pauses = Run(expected, false);
            Check(pauses >= 5 && Run(actual, true) == pauses, "identical review slices");
            Check(expected.Random.State == actual.Random.State, "unchanged random stream");
            Check(expected.Chronicle.Entries.SequenceEqual(actual.Chronicle.Entries), $"chronicle order {pass}");
            foreach (var (key, a) in expected.Relations)
            {
                var b = actual.Relations[key];
                Check(Bits(a.Tension, b.Tension) && Bits(a.TensionBaseline, b.TensionBaseline) &&
                    Bits(a.TensionAnchor, b.TensionAnchor) && Bits(a.GrievanceA, b.GrievanceA) &&
                    Bits(a.GrievanceB, b.GrievanceB) && a.TensionStage == b.TensionStage &&
                    a.TensionStageDay == b.TensionStageDay && Bits(a.ClashLosses, b.ClashLosses) &&
                    a.QuarrelRefusalDay == b.QuarrelRefusalDay && a.QuarrelClaimDay == b.QuarrelClaimDay &&
                    a.QuarrelRivalDay == b.QuarrelRivalDay && a.QuarrelBorderDay == b.QuarrelBorderDay &&
                    a.LastIncident == b.LastIncident && a.LastIncidentDay == b.LastIncidentDay &&
                    a.LastIncidentBy == b.LastIncidentBy, $"pass {pass}, pair {a.A}/{a.B}");
            }
            Check(CampaignFingerprint.Of(expected) == CampaignFingerprint.Of(actual), $"full world {pass}");
        }
    }

    private static bool Bits(float a, float b) => BitConverter.SingleToInt32Bits(a) == BitConverter.SingleToInt32Bits(b);
    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new Exception("native escalation review: " + detail);
    }
}
