using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

/// <summary>
/// Regression tests for three live-playtest warfare simulation bugs:
/// 1. Encircled zero-morale divisions must NEVER retreat onto enemy-controlled ground
///    (even enemy-occupied homeland or rebel slip-away) and must surrender cleanly with POWs.
/// 2. Armies entering or standing on enemy-occupied third-party ground in a 3-way war must
///    capture ProvinceController cleanly (and liberate for allies when appropriate).
/// 3. Front lines (Whole front, One border, drawn lines, FrontManager) must span allied and
///    friendly-controlled staging ground without snapping off at own borders.
/// </summary>
static class WarfareFrontAndPocketFixTests
{
    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("warfare pocket/front fix: " + label);
        Console.WriteLine("PASS warfare pocket/front fix: " + label);
    }

    [TestSuite("--warfare-pocket-front-only", IncludeInDefaultRun = true,
        Description = "Encircled pocket surrender, 3-way occupation capture, and allied front staging")]
    public static void Run()
    {
        EncircledRegularDivisionSurrendersInsteadOfRetreatingOntoEnemyGround();
        EncircledRebelDivisionNeverSlipsOntoEnemyControlledGround();
        StrandedZeroMoraleUnitOnEnemyGroundSurrendersOnTick();
        ThreeWayWarStandingArmyCapturesEnemyOccupiedThirdPartyProvince();
        ThreeWayWarAdjacentAdvanceCapturesEnemyOccupiedThirdPartyProvince();
        AlliedLiberationReturnsControlToFriendlyOwner();
        AlliedFrontLinesSpanOwnAndAlliedGroundOnly();
        WholeFrontSkipsPassageAndOverlordLand();
        WholeFrontReadsLiveTerrainAndControl();
        CornerPostFacesBothEnemies();
    }

    static void WholeFrontReadsLiveTerrainAndControl()
    {
        var c = MakeLineCampaign(84, new ushort[] { 1, 2, 3, 4, 5 },
            new[] { "ONE", "TWO", "THR", "FOU", "NEU" },
            new[] { new[] { 3, 4 }, new[] { 4 }, new[] { 1 }, new[] { 2 }, new[] { 3 } });
        var map = c.ProvinceMap;
        var own = c.Nations[0].Id;
        var war = new StrategicWar { Id = 84, AttackerId = own, DefenderId = c.Nations[2].Id };
        war.AttackerAllies.Add(c.Nations[1].Id);
        war.DefenderAllies.Add(c.Nations[3].Id);
        c.Wars.Add(war);
        var graph = NativeProvinceGraph.ForMap(map);
        Check(BorderFronts.WholeFront(c, own).SequenceEqual(new[] { 1, 2 }),
            "whole front keeps ascending order across two enemies and an ally");
        map.DestroyedByProvince[4] = true;
        Check(BorderFronts.WholeFront(c, own).SequenceEqual(new[] { 1 }),
            "destruction changes posts without rebuilding the graph");
        map.WaterByProvince[3] = true;
        Check(BorderFronts.WholeFront(c, own).Count == 0, "a water neighbor cannot hold a hostile front");
        map.DestroyedByProvince[4] = false;
        c.SetProvinceController(1, 5);
        Check(BorderFronts.WholeFront(c, own).SequenceEqual(new[] { 2 }),
            "neutral control removes a post while restored land becomes eligible again");
        if (graph is not null) CheckWholeFrontKernel(map, c.ProvinceController);
    }

    static void CheckWholeFrontKernel(ProvinceTopology map, ushort[] controllers)
    {
        if (!NativeKernelsLoader.EnableWideMigrationDefault ||
            !NativeKernelsLoader.TryOptionalExport(NativeKernelsLoader.CapWideMigration,
                "dof_graph_whole_front_v1", out _)) return;
        byte[] sides = { 0, 1, 1, 2, 2, 0 };
        var managed = new HashSet<int>();
        var native = new HashSet<int>();
        BorderFronts.CollectWholeFront(map, controllers, sides, managed);
        Check(NativeProvinceGraph.TryWholeFront(map, controllers, sides, native) && native.SequenceEqual(managed),
            "cached native graph and managed whole front have the same ordered posts");
        map.AttachCrossings(Array.Empty<ResolvedCrossing>());
        Check(!NativeProvinceGraph.TryWholeFront(map, controllers, sides, native) && native.SequenceEqual(managed),
            "a stale adjacency revision leaves the destination unchanged for managed fallback");
    }

    static Campaign MakeLineCampaign(int seed, ushort[] owners, string[] tags, int[][] links)
    {
        var c = new Campaign(seed) { ScenarioId = "warfare_pocket_front_fixture" };
        var unique = owners.Zip(tags, (m, t) => (m, t)).Distinct().ToArray();
        foreach (var (mapIndex, tag) in unique)
            c.AddNation(new Nation
            {
                Tag = tag,
                Name = tag,
                MapIndex = mapIndex,
                Population = 2_000_000,
                Gdp = 80,
                Treasury = 80,
                OutputScale = 1,
                Stability = .8f,
                WarSupport = 1f
            });
        for (var i = 0; i < owners.Length; i++)
            c.States.Add(new ScenarioState
            {
                Id = $"wf_state_{i + 1}",
                Name = $"State {i + 1}",
                MapIndex = 1001 + i,
                NationId = tags[i],
                NationMapIndex = owners[i],
                Population = 1_000_000,
                Stability = .8f
            });
        var width = owners.Length * 4;
        const int height = 4;
        var cells = Enumerable.Range(0, width * height).Select(i => (ushort)(1001 + i % width / 4)).ToArray();
        var mapOwners = Enumerable.Range(0, width * height).Select(i => owners[i % width / 4]).ToArray();
        var topology = ProvinceTopology.Build(cells, mapOwners, width, height, _ => false);
        Check(topology.ProvinceCount == links.Length, "fixture has one graph row per province");
        // The native graph can be cached on attachment. Both paths must see
        // the intended theatre on the very first lookup.
        for (var p = 1; p <= links.Length; p++) topology.Neighbors[p] = links[p - 1];
        c.AttachProvinceTopology(topology);
        c.SetFeature("militia", false);
        c.Defines.WarEmergencyRaisesPerDay = 0;
        c.Defines.WarEmergencyReinforcementsPerDay = 0;
        SovereignFinance.NormalizeAccounts(c);
        return c;
    }

    static Army AddArmy(Campaign c, int id, int nationId, int province, float org = 1f, int warId = -1,
        ArmyOrder order = ArmyOrder.Manual)
    {
        var a = new Army
        {
            Id = id,
            NationId = nationId,
            ProvinceId = province,
            StateMapIndex = c.ProvinceMap.ProvinceToState[province],
            TemplateId = "line_infantry",
            Divisions = 1f,
            Strength = 1f,
            Organisation = org,
            SupplyLevel = 1f,
            Planning = 1f,
            Personnel = 15_000,
            MaxPersonnel = 15_000,
            Equipment = 1f,
            Cohesion = 1f,
            OrderKind = order,
            AssignedWarId = warId,
            PlanActive = order is ArmyOrder.AdvanceFront or ArmyOrder.Spearhead
        };
        (a.Latitude, a.Longitude) = c.ProvinceMap.CenterOf(province);
        c.Armies.Add(a);
        return a;
    }

    static void EncircledRegularDivisionSurrendersInsteadOfRetreatingOntoEnemyGround()
    {
        // Provinces: 1 (UKR), 2 (SLB, occupied by UKR!), 3 (SLB last pocket), 4 (UKR)
        var c = MakeLineCampaign(20261127,
            new ushort[] { 501, 502, 502, 501 },
            new[] { "UKR", "SLB", "SLB", "UKR" },
            new[] { new[] { 2 }, new[] { 1, 3 }, new[] { 2, 4 }, new[] { 3 } });
        var ukr = c.Nations[0];
        var slb = c.Nations[1];
        // Province 2 is SLB's legal homeland, but occupied by UKR!
        c.SetProvinceController(2, (ushort)ukr.MapIndex);
        c.Defines.RetreatSearchDepth = 4;

        var war = new StrategicWar { Id = 1, AttackerId = ukr.Id, DefenderId = slb.Id, StartedDay = 0, FrontDirty = true };
        c.Wars.Add(war);
        CampaignDiplomacy.Get(c, ukr.Id, slb.Id).Stance = DiplomaticStance.AtWar;
        Warfare.RebuildFronts(c);

        var attacker = AddArmy(c, 10, ukr.Id, 2, org: 1f, warId: war.Id, order: ArmyOrder.AdvanceFront);
        var defender = AddArmy(c, 11, slb.Id, 3, org: 0f, warId: war.Id, order: ArmyOrder.DefendFront);

        Check(WarCoalition.SpreadRetreatProvince(c, war, defender, 3, beaten: true, slipAway: true, out _) == 0,
            "encircled zero-morale division has NO valid retreat onto enemy-controlled homeland or enemy ground");
        Check(WarCoalition.RetreatProvince(c, war, defender, 3, lowestId: true) == 0,
            "RetreatProvince also refuses enemy-controlled neighbors");

        var battle = new LandBattle
        {
            Id = c.NextBattleId++,
            WarId = war.Id,
            ProvinceId = 3,
            AttackerId = ukr.Id,
            DefenderId = slb.Id,
            StartedDay = c.ElapsedDays
        };
        battle.Attackers.Add(attacker.Id);
        battle.Defenders.Add(defender.Id);
        attacker.BattleId = battle.Id;
        defender.BattleId = battle.Id;
        c.Battles.Add(battle);

        c.StepOpensNewDay = true;
        Warfare.Tick(c);

        Check(!c.Armies.Any(a => a.Id == defender.Id),
            "encircled zero-morale division is destroyed cleanly instead of retreating onto enemy ground");
        Check(c.ProvinceController[3] == (ushort)ukr.MapIndex,
            "victor captures the last pocket province");
        Check(war.Toll.TryGetValue(slb.Id, out var slbToll) && slbToll.Captured > 0f,
            "POWs are properly recorded for the surrendered pocket division");
    }

    static void EncircledRebelDivisionNeverSlipsOntoEnemyControlledGround()
    {
        // Rebel breakaway (Republic of Sloboda Ukraine) 100% surrounded by parent UKR.
        var c = MakeLineCampaign(20261128,
            new ushort[] { 501, 502, 502 },
            new[] { "UKR", "SLB", "SLB" },
            new[] { new[] { 2 }, new[] { 1, 3 }, new[] { 2 } });
        var ukr = c.Nations[0];
        var slb = c.Nations[1];
        slb.SecededFromId = ukr.Id;
        c.Homelands[slb.Id] = new() { 1002, 1003 };
        // UKR occupies province 2 (SLB's homeland) and has no unit in province 1.
        c.SetProvinceController(2, (ushort)ukr.MapIndex);

        var war = new StrategicWar { Id = 2, AttackerId = ukr.Id, DefenderId = slb.Id, CivilConflict = true, StartedDay = 0 };
        c.Wars.Add(war);
        CampaignDiplomacy.Get(c, ukr.Id, slb.Id).Stance = DiplomaticStance.AtWar;

        var rebel = AddArmy(c, 20, slb.Id, 3, org: 0f, warId: war.Id, order: ArmyOrder.DefendFront);

        var retreat = WarCoalition.SpreadRetreatProvince(c, war, rebel, 3, beaten: true, slipAway: true, out var slipped);
        Check(retreat == 0 && !slipped,
            "encircled rebel division cannot slip away onto enemy-controlled province");
    }

    static void StrandedZeroMoraleUnitOnEnemyGroundSurrendersOnTick()
    {
        var c = MakeLineCampaign(20261129,
            new ushort[] { 501, 502 },
            new[] { "UKR", "SLB" },
            new[] { new[] { 2 }, new[] { 1 } });
        var ukr = c.Nations[0];
        var slb = c.Nations[1];
        // UKR occupies 100% of SLB, while SLB's 0-morale ghost unit stands on UKR-controlled province 2.
        c.SetProvinceController(2, (ushort)ukr.MapIndex);
        var war = new StrategicWar { Id = 3, AttackerId = ukr.Id, DefenderId = slb.Id, StartedDay = 0 };
        c.Wars.Add(war);
        CampaignDiplomacy.Get(c, ukr.Id, slb.Id).Stance = DiplomaticStance.AtWar;

        var ghost = AddArmy(c, 30, slb.Id, 2, org: 0f, warId: war.Id, order: ArmyOrder.Manual);

        c.StepOpensNewDay = true;
        Warfare.Tick(c);

        Check(!c.Armies.Any(a => a.Id == ghost.Id),
            "stranded zero-morale division on enemy-controlled ground with no escape surrenders instead of lingering");
        Check(war.Toll.TryGetValue(slb.Id, out var strandedToll) && strandedToll.Captured > 0f,
            "stranded zero-morale surrender records POWs");
    }

    static void ThreeWayWarStandingArmyCapturesEnemyOccupiedThirdPartyProvince()
    {
        // 3-way war: UKR (501) at war with NOV (502, legal owner of prov 2) AND RUS (503, occupier of prov 2).
        var c = MakeLineCampaign(20261130,
            new ushort[] { 501, 502, 503 },
            new[] { "UKR", "NOV", "RUS" },
            new[] { new[] { 2 }, new[] { 1, 3 }, new[] { 2 } });
        var ukr = c.Nations[0];
        var nov = c.Nations[1];
        var rus = c.Nations[2];

        // Russia occupies Novorossiya's province 2 (Dnipropetrovsk).
        c.SetProvinceController(2, (ushort)rus.MapIndex);

        var warNov = new StrategicWar { Id = 10, AttackerId = ukr.Id, DefenderId = nov.Id, StartedDay = 0, FrontDirty = true };
        var warRus = new StrategicWar { Id = 11, AttackerId = rus.Id, DefenderId = ukr.Id, StartedDay = 0, FrontDirty = true };
        c.Wars.Add(warNov);
        c.Wars.Add(warRus);
        CampaignDiplomacy.Get(c, ukr.Id, nov.Id).Stance = DiplomaticStance.AtWar;
        CampaignDiplomacy.Get(c, ukr.Id, rus.Id).Stance = DiplomaticStance.AtWar;

        // UKR division standing directly on Russian-occupied Novorossiya province 2.
        AddArmy(c, 40, ukr.Id, 2, org: 1f, warId: warNov.Id, order: ArmyOrder.Manual);

        c.StepOpensNewDay = true;
        Warfare.Tick(c);

        Check(c.ProvinceController[2] == (ushort)ukr.MapIndex,
            "3-way war: army standing on enemy-occupied third-party enemy province captures control for its own nation");
        Check(c.ProvinceMap.ProvinceToNation[2] == (ushort)nov.MapIndex,
            "legal owner stays intact while controller flips to victor");
    }

    static void ThreeWayWarAdjacentAdvanceCapturesEnemyOccupiedThirdPartyProvince()
    {
        var c = MakeLineCampaign(20261201,
            new ushort[] { 501, 502, 503 },
            new[] { "UKR", "NOV", "RUS" },
            new[] { new[] { 2 }, new[] { 1, 3 }, new[] { 2 } });
        var ukr = c.Nations[0];
        var nov = c.Nations[1];
        var rus = c.Nations[2];
        c.SetProvinceController(2, (ushort)rus.MapIndex);

        var warNov = new StrategicWar { Id = 12, AttackerId = ukr.Id, DefenderId = nov.Id, StartedDay = 0, FrontDirty = true };
        var warRus = new StrategicWar { Id = 13, AttackerId = rus.Id, DefenderId = ukr.Id, StartedDay = 0, FrontDirty = true };
        c.Wars.Add(warNov);
        c.Wars.Add(warRus);
        CampaignDiplomacy.Get(c, ukr.Id, nov.Id).Stance = DiplomaticStance.AtWar;
        CampaignDiplomacy.Get(c, ukr.Id, rus.Id).Stance = DiplomaticStance.AtWar;
        Warfare.RebuildFronts(c);

        // UKR army is assigned to War vs NOV, standing in province 1 adjacent to RUS-occupied province 2.
        var army = AddArmy(c, 41, ukr.Id, 1, org: 1f, warId: warNov.Id, order: ArmyOrder.AdvanceFront);
        army.DirectOrder = true;
        for (var d = 0; d < 240 && c.ProvinceController[2] != (ushort)ukr.MapIndex; d++)
        {
            c.StepOpensNewDay = d % 24 == 0;
            Warfare.Tick(c);
        }

        Check(c.ProvinceController[2] == (ushort)ukr.MapIndex,
            "3-way war: advancing army assigned to war vs owner still captures adjacent province occupied by second enemy");
    }

    static void AlliedLiberationReturnsControlToFriendlyOwner()
    {
        var c = MakeLineCampaign(20261202,
            new ushort[] { 501, 502, 503 },
            new[] { "UKR", "POL", "RUS" },
            new[] { new[] { 2 }, new[] { 1, 3 }, new[] { 2 } });
        var ukr = c.Nations[0];
        var pol = c.Nations[1];
        var rus = c.Nations[2];
        // Russia occupies Poland's province 2; UKR and POL are war allies against RUS.
        c.SetProvinceController(2, (ushort)rus.MapIndex);

        var war = new StrategicWar { Id = 14, AttackerId = rus.Id, DefenderId = ukr.Id, StartedDay = 0, FrontDirty = true };
        war.DefenderAllies.Add(pol.Id);
        c.Wars.Add(war);
        CampaignDiplomacy.Get(c, ukr.Id, rus.Id).Stance = DiplomaticStance.AtWar;
        CampaignDiplomacy.Get(c, pol.Id, rus.Id).Stance = DiplomaticStance.AtWar;

        AddArmy(c, 42, ukr.Id, 2, org: 1f, warId: war.Id, order: ArmyOrder.Manual);

        c.StepOpensNewDay = true;
        Warfare.Tick(c);

        Check(c.ProvinceController[2] == (ushort)pol.MapIndex,
            "capturing an ally's enemy-occupied province liberates control back to the friendly ally");
    }

    static void AlliedFrontLinesSpanOwnAndAlliedGroundOnly()
    {
        // Map: 1 (UKR) - 2 (POL, war ally) - 3 (RUS, enemy) - 4 (NEU, neutral bystander)
        // Also 1 (UKR) touches 3 (RUS), so UKR and POL share a continuous front facing RUS.
        var c = MakeLineCampaign(20261203,
            new ushort[] { 501, 502, 503, 504 },
            new[] { "UKR", "POL", "RUS", "NEU" },
            new[] { new[] { 2, 3 }, new[] { 1, 3 }, new[] { 1, 2, 4 }, new[] { 3 } });
        var ukr = c.Nations[0];
        var pol = c.Nations[1];
        var rus = c.Nations[2];

        var war = new StrategicWar { Id = 20, AttackerId = rus.Id, DefenderId = ukr.Id, StartedDay = 0, FrontDirty = true };
        war.DefenderAllies.Add(pol.Id);
        c.Wars.Add(war);
        CampaignDiplomacy.Get(c, ukr.Id, rus.Id).Stance = DiplomaticStance.AtWar;
        CampaignDiplomacy.Get(c, pol.Id, rus.Id).Stance = DiplomaticStance.AtWar;
        Warfare.RebuildFronts(c);

        Check(WarCoalition.CanHoldFrontPost(c, ukr, 1), "own border province is valid front staging ground");
        Check(WarCoalition.CanHoldFrontPost(c, ukr, 2), "war ally border province is valid front staging ground");
        Check(!WarCoalition.CanHoldFrontPost(c, ukr, 3), "enemy province is refused as front staging ground");
        Check(!WarCoalition.CanHoldFrontPost(c, ukr, 4), "neutral province without access is refused as front staging ground");

        var whole = BorderFronts.WholeFront(c, ukr.Id);
        Check(whole.Contains(1) && whole.Contains(2) && !whole.Contains(3) && !whole.Contains(4),
            "WholeFront spans BOTH own and war-ally border provinces facing enemy, excluding neutral/enemy");

        var oneBorder = BorderFronts.Candidates(c, ukr.Id, rus.Id);
        Check(oneBorder.Contains(1) && oneBorder.Contains(2) && !oneBorder.Contains(4),
            "One border (Candidates) spans BOTH own and war-ally border provinces facing enemy");

        var a1 = AddArmy(c, 50, ukr.Id, 1, org: 1f, warId: war.Id, order: ArmyOrder.DefendFront);
        var a2 = AddArmy(c, 51, ukr.Id, 1, org: 1f, warId: war.Id, order: ArmyOrder.DefendFront);
        new DrawFrontLineCommand
        {
            IssuerId = ukr.Id,
            Kind = FrontLineKind.Defence,
            AllEnemies = true,
            ArmyIds = new[] { a1.Id, a2.Id }
        }.Apply(c);

        var line = c.FrontLines.Single();
        Check(line.Provinces.Contains(1) && line.Provinces.Contains(2),
            "drawn Whole front contains both own and allied border posts");

        a1.OrderIssuedDay = -10;
        a2.OrderIssuedDay = -10;
        FrontManager.Tick(c);

        var coversAlliedPost = c.Armies.Any(a => a.NationId == ukr.Id && (a.OrderProvinceId == 2 || a.ProvinceId == 2));
        Check(coversAlliedPost,
            "FrontManager routes a division from own ground onto the empty allied border post");
    }

    /// <summary>
    /// Bug hunt 8 December, list item 5: "Whole front" took posts on the land of every country the army
    /// may enter (a country that only granted passage, an overlord that is not in the war). Only the
    /// country's own land and its side of the war are a front.
    /// </summary>
    static void WholeFrontSkipsPassageAndOverlordLand()
    {
        // 1 (UKR) - 2 (PAS, grants UKR passage, at peace) - 3 (RUS, enemy); 1 also touches 3; 4 (OVR, UKR's overlord) touches 3.
        var c = MakeLineCampaign(20261208,
            new ushort[] { 501, 502, 503, 504 },
            new[] { "UKR", "PAS", "RUS", "OVR" },
            new[] { new[] { 2, 3 }, new[] { 1, 3 }, new[] { 1, 2, 4 }, new[] { 3 } });
        var ukr = c.Nations[0];
        var pas = c.Nations[1];
        var rus = c.Nations[2];
        var ovr = c.Nations[3];
        var war = new StrategicWar { Id = 21, AttackerId = rus.Id, DefenderId = ukr.Id, StartedDay = 0, FrontDirty = true };
        c.Wars.Add(war);
        CampaignDiplomacy.Get(c, ukr.Id, rus.Id).Stance = DiplomaticStance.AtWar;
        var grant = CampaignDiplomacy.Get(c, ukr.Id, pas.Id);
        if (grant.A == pas.Id) grant.MilitaryAccessByA = true; else grant.MilitaryAccessByB = true;
        ukr.SubjectType = "puppet";
        ukr.OverlordId = ovr.Id;
        Warfare.RebuildFronts(c);

        Check(MilitaryAccess.Controllers(c, ukr.Id).Contains((ushort)pas.MapIndex) &&
              MilitaryAccess.Controllers(c, ukr.Id).Contains((ushort)ovr.MapIndex),
            "premise: Ukraine may enter the passage-granting country and its overlord");
        var whole = BorderFronts.WholeFront(c, ukr.Id);
        Check(whole.Contains(1) && !whole.Contains(2) && !whole.Contains(4),
            "WholeFront posts only own land: not the passage-granting country's province, not the overlord's");
        Check(BorderFronts.Unplanned(c, ukr.Id) == whole.Count(p => c.ProvinceController[p] == ukr.MapIndex),
            "and agrees with Unplanned, which counts own provinces only");
    }

    /// <summary>
    /// Bug hunt 8 December, list item 4: a post between two enemies got one "other" id, so the planned edge was
    /// drawn to one of them only. EnemiesAt names both, lowest id first, for the map shader's second target.
    /// </summary>
    static void CornerPostFacesBothEnemies()
    {
        // 1 (UKR) touches 2 (RUS), 3 (BLR) and 4 (MDA, at peace); RUS and BLR both fight UKR.
        var c = MakeLineCampaign(20261209,
            new ushort[] { 501, 502, 503, 504 },
            new[] { "UKR", "RUS", "BLR", "MDA" },
            new[] { new[] { 2, 3, 4 }, new[] { 1 }, new[] { 1 }, new[] { 1 } });
        var (ukr, rus, blr, mda) = (c.Nations[0], c.Nations[1], c.Nations[2], c.Nations[3]);
        var war = new StrategicWar { Id = 22, AttackerId = rus.Id, DefenderId = ukr.Id, StartedDay = 0, FrontDirty = true };
        war.AttackerAllies.Add(blr.Id);
        c.Wars.Add(war);
        CampaignDiplomacy.Get(c, ukr.Id, rus.Id).Stance = DiplomaticStance.AtWar;
        CampaignDiplomacy.Get(c, ukr.Id, blr.Id).Stance = DiplomaticStance.AtWar;
        Warfare.RebuildFronts(c);
        BorderFronts.EnemiesAt(c, ukr.Id, 1, out var first, out var second);
        var low = Math.Min(rus.Id, blr.Id);
        var high = Math.Max(rus.Id, blr.Id);
        Check(first == low && second == high, "a corner post names both enemies, lowest id first");
        Check(BorderFronts.EnemyAt(c, ukr.Id, 1) == low, "EnemyAt still answers the lowest one");
        BorderFronts.EnemiesAt(c, ukr.Id, 2, out first, out second);
        Check(first == -1 && second == -1, "a post that touches no enemy names none (the neighbour at peace is not one)");
        Check(mda.Id >= 0, "set-up: the third neighbour exists");
    }
}
