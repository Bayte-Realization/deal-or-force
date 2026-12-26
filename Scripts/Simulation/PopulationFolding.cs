using System;
using System.Buffers;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using DealOrForce.Simulation.Kernels;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    /// <summary>
    /// Whether a region's slivers are folded into their nearest kin at the weekly demography
    /// step (PopulationFolding). Off - or the whole diet off - and the table is as it was.
    ///
    /// Shipped OFF (16 November 2026). Folding changes the world - people are counted under
    /// their nearest kin - and a change of that kind is the owner's to switch on with the
    /// numbers in front of him; the pass that wrote it was cut short before it was reviewed.
    /// </summary>
    public bool FoldSliverGroups { get; set; } = true;

    /// <summary>A trade's sliver: at most this many people ...</summary>
    public int FoldTradeSliverPeople { get; set; } = 2500;

    /// <summary>... and at most this share of the region. It joins another trade of the same people and faith.</summary>
    public float FoldTradeSliverShare { get; set; } = 0.002f;

    /// <summary>
    /// A people's (or a faith's) last sliver in a region: at most this many of them there ...
    /// A hundred, which is dust: migrants arrive a few hundred at a time, and a threshold above
    /// what a week brings folds every week's arrivals before they can become a community - at
    /// 500 a world from 2024 counted 2.4 million people a year under another people this way,
    /// at 100 it is a fifth of that, and the table is only a tenth larger for it.
    /// </summary>
    public int FoldPeopleSliverPeople { get; set; } = 1500;

    /// <summary>... and at most this share of the region. It joins its own people of another faith, or failing that another people of its faith.</summary>
    public float FoldPeopleSliverShare { get; set; } = 0.0025f;

    /// <summary>
    /// How often a region's last slivers of a faith and of a people are looked at, in weeks; each
    /// region on a week of its own. Quarterly (13 weeks) prevents century-long migration tables
    /// from bloating past 100k+ sliver rows while giving newcomers a full quarter to establish.
    /// </summary>
    public int FoldPeopleEveryWeeks { get; set; } = 13;

    /// <summary>... and, to be folded into another people, at most this share of its own people in the world.</summary>
    public float FoldPeopleSliverOfPeople { get; set; } = 0.0005f;

    /// <summary>A people with fewer than this many in the whole world is never folded into another, anywhere.</summary>
    public long FoldKeepCulturePeople { get; set; } = 250_000;

    /// <summary>A region with fewer groups than this is left alone: there is nothing to save.</summary>
    public int FoldMinRegionGroups { get; set; } = 24;
}

public sealed partial class Campaign
{
    /// <summary>
    /// What folding has done since this campaign was made or loaded: groups gone, and the people
    /// whose trade, whose faith and whose people the table now counts differently. A gauge for
    /// the bench and the tests - not saved, not part of the world.
    /// </summary>
    public long FoldedGroups, FoldedTradePeople, FoldedFaithPeople, FoldedCulturePeople;
}

/// <summary>
/// Slivers folded: the table of who lives where must not grow for ever.
///
/// A region's people are counted by people, faith, trade and class, and every migrant arrives
/// as who he is. That is right for one migration and wrong for a century of them: after 107
/// years a save held 268,313 groups in 2,113 regions - Jiangsu alone 1,589, of 304 peoples and
/// 17 faiths in ten trades - and 116,204 of those groups were under a thousand people, 0.42 %
/// of mankind between them. Every weekly pass over the people of the world (births and deaths,
/// migration, the damage of war, the movements' count of their own) walked each of them.
///
/// So once a week, where the cohorts move (DemographicCycle), a region's slivers join their
/// nearest kin, in this order - the first every week, the other two one week in
/// FoldPeopleEveryWeeks, a year as shipped, so that what is folded is what has stayed a sliver
/// and not whoever arrived this week:
///
///   1. A TRADE's sliver - a group small in number and in share of its region - joins another
///      trade of the same people and the same faith there: the same class if there is one that
///      is no sliver, otherwise the largest. Nobody changes people or faith.
///   2. A FAITH's sliver - everyone of one people and one faith in the region, when that is
///      small - joins the same people's largest faith there. They keep their people.
///   3. A PEOPLE's sliver - everyone of one people in the region, when even that is small -
///      joins the largest people of its faith there, or failing that the largest people. This
///      is assimilation's last step taken at once: the rate (DemographicCycle.Assimilate)
///      rounds to nobody for a group of a few hundred, so the last of a minority never left.
///
/// What is never folded into another people: the people the region's owner is for or declares
/// itself of; the people of any country, living or fallen, whose homeland the region is; the
/// people of a living movement that has support, fighters or its headquarters there; a people with
/// fewer than FoldKeepCulturePeople in the whole world; a sliver that is more than
/// FoldPeopleSliverOfPeople of its whole people (small beside its region is not enough - it
/// must be small beside its own people too, or a scattered people would be folded away piece
/// by piece); and any people in the region where its largest group in the world lives - so no
/// people can leave the world this way.
///
/// People are conserved exactly: a merge adds one count to another. What the merged carried -
/// employment, wealth, living, anger - goes in weighted by people. The whole of it reads one
/// region and writes that region, in the region's own order, with ties broken by position, so
/// regions can be worked side by side and two machines agree to the bit.
/// </summary>
public static class PopulationFolding
{
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, Size = 24)]
    internal struct CultureCount
    {
        internal long People;
        internal long Largest;
        internal int Slot;
    }

    /// <summary>What a cycle's regions need to know about the world before any of them is folded.</summary>
    internal sealed class Shield
    {
        public int Day = -1;
        public int Regions = -1;
        /// <summary>People of each culture in the world, and the map index of the region its largest group lives in.</summary>
        public readonly Dictionary<string, (long People, long Largest, int Anchor, int Slot)> World = new(StringComparer.OrdinalIgnoreCase);
        internal CultureCount[] Counts = Array.Empty<CultureCount>();
        internal ushort[] Order = Array.Empty<ushort>();
        // A movement usually reaches many regions. Copy each footprint once, avoiding
        // repeated dictionary lookup and deduplication in every region on every day.
        private readonly List<Presence> _footprints = new();
        private int _active;
        internal NativeDemographyProtection Coverage;

        private sealed class Presence
        {
            internal MovementDefinition Definition;
            internal readonly HashSet<int> Regions = new();
        }

        internal void BeginMovements()
        {
            Coverage?.Reset();
            for (int i = 0; i < _active; i++)
            {
                _footprints[i].Regions.Clear();
                _footprints[i].Definition = null;
            }
            _active = 0;
        }

        internal HashSet<int> StartMovement(MovementDefinition definition)
        {
            if (_active == _footprints.Count) _footprints.Add(new Presence());
            var entry = _footprints[_active++];
            entry.Definition = definition;
            definition.HasPeople(""); // Build the lazy lookup before parallel readers start.
            return entry.Regions;
        }

        internal bool HasMovement(int region, string culture)
        {
            if (Coverage is { Ready: true }) return Coverage.Covers(region, culture, homes: false);
            // Queried only for cultures still at risk after the cheap local tests.
            for (int i = 0; i < _active; i++)
            {
                var entry = _footprints[i];
                if (entry.Regions.Contains(region) && entry.Definition.HasPeople(culture)) return true;
            }
            return false;
        }

        internal bool Protected(int region, string culture)
        {
            if (Coverage is { Ready: true }) return Coverage.Covers(region, culture, homes: true);
            if (HasMovement(region, culture)) return true;
            if (!Homes.TryGetValue(region, out var homes)) return false;
            for (int i = 0; i < homes.Count; i++)
                if (Own(homes[i], culture)) return true;
            return false;
        }

        /// <summary>The countries - living or fallen - a region is the homeland of, by map index.</summary>
        public readonly Dictionary<int, List<Nation>> Homes = new();
        public readonly List<List<Nation>> SpareHomes = new();
    }

    // Per campaign: two worlds in one process must not share a day's answers (the tests run several).
    private static readonly ConditionalWeakTable<Campaign, Shield> Shields = new();

    /// <summary>Whether folding runs in this campaign at all.</summary>
    public static bool Enabled(Campaign campaign)
    {
        var defines = campaign.Defines;
        return defines.LongCampaignEnabled && defines.FoldSliverGroups &&
               (TradeCap(defines) > 0 || PeopleCap(defines) > 0);
    }

    private static long TradeCap(Defines d) => d.FoldTradeSliverShare > 0f ? Math.Max(0, d.FoldTradeSliverPeople) : 0;
    private static long PeopleCap(Defines d) => d.FoldPeopleSliverShare > 0f ? Math.Max(0, d.FoldPeopleSliverPeople) : 0;

    /// <summary>
    /// The world as the cycle finds it, read once on the stage's own thread before its regions are
    /// worked; the workers only read it. Built again when the day has moved, so every region of
    /// one week's cycle is judged against the same world whichever stage it falls in.
    /// </summary>
    internal static Shield Prepare(Campaign campaign, NativeDemographyCensus census = null)
    {
        var soa = campaign.Population;
        soa.EnsureBound(campaign.States);
        soa.FlushExposedStates(campaign.States);
        return PrepareBound(campaign, soa, census);
    }

    // The demographic pass has already synchronized all exposed regions. Other
    // callers still enter through Prepare, including the standalone folding pass.
    internal static Shield PrepareBound(Campaign campaign, PopulationSoA soa, NativeDemographyCensus census = null)
    {
#if DOF_KERNEL_TELEMETRY
        using var preparation = SimProfiler.Measure("    demo:prepare");
#endif
        var shield = Shields.GetValue(campaign, static _ => new Shield());
        if (shield.Day == campaign.ElapsedDays && shield.Regions == campaign.States.Count) return shield;
        shield.Day = campaign.ElapsedDays;
        shield.Regions = campaign.States.Count;
        CountWorld(soa, campaign.States, shield, census);
        shield.BeginMovements();
        foreach (var list in shield.Homes.Values) { list.Clear(); shield.SpareHomes.Add(list); }
        shield.Homes.Clear();
        if (NativeDemographyProtection.Available(campaign, out var address))
        {
            var pack = KernelTelemetry.Begin();
            var coverage = shield.Coverage ??= new NativeDemographyProtection();
            if (CollectCoverage(campaign, shield, coverage) && coverage.Build(address, campaign.States.Count, pack))
                return shield;
            coverage.Reset();
        }
        CollectCoverage(campaign, shield, null);
        return shield;
    }

    private static bool CollectCoverage(Campaign campaign, Shield shield, NativeDemographyProtection batch)
    {
        foreach (var nation in campaign.ActiveNations)
        {
            var movement = nation.Movement;
            if (movement is null || movement.Dissolved) continue;
            if (batch is not null)
            {
                // ExileDefinition copies this list directly. Gained and lost
                // traits never affect a movement's peoples. Snapshot the names
                // before the parallel readers or a suspended review can see edits.
                var peoples = movement.Exile ? movement.Peoples : Movements.BaseDefinitionOf(nation)?.Peoples;
                if (peoples is { Count: > 0 } && !batch.Add(movement, peoples)) return false;
                continue;
            }
            var definition = Movements.DefinitionOf(nation);
            if (definition is null || definition.Peoples.Count == 0) continue;
            var regions = shield.StartMovement(definition);
            foreach (var region in movement.Support.Keys) regions.Add(region);
            foreach (var region in movement.Infiltrated.Keys) regions.Add(region);
            regions.Add(movement.HeadquartersStateMapIndex);
        }
        // Whose homeland each region is. A fallen country's people in its own homeland are what
        // it comes back to (FormableRestorations, MovementFall): a retired record counts here as
        // much as a living country, which is why this reads the whole list and not the walked one.
        foreach (var (id, regions) in campaign.Homelands)
        {
            if (regions is null || regions.Count == 0) continue;
            var nation = campaign.NationById(id);
            if (nation is null || (string.IsNullOrEmpty(nation.DeclaredCulture) &&
                DemographyCatalog.PrimarySet(nation.Tag) is null)) continue;
            if (batch is not null)
            {
                if (!batch.Add(nation, regions)) return false;
                continue;
            }
            foreach (var region in regions)
            {
                if (!shield.Homes.TryGetValue(region, out var list))
                {
                    if (shield.SpareHomes.Count > 0) { list = shield.SpareHomes[^1]; shield.SpareHomes.RemoveAt(shield.SpareHomes.Count - 1); }
                    else list = new List<Nation>(2);
                    shield.Homes[region] = list;
                }
                if (!list.Contains(nation)) list.Add(nation);
            }
        }
        return true;
    }

    // Each positive row is visited once, in state order. Translate IDs into
    // names only once per distinct ID, preserving the original dictionary's
    // case-insensitive aliases and earliest-slot tie break.
    internal static void CountWorld(PopulationSoA soa, IReadOnlyList<ScenarioState> states, Shield shield, NativeDemographyCensus census = null)
    {
        var world = shield.World;
        world.Clear();
        var cultureCount = Math.Min(soa.Cultures.Count, 65536);
        if (cultureCount == 0 || soa.LiveCount == 0) return;
        if (shield.Counts.Length < cultureCount)
        {
            var capacity = Math.Max(cultureCount, Math.Min(65536, shield.Counts.Length * 2));
            shield.Counts = new CultureCount[capacity];
            shield.Order = new ushort[capacity];
        }
        var counts = shield.Counts.AsSpan(0, cultureCount);
        var order = shield.Order.AsSpan(0, cultureCount);
        int seen;
        bool native = NativeKernelsLoader.EnableCultureCounts;
#if DOF_KERNEL_TELEMETRY
        using (SimProfiler.Measure("    demo:counts"))
#endif
        {
            if (census is not null && census.TryCount(soa, counts, order, out seen)) native = true;
            else if (!native || !NativeCultureCounts.TryCount(soa.StateOffsets, soa.StateLengths,
                    soa.CultureId, soa.Size, counts, order, out seen))
            {
                native = false;
                seen = CountManaged(soa, counts, order);
            }
        }
        var apply = native ? KernelTelemetry.Begin() : 0L;
        for (int i = 0; i < seen; i++)
        {
            var id = order[i];
            ref var tally = ref counts[id];
            ref var entry = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(
                world, soa.GetCulture(id), out var known);
            entry.People = unchecked(entry.People + tally.People);
            if (!known || tally.Largest > entry.Largest ||
                (tally.Largest == entry.Largest && tally.Slot < entry.Slot))
            {
                entry.Largest = tally.Largest;
                entry.Slot = tally.Slot;
                entry.Anchor = states[tally.Slot].MapIndex;
            }
        }
        if (native) KernelTelemetry.EndApply(census?.Ready == true ? KernelId.DemographyCensus : KernelId.CultureCounts, apply);
    }

    internal static int CountManaged(PopulationSoA soa, Span<CultureCount> counts, Span<ushort> order)
    {
        counts.Clear();
        int seen = 0;
        var ids = soa.CultureId;
        var sizes = soa.Size;
        for (int slot = 0; slot < soa.StateCount; slot++)
        {
            soa.TryGetStateSlice(slot, out var off, out var len);
            var cultures = ids.Slice(off, len);
            var population = sizes.Slice(off, len);
            for (int i = 0; i < len; i++)
            {
                long size = population[i];
                if (size <= 0) continue;
                ushort id = cultures[i] < counts.Length ? cultures[i] : (ushort)0;
                ref var tally = ref counts[id];
                tally.People = unchecked(tally.People + size);
                if (size <= tally.Largest) continue;
                if (tally.Largest == 0) order[seen++] = id;
                tally.Largest = size;
                tally.Slot = slot;
            }
        }
        return seen;
    }

    /// <summary>Whether a people is one this country is for: its own by the catalogue or by its founding, or the one it declares.</summary>
    internal static bool Own(Nation nation, string people)
    {
        if (nation is null) return false;
        if (!string.IsNullOrEmpty(nation.DeclaredCulture) && string.Equals(nation.DeclaredCulture, people, StringComparison.OrdinalIgnoreCase)) return true;
        return DemographyCatalog.PrimarySet(nation.Tag) is { } primary && primary.Contains(people);
    }

    /// <summary>One thread's scratch: the region's groups numbered by people, faith and the pair of them.</summary>
    private sealed class Scratch
    {
        public const int RetainedCapacity = 256;

        public readonly Dictionary<ushort, int> Cultures = new();
        public readonly Dictionary<ushort, int> Faiths = new();
        public readonly Dictionary<long, int> Pairs = new();
        public readonly List<string> CultureNames = new();
        // By group: its size as the region came in, its pair, the next group of the same pair.
        public long[] Size;
        public int[] Pair, Next;
        // By pair: its people, its faith, its first and last group, its largest group, its total.
        public int[] PairCulture, PairFaith, PairFirst, PairLast, PairBest;
        public long[] PairTotal;
        // By people: its total here, its largest pair, whether it stays. By faith: where its leavers go.
        public long[] CultureTotal;
        public int[] CultureBest, FaithBest;
        public bool[] CultureKept;

        public Scratch(bool retainBuffers)
        {
            if (retainBuffers) Allocate(RetainedCapacity, pooled: false);
        }

        public void Rent(int groups) => Allocate(groups, pooled: true);

        private void Allocate(int size, bool pooled)
        {
            T[] Buffer<T>() => pooled ? ArrayPool<T>.Shared.Rent(size) : new T[size];
            Size = Buffer<long>();
            Pair = Buffer<int>();
            Next = Buffer<int>();
            PairCulture = Buffer<int>();
            PairFaith = Buffer<int>();
            PairFirst = Buffer<int>();
            PairLast = Buffer<int>();
            PairBest = Buffer<int>();
            PairTotal = Buffer<long>();
            CultureTotal = Buffer<long>();
            CultureBest = Buffer<int>();
            FaithBest = Buffer<int>();
            CultureKept = Buffer<bool>();
        }

        public void Return()
        {
            if (Size is null) return;
            ArrayPool<long>.Shared.Return(Size); Size = null;
            ArrayPool<int>.Shared.Return(Pair); Pair = null;
            ArrayPool<int>.Shared.Return(Next); Next = null;
            ArrayPool<int>.Shared.Return(PairCulture); PairCulture = null;
            ArrayPool<int>.Shared.Return(PairFaith); PairFaith = null;
            ArrayPool<int>.Shared.Return(PairFirst); PairFirst = null;
            ArrayPool<int>.Shared.Return(PairLast); PairLast = null;
            ArrayPool<int>.Shared.Return(PairBest); PairBest = null;
            ArrayPool<long>.Shared.Return(PairTotal); PairTotal = null;
            ArrayPool<long>.Shared.Return(CultureTotal); CultureTotal = null;
            ArrayPool<int>.Shared.Return(CultureBest); CultureBest = null;
            ArrayPool<int>.Shared.Return(FaithBest); FaithBest = null;
            ArrayPool<bool>.Shared.Return(CultureKept); CultureKept = null;
        }
    }

    // Keep ordinary buffers on the worker. Large regions rent their arrays for one pass.
    [ThreadStatic] private static Scratch _scratch;
    [ThreadStatic] private static Scratch _largeScratch;

    /// <summary>
    /// Every region now, in the campaign's order, and every kind of sliver whatever week it is:
    /// what the weekly cycle does a stage at a time and a year round, for a test and for the
    /// bench. Returns how many groups went.
    /// </summary>
    public static int FoldWorld(Campaign campaign)
    {
        if (!Enabled(campaign)) return 0;
        campaign.NationsByMapIndex();
        var shield = Prepare(campaign);
        var soa = campaign.Population;
        var before = campaign.FoldedGroups;
        var states = campaign.States;
        for (var slot = 0; slot < states.Count; slot++)
        {
            var state = states[slot];
            if (state is null || state.Unclaimed || state.Population <= 0) continue;
            if (!soa.TryGetStateSlice(slot, out var offset, out var count) || count == 0) continue;
            if (FoldSliceArrays(campaign, state, shield, peoplesToo: true, soa,
                    soa.RawCultureId, soa.RawReligionId, soa.RawProfessionId, soa.RawClassAndSector,
                    soa.RawSize, soa.RawEmployment, soa.RawWealth, soa.RawStandardOfLiving, soa.RawRadicalism,
                    offset, count, out var live))
            {
                var delta = soa.UpdateStateSliceCountParallelSafe(slot, live);
                soa.ApplyLiveCountDelta(delta);
                soa.MarkStateModifiedBySoa(slot);
            }
        }
        soa.CompactIfHighSlackPublic();
        return (int)(campaign.FoldedGroups - before);
    }

    /// <summary>
    /// Whether this is the week a region's slivers of a faith and of a people are looked at
    /// (Defines.FoldPeopleEveryWeeks): one week in so many, and a different one for each region,
    /// so the year's folding is not all on one day.
    /// </summary>
    internal static bool PeoplesTurn(Campaign campaign, ScenarioState state)
    {
        var every = Math.Max(1, campaign.Defines.FoldPeopleEveryWeeks);
        if (every == 1) return true;
        var week = campaign.ElapsedDays / Math.Max(1, campaign.Defines.EconomyTickDays);
        return ((week + state.MapIndex) % every + every) % every == 0;
    }

    /// <param name="peoplesToo">False in a week that is not this region's turn: only trades are folded.</param>
    internal static bool FoldRegion(Campaign campaign, ScenarioState state, Shield shield, bool peoplesToo = true)
    {
        if (campaign is null || state is null) return false;
        var soa = campaign.Population;
        soa.EnsureBound(campaign.States);
        var slot = soa.GetStateSlotByMapIndex(state.MapIndex);
        if (slot < 0) return false;
        soa.FlushExposedState(slot, state);
        if (!soa.TryGetStateSlice(slot, out var offset, out var count) || count == 0) return false;
        if (!FoldSliceArrays(campaign, state, shield, peoplesToo, soa,
                soa.RawCultureId, soa.RawReligionId, soa.RawProfessionId, soa.RawClassAndSector,
                soa.RawSize, soa.RawEmployment, soa.RawWealth, soa.RawStandardOfLiving, soa.RawRadicalism,
                offset, count, out var live))
            return false;
        var delta = soa.UpdateStateSliceCountParallelSafe(slot, live);
        soa.ApplyLiveCountDelta(delta);
        soa.MarkStateModifiedBySoa(slot);
        return true;
    }

    internal static bool FoldSliceArrays(
        Campaign campaign, ScenarioState state, Shield shield, bool peoplesToo, PopulationSoA soa,
        ushort[] cul, ushort[] rel, ushort[] pro, byte[] cs, long[] sizeArr,
        float[] emp, float[] wlth, float[] sol, float[] rad,
        int offset, int count, out int outNewCount)
    {
        outNewCount = count;
        var defines = campaign.Defines;
        if (count < Math.Max(2, defines.FoldMinRegionGroups)) return false;

        long population = 0, smallest = long.MaxValue;
        for (var i = 0; i < count; i++)
        {
            var sz = sizeArr[offset + i];
            if (sz <= 0) continue;
            population += sz;
            if (sz < smallest) smallest = sz;
        }
        if (population <= 0) return false;

        // Tighten micro-trade folding in bloated regions (>=32 groups) cleanly without moving protected peoples.
        var rawTradeLimit = Math.Min(TradeCap(defines), (long)(defines.FoldTradeSliverShare * (double)population));
        var tradeLimit = count >= 32 && TradeCap(defines) > 0 ? Math.Max(rawTradeLimit, 64L) : rawTradeLimit;
        var peopleLimit = peoplesToo ? Math.Min(PeopleCap(defines), (long)(defines.FoldPeopleSliverShare * (double)population)) : 0;
        const int MaxRegionPopulationGroups = 64;
        if (smallest > tradeLimit && smallest > peopleLimit && count <= MaxRegionPopulationGroups) return false;

        var pooled = count > Scratch.RetainedCapacity;
        var s = pooled
            ? _largeScratch ??= new Scratch(retainBuffers: false)
            : _scratch ??= new Scratch(retainBuffers: true);
        if (pooled) s.Rent(count);
        try
        {
            s.Cultures.Clear(); s.Faiths.Clear(); s.Pairs.Clear(); s.CultureNames.Clear();
            var pairs = 0;
            ushort lastCid = ushort.MaxValue, lastRid = ushort.MaxValue;
            int cultureId = -1, faithId = -1;
            for (var i = 0; i < count; i++)
            {
                var idx = offset + i;
                var sz = sizeArr[idx];
                s.Size[i] = sz;
                s.Next[i] = -1;
                if (sz <= 0) { s.Pair[i] = -1; continue; }
                var cid = cul[idx];
                if (cultureId < 0 || cid != lastCid)
                {
                    lastCid = cid;
                    if (!s.Cultures.TryGetValue(cid, out cultureId))
                    {
                        s.Cultures[cid] = cultureId = s.Cultures.Count;
                        s.CultureNames.Add(soa.GetCulture(cid));
                        s.CultureTotal[cultureId] = 0;
                        s.CultureBest[cultureId] = -1;
                    }
                }
                var rid = rel[idx];
                if (faithId < 0 || rid != lastRid)
                {
                    lastRid = rid;
                    if (!s.Faiths.TryGetValue(rid, out faithId)) s.Faiths[rid] = faithId = s.Faiths.Count;
                }
                var key = ((long)cultureId << 20) | (uint)faithId;
                if (!s.Pairs.TryGetValue(key, out var pair))
                {
                    s.Pairs[key] = pair = pairs++;
                    s.PairCulture[pair] = cultureId;
                    s.PairFaith[pair] = faithId;
                    s.PairFirst[pair] = i;
                    s.PairBest[pair] = i;
                    s.PairTotal[pair] = 0;
                }
                else s.Next[s.PairLast[pair]] = i;
                s.PairLast[pair] = i;
                s.Pair[i] = pair;
                s.PairTotal[pair] += sz;
                if (sz > s.Size[s.PairBest[pair]]) s.PairBest[pair] = i;
                s.CultureTotal[cultureId] += sz;
            }

            var folded = 0;
            long tradePeople = 0, faithPeople = 0, culturePeople = 0;

            if (tradeLimit > 0 && smallest <= tradeLimit)
            {
                for (var i = 0; i < count; i++)
                {
                    var sz = s.Size[i];
                    if (sz <= 0 || sz > tradeLimit) continue;
                    var pair = s.Pair[i];
                    var best = s.PairBest[pair];
                    if (best == i) continue;
                    var myCs = cs[offset + i];
                    var myClass = myCs & 0x0F;
                    var mySector = myCs >> 4;
                    var host = -1;
                    var sameSector = -1;
                    for (var j = s.PairFirst[pair]; j >= 0; j = s.Next[j])
                    {
                        if (j == i || s.Size[j] <= tradeLimit) continue;
                        var jCs = cs[offset + j];
                        if ((jCs & 0x0F) != myClass) continue;
                        if (host < 0 || s.Size[j] > s.Size[host]) host = j;
                        if ((jCs >> 4) == mySector && (sameSector < 0 || s.Size[j] > s.Size[sameSector])) sameSector = j;
                    }
                    if (sameSector >= 0) host = sameSector;
                    if (host < 0) host = best;
                    MergeSoA(sizeArr, emp, wlth, sol, rad, offset + host, offset + i);
                    tradePeople += sz;
                    folded++;
                }
            }

            if (peopleLimit > 0)
            {
                var any = false;
                for (var pair = 0; pair < pairs && !any; pair++) any = s.PairTotal[pair] <= peopleLimit;
                if (any)
                {
                    for (var pair = 0; pair < pairs; pair++)
                    {
                        var culture = s.PairCulture[pair];
                        var best = s.CultureBest[culture];
                        if (best < 0 || s.PairTotal[pair] > s.PairTotal[best]) s.CultureBest[culture] = pair;
                    }
                    for (var pair = 0; pair < pairs; pair++)
                    {
                        if (s.PairTotal[pair] > peopleLimit) continue;
                        var into = s.CultureBest[s.PairCulture[pair]];
                        if (into == pair) continue;
                        var moved = s.PairTotal[pair];
                        folded += PourSoA(s, pro, cs, sizeArr, emp, wlth, sol, rad, offset, pair, into);
                        s.PairTotal[into] += moved;
                        s.PairTotal[pair] = 0;
                        faithPeople += moved;
                    }

                    var owner = campaign.NationsByMapIndex().GetValueOrDefault(state.NationMapIndex);
                    var keep = Math.Max(0, defines.FoldKeepCulturePeople);
                    var ofPeople = Math.Clamp(defines.FoldPeopleSliverOfPeople, 0f, 1f);
                    var cultures = s.CultureNames.Count;
                    var leaving = false;
                    for (var culture = 0; culture < cultures; culture++)
                    {
                        var kept = s.CultureTotal[culture] > peopleLimit;
                        if (!kept)
                        {
                            var name = s.CultureNames[culture];
                            kept = name.Length == 0 || Own(owner, name) ||
                                   !shield.World.TryGetValue(name, out var world) || world.People < keep ||
                                   world.Anchor == state.MapIndex || world.Anchor < 0 ||
                                   s.CultureTotal[culture] > (long)(world.People * (double)ofPeople);
                            if (!kept) kept = shield.Protected(state.MapIndex, name);
                        }
                        s.CultureKept[culture] = kept;
                        if (!kept) leaving = true;
                    }
                    if (leaving)
                    {
                        var faiths = s.Faiths.Count;
                        for (var faith = 0; faith < faiths; faith++) s.FaithBest[faith] = -1;
                        var largest = -1;
                        for (var pair = 0; pair < pairs; pair++)
                        {
                            if (s.PairTotal[pair] <= 0 || !s.CultureKept[s.PairCulture[pair]]) continue;
                            var faith = s.PairFaith[pair];
                            if (s.FaithBest[faith] < 0 || s.PairTotal[pair] > s.PairTotal[s.FaithBest[faith]]) s.FaithBest[faith] = pair;
                            if (largest < 0 || s.PairTotal[pair] > s.PairTotal[largest]) largest = pair;
                        }
                        if (largest >= 0)
                        {
                            for (var culture = 0; culture < cultures; culture++)
                            {
                                if (s.CultureKept[culture]) continue;
                                var pair = s.CultureBest[culture];
                                if (pair < 0 || s.PairTotal[pair] <= 0) continue;
                                var into = s.FaithBest[s.PairFaith[pair]];
                                if (into < 0) into = largest;
                                var moved = s.PairTotal[pair];
                                folded += PourSoA(s, pro, cs, sizeArr, emp, wlth, sol, rad, offset, pair, into);
                                culturePeople += moved;
                            }
                        }
                    }
                }
            }

            if (count > MaxRegionPopulationGroups &&
                defines.FoldSliverGroups &&
                (defines.FoldTradeSliverPeople > 0 || defines.FoldPeopleSliverPeople > 0))
            {
                folded += CapRegionPopulationGroupsSoA(campaign, state, shield, soa,
                    cul, rel, sizeArr, emp, wlth, sol, rad, offset, count, MaxRegionPopulationGroups,
                    ref tradePeople, ref faithPeople, ref culturePeople);
            }

            // Compact emptied rows in place inside the region's slice.
            var write = 0;
            for (var i = 0; i < count; i++)
            {
                if (sizeArr[offset + i] <= 0) continue;
                if (write != i)
                {
                    var dst = offset + write;
                    var src = offset + i;
                    cul[dst] = cul[src];
                    rel[dst] = rel[src];
                    pro[dst] = pro[src];
                    cs[dst] = cs[src];
                    sizeArr[dst] = sizeArr[src];
                    emp[dst] = emp[src];
                    wlth[dst] = wlth[src];
                    sol[dst] = sol[src];
                    rad[dst] = rad[src];
                }
                write++;
            }
            outNewCount = write;

            if (folded == 0 && write == count) return false;
            if (folded > 0)
            {
                MovementRules.MarkPeopleStateDirty(campaign, state);
                System.Threading.Interlocked.Add(ref campaign.FoldedGroups, folded);
                System.Threading.Interlocked.Add(ref campaign.FoldedTradePeople, tradePeople);
                System.Threading.Interlocked.Add(ref campaign.FoldedFaithPeople, faithPeople);
                System.Threading.Interlocked.Add(ref campaign.FoldedCulturePeople, culturePeople);
            }
            return true;
        }
        finally
        {
            if (pooled) s.Return();
        }
    }

    private sealed class PairIgnoreCaseComparer : IEqualityComparer<(string Culture, string Religion)>
    {
        public static readonly PairIgnoreCaseComparer Instance = new();
        public bool Equals((string Culture, string Religion) x, (string Culture, string Religion) y) =>
            string.Equals(x.Culture, y.Culture, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(x.Religion, y.Religion, StringComparison.OrdinalIgnoreCase);
        public int GetHashCode((string Culture, string Religion) obj) =>
            HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Culture ?? ""),
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Religion ?? ""));
    }

    [ThreadStatic] private static List<int> _capVictims;
    [ThreadStatic] private static Dictionary<uint, int> _capPairBest;
    [ThreadStatic] private static Dictionary<ushort, int> _capCultureBest;
    [ThreadStatic] private static Dictionary<ushort, long> _capCultureTotal;
    [ThreadStatic] private static Dictionary<ushort, bool> _capCultureProtected;
    [ThreadStatic] private static Dictionary<ushort, int> _capFaithBest;

    private static int CapRegionPopulationGroupsSoA(
        Campaign campaign, ScenarioState state, Shield shield, PopulationSoA soa,
        ushort[] cul, ushort[] rel, long[] sizeArr,
        float[] emp, float[] wlth, float[] sol, float[] rad,
        int offset, int count, int maxGroups,
        ref long tradePeople, ref long faithPeople, ref long culturePeople)
    {
        var live = 0;
        for (var i = 0; i < count; i++)
            if (sizeArr[offset + i] > 0) live++;
        if (live <= maxGroups) return 0;

        var folded = 0;
        var victims = _capVictims ??= new List<int>(count);

        int CompareVictims(int a, int b)
        {
            var sa = sizeArr[offset + a];
            var sb = sizeArr[offset + b];
            var cmp = sa.CompareTo(sb);
            return cmp != 0 ? cmp : a.CompareTo(b);
        }

        // Phase A: O(n log n) — fold smallest trade splinters within the same (Culture, Religion) pair first.
        var pairBest = _capPairBest ??= new Dictionary<uint, int>();
        pairBest.Clear();
        for (var i = 0; i < count; i++)
        {
            var sz = sizeArr[offset + i];
            if (sz <= 0) continue;
            var key = ((uint)cul[offset + i] << 16) | rel[offset + i];
            if (!pairBest.TryGetValue(key, out var cur) || sz > sizeArr[offset + cur])
                pairBest[key] = i;
        }
        victims.Clear();
        for (var i = 0; i < count; i++)
        {
            if (sizeArr[offset + i] <= 0) continue;
            var key = ((uint)cul[offset + i] << 16) | rel[offset + i];
            if (i != pairBest[key]) victims.Add(i);
        }
        if (victims.Count > 0)
        {
            victims.Sort(CompareVictims);
            var take = Math.Min(live - maxGroups, victims.Count);
            for (var vi = 0; vi < take; vi++)
            {
                var idx = victims[vi];
                var sz = sizeArr[offset + idx];
                var host = pairBest[((uint)cul[offset + idx] << 16) | rel[offset + idx]];
                MergeSoA(sizeArr, emp, wlth, sol, rad, offset + host, offset + idx);
                tradePeople += sz;
                folded++;
                live--;
            }
        }

        // Phase B: O(n log n) — fold smallest secondary faith splinters within the same Culture.
        if (live > maxGroups && campaign.Defines.FoldPeopleSliverPeople > 0)
        {
            var cultureBest = _capCultureBest ??= new Dictionary<ushort, int>();
            cultureBest.Clear();
            for (var i = 0; i < count; i++)
            {
                var sz = sizeArr[offset + i];
                if (sz <= 0) continue;
                var c = cul[offset + i];
                if (!cultureBest.TryGetValue(c, out var cur) || sz > sizeArr[offset + cur])
                    cultureBest[c] = i;
            }
            victims.Clear();
            for (var i = 0; i < count; i++)
            {
                if (sizeArr[offset + i] <= 0) continue;
                if (i != cultureBest[cul[offset + i]]) victims.Add(i);
            }
            if (victims.Count > 0)
            {
                victims.Sort(CompareVictims);
                var take = Math.Min(live - maxGroups, victims.Count);
                for (var vi = 0; vi < take; vi++)
                {
                    var idx = victims[vi];
                    var sz = sizeArr[offset + idx];
                    var host = cultureBest[cul[offset + idx]];
                    MergeSoA(sizeArr, emp, wlth, sol, rad, offset + host, offset + idx);
                    faithPeople += sz;
                    folded++;
                    live--;
                }
            }
        }

        // Phase C: O(n log n) — fold smallest non-immune secondary culture groups while preserving Own/Anchor/Movement/Home/Keep.
        if (live > maxGroups && campaign.Defines.FoldPeopleSliverPeople > 0)
        {
            var owner = campaign.NationsByMapIndex().GetValueOrDefault(state.NationMapIndex);
            var keep = Math.Max(0, campaign.Defines.FoldKeepCulturePeople);
            var ofPeople = Math.Clamp(campaign.Defines.FoldPeopleSliverOfPeople, 0f, 1f);

            var cTotals = _capCultureTotal ??= new Dictionary<ushort, long>();
            var cProtected = _capCultureProtected ??= new Dictionary<ushort, bool>();
            var faithBest = _capFaithBest ??= new Dictionary<ushort, int>();
            cTotals.Clear();
            cProtected.Clear();
            faithBest.Clear();

            var largestIdx = -1;
            long largestSize = -1;
            for (var i = 0; i < count; i++)
            {
                var sz = sizeArr[offset + i];
                if (sz <= 0) continue;
                var cid = cul[offset + i];
                cTotals[cid] = cTotals.GetValueOrDefault(cid) + sz;
                if (sz > largestSize) { largestSize = sz; largestIdx = i; }
            }

            foreach (var (cid, totalInState) in cTotals)
            {
                var cKey = soa.GetCulture(cid);
                var prot = string.IsNullOrEmpty(cKey) || Own(owner, cKey);
                if (!prot && shield.World.TryGetValue(cKey, out var world))
                {
                    if (world.People < keep || world.Anchor == state.MapIndex || world.Anchor < 0 ||
                        totalInState > (long)(world.People * (double)ofPeople))
                        prot = true;
                }
                else if (!prot)
                {
                    prot = true;
                }
                if (!prot) prot = shield.Protected(state.MapIndex, cKey);
                cProtected[cid] = prot;
            }

            victims.Clear();
            for (var i = 0; i < count; i++)
            {
                var sz = sizeArr[offset + i];
                if (sz <= 0) continue;
                var prot = cProtected.GetValueOrDefault(cul[offset + i], true);
                if (prot)
                {
                    var r = rel[offset + i];
                    if (!faithBest.TryGetValue(r, out var fb) || sz > sizeArr[offset + fb])
                        faithBest[r] = i;
                }
                else if (i != largestIdx)
                {
                    victims.Add(i);
                }
            }

            if (largestIdx >= 0 && victims.Count > 0)
            {
                victims.Sort(CompareVictims);
                var take = Math.Min(live - maxGroups, victims.Count);
                for (var vi = 0; vi < take; vi++)
                {
                    var idx = victims[vi];
                    var sz = sizeArr[offset + idx];
                    if (sz <= 0) continue;
                    var host = faithBest.TryGetValue(rel[offset + idx], out var fb) ? fb : largestIdx;
                    MergeSoA(sizeArr, emp, wlth, sol, rad, offset + host, offset + idx);
                    culturePeople += sz;
                    folded++;
                    live--;
                }
            }
        }
        return folded;
    }

    private static int PourSoA(
        Scratch s, ushort[] pro, byte[] cs, long[] sizeArr,
        float[] emp, float[] wlth, float[] sol, float[] rad,
        int offset, int from, int into)
    {
        var poured = 0;
        for (var i = s.PairFirst[from]; i >= 0; i = s.Next[i])
        {
            var sz = sizeArr[offset + i];
            if (sz <= 0) continue;
            var myClass = cs[offset + i] & 0x0F;
            var myPro = pro[offset + i];
            var host = -1;
            var sameClass = -1;
            for (var j = s.PairFirst[into]; j >= 0; j = s.Next[j])
            {
                var jSz = sizeArr[offset + j];
                if (jSz <= 0 || (cs[offset + j] & 0x0F) != myClass) continue;
                if (pro[offset + j] == myPro) { host = j; break; }
                if (sameClass < 0 || jSz > sizeArr[offset + sameClass]) sameClass = j;
            }
            if (host < 0) host = sameClass;
            if (host < 0) host = s.PairBest[into];
            MergeSoA(sizeArr, emp, wlth, sol, rad, offset + host, offset + i);
            poured++;
        }
        return poured;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void MergeSoA(
        long[] sizeArr, float[] emp, float[] wlth, float[] sol, float[] rad,
        int hostIdx, int goneIdx)
    {
        var hostSize = sizeArr[hostIdx];
        var goneSize = sizeArr[goneIdx];
        var total = hostSize + goneSize;
        if (total > 0)
        {
            var share = goneSize / (double)total;
            emp[hostIdx] = (float)(emp[hostIdx] + (emp[goneIdx] - emp[hostIdx]) * share);
            wlth[hostIdx] = (float)(wlth[hostIdx] + (wlth[goneIdx] - wlth[hostIdx]) * share);
            sol[hostIdx] = (float)(sol[hostIdx] + (sol[goneIdx] - sol[hostIdx]) * share);
            rad[hostIdx] = (float)(rad[hostIdx] + (rad[goneIdx] - rad[hostIdx]) * share);
        }
        sizeArr[hostIdx] = total;
        sizeArr[goneIdx] = 0;
    }
}
