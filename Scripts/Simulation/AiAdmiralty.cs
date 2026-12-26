using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    /// <summary>Stores below which a fleet the AI commands turns for home to refill.</summary>
    public float AiFleetReturnSupply { get; set; } = 0.3f;

    /// <summary>Strength below which it turns for home to be repaired.</summary>
    public float AiFleetReturnStrength { get; set; } = 0.45f;

    /// <summary>Cohesion below which it turns for home to recover.</summary>
    public float AiFleetReturnOrganisation { get; set; } = 0.3f;

    /// <summary>What a fleet lying in port has to be back to before the AI sends it out again.</summary>
    public float AiFleetSailSupply { get; set; } = 0.85f;

    public float AiFleetSailOrganisation { get; set; } = 0.8f;

    public float AiFleetSailStrength { get; set; } = 0.6f;

    /// <summary>
    /// How much farther than the nearest enemy beach the AI will sail for a more thinly held
    /// one, as a multiple of the nearest one's distance.
    /// </summary>
    public float AiInvasionBeachSpread { get; set; } = 1.3f;

    /// <summary>
    /// The enemy's navy, against one's own, above which the AI will not put an army to sea.
    /// A convoy sent through a stronger fleet is a convoy sent to the bottom.
    /// </summary>
    public float AiInvasionNavalOdds { get; set; } = 1.5f;
}

/// <summary>
/// What a country that is not being played does with its navy.
///
/// Until now: nothing. Every fleet in the world but the player's sat in its home port for
/// the whole campaign, which made the sea a decoration and made the player's own navy
/// unopposed - blockading, raiding and landing wherever it liked against an opponent who
/// would not put to sea to stop it.
///
/// The reasoning is deliberately shallow, and staggered so the cost is spread. A country at
/// peace keeps its ships at home. A country at war sends them out: to guard its own trade
/// if it is the weaker navy, to take the enemy's if it is the stronger, and to sit on the
/// enemy's coast if it can reach one. A fleet that has spent its stores or taken a beating
/// comes home before it is empty rather than after, and goes out again once it is fit. And
/// a country at war with somebody it cannot walk to loads an army and goes - to the beach
/// that is held most thinly among the near ones, and only when its navy is not the weaker
/// by a distance - because otherwise an island is a country that cannot be fought.
///
/// It is not a naval doctrine. It is enough that the sea is contested, that a blockade is
/// answered, and that an overseas war is a war rather than a stalemate by geography.
/// </summary>
public static partial class AiAdmiralty
{
    private static readonly List<Army> Loadable = new();
    private static readonly Dictionary<int, float> Defenders = new();
    private static readonly List<(int Province, float Distance)> Beaches = new();

    public static void Tick(Campaign campaign)
    {
        foreach (var _ in TickStages(campaign)) { }
    }

    [ThreadStatic] private static Dictionary<(int Nation, int Berth), List<Fleet>> _concentrateGroupsScratch;
    [ThreadStatic] private static Stack<List<Fleet>> _concentratePoolScratch;
    private static readonly ConditionalWeakTable<Campaign, ReviewState> Reviews = new();

    /// <summary>The same daily admiralty pass, yielded between batches of fleets.</summary>
    public static IEnumerable<int> TickStages(Campaign campaign)
    {
        if (!ReviewDay(campaign)) yield break;
        var review = Reviews.GetOrCreateValue(campaign);
        review.ForgetGround();
        var atWarSet = review.NationsAtWar;
        var warRev = campaign.WarRevision;
        FillOpenWarNations(campaign, atWarSet);
        if (campaign.ElapsedDays % 7 == 0) Concentrate(campaign, atWarSet);
        yield return 0;

        var ticked = 0;
        foreach (var fleet in campaign.Fleets)
        {
            if (++ticked % 16 == 0 || Campaign.StageOverdue()) yield return 0;
            if (!DueForOrders(campaign, fleet, out var nation) || !AvailableToSail(campaign, fleet)) continue;
            var war = CurrentWar(campaign, nation, atWarSet, ref warRev);
            if (!NeedsTroops(campaign, fleet, nation, war)) continue;
            foreach (var _ in SummonToPortStages(campaign, fleet, nation)) yield return 0;
        }
    }

    private static bool ReviewDay(Campaign campaign)
    {
        if (!MechanicFeatures.SystemEnabled(campaign, nameof(AiAdmiralty))) return false;
        if (campaign.ProvinceMap is null || campaign.ProvinceController is null) return false;
        return campaign.StepOpensNewDay;
    }

    private static StrategicWar CurrentWar(Campaign campaign, Nation nation, HashSet<int> atWar, ref int revision)
    {
        if (revision != campaign.WarRevision)
        {
            revision = campaign.WarRevision;
            FillOpenWarNations(campaign, atWar);
        }
        return atWar.Contains(nation.Id) ? FindWar(campaign, nation) : null;
    }

    private static bool DueForOrders(Campaign campaign, Fleet fleet, out Nation nation)
    {
        nation = campaign.NationById(fleet.NationId);
        if (fleet.Hulls <= 0 || nation is null) return false;
        if (!Delegation.ComputerRuns(nation, Delegation.Navy)) return false;
        if (SeaLift.Holds(campaign, fleet)) return false;
        return (campaign.ElapsedDays + fleet.Id) % campaign.Defines.AiFleetDecisionInterval == 0;
    }

    private static bool AvailableToSail(Campaign campaign, Fleet fleet)
    {
        // Check the stores even while sailing. Empty ships can return to
        // repair, while embarked formations still need a destination.
        var atSea = !fleet.IsLoaded && fleet.Mission != FleetMission.Anchored;
        if (atSea && Spent(campaign, fleet))
        {
            NavalOperations.SendHome(campaign, fleet);
            return false;
        }
        if (fleet.HasOrder) return false;
        return !fleet.InPort || fleet.IsLoaded || Fit(campaign, fleet);
    }

    // True when the ships have room and the staff should call an army to
    // the quay. A fleet receives one mission on its review day.
    private static bool NeedsTroops(Campaign campaign, Fleet fleet, Nation nation, StrategicWar war)
    {
        if (war is null || campaign.NationById(war.EnemyLeaderOf(nation.Id)) is not { } enemy)
        {
            SendHome(campaign, fleet);
            return false;
        }
        var sides = new NavalConflict(nation, enemy, war);
        if (fleet.IsLoaded)
        {
            LaunchIfPossible(campaign, fleet, sides);
            return false;
        }
        var overseas = Delegation.ComputerRuns(nation, Delegation.Command) &&
                       !WalkedTo(campaign, nation, enemy, war);
        var strength = new SeaPower(AlliedNavy(campaign, nation, war), KnownNavy(campaign, enemy, nation));
        if (!overseas || !CanAttemptInvasion(campaign, fleet, sides, strength))
        {
            Deploy(campaign, fleet, sides, strength);
            return false;
        }
        if (new TransportReview(campaign, fleet, nation, war).TryRelieveAlly()) return false;
        return PrepareLanding(campaign, fleet, sides);
    }

    private readonly record struct NavalConflict(Nation Nation, Nation Enemy, StrategicWar War);
    private readonly record struct SeaPower(float Allied, float Opposing);

    private static bool PrepareLanding(Campaign campaign, Fleet fleet, NavalConflict sides)
    {
        if (fleet.Mission != FleetMission.Anchored)
        {
            // Call up the next wave on the way home. Boarding still requires
            // both parties at the quay on a later decision.
            SendHome(campaign, fleet);
            return fleet.Mission == FleetMission.Anchored && fleet.HasOrder;
        }
        if (!TryLoad(campaign, fleet)) return true;
        LaunchIfPossible(campaign, fleet, sides);
        return false;
    }

    private static void FillOpenWarNations(Campaign campaign, HashSet<int> atWarSet)
    {
        atWarSet.Clear();
        foreach (var w in Warfare.OpenWars(campaign))
        {
            if (w.Ended) continue;
            atWarSet.Add(w.AttackerId);
            atWarSet.Add(w.DefenderId);
            foreach (var p in w.AttackerAllies) atWarSet.Add(p);
            foreach (var p in w.DefenderAllies) atWarSet.Add(p);
        }
    }

    /// <summary>
    /// At war, squadrons lying in the same port sail as one. Fifteen small squadrons each
    /// sent out on its own were fifteen chances to be beaten in detail; an admiralty
    /// concentrates before it gives battle (FleetGroups). Once a week, ports only, never a
    /// convoy or a fleet under orders.
    /// </summary>
    private static void Concentrate(Campaign campaign, HashSet<int> atWarSet)
    {
        var groups = _concentrateGroupsScratch ??= new Dictionary<(int Nation, int Berth), List<Fleet>>();
        var pool = _concentratePoolScratch ??= new Stack<List<Fleet>>();
        RecycleGroups(groups, pool);
        GroupByPort(campaign, groups, pool);
        foreach (var ((nationId, _), fleets) in groups)
        {
            if (fleets.Count < 2 || !atWarSet.Contains(nationId)) continue;
            var nation = campaign.NationById(nationId);
            if (!Delegation.ComputerRuns(nation, Delegation.Navy)) continue;
            if (FindWar(campaign, nation) is null) continue;
            FleetGroups.Merge(campaign, Largest(fleets), fleets);
        }
        RecycleGroups(groups, pool);
    }

    private static void GroupByPort(Campaign campaign, Dictionary<(int Nation, int Berth), List<Fleet>> groups,
        Stack<List<Fleet>> pool)
    {
        foreach (var fleet in campaign.Fleets)
        {
            if (!CanMerge(campaign, fleet)) continue;
            var key = (fleet.NationId, fleet.BerthProvinceId);
            if (!groups.TryGetValue(key, out var list))
                groups[key] = list = pool.Count > 0 ? pool.Pop() : new List<Fleet>(4);
            list.Add(fleet);
        }
    }

    private static bool CanMerge(Campaign campaign, Fleet fleet)
    {
        if (fleet.Hulls <= 0 || !fleet.InPort) return false;
        if (fleet.IsLoaded || fleet.HasOrder) return false;
        return fleet.HullsOrdered <= 0 && !SeaLift.Holds(campaign, fleet);
    }

    private static Fleet Largest(List<Fleet> group)
    {
        var largest = group[0];
        foreach (var next in group)
        {
            if (next.Hulls < largest.Hulls) continue;
            if (next.Hulls == largest.Hulls && next.Id >= largest.Id) continue;
            largest = next;
        }
        return largest;
    }

    private static void RecycleGroups(Dictionary<(int Nation, int Berth), List<Fleet>> groups, Stack<List<Fleet>> pool)
    {
        foreach (var existing in groups.Values)
        {
            existing.Clear();
            pool.Push(existing);
        }
        groups.Clear();
    }

    private static bool Spent(Campaign campaign, Fleet fleet)
    {
        var defines = campaign.Defines;
        return fleet.Supply < defines.AiFleetReturnSupply ||
               fleet.Strength < defines.AiFleetReturnStrength ||
               fleet.Organisation < defines.AiFleetReturnOrganisation;
    }

    private static bool Fit(Campaign campaign, Fleet fleet)
    {
        var defines = campaign.Defines;
        return fleet.Supply >= defines.AiFleetSailSupply &&
               fleet.Organisation >= defines.AiFleetSailOrganisation &&
               fleet.Strength >= defines.AiFleetSailStrength;
    }

    /// <summary>
    /// The war this navy is for.
    ///
    /// Prioritize wars where this country is a primary leader (attacker or defender) over
    /// distant junior coalition wars (so an island nation fighting its neighbour never sends
    /// its fleet across the ocean to Cuba), and prioritize overseas wars that cannot be walked
    /// to over landward wars, breaking ties by closest enemy capital.
    /// </summary>
    private static StrategicWar FindWar(Campaign campaign, Nation nation)
    {
        StrategicWar best = null;
        var priority = new WarPriority(-1, float.MaxValue);
        foreach (var war in Warfare.OpenWars(campaign))
        {
            if (war.Ended || !war.Involves(nation.Id)) continue;
            var enemy = campaign.NationById(war.EnemyLeaderOf(nation.Id));
            if (enemy is null) continue;
            var candidate = Priority(campaign, war, nation, enemy);
            if (!candidate.Outranks(priority)) continue;
            priority = candidate;
            best = war;
        }
        return best;
    }

    private readonly record struct WarPriority(int Tier, float Distance)
    {
        internal bool Outranks(WarPriority other) =>
            Tier == other.Tier ? Distance < other.Distance : Tier > other.Tier;
    }

    private static WarPriority Priority(Campaign campaign, StrategicWar war, Nation nation, Nation enemy)
    {
        bool leading = war.AttackerId == nation.Id || war.DefenderId == nation.Id;
        int tier = leading ? 2 : 0;
        if (!WalkedTo(campaign, nation, enemy, war)) tier++;
        float distance = NavalOperations.Distance(nation.CapitalLatitude, nation.CapitalLongitude,
            enemy.CapitalLatitude, enemy.CapitalLongitude);
        return new WarPriority(tier, distance);
    }

    private static void SendHome(Campaign campaign, Fleet fleet)
    {
        if (fleet.Mission == FleetMission.Anchored) return;
        new SetFleetOrderCommand
        {
            IssuerId = fleet.NationId, FleetId = fleet.Id, Mission = FleetMission.Anchored
        }.Apply(campaign);
    }

    /// <summary>Our navy plus co-belligerent allied fleets fighting on our side of this war.</summary>
    private static float AlliedNavy(Campaign campaign, Nation nation, StrategicWar war)
    {
        var friendly = 0f;
        foreach (var other in campaign.Fleets)
        {
            if (other.Hulls <= 0) continue;
            if (other.NationId == nation.Id) friendly += other.Presence;
            else if (WarCoalition.SameSide(war, other.NationId, nation.Id)) friendly += other.Presence;
        }
        return friendly;
    }

    /// <summary>
    /// Whether this fleet's side has enough sea control (globally with co-belligerents, or locally
    /// across a narrow strait) to embark and sail an amphibious assault or bridgehead reinforcement.
    /// </summary>
    private static bool CanAttemptInvasion(Campaign campaign, Fleet fleet, NavalConflict sides, SeaPower strength)
    {
        var d = campaign.Defines;
        if (strength.Opposing <= strength.Allied * d.AiInvasionNavalOdds) return true;
        float range = MathF.Max(1f, d.AiNarrowStraitInvasionDegrees);
        if (CrossingDistance(campaign, fleet, sides) > range) return false;
        var local = NearbyOpposition(campaign, fleet, sides, range + 4f);
        return local <= strength.Allied * MathF.Max(d.AiInvasionNavalOdds, d.AiNarrowStraitInvasionOdds);
    }

    // A crossing starts at the home quay, regardless of today's patrol.
    private static float CrossingDistance(Campaign campaign, Fleet fleet, NavalConflict sides)
    {
        CollectBeaches(campaign, fleet, sides.Enemy);
        var nearest = float.MaxValue;
        foreach (var beach in Beaches)
        {
            if (!SeaLanes.TryHarbourPoint(campaign.ProvinceMap, beach.Province, out var lat, out var lon)) continue;
            var distance = NavalOperations.Distance(fleet.HomeLatitude, fleet.HomeLongitude, lat, lon);
            if (distance < nearest) nearest = distance;
        }
        int port = new TransportReview(campaign, fleet, sides.Nation, sides.War).ChooseBridgehead().Port;
        if (port <= 0 || !SeaLanes.TryHarbourPoint(campaign.ProvinceMap, port, out var y, out var x))
            return nearest;
        return MathF.Min(nearest, NavalOperations.Distance(fleet.HomeLatitude, fleet.HomeLongitude, y, x));
    }

    private static float NearbyOpposition(Campaign campaign, Fleet fleet, NavalConflict sides, float range)
    {
        float total = 0f;
        foreach (var other in campaign.Fleets)
        {
            if (other.Hulls <= 0 || other.InPort) continue;
            if (other.NationId != sides.Enemy.Id && !CampaignDiplomacy.AtWar(campaign, other.NationId, sides.Nation.Id)) continue;
            if (NavalOperations.Distance(fleet.HomeLatitude, fleet.HomeLongitude, other.Latitude, other.Longitude) <= range)
                total += other.Presence;
        }
        return total;
    }

    /// <summary>
    /// The navy on the other side: the enemy's and that of everyone fighting beside it.
    ///
    /// Counted from the fleets themselves. It used to be guessed from how many regions the
    /// enemy held, which made a landlocked giant a naval power and an island nation with a
    /// fleet of two hundred a nuisance; navies are the one arm of a country everyone can
    /// count from a reference book.
    /// </summary>
    private static float KnownNavy(Campaign campaign, Nation enemy, Nation nation)
    {
        var theirs = 0f;
        foreach (var other in campaign.Fleets)
        {
            if (other.Hulls <= 0) continue;
            if (other.NationId == enemy.Id) theirs += other.Presence;
            else if (other.NationId != nation.Id && CampaignDiplomacy.AtWar(campaign, other.NationId, nation.Id))
                theirs += other.Presence;
        }
        return theirs;
    }

    /// <summary>
    /// Put to sea, and at what. The weaker navy guards what it has; the stronger one goes
    /// after what the enemy has. Both are the obvious move, which is the point - an AI that
    /// does the obvious thing is one a player can plan against.
    /// </summary>
    private static void Deploy(Campaign campaign, Fleet fleet, NavalConflict sides, SeaPower strength)
    {
        var (mine, theirs) = strength;

        var mission = mine >= theirs * campaign.Defines.AiFleetOffensiveRatio
            ? FleetMission.Blockade
            : mine >= theirs
                ? FleetMission.Raid
                : FleetMission.Escort;

        // Both offensive missions are fought off the enemy's coast: a blockade sits on it,
        // and a raider hunts the shipping that runs to it. A fleet that cannot reach any of
        // it guards its own instead.
        if (mission != FleetMission.Escort && SendOffshore(campaign, fleet, sides.Enemy, mission)) return;
        // An escort belongs near its own trade, even after a distant patrol.
        if (NavalOperations.Distance(fleet.Latitude, fleet.Longitude, fleet.HomeLatitude, fleet.HomeLongitude) >
            campaign.Defines.FleetBerthRangeDegrees &&
            NavalOperations.SendTo(campaign, fleet, fleet.HomeLatitude, fleet.HomeLongitude))
        {
            fleet.Mission = FleetMission.Escort;
            return;
        }
        if (fleet.Mission == FleetMission.Escort) return;
        new SetFleetOrderCommand { IssuerId = sides.Nation.Id, FleetId = fleet.Id, Mission = FleetMission.Escort }.Apply(campaign);
    }

    private static bool SendOffshore(Campaign campaign, Fleet fleet, Nation enemy, FleetMission mission)
    {
        foreach (var coast in EnemyCoasts(campaign, fleet, enemy, 3))
        {
            if (!SeaLanes.TryHarbourPoint(campaign.ProvinceMap, coast, out var latitude, out var longitude)) continue;
            if (!NavalOperations.SendTo(campaign, fleet, latitude, longitude)) continue;
            fleet.Mission = mission;
            fleet.TargetProvinceId = -1;
            return true;
        }
        return false;
    }

    private static int WaveLimit(Campaign campaign, float capacity) =>
        Math.Clamp(Math.Max(campaign.Defines.AiInvasionMaxFormations, (int)MathF.Floor(capacity)), 1, 6);

    /// <summary>Take aboard whatever is standing at the fleet's own port, marines first.</summary>
    private static bool TryLoad(Campaign campaign, Fleet fleet)
    {
        var capacity = NavalInvasion.Capacity(campaign, fleet);
        var limit = WaveLimit(campaign, capacity);
        CollectAtPort(campaign, fleet);
        if (Loadable.Count == 0) return false;

        // Embark amphibious-trained marines and fresh offensive divisions first.
        Loadable.Sort(CompareForBoarding);

        var embarked = 0;
        var loadedDivisions = NavalInvasion.CarriedDivisions(campaign, fleet);
        foreach (var army in Loadable)
        {
            if (embarked >= limit) break;
            if (loadedDivisions + army.Divisions > capacity + 0.001f) continue;
            NavalInvasion.Embark(campaign, fleet, army);
            loadedDivisions += army.Divisions;
            embarked++;
        }
        return embarked > 0;
    }

    private static void CollectAtPort(Campaign campaign, Fleet fleet)
    {
        Loadable.Clear();
        foreach (var army in campaign.Armies)
            if (CanBoardAtPort(campaign, fleet, army)) Loadable.Add(army);
    }

    private static int CompareForBoarding(Army left, Army right)
    {
        float a = UnitTypeCatalog.Get(left.TemplateId).Amphibious;
        float b = UnitTypeCatalog.Get(right.TemplateId).Amphibious;
        int cmp = b.CompareTo(a);
        if (cmp != 0) return cmp;
        cmp = (right.Organisation * right.Strength).CompareTo(left.Organisation * left.Strength);
        return cmp != 0 ? cmp : left.Id.CompareTo(right.Id);
    }

    private readonly record struct Candidate(Army Army, float Amphibious, float Distance)
    {
        internal static int Compare(Candidate left, Candidate right)
        {
            int cmp = right.Amphibious.CompareTo(left.Amphibious);
            if (cmp != 0) return cmp;
            cmp = left.Distance.CompareTo(right.Distance);
            return cmp != 0 ? cmp : left.Army.Id.CompareTo(right.Army.Id);
        }
    }

    /// <summary>
    /// March up to a wave's worth of idle / non-front formations (preferring marines) to the
    /// fleet's port, while always keeping a home garrison behind if few divisions remain.
    /// </summary>
    internal static IEnumerable<int> SummonToPortStages(Campaign campaign, Fleet fleet, Nation nation)
    {
        var port = fleet.InPort ? fleet.BerthProvinceId : fleet.HomeProvinceId;
        if (!CanSummon(campaign, nation, port)) yield break;
        var candidates = new List<Candidate>();
        var (free, room, pending) = Assemble(campaign, fleet, nation, candidates);
        if (free <= 0 || candidates.Count == 0) yield break;
        var reach = new PortAccess(campaign, port, nation);
        foreach (var _ in PruneUnreachableFromPortStages(reach, candidates)) yield return 0;
        int maxSummon = SummonLimit(candidates.Count, free, pending);
        if (maxSummon <= 0) yield break;
        candidates.Sort(Candidate.Compare);
        for (var i = 0; maxSummon > 0 && i < candidates.Count; i++)
        {
            if (Campaign.StageOverdue()) yield return 0;
            var army = candidates[i].Army;
            if (army.Divisions > room + 0.001f) continue;
            var march = new MoveArmyCommand
            {
                IssuerId = nation.Id, ArmyId = army.Id, TargetProvinceId = port
            };
            march.Apply(campaign);
            if (march.Result != ArmyMoveResult.Issued) continue;
            room -= army.Divisions;
            maxSummon--;
        }
    }

    // Leave two behind where possible. A small force can still send one
    // formation if there is no other wave on its way.
    private static int SummonLimit(int available, int free, bool pending)
    {
        if (available == 0) return 0;
        if (available <= 2 && pending) return 0;
        return Math.Min(free, Math.Max(1, available - 2));
    }

    private static bool CanSummon(Campaign campaign, Nation nation, int port)
    {
        if (campaign.ProvinceMap is not { } map) return false;
        if (port <= 0 || port > map.ProvinceCount) return false;
        return campaign.ProvinceController[port] == nation.MapIndex && Delegation.ComputerRuns(nation, Delegation.Command);
    }

    private readonly struct PortAccess
    {
        internal readonly ProvinceTopology Map;
        internal readonly int Port;
        private readonly ushort[] controllers;
        private readonly ushort owner;

        internal PortAccess(Campaign campaign, int port, Nation nation)
        {
            Map = campaign.ProvinceMap;
            Port = port;
            controllers = campaign.ProvinceController;
            owner = (ushort)nation.MapIndex;
        }

        internal bool OnLand(int province) => controllers[province] == owner && !Map.IsWater(province);
        internal bool HasMap(int size) => Port < size && controllers is not null && controllers.Length >= size;
    }

    // One traversal from port answers every candidate. A move command
    // still checks its own route before we count the formation in the wave.
    private const byte AwaitingPort = 1;
    private const byte ReachedPort = 2;

    private static int MarkOrigins(PortAccess coast, List<Candidate> candidates, byte[] marks)
    {
        int count = 0;
        int length = coast.Map.Neighbors.Length;
        foreach (var candidate in candidates)
        {
            int p = candidate.Army.ProvinceId;
            if ((uint)p >= (uint)length || marks[p] != 0) continue;
            if (!coast.OnLand(p)) continue;
            marks[p] = AwaitingPort;
            count++;
        }
        return count;
    }

    private static int ExtendPortRoute(PortAccess coast, int from, byte[] marks, Queue<int> frontier)
    {
        int found = 0;
        foreach (int next in coast.Map.Neighbors[from])
        {
            byte prior = marks[next];
            if (prior == ReachedPort || !coast.OnLand(next)) continue;
            marks[next] = ReachedPort;
            if (prior == AwaitingPort) found++;
            frontier.Enqueue(next);
        }
        return found;
    }

    private static IEnumerable<int> PruneUnreachableFromPortStages(PortAccess coast, List<Candidate> candidates)
    {
        if (!candidates.Exists(candidate => candidate.Army.ProvinceId != coast.Port)) yield break;
        int size = coast.Map.Neighbors.Length;
        if (!coast.HasMap(size) || !coast.OnLand(coast.Port))
        {
            candidates.RemoveAll(candidate => candidate.Army.ProvinceId != coast.Port);
            yield break;
        }

        var marks = ArrayPool<byte>.Shared.Rent(size);
        try
        {
            Array.Clear(marks, 0, size);
            marks[coast.Port] = ReachedPort;
            int remaining = MarkOrigins(coast, candidates, marks);
            var frontier = new Queue<int>();
            frontier.Enqueue(coast.Port);
            int visited = 0;
            while (remaining > 0 && frontier.TryDequeue(out var province))
            {
                remaining -= ExtendPortRoute(coast, province, marks, frontier);
                if ((++visited & 255) == 0 && Campaign.StageOverdue()) yield return 0;
            }
            candidates.RemoveAll(candidate => (uint)candidate.Army.ProvinceId >= (uint)size ||
                marks[candidate.Army.ProvinceId] != ReachedPort);
        }
        finally { ArrayPool<byte>.Shared.Return(marks); }
    }

    /// <summary>
    /// Whether this war is fought on foot: whether the country's capital can walk to its own
    /// posts on the front. Sharing a border with the enemy somewhere is not the same thing -
    /// America borders Cuba at Guantanamo, and the rest of its army cannot walk there.
    /// A capital that is not in its own hands says nothing, and nor does a war whose fronts have
    /// not been drawn yet - its first day - so then the border is asked.
    /// </summary>
    private static bool WalkedTo(Campaign campaign, Nation nation, Nation enemy, StrategicWar war)
    {
        var capital = nation.CapitalProvinceId;
        bool hasCapital = capital > 0 && capital < campaign.ProvinceController.Length &&
                          campaign.ProvinceController[capital] == nation.MapIndex;
        bool hasFront = war.AttackerFront.Count > 0 || war.DefenderFront.Count > 0;
        if (!hasCapital || !hasFront)
            return CampaignDiplomacy.SharesLandBorder(campaign, nation.MapIndex, enemy.MapIndex);
        return WalksToFront(campaign, nation, war.Id).Contains(capital);
    }

    private static HashSet<int> WalksToFront(Campaign campaign, Nation nation, int warId) =>
        Reviews.GetOrCreateValue(campaign).Reached(campaign, nation, warId);

    // The review yields between fleets. Another world can use the same
    // thread and the same nation and war ids before this review resumes.
    private sealed class ReviewState
    {
        internal readonly HashSet<int> NationsAtWar = new();
        private readonly Dictionary<(int Nation, int War), HashSet<int>> Walkable = new();
        private readonly Stack<HashSet<int>> SpareGround = new();
        private readonly Queue<int> Flood = new();

        internal void ForgetGround()
        {
            foreach (var reached in Walkable.Values)
            {
                reached.Clear();
                SpareGround.Push(reached);
            }
            Walkable.Clear();
        }

        /// <summary>
        /// The ground from which a country's divisions can walk to its own posts on one war's front:
        /// flooded out from the posts over what it holds, which is the ground its routes may cross.
        /// Once per country and war per pass, rather than a route search for every division asked.
        /// </summary>
        internal HashSet<int> Reached(Campaign campaign, Nation nation, int warId)
        {
            if (Walkable.TryGetValue((nation.Id, warId), out var reached)) return reached;
            Walkable[(nation.Id, warId)] = reached = SpareGround.Count > 0 ? SpareGround.Pop() : new HashSet<int>();
            var topology = campaign.ProvinceMap;
            var control = campaign.ProvinceController;
            if (topology is null || control is null) return reached;
            var war = ActiveWar(campaign, warId);
            if (war is null) return reached;
            var own = (ushort)nation.MapIndex;
            Flood.Clear();
            foreach (var post in war.FriendlyFront(nation.Id))
                if (control[post] == own && reached.Add(post)) Flood.Enqueue(post);
            ExpandFromFront(topology, control, own, reached);
            return reached;
        }

        private static StrategicWar ActiveWar(Campaign campaign, int warId)
        {
            foreach (var candidate in Warfare.OpenWars(campaign))
                if (!candidate.Ended && candidate.Id == warId) return candidate;
            return null;
        }

        private void ExpandFromFront(ProvinceTopology topology, ushort[] control, ushort own, HashSet<int> reached)
        {
            while (Flood.TryDequeue(out int province))
                foreach (var next in topology.Neighbors[province])
                    if (control[next] == own && reached.Add(next)) Flood.Enqueue(next);
        }
    }

    private static void LaunchIfPossible(Campaign campaign, Fleet fleet, NavalConflict sides)
    {
        var (nation, enemy, war) = sides;
        // Reinforce a viable foothold, or choose another landing if it
        // cannot accommodate this wave.
        var (bridgehead, wouldCrowd) = new TransportReview(campaign, fleet, nation, war).ChooseBridgehead();
        var beach = bridgehead > 0 && !wouldCrowd ? bridgehead : BestBeach(campaign, fleet, enemy);
        // The extra wave can still land in the friendly port if there is
        // no other enemy shore in range. Do not send it straight home.
        if (beach <= 0) beach = bridgehead;
        if (beach > 0)
        {
            var launch = new LaunchInvasionCommand { IssuerId = nation.Id, FleetId = fleet.Id, ProvinceId = beach };
            launch.Apply(campaign);
            if (launch.Refusal.Length == 0) return;
        }

        // Nowhere to put them. Better ashore at home than at sea forever - and ashore where
        // the fleet is, which is home only when the fleet is.
        if (fleet.InPort) NavalInvasion.Disembark(campaign, fleet, fleet.BerthProvinceId);
        else NavalOperations.SendHome(campaign, fleet);
    }

    /// <summary>
    /// The enemy's coasts the fleet can reach, nearest first. Nearest rather than best on
    /// purpose: an AI that picks the weakest beach in the world is an AI that sails past
    /// three continents to reach it, and this map is the whole planet.
    /// </summary>
    private static IEnumerable<int> EnemyCoasts(Campaign campaign, Fleet fleet, Nation enemy, int count)
    {
        CollectBeaches(campaign, fleet, enemy);
        for (var index = 0; index < Beaches.Count && index < count; index++) yield return Beaches[index].Province;
    }

    private static bool HarbourDistance(Fleet fleet, ProvinceTopology map, int province, out float distance)
    {
        distance = 0f;
        if (!SeaLanes.TryHarbourPoint(map, province, out var lat, out var lon)) return false;
        distance = NavalOperations.Distance(fleet.Latitude, fleet.Longitude, lat, lon);
        return true;
    }

    private static void CollectBeaches(Campaign campaign, Fleet fleet, Nation enemy)
    {
        Beaches.Clear();
        var topology = campaign.ProvinceMap;
        if (topology is null) return;
        var basin = SeaLanes.BasinAt(topology, fleet.Latitude, fleet.Longitude);
        var search = campaign.Defines.AiInvasionSearchDegrees;
        foreach (var province in SeaLanes.CoastalProvinces(topology))
        {
            if (campaign.ProvinceController[province] != (ushort)enemy.MapIndex) continue;
            if (basin >= 0 && SeaLanes.HarbourBasin(topology, province) != basin) continue;
            if (!HarbourDistance(fleet, topology, province, out float distance)) continue;
            if (distance >= search) continue;
            Beaches.Add((province, distance));
        }
        Beaches.Sort(CompareDistance);
    }

    private static int CompareDistance((int Province, float Distance) left, (int Province, float Distance) right) =>
        left.Distance != right.Distance ? left.Distance.CompareTo(right.Distance) : left.Province.CompareTo(right.Province);

    /// <summary>
    /// Where to land: among the beaches not much farther than the nearest, the one the enemy
    /// holds most thinly - counting what stands on it and half of what stands next to it,
    /// because a beachhead is attacked from inland the day after it is taken.
    /// </summary>
    private static int BestBeach(Campaign campaign, Fleet fleet, Nation enemy)
    {
        CollectBeaches(campaign, fleet, enemy);
        if (Beaches.Count == 0) return -1;

        CountDefenders(campaign, fleet, enemy);
        var topology = campaign.ProvinceMap;
        var reach = Beaches[0].Distance * campaign.Defines.AiInvasionBeachSpread + 3f;
        var best = -1;
        var bestDefence = float.MaxValue;
        var bestDistance = float.MaxValue;
        foreach (var (province, distance) in Beaches)
        {
            if (distance > reach) break;
            var defence = BeachDefence(topology, province);
            if (defence > bestDefence + 0.001f) continue;
            if (MathF.Abs(defence - bestDefence) <= 0.001f && distance >= bestDistance) continue;
            bestDefence = defence;
            bestDistance = distance;
            best = province;
        }
        return best;
    }

    private static void CountDefenders(Campaign campaign, Fleet fleet, Nation enemy)
    {
        Defenders.Clear();
        foreach (var army in campaign.Armies)
        {
            if (army.ProvinceId <= 0 || army.EmbarkedFleetId >= 0) continue;
            if (army.NationId != enemy.Id && !CampaignDiplomacy.AtWar(campaign, army.NationId, fleet.NationId)) continue;
            Defenders[army.ProvinceId] = Defenders.GetValueOrDefault(army.ProvinceId) + army.Divisions * army.Strength;
        }
    }

    private static float BeachDefence(ProvinceTopology topology, int province)
    {
        float defence = Defenders.GetValueOrDefault(province);
        foreach (var next in topology.Neighbors[province]) defence += Defenders.GetValueOrDefault(next) * 0.5f;
        return defence;
    }
}
