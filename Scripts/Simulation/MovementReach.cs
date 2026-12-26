using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation;

/// <summary>Religious affinity, diplomatic recognition and an actual local following are different things.</summary>
public static class MovementReach
{
    // Centres stay fixed until provinces change regions. Keep the two latitude terms
    // of Distance with them. The weekly scan still evaluates the exact same float
    // expression, including Acos at the boundary of the movement's reach.
    private readonly struct Point
    {
        private readonly float _longitude, _sin, _cos;
        private const float Radians = MathF.PI / 180f;
        public static readonly Point Origin = new(0f, 0f);

        public Point(float latitude, float longitude)
        {
            _longitude = longitude;
            var angle = latitude * Radians;
            _sin = MathF.Sin(angle);
            _cos = MathF.Cos(angle);
        }

        public float DistanceTo(Point other)
        {
            var cosine = _sin * other._sin + _cos * other._cos * MathF.Cos((_longitude - other._longitude) * Radians);
            return 6371f * MathF.Acos(Math.Clamp(cosine, -1f, 1f));
        }
    }

    private sealed class ReachCache
    {
        public ProvinceTopology Map;
        public int Revision = -1;
        public readonly Dictionary<int, Point> Centres = new();
        /// <summary>Which region each province was in when Centres was worked out.</summary>
        public ushort[] RegionOfProvince = Array.Empty<ushort>();
    }

    private static readonly ConditionalWeakTable<Campaign, ReachCache> ReachCaches = new();
    [ThreadStatic] private static Dictionary<int, (double Latitude, double X, double Y, int Count)> _centreSums;

    private static Point Centre(Campaign campaign, ScenarioState region) =>
        CentresOf(campaign).GetValueOrDefault(region.MapIndex, Point.Origin);

    private static readonly Dictionary<int, Point> NoMap = new();

    private static Dictionary<int, Point> CentresOf(Campaign campaign)
    {
        var map = campaign.ProvinceMap;
        if (map is null) return NoMap;
        var cache = ReachCaches.GetOrCreateValue(campaign);
        // A region's centre is its provinces averaged, so it moves only when a province changes
        // region. The ownership revision also moves when a region changes country - several
        // times a week late in a campaign - and each time this walked all 34,000 provinces
        // with a sine and a cosine apiece, 3 ms, to arrive at the same centres. The province
        // list is compared first; the walk is for a map that has really been redrawn.
        if (ReferenceEquals(cache.Map, map) && cache.Revision != campaign.OwnershipRevision &&
            map.ProvinceToState.AsSpan().SequenceEqual(cache.RegionOfProvince))
            cache.Revision = campaign.OwnershipRevision;
        if (!ReferenceEquals(cache.Map, map) || cache.Revision != campaign.OwnershipRevision)
        {
            cache.Map = map; cache.Revision = campaign.OwnershipRevision; cache.Centres.Clear();
            cache.RegionOfProvince = (ushort[])map.ProvinceToState.Clone();
            var sums = _centreSums ??= new Dictionary<int, (double Latitude, double X, double Y, int Count)>();
            sums.Clear();
            for (var province = 1; province <= map.ProvinceCount; province++)
            {
                var id = map.ProvinceToState[province];
                var (latitude, longitude) = map.CenterOf(province);
                var old = sums.GetValueOrDefault(id);
                sums[id] = (old.Latitude + latitude, old.X + Math.Cos(longitude * Math.PI / 180),
                    old.Y + Math.Sin(longitude * Math.PI / 180), old.Count + 1);
            }
            foreach (var (id, sum) in sums)
                cache.Centres[id] = new Point((float)(sum.Latitude / sum.Count), (float)(Math.Atan2(sum.Y, sum.X) * 180 / Math.PI));
        }
        return cache.Centres;
    }

    public static bool CanOperate(Campaign campaign, Nation nation, ScenarioState region, MovementDefinition definition,
        Nation owner = null)
    {
        if (campaign is null || nation?.Movement is null || region is null || definition is null) return false;
        return CanOperateWithOwner(campaign, nation, region, definition, owner ?? MovementRules.OwnerOf(campaign, region), out _);
    }

    // An AI scan already knows the owner, including a null owner, and needs
    // the same homeland answer once more when it scores a reachable region.
    internal static bool CanOperateWithOwner(Campaign campaign, Nation nation, ScenarioState region,
        MovementDefinition definition, Nation owner, out bool home)
    {
        home = MovementDefinition.Listed(definition.Homeland, region.Id);
        if (nation.Movement is not { } movement) return false;
        // A movement that already governs ground can organise anywhere on its own soil;
        // checking its distance from a homeland it has already won is a question with no
        // possible answer but no.
        if (owner is not null && owner.Id == nation.Id) return true;
        if (home || region.MapIndex == movement.HeadquartersStateMapIndex) return true;

        if (owner is not null && Permission(campaign, nation, movement, definition, owner, definition.Has("humanitarian")) is bool allowed)
            return allowed;

        var reach = definition.Has("diaspora_lobby") ? definition.DiasporaReachKm : definition.OutreachKm;
        var point = Centre(campaign, region);
        var headquarters = new Point(movement.HeadquartersLatitude, movement.HeadquartersLongitude);
        if (headquarters.DistanceTo(point) <= reach) return true;
        // The homeland's place on the map does not move when a region's people do.
        // Resolving each homeland id, for every region asked, was the walk.
        var homes = HomelandCentresOf(campaign, definition);
        for (var i = 0; i < homes.Count; i++)
            if (homes.Points[i].DistanceTo(point) <= reach) return true;
        return false;
    }

    sealed class HomelandCentres
    {
        public bool Built;
        public int Generation = -1;
        public int Count;
        public Point[] Points = Array.Empty<Point>();
    }

    // A changed trait can replace the runtime definition. Its old geography should not keep it alive.
    static readonly ConditionalWeakTable<Campaign, ConditionalWeakTable<MovementDefinition, HomelandCentres>> HomelandCentreCaches = new();

    static HomelandCentres HomelandCentresOf(Campaign campaign, MovementDefinition definition)
    {
        var cached = HomelandCentreCaches.GetOrCreateValue(campaign).GetOrCreateValue(definition);
        var generation = Movements.RegionListGeneration(campaign);
        if (cached.Built && cached.Generation == generation) return cached;
        var homeland = definition.Homeland;
        var count = homeland?.Count ?? 0;
        if (cached.Points.Length < count) cached.Points = new Point[count];
        var written = 0;
        for (var i = 0; i < count; i++)
        {
            if (Movements.StateById(campaign, homeland[i]) is not { } home) continue;
            cached.Points[written++] = Centre(campaign, home);
        }
        cached.Count = written;
        cached.Built = true;
        // StateById may have indexed the list and moved the generation. Read it after.
        cached.Generation = Movements.RegionListGeneration(campaign);
        return cached;
    }

    // One uninterrupted weekly support pass, after the last yield. Resolve each
    // homeland id at its first use, in list order, retaining the usual early exit.
    // Only origins already visited are remembered. A new pass starts empty even
    // if the list length, day and campaign are unchanged.
    internal sealed class HomelandScan
    {
        private readonly HashSet<int> _origins = new();
        private readonly HashSet<string> _ids = new(StringComparer.OrdinalIgnoreCase);
        private int _next;

        internal void Reset()
        {
            _origins.Clear();
            _ids.Clear();
            _next = 0;
        }

        internal bool Listed(List<string> ids, string id)
        {
            if (id is null) return false;
            if (ids.Count < 8) return MovementDefinition.Listed(ids, id);
            if (_ids.Count == 0) _ids.UnionWith(ids);
            return _ids.Contains(id);
        }

        internal bool IncludesOrigin(Campaign campaign, List<string> ids, int origin)
        {
            if (_origins.Contains(origin)) return true;
            while (_next < ids.Count)
            {
                var home = Movements.StateById(campaign, ids[_next++]);
                if (home is null) continue;
                var found = TerritorialClaims.Origin(home);
                _origins.Add(found);
                if (found == origin) return true;
            }
            return false;
        }
    }

    public static float SupportCeiling(Campaign campaign, Nation nation, ScenarioState region,
        MovementDefinition definition, long own, long faithful, Nation owner = null)
    {
        if (campaign is null || nation?.Movement is not { } movement || region is null || definition is null ||
            (own <= 0 && faithful <= 0)) return 0f;
        if (HomelandOnly(movement, definition) && !IsHomeland(campaign, definition, region)) return 0f;
        return CanOperate(campaign, nation, region, definition, owner) ? Ceiling(own) : 0f;
    }

    // Offices abroad do not extend a local insurgency or a regional charter to the diaspora.
    internal static bool HomelandOnly(MovementState movement, MovementDefinition definition) =>
        movement.Id?.StartsWith(MovementCatalog.UndergroundPrefix, StringComparison.Ordinal) == true ||
        definition.Has("civic_independence");

    // The shared faith supplies a small sympathetic audience, not a territorial mandate.
    private static float Ceiling(long own) => own > 0 ? MovementRules.MaxSupport : .04f;

    // Permission may open distant territory, hostility can prevent relief altogether.
    // A null answer means geography decides.
    private static bool? Permission(Campaign campaign, Nation nation, MovementState movement,
        MovementDefinition definition, Nation owner, bool humanitarian)
    {
        var permitted = movement.InvitedBy.Contains(owner.Id) || movement.SponsoredBy.ContainsKey(owner.Id) ||
            definition.Sponsors.ContainsKey(owner.Tag) || (humanitarian && movement.RecognisedBy.Contains(owner.Id));
        if (!permitted && !humanitarian) return null;
        var hostile = movement.DesignatedBy.Contains(owner.Id) || CampaignDiplomacy.AtWar(campaign, nation.Id, owner.Id);
        if (hostile && humanitarian) return false;
        if (!hostile && permitted) return true;
        return null;
    }

    private struct OwnerReview
    {
        public bool CheckedPermission, CheckedSupport, Foreign;
        public bool? Allowed;
        public float Esteem;
    }

    [ThreadStatic] private static Dictionary<int, OwnerReview> _reviews;

    // One uninterrupted weekly support walk. No war, sponsor, owner or trait changes
    // during the walk. The reused table contains only values and is cleared on entry.
    internal struct SupportScan
    {
        private readonly Campaign _campaign;
        private readonly Nation _nation;
        private readonly MovementDefinition _definition;
        private readonly Dictionary<int, OwnerReview> _owners;
        private readonly HomelandScan _homelands;
        private readonly bool _humanitarian;
        private readonly bool _imagesEnabled;
        private readonly float _reach;
        private readonly Point _headquarters;
        private Dictionary<int, Point> _centres;
        private HomelandCentres _homes;

        internal SupportScan(Campaign campaign, Nation nation, MovementDefinition definition, HomelandScan homelands)
        {
            _campaign = campaign;
            _nation = nation;
            _definition = definition;
            _homelands = homelands;
            _owners = _reviews ??= new Dictionary<int, OwnerReview>();
            _owners.Clear();
            _centres = null;
            _homes = null;
            _humanitarian = definition.Has("humanitarian");
            _imagesEnabled = SocialMemory.ImagesEnabled(campaign);
            _reach = definition.Has("diaspora_lobby") ? definition.DiasporaReachKm : definition.OutreachKm;
            _headquarters = nation.Movement is { } m ? new Point(m.HeadquartersLatitude, m.HeadquartersLongitude) : Point.Origin;
        }

        // The caller already checked audience and homeland-only restrictions. A listed
        // region and headquarters bypass permission, even in a hostile host country.
        internal float Review(ScenarioState region, long own, Nation owner, out bool foreign, out float esteem)
        {
            foreign = false;
            esteem = 0f;
            if (_nation.Movement is not { } movement) return 0f;
            ref var row = ref CollectionsMarshal.GetValueRefOrAddDefault(_owners, owner?.Id ?? -1, out _);
            if (owner?.Id != _nation.Id && region.MapIndex != movement.HeadquartersStateMapIndex &&
                !_homelands.Listed(_definition.Homeland, region.Id))
            {
                if (!row.CheckedPermission)
                {
                    if (owner is not null)
                        row.Allowed = Permission(_campaign, _nation, movement, _definition, owner, _humanitarian);
                    row.CheckedPermission = true;
                }
                if (!(row.Allowed ?? WithinReach(region))) return 0f;
            }
            if (!row.CheckedSupport)
            {
                row.Foreign = owner is not null && owner.Id != _nation.Id && !MovementRules.OwnState(owner, _definition);
                row.Esteem = _imagesEnabled ? SocialMemory.EsteemOf(owner, _nation) : 0f;
                row.CheckedSupport = true;
            }
            foreign = row.Foreign;
            esteem = row.Esteem;
            return Ceiling(own);
        }

        private bool WithinReach(ScenarioState region)
        {
            _centres ??= CentresOf(_campaign);
            var point = _centres.GetValueOrDefault(region.MapIndex, Point.Origin);
            if (_headquarters.DistanceTo(point) <= _reach) return true;
            _homes ??= HomelandCentresOf(_campaign, _definition);
            for (var i = 0; i < _homes.Count; i++)
                if (_homes.Points[i].DistanceTo(point) <= _reach) return true;
            return false;
        }
    }

    /// <summary>Permission to lobby, host an office or provide aid is never permission to found a state.</summary>
    public static bool CanClaimTerritory(Campaign c, Nation nation, ScenarioState region)
    {
        var definition = Movements.DefinitionOf(nation);
        if (c?.ProvinceMap is null || nation?.Movement is not { Dissolved: false } movement ||
            region is null || region.Unclaimed || region.Population <= 0 || definition is null ||
            !(definition.CanStageUprising || MovementMethods.WillRise(c, nation, definition))) return false;
        if ((definition.Has("humanitarian") || definition.Has("diaspora_lobby")) &&
            !definition.Has("territorial_ambition")) return false;
        // Return to a remembered homeland, including a partition of it. A refuge abroad
        // never becomes a new homeland merely because the government has an office there.
        if (movement.Exile)
            return TerritorialClaims.TitleOf(c, nation, region) == TerritorialTitle.Homeland;
        if (IsHomeland(c, definition, region)) return true;
        if (definition.Homeland.Count == 0 && !definition.Has("territorial_ambition")) return false;
        var own = MovementRules.PeopleOf(region, definition, out _);
        if (own / (double)region.Population < c.Defines.MovementTerritorialResidentShare) return false;
        // Expansion of a territorial movement requires an actual common frontier; neither
        // worldwide minority presence, sponsoring nor headquarters relocation is an anchor.
        return c.HasOwnedLand(nation) && TerritorialCoherence.TouchesOwnedGround(c, nation, region.MapIndex);
    }

    internal static bool IsHomeland(Campaign c, MovementDefinition definition, ScenarioState region,
        HomelandScan scan = null)
    {
        if (scan?.Listed(definition.Homeland, region.Id) ?? MovementDefinition.Listed(definition.Homeland, region.Id))
            return true;
        var origin = TerritorialClaims.Origin(region);
        if (scan is not null) return scan.IncludesOrigin(c, definition.Homeland, origin);
        foreach (var id in definition.Homeland)
            if (Movements.StateById(c, id) is { } home && TerritorialClaims.Origin(home) == origin) return true;
        return false;
    }

    /// <summary>The region card shows residents, not the share of a tiny minority that likes a movement.</summary>
    public static float ResidentSupport(Campaign campaign, Nation nation, ScenarioState region)
    {
        var definition = Movements.DefinitionOf(nation);
        if (definition is null || nation.Movement is null || region.Population <= 0) return 0f;
        var recordedSupport = nation.Movement.Support.GetValueOrDefault(region.MapIndex);
        if (recordedSupport <= 0f) return 0f;
        // A region card can open between slices of the simulation's people index.
        // Count only this region so the preview cannot restart its suspended build.
        var own = MovementRules.PeopleOf(region, definition, out var faithful);
        var following = MathF.Min(recordedSupport,
            SupportCeiling(campaign, nation, region, definition, own, faithful));
        return M.Clamp01(following * (own + faithful * campaign.Defines.MovementFaithShare) / region.Population);
    }

    public static float Distance(float latitude, float longitude, float otherLatitude, float otherLongitude)
    {
        const float radians = MathF.PI / 180f;
        var a = latitude * radians; var b = otherLatitude * radians;
        var cosine = MathF.Sin(a) * MathF.Sin(b) + MathF.Cos(a) * MathF.Cos(b) * MathF.Cos((longitude - otherLongitude) * radians);
        return 6371f * MathF.Acos(Math.Clamp(cosine, -1f, 1f));
    }
}
