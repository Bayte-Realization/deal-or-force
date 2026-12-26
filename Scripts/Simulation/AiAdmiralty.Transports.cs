using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

public static partial class AiAdmiralty
{
    // Marines and regulars without an existing route may answer a call to
    // embark. A drawn line or a direct order still belongs to its commander.
    private static bool AvailableForTransport(Campaign campaign, Army army) =>
        army.TemplateId != MilitiaCore.TemplateId && army.FrontLineId < 0 && SeaLift.Of(campaign, army) is null;

    private static bool Uncommitted(Army army) =>
        !army.DirectOrder && army.Route.Count == 0 && army.PlannedRoute.Count == 0;

    private static bool CanBoardAtPort(Campaign campaign, Fleet fleet, Army army)
    {
        if (army.NationId != fleet.NationId || army.EmbarkedFleetId >= 0) return false;
        if (!Uncommitted(army) || !AvailableForTransport(campaign, army)) return false;
        return NavalInvasion.CanEmbark(campaign, fleet, army, out _);
    }

    private static bool AlreadyCalled(Army army, int port)
    {
        if (army.ProvinceId == port && Uncommitted(army)) return true;
        return army.Route.Count > 0 && army.OrderProvinceId == port && army.Route[^1] == port;
    }

    private static bool HasLandDuty(Campaign campaign, Nation nation, Army army) =>
        army.OrderKind is ArmyOrder.AdvanceFront or ArmyOrder.Spearhead or ArmyOrder.DefendFront &&
        WalksToFront(campaign, nation, army.AssignedWarId).Contains(army.ProvinceId);

    private static bool EligibleToGather(Campaign campaign, Army army, int nation, float room)
    {
        if (army.NationId != nation || army.ProvinceId <= 0) return false;
        if (army.InBattle || army.EmbarkedFleetId >= 0) return false;
        if (army.Divisions <= 0 || army.Divisions > room + 0.001f) return false;
        return AvailableForTransport(campaign, army);
    }

    // A formation already marching to the port occupies a place in this
    // wave. Count it before ordering any further marches.
    private static (int Free, float Room, bool Pending) Assemble(Campaign campaign, Fleet fleet, Nation nation,
        List<Candidate> candidates)
    {
        var room = NavalInvasion.Capacity(campaign, fleet) - NavalInvasion.CarriedDivisions(campaign, fleet);
        if (room <= 0f) return default;
        var capacity = Math.Clamp((int)MathF.Floor(room), 1, 4);
        var port = fleet.InPort ? fleet.BerthProvinceId : fleet.HomeProvinceId;
        int called = 0;
        foreach (var army in campaign.Armies)
        {
            if (!EligibleToGather(campaign, army, nation.Id, room)) continue;
            if (AlreadyCalled(army, port))
            {
                room -= army.Divisions;
                if (++called >= capacity || room <= 0f) return default;
                continue;
            }
            if (!Uncommitted(army) || HasLandDuty(campaign, nation, army)) continue;
            candidates.Add(CandidateAt(campaign, fleet, army));
        }
        return (capacity - called, room, called > 0);
    }

    private static Candidate CandidateAt(Campaign campaign, Fleet fleet, Army army)
    {
        var centre = campaign.ProvinceMap.CenterOf(army.ProvinceId);
        float distance = NavalOperations.Distance(fleet.HomeLatitude, fleet.HomeLongitude,
            centre.Latitude, centre.Longitude);
        return new Candidate(army, UnitTypeCatalog.Get(army.TemplateId).Amphibious, distance);
    }

    private static bool WaitingReserve(Campaign campaign, StrategicWar war, Army army)
    {
        if (army.AssignedWarId != war.Id || army.OrderKind != ArmyOrder.ReserveFront) return false;
        if (army.FrontLineId >= 0 || army.IsMoving) return false;
        if (army.DirectOrder || army.SupportOnly) return false;
        return army.ReadyDay <= campaign.ElapsedDays;
    }

    // A single fleet in a specific conflict can reinforce an occupied port
    // or serve a friendly overseas post. No campaign state survives the review.
    private readonly struct TransportReview
    {
        private readonly Campaign campaign;
        private readonly Fleet fleet;
        private readonly Nation nation;
        private readonly StrategicWar war;

        internal TransportReview(Campaign campaign, Fleet fleet, Nation nation, StrategicWar war)
        {
            this.campaign = campaign;
            this.fleet = fleet;
            this.nation = nation;
            this.war = war;
        }

        internal (int Port, bool Crowded) ChooseBridgehead()
        {
            if (campaign.ProvinceMap is null || campaign.ProvinceController is null) return (-1, false);
            var reached = WalksToFront(campaign, nation, war.Id);
            var (occupied, post) = OccupiedPosts(reached);
            if (occupied == 0) return (-1, false);
            if (occupied > 2) return (Nearest(reached), false);

            var load = CountForces(reached, post);
            const int crowdedPocket = 8;
            if (load.Here >= crowdedPocket) return (-1, false);
            int total = load.Here + fleet.Carried.Count + Inbound(reached);
            bool singleQuietPost = occupied == 1 && load.Waiting && !load.Fighting;
            bool crowded = total >= crowdedPocket || (singleQuietPost && BlocksReserves(post, total));
            return (Nearest(reached), crowded);
        }

        private (int Count, int Post) OccupiedPosts(HashSet<int> reached)
        {
            int occupied = 0, post = -1;
            foreach (int p in reached)
            {
                if (!Occupied(p)) continue;
                occupied++;
                post = p;
                if (occupied > 2) break;
            }
            return (occupied, post);
        }

        private bool Occupied(int p) =>
            p > 0 && p < campaign.ProvinceController.Length &&
            campaign.ProvinceController[p] == (ushort)nation.MapIndex &&
            campaign.ProvinceMap.ProvinceToNation[p] != (ushort)nation.MapIndex;

        private (int Here, bool Waiting, bool Fighting) CountForces(HashSet<int> reached, int post)
        {
            int here = 0;
            bool waiting = false, fighting = false;
            foreach (var army in campaign.Armies)
            {
                if (army.NationId != nation.Id || army.EmbarkedFleetId >= 0) continue;
                if (army.ProvinceId <= 0 || !reached.Contains(army.ProvinceId)) continue;
                here++;
                if (army.ProvinceId != post) continue;
                fighting |= army.InBattle;
                waiting |= WaitingReserve(campaign, war, army);
            }
            return (here, waiting, fighting);
        }

        private int Inbound(HashSet<int> reached)
        {
            int passengers = 0;
            foreach (var other in campaign.Fleets)
            {
                if (other == fleet || other.NationId != nation.Id) continue;
                if (!EnRoute(other, reached)) continue;
                passengers += other.Carried.Count;
            }
            return passengers;
        }

        private static bool EnRoute(Fleet other, HashSet<int> reached)
        {
            if (other.Mission != FleetMission.Invasion || !other.HasOrder) return false;
            return other.IsLoaded && reached.Contains(other.TargetProvinceId);
        }

        private bool BlocksReserves(int post, int total)
        {
            if (!fleet.IsLoaded || total <= WaveLimit(campaign, NavalInvasion.Capacity(campaign, fleet))) return false;
            foreach (var next in campaign.ProvinceMap.Neighbors[post])
                if (WarCoalition.CanHoldFrontPost(campaign, nation, next)) return false;
            return true;
        }

        private int Nearest(HashSet<int> reached)
        {
            var map = campaign.ProvinceMap;
            var basin = SeaLanes.BasinAt(map, fleet.Latitude, fleet.Longitude);
            var range = campaign.Defines.AiInvasionSearchDegrees;
            int best = -1;
            foreach (var province in SeaLanes.CoastalProvinces(map))
            {
                if (!Occupied(province) || !reached.Contains(province)) continue;
                if (basin >= 0 && SeaLanes.HarbourBasin(map, province) != basin) continue;
                if (!HarbourDistance(fleet, map, province, out float distance)) continue;
                if (distance >= range) continue;
                range = distance;
                best = province;
            }
            return best;
        }

        // Honour overseas defensive orders through the ordinary sea lift.
        internal bool TryRelieveAlly()
        {
            if (war.BelligerentCount <= 2) return false;
            var capacity = NavalInvasion.Capacity(campaign, fleet);
            var front = war.FriendlyFront(nation.Id);
            if (capacity <= 0f || front.Count == 0) return false;
            var waiting = WaitingGroups(capacity);
            if (waiting is null) return false;
            foreach (var group in waiting.Values.OrderByDescending(g => g.Count)
                         .ThenBy(g => g[0].OrderProvinceId).ThenBy(g => g[0].ProvinceId))
                if (TrySendGroup(group, capacity)) return true;
            return false;
        }

        private Dictionary<(int Origin, int Post), List<Army>> WaitingGroups(float capacity)
        {
            Dictionary<(int, int), List<Army>> waiting = null;
            foreach (var army in campaign.Armies)
            {
                if (!NeedsRelief(army, capacity)) continue;
                if (!AlliedPost(army.ProvinceId, army.OrderProvinceId)) continue;
                waiting ??= new();
                var key = (army.ProvinceId, army.OrderProvinceId);
                if (!waiting.TryGetValue(key, out var group)) waiting[key] = group = new();
                group.Add(army);
            }
            return waiting;
        }

        private bool NeedsRelief(Army army, float capacity)
        {
            if (army.NationId != nation.Id || army.AssignedWarId != war.Id) return false;
            if (army.OrderKind != ArmyOrder.DefendFront || army.OrderProvinceId <= 0) return false;
            if (army.ProvinceId <= 0 || army.Divisions <= 0) return false;
            if (army.Divisions > capacity + 0.001f) return false;
            return FreeRegular(army);
        }

        private bool FreeRegular(Army army)
        {
            if (army.EmbarkedFleetId >= 0 || army.InBattle) return false;
            if (army.SupportOnly || army.ReadyDay > campaign.ElapsedDays) return false;
            return Uncommitted(army) && AvailableForTransport(campaign, army);
        }

        private bool AlliedPost(int from, int target)
        {
            var control = campaign.ProvinceController;
            if ((uint)from >= (uint)control.Length || (uint)target >= (uint)control.Length) return false;
            if (control[from] != nation.MapIndex || campaign.ProvinceMap.ProvinceToNation[from] != nation.MapIndex) return false;
            if (!war.FriendlyFront(nation.Id).Contains(target) || control[target] == nation.MapIndex) return false;
            var host = NavalOperations.HolderOf(campaign, target);
            return host is not null && WarCoalition.SameSide(war, nation.Id, host.Id) &&
                   WarCoalition.CanHoldFrontPost(campaign, nation, target);
        }

        private bool TrySendGroup(List<Army> group, float capacity)
        {
            group.Sort(static (a, b) => a.Id.CompareTo(b.Id));
            var first = group[0];
            int seats = Math.Min(SpareAtOrigin(first.ProvinceId), WaveLimit(campaign, capacity));
            if (seats <= 0 || !NeedsShip(first)) return false;
            var (passengers, divisions) = Passengers(group, seats, capacity);
            if (passengers.Count == 0 || !Reachable(first, divisions)) return false;
            var order = new SeaLiftCommand
            {
                IssuerId = nation.Id, ArmyIds = passengers, TargetProvinceId = first.OrderProvinceId
            };
            order.Apply(campaign);
            return order.Order is not null;
        }

        private static (List<int> Ids, float Divisions) Passengers(List<Army> group, int seats, float capacity)
        {
            var passengers = new List<int>(seats);
            float divisions = 0f;
            foreach (var army in group)
            {
                if (divisions + army.Divisions > capacity + 0.001f) continue;
                divisions += army.Divisions;
                passengers.Add(army.Id);
                if (passengers.Count == seats) break;
            }
            return (passengers, divisions);
        }

        private int SpareAtOrigin(int origin)
        {
            int free = 0;
            foreach (var army in campaign.Armies)
            {
                if (army.NationId != nation.Id || army.ProvinceId != origin) continue;
                if (FreeRegular(army)) free++;
            }
            return Math.Max(0, free - 2);
        }

        private bool NeedsShip(Army lead) =>
            MilitaryAccess.Route(campaign, nation.Id, lead.ProvinceId, lead.OrderProvinceId,
                campaign.ProvinceController).Length == 0;

        private bool Reachable(Army lead, float cargo)
        {
            int post = lead.OrderProvinceId;
            int landing = SeaLift.LandingFor(campaign, nation.Id, post, SeaLift.Walkable(campaign, nation.Id));
            if (landing <= 0 || !NavalOperations.FriendlyPort(campaign, nation.Id, landing)) return false;
            if (!WarCoalition.CanHoldFrontPost(campaign, nation, landing) || !WithinRange(landing)) return false;
            if (landing != post && MilitaryAccess.Route(campaign, nation.Id, landing, post,
                    campaign.ProvinceController).Length == 0) return false;
            int port = SeaLift.PortFor(campaign, nation, lead, landing);
            return port > 0 && SeaLift.FleetFor(campaign, nation, port, cargo, out _) == fleet;
        }

        private bool WithinRange(int landing)
        {
            if (!SeaLanes.TryHarbourPoint(campaign.ProvinceMap, landing, out var lat, out var lon)) return false;
            float distance = NavalOperations.Distance(fleet.HomeLatitude, fleet.HomeLongitude, lat, lon);
            return distance < campaign.Defines.AiInvasionSearchDegrees;
        }
    }
}
