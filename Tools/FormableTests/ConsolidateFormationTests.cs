// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using DealOrForce.Simulation;

internal static class ConsolidateFormationTests
{
    [TestSuite("--consolidate-formations-only", IncludeInDefaultRun = false,
        Description = "Army consolidation checks the entire selection before changing any formation.")]
    public static void Run()
    {
        var c = new Campaign(359);
        c.Nations.Add(new Nation { Id = 0, MapIndex = 51, Tag = "AAM", Name = "AAM", Population = 200_000, Gdp = 100 });
        c.Nations.Add(new Nation { Id = 1, MapIndex = 52, Tag = "ABM", Name = "ABM", Population = 200_000, Gdp = 100 });
        c.ConfigureSinglePlayer(0);
        Army Unit(int id, int people, int size = 15_000, int place = 1)
        {
            var a = new Army
            {
                Id = id, NationId = 0, ProvinceId = place, Personnel = people, MaxPersonnel = size,
                Divisions = 1, Strength = Math.Min(1f, people / (float)size), Organisation = .3f + .01f * id,
                Equipment = .6f + .001f * id, Experience = .03f * id, Recovering = id, Entrenchment = .7f, Planning = .8f
            };
            c.Armies.Add(a);
            return a;
        }

        Unit(1, 5000);
        Unit(2, 2500);
        Unit(3, 20_000, place: 2);
        Unit(4, 15_000, place: 2);
        Unit(5, 6000, place: 3);
        Unit(6, 6000, 9000, 3);
        Unit(7, 10_000, place: 4);
        Unit(8, 11_000, place: 4);
        Unit(9, 3000).NationId = 1;
        Unit(10, 3000).BattleId = 9;
        Unit(11, 3000).EmbarkedFleetId = 2;
        Unit(14, 3000).LentById = 1;
        Unit(15, 3000).ContractUntilDay = 60;
        Unit(16, 3000).ContractUntilDay = 90;

        ConsolidateArmiesCommand Apply(params int[] ids)
        {
            var cmd = new ConsolidateArmiesCommand { IssuerId = 0, ArmyIds = ids };
            cmd.Apply(c);
            return cmd;
        }
        void Refuse(string note, params int[] ids)
        {
            var before = (CampaignFingerprint.Of(c), CampaignFingerprint.ForNetwork(c), c.Random.State);
            var prior = c.Armies.Select(a => (a, a.Personnel, a.Recovering, a.Planning, a.Entrenchment)).ToArray();
            var cmd = Apply(ids);
            Check(cmd.Merged == 0 && cmd.PersonnelKept == 0 && !string.IsNullOrEmpty(cmd.Refusal) &&
                before == (CampaignFingerprint.Of(c), CampaignFingerprint.ForNetwork(c), c.Random.State) &&
                prior.SequenceEqual(c.Armies.Select(a => (a, a.Personnel, a.Recovering, a.Planning, a.Entrenchment))), note);
        }
        Refuse("one formation twice", 1, 1);
        Refuse("a repeated ID cannot add more people", 1, 2, 2);
        Refuse("stale selection", 1, 2, 999);
        Refuse("another player", 1, 2, 9);
        Refuse("engaged", 1, 2, 10);
        Refuse("embarked", 1, 2, 11);
        Refuse("overstrength in a later group", 1, 2, 3, 4);
        Refuse("overstrength in the first group", 4, 3, 1, 2);
        Refuse("different establishments", 5, 6);
        Refuse("no reduction leaves readiness intact", 7, 8);
        Refuse("different provinces", 1, 5);
        Refuse("foreign volunteers keep their sponsor", 1, 14);
        Refuse("hired troops do not become permanent", 1, 15);
        Refuse("distinct contract terms", 15, 16);

        var rng = c.Random.State;
        var count = c.Armies.Sum(a => a.Personnel);
        var wounded = c.Armies.Sum(a => a.Recovering);
        var one = Apply(2, 1, 7, 8);
        Check(one.Merged == 1 && one.PersonnelKept == 7500 && c.Armies.All(a => a.Id != 2) &&
            c.Armies.Single(a => a.Id == 1).Personnel == 7500 && c.Armies.Single(a => a.Id == 7).Planning == .8f,
            "only a group that shrinks is reorganized");
        Check(count == c.Armies.Sum(a => a.Personnel) && wounded == c.Armies.Sum(a => a.Recovering) &&
            rng == c.Random.State, "personnel, wounded and random stream survive");
        Refuse("second submission", 1, 2);

        Unit(12, 3000, place: 2);
        Unit(13, 2000, place: 2);
        var two = Apply(3, 12, 13);
        Check(two.Merged == 1 && two.PersonnelKept == 25_000 && c.Armies.Single(a => a.Id == 3).Personnel == 15_000 &&
            c.Armies.Single(a => a.Id == 12).Personnel == 10_000, "space in one group can absorb old surplus");
        Remainder(15_000, .06f, 1000);
        Remainder(500, .06f, 250);
        Remainder(24_000, .06f, 1441);
        Remainder(15_000, .2f, 3001);
    }

    private static void Remainder(int size, float floor, int expectedLast)
    {
        var c = new Campaign(359, new Defines { DivisionBrokenStrength = floor });
        c.Nations.Add(new Nation { Id = 0, MapIndex = 51, Tag = "AAM", Name = "AAM", Population = 200_000, Gdp = 100 });
        c.ConfigureSinglePlayer(0);
        var third = size / 3;
        foreach (var men in new[] { third, third, size + 1 - 2 * third })
            c.Armies.Add(new Army { Id = 1 + c.Armies.Count, NationId = 0, ProvinceId = 1,
                Divisions = 1f, Personnel = men, MaxPersonnel = size, Strength = men / (float)size });
        var cmd = new ConsolidateArmiesCommand { IssuerId = 0, ArmyIds = new[] { 1, 2, 3 } };
        cmd.Apply(c);
        Check(cmd.Merged == 1 && cmd.PersonnelKept == size + 1 && c.Armies.Count == 2 &&
            c.Armies.Min(a => a.Personnel) == expectedLast &&
            c.Armies.All(a => a.Strength > floor && a.Personnel <= size), $"viable split of {size + 1} at {floor}");
        Attrition.Tick(c);
        Check(c.Armies.Count == 2 && c.Armies.Sum(a => a.Personnel) == size + 1,
            $"both parts survive attrition at {size + 1} and {floor}");
    }

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new Exception("Consolidation failed for " + detail);
        Console.WriteLine("PASS consolidation " + detail);
    }
}
