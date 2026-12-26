using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using DealOrForce.Simulation.Kernels;

namespace DealOrForce.Simulation;

public static partial class AiStatecraft
{
    private sealed class DiplomaticLodState
    {
        public readonly object Sync = new();
        public DiplomaticLodSnapshot Snapshot;
        public (int Day, int Nations) PowersAt;
        public (int Revision, int Wars) WarsAt;
        public (int Day, int Ownership, int Nations) SphereAt;
        public DefenceVersion Defence;
        public CoastVersion Coast;
        public HashSet<int> GreatPowers;
        public HashSet<int> NationsAtWar;
        public HashSet<long> DefencePartners;
        public HashSet<int> PlayerSphere;
        public ProvinceTopology SeaMap;
        public float SeaThreshold = -1f;
        public SeaZonePairs SeaZoneNeighbors;
        public readonly NativeOpinionSeaZones Zones = new();
        public StaticSeaGraph PrevSeaGraph;
        public int[] PrevHarbourNationIds;
        public int[] CurHarbourNationIds;
        public int[] CurHarbourDense;
        public readonly Dictionary<int, int> MapToDense = new();
        public int[] DenseNationIds = Array.Empty<int>();
        public int[] CellOwnerStart = Array.Empty<int>();
        public int[] CellOwners = Array.Empty<int>();
    }

    internal sealed class DiplomaticLodSnapshot
    {
        public (int Day, int Nations, int Wars, int WarRevision) World;
        public (int Strategic, int Alliance) Policy;
        public DefenceVersion Defence;
        public CoastVersion Coast;
        public float SeaThreshold;
        public string LodMode = "balanced";
        public bool ObserverMode;
        public ProvinceTopology SeaMap;
        public HashSet<int> GreatPowers;
        public HashSet<int> NationsAtWar;
        public HashSet<long> DefencePartners;
        public SeaZonePairs SeaZoneNeighbors;
        public HashSet<int> PlayerSphere;
    }

    private static readonly ConditionalWeakTable<Campaign, DiplomaticLodState> LodStates = new();

    internal static DiplomaticLodSnapshot AcquireDiplomaticLod(Campaign campaign) =>
        campaign is not null ? GetLodSnapshot(campaign) : null;

    internal static void WarmDiplomaticLod(Campaign campaign)
    {
        if (campaign is not null) _ = GetLodSnapshot(campaign);
    }

    internal static string NormalizeDiplomaticLodMode(string value)
    {
        if (value is null or "" or "balanced") return "balanced";
        var trimmed = value.AsSpan().Trim();
        if (trimmed.Equals("full", StringComparison.OrdinalIgnoreCase)) return "full";
        if (trimmed.Equals("world", StringComparison.OrdinalIgnoreCase)) return "world";
        if (trimmed.Equals("player_focus", StringComparison.OrdinalIgnoreCase)) return "player_focus";
        return "balanced";
    }

    // Even when the main thread has already warmed a worker's snapshot,
    // a port can have changed hands or an organisation can have replaced
    // a member without changing its size.
    internal readonly record struct DefenceVersion(int Revision, bool Enabled, int Stamp);
    internal readonly record struct CoastVersion(int Occupation, int Ownership, int Passages, int Nations)
    {
        internal static CoastVersion Current(Campaign c) =>
            new(c.MapRevision, c.OwnershipRevision, SeaPassageCatalog.Revision, c.Nations.Count);
    }

    private readonly struct LodInputs
    {
        internal readonly int WarCount, DefenceRevision;
        internal readonly float SeaThreshold;
        internal readonly string Mode;

        internal LodInputs(Campaign c)
        {
            WarCount = c.Wars.Count;
            DefenceRevision = InternationalOrganizations.DefenceRevision;
            SeaThreshold = ComputeSeaZoneThreshold(c);
            Mode = NormalizeDiplomaticLodMode(c.Defines?.AiDiplomacyLodMode);
        }

        internal (int, int, int, int) World(Campaign c) =>
            (c.ElapsedDays, c.Nations.Count, WarCount, c.WarRevision);

        internal bool CanReuse(Campaign c, DiplomaticLodSnapshot snapshot, bool fastInTick,
            DefenceVersion? defence = null)
        {
            if (!SameWorld(c, snapshot)) return false;
            if (fastInTick && snapshot.Policy == (c.StrategicRevision, c.AllianceRevision)) return true;
            return defence.HasValue && defence.Value == snapshot.Defence;
        }

        private bool SameWorld(Campaign c, DiplomaticLodSnapshot snapshot)
        {
            if (snapshot is null || World(c) != snapshot.World) return false;
            if (DefenceRevision != snapshot.Defence.Revision || Mode != snapshot.LodMode) return false;
            if (c.ObserverMode != snapshot.ObserverMode || !ReferenceEquals(c.ProvinceMap, snapshot.SeaMap)) return false;
            return snapshot.Coast == CoastVersion.Current(c) &&
                MathF.Abs(SeaThreshold - snapshot.SeaThreshold) <= 0.0001f;
        }
    }

    private static DiplomaticLodSnapshot GetLodSnapshot(Campaign campaign, bool fastInTick = false)
    {
        var state = LodStates.GetOrCreateValue(campaign);
        var inputs = new LodInputs(campaign);
        var current = Volatile.Read(ref state.Snapshot);
        if (fastInTick && inputs.CanReuse(campaign, current, true)) return current;

        bool enabled = campaign.FeatureEnabled("organizations");
        var defence = new DefenceVersion(inputs.DefenceRevision, enabled,
            enabled ? InternationalOrganizations.DefenceStamp(campaign) : 0);
        if (inputs.CanReuse(campaign, current, false, defence)) return current;

        lock (state.Sync)
        {
            current = state.Snapshot;
            if (inputs.CanReuse(campaign, current, fastInTick, defence)) return current;
            var built = RefreshDiplomaticLod(campaign, state, inputs, defence);
            Volatile.Write(ref state.Snapshot, built);
            return built;
        }
    }

    private static DiplomaticLodSnapshot RefreshDiplomaticLod(Campaign c, DiplomaticLodState state,
        in LodInputs inputs, in DefenceVersion defence)
    {
        if (c.ProvinceMap is not null) _ = CampaignDiplomacy.SharesLandBorder(c, 0, 0);
        RefreshGreatPowers(c, state);
        RefreshBelligerents(c, state, inputs.WarCount);
        RefreshDefencePartners(c, state, defence);
        RefreshMaritimeLinks(c, state, inputs.SeaThreshold);
        var sphere = inputs.Mode == "player_focus" && !c.ObserverMode ? PlayerSphere(c, state) : null;
        return new DiplomaticLodSnapshot
        {
            World = inputs.World(c),
            Policy = (c.StrategicRevision, c.AllianceRevision),
            Defence = defence,
            Coast = CoastVersion.Current(c),
            SeaThreshold = inputs.SeaThreshold,
            LodMode = inputs.Mode,
            ObserverMode = c.ObserverMode,
            SeaMap = c.ProvinceMap,
            GreatPowers = state.GreatPowers,
            NationsAtWar = state.NationsAtWar,
            DefencePartners = state.DefencePartners,
            SeaZoneNeighbors = state.SeaZoneNeighbors,
            PlayerSphere = sphere
        };
    }

    private static void RefreshGreatPowers(Campaign c, DiplomaticLodState state)
    {
        var stamp = (c.ElapsedDays, c.Nations.Count);
        if (state.GreatPowers is not null && state.PowersAt == stamp) return;
        state.GreatPowers = c.Nations.Count > 0
            ? new HashSet<int>(AllianceSystem.GreatPowers(c)) : new HashSet<int>();
        state.PowersAt = stamp;
    }

    private static void RefreshBelligerents(Campaign c, DiplomaticLodState state, int count)
    {
        var stamp = (c.WarRevision, count);
        if (state.NationsAtWar is not null && state.WarsAt == stamp) return;
        var atWar = new HashSet<int>();
        var liveWars = Warfare.LiveWars(c);
        for (int i = 0; i < liveWars.Count; i++)
        {
            var war = liveWars[i];
            if (war.Ended) continue;
            atWar.Add(war.AttackerId);
            atWar.Add(war.DefenderId);
            foreach (int id in war.AttackerAllies) atWar.Add(id);
            foreach (int id in war.DefenderAllies) atWar.Add(id);
        }
        state.NationsAtWar = atWar;
        state.WarsAt = stamp;
    }

    private static void RefreshDefencePartners(Campaign c, DiplomaticLodState state,
        in DefenceVersion defence)
    {
        if (state.DefencePartners is not null && state.Defence == defence) return;
        InternationalOrganizations.WarmDefencePartners(c);
        var partners = new HashSet<long>(PairKeyComparer.Instance);
        if (defence.Enabled)
            foreach (var group in c.Organizations) AddDefencePartners(group, partners);
        state.DefencePartners = partners;
        state.Defence = defence;
    }

    private static void AddDefencePartners(InternationalOrganization group, HashSet<long> partners)
    {
        if (group.Dissolved || group.Cohesion < .25f) return;
        if (InternationalOrganizations.Charter(group.CharterId) is not { Defence: true }) return;
        var members = group.Members;
        for (int i = 0; i < members.Count; i++)
            for (int j = i + 1; j < members.Count; j++)
                partners.Add(WeeklyPairKey(members[i], members[j]));
    }

    private static void RefreshMaritimeLinks(Campaign c, DiplomaticLodState state, float threshold)
    {
        // Occupation changes the controller without transferring the state.
        var map = c.ProvinceMap;
        var stamp = CoastVersion.Current(c);
        bool sameMap = state.Coast == stamp && ReferenceEquals(state.SeaMap, map);
        bool radiusChanged = MathF.Abs(state.SeaThreshold - threshold) > 0.0001f;
        if (sameMap && !radiusChanged && state.SeaZoneNeighbors is not null) return;
        state.SeaZoneNeighbors = RefreshSeaZoneNeighbors(c, state, threshold);
        state.SeaMap = map;
        state.Coast = stamp;
        state.SeaThreshold = threshold;
    }

    private static HashSet<int> PlayerSphere(Campaign c, DiplomaticLodState state)
    {
        var stamp = (c.ElapsedDays, c.OwnershipRevision, c.Nations.Count);
        if (state.PlayerSphere is not null && state.SphereAt == stamp) return state.PlayerSphere;
        var sphere = new HashSet<int>();
        var humans = HumanNations(c, sphere);
        if (humans.Count != 0) AddNeighbours(c, state.SeaZoneNeighbors, humans, sphere);
        state.PlayerSphere = sphere;
        state.SphereAt = stamp;
        return sphere;
    }

    private static List<Nation> HumanNations(Campaign c, HashSet<int> sphere)
    {
        var humans = new List<Nation>(2);
        foreach (var nation in c.Nations)
        {
            if (nation is null) continue;
            if (!c.IsHumanControlled(nation) && !HumanOrPlayer(nation)) continue;
            humans.Add(nation);
            sphere.Add(nation.Id);
        }
        return humans;
    }

    private static void AddNeighbours(Campaign c, SeaZonePairs sea, List<Nation> humans, HashSet<int> sphere)
    {
        float nearKm = MathF.Max(2500f, c.Defines?.WitnessNearKm ?? 1500f);
        foreach (var other in c.Nations)
        {
            if (other is null || other.Population <= 0) continue;
            if (sphere.Contains(other.Id)) continue;
            if (HasHumanNeighbour(c, other, humans, (sea, nearKm))) sphere.Add(other.Id);
        }
    }

    private static bool HasHumanNeighbour(Campaign c, Nation other, List<Nation> humans,
        (SeaZonePairs Sea, float Kilometres) range)
    {
        foreach (var human in humans)
            if (new DiplomaticPair(c, human, other).NearPlayer(range.Sea, range.Kilometres)) return true;
        return false;
    }
}
