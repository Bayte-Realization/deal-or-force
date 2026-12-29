// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;
using Cause = DealOrForce.Simulation.Kernels.NativeAllianceReview.Cause;

internal static class NativeAllianceReviewTests
{
    private enum ReviewPath { Standalone, SharedManaged, Native }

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
            NativeAllianceReview.Enabled = false;
            ValidateManagedLease();
            Compare(12, ReviewPath.SharedManaged);
            NativeAllianceReview.Enabled = NativeKernelsLoader.EnableOpinionReview = true;
            NativeKernelsLoader.EnableDiplomacyDefault = true;
            bool available = NativeAllianceReview.Available;
            if (Environment.GetEnvironmentVariable("DOF_REQUIRE_NATIVE_KERNELS") == "1")
                Require(available, NativeKernelsLoader.Diagnostic);
            NativeKernelsLoader.SimulateUnavailableForTests = true;
            Require(!NativeAllianceReview.Available && AllianceReviewBatch.Open(World(18)) == null, "disabled");
            NativeKernelsLoader.SimulateUnavailableForTests = false;
            if (available) ValidateBatch();
            SharedWar(available, new(Join: false, Withdraw: false, Cause.Friend, AllyRivalShift.Friend));
            SharedWar(available, new(Join: true, Withdraw: true, Cause.Guarantee, AllyRivalShift.Guarantee));
            SharedWar(available, new(Join: true, Withdraw: false, Cause.None, ""));
            var path = available ? ReviewPath.Native : ReviewPath.Standalone;
            for (int seed = 0; seed < 10; seed++) Compare(seed, path);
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

    private static Campaign World(int seed, int nations = 47)
    {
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
            SeedRelation(CampaignDiplomacy.Get(c, a, b), gen);
        var war = new StrategicWar { Id = 1, AttackerId = 3, DefenderId = 5 };
        war.AttackerAllies.Add(7);
        war.DefenderAllies.Add(9);
        c.Wars.Add(war);
        DomesticCrisesTests.Day(c, 56);
        return c;
    }

    private static void SeedRelation(DiplomaticRelation r, Random gen)
    {
        r.Opinion = gen.Next(-100, 101);
        r.AllianceAssessmentDay = gen.Next(8) == 0 ? -1 : gen.Next(0, 56);
        r.AllianceCohesion = gen.NextSingle();
        r.AllianceSinceDay = 0;
        r.AllianceStrainedDays = gen.Next(2) * 7;
        int roll = gen.Next(12);
        if (roll is 0 or 1)
        {
            r.Stance = DiplomaticStance.Allied;
            r.EmbargoByA = r.A % 4 == 0;
        }
        else SeedNonAlliance(r, roll);
    }

    private static void SeedNonAlliance(DiplomaticRelation r, int roll)
    {
        switch (roll)
        {
            case 2: r.Stance = DiplomaticStance.Rival; break;
            case 3: r.GuaranteeByB = true; break;
            case 4: r.GuaranteeByA = true; break;
            case 5: r.GuaranteeRequestedBy = r.A; r.GuaranteeRequestedDay = 0; break;
            case 6: r.RivalShiftPaperBy = r.B; r.RivalShiftPaperDay = 0; break;
            case 7: r.NonAggressionPact = true; break;
            case 8: r.TradeAgreement = true; break;
        }
    }

    private readonly record struct WarCase(bool Join, bool Withdraw, Cause Expected, string Reason);

    private static (Campaign World, DiplomaticRelation Pair, DiplomaticRelation Pledge) Coalition(WarCase scenario)
    {
        var c = WarDeclarationTests.Rack(false);
        DomesticCrisesTests.Day(c, 602);
        foreach (var r in c.Relations.Values) r.Stance = DiplomaticStance.Neutral;
        var pair = CampaignDiplomacy.Get(c, 1, 3);
        pair.Stance = DiplomaticStance.Allied;
        new GuaranteeCommand { IssuerId = 1, TargetId = 5 }.Apply(c);
        var pledge = CampaignDiplomacy.Get(c, 1, 5);
        pledge.RivalShiftDay = c.ElapsedDays; // An effective guarantee protects even during its own cooldown.
        var war = new StrategicWar { Id = 0, AttackerId = 4, DefenderId = 2 };
        c.Wars.Add(war);
        Require(CampaignDiplomacy.JoinWar(c, war, 3, true) &&
            (!scenario.Join || CampaignDiplomacy.JoinWar(c, war, 1, true)) &&
            CampaignDiplomacy.JoinWar(c, war, 5, false), "coalition setup");
        Require(pledge.GuaranteeByA && (pledge.Stance == DiplomaticStance.AtWar) == scenario.Join, "retained promise");
        if (scenario.Withdraw)
        {
            new GuaranteeCommand { IssuerId = 3, TargetId = 1 }.Apply(c);
            new GuaranteeCommand { IssuerId = 3, TargetId = 1, Guarantee = false }.Apply(c);
        }
        pair.Opinion = 100;
        return (c, pair, pledge);
    }

    private static Cause PlannedCause(Campaign c, DiplomaticRelation pair, DiplomaticRelation pledge)
    {
        var kernel = new NativeAllianceReview();
        Require(kernel.PlanShifts(c, [pair, pledge]) == 1, "one due partnership");
        return kernel.ShiftAt(0).Cause;
    }

    private static void SharedWar(bool native, WarCase scenario)
    {
        var (c, pair, pledge) = Coalition(scenario);
        var before = CampaignFingerprint.Of(c);
        var veto = AllyRivalShift.WouldRepudiate(c, pair, c.Nations[1], c.Nations[3]);
        Cause? cause = native ? PlannedCause(c, pair, pledge) : null;
        Require(before == CampaignFingerprint.Of(c), "read-only review");
        AllyRivalShift.Tick(c);
        bool repudiate = scenario.Withdraw || !scenario.Join;
        var stance = repudiate ? DiplomaticStance.Rival : DiplomaticStance.Allied;
        bool decisions = veto == repudiate && (!native || cause == scenario.Expected);
        Require(decisions && MatchesOutcome(scenario, pair, pledge, stance),
            $"shared war join={scenario.Join} withdraw={scenario.Withdraw}: veto={veto}, " +
            $"managed={pair.RivalShiftReason}, native={cause?.ToString() ?? "off"}");
    }

    private static bool MatchesOutcome(WarCase scenario, DiplomaticRelation pair, DiplomaticRelation pledge,
        DiplomaticStance stance) =>
        pair.RivalShiftReason == scenario.Reason && pair.Stance == stance && pledge.GuaranteeByA &&
        (!scenario.Withdraw || pair is { GuaranteeBrokenBy: 3, GuaranteeByB: false, RivalShiftPaperBy: 1 });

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

    private static void ValidateManagedLease()
    {
        var a = World(4, 131);
        var b = World(1, 131);
        long key = CampaignDiplomacy.PairKey(0, 1);
        Require(a.ActiveOrder.Remove(a.Relations, key, out var sleeping), "put one pair aside");
        sleeping.Dormant = true;
        a.DormantOrder.Insert(a.DormantRelations, key, sleeping);
        a.RelationMoveRevision++;
        a.RelationTableRevision++;
        CheckInterruptedScan(a, b, sleeping);
        using (var fresh = AllianceReviewBatch.Open(a))
        {
            Require(fresh is { Security.Count: 0 }, "discard partial results");
            Drain(fresh.Gather());
            Require(fresh.Current && !fresh.UseKernel, "completed managed scan");
            a.RelationTableRevision++;
            Require(!fresh.Current, "invalidation with an unchanged row count");
        }
        var invalid = a.Relations.Values.First();
        invalid.Stance = DiplomaticStance.Allied;
        invalid.A = invalid.B;
        using var malformed = AllianceReviewBatch.Open(a);
        Drain(malformed.Gather());
        Require(!malformed.Current, "fallback for noncanonical pairs");
    }

    private static void CheckInterruptedScan(Campaign a, Campaign b, DiplomaticRelation sleeping)
    {
        using var outer = AllianceReviewBatch.Open(a);
        Require(outer is { UseKernel: false } && AllianceReviewBatch.Open(a) == null, "managed lease");
        using var paused = outer.Gather().GetEnumerator();
        Require(paused.MoveNext() && !outer.Current, "incomplete scan");
        using var inner = AllianceReviewBatch.Open(b);
        Require(inner != null && inner != outer, "independent managed scans");
        Drain(inner.Gather());
        Require(inner.Current && !outer.Current, "independent progress");
        Require(CampaignDiplomacy.Get(a, 0, 1) == sleeping, "wake a pair while paused");
        Require(!paused.MoveNext() && !outer.Current && inner.Current, "abort after wake");
    }

    private static void Compare(int seed, ReviewPath path)
    {
        bool shared = path == ReviewPath.SharedManaged;
        int nations = shared ? 131 : 47;
        Campaign standard = World(seed, nations), trial = World(seed, nations);
        ReadOnlySpan<int> days = [56, 57, 63, 70, 77, 784];
        foreach (int day in days)
        {
            DomesticCrisesTests.Day(standard, day);
            DomesticCrisesTests.Day(trial, day);
            NativeAllianceReview.Enabled = false;
            Tick(standard, null);
            // The standalone case still attempts a native review and exercises its fallback.
            NativeAllianceReview.Enabled = !shared;
            using var batch = AllianceReviewBatch.Open(trial);
            Require((batch != null) == (path != ReviewPath.Standalone), "expected path");
            Tick(trial, batch);
            if (shared && day % 7 == 0)
                Require(batch is { Current: true, UseKernel: false, Shifts: not null }, "reused managed board");
            CompareWorlds(standard, trial, $"seed {seed}, day {day}");
        }
    }

    private static void CompareWorlds(Campaign standard, Campaign trial, string context)
    {
        Require(standard.Random.State == trial.Random.State &&
            CampaignFingerprint.Of(standard) == CampaignFingerprint.Of(trial), context);
        foreach (var (key, a) in standard.Relations)
        {
            bool same = SameReview(a, trial.Relations[key]);
            Require(same, same ? "" : $"{context}, pair {key}");
        }
    }

    private static bool SameReview(DiplomaticRelation a, DiplomaticRelation b) =>
        BitConverter.SingleToUInt32Bits(a.AllianceCohesion) == BitConverter.SingleToUInt32Bits(b.AllianceCohesion) &&
        a.AllianceAssessmentDay == b.AllianceAssessmentDay && a.Stance == b.Stance && SameCommitments(a, b);

    private static bool SameCommitments(DiplomaticRelation a, DiplomaticRelation b) =>
        a.RivalShiftPaperBy == b.RivalShiftPaperBy && a.GuaranteeRequestedBy == b.GuaranteeRequestedBy &&
        a.RivalShiftDay == b.RivalShiftDay && a.RivalShiftReason == b.RivalShiftReason &&
        a.GuaranteeByA == b.GuaranteeByA && a.GuaranteeByB == b.GuaranteeByB;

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
