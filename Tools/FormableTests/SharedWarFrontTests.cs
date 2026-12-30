// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using DealOrForce.Simulation;

internal static class SharedWarFrontTests
{
    [TestSuite("--shared-war-front-only", IncludeInDefaultRun = false,
        Description = "Two coalitions share a border, one staff owns each edge, and one garrison fights once.")]
    public static void Run()
    {
        JoinAndLeave();
        ReversedRecordOrder();
        Junction();
        AssignOnce();
        SingleBattle();
    }

    private static void JoinAndLeave()
    {
        var c = World(out var direct, out var coalition);
        Warfare.RebuildFronts(c);
        Front(direct, new[] { 1 }, new[] { 2 });
        Front(coalition, new[] { 3 }, new[] { 4 });
        var day = direct.LastFrontDay;
        direct.FrontDirty = true;
        coalition.Join(0, false);
        c.MarkWarsChanged();
        Warfare.DrawFronts(c, stamp: false);
        Front(direct, new[] { 1 }, new[] { 2 });
        Front(coalition, new[] { 2, 3 }, new[] { 1, 4 });
        Check(direct.FrontDirty && direct.LastFrontDay == day, "draw did not consume the scheduled review");
        Check(CampaignDiplomacy.WarBetween(c, 1, 0) == direct, "record order beats numeric id");
        Check(WarCoalition.FindWarAgainstController(c, 1, 1031) == direct, "same owner for a standing army");
        Posts(c, direct, 1, 2);
        Posts(c, coalition, 1, 3);
        Posts(c, coalition, 0, 4);
        c.Nations[1].IsHuman = true;
        Check(Warfare.OrderFront(c, coalition, 1).SetEquals(new[] { 2, 3 }), "manual access to either front");
        c.Nations[1].IsHuman = false;
        Check(Warfare.OrderFront(c, coalition, 1).SetEquals(new[] { 3 }), "one staff per common edge");

        // A restored campaign has the geographic sets but no live-war board.
        c._liveWarBoard = null;
        Posts(c, coalition, 1, 3);
        Check(direct.FrontDirty && direct.LastFrontDay == day, "cold lookup did not reschedule a review");
        Warfare.RebuildFronts(c);
        Warfare.RebuildFronts(c);
        Front(direct, new[] { 1 }, new[] { 2 });
        Front(coalition, new[] { 2, 3 }, new[] { 1, 4 });

        direct.Ended = true;
        c.MarkWarsChanged();
        Warfare.RebuildFronts(c);
        Front(direct, Array.Empty<int>(), Array.Empty<int>());
        Posts(c, coalition, 1, 2, 3);
        coalition.DefenderAllies.Remove(0);
        c.MarkWarsChanged();
        Warfare.RebuildFronts(c);
        Front(coalition, new[] { 3 }, new[] { 4 });
    }

    private static void ReversedRecordOrder()
    {
        var c = World(out var direct, out var coalition);
        coalition.Join(0, false);
        var third = new StrategicWar { Id = 901, AttackerId = 0, DefenderId = 1 };
        c.Wars.Add(third);
        c.Wars.Reverse();
        c.MarkWarsChanged();
        Warfare.RebuildFronts(c);
        Front(third, new[] { 1 }, new[] { 2 });
        Front(direct, new[] { 1 }, new[] { 2 });
        Front(coalition, new[] { 2, 3 }, new[] { 1, 4 });
        Posts(c, third, 0, 1);
        Posts(c, direct, 0);
        Posts(c, coalition, 1, 3);
        third.Ended = true;
        c.MarkWarsChanged();
        Warfare.RebuildFronts(c);
        Posts(c, coalition, 1, 2, 3);
        Posts(c, direct, 1);
    }

    private static void Junction()
    {
        var c = World(out var direct, out var coalition);
        coalition.Join(0, false);
        c.ProvinceMap.Neighbors[2] = new[] { 1, 3, 4 };
        c.ProvinceMap.Neighbors[4] = new[] { 2, 3 };
        c.MarkWarsChanged();
        Warfare.RebuildFronts(c);
        Posts(c, direct, 1, 2);
        Posts(c, coalition, 1, 2, 3);
        Posts(c, coalition, 0, 4);
        var other = World(out _, out _);
        Warfare.RebuildFronts(other);
        Posts(c, coalition, 1, 2, 3);
        Check(c.Battles.Count == 0 && c.Armies.Count == 0, "redraw neither fights nor creates formations");
    }

    private static void AssignOnce()
    {
        var c = World(out var direct, out var coalition);
        coalition.Join(0, false);
        c.MarkWarsChanged();
        Warfare.RebuildFronts(c);
        Unit(c, 0, 1, coalition);
        Unit(c, 0, 1, direct);
        var ordered = Unit(c, 0, 1, coalition);
        ordered.DirectOrder = true;
        ordered.Route.Add(2);
        FrontPlanner.AssignAi(c);
        Check(c.Armies.Take(2).All(a => a.AssignedWarId == direct.Id), "no quota for the same edge twice");
        Check(ordered.Route.SequenceEqual(new[] { 2 }) && ordered.AssignedWarId == coalition.Id,
            "an ongoing direct march stays intact");
    }

    private static void SingleBattle()
    {
        var c = World(out var direct, out var coalition);
        foreach (var nation in c.Nations) nation.IsHuman = true;
        coalition.Join(0, false);
        c.MarkWarsChanged();
        Warfare.RebuildFronts(c);
        var first = Unit(c, 0, 1, direct);
        var next = Unit(c, 0, 1, coalition);
        var guard = Unit(c, 1, 2, direct);
        Warfare.LandInvasion(c, direct, 2, new[] { first });
        var battle = c.Battles.Single();
        Warfare.LandInvasion(c, coalition, 2, new[] { next });
        Check(c.Battles.Count == 1 && battle.WarId == direct.Id && !next.InBattle,
            "a second staff cannot take the engaged garrison");
        Check(battle.Defenders.Single() == guard.Id && battle.Attackers.Single() == first.Id, "one roster each");
        var orders = c.Armies.Select(a => (a.AssignedWarId, a.ProvinceId, a.OrderProvinceId, a.BattleId)).ToArray();
        Warfare.RebuildFronts(c);
        Check(orders.SequenceEqual(c.Armies.Select(a => (a.AssignedWarId, a.ProvinceId, a.OrderProvinceId, a.BattleId))),
            "redraw leaves routes, stations and engagement intact");
        Warfare.Tick(c);
        Check(battle.Rounds.Count == 1 && !battle.Ended, "one contested round");
        Check(coalition.Toll.Count == 0 && coalition.AttackerLosses == 0 && coalition.DefenderLosses == 0,
            "no second toll");
        var casualties = battle.AttackerLosses + battle.DefenderLosses;
        var intensity = Math.Clamp(casualties / MathF.Max(1f, c.Defines.WarDamageBattleLosses), .25f, 3f);
        Check(MathF.Abs(c.States[1].WarDamage - c.Defines.WarDamagePerBattleDay * intensity) < .000001f,
            "one damage increment in the one-province region");
        Withdraw(c, direct, coalition, first);
    }

    private static void Withdraw(Campaign c, StrategicWar direct, StrategicWar coalition, Army first)
    {
        // Put a report above the significance threshold, then let normal closure
        // decide the result. No random combat outcome is required by this test.
        var battle = c.Battles.Single();
        battle.AttackerLosses = 150;
        battle.DefenderLosses = 125;
        battle.Attackers.Clear();
        first.BattleId = first.AssignedWarId = -1;
        Warfare.Tick(c);
        Check(battle.Ended && battle.WinnerId == 1, "withdrawal resolved once");
        Warfare.RebuildFronts(c);
        Warfare.Tick(c);
        Check(direct.FieldResults is { Count: 1 } && direct.FieldResults[0].AdditionalBattles == 0,
            "only one recorded victory");
        Check(coalition.FieldResults is null && coalition.WinnerId == -1, "no award to the other war");
    }

    private static Army Unit(Campaign c, int nation, int province, StrategicWar war)
    {
        var unit = new Army
        {
            Id = c.Armies.Count + 1, NationId = nation, ProvinceId = province, AssignedWarId = war.Id,
            StateMapIndex = c.ProvinceMap.ProvinceToState[province], TemplateId = "line_infantry",
            Divisions = 1, Organisation = 1, Strength = 1, SupplyLevel = 1, Planning = 1,
            Personnel = 15000, MaxPersonnel = 15000, Equipment = 1, Cohesion = 1,
            OrderKind = ArmyOrder.Manual, PlanActive = false
        };
        var point = c.ProvinceMap.CenterOf(province);
        unit.Latitude = point.Latitude;
        unit.Longitude = point.Longitude;
        c.Armies.Add(unit);
        return unit;
    }

    private static Campaign World(out StrategicWar direct, out StrategicWar coalition)
    {
        var c = new Campaign(61112);
        ushort[] owners = { 1031, 18, 18, 91 };
        foreach (var owner in owners.Distinct())
            c.AddNation(new Nation { Tag = "F" + owner, Name = "F" + owner, MapIndex = owner, Population = 2000000,
                Gdp = 80, Treasury = 80, Stability = .8f, WarSupport = 1, OutputScale = 1 });
        for (int i = 0; i < owners.Length; i++)
            c.States.Add(new ScenarioState { Id = "S" + i, Name = "S" + i, MapIndex = 1001 + i,
                NationId = "F" + owners[i], NationMapIndex = owners[i], Population = 1000000, Stability = .8f });
        const int width = 16, height = 4;
        var land = Enumerable.Range(0, width * height).Select(i => (ushort)(1001 + i % width / 4)).ToArray();
        var control = Enumerable.Range(0, width * height).Select(i => owners[i % width / 4]).ToArray();
        var map = ProvinceTopology.Build(land, control, width, height, _ => false);
        Check(map.ProvinceCount == 4, "four land provinces");
        map.Neighbors[1] = new[] { 2 };
        map.Neighbors[2] = new[] { 1, 3 };
        map.Neighbors[3] = new[] { 2, 4 };
        map.Neighbors[4] = new[] { 3 };
        typeof(Campaign).GetProperty(nameof(Campaign.ProvinceMap))!.SetValue(c, map);
        typeof(Campaign).GetProperty(nameof(Campaign.ProvinceController))!.SetValue(c, map.ProvinceToNation.ToArray());
        typeof(Campaign).GetProperty(nameof(Campaign.ProvinceOccupation))!.SetValue(c, new float[map.ProvinceCount + 1]);
        c.SetFeature("militia", false);
        c.Defines.WarEmergencyRaisesPerDay = c.Defines.WarEmergencyReinforcementsPerDay = 0;
        direct = new StrategicWar { Id = 47, AttackerId = 0, DefenderId = 1 };
        coalition = new StrategicWar { Id = 8, AttackerId = 1, DefenderId = 2 };
        c.Wars.AddRange(new[] { direct, coalition });
        c.MarkWarsChanged();
        return c;
    }

    private static void Posts(Campaign c, StrategicWar war, int nation, params int[] expected) =>
        Check(Warfare.PostingFront(c, war, nation).SetEquals(expected), "staff posts in " + war.Id);

    private static void Front(StrategicWar war, int[] attack, int[] defend) =>
        Check(war.AttackerFront.SetEquals(attack) && war.DefenderFront.SetEquals(defend), "map front in " + war.Id);

    private static void Check(bool valid, string message)
    {
        if (!valid) throw new InvalidOperationException("Shared front: " + message);
    }
}
