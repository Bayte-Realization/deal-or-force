// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using DealOrForce.Simulation;

internal static class LeaseExitTests
{
    [TestSuite("--lease-exit-only", IncludeInDefaultRun = false,
        Description = "Lease exits, renewals, dated notices, control, forces and stale commands")]
    public static void Run()
    {
        NoticeAndRent();
        NoticeText();
        Renewals();
        WarAndOccupation();
        ScopeAndIdentity();
        PersistenceAndAi();
        ArmyRights();
        FleetRights();
    }

    private static void Check(bool value, string name)
    {
        if (!value) throw new Exception("FAIL lease exit: " + name);
        Console.WriteLine("PASS lease exit: " + name);
    }

    private static int Province(Campaign c, int area = 3003) => c.ProvinceMap.ProvincesOfState(area)[0];

    private static void Day(Campaign c, int day, bool tick = true)
    {
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours)).SetValue(c, day * 24L);
        if (!tick) return;
        LandArrangementSystem.Tick(c);
        LandArrangementSystem.Enforce(c);
    }

    private static Campaign World(out LandArrangement lease, bool group = false)
    {
        var c = LandArrangementTests.Fixture();
        c.ConfigureSinglePlayer(0);
        c.Nations[1].IsHuman = true;
        lease = LandArrangementSystem.Grant(c, c.Nations[1], c.Nations[0],
            group ? new[] { 3003, 3004, 3003 } : new[] { 3003 }, 0, 52f, "naval_base", "agreed");
        c.Armies[0].ProvinceId = Province(c);
        c.Armies[0].StateMapIndex = 3003;
        return c;
    }

    private static LandArrangementCommand Act(Campaign c, int issuer, string action, int id,
        int area = 3003, int offer = -1)
    {
        var cmd = new LandArrangementCommand
        {
            IssuerId = issuer, Action = action, ArrangementId = id,
            RegionMapIndex = area, OfferId = offer
        };
        c.Commands.Enqueue(cmd);
        c.Commands.ApplyAll(c);
        return cmd;
    }

    private static void NoticeText()
    {
        string previous = Loc.Language;
        try
        {
            foreach (var language in new[] { "english", "russian" })
            {
                Loc.Language = language;
                var c = World(out var lease, group: true);
                var first = c.StateByMapIndex(3003);
                var second = c.StateByMapIndex(3004);
                var scope = LandArrangementSystem.AgreementScope(c, lease);
                Check(scope.Contains("2") && scope.Contains(first.DisplayName) && scope.Contains(second.DisplayName)
                    && lease.Regions.Count == 2, "one tenant action covers exactly two regions " + language);
                c.Defines.LeaseGraceDays = 17;
                string text = LandArrangementSystem.ExitPreview(c, lease, "end_lease", first);
                Check(text.Contains("17") && text.Contains("-30") && !text.Contains("lease."),
                    "the notice uses the campaign period and the actual opinion modifier " + language + " " + text);
                Check(Act(c, 1, "end_lease", lease.Id).Done, "serve a short notice");
                Day(c, 6);
                var waiting = LandArrangementSystem.Describe(c, first);
                Check(waiting.Contains(scope) && waiting.Contains("11") && !waiting.Contains("52") &&
                    waiting.Contains(language == "russian" ? "Плата прекращена" : "Rent stopped"),
                    "no stale rent during notice " + language + " " + waiting);
            }
        }
        finally { Loc.Language = previous; }
    }

    private static void NoticeAndRent()
    {
        var c = World(out var lease);
        var holder = c.Nations[0];
        var owner = c.Nations[1];
        var id = lease.Id;
        Check(LandArrangementSystem.PlannedDeparture(c, lease) == -1, "no deadline before notice");
        Check(!Act(c, 0, "end_lease", id).Done && !Act(c, 1, "withdraw", id).Done &&
            !Act(c, 0, "stay", id).Done, "neither party exercises the other's rights");
        Check(Act(c, 1, "end_lease", id).Done && lease.LeavingOnDay == 90 &&
            c.ProvinceController[Province(c)] == 500, "owner notice leaves the tenant in control until day 90");
        var before = CampaignFingerprint.ForNetwork(c);
        Check(!Act(c, 1, "end_lease", id).Done && before == CampaignFingerprint.ForNetwork(c),
            "repeated notice neither penalizes twice nor extends the deadline");
        Day(c, 5);
        Check(holder.Treasury == 50 && owner.Treasury == 10 && lease.UnpaidWeeks == 0,
            "notice stops both rent and new arrears");
        Day(c, 89);
        Check(c.LandArrangements.Single() == lease && LandArrangementSystem.PlannedDeparture(c, lease) == 90,
            "last full day of notice");
        Day(c, 90);
        Check(c.LandArrangements.Count == 0 && c.ProvinceController[Province(c)] == 501 &&
            LandArrangementSystem.PlannedDeparture(c, lease) == -1, "automatic departure on day 90, not day 96");
        Check(!LandArrangementSystem.Stay(c, lease, out _) &&
            !LandArrangementSystem.EndLease(c, owner, lease, out _), "removed records have no direct authority");

        c = World(out lease);
        Day(c, 5);
        Check(c.Nations[0].Treasury == 49 && c.Nations[1].Treasury == 11, "one weekly rent before surrender");
        Check(Act(c, 0, "withdraw", lease.Id).Done, "the tenant can surrender without owner notice");
        Day(c, 12);
        Check(c.Nations[0].Treasury == 49 && c.Nations[1].Treasury == 11, "neither refund nor another payment");

        c = World(out lease);
        c.Nations[0].Treasury = 0;
        c.Defines.LeaseUnpaidWeeks = 2;
        lease.EndDay = 5;
        Day(c, 5);
        var renewal = c.LeaseOffers.Single();
        Check(lease.UnpaidWeeks == 1 && lease.LeavingOnDay < 0, "one missed rent does not cancel early");
        Day(c, 12);
        Check(lease.UnpaidWeeks == 2 && lease.LeavingOnDay == 102 && renewal.State == "expired",
            "default starts one notice and closes the desk renewal");
        c.Nations[0].Treasury = 12;
        Day(c, 19);
        Check(c.Nations[0].Treasury == 12 && lease.LeavingOnDay == 102, "new cash does not reactivate an ended lease");
        var old = lease.Id;
        var notoriety = c.Nations[0].Notoriety;
        Check(Act(c, 0, "stay", old).Done && lease.Kind == "presence" && lease.Id != old &&
            lease.Origin == "stayed" && lease.RentPerYear == 0 && lease.UnpaidWeeks == 0 &&
            lease.LeavingOnDay == -1 && lease.EndDay == -1 && c.Nations[0].Notoriety > notoriety,
            "staying creates a penalized presence without the former rent or arrears");
        Check(!Act(c, 0, "withdraw", old).Done && Act(c, 0, "withdraw", lease.Id).Done,
            "only the new presence can be withdrawn");
    }

    private static void Renewals()
    {
        foreach (var action in new[] { "withdraw", "end_lease", "stay", "send_troops" })
        {
            var c = World(out var lease);
            lease.EndDay = 5;
            Day(c, 5);
            var paper = c.LeaseOffers.Single();
            if (action is "end_lease" or "stay") Act(c, 1, "end_lease", lease.Id);
            if (action != "end_lease") Act(c, 0, action, lease.Id);
            Check(paper.State == "expired", "pending renewal closed by " + action);
            var hash = CampaignFingerprint.ForNetwork(c);
            Check(!Act(c, 1, "accept_offer", -1, offer: paper.Id).Done &&
                !Act(c, 1, "refuse_offer", -1, offer: paper.Id).Done &&
                hash == CampaignFingerprint.ForNetwork(c), "neither stale answer mutates the world after " + action);
        }

        var live = World(out var current);
        current.EndDay = 5;
        Day(live, 5);
        var offer = live.LeaseOffers.Single();
        Check(Act(live, 1, "accept_offer", -1, offer: offer.Id).Done && offer.State == "accepted" &&
            current.EndDay == 5 + live.Defines.LeaseDefaultYears * 365, "a live renewal can be accepted");
        var old = World(out var expired);
        expired.EndDay = 5;
        Day(old, 5);
        offer = old.LeaseOffers.Single();
        Day(old, offer.ExpiresDay, tick: false);
        Check(!Act(old, 1, "accept_offer", -1, offer: offer.Id).Done && expired.EndDay == 5,
            "a stale desk click cannot renew before the next weekly sweep");

        var legacy = World(out var presence);
        presence.Kind = "presence";
        var stale = new LeaseOffer { Id = 13, Renewal = true, ArrangementId = presence.Id,
            Region = 3003, FromId = 0, ToId = 1, Years = 25, ExpiresDay = 10 };
        legacy.LeaseOffers.Add(stale);
        var before = CampaignFingerprint.ForNetwork(legacy);
        Check(!Act(legacy, 1, "accept_offer", -1, offer: stale.Id).Done && before == CampaignFingerprint.ForNetwork(legacy),
            "an older save's dangling renewal cannot put a lease term back on a presence");
        Day(legacy, 12);
        Check(stale.State == "expired" && presence.LeavingOnDay < 0, "expired old paper cannot evict a presence");
    }

    private static void WarAndOccupation()
    {
        var c = World(out var lease);
        lease.EndDay = 5;
        Day(c, 5);
        var paper = c.LeaseOffers.Single();
        c.Wars.Add(new StrategicWar { Id = 4, AttackerId = 0, DefenderId = 1 });
        CampaignDiplomacy.Get(c, 0, 1).Stance = DiplomaticStance.AtWar;
        Check(!Act(c, 1, "end_lease", lease.Id).Done && !Act(c, 0, "withdraw", lease.Id).Done &&
            !Act(c, 1, "accept_offer", -1, offer: paper.Id).Done, "wartime commands cannot give territory back");
        Day(c, 12);
        Check(c.LandArrangements.Count == 0 && c.ProvinceController[Province(c)] == 500 &&
            c.Armies[0].ProvinceId == Province(c) && c.Nations[0].Treasury == 49 && paper.State == "expired",
            "war voids the paper without a last rent or a free military retreat");

        c = World(out lease);
        c.AddNation(new Nation { Tag = "CCC", Name = "Third", MapIndex = 502, Population = 900000 });
        c.Wars.Add(new StrategicWar { Id = 5, AttackerId = 2, DefenderId = 1 });
        int occupied = Province(c);
        c.SetProvinceController(occupied, 502);
        int next = c.ProvinceMap.ProvincesOfState(3003)[1];
        LandArrangementSystem.Enforce(c);
        Occupations.Tick(c);
        Check(c.ProvinceController[occupied] == 502 && c.ProvinceController[next] == 500,
            "enforcement preserves the third party's occupation");
        Check(Act(c, 0, "withdraw", lease.Id).Done && c.ProvinceController[occupied] == 502 &&
            c.ProvinceController[next] == 501, "only held provinces actually return");

        c = World(out lease);
        int former = lease.Id;
        Check(Act(c, 1, "end_lease", former).Done && Act(c, 0, "stay", former).Done,
            "a notice can become a presence before a third party intervenes");
        c.AddNation(new Nation { Tag = "CCC", Name = "Third", MapIndex = 502, Population = 900000 });
        c.Wars.Add(new StrategicWar { Id = 5, AttackerId = 2, DefenderId = 1 });
        occupied = Province(c);
        c.SetProvinceController(occupied, 502);
        Day(c, c.Defines.PresenceReferendumDays + 1, tick: false);
        LandArrangementSystem.Enforce(c);
        Occupations.Tick(c);
        var before = CampaignFingerprint.ForNetwork(c);
        Check(!Act(c, 0, "referendum", lease.Id).Done && !Act(c, 0, "republic", lease.Id).Done &&
            before == CampaignFingerprint.ForNetwork(c) && c.ProvinceController[occupied] == 502 &&
            c.ProvinceMap.ProvinceToNation[occupied] == 501,
            "neither vote nor republic can take a third army's ground");
        c.SetProvinceController(occupied, 501);
        LandArrangementSystem.Enforce(c);
        Check(!Act(c, 0, "referendum", former).Done && !Act(c, 0, "republic", former).Done &&
            Act(c, 0, "referendum", lease.Id).Done,
            "after control returns only the current presence can hold a vote");
    }

    private static void ScopeAndIdentity()
    {
        var c = World(out var lease, group: true);
        int id = lease.Id;
        Check(Act(c, 1, "end_lease", id, 3004).Done && Act(c, 0, "withdraw", id).Done &&
            c.ProvinceController[Province(c)] == 501 && c.ProvinceController[Province(c, 3004)] == 501,
            "notice and exit refer to the full contract, including duplicate region rows");

        c = World(out lease, group: true);
        id = lease.Id;
        Check(!Act(c, 0, "send_troops", -1).Done, "replacing a lease requires its identity");
        Check(Act(c, 0, "send_troops", id).Done && c.LandArrangements.Count == 2 &&
            LandArrangementSystem.Covering(c, 3003) is { Kind: "presence" } presence && presence.Id != id &&
            LandArrangementSystem.Covering(c, 3004) == lease && lease.Id == id && lease.Regions.SequenceEqual(new[] { 3004 }),
            "one local deployment leaves the rest of the paid package separate");
        Day(c, 5);
        Check(c.Nations[0].Treasury == 49 && c.Nations[1].Treasury == 11, "the remaining contract still pays its agreed rent");

        c = World(out lease);
        var wire = new LandArrangementCommand { IssuerId = 0, RegionMapIndex = 3003, Action = "withdraw", ArrangementId = lease.Id };
        Check(NetworkCommandCodec.TryEncode(wire, out var type, out var json) && json.Contains("ArrangementId"),
            "wire contains the original contract ID");
        if (!NetworkCommandCodec.TryDecode(type, json, out var restored)) throw new Exception("command decode");
        int old = lease.Id;
        Act(c, 0, "withdraw", old);
        var newer = LandArrangementSystem.Grant(c, c.Nations[1], c.Nations[0], new[] { 3003 }, 3, 5, "naval_base", "agreed");
        var hash = CampaignFingerprint.ForNetwork(c);
        restored.Apply(c);
        if (!NetworkCommandCodec.TryDecode(type, "{\"IssuerId\":0,\"Action\":\"withdraw\",\"RegionMapIndex\":3003}", out var unbound))
            throw new Exception("old command decode");
        unbound.Apply(c);
        Check(unbound is LandArrangementCommand { Done: false, ArrangementId: -1 } && restored is LandArrangementCommand { Done: false } && !Act(c, 1, "end_lease", old).Done &&
            !Act(c, 0, "withdraw", -1).Done && !Act(c, 0, "withdraw", newer.Id, 3004).Done &&
            hash == CampaignFingerprint.ForNetwork(c), "old, unbound and wrong-region orders cannot end the replacement");
    }

    private static void PersistenceAndAi()
    {
        var c = World(out var lease);
        lease.EndDay = 5;
        Day(c, 5);
        var id = lease.Id;
        Act(c, 1, "end_lease", id);
        var hash = CampaignFingerprint.ForNetwork(c);
        lease.LeavingOnDay++;
        Check(hash != CampaignFingerprint.ForNetwork(c), "the network fingerprint covers the departure day");
        lease.LeavingOnDay--;
        var saved = SaveSystem.CampaignSave.Capture(c, "");
        var restored = saved.Restore();
        var copy = restored.LandArrangements.Single();
        Check(copy.Id == id && copy.LeavingOnDay == 95 && restored.NextLandArrangementId > id &&
            restored.LeaseOffers.Single() is { State: "expired" } prior && prior.ArrangementId == id,
            "the deadline, next ID and closed offer survive a campaign save");
        var wire = new LandArrangementCommand { IssuerId = 0, RegionMapIndex = 3003, Action = "withdraw", ArrangementId = id };
        if (!NetworkCommandCodec.TryEncode(wire, out var type, out var json) || !NetworkCommandCodec.TryDecode(type, json, out var decoded))
            throw new Exception("live command codec");
        decoded.Apply(restored);
        Check(decoded is LandArrangementCommand { Done: true } && restored.LandArrangements.Count == 0,
            "a live command decoded for the restored contract succeeds");

        foreach (bool stays in new[] { false, true })
        {
            c = World(out lease);
            c.Nations[0].IsHuman = false;
            c.Defines.AiPresenceDeterrence = stays ? 100f : 0f;
            c.Defines.AiPresenceRestraintMax = 1f;
            c.Defines.LeaseGraceDays = 9;
            id = lease.Id;
            Check(Act(c, 1, "end_lease", id).Done && lease.LeavingOnDay == 9 &&
                LandArrangementSystem.WouldStay(c, c.Nations[0], c.Nations[1], lease) == stays,
                "modded nine-day term, AI stay decision " + stays);
            Day(c, 8);
            Check(c.LandArrangements.Single() == lease && lease.Id == id, "no early AI conversion");
            Day(c, 9);
            Check(stays ? c.LandArrangements.Single().Kind == "presence" && lease.Id != id &&
                c.ProvinceController[Province(c)] == 500 :
                c.LandArrangements.Count == 0 && c.ProvinceController[Province(c)] == 501,
                "AI applies its decision on day nine, stay " + stays);
        }
    }

    private static void ArmyRights()
    {
        var c = World(out var lease);
        var army = c.Armies[0];
        var foreign = new Army { Id = 13, NationId = 0, StateMapIndex = 3004, ProvinceId = Province(c, 3004),
            OrderProvinceId = Province(c, 3004), MoveProgress = .4f };
        foreign.Route.Add(foreign.ProvinceId);
        c.Armies.Add(foreign);
        var battle = new Army { Id = 14, NationId = 0, ProvinceId = Province(c), BattleId = 9 };
        c.Battles.Add(new LandBattle { Id = 9, ProvinceId = battle.ProvinceId });
        c.Armies.Add(battle);
        var embarked = new Army { Id = 15, NationId = 0, ProvinceId = Province(c), EmbarkedFleetId = 7 };
        c.Armies.Add(embarked);
        var rng = c.Random.State;
        Act(c, 0, "withdraw", lease.Id);
        Check(c.ProvinceController[army.ProvinceId] == 500 && army.Divisions == 6 && army.ReadyDay > c.ElapsedDays &&
            rng == c.Random.State && c.IsPaused, "six divisions return immediately by the existing neutral-home rule");
        Check(foreign.ProvinceId == Province(c, 3004) && foreign.Route.Count == 1 && foreign.MoveProgress == .4f &&
            foreign.OrderProvinceId == foreign.ProvinceId, "an unrelated column and its orders are untouched");
        Check(embarked.EmbarkedFleetId == 7 && embarked.ProvinceId == Province(c) &&
            battle.ProvinceId == Province(c) && battle.BattleId == 9, "no disembarkation or battle escape");

        c = World(out lease);
        MilitaryAccess.Set(c, CampaignDiplomacy.Get(c, 0, 1), 1, true);
        Act(c, 0, "withdraw", lease.Id);
        Check(c.Armies[0].ProvinceId == Province(c) && MilitaryAccess.Granted(c, 0, 1) &&
            !MilitaryAccess.MustReturn(c, c.Armies[0]), "a separate passage permit survives the lease");
    }

    private static (Campaign World, LandArrangement Contract, Fleet Fleet) Coast(bool ownPort)
    {
        var c = LandArrangementTests.Fixture();
        const int width = 720, height = 360;
        var states = new ushort[width * height];
        var flags = new ushort[states.Length];
        for (int y = 121; y < 239; y++)
        for (int x = 161; x < 561; x++)
        {
            var strip = (x - 161) / 100;
            states[y * width + x] = (ushort)(3001 + strip);
            flags[y * width + x] = (ushort)(strip < 2 ? 500 : 501);
        }
        var map = ProvinceTopology.Build(states, flags, width, height, _ => false);
        c.AttachProvinceTopology(map);
        var harbours = SeaLanes.Harbours(map);
        var ix = Array.FindIndex(harbours.Province, p => map.ProvinceToState[p] == 3003);
        if (ix < 0) throw new Exception("no test harbour");
        if (!ownPort)
            foreach (var port in harbours.Province)
                if (c.ProvinceController[port] == 500) c.SetProvinceController(port, 501);
        var lease = LandArrangementSystem.Grant(c, c.Nations[1], c.Nations[0], new[] { 3003 }, 3, 5, "naval_base", "agreed");
        var fleet = new Fleet
        {
            Id = 7, NationId = 0, Hulls = 5, Latitude = harbours.Latitude[ix], Longitude = harbours.Longitude[ix],
            HomeLatitude = harbours.Latitude[ix], HomeLongitude = harbours.Longitude[ix],
            HomeProvinceId = harbours.Province[ix], BerthProvinceId = harbours.Province[ix]
        };
        c.Fleets.Add(fleet);
        return (c, lease, fleet);
    }

    private static void FleetRights()
    {
        var (c, lease, fleet) = Coast(true);
        var old = fleet.BerthProvinceId;
        var other = new Fleet { Id = 8, NationId = 0, Hulls = 4, Mission = FleetMission.Patrol,
            HomeProvinceId = old, HasOrder = true, OrderLongitude = 11f, OrderLatitude = 12f };
        c.Fleets.Add(other);
        Act(c, 0, "withdraw", lease.Id);
        Check(fleet.HomeProvinceId != old && c.ProvinceController[fleet.HomeProvinceId] == 500 &&
            !fleet.InPort && fleet.HasOrder && fleet.Hulls == 5, "home lost: sail to an actual port without teleporting ships");
        Check(other.Mission == FleetMission.Patrol && other.HasOrder && other.OrderLongitude == 11f &&
            other.OrderLatitude == 12f && other.HomeProvinceId == old, "an unrelated patrol keeps its orders");

        (c, lease, fleet) = Coast(false);
        old = fleet.HomeProvinceId;
        Act(c, 0, "withdraw", lease.Id);
        Check(!fleet.InPort && fleet.HomeProvinceId == old && !fleet.HasOrder,
            "without another coast the old anchor remains only a geographical reference");
        NavalOperations.SendHome(c, fleet);
        NavalOperations.Tick(c);
        Check(!fleet.InPort && fleet.Hulls == 5, "home fallback cannot re-berth at a neutral port");

        (c, lease, fleet) = Coast(true);
        old = fleet.BerthProvinceId;
        CampaignDiplomacy.Get(c, 0, 1).Stance = DiplomaticStance.Allied;
        Act(c, 0, "withdraw", lease.Id);
        Check(fleet.InPort && fleet.BerthProvinceId == old && !fleet.HasOrder,
            "allied port rights remain in force when the lease ends");
        NavalOperations.Tick(c);
        Check(fleet.InPort && fleet.BerthProvinceId == old && !fleet.HasOrder,
            "reassigning the home port does not eject a lawful allied visitor");
    }
}
