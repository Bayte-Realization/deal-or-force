// SPDX-License-Identifier: GPL-3.0-only
using System;
using DealOrForce.Simulation;

internal static class LiveEconomicIntegrityTests
{
    [TestSuite("--live-economic-integrity-only", IncludeInDefaultRun = false,
        Description = "Weekly finite checks, first fault and diagnostics after a budget yield.")]
    public static void Run()
    {
        var c = new Campaign(409);
        var country = new Nation { Id = 0, Tag = "EL0" };
        var state = new ScenarioState { Id = "EL1" };
        var battle = new LandBattle { Id = 5 };
        var relation = new DiplomaticRelation { A = 0, B = 1 };
        c.Nations.Add(country);
        c.Nations.Add(new Nation { Id = 1, Tag = "EL2" });
        c.States.Add(state);
        c.Battles.Add(battle);
        c.Relations[1] = relation;
        var rng = c.Random.State;
        Check(c, null);

        void Probe(ref float field, string path)
        {
            var initial = field;
            foreach (var value in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity })
            {
                field = value;
                Check(c, path + " = " + value);
            }
            field = float.MaxValue;
            Check(c, null);
            field = initial;
        }
        Probe(ref country.WeeklyCommodityValueAdded, "country EL0.WeeklyCommodityValueAdded");
        Probe(ref country.WeeklyServicesValueAdded, "country EL0.WeeklyServicesValueAdded");
        Probe(ref country.WeeklyIntermediateBurn, "country EL0.WeeklyIntermediateBurn");
        Probe(ref country.SettledPlanBalance, "country EL0.SettledPlanBalance");
        Probe(ref country.ResearchPerWeek, "country EL0.ResearchPerWeek");
        Probe(ref state.RegionalIntermediateBurn, "region EL1.RegionalIntermediateBurn");
        Probe(ref state.RegionalValueAdded, "region EL1.RegionalValueAdded");
        Probe(ref battle.LastFlankingBypass, "battle 5.LastFlankingBypass");
        Probe(ref battle.LastAttackerCombinedArms, "battle 5.LastAttackerCombinedArms");
        Probe(ref battle.LastDefenderCombinedArms, "battle 5.LastDefenderCombinedArms");
        Probe(ref relation.SwayOpinion, "relation.SwayOpinion");

        country.WeeklyCommodityValueAdded = country.SettledPlanBalance = float.NegativeInfinity;
        state.RegionalIntermediateBurn = float.PositiveInfinity;
        relation.SwayOpinion = float.NaN;
        Check(c, "country EL0.WeeklyCommodityValueAdded = " + float.NegativeInfinity);
        country.WeeklyCommodityValueAdded = country.SettledPlanBalance = 0;
        Check(c, "region EL1.RegionalIntermediateBurn = " + float.PositiveInfinity);
        state.RegionalIntermediateBurn = 0;
        Check(c, "relation.SwayOpinion = " + float.NaN);
        relation.SwayOpinion = 0;

        for (int i = 2; i <= 256; i++) c.Nations.Add(new Nation { Id = i, Tag = "EL" + i });
        string found = null;
        using var pass = NumericIntegrity.FirstLiveIssueStages(c, s => found = s).GetEnumerator();
        Require(pass.MoveNext() && found is null, "staged validation must reach the first country boundary");
        c.Nations[128].ResearchPerWeek = c.Nations[256].ResearchPerWeek = float.NaN;
        var expected = "country EL128.ResearchPerWeek = " + float.NaN;
        Require(!pass.MoveNext() && found == expected, "resume at country 128 before later defects");
        Check(c, expected);
        Require(c.Random.State == rng, "random state changed during validation");
        Console.WriteLine("PASS 11 live scalar fields, NaN and both infinities, finite maximum, first error and resume");
    }

    private static void Check(Campaign c, string expected)
    {
        var direct = NumericIntegrity.FirstLiveIssue(c);
        Require(direct == expected, $"expected {expected}, got {direct}");
        string staged = null;
        var found = 0;
        foreach (var _ in NumericIntegrity.FirstLiveIssueStages(c, issue => { found++; staged = issue; })) { }
        Require(staged == expected && found == (expected is null ? 0 : 1), $"staged issue {staged}");
    }

    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("live economic integrity " + detail);
    }
}
