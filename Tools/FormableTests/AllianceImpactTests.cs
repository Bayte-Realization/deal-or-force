// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

internal static class AllianceImpactTests
{
    [TestSuite("--alliance-impact-only", IncludeInDefaultRun = false,
        Description = "Named alliance conflicts and a read-only estimate checked against actual signed copies.")]
    internal static void Run()
    {
        var settings = (NativeAllianceReview.Enabled, NativeKernelsLoader.EnableOpinionReview,
            NativeKernelsLoader.EnableDiplomacyDefault);
        try
        {
            NativeAllianceReview.Enabled = NativeKernelsLoader.EnableOpinionReview = true;
            NativeKernelsLoader.EnableDiplomacyDefault = true;
            Check(NativeAllianceReview.Available || Environment.GetEnvironmentVariable("DOF_REQUIRE_NATIVE_KERNELS") != "1",
                $"native available={NativeAllianceReview.Available}");
            var c = World();
            Ally(c, 0, 2);
            Rival(c, 1, 2);
            var offer = Read(c);
            Check(offer.Clashes.SequenceEqual(new[] { new AllianceClash(0, 2, 1, false, false) }) &&
                  offer.Pairs.Count == 2 && offer.Pairs[1].WithOffer < offer.Pairs[1].WithoutOffer,
                "the existing ally and the two rivals are named");
            Check(CampaignDiplomacy.Peek(c, 0, 1) == null, "an unopened pair stays absent");
            Compare(c, offer);
            Check(offer.SameAs(Read(c)), "repeat preview is stable");
            c.ObserverMode = true;
            Check(Read(c).Pairs.Count == 0, "an observer has no player proposal");
            c.ObserverMode = false;
            c.Nations[0].IsHuman = false;
            Check(Read(c).Pairs.Count == 0, "a former player seat cannot inspect a private proposal");
            c.Nations[0].IsHuman = true;
            Ally(c, 0, 3);
            Rival(c, 1, 3);
            var two = Read(c);
            Check(!two.SameAs(offer) && two.Clashes.Count == 2 && two.Pairs.Count == 3 &&
                  two.Pairs[0].Target == offer.Pairs[0].Target, "two conflicts are named but charged once");
            Compare(c, two);
            ForeignPrivacy();
            Reconciliation();
            WarAndSettings();
        }
        finally
        {
            (NativeAllianceReview.Enabled, NativeKernelsLoader.EnableOpinionReview,
                NativeKernelsLoader.EnableDiplomacyDefault) = settings;
        }
    }

    private static void ForeignPrivacy()
    {
        var c = World();
        var hidden = Ally(c, 1, 2);
        Rival(c, 0, 2);
        var offer = Read(c);
        Check(offer.Clashes.Single() == new AllianceClash(1, 2, 0, false, false) &&
              offer.Pairs[1] == new AllianceEstimate(1, 2, false, null, null, null, null),
            "a foreign treaty reveals names and no private assessment");
        hidden.AllianceCohesion = .02f;
        hidden.Opinion = -90f;
        hidden.AllianceProgram = "private";
        c.Nations[2].Treasury = 7_000;
        Check(offer.SameAs(Read(c)), "private changes cannot even trigger a different confirmation");
    }

    private static void Reconciliation()
    {
        var c = World();
        Ally(c, 0, 2);
        Ally(c, 1, 2);
        var existing = Rival(c, 0, 1);
        existing.TradeAgreement = true;
        existing.NonAggressionPact = true;
        existing.SwayOpinion = 4;
        var held = new OpinionReason { Id = "alliance", GrantedDay = 3, Stacks = 1, ExpiresDay = 8 };
        existing.Reasons.Add(held);
        existing.OpinionDrivers.Begin("A live panel", "share");
        existing.OpinionDrivers.Add("Keep me", 27);
        var old = existing.OpinionDrivers.Entries.ToArray();
        var offer = Read(c);
        Check(offer.Clashes.Single() == new AllianceClash(2, 0, 1, false, true) &&
              offer.Pairs[1].WithOffer > offer.Pairs[1].WithoutOffer,
            "reconciling rivals relieves a common ally");
        Check(existing.Reasons.Count == 1 && existing.Reasons[0] == held && held.GrantedDay == 3 &&
              held.ExpiresDay == 8 && existing.OpinionDrivers.Entries.SequenceEqual(old),
            "recalculating a signature cannot edit stored reasons or the opinion panel");
        Compare(c, offer);
    }

    private static void WarAndSettings()
    {
        var c = World();
        var r = Ally(c, 0, 2);
        c.Wars.Add(new StrategicWar { Id = 17, AttackerId = 1, DefenderId = 2 });
        c.MarkWarsChanged();
        var offer = Read(c);
        Check(offer.Clashes.Single().AtWar, "actual opponents are reported even without a rivalry stance");
        Compare(c, offer);
        r.AllianceAssessmentDay = -9999;
        var first = Read(c);
        Check(first.Pairs[1].WithOffer == r.AllianceCohesion, "the first observation only starts the review clock");
        Compare(c, first);
        r.AllianceProgram = "ongoing";
        var funded = Read(c);
        Check(funded.Pairs[1].WithOffer == null && funded.Pairs[1].Target != null,
            "a pending programme keeps its target without a speculative payment");
        c.Defines.DynamicAlliances = false;
        var disabled = Read(c);
        Check(!disabled.Dynamic && disabled.Pairs.All(p => p.WithOffer == null && p.Target == null),
            "no scheduled changes are promised with reviews disabled");
        Ally(c, 0, 1);
        Check(Read(c).Pairs.Count == 0, "an unavailable offer has no forecast");
    }

    private static AllianceImpact Read(Campaign c)
    {
        var before = (CampaignFingerprint.ForNetwork(c), c.Random.State, c.ElapsedHours, c.Chronicle.Entries.Count,
            c.Relations.Count, c.DormantRelations.Count, DiplomaticRelation.AllianceStanceVersion,
            DiplomaticRelation.TreatyMutationVersion, DiplomaticRelation.ProtectorMutationVersion);
        var reports = c.Nations.Select(n => (n.AssessedDay, n.AssessedStrength)).ToArray();
        var forecast = AllianceSystem.PreviewImpact(c, c.Nations[1]);
        var after = (CampaignFingerprint.ForNetwork(c), c.Random.State, c.ElapsedHours, c.Chronicle.Entries.Count,
            c.Relations.Count, c.DormantRelations.Count, DiplomaticRelation.AllianceStanceVersion,
            DiplomaticRelation.TreatyMutationVersion, DiplomaticRelation.ProtectorMutationVersion);
        if (!before.Equals(after) || !reports.SequenceEqual(c.Nations.Select(n => (n.AssessedDay, n.AssessedStrength))))
            throw new InvalidOperationException("The forecast wrote to the campaign or invalidated diplomatic indexes.");
        return forecast;
    }

    private static void Compare(Campaign c, AllianceImpact offer)
    {
        var snapshot = SaveSystem.ExportNetworkSnapshot(c, "impact");
        Campaign Copy()
        {
            var loaded = SaveSystem.ImportNetworkSnapshot(snapshot, "impact");
            if (!loaded.Success) throw new InvalidOperationException("Alliance fixture snapshot: " + loaded.Warning);
            loaded.Campaign.AttachProvinceTopology(c.ProvinceMap.CloneForOverrides());
            return loaded.Campaign;
        }
        var signed = Copy();
        var unchanged = Copy();
        new ProposeAllianceCommand { IssuerId = 0, TargetId = 1 }.Apply(signed);
        Check(CampaignDiplomacy.Peek(signed, 0, 1)?.Stance == DiplomaticStance.Allied, "the copied world actually signs");
        foreach (var row in offer.Pairs.Where(r => r.Target.HasValue))
            Check(row.Target == AllianceMaintenance.Target(signed, CampaignDiplomacy.Peek(signed, row.A, row.B)),
                $"target matches the signed copy for {row.A}-{row.B}");
        foreach (var world in new[] { signed, unchanged })
        {
            DomesticCrisesTests.Day(world, c.ElapsedDays + c.Defines.AllianceReviewDays);
            using var batch = AllianceReviewBatch.Open(world);
            foreach (var _ in AllianceMaintenance.TickStages(world, batch)) { }
        }
        foreach (var row in offer.Pairs.Where(r => r.WithOffer.HasValue))
        {
            var actual = CampaignDiplomacy.Peek(signed, row.A, row.B).AllianceCohesion;
            Check(row.WithOffer == actual && (row.Proposed ||
                  row.WithoutOffer == CampaignDiplomacy.Peek(unchanged, row.A, row.B).AllianceCohesion),
                $"ordinary review {row.A}-{row.B} forecast={row.WithOffer} observed={actual} without={row.WithoutOffer}");
        }
    }

    private static Campaign World()
    {
        var c = new Campaign(281) { ScenarioId = "alliance_impact" };
        for (int id = 0; id < 5; id++)
            c.AddNation(new Nation { Tag = $"A{id}", Name = $"Country {id}", Population = 1_000_000,
                MapIndex = 51 + id, Gdp = 100, Treasury = 30, Stability = .7f, Ideology = "liberalism" });
        foreach (var n in c.Nations)
            c.States.Add(new ScenarioState { Id = $"impact_{n.Id}", MapIndex = 3201 + n.Id,
                NationId = n.Tag, NationMapIndex = n.MapIndex, Population = n.Population });
        c.AttachProvinceTopology(ProvinceTopology.Build(
            Enumerable.Range(0, 40).Select(i => (ushort)(3201 + i % 20 / 4)).ToArray(),
            Enumerable.Range(0, 40).Select(i => (ushort)(51 + i % 20 / 4)).ToArray(), 20, 2, _ => false));
        c.ConfigureSinglePlayer(0);
        DomesticCrisesTests.Day(c, 28);
        c.Defines.AllianceWillingness = -100f;
        return c;
    }

    private static DiplomaticRelation Ally(Campaign c, int a, int b)
    {
        var bond = CampaignDiplomacy.Get(c, a, b);
        bond.Stance = DiplomaticStance.Allied;
        bond.AllianceAssessmentDay = bond.AllianceSinceDay = c.ElapsedDays;
        bond.Opinion = 25f;
        bond.AllianceCohesion = .70f;
        return bond;
    }

    private static DiplomaticRelation Rival(Campaign c, int a, int b)
    {
        var bond = CampaignDiplomacy.Get(c, a, b);
        bond.Stance = DiplomaticStance.Rival;
        return bond;
    }

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("Alliance impact: " + detail);
        Console.WriteLine("PASS alliance impact: " + detail);
    }
}
