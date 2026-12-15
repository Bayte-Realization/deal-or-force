using System;
using System.Collections.Generic;
using System.Threading;

namespace DealOrForce.Simulation;

internal sealed partial class CampaignCaches
{
    private TerritorialDisputeIndex _territorialDisputes;
    public TerritorialDisputeIndex TerritorialDisputes => LazyInitializer.EnsureInitialized(ref _territorialDisputes)!;

    private AtWarIndex _atWar;
    private AtWarIndex AtWar => LazyInitializer.EnsureInitialized(ref _atWar)!;

    /// <summary>Lock-free O(1) check whether <paramref name="nationId"/> is currently in any active war.</summary>
    public bool IsNationAtWar(Campaign campaign, int nationId) =>
        campaign is not null && nationId >= 0 && AtWar.Contains(campaign, nationId);
}

internal sealed class AtWarIndex
{
    private sealed class Snapshot
    {
        public readonly IReadOnlyList<StrategicWar> LiveWarsRef;
        public readonly int WarRevision;
        public readonly bool[] Dense;
        public readonly HashSet<int> Overflow;

        public Snapshot(IReadOnlyList<StrategicWar> liveWarsRef, int warRevision, bool[] dense, HashSet<int> overflow)
        {
            LiveWarsRef = liveWarsRef;
            WarRevision = warRevision;
            Dense = dense;
            Overflow = overflow;
        }
    }

    private readonly object _gate = new();
    private volatile Snapshot _snapshot;

    public bool Contains(Campaign campaign, int nationId)
    {
        // Warfare.LiveWars returns a reused mutable List<StrategicWar>, so ReferenceEquals alone
        // went stale forever after the first war; ActiveWarsList publishes a new snapshot list on
        // WarRevision, count, or Ended transitions.
        var live = campaign.ActiveWarsList;
        if (live.Count == 0) return false;
        var snap = _snapshot;
        if (snap is null || !ReferenceEquals(snap.LiveWarsRef, live) || snap.WarRevision != campaign.WarRevision)
            snap = Rebuild(campaign, live);
        if ((uint)nationId < (uint)snap.Dense.Length) return snap.Dense[nationId];
        return snap.Overflow is not null && snap.Overflow.Contains(nationId);
    }

    private Snapshot Rebuild(Campaign campaign, IReadOnlyList<StrategicWar> live)
    {
        lock (_gate)
        {
            var snap = _snapshot;
            if (snap is not null && ReferenceEquals(snap.LiveWarsRef, live) && snap.WarRevision == campaign.WarRevision)
                return snap;

            var nations = campaign.Nations;
            var denseSize = Math.Min(65536, Math.Max(nations.Count + 64, 256));
            for (var i = 0; i < nations.Count; i++)
            {
                var id = nations[i].Id;
                if ((uint)id < 65536u && id >= denseSize) denseSize = id + 1;
            }
            var dense = new bool[denseSize];
            HashSet<int> overflow = null;
            for (var wi = 0; wi < live.Count; wi++)
            {
                var w = live[wi];
                if (w is null || w.Ended) continue;
                foreach (var a in w.Side(true)) Mark(a, dense, ref overflow);
                foreach (var d in w.Side(false)) Mark(d, dense, ref overflow);
            }
            snap = new Snapshot(live, campaign.WarRevision, dense, overflow);
            _snapshot = snap;
            return snap;
        }
    }

    private static void Mark(int id, bool[] dense, ref HashSet<int> overflow)
    {
        if ((uint)id < (uint)dense.Length) dense[id] = true;
        else if (id >= 0) (overflow ??= new HashSet<int>()).Add(id);
    }
}

/// <summary>
/// Read-only per-tick lookup of every ordered <c>(claimantId, holderId)</c> pair that can
/// possibly hold a core, claim, or homeland dispute on any state.
///
/// Built once per <see cref="AiStatecraft"/> pass in O(S) (~0.08 ms over 1,847 states) and
/// consulted conservatively inside <see cref="OpinionSystem.StandingClaimAndCycle"/>:
/// a miss guarantees zero foreign cores/claims/homelands in O(1), while a hit (~0.2% of pairs)
/// executes the exact existing <see cref="LostLands"/> and <see cref="TerritorialClaims"/> logic.
/// Outside an active statecraft pass (including direct unit-test mutations), <see cref="IsActiveFor"/>
/// returns <c>false</c> so callers always evaluate live state directly.
/// </summary>
internal sealed class TerritorialDisputeIndex
{
    private readonly HashSet<long> _pairs = new(128, PairKeyComparer.Instance);
    private readonly Dictionary<string, List<int>> _nationsByTag = new(256, StringComparer.OrdinalIgnoreCase);
    private readonly List<List<int>> _tagListsPool = new(256);
    private readonly Dictionary<int, List<int>> _originHolders = new(256);
    private readonly List<List<int>> _originListsPool = new(256);
    private readonly Dictionary<int, int> _stateHolderByMap = new(2048);

    private string[] _tagSnapshot = Array.Empty<string>();
    private int[] _tagIds = Array.Empty<int>();
    private int _tagSnapshotCount = -1;
    private bool _active;
    private int _elapsedDays = int.MinValue;
    private int _ownershipRevision = -1;
    private int _regionLayoutRevision = -1;
    private int _nationsCount = -1;
    private int _statesCount = -1;
    private int _homelandsCount = -1;
    private int _coreClaimTotal = -1;

    private static long PairKey(int claimantId, int holderId) =>
        ((long)claimantId << 32) | (uint)holderId;

    private static int ComputeCoreClaimTotal(Campaign campaign)
    {
        var states = campaign.States;
        var total = 0;
        for (var i = 0; i < states.Count; i++)
        {
            var s = states[i];
            if (s is not null) total += s.CoreTags.Count + s.Claims.Count;
        }
        return total;
    }

    public void WarmForTick(Campaign campaign)
    {
        if (campaign is null) { _active = false; return; }
        if (_elapsedDays == campaign.ElapsedDays &&
            _ownershipRevision == campaign.OwnershipRevision &&
            _regionLayoutRevision == campaign.RegionLayoutRevision &&
            _nationsCount == campaign.Nations.Count &&
            _statesCount == campaign.States.Count &&
            _homelandsCount == campaign.Homelands.Count &&
            _coreClaimTotal == ComputeCoreClaimTotal(campaign))
        {
            _active = true;
            return;
        }
        Rebuild(campaign);
        _active = true;
    }

    public void EndTick() => _active = false;

    public void Invalidate()
    {
        _active = false;
        _ownershipRevision = -1;
    }

    public bool IsActiveFor(Campaign campaign) =>
        _active &&
        campaign is not null &&
        _elapsedDays == campaign.ElapsedDays &&
        _ownershipRevision == campaign.OwnershipRevision &&
        _regionLayoutRevision == campaign.RegionLayoutRevision &&
        _nationsCount == campaign.Nations.Count &&
        _statesCount == campaign.States.Count &&
        _homelandsCount == campaign.Homelands.Count;

    public bool MayHaveDispute(int claimantId, int holderId) =>
        _pairs.Contains(PairKey(claimantId, holderId));

    private void Rebuild(Campaign campaign)
    {
        _pairs.Clear();
        foreach (var list in _originHolders.Values) list.Clear();
        _originHolders.Clear();
        _stateHolderByMap.Clear();

        var nations = campaign.Nations;
        // The tag table is the same as yesterday's while every country still holds the very
        // string it held then (a tag is set once, at birth or on a rename), so it is built
        // again only when one differs.
        var sameTags = _tagSnapshotCount == nations.Count;
        for (var i = 0; sameTags && i < nations.Count; i++)
            if (!ReferenceEquals(_tagSnapshot[i], nations[i]?.Tag) || (nations[i] is { } held && _tagIds[i] != held.Id)) sameTags = false;
        if (!sameTags)
        {
            foreach (var list in _nationsByTag.Values) list.Clear();
            _nationsByTag.Clear();
            var tagPoolIdx = 0;
            if (_tagSnapshot.Length < nations.Count)
            {
                _tagSnapshot = new string[Math.Max(nations.Count, _tagSnapshot.Length * 2)];
                _tagIds = new int[_tagSnapshot.Length];
            }
            for (var i = 0; i < nations.Count; i++)
            {
                var nation = nations[i];
                _tagSnapshot[i] = nation?.Tag;
                _tagIds[i] = nation?.Id ?? -1;
                if (nation is null || string.IsNullOrEmpty(nation.Tag)) continue;
                if (!_nationsByTag.TryGetValue(nation.Tag, out var ids))
                {
                    ids = tagPoolIdx < _tagListsPool.Count ? _tagListsPool[tagPoolIdx] : CreatePooled(_tagListsPool);
                    tagPoolIdx++;
                    ids.Clear();
                    _nationsByTag[nation.Tag] = ids;
                }
                ids.Add(nation.Id);
            }
            _tagSnapshotCount = nations.Count;
        }

        var originPoolIdx = 0;
        var states = campaign.States;
        for (var i = 0; i < states.Count; i++)
        {
            var state = states[i];
            if (state is null || state.Unclaimed) continue;
            var holder = campaign.NationByMapIndex(state.NationMapIndex);
            if (holder is null) continue;
            var holderId = holder.Id;
            _stateHolderByMap[state.MapIndex] = holderId;

            var origin = TerritorialClaims.Origin(state);
            if (origin != state.MapIndex)
            {
                if (!_originHolders.TryGetValue(origin, out var holders))
                {
                    holders = originPoolIdx < _originListsPool.Count ? _originListsPool[originPoolIdx] : CreatePooled(_originListsPool);
                    originPoolIdx++;
                    holders.Clear();
                    _originHolders[origin] = holders;
                }
                holders.Add(holderId);
            }

            var cores = state.CoreTags;
            for (var ci = 0; ci < cores.Count; ci++)
            {
                var tag = cores[ci];
                if (string.IsNullOrEmpty(tag) || !_nationsByTag.TryGetValue(tag, out var claimants)) continue;
                for (var ni = 0; ni < claimants.Count; ni++)
                {
                    var cid = claimants[ni];
                    if (cid != holderId) _pairs.Add(PairKey(cid, holderId));
                }
            }

            var claims = state.Claims;
            for (var ci = 0; ci < claims.Count; ci++)
            {
                var tag = claims[ci];
                if (string.IsNullOrEmpty(tag) || !_nationsByTag.TryGetValue(tag, out var claimants)) continue;
                for (var ni = 0; ni < claimants.Count; ni++)
                {
                    var cid = claimants[ni];
                    if (cid != holderId) _pairs.Add(PairKey(cid, holderId));
                }
            }
        }

        foreach (var (claimantId, homeRegions) in campaign.Homelands)
        {
            if (homeRegions is null) continue;
            for (var hi = 0; hi < homeRegions.Count; hi++)
            {
                var regionIdx = homeRegions[hi];
                if (_stateHolderByMap.TryGetValue(regionIdx, out var directHolder) && directHolder != claimantId)
                    _pairs.Add(PairKey(claimantId, directHolder));
                if (_originHolders.TryGetValue(regionIdx, out var derivedHolders))
                {
                    for (var di = 0; di < derivedHolders.Count; di++)
                    {
                        var dh = derivedHolders[di];
                        if (dh != claimantId) _pairs.Add(PairKey(claimantId, dh));
                    }
                }
            }
        }

        _elapsedDays = campaign.ElapsedDays;
        _ownershipRevision = campaign.OwnershipRevision;
        _regionLayoutRevision = campaign.RegionLayoutRevision;
        _nationsCount = nations.Count;
        _statesCount = states.Count;
        _homelandsCount = campaign.Homelands.Count;
        _coreClaimTotal = ComputeCoreClaimTotal(campaign);
    }

    private static List<int> CreatePooled(List<List<int>> pool)
    {
        var list = new List<int>(2);
        pool.Add(list);
        return list;
    }
}
