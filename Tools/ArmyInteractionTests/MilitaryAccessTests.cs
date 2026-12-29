using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using DealOrForce.Simulation;

static class MilitaryAccessTests
{
    static void Check(bool value, string name)
    {
        if (!value) throw new Exception("FAIL military access: " + name);
        Console.WriteLine("PASS military access: " + name);
    }

    static Campaign World()
    {
        var c = new Campaign(218) { ScenarioId = "military_access_fixture" };
        c.Defines.HoursPerTick = 24;
        for (var id = 0; id < 4; id++) c.Nations.Add(new Nation { Id = id, MapIndex = 500 + id,
            Tag = "MA" + id, Name = "Access country " + id, Population = 1_000_000,
            Gdp = 100, Treasury = 20, OutputScale = 1f, DebtInitialized = true });
        var map = FriendlyRouteSearchTests.Map();
        ushort[] owners = { 0, 500, 501, 501, 501, 502, 501, 501, 500 };
        for (var p = 1; p <= 8; p++)
        {
            map.ProvinceToNation[p] = owners[p];
            c.States.Add(new ScenarioState { Id = "military_access_" + p, MapIndex = 2000 + p,
                NationMapIndex = owners[p], NationId = "MA" + (owners[p] - 500), Name = "Access region " + p,
                Population = 100_000 });
        }
        c.AttachProvinceTopology(map); c.Armies.Clear(); c.Wars.Clear(); c.Battles.Clear();
        c.ConfigureSinglePlayer(0); c.IsPaused = true;
        c.Armies.Add(new Army { Id = 9001, NationId = 0, ProvinceId = 1, StateMapIndex = 2001,
            Divisions = 1, Strength = .8f, Organisation = .7f, Personnel = 12000, Equipment = .6f,
            CutOff = true, SupplyLevel = .1f });
        return c;
    }

    static MilitaryAccessCommand Act(Campaign c, int issuer, int target, MilitaryAccessAction action)
    {
        var command = new MilitaryAccessCommand { IssuerId = issuer, TargetId = target, Action = action };
        command.Apply(c); return command;
    }

    public static void Run()
    {
        RouteRelationsParity();
        CheckNeutralTransit();
        CheckSubjectPassage();
        CheckAiCorridor();
        CheckReturnHome();
        CheckUnsafeDestinations();
        CheckInternment();
        CheckEnemyPocket();
        CheckShipAndBattleAuthority();
        CheckCoalitionSupply();
        CheckAiReplies();
        CheckPlayerConsent();
        CheckWireCompatibility();
    }

    static void CheckNeutralTransit()
    {
        var c = World();
        var army = c.Armies.Single();
        var before = CampaignFingerprint.Of(c);
        var rng = c.Random.State;
        var time = c.ElapsedHours;
        for (var i = 0; i < 3; i++)
        {
            _ = MilitaryAccess.Refusal(c, c.Nations[0], c.Nations[1]);
            _ = MilitaryAccess.CanEnter(c, 0, 501);
            _ = MilitaryAccess.Incoming(c, 1);
        }
        Check(CampaignFingerprint.Of(c) == before && c.Random.State == rng, "previews neither create relations nor change RNG");
        Check(!MilitaryAccess.CanEnter(c, 0, 501) && !MilitaryAccess.CanEnter(c, 1, 500), "neutral borders begin closed in both directions");
        Check(WarCoalition.FriendlyRoute(c, null, 0, 1, 8).Length == 0, "cached friendly route begins closed");
        OrderTransit(c, army);
        Check(army.Route.Count == 0, "a friendly destination does not imply permission to cross the country between");
        Act(c, 1, 0, MilitaryAccessAction.Grant);
        Check(MilitaryAccess.CanEnter(c, 0, 501) && !MilitaryAccess.CanEnter(c, 1, 500), "host grant is directional, including nation id zero");
        Check(WarCoalition.FriendlyRoute(c, null, 0, 1, 8).Length > 0, "same-hour grant invalidates a failed route cache");
        Check(c.IsPaused && c.ElapsedHours == time && c.Random.State == rng, "grant applies without unpausing or drawing randomness");

        CheckMarch(c, army);
        Act(c, 0, 1, MilitaryAccessAction.Renounce);
        Check(!MilitaryAccess.Granted(c, 0, 1), "guest can renounce permission without changing the opposite direction");
        Check(WarCoalition.FriendlyRoute(c, null, 0, 1, 8).Length == 0, "same-hour renunciation invalidates a successful route cache");
    }

    static void OrderTransit(Campaign c, Army army) =>
        new MoveArmyCommand { IssuerId = 0, ArmyId = army.Id, TargetProvinceId = 8 }.Apply(c);

    static void CheckMarch(Campaign c, Army army)
    {
        var owners = (ushort[])c.ProvinceMap.ProvinceToNation.Clone();
        var controls = (ushort[])c.ProvinceController.Clone();
        OrderTransit(c, army);
        Check(army.Route.Count > 0 && army.Route[^1] == 8 && army.Route.All(p => p != 5), "manual march crosses authorised hosts but not an uninvited third country");
        var route = army.Route.ToArray();
        for (var i = 0; i < route.Length * 100 && army.Route.Count > 0; i++)
        {
            LogisticsSystem.Tick(c);
            MilitaryOperations.Tick(c);
        }
        Check(army.ProvinceId == 8 && army.Route.Count == 0, "the ordinary marcher actually completes the transit");
        Check(c.ProvinceController.SequenceEqual(controls) && c.ProvinceMap.ProvinceToNation.SequenceEqual(owners) && c.Wars.Count == 0,
            "transit neither captures provinces nor starts a war");
    }

    static void CheckSubjectPassage()
    {
        var c = World();
        c.Nations[1].OverlordId = 0;
        c.Nations[1].SubjectType = "vassal";
        Check(MilitaryAccess.CanEnter(c, 0, 501) && MilitaryAccess.CanEnter(c, 1, 500), "genuine subject of nation zero shares military passage");
        Check(!MilitaryAccess.CanEnter(c, 0, 502), "zero sentinel does not turn an independent neighbour into a subject");
    }

    static void CheckAiCorridor()
    {
        var c = World();
        c.Nations[0].IsHuman = false;
        c.Wars.Add(new StrategicWar { Id = 42, AttackerId = 0, DefenderId = 2 });
        CampaignDiplomacy.Get(c, 0, 1).Opinion = 70;
        Check(AiStatecraft.TryFriendlyMove(c, c.Nations[0], c.Nations[1]) && MilitaryAccess.Granted(c, 0, 1),
            "AI asks for a useful neighbouring corridor to a live opponent through the ordinary command");
    }

    static (Campaign Campaign, Army Army) ArmyAbroad()
    {
        var c = World();
        var army = c.Armies.Single();
        army.ProvinceId = 7;
        return (c, army);
    }

    static void CheckReturnHome()
    {
        var (c, army) = ArmyAbroad();
        army.Route.Add(6);
        army.PlannedRoute.Add(6);
        army.PlanActive = true;
        army.FrontLineId = 11;
        army.AssignedWarId = 12;
        var hp = army.Strength;
        var men = army.Personnel;
        var rng = c.Random.State;

        MilitaryAccess.Tick(c);
        Check(army.ProvinceId == 8 && army.StateMapIndex == 2008, "trespasser returns to the nearest owned, controlled home, not its capital");
        Check(army.Strength == hp && army.Personnel == men && army.Equipment == .6f && c.Random.State == rng,
            "repatriation preserves people, strength, equipment and RNG rather than healing or killing");
        CheckClearedOrders(army);
        Check(army.ReadyDay >= c.ElapsedDays + 3, "returning formation must regroup before combat");
        var before = CampaignFingerprint.Of(c);
        MilitaryAccess.Tick(c);
        Check(CampaignFingerprint.Of(c) == before, "a second return pass is idempotent");
    }

    static void CheckClearedOrders(Army army)
    {
        Check(!army.CutOff && army.Route.Count == 0 && army.PlannedRoute.Count == 0 && army.AssignedWarId == -1 && army.FrontLineId == -1 && !army.PlanActive,
            "return clears foreign plans, front and starvation state");
    }

    static void CheckUnsafeDestinations()
    {
        var (occupied, first) = ArmyAbroad();
        occupied.ProvinceController[8] = 502;
        MilitaryAccess.Tick(occupied);
        Check(first.ProvinceId == 1, "occupied home is not a safe destination");

        var (lake, second) = ArmyAbroad();
        lake.ProvinceMap.WaterByProvince[8] = true;
        MilitaryAccess.Tick(lake);
        Check(second.ProvinceId == 1, "home lake cannot receive repatriated soldiers");
    }

    static void CheckInternment()
    {
        var (c, army) = ArmyAbroad();
        c.ProvinceController[1] = c.ProvinceController[8] = 502;
        MilitaryAccess.Tick(c);
        LogisticsSystem.Tick(c);
        MilitaryOperations.Tick(c);
        Attrition.Tick(c);
        Check(c.Armies.Contains(army) && army.ProvinceId == 7 && !army.CutOff && army.Strength >= .8f,
            "with no safe home, an interned neutral unit is not starved to death");

        c.ProvinceController[8] = 500;
        MilitaryAccess.Tick(c);
        Check(army.ProvinceId == 8, "internment ends when a safe home becomes available");
    }

    static void CheckEnemyPocket()
    {
        var (c, army) = ArmyAbroad();
        c.Wars.Add(new StrategicWar { Id = 9, AttackerId = 0, DefenderId = 1 });
        Check(!MilitaryAccess.MustReturn(c, army), "hostile encirclement is not neutral internment");
        MilitaryAccess.Tick(c);
        Attrition.Tick(c);
        Check(army.ProvinceId == 7 && army.Strength < .8f, "real enemy pocket still suffers attrition, not free evacuation");
    }

    static void CheckShipAndBattleAuthority()
    {
        var (atSea, passenger) = ArmyAbroad();
        passenger.EmbarkedFleetId = 10;
        MilitaryAccess.Tick(atSea);
        Check(passenger.ProvinceId == 7, "ships retain authority over embarked formations");

        var (inBattle, fighter) = ArmyAbroad();
        fighter.BattleId = 9;
        inBattle.Battles.Add(new LandBattle { Id = 9, ProvinceId = 7 });
        MilitaryAccess.Tick(inBattle);
        Check(fighter.ProvinceId == 7 && fighter.BattleId == 9, "repatriation cannot escape a live battle");
    }

    static void CheckCoalitionSupply()
    {
        var (c, army) = ArmyAbroad();
        var war = new StrategicWar { Id = 10, AttackerId = 0, DefenderId = 3 };
        war.AttackerAllies.Add(1);
        c.Wars.Add(war);
        MilitaryAccess.Tick(c);
        LogisticsSystem.Tick(c);
        Check(army.ProvinceId == 7 && !army.CutOff, "co-belligerents may stay and are provisioned on the same side");
    }

    static void CheckAiReplies()
    {
        var c = World();
        CampaignDiplomacy.Get(c, 0, 1).Opinion = -80;
        Check(Act(c, 0, 1, MilitaryAccessAction.Request).Result == "Military access refused." && !MilitaryAccess.Granted(c, 0, 1), "rival government can refuse, not auto-sign");
        Check(MilitaryAccess.Refusal(c, c.Nations[0], c.Nations[1]).Length > 0, "refusal has a persistent retry cooldown");

        c = World();
        CampaignDiplomacy.Get(c, 0, 1).Opinion = 70;
        Act(c, 0, 1, MilitaryAccessAction.Request);
        Check(MilitaryAccess.Granted(c, 0, 1) && !MilitaryAccess.Granted(c, 1, 0), "AI grants a plausible request under the same directional command");
        Act(c, 1, 0, MilitaryAccessAction.Revoke);
        Check(!MilitaryAccess.CanEnter(c, 0, 501), "host revocation changes route permission immediately");
    }

    static void CheckPlayerConsent()
    {
        var c = World();
        c.AddHumanSeat(1);
        Act(c, 0, 1, MilitaryAccessAction.Request);
        Check(MilitaryAccess.Incoming(c, 1) == 1 && !MilitaryAccess.Granted(c, 0, 1), "another player receives a pending request, never a forced signature");

        var pendingFp = CampaignFingerprint.Of(c);
        var relation = CampaignDiplomacy.Peek(c, 0, 1);
        relation.MilitaryAccessRequestedDay++;
        Check(CampaignFingerprint.Of(c) != pendingFp, "pending request expiry is authoritative fingerprint state");
        relation.MilitaryAccessRequestedDay--;

        var restored = RestoreOnMap(c, "access-fixture");
        Check(MilitaryAccess.Incoming(restored, 1) == 1 && CampaignFingerprint.Of(restored) == CampaignFingerprint.Of(c), "snapshot retains exact pending consent and fingerprint");
        Act(restored, 1, 0, MilitaryAccessAction.Grant);
        Check(MilitaryAccess.Granted(restored, 0, 1), "rightful host can accept the restored letter");
        var grantedCopy = RoundTrip(restored, "access-fixture");
        Check(MilitaryAccess.Granted(grantedCopy, 0, 1) && !MilitaryAccess.Granted(grantedCopy, 1, 0), "signed directional permission survives the snapshot too");
        Act(c, 1, 0, MilitaryAccessAction.Decline);
        Check(MilitaryAccess.Incoming(c, 1) == 0 && !MilitaryAccess.Granted(c, 0, 1), "declining clears the letter without granting access");
    }

    static Campaign RoundTrip(Campaign c, string key)
    {
        var wire = SaveSystem.ExportNetworkSnapshot(c, key);
        return SaveSystem.ImportNetworkSnapshot(wire, key).Campaign;
    }

    static Campaign RestoreOnMap(Campaign c, string key)
    {
        var restored = RoundTrip(c, key);
        // Network snapshots carry political layers, not the shared immutable geometry.
        // Attach this tiny fixture's geometry without triggering a fresh army deployment.
        typeof(Campaign).GetProperty(nameof(Campaign.ProvinceMap)).SetValue(restored, c.ProvinceMap);
        typeof(Campaign).GetProperty(nameof(Campaign.ProvinceController)).SetValue(restored, (ushort[])c.ProvinceController.Clone());
        typeof(Campaign).GetProperty(nameof(Campaign.ProvinceOccupation)).SetValue(restored, (float[])c.ProvinceOccupation.Clone());
        return restored;
    }

    static void CheckWireCompatibility()
    {
        var legacy = JsonSerializer.Deserialize<DiplomaticRelation>("{\"A\":0,\"B\":1}", new JsonSerializerOptions { IncludeFields = true });
        Check(!legacy.GrantsMilitaryAccess(1) && legacy.MilitaryAccessRequestedBy == -1, "old relations load closed with no invented pending request");
        ICampaignCommand encoded = new MilitaryAccessCommand { IssuerId = 1, TargetId = 0, Action = MilitaryAccessAction.Grant };
        Check(NetworkCommandCodec.TryEncode(encoded, out var name, out var json) && NetworkCommandCodec.TryDecode(name, json, out var decoded) &&
            decoded is MilitaryAccessCommand { IssuerId: 1, TargetId: 0, Action: MilitaryAccessAction.Grant }, "authoritative command survives the existing network codec");
    }

    [TestSuite("--access-return-only", Phase = ArmySuitePhase.PreCampaign,
        Description = "Renouncing or revoking transit, outstanding obligations and ongoing battles.")]
    public static void ReturnForecast()
    {
        var before = Loc.Language;
        try
        {
            var empty = World();
            Check(Preview(empty) == default && empty.Relations.Count == 0, "no grant, no invented relation");
            foreach (bool revoke in new[] { false, true }) ConfirmReturns(revoke);
            CheckSeparateBattles();
            CheckRemainingRights();
            StrandedAtHome();
            RecalledFerry();
            RestoredAccess();
            CheckNames();
        }
        finally { Loc.Language = before; }
    }

    static MilitaryReturnPreview Preview(Campaign c) => MilitaryAccess.PreviewRenunciation(c, 0, 1);

    static Campaign Visiting()
    {
        var (c, army) = ArmyAbroad();
        army.StateMapIndex = 2007;
        Act(c, 1, 0, MilitaryAccessAction.Grant);
        Act(c, 0, 1, MilitaryAccessAction.Grant);
        return c;
    }

    static Campaign VisitingWithBattles()
    {
        var c = Visiting();
        c.Battles.Add(new LandBattle { Id = 14, ProvinceId = 6 });
        c.Battles.Add(new LandBattle { Id = 15, ProvinceId = 4, Ended = true });
        c.Armies.Add(new Army { Id = 9002, NationId = 0, ProvinceId = 6, BattleId = 14 });
        c.Armies.Add(new Army { Id = 9003, NationId = 0, ProvinceId = 6, BattleId = 14 });
        c.Armies.Add(new Army { Id = 9004, NationId = 0, ProvinceId = 4, BattleId = 15 });
        c.Armies.Add(new Army { Id = 9005, NationId = 0, ProvinceId = 3, BattleId = 99 });
        c.Armies.Add(new Army { Id = 9006, NationId = 0, ProvinceId = 2, EmbarkedFleetId = 77 });
        c.Armies.Add(new Army { Id = 9007, NationId = 1, ProvinceId = 1 });
        c.Armies.Add(new Army { Id = 9008, NationId = 0, ProvinceId = 5 });
        c.Armies.Add(new Army { Id = 9009, NationId = 0, ProvinceId = 1, OrderProvinceId = 6 });
        c.Armies[^1].Route.Add(2);
        return c;
    }

    static MilitaryReturnPreview CheckReadOnlyPreview(Campaign c, Campaign copy)
    {
        var state = CampaignFingerprint.Of(c);
        var rng = c.Random.State;
        var version = DiplomaticRelation.RouteAccessMutationVersion;
        var revisions = (c.ElapsedHours, c.MapRevision, c.StrategicRevision, c.DealInboxRevision, c.RelationCreateRevision);
        var snapshot = Preview(c);
        for (int i = 0; i < 32; i++)
            if (Preview(c) != snapshot) throw new Exception("Transit preview depends on an earlier read");
        Check(snapshot == new MilitaryReturnPreview { ReturnNow = 4, InBattle = 2, Battles = 1, AlreadyOutside = 1 },
            "four can move including one already outside, two share a battle, ships and route-only units excluded");
        Check(state == CampaignFingerprint.Of(copy) && state == CampaignFingerprint.Of(c) && c.Random.State == rng &&
            version == DiplomaticRelation.RouteAccessMutationVersion &&
            revisions == (c.ElapsedHours, c.MapRevision, c.StrategicRevision, c.DealInboxRevision, c.RelationCreateRevision),
            "repeated inspection changes no permission, revision, order, date, world or RNG");
        return snapshot;
    }

    static void ConfirmReturns(bool revoke)
    {
        var c = VisitingWithBattles();
        var copy = VisitingWithBattles();
        var rng = c.Random.State;
        var snapshot = CheckReadOnlyPreview(c, copy);

        if (revoke) Act(copy, 1, 0, MilitaryAccessAction.Revoke);
        else Act(copy, 0, 1, MilitaryAccessAction.Renounce);
        Check(copy.Armies.Select(a => a.Id).SequenceEqual(c.Armies.Select(a => a.Id)),
            "withdrawing passage preserves the formations and their order");
        int returned = copy.Armies.Zip(c.Armies).Count(pair => pair.First.ProvinceId != pair.Second.ProvinceId);
        Check(returned == snapshot.ReturnNow && copy.Armies.Count(a => MilitaryAccess.MustReturn(copy, a)) == snapshot.InBattle,
            $"paused copy follows forecast for {(revoke ? "host revocation" : "guest renunciation")}");
        Check(MilitaryAccess.Granted(copy, 1, 0) && !MilitaryAccess.Granted(copy, 0, 1) && copy.Random.State == rng,
            "only the requested direction closes and the random stream stays put");
        CheckTransitExceptions(copy);
        copy.Battles[0].Ended = true;
        Check(MilitaryAccess.RepatriateNow(copy) == snapshot.InBattle,
            "only the two fighters return when the battle ends");
    }

    static void CheckTransitExceptions(Campaign copy)
    {
        Check(copy.Armies[5].EmbarkedFleetId == 77, "the passenger remains aboard");
        Check(copy.Armies[6].ProvinceId == 1, "the host's army keeps its right of passage");
        Check(copy.Armies[^1].Route.Count == 0, "a route that crosses the closed border is cancelled");
    }

    static void CheckSeparateBattles()
    {
        var c = VisitingWithBattles();
        var shared = c.Battles.Single(b => b.Id == 14);
        var separate = c.Battles.Single(b => b.Id == 15);
        separate.Ended = false;
        var loneFighter = c.Armies.Single(a => a.Id == 9004);
        var forecast = Preview(c);
        Check(forecast == new MilitaryReturnPreview { ReturnNow = 3, InBattle = 3, Battles = 2, AlreadyOutside = 1 },
            "three formations fight in two distinct battles");

        Act(c, 1, 0, MilitaryAccessAction.Revoke);
        Check(MilitaryAccess.RepatriateNow(c) == 0, "neither live battle releases its fighters");
        separate.Ended = true;
        Check(MilitaryAccess.RepatriateNow(c) == 1 && !loneFighter.InBattle && !MilitaryAccess.MustReturn(c, loneFighter),
            "ending the single-formation battle returns only its participant");
        shared.Ended = true;
        Check(MilitaryAccess.RepatriateNow(c) == 2, "the other two formations wait for their own battle to end");
    }

    static void CheckRemainingRights()
    {
        var c = Visiting();
        var pair = CampaignDiplomacy.Peek(c, 0, 1);
        pair.Stance = DiplomaticStance.Allied;
        pair.GuaranteeByA = pair.GuaranteeByB = pair.NonAggressionPact = true;
        c.Nations[0].DecisionAvailableDay["deal_base_active/1"] = c.ElapsedDays + 365;
        Check(Preview(c).ReturnNow == 1, "peacetime pacts, guarantees and lease timers add no second land corridor");
        var common = new StrategicWar { Id = 3, AttackerId = 0, DefenderId = 2 };
        common.AttackerAllies.Add(1);
        c.Wars.Add(common);
        c.MarkWarsChanged();
        Check(Preview(c) is { KeepsPassage: true, Required: 0 }, "fighting on one side preserves passage");
        Act(c, 1, 0, MilitaryAccessAction.Revoke);
        Check(MilitaryAccess.CanEnter(c, 0, 501) && c.Armies[0].ProvinceId == 7, "the coalition actually keeps its corridor");
        common.Ended = true;
        c.MarkWarsChanged();
        Check(MilitaryAccess.RepatriateNow(c) == 1, "a former coalition no longer protects a visit");

        foreach (int subject in new[] { 0, 1 })
        {
            c = Visiting();
            c.Nations[subject].SubjectType = "vassal";
            c.Nations[subject].OverlordId = 1 - subject;
            var forecast = Preview(c);
            Act(c, 0, 1, MilitaryAccessAction.Renounce);
            Check(forecast is { KeepsPassage: true, Required: 0 } && MilitaryAccess.CanEnter(c, 0, 501) &&
                c.Armies[0].ProvinceId == 7, "subject or overlord may still pass");
        }
        c = Visiting();
        c.Wars.Add(new StrategicWar { Id = 6, AttackerId = 0, DefenderId = 1 });
        c.MarkWarsChanged();
        Check(Preview(c) is { KeepsPassage: false, Required: 0 }, "hostile ground is no escape home");
        c = Visiting();
        c.Curse = WorldCurses.WeirdRoute;
        Check(Preview(c).Required == 0, "the explicit border override is respected");
        c = Visiting();
        c.Defines.FeatureCommands[nameof(MilitaryAccessCommand)] = "disabled_for_fixture";
        Check(!MilitaryAccess.OrdersEnabled(c) && Preview(c) == default, "a disabled command promises no movement");
    }

    static void StrandedAtHome()
    {
        var c = Visiting();
        c.ProvinceController[1] = 501;
        c.ProvinceMap.WaterByProvince[8] = true;
        var preview = Preview(c);
        Act(c, 0, 1, MilitaryAccessAction.Renounce);
        Check(preview is { ReturnNow: 0, AwaitHome: 1 } && c.Armies[0].ProvinceId == 7 &&
            MilitaryAccess.MustReturn(c, c.Armies[0]), "without dry controlled land the unit must wait");
        c.ProvinceController[1] = 500;
        Check(MilitaryAccess.RepatriateNow(c) == 1 && c.Armies[0].ProvinceId == 1,
            "the waiting unit returns when a safe province reopens");
    }

    static void RecalledFerry()
    {
        var c = Visiting();
        var army = c.Armies[0];
        var port = new Fleet { Id = 77, NationId = 0, Hulls = 2, BerthProvinceId = 7 };
        port.Carried.Add(army.Id);
        c.Fleets.Add(port);
        army.EmbarkedFleetId = port.Id;
        army.ProvinceId = -1;
        CampaignDiplomacy.Peek(c, 0, 1).Stance = DiplomaticStance.Allied;
        c.SeaLifts.Add(new SeaLiftOrder { Id = 4, FleetId = port.Id, NationId = 0, Stage = 1, LandingProvinceId = 6 });
        c.Nations[1].OverlordId = 0;
        c.Nations[1].SubjectType = "vassal";
        Check(Preview(c) is { Required: 0, KeepsPassage: true }, "a legal crossing does not recall a ferry");
        c.Nations[1].SubjectType = "";
        var before = CampaignFingerprint.Of(c);
        Check(Preview(c).ReturnNow == 1 && CampaignFingerprint.Of(c) == before && army.EmbarkedFleetId == 77,
            "a recalled ferry previews landing at an allied port without a land corridor");
        Act(c, 0, 1, MilitaryAccessAction.Renounce);
        Check(c.SeaLifts.Count == 0 && port.Carried.Count == 0 && army.EmbarkedFleetId < 0 && army.ProvinceId == 8,
            "the recalled passenger actually goes home after landing");
    }

    static void RestoredAccess()
    {
        var c = Visiting();
        var restored = RestoreOnMap(c, "return-preview");
        var first = Preview(c);
        Check(first == Preview(restored) && CampaignFingerprint.Of(restored) == CampaignFingerprint.Of(c),
            "an exact network copy has the same transit forecast");
        Act(restored, 1, 0, MilitaryAccessAction.Revoke);
        Check(first.ReturnNow == 1 && restored.Armies[0].ProvinceId == 8 && c.Armies[0].ProvinceId == 7 &&
            Preview(c) == first, "revocation in the copy leaves the original campaign untouched");
    }

    static void CheckNames()
    {
        Loc.Language = "english";
        var en = Preview(VisitingWithBattles()).Describe();
        Loc.Language = "russian";
        var ru = Preview(VisitingWithBattles()).Describe();
        Check(en.Contains("4 units") && en.Contains("2 units") && en.Contains("1 unit") &&
            ru.Contains("4 части") && ru.Contains("2 части") && ru.Contains("1 часть") &&
            !en.Contains("access.leave.") && !ru.Contains("access.leave."), "localized formation counts in both languages");
    }

    static void RouteRelationsParity()
    {
        var campaign = World();
        var sleeping = new DiplomaticRelation { A = 0, B = 1, MilitaryAccessByB = true };
        campaign.DormantRelations.Add(1L, sleeping);
        CampaignDiplomacy.Get(campaign, 0, 2).Stance = DiplomaticStance.AtWar;
        campaign.Nations[3].OverlordId = 0;
        campaign.Nations[3].SubjectType = "vassal";

        var filtered = new MilitaryAccess.RouteRelations();
        filtered.Rebuild(campaign);
        var allowed = new HashSet<ushort>();
        var enemies = new HashSet<ushort>();
        MilitaryAccess.FillControllers(campaign, 0, allowed, enemies, filtered);
        Check(allowed.SequenceEqual(new ushort[] { 500, 501, 503 }) && enemies.SetEquals(new ushort[] { 502 }),
            "support route snapshot keeps a sleeping grant, subject access and hostility in map order");

        Act(campaign, 1, 0, MilitaryAccessAction.Revoke);
        allowed.Clear();
        enemies.Clear();
        MilitaryAccess.FillControllers(campaign, 0, allowed, enemies, filtered);
        Check(allowed.SequenceEqual(new ushort[] { 500, 503 }) && enemies.SetEquals(new ushort[] { 502 }),
            "support route snapshot falls back to the live diplomacy table after revocation");

        var relation = CampaignDiplomacy.Get(campaign, 0, 1);
        filtered.Rebuild(campaign);
        relation.MilitaryAccessByB = true;
        allowed.Clear();
        MilitaryAccess.FillControllers(campaign, 0, allowed, enemies, filtered);
        Check(allowed.Contains(501), "a new grant on an existing relation invalidates the snapshot");

        filtered.Rebuild(campaign);
        relation.Stance = DiplomaticStance.AtWar;
        allowed.Clear();
        MilitaryAccess.FillControllers(campaign, 0, allowed, enemies, filtered);
        Check(!allowed.Contains(501) && enemies.Contains(501),
            "hostility on an existing relation supersedes its grant");
    }
}
