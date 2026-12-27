// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

internal static class NativeAllianceReviewTests
{
    [TestSuite("--native-alliance-review-only", IncludeInDefaultRun = false,
        Description = "Interleaved diplomatic reviews, ordered ruptures, guarantees and agreement expiry.")]
    internal static void Run()
    {
        var old = (NativeAllianceReview.Enabled, NativeKernelsLoader.EnableOpinionReview,
            NativeKernelsLoader.EnableDiplomacyDefault, NativeKernelsLoader.SimulateUnavailableForTests,
            Campaign.StageOverdueOverride);
        try
        {
            Campaign.StageOverdueOverride = static () => true;
            NativeAllianceReview.Enabled = NativeKernelsLoader.EnableOpinionReview = true;
            NativeKernelsLoader.EnableDiplomacyDefault = true;
            bool available = NativeAllianceReview.Available;
            if (Environment.GetEnvironmentVariable("DOF_REQUIRE_NATIVE_KERNELS") == "1")
                Require(available, NativeKernelsLoader.Diagnostic);
            NativeKernelsLoader.SimulateUnavailableForTests = true;
            Require(!NativeAllianceReview.Available && AllianceReviewBatch.Open(World(18)) == null, "disabled");
            NativeKernelsLoader.SimulateUnavailableForTests = false;
            if (available) ValidateBatch();
            for (int seed = 0; seed < 10; seed++) Compare(seed, available);
            Console.WriteLine($"PASS alliance review native={available}, ten worlds, interruptions, " +
                "multi-sided wars, ruptures, cooldowns and expiring requests");
        }
        finally
        {
            (NativeAllianceReview.Enabled, NativeKernelsLoader.EnableOpinionReview,
                NativeKernelsLoader.EnableDiplomacyDefault, NativeKernelsLoader.SimulateUnavailableForTests,
                Campaign.StageOverdueOverride) = old;
        }
    }

    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("Alliance review: " + detail);
    }

    private static Campaign World(int seed)
    {
        const int nations = 47;
        var c = new Campaign(202400 + seed);
        c.Defines.AllianceReviewDays = 7;
        c.Defines.AllianceGraceDays = 14;
        c.Defines.AllianceRuptureDays = 14;
        c.Defines.AllianceRuptureCohesion = .4f;
        c.Defines.DynamicAlliances = c.Defines.AllyRivalShift = true;
        var gen = new Random(seed);
        for (int i = 0; i < nations; i++)
            c.AddNation(new Nation { Tag = $"A{i:00}", Name = "Country " + i, Population = 1_000_000,
                Treasury = 100, Gdp = 1000, MapIndex = i + 1, Notoriety = gen.NextSingle() });
        c.SetPlayer(0);
        // Insert in reverse key order. One breach may affect a later assessment.
        for (int a = nations - 2; a >= 0; a--)
        for (int b = nations - 1; b > a; b--)
        {
            var r = CampaignDiplomacy.Get(c, a, b);
            r.Opinion = gen.Next(-100, 101);
            r.AllianceAssessmentDay = gen.Next(8) == 0 ? -1 : gen.Next(0, 56);
            r.AllianceCohesion = gen.NextSingle();
            r.AllianceSinceDay = 0;
            r.AllianceStrainedDays = gen.Next(2) * 7;
            switch (gen.Next(12))
            {
                case 0:
                case 1:
                    r.Stance = DiplomaticStance.Allied;
                    r.EmbargoByA = a % 4 == 0;
                    break;
                case 2: r.Stance = DiplomaticStance.Rival; break;
                case 3: r.GuaranteeByB = true; break;
                case 4: r.GuaranteeByA = true; break;
                case 5: r.GuaranteeRequestedBy = a; r.GuaranteeRequestedDay = 0; break;
                case 6: r.RivalShiftPaperBy = b; r.RivalShiftPaperDay = 0; break;
                case 7: r.NonAggressionPact = true; break;
                case 8: r.TradeAgreement = true; break;
            }
        }
        var war = new StrategicWar { Id = 1, AttackerId = 3, DefenderId = 5 };
        war.AttackerAllies.Add(7);
        war.DefenderAllies.Add(9);
        c.Wars.Add(war);
        DomesticCrisesTests.Day(c, 56);
        return c;
    }

    private static void ValidateBatch()
    {
        var a = World(4);
        var b = World(1);
        using var outer = AllianceReviewBatch.Open(a);
        Require(outer != null && AllianceReviewBatch.Open(a) == null, "double checkout");
        using var iterator = outer.Gather().GetEnumerator();
        Require(iterator.MoveNext() && !outer.Current, "pause");
        using var inner = AllianceReviewBatch.Open(b);
        Require(inner != null && inner != outer, "independent campaigns");
        Drain(inner.Gather());
        while (iterator.MoveNext()) { }
        Require(outer.Current && inner.Current, "finish both");
        Require(outer.Kernel.Assess(a, outer.Security) > 0, "assess via native");
        Require(outer.Kernel.PlanShifts(a, outer.Partnerships) > 0, "shift via native");
        DomesticCrisesTests.Day(a, 57);
        Require(!outer.Current && inner.Current, "invalidate only the advanced campaign");
    }

    private static void Compare(int seed, bool available)
    {
        Campaign standard = World(seed), trial = World(seed);
        foreach (int day in new[] { 56, 57, 63, 70, 77, 784 })
        {
            DomesticCrisesTests.Day(standard, day);
            DomesticCrisesTests.Day(trial, day);
            NativeAllianceReview.Enabled = false;
            Tick(standard, null);
            NativeAllianceReview.Enabled = true;
            using var batch = AllianceReviewBatch.Open(trial);
            Require((batch != null) == available, "expected path");
            Tick(trial, batch);
            Require(standard.Random.State == trial.Random.State &&
                CampaignFingerprint.Of(standard) == CampaignFingerprint.Of(trial), $"seed {seed}, day {day}");
            foreach (var (key, a) in standard.Relations)
            {
                var b = trial.Relations[key];
                Require(BitConverter.SingleToUInt32Bits(a.AllianceCohesion) == BitConverter.SingleToUInt32Bits(b.AllianceCohesion)
                    && a.AllianceAssessmentDay == b.AllianceAssessmentDay && a.Stance == b.Stance
                    && a.RivalShiftPaperBy == b.RivalShiftPaperBy && a.GuaranteeRequestedBy == b.GuaranteeRequestedBy,
                    $"seed {seed}, day {day}, pair {key}");
            }
        }
    }

    private static void Tick(Campaign c, AllianceReviewBatch batch)
    {
        Drain(AllianceMaintenance.TickStages(c, batch));
        Drain(AllyRivalShift.TickStages(c, batch));
        Drain(AgreementSystem.TickWithGuarantees(c, batch));
    }

    private static void Drain(IEnumerable<int> steps)
    {
        foreach (var _ in steps) { }
    }
}
