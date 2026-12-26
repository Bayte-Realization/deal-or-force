using System;
using System.Collections.Generic;
using System.Threading;
using DealOrForce.Simulation.Kernels;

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
/// Directed pairs that might have a core, claim or homeland dispute. Recheck
/// the actual title and its weight only on a hit. Identical inputs can share
/// the same answer across days, but each synchronous pass checks the live
/// ownership, titles, identities and homeland entries before sharing it.
/// </summary>
internal sealed class TerritorialDisputeIndex
{
    // Inputs are compacted in source order. Tag matching remains in .NET so
    // Unicode mod tags use exactly StringComparer.OrdinalIgnoreCase.
    internal sealed class Snapshot
    {
        private readonly Dictionary<string, int> _heads = new(StringComparer.OrdinalIgnoreCase);
        private string[] _tags = Array.Empty<string>();
        internal NativeOpinionTerritory.Actor[] Actors = Array.Empty<NativeOpinionTerritory.Actor>();
        internal NativeOpinionTerritory.Region[] Regions = Array.Empty<NativeOpinionTerritory.Region>();
        internal int[] Claims = Array.Empty<int>();
        internal NativeOpinionTerritory.Home[] Homes = Array.Empty<NativeOpinionTerritory.Home>();
        internal int Countries, States, Titles, Homelands;

        internal bool Capture(Campaign campaign)
        {
            bool changed = CaptureCountries(campaign.Nations);
            int states = 0, titles = 0, homes = 0;
            if (Regions.Length < campaign.States.Count)
                Array.Resize(ref Regions, campaign.States.Count + 64);
            foreach (var state in campaign.States)
            {
                if (state is null || state.Unclaimed) continue;
                CaptureTags(state.CoreTags, ref titles, ref changed);
                CaptureTags(state.Claims, ref titles, ref changed);
                var value = new NativeOpinionTerritory.Region(state.MapIndex, TerritorialClaims.Origin(state),
                    state.NationMapIndex, titles);
                if (Regions[states] != value)
                {
                    Regions[states] = value;
                    changed = true;
                }
                states++;
            }
            foreach (var (claimant, regions) in campaign.Homelands)
            {
                if (regions is null) continue;
                foreach (var map in regions)
                {
                    if (homes == Homes.Length) Array.Resize(ref Homes, Math.Max(128, homes * 2));
                    var home = new NativeOpinionTerritory.Home(claimant, map);
                    if (Homes[homes] != home)
                    {
                        Homes[homes] = home;
                        changed = true;
                    }
                    homes++;
                }
            }
            changed |= States != states || Titles != titles || Homelands != homes;
            (States, Titles, Homelands) = (states, titles, homes);
            return changed;
        }

        private bool CaptureCountries(List<Nation> nations)
        {
            if (Actors.Length < nations.Count)
            {
                Array.Resize(ref Actors, nations.Count + 64);
                Array.Resize(ref _tags, Actors.Length);
            }
            bool tagsChanged = false, ownersChanged = false;
            int count = 0;
            foreach (var nation in nations)
            {
                if (nation is null) continue;
                ref var actor = ref Actors[count];
                if (actor.Id != nation.Id || actor.Map != nation.MapIndex)
                {
                    actor.Id = nation.Id;
                    actor.Map = nation.MapIndex;
                    ownersChanged = true;
                }
                if (!ReferenceEquals(_tags[count], nation.Tag))
                {
                    _tags[count] = nation.Tag;
                    tagsChanged = true;
                }
                count++;
            }
            if (!tagsChanged && Countries == count) return ownersChanged;
            if (Countries > count) Array.Clear(_tags, count, Countries - count);
            Countries = count;
            _heads.Clear();
            for (int i = 0; i < count; i++)
            {
                string tag = _tags[i];
                Actors[i].PreviousTag = 0;
                if (string.IsNullOrEmpty(tag)) continue;
                // The chain includes all actors with this tag, even after a
                // rename leaves more than one claimant to a single title.
                _heads.TryGetValue(tag, out Actors[i].PreviousTag);
                _heads[tag] = i + 1;
            }
            return true;
        }

        private void CaptureTags(List<string> tags, ref int titles, ref bool changed)
        {
            foreach (var tag in tags)
            {
                if (string.IsNullOrEmpty(tag) || !_heads.TryGetValue(tag, out int head)) continue;
                if (titles == Claims.Length) Array.Resize(ref Claims, Math.Max(128, titles * 2));
                if (Claims[titles] != head)
                {
                    Claims[titles] = head;
                    changed = true;
                }
                titles++;
            }
        }
    }

    private readonly Snapshot _data = new();
    private readonly NativeOpinionTerritory _kernel = new();
    private ManagedIndex _managed;
    private bool _ready, _nativeRequested, _active;
    private int _elapsedDays, _ownershipRevision, _regionLayoutRevision;
    private int _nationsCount, _statesCount, _homelandsCount;

    internal bool UsingNative { get; private set; }

    private static long PairKey(int claimantId, int holderId) =>
        ((long)claimantId << 32) | (uint)holderId;

    public void WarmForTick(Campaign campaign)
    {
        _active = false;
        if (campaign is null) return;
        var start = KernelTelemetry.Begin();
        bool changed = _data.Capture(campaign);
        bool native = NativeOpinionTerritory.Available;
        if (!_ready || changed || _nativeRequested != native)
        {
            UsingNative = native && _kernel.TryBuild(_data, start);
            if (!UsingNative) (_managed ??= new()).Build(_data);
            _ready = true;
            _nativeRequested = native;
        }
        _elapsedDays = campaign.ElapsedDays;
        _ownershipRevision = campaign.OwnershipRevision;
        _regionLayoutRevision = campaign.RegionLayoutRevision;
        _nationsCount = campaign.Nations.Count;
        _statesCount = campaign.States.Count;
        _homelandsCount = campaign.Homelands.Count;
        _active = true;
    }

    public void EndTick() => _active = false;

    public void Invalidate() => _active = false;

    public bool IsActiveFor(Campaign campaign) =>
        _active && campaign is not null &&
        _elapsedDays == campaign.ElapsedDays &&
        _ownershipRevision == campaign.OwnershipRevision &&
        _regionLayoutRevision == campaign.RegionLayoutRevision &&
        _nationsCount == campaign.Nations.Count &&
        _statesCount == campaign.States.Count &&
        _homelandsCount == campaign.Homelands.Count;

    public bool MayHaveDispute(int claimantId, int holderId)
    {
        long key = PairKey(claimantId, holderId);
        return UsingNative ? _kernel.Contains(key) : _managed?.Pairs.Contains(key) == true;
    }

    // Loaded only on managed builds, older DLLs and unsupported input sizes.
    // The owner map follows NationByMapIndex's first match, including zero
    // and negative keys, without repeatedly walking a large nation list.
    private sealed class ManagedIndex
    {
        internal readonly HashSet<long> Pairs = new(128, PairKeyComparer.Instance);
        private readonly Dictionary<int, int> _owners = new();
        private readonly Dictionary<int, int> _direct = new();
        private readonly Dictionary<int, int> _fragments = new();
        private (int Holder, int Next)[] _links = Array.Empty<(int, int)>();

        internal void Build(Snapshot data)
        {
            _owners.Clear();
            _direct.Clear();
            _fragments.Clear();
            Pairs.Clear();
            if (_links.Length < data.States) _links = new (int, int)[data.States + 64];
            for (int i = 0; i < data.Countries; i++)
            {
                var country = data.Actors[i];
                _owners.TryAdd(country.Map, country.Id);
            }

            int start = 0;
            for (int i = 0; i < data.States; i++)
            {
                var region = data.Regions[i];
                if (_owners.TryGetValue(region.OwnerMap, out int holder))
                {
                    _direct[region.Map] = holder;
                    if (region.Map != region.Origin)
                    {
                        _links[i] = (holder, _fragments.GetValueOrDefault(region.Origin));
                        _fragments[region.Origin] = i + 1;
                    }
                    for (int j = start; j < region.ClaimsEnd; j++)
                        for (int link = data.Claims[j]; link != 0; link = data.Actors[link - 1].PreviousTag)
                            Add(data.Actors[link - 1].Id, holder);
                }
                start = region.ClaimsEnd;
            }

            for (int i = 0; i < data.Homelands; i++)
            {
                var home = data.Homes[i];
                if (_direct.TryGetValue(home.Map, out int direct)) Add(home.Claimant, direct);
                for (int part = _fragments.GetValueOrDefault(home.Map); part != 0; part = _links[part - 1].Next)
                    Add(home.Claimant, _links[part - 1].Holder);
            }
        }

        private void Add(int claimant, int holder)
        {
            if (claimant != holder) Pairs.Add(PairKey(claimant, holder));
        }
    }
}
