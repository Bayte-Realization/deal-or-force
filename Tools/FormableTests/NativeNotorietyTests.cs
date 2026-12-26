// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

internal static class NativeNotorietyTests
{
    [TestSuite("--native-notoriety-only", Order = 3348, IncludeInDefaultRun = false,
        Description = "Notoriety thresholds, ordered reasons and driver parity, including a change across a yield.")]
    public static void Run()
    {
        bool oldDefault = NativeKernelsLoader.EnableDiplomacyDefault;
        bool oldReview = NativeKernelsLoader.EnableOpinionReview;
        bool oldMissing = NativeKernelsLoader.SimulateUnavailableForTests;
        try
        {
            NativeKernelsLoader.EnableDiplomacyDefault = true;
            NativeKernelsLoader.EnableOpinionReview = true;
            NativeKernelsLoader.SimulateUnavailableForTests = false;
            bool available = NativeOpinionReview.Notoriety.Enabled;
            if (Environment.GetEnvironmentVariable("DOF_REQUIRE_NATIVE_KERNELS") == "1")
                Check(available, "Missing notoriety export. " + NativeKernelsLoader.Diagnostic);
            if (available) Thresholds();
            Compare(365, "balanced");
            Compare(372, "full");
            Compare(3650, "world");
            Compare(73049, "player_focus");
            NativeKernelsLoader.SimulateUnavailableForTests = true;
            Check(!NativeOpinionReview.Notoriety.Enabled, "stale export after native disable");
            Console.WriteLine($"PASS weekly notoriety native={available}, four calendars and 703 relations each");
        }
        finally
        {
            NativeKernelsLoader.EnableDiplomacyDefault = oldDefault;
            NativeKernelsLoader.EnableOpinionReview = oldReview;
            NativeKernelsLoader.SimulateUnavailableForTests = oldMissing;
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("Weekly notoriety " + message);
    }

    private static Campaign Create(int day, int size)
    {
        var world = new Campaign(613);
        DomesticCrisesTests.Day(world, day);
        for (int i = 0; i < size; i++)
            world.AddNation(new Nation
            {
                Tag = $"N{i}", MapIndex = i + 1, Population = 200000, Gdp = 100 + i, Stability = .8f,
                CapitalLatitude = -30f + 1.75f * i, CapitalLongitude = -60f + 4f * i,
                Ideology = (i & 1) == 0 ? "liberalism" : "communism",
                DeclaredReligion = i % 3 == 0 ? "catholic" : "orthodox",
                DeclaredCulture = i % 4 == 0 ? "A" : "b",
                Notoriety = (i % 5) switch { 0 => 8f, 1 => 7f, 2 => 60f, 3 => 95f, _ => 0f }
            });
        return world;
    }

    private static void Thresholds()
    {
        var c = Create(372, 3);
        var a = c.Nations[0];
        var b = c.Nations[1];
        var relation = CampaignDiplomacy.Get(c, 0, 1);
        c.Defines.WitnessNearKm = AllianceSystem.CapitalKm(b, a);
        c.Defines.WitnessNear = .125f;
        c.Defines.WitnessBaseConcern = .125f;
        c.Defines.WitnessIdeologyWeight = 0f;
        c.Defines.WitnessThreshold = .25f;
        var batch = new NativeOpinionReview.Notoriety();
        var defence = new InternationalOrganizations.DefenceView(c);
        var row = new Statecraft.Witness(relation, a, b, 60f);
        Check(batch.TryProject(c, defence, new[] { row }), "inclusive threshold input");
        var held = relation.Reasons.Single(reason => reason.Id == "notoriety");
        Check(held.Scale == .25f, "near capital, exact threshold");
        c.Defines.WitnessThreshold = MathF.BitIncrement(.25f);
        var unsupported = c.Nations[2];
        unsupported.Tag = "ÅL1";
        var mod = new Statecraft.Witness(CampaignDiplomacy.Get(c, 0, 2), a, unsupported, 60f);
        Check(!batch.TryProject(c, defence, new[] { row, mod }), "unsupported mod tag");
        Check(relation.Reasons.Contains(held), "rejection changed the earlier pair");
        c.Defines.WitnessBaseConcern = float.NaN;
        Check(!batch.TryProject(c, defence, new[] { row }), "non-finite policy must take the managed path");
        Check(relation.Reasons.Contains(held), "invalid policy changed the relation");
        c.Defines.WitnessBaseConcern = .125f;
        Check(batch.TryProject(c, defence, new[] { row }), "retry after rejection");
        Check(!relation.Reasons.Contains(held), "one float below threshold must be forgotten");
    }

    private static Campaign World(int day, string mode)
    {
        var world = Create(day, 38);
        world.Defines.AiDiplomacyLodMode = mode;
        int n = 0;
        for (int a = 0; a < world.Nations.Count; a++)
        for (int b = a + 1; b < world.Nations.Count; b++)
        {
            var r = CampaignDiplomacy.Get(world, a, b);
            r.Stance = (DiplomaticStance)(n % 6);
            r.Opinion = n % 103 - 49f;
            r.SwayOpinion = (n % 9 - 4f) * .017f;
            if (n % 3 == 0) r.Reasons.Add(new OpinionReason { Id = "NOTORIETY", Scale = .42f, Stacks = 2 });
            if (n % 5 == 0) r.Reasons.Add(new OpinionReason { Id = "notoriety", Scale = .15f });
            if (n % 7 == 0) r.Reasons.Add(new OpinionReason { Id = "denounced", ExpiresDay = day });
            if (n % 8 == 0) r.Reasons.Add(new OpinionReason { Id = "attacked_a_fellow_member", Scale = 3f });
            n++;
        }
        return world;
    }

    private static void Compare(int day, string mode)
    {
        var control = World(day, mode);
        var candidate = World(day, mode);
        using var a = Statecraft.RememberNotorietyStages(control).GetEnumerator();
        using var b = Statecraft.RememberNotorietyStages(candidate).GetEnumerator();
        for (int index = 0; index < 2; index++)
        {
            NativeKernelsLoader.SimulateUnavailableForTests = true;
            Check(a.MoveNext() == (index == 0), "control yield");
            NativeKernelsLoader.SimulateUnavailableForTests = false;
            Check(b.MoveNext() == (index == 0), "candidate yield");
            foreach (var (key, left) in control.Relations)
                CompareRelation(left, candidate.Relations[key], day);
            if (index != 0) break;
            foreach (var campaign in new[] { control, candidate })
            {
                campaign.Nations[32].Notoriety = 2f;
                campaign.Nations[34].Ideology = "communism";
                campaign.Nations[36].DeclaredReligion = "orthodox";
                campaign.Nations[30].CapitalLongitude += 70f;
                campaign.Defines.WitnessThreshold = -.3f;
            }
        }
    }

    private static void CompareRelation(DiplomaticRelation a, DiplomaticRelation b, int day)
    {
        string label = $"{day} {a.A}/{a.B}";
        Check(Bits(a.Opinion) == Bits(b.Opinion), "opinion " + label);
        Check(a.Reasons.Count == b.Reasons.Count, "reason count " + label);
        for (int i = 0; i < a.Reasons.Count; ++i)
        {
            var x = a.Reasons[i];
            var y = b.Reasons[i];
            Check((x.Id, x.GrantedDay, x.ExpiresDay, x.Stacks, Bits(x.Scale)) ==
                  (y.Id, y.GrantedDay, y.ExpiresDay, y.Stacks, Bits(y.Scale)), "reason order " + label);
        }
        var first = a.OpinionDrivers;
        var second = b.OpinionDrivers;
        Check(Bits(first.Total) == Bits(second.Total), "driver total " + label);
        Check(first.Entries.Select(e => (e.Source, Bits(e.Value))).SequenceEqual(
            second.Entries.Select(e => (e.Source, Bits(e.Value)))), "drivers " + label);
    }

    private static int Bits(float value) => BitConverter.SingleToInt32Bits(value);
}
