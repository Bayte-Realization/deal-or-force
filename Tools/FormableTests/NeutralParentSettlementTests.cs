using System;
using System.Linq;
using DealOrForce.Simulation;

internal static class NeutralParentSettlementTests
{
    private const int Parent = 0, Rebel = 1, Other = 2, Partner = 3;

    [TestSuite("--neutral-parent-settlement-only", Order = 3302, IncludeInDefaultRun = false,
        Description = "A breakaway can be reintegrated only after defeat by its parent or its parent's coalition.")]
    public static void Run()
    {
        foreach (var rebelAttacks in new[] { false, true })
        {
            // The first id of each side is its leader. Repeat each case with the two sides reversed.
            void Case(string label, int[] own, int[] opposing, int winner, bool returns = false, int armies = 1) =>
                Exercise(label, rebelAttacks, own, opposing, winner, returns, armies);

            Case("armistice, neutral parent", [Rebel], [Other], -1);
            Case("armistice, parent in the war", [Rebel], [Parent], -1);
            Case("unrelated victor, neutral parent", [Rebel], [Other], Other);
            Case("neutral parent, breakaway allied to the victor", [Other, Rebel], [Partner], Other);
            Case("breakaway wins against its parent", [Rebel], [Parent], Rebel);
            Case("parent loses to the breakaway's coalition", [Other, Rebel], [Parent], Other);
            Case("parent wins alongside its breakaway", [Parent, Rebel], [Other], Parent);
            Case("parent loses alongside its breakaway", [Partner, Parent, Rebel], [Other], Other);
            Case("parent defeats the breakaway", [Rebel], [Parent], Parent, returns: true);
            Case("parent is on the winning coalition", [Rebel], [Other, Parent], Other, returns: true);
            Case("defeated breakaway is an ally", [Partner, Rebel], [Parent], Parent, returns: true);
            Case("surviving forces hold on against parent", [Rebel], [Parent], Parent, armies: 2);
            Case("surviving forces hold on against coalition", [Rebel], [Other, Parent], Other, armies: 2);
        }
    }

    private static void Exercise(string label, bool rebelAttacks, int[] own, int[] opposing, int winner,
        bool returns, int armies)
    {
        var c = new Campaign(20260830, new Defines
        {
            RisingsFightOn = true, RisingsFightOnWithoutGround = true, FactionFightOnFormations = 2
        }) { ScenarioId = "neutral_parent_fixture" };
        var tags = new[] { "OUD", "K01", "NAB", "PRT" };
        for (var i = 0; i < tags.Length; ++i)
        {
            var n = c.AddNation(new Nation
            {
                Tag = tags[i], Name = tags[i], MapIndex = 501 + i, Population = 500_000,
                Government = "parliamentary_republic", Gdp = 10f, Treasury = 10f
            });
            var state = new ScenarioState
            {
                Id = "settlement_" + i, Name = "Region " + i, MapIndex = 3001 + i,
                NationId = n.Tag, NationMapIndex = n.MapIndex, Population = n.Population
            };
            state.PopulationGroups.Add(new PopulationGroup { Culture = "testish", Size = state.Population });
            c.States.Add(state);
        }
        c.InvalidateStateIndex();
        DomesticCrisesTests.Day(c, 10649);
        var regions = Enumerable.Range(0, 32 * 8).Select(i => (ushort)(3001 + i % 32 / 8)).ToArray();
        var ownership = regions.Select(s => (ushort)(s - 3001 + 501)).ToArray();
        c.AttachProvinceTopology(ProvinceTopology.Build(regions, ownership, 32, 8, _ => false));
        var parent = c.Nations[Parent];
        var rebel = c.Nations[Rebel];
        rebel.SecededFromId = rebel.RevoltParentId = parent.Id;
        rebel.FoundedInRevolt = "sectarian";
        var ground = Reintegration.Everything(c, rebel);
        var name = label + (rebelAttacks ? " (attacking)" : " (defending)");
        Require(ground.Count > 0 && c.StatesOf(rebel).Length == 1 && c.HasOwnedLand(parent), name + " fixture");

        // One formation cannot invoke holdsOn. Two formations must protect the same single region.
        c.Armies.Clear();
        for (var i = 0; i < armies; ++i)
            c.Armies.Add(new Army { Id = i + 1, NationId = Rebel, StateMapIndex = 3002,
                ProvinceId = ground[0], Strength = 1f });
        Require(Factions.HoldsOnByArms(c, rebel) == (armies == 2), name + " standing");

        var attackers = rebelAttacks ? own : opposing;
        var defenders = rebelAttacks ? opposing : own;
        var war = new StrategicWar
        {
            Id = 914, AttackerId = attackers[0], DefenderId = defenders[0],
            StartedDay = 10600, Ended = true, EndedDay = c.ElapsedDays, WinnerId = winner
        };
        war.AttackerAllies.UnionWith(attackers.Skip(1));
        war.DefenderAllies.UnionWith(defenders.Skip(1));
        c.Wars.Add(war);
        var owners = c.ProvinceMap.ProvinceToNation.ToArray();
        var controllers = c.ProvinceController.ToArray();
        var before = c.Armies.Select(a => (a.Id, a.NationId, a.ProvinceId, a.Strength, a.Personnel)).ToArray();
        var people = rebel.Population;
        var gdp = rebel.Gdp;
        var entries = c.Chronicle.Entries.Count;

        Factions.SettleCivilWarSurvivors(c, war);

        var records = c.Chronicle.Entries.Skip(entries).Count(e =>
            e.Kind == "reintegration" && e.ActorId == Parent && e.TargetId == Rebel);
        if (returns)
        {
            Require(records == 1 && !c.HasOwnedLand(rebel) && c.StatesOf(rebel).Length == 0 &&
                ground.All(p => c.ProvinceMap.ProvinceToNation[p] == parent.MapIndex &&
                                c.ProvinceController[p] == parent.MapIndex) &&
                rebel.Population == 0 && rebel.Gdp == 0f, name + " returns land to the parent once");
        }
        else
        {
            Require(records == 0 && owners.SequenceEqual(c.ProvinceMap.ProvinceToNation) &&
                controllers.SequenceEqual(c.ProvinceController) && c.HasOwnedLand(rebel) &&
                c.StatesOf(rebel).Length == 1 && rebel.Population == people && rebel.Gdp == gdp,
                name + " retains ownership, control, population and output");
            Require(before.SequenceEqual(c.Armies.Select(a => (a.Id, a.NationId, a.ProvinceId, a.Strength, a.Personnel))),
                name + " retains its forces");
        }
        Console.WriteLine("PASS neutral parent: " + name);
    }

    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("Neutral parent: " + detail);
    }
}
