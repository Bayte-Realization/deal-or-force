// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using System.Text.Json;
using DealOrForce.Simulation;

internal static class CoastalPickupTests
{
    // One foreign island, one home shore on a different landmass. Host id zero must survive a save.
    private const int Guest = 1, Host = 0, Island = 1, Home = 4;
    private static void Check(bool success, string detail)
    {
        if (!success) throw new InvalidOperationException("Coastal pickup: " + detail);
        Console.WriteLine("PASS pickup: " + detail);
    }

    [TestSuite("--coastal-pickup-only", IncludeInDefaultRun = false,
        Description = "An explicit land permit allows only a return from the shore actually occupied.")]
    public static void Run()
    {
        Voyage(true);
        Voyage(false);
        Revoke(true);
        Revoke(false);
        Snapshot(false);
        Snapshot(true);
        Orders();
        Battles();
        Transfer();
        OldRules();
        Domestic();
        Reservations();
        StaleOrder();
    }

    private static Campaign World(bool waiting = true, bool player = true)
    {
        var c = ExclaveSupplyTests.Rack();
        c.ConfigureSinglePlayer(player ? Guest : Host);
        c.MapId = MapCatalog.ActiveMapId;
        foreach (var country in c.Nations)
        {
            // As in the military-access snapshot fixture, these are current, not legacy accounts.
            country.OutputScale = 1f;
            country.DebtInitialized = true;
        }
        c.Defines.HoursPerTick = 24;
        c.Fleets.Clear();
        var army = c.Armies.Single();
        army.NationId = Guest;
        Place(c, army, Island);
        var ship = new Fleet { Id = 73, NationId = Guest, Hulls = (int)MathF.Ceiling(1f / c.Defines.FleetDivisionsPerHull), HomeProvinceId = Home };
        if (!SeaLanes.TryHarbourPoint(c.ProvinceMap, Home, out ship.HomeLatitude, out ship.HomeLongitude) ||
            !SeaLanes.TryHarbourPoint(c.ProvinceMap, waiting ? Island : Home, out ship.Latitude, out ship.Longitude))
            throw new InvalidOperationException("Invalid island fixture");
        c.Fleets.Add(ship);
        Access(c, MilitaryAccessAction.Grant);
        return c;
    }

    private static void Place(Campaign c, Army army, int province)
    {
        army.ProvinceId = province;
        army.StateMapIndex = c.ProvinceMap.ProvinceToState[province];
        (army.Latitude, army.Longitude) = c.ProvinceMap.CenterOf(province);
    }

    private static void Access(Campaign c, MilitaryAccessAction action, int issuer = Host)
    {
        c.Commands.Enqueue(new MilitaryAccessCommand
        {
            IssuerId = issuer, TargetId = issuer == Host ? Guest : Host, Action = action
        });
        c.Commands.ApplyAll(c);
    }

    private static SeaLiftCommand Order(Campaign c, int target = Home)
    {
        var order = new SeaLiftCommand { IssuerId = Guest, ArmyIds = c.Armies.Select(a => a.Id).ToArray(),
            TargetProvinceId = target };
        c.Commands.Enqueue(order);
        c.Commands.ApplyAll(c);
        return order;
    }

    private static void Step(Campaign c)
    {
        NavalOperations.Tick(c);
        SeaLift.Tick(c);
        NavalInvasion.CarryAlong(c);
    }

    private static void SailUntil(Campaign c, Func<bool> arrived)
    {
        for (int step = 0; step < 250; step++)
        {
            if (arrived()) return;
            Step(c);
        }
        throw new InvalidOperationException("Voyage took too long");
    }

    private static void Voyage(bool player)
    {
        var c = World(waiting: false, player: player);
        var army = c.Armies.Single();
        var fleet = c.Fleets.Single();
        var walk = new MoveArmyCommand { IssuerId = Guest, ArmyId = army.Id, TargetProvinceId = Home };
        c.Commands.Enqueue(walk);
        c.Commands.ApplyAll(c);
        Check(walk.Result == ArmyMoveResult.NoLandRoute, "walking from the island fails first");
        var cmd = Order(c);
        Check(cmd.Order is { PickupHostId: Host, PortProvinceId: Island, Stage: 0 } && fleet.HasOrder,
            "a ship physically departs for the occupied coast, player=" + player + " " + cmd.Refusal);
        c.Defines.AiFleetDecisionInterval = 1;
        AiAdmiralty.Tick(c);
        Check(SeaLift.Holds(c, fleet) && fleet.Mission == FleetMission.Patrol, "the admiralty leaves a reserved ship alone");
        Check(!NavalOperations.FriendlyPort(c, Guest, Island) && fleet.HomeProvinceId == Home,
            "no foreign port or new base");
        Check(Order(c).Order is null && c.SeaLifts.Count == 1, "no double booking");
        FinishVoyage(c, army, fleet);
    }

    private static void FinishVoyage(Campaign c, Army army, Fleet fleet)
    {
        SailUntil(c, () => army.EmbarkedFleetId == fleet.Id);
        Check(army.ProvinceId == 0 && fleet is { InPort: false, HasOrder: true },
            "loading waits for the actual ship, with no berth");
        Access(c, MilitaryAccessAction.Revoke);
        Check(c.SeaLifts.Single().Stage == 1 && fleet.IsLoaded, "revocation after boarding leaves passengers aboard");
        SailUntil(c, () => !fleet.IsLoaded);
        Check(army.ProvinceId == Home && c.SeaLifts.Count == 0, "returns home without a second order");
    }

    private static void Revoke(bool byHost)
    {
        var c = World(waiting: false);
        Access(c, MilitaryAccessAction.Grant, Guest);
        Check(Order(c).Order is not null, "two grants still identify the real host");
        Access(c, byHost ? MilitaryAccessAction.Revoke : MilitaryAccessAction.Renounce, byHost ? Host : Guest);
        Check(c.SeaLifts.Count == 0 && !c.Fleets.Single().IsLoaded && c.Armies.Single().ProvinceId == Home,
            "revoke or renounce cancels before the ordinary repatriation");
        Check(MilitaryAccess.Granted(c, Host, Guest) && !MilitaryAccess.Granted(c, Guest, Host),
            "the reverse grant survives");
        Place(c, c.Armies.Single(), Island);
        Check(Order(c).Order is null, "a reverse grant alone cannot order a pickup");
    }

    private static void Snapshot(bool aboard)
    {
        var c = World();
        var lift = Order(c).Order;
        if (aboard) SeaLift.Tick(c);
        var stamp = CampaignFingerprint.Of(c);
        lift.PickupHostId = null;
        var options = new JsonSerializerOptions { IncludeFields = true };
        var legacy = JsonSerializer.Serialize(lift, options);
        Check(!legacy.Contains(nameof(lift.PickupHostId)) && JsonSerializer.Deserialize<SeaLiftOrder>(legacy, options).PickupHostId is null,
            "legacy lifts have no extra JSON and retain the original rules");
        Check(stamp != CampaignFingerprint.Of(c), "a real host, including zero, enters the fingerprint");
        lift.PickupHostId = Host;
        var saved = SaveSystem.ExportNetworkSnapshot(c, "shore");
        var result = SaveSystem.ImportNetworkSnapshot(saved, "shore");
        var copy = result.Campaign ?? throw new InvalidOperationException(result.Warning);
        typeof(Campaign).GetProperty(nameof(Campaign.ProvinceMap)).SetValue(copy, c.ProvinceMap);
        typeof(Campaign).GetProperty(nameof(Campaign.ProvinceController)).SetValue(copy, c.ProvinceController.ToArray());
        typeof(Campaign).GetProperty(nameof(Campaign.ProvinceOccupation)).SetValue(copy, c.ProvinceOccupation.ToArray());
        var restored = copy.SeaLifts.Single();
        Check(restored.PickupHostId == Host && restored.ArmyIds.SequenceEqual(lift.ArmyIds) && restored.Stage == (aboard ? 1 : 0),
            "network JSON retains passengers and host on both legs");
        Check(CampaignFingerprint.Of(copy) == stamp, "restored voyage has an identical fingerprint");
        Step(c);
        Step(copy);
        Check(CampaignFingerprint.Of(copy) == CampaignFingerprint.Of(c), "the next naval step also agrees");
    }

    private static void Orders()
    {
        var c = World();
        var fleet = c.Fleets.Single();
        var army = c.Armies.Single();
        army.Route.Add(3);
        Check(Order(c).Order is null, "a marching column cannot be collected");
        army.Route.Clear();
        army.PostBattleWaypoints.Add(3);
        Check(Order(c).Order is null, "post-combat orders remain intact");
        army.PostBattleWaypoints.Clear();
        var inland = World();
        Place(inland, inland.Armies.Single(), 3);
        inland.ProvinceMap.Neighbors[3] = Array.Empty<int>();
        Check(Order(inland).Order is null && !inland.Armies.Single().IsMoving, "no inland gathering at a foreign port");
        NavalOperations.SendHome(c, fleet);
        Check(Order(c).Order is null && fleet.OrderLatitude == fleet.HomeLatitude, "an unrelated sailing order is respected");
        fleet.HasOrder = false;
        Check(Order(c).Order is not null, "a stationary ship can collect the group");
        army.Route.Add(3);
        SeaLift.Tick(c);
        Check(!fleet.IsLoaded && c.SeaLifts.Count == 0 && army.Route.Single() == 3, "new marching orders take precedence");
    }

    private static void Battles()
    {
        var c = World();
        var army = c.Armies.Single();
        var fleet = c.Fleets.Single();
        fleet.InAction = true;
        Check(Order(c).Order is null, "a fighting ship is unavailable");
        fleet.InAction = false;
        army.BattleId = 9;
        Check(Order(c).Order is null, "no extraction from combat");
        army.BattleId = -1;
        Check(Order(c).Order is not null, "the next attempt is legal");
        army.BattleId = 10;
        SeaLift.Tick(c);
        Check(c.SeaLifts.Count == 0 && !fleet.IsLoaded && army.BattleId == 10, "a new land battle cancels boarding");
        CapturedShore();
    }

    private static void CapturedShore()
    {
        var c = World();
        Order(c);
        SeaLift.Tick(c);
        var fleet = c.Fleets.Single();
        SailUntil(c, () => NavalOperations.DaysToGo(c, fleet) <= 1);
        Check(fleet.HasOrder && fleet.IsLoaded, "still at sea on the last approach");
        c.Wars.Add(new StrategicWar { Id = 44, AttackerId = Host, DefenderId = Guest });
        c.SetProvinceController(Home, 100);
        Step(c);
        Check(c.ProvinceController[Home] == 100 && fleet.IsLoaded && c.SeaLifts.Count == 0 && c.Battles.Count == 0,
            "losing the arrival shore cannot turn a homecoming into an assault");
    }

    private static void Transfer()
    {
        var c = World();
        var army = c.Armies.Single();
        var ship = c.Fleets.Single();
        c.SetProvinceController(Island, 101);
        Check(Order(c).Order is null, "control alone does not grant use of the shore");
        c.SetProvinceController(Island, 100);
        Check(Order(c).Order is not null, "owner and controller agree");
        c.SetProvinceController(Island, 101);
        SeaLift.Tick(c);
        Check(!ship.IsLoaded && army.ProvinceId == Island && c.SeaLifts.Count == 0, "change of host control stops pickup");
    }

    private static void Domestic()
    {
        var c = World();
        var ship = c.Fleets.Single();
        var army = c.Armies.Single();
        army.NationId = ship.NationId = Host;
        ship.HomeProvinceId = Island;
        ship.HomeLatitude = ship.Latitude;
        ship.HomeLongitude = ship.Longitude;
        var cmd = new SeaLiftCommand { IssuerId = Host, ArmyIds = new[] { army.Id }, TargetProvinceId = 5 };
        cmd.Apply(c);
        Check(cmd.Order is { PickupHostId: null, PortProvinceId: Island }, "ordinary domestic voyage retains its source");
        SeaLift.Tick(c);
        Check(ship.IsLoaded && ship.Mission == FleetMission.Invasion, "ordinary dispatch keeps its previous mission");
        SailUntil(c, () => !ship.IsLoaded);
        Check(army.ProvinceId == 5 && c.SeaLifts.Count == 0, "ordinary island transport still lands");
    }

    private static void Reservations()
    {
        var c = World();
        var army = c.Armies.Single();
        var ship = c.Fleets.Single();
        var second = new Army { Id = army.Id + 1, NationId = Guest, ProvinceId = 2, Divisions = 1 };
        c.Armies.Add(second);
        ship.Hulls *= 2;
        Check(Order(c).Order is null, "never gather a second group from another shore");
        Place(c, second, Island);
        Check(Order(c).Order is not null, "room for the entire party");
        ship.Hulls /= 2;
        SeaLift.Tick(c);
        Check(!ship.IsLoaded && army.ProvinceId == Island && second.ProvinceId == Island, "lost capacity leaves both ashore");
        c = World(waiting: false);
        ship = c.Fleets.Single();
        Check(Order(c).Order is not null, "distant pickup reserved");
        NavalOperations.SendHome(c, ship);
        SeaLift.Tick(c);
        Check(c.SeaLifts.Count == 0 && ship.HasOrder && ship.Mission == FleetMission.Anchored, "a retreat supersedes the rendezvous");
    }

    private static void StaleOrder()
    {
        var c = World();
        var order = new SeaLiftCommand { IssuerId = Guest, ArmyIds = new[] { c.Armies.Single().Id }, TargetProvinceId = Home };
        Check(NetworkCommandCodec.TryEncode(order, out var type, out var payload), "order can be transmitted");
        Check(NetworkCommandCodec.TryDecode(type, payload, out var received), "order can be decoded");
        c.Commands.Enqueue(new MilitaryAccessCommand { IssuerId = Host, TargetId = Guest, Action = MilitaryAccessAction.Revoke });
        c.Commands.Enqueue(received);
        c.Commands.ApplyAll(c);
        Check(c.SeaLifts.Count == 0 && !c.Fleets.Single().HasOrder, "an earlier revocation in the queue prevents a stale departure");
    }

    private static void OldRules()
    {
        var c = World();
        var army = c.Armies.Single();
        var ship = c.Fleets.Single();
        c.Commands.Enqueue(new EmbarkArmiesCommand { IssuerId = Guest, FleetId = ship.Id, ArmyIds = new[] { army.Id } });
        c.Commands.ApplyAll(c);
        Check(army.EmbarkedFleetId == ship.Id && ship.Carried.Single() == army.Id, "manual boarding is unchanged");
        c = World();
        Place(c, c.Armies.Single(), Home);
        Check(Order(c, Island).Order is null && !c.Fleets.Single().HasOrder, "passage alone cannot start a neutral landing");
        c.Wars.Add(new StrategicWar { Id = 42, AttackerId = Guest, DefenderId = Host });
        var invasion = Order(c, Island);
        Check(invasion.Order is { PickupHostId: null, PortProvinceId: Home }, "a lawful assault still leaves an owned port");
    }
}
