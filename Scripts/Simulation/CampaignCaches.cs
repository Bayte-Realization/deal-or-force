using System;
using System.Buffers;
using System.Collections.Generic;
using System.Threading;
using Equativ.RoaringBitmaps;
using ZeroAlloc.Collections;

namespace DealOrForce.Simulation;

public sealed partial class Campaign
{
    /// <summary>
    /// Instance-owned transient caches derived from this campaign's state and topology.
    /// Keeping derived tables on the <see cref="Campaign"/> instance prevents closed
    /// campaigns from remaining pinned in static globals and isolates concurrent worlds.
    /// </summary>
    internal readonly CampaignCaches Caches = new();
}

/// <summary>
/// Container of lazily initialized derived caches owned by a single <see cref="Campaign"/>.
/// Every slot is non-persisted and safe to drop or rebuild from authoritative campaign data.
/// </summary>
internal sealed partial class CampaignCaches
{
    private AiStrategyPostureCache _aiStrategyPosture;
    private AiTemperamentCache _aiTemperament;
    private StateLandProvinceTotalsCache _stateLandTotals;
    private FormableFoundationCache _formableFoundation;
    private FormableRestorationCache _formableRestorations;
    private ArmyGroupIndexCache _armyGroupIndex;
    private MovementStateIndexCache _movementStates;
    private PeacefulFormationCache _peacefulFormation;
    private SecularFrontierCache _secularFrontier;
    private ExclaveSurveyCache _exclaves;
    private WaterfrontRegionCache _waterfrontRegions;
    private ArmyDispositionCache _armyDisposition;
    private CorridorPoreCache _corridorPores;
    private CoupNationMapCache _coupNationMap;
    private SecessionAdjacencyCache _secession;
    private ShipbuildingSlipwaysCache _shipbuildingSlipways;
    private SupportEnabledMemoCache _supportEnabledMemo;
    private SupportStepCache _supportStep;
    private SupportPassCache _supportPass;
    private RelationDormancy.SweepScratch _relationSweep;
    private ProtectorIndex _protectors;
    private CountryNames.DisplayNameCache _snapshotNames;
    private OwnedProvincesBitmapCache _ownedProvinceBitmaps;

    public AiStrategyPostureCache AiStrategyPosture => LazyInitializer.EnsureInitialized(ref _aiStrategyPosture)!;
    public AiTemperamentCache AiTemperament => LazyInitializer.EnsureInitialized(ref _aiTemperament)!;
    public StateLandProvinceTotalsCache StateLandTotals => LazyInitializer.EnsureInitialized(ref _stateLandTotals)!;
    public FormableFoundationCache FormableFoundation => LazyInitializer.EnsureInitialized(ref _formableFoundation)!;
    public FormableRestorationCache FormableRestorations => LazyInitializer.EnsureInitialized(ref _formableRestorations)!;
    public ArmyGroupIndexCache ArmyGroupIndex => LazyInitializer.EnsureInitialized(ref _armyGroupIndex)!;
    public MovementStateIndexCache MovementStates => LazyInitializer.EnsureInitialized(ref _movementStates)!;
    public PeacefulFormationCache PeacefulFormation => LazyInitializer.EnsureInitialized(ref _peacefulFormation)!;
    public SecularFrontierCache SecularFrontier => LazyInitializer.EnsureInitialized(ref _secularFrontier)!;
    public ExclaveSurveyCache Exclaves => LazyInitializer.EnsureInitialized(ref _exclaves)!;
    public WaterfrontRegionCache WaterfrontRegions => LazyInitializer.EnsureInitialized(ref _waterfrontRegions)!;
    public ArmyDispositionCache ArmyDisposition => LazyInitializer.EnsureInitialized(ref _armyDisposition)!;
    public CorridorPoreCache CorridorPores => LazyInitializer.EnsureInitialized(ref _corridorPores)!;
    public CoupNationMapCache CoupNationMap => LazyInitializer.EnsureInitialized(ref _coupNationMap)!;
    public SecessionAdjacencyCache Secession => LazyInitializer.EnsureInitialized(ref _secession)!;
    public ShipbuildingSlipwaysCache ShipbuildingSlipways => LazyInitializer.EnsureInitialized(ref _shipbuildingSlipways)!;
    public SupportEnabledMemoCache SupportEnabledMemo => LazyInitializer.EnsureInitialized(ref _supportEnabledMemo)!;
    public SupportStepCache SupportStep => LazyInitializer.EnsureInitialized(ref _supportStep)!;
    public SupportPassCache SupportPass => LazyInitializer.EnsureInitialized(ref _supportPass)!;
    public RelationDormancy.SweepScratch RelationSweep => LazyInitializer.EnsureInitialized(ref _relationSweep)!;
    public ProtectorIndex Protectors => LazyInitializer.EnsureInitialized(ref _protectors)!;
    public CountryNames.DisplayNameCache SnapshotNames => LazyInitializer.EnsureInitialized(ref _snapshotNames)!;
    public OwnedProvincesBitmapCache OwnedProvinceBitmaps => LazyInitializer.EnsureInitialized(ref _ownedProvinceBitmaps)!;

    // ------------------------------------------------------------------ lock-free slots ----
    //
    // The caches below are read by the workers of the parallel passes and by the serial stages
    // alike, tens of thousands of times a day, and used to take a lock on every read. They now
    // read without one. They all rest on one fact of the tick (DeterministicParallel): nothing
    // a cache is keyed by - the day, the hour, a map revision, the ownership or capital
    // revision, the number of groups - changes while a parallel pass runs, because no worker
    // writes to the world. So within one pass every thread asks under the same key, a table is
    // switched to a new key at most once per pass (by the first thread that meets the key, under
    // the gate), and a reader that has seen its key on a published table reads a table nobody is
    // writing to. Between passes the pool's barrier orders everything.
    //
    // What one thread stores in a slot is what any other would have stored there: each value is
    // a function of the world under that key (a survey, a character, a bitmap), so two workers
    // racing on the same slot write the same answer and the world comes out the same whoever
    // wins. Nothing here is walked in hash order: slots are read by index or by key.
    //
    // Slots live in segments of 256 that are made once (by compare-and-swap) and never moved,
    // so a store is never lost to a table being copied while it grows. Two tables are kept per
    // cache and taken in turn: switching to a new key clears the one that was current two keys
    // ago, and nothing is allocated once both have the segments the world needs.

    /// <summary>
    /// A table of slots by country index (a map flag or an id, below 65,536), good for one key.
    /// <typeparamref name="T"/> is a class: a slot is published by one reference write, so a
    /// reader sees a whole value or none.
    /// </summary>
    internal sealed class KeyedSlots<T> where T : class
    {
        internal const int SegmentBits = 8;
        internal const int SegmentSize = 1 << SegmentBits;

        public ProvinceTopology Map;
        public int KeyA = int.MinValue, KeyB = int.MinValue;
        public readonly T[][] Segments = new T[(ushort.MaxValue + 1) >> SegmentBits][];

        public bool Is(ProvinceTopology map, int keyA, int keyB) =>
            ReferenceEquals(Map, map) && KeyA == keyA && KeyB == keyB;

        public T Get(int index) =>
            (uint)index <= ushort.MaxValue && Volatile.Read(ref Segments[index >> SegmentBits]) is { } segment
                ? Volatile.Read(ref segment[index & (SegmentSize - 1)])
                : null;

        public void Set(int index, T value)
        {
            if ((uint)index > ushort.MaxValue) return;
            ref var slot = ref Segments[index >> SegmentBits];
            var segment = Volatile.Read(ref slot);
            if (segment is null)
            {
                var made = new T[SegmentSize];
                segment = Interlocked.CompareExchange(ref slot, made, null) ?? made;
            }
            Volatile.Write(ref segment[index & (SegmentSize - 1)], value);
        }

        public void Reset(ProvinceTopology map, int keyA, int keyB)
        {
            foreach (var segment in Segments)
                if (segment is not null) Array.Clear(segment);
            Map = map;
            KeyA = keyA;
            KeyB = keyB;
        }
    }

    /// <summary>Two <see cref="KeyedSlots{T}"/> taken in turn, the current one read and written without a lock.</summary>
    internal sealed class SlotTables<T> where T : class
    {
        private readonly object _gate = new();
        private readonly KeyedSlots<T>[] _tables = { new(), new() };
        private int _turn;
        private volatile KeyedSlots<T> _current;

        public T Get(ProvinceTopology map, int keyA, int keyB, int index)
        {
            var table = _current;
            return table is not null && table.Is(map, keyA, keyB) ? table.Get(index) : null;
        }

        public void Set(ProvinceTopology map, int keyA, int keyB, int index, T value)
        {
            var table = _current;
            if (table is null || !table.Is(map, keyA, keyB)) table = Switch(map, keyA, keyB);
            table.Set(index, value);
        }

        /// <summary>The first thread to meet a new key makes the table of two keys ago its table.</summary>
        private KeyedSlots<T> Switch(ProvinceTopology map, int keyA, int keyB)
        {
            lock (_gate)
            {
                var table = _current;
                if (table is not null && table.Is(map, keyA, keyB)) return table;
                _turn ^= 1;
                table = _tables[_turn];
                table.Reset(map, keyA, keyB);
                _current = table;
                return table;
            }
        }
    }

    internal sealed class OwnedProvincesBitmapCache
    {
        private readonly SlotTables<RoaringBitmap> _byOwner = new();

        public RoaringBitmap ForOwner(Campaign campaign, int nationMapIndex)
        {
            var map = campaign?.ProvinceMap;
            if (map is null || nationMapIndex <= 0) return RoaringBitmap.Create(Array.Empty<int>());
            var revision = campaign.OwnershipRevision;
            var cached = _byOwner.Get(map, revision, 0, nationMapIndex);
            if (cached is not null) return cached;
            using var provinces = new HeapPooledList<int>(64);
            var ptn = map.ProvinceToNation;
            for (var p = 1; p <= map.ProvinceCount; p++)
                if (ptn[p] == nationMapIndex) provinces.Add(p);
            var built = provinces.Count == 0
                ? RoaringBitmap.Create(Array.Empty<int>())
                : RoaringBitmap.Create(provinces.ToArray());
            _byOwner.Set(map, revision, 0, nationMapIndex, built);
            return built;
        }
    }
    public LongRangeMovement.RepositionScratch RepositionScratch { get; } = new();

    internal sealed class AiStrategyPostureCache
    {
        public readonly object Gate = new();
        public long Hour = long.MinValue;
        public AiStrategyCatalog.Posture[] Postures = Array.Empty<AiStrategyCatalog.Posture>();
    }

    internal sealed class AiTemperamentCache
    {
        // A slot per country id, stamped with the day it was drawn for, read and written without
        // a lock (see "lock-free slots" above). The character is written before its day, so a
        // reader that sees today's stamp reads today's character; two workers drawing the same
        // country on the same day write the same four numbers.
        //
        // The slots live in segments of 256 that are made once and never moved: a character is
        // the first one drawn that day and is kept all day even if the country changes before
        // evening, so a store must never be lost to a table being copied - a second draw later
        // in the day could differ. Nothing is allocated from one day to the next.
        private const int SegmentBits = 8;
        private const int SegmentSize = 1 << SegmentBits;

        private sealed class Segment
        {
            public readonly int[] Days = CreateDays();
            public readonly DealOrForce.Simulation.AiTemperament.Character[] Characters =
                new DealOrForce.Simulation.AiTemperament.Character[SegmentSize];

            private static int[] CreateDays()
            {
                var days = new int[SegmentSize];
                Array.Fill(days, int.MinValue);
                return days;
            }
        }

        // Country ids to 65,535 (a map flag is a ushort); beyond that a country is drawn each time it is asked.
        private readonly Segment[] _segments = new Segment[(ushort.MaxValue + 1) >> SegmentBits];

        public bool TryGet(int day, int nationId, out DealOrForce.Simulation.AiTemperament.Character character)
        {
            if ((uint)(nationId >> SegmentBits) < (uint)_segments.Length &&
                Volatile.Read(ref _segments[nationId >> SegmentBits]) is { } segment &&
                Volatile.Read(ref segment.Days[nationId & (SegmentSize - 1)]) == day)
            {
                character = segment.Characters[nationId & (SegmentSize - 1)];
                return true;
            }
            character = default;
            return false;
        }

        public void Store(int day, int nationId, DealOrForce.Simulation.AiTemperament.Character character)
        {
            if ((uint)(nationId >> SegmentBits) >= (uint)_segments.Length) return;
            ref var slot = ref _segments[nationId >> SegmentBits];
            var segment = Volatile.Read(ref slot);
            if (segment is null)
            {
                var made = new Segment();
                segment = Interlocked.CompareExchange(ref slot, made, null) ?? made;
            }
            segment.Characters[nationId & (SegmentSize - 1)] = character;
            Volatile.Write(ref segment.Days[nationId & (SegmentSize - 1)], day);
        }
    }

    internal sealed class StateLandProvinceTotalsCache
    {
        public readonly object Gate = new();
        public ProvinceTopology Map;
        public int OwnershipRevision = int.MinValue;
        public Dictionary<int, int> Totals;
    }

    internal sealed class FormableFoundationCache
    {
        // One revision's entries, read without a lock: a concurrent dictionary answers a lookup
        // without one, and is only ever looked up by key (never walked). A new ownership revision
        // gets a new table; the old one is left to whoever still holds it.
        private sealed class Generation
        {
            public readonly int OwnershipRevision;
            public readonly System.Collections.Concurrent.ConcurrentDictionary<string, (HashSet<int> Provinces, Dictionary<int, int> Foundation)> Entries = new(StringComparer.Ordinal);
            public Generation(int ownershipRevision) => OwnershipRevision = ownershipRevision;
        }

        private Generation _current;

        public bool TryGet(int ownershipRevision, string definitionId, out (HashSet<int> Provinces, Dictionary<int, int> Foundation) entry)
        {
            var current = Volatile.Read(ref _current);
            if (current is not null && current.OwnershipRevision == ownershipRevision)
                return current.Entries.TryGetValue(definitionId, out entry);
            entry = default;
            return false;
        }

        public void Store(int ownershipRevision, string definitionId, (HashSet<int> Provinces, Dictionary<int, int> Foundation) entry)
        {
            var current = Volatile.Read(ref _current);
            if (current is null || current.OwnershipRevision != ownershipRevision)
            {
                var made = new Generation(ownershipRevision);
                // The first thread to meet the revision installs its table; a racer uses that one.
                var seen = Interlocked.CompareExchange(ref _current, made, current);
                current = ReferenceEquals(seen, current) ? made : seen;
                if (current.OwnershipRevision != ownershipRevision) return;
            }
            current.Entries[definitionId] = entry;
        }
    }

    internal sealed class FormableRestorationCache
    {
        public readonly object Gate = new();
        public int Day = int.MinValue;
        internal int LocaleRevision = int.MinValue;
        public int OwnershipRevision = int.MinValue;
        public int MovementRevision = int.MinValue;
        public int NationCount = -1;
        public int FallenCount = -1;
        public readonly List<FormableNation> Building = new();
        public readonly HashSet<string> LivingTags = new(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> ReunitedTags = new(StringComparer.OrdinalIgnoreCase);
        public ProvinceTopology RegionIndexMap;
        public int RegionIndexOwnershipRevision = int.MinValue;
        public int RegionIndexStateCount = -1;
        public ushort[] RegionOfProvince = Array.Empty<ushort>();
        public readonly Dictionary<string, (int[] Authored, int[] Regions)> AuthoredRegions = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<int, List<ScenarioState>> StatesByRegion = new();
        public readonly Stack<List<ScenarioState>> StateListPool = new();
        public readonly HashSet<int> BrokenRegions = new();
        public readonly HashSet<int> SeenStates = new();
        public FormableNation[] Published = Array.Empty<FormableNation>();
    }

    internal sealed class ArmyGroupIndexCache
    {
        // The groups by id for one count of groups, built whole by the first thread to meet the
        // count and then read without a lock (see "lock-free slots" above). Two indexes are taken
        // in turn, so a rebuild clears the one nobody has read since two counts ago.
        private sealed class Index
        {
            public int GroupCount = -1;
            public readonly Dictionary<int, ArmyGroup> ById = new();
        }

        private readonly object _gate = new();
        private readonly Index[] _indexes = { new(), new() };
        private int _turn;
        private volatile Index _current;

        public ArmyGroup Find(Campaign campaign, int id)
        {
            var count = campaign.ArmyGroups.Count;
            var index = _current;
            if (index is null || index.GroupCount != count) index = Build(campaign, count);
            return index.ById.TryGetValue(id, out var found) && found is not null ? found : null;
        }

        private Index Build(Campaign campaign, int count)
        {
            lock (_gate)
            {
                var index = _current;
                if (index is not null && index.GroupCount == count) return index;
                _turn ^= 1;
                index = _indexes[_turn];
                index.ById.Clear();
                foreach (var group in campaign.ArmyGroups) index.ById.TryAdd(group.Id, group);
                index.GroupCount = count;
                _current = index;
                return index;
            }
        }

        /// <summary>Called between passes when a group goes: the next question builds the index again.</summary>
        public void Invalidate() => _current = null;
    }

    internal sealed class MovementStateIndexCache
    {
        public readonly object Gate = new();
        public int MapRevision = -1;
        public int StateCount = -1;
        public readonly Dictionary<int, ScenarioState> ByMapIndex = new();
    }

    internal sealed class PeacefulFormationCache
    {
        public readonly object TerritoryGate = new();
        public ProvinceTopology TerritoryMap;
        public int TerritoryRegionLayoutRevision = int.MinValue;
        public int TerritoryStateCount = -1;
        public readonly Dictionary<string, int[]> StaticTerritory = new();
        public readonly Dictionary<string, HashSet<int>> StaticLandTerritory = new();
        public readonly Dictionary<string, int[]> Territory = new();
        public readonly Dictionary<string, HashSet<int>> LandTerritory = new();

        public readonly object RegionGate = new();
        public ProvinceTopology RegionMap;
        public int RegionLayoutRevision = int.MinValue;
        public int RegionStateCount = -1;
        public readonly Dictionary<string, int[]> Regions = new();
    }

    internal sealed class SecularFrontierCache
    {
        public readonly object Gate = new();
        /// <summary>The day <see cref="Value"/> is for, written after it: a reader that sees today reads today's value without the gate.</summary>
        public int Day = -1;
        public double Value;
        public readonly List<double> PerHeadScratch = new();
    }

    internal sealed class ExclaveSurveyCache
    {
        // A slot per country flag for one (map, ownership revision, capital revision): read and
        // written without a lock (see "lock-free slots" above). A survey is a function of the
        // map, who owns what and where the capitals are, which is the key, so two workers that
        // survey the same country under one key store the same survey.
        private readonly SlotTables<StrategicExclaves.Survey> _surveys = new();

        public bool TryGet(ProvinceTopology map, int mapRevision, int capitalRevision, int nationMapIndex, out StrategicExclaves.Survey survey)
        {
            survey = _surveys.Get(map, mapRevision, capitalRevision, nationMapIndex);
            return survey is not null;
        }

        public void Store(ProvinceTopology map, int mapRevision, int capitalRevision, int nationMapIndex, StrategicExclaves.Survey survey) =>
            _surveys.Set(map, mapRevision, capitalRevision, nationMapIndex, survey);
    }

    internal sealed class WaterfrontRegionCache
    {
        public readonly object Gate = new();
        public WaterAccess[] Access;
        public int StateCount = -1;
        public int MapRevision = -1;
        public readonly Dictionary<int, WaterAccess> ByRegion = new();
    }

    internal sealed class ArmyDispositionCache
    {
        public int Day = -1;
        public int Count = -1;
        public readonly Dictionary<int, List<Army>> ByNation = new();
        public readonly Stack<List<Army>> ListPool = new();

        public void Clear()
        {
            foreach (var list in ByNation.Values)
            {
                list.Clear();
                ListPool.Push(list);
            }
            ByNation.Clear();
            Day = -1;
            Count = -1;
        }
    }

    internal sealed class CorridorPoreCache
    {
        public int Revision = -1;
        public ProvinceTopology Map;
        public int Limit = -1;
        public ushort[] Owners = Array.Empty<ushort>();
        public ushort[] States = Array.Empty<ushort>();
        public bool[] Seen = Array.Empty<bool>();
        public readonly Queue<int> Queue = new();
        public readonly HashSet<int> Rim = new();
        public readonly Dictionary<int, HashSet<int>> Pores = new();
        public readonly Dictionary<int, List<HashSet<int>>> Components = new();
        public readonly Dictionary<int, int> FirstProvince = new();
        public readonly Dictionary<uint, int> OwnerStateCounts = new();
        /// <summary>Each cluster of this walk with the province it was started from, in walk order.</summary>
        public readonly List<(int Start, HashSet<int> Set)> Clusters = new();
        /// <summary>The last walk's sets, emptied, by the province each was started from: a piece of land
        /// takes back its own set, so a set is as large as the piece it holds. Handed to whatever piece
        /// came next, the sets all grew to the size of the largest - 2,416 of them with room for
        /// 1,090,558 provinces where the world has 9,878 (docs/PHONE_MEMORY_2026_12_RU.md).</summary>
        public readonly Dictionary<int, HashSet<int>> SpareClusters = new();
        public readonly List<List<HashSet<int>>> ComponentListPool = new();
        public bool Ready;
    }

    internal sealed class CoupNationMapCache
    {
        // The day's countries by map flag, built whole by the first thread to meet the day and
        // read without a lock (see "lock-free slots" above); two tables taken in turn.
        private sealed class Index
        {
            public int Day = int.MinValue;
            public int Count = -1;
            public Nation[] ByMapIndex = Array.Empty<Nation>();
        }

        private readonly object _gate = new();
        private readonly Index[] _indexes = { new(), new() };
        private int _turn;
        private volatile Index _current;

        public Nation NationAt(Campaign campaign, int mapIndex)
        {
            var day = campaign.ElapsedDays;
            var count = campaign.Nations.Count;
            var index = _current;
            if (index is null || index.Day != day || index.Count != count) index = Build(campaign, day, count);
            var byMapIndex = index.ByMapIndex;
            return (uint)mapIndex < (uint)byMapIndex.Length ? byMapIndex[mapIndex] : null;
        }

        private Index Build(Campaign campaign, int day, int count)
        {
            lock (_gate)
            {
                var index = _current;
                if (index is not null && index.Day == day && index.Count == count) return index;
                _turn ^= 1;
                index = _indexes[_turn];
                var top = -1;
                foreach (var nation in campaign.Nations) top = Math.Max(top, nation.MapIndex);
                if (index.ByMapIndex.Length < top + 1) index.ByMapIndex = new Nation[Math.Max(top + 1, index.ByMapIndex.Length * 2)];
                else Array.Clear(index.ByMapIndex);
                // In list order, so a flag two countries share answers with the later one, as before.
                foreach (var nation in campaign.Nations)
                    if (nation.MapIndex >= 0) index.ByMapIndex[nation.MapIndex] = nation;
                index.Day = day;
                index.Count = count;
                _current = index;
                return index;
            }
        }
    }

    internal sealed class SecessionAdjacencyCache
    {
        public ProvinceTopology Map;
        public int OwnershipRevision = int.MinValue;
        public int StateCount = -1;
        public readonly Dictionary<int, List<int>> GlobalAdjacent = new();
        public readonly Dictionary<int, ScenarioState> ByRegion = new();
        public readonly Dictionary<int, List<int>> Adjacent = new();
    }

    internal sealed class ShipbuildingSlipwaysCache
    {
        public readonly object Gate = new();
        public int Day = -1;
        public int Revision = -1;
        public ProvinceTopology Map;
        public readonly HashSet<int> HomeCoasts = new();
        public readonly Dictionary<int, float> ByNation = new();
    }

    internal sealed class SupportEnabledMemoCache
    {
        public bool Active;
        public readonly List<(string TypeId, bool Enabled)> Entries = new();
    }

    internal sealed class SupportPassCache
    {
        public readonly struct CutOffSearchKey : IEquatable<CutOffSearchKey>
        {
            public readonly int NationId;
            public readonly int At;
            public readonly int MovementMode;
            public readonly long Shut;
            public readonly int Seat;
            public readonly int FerryBits;

            public CutOffSearchKey(int nationId, int at, int movementMode, long shut, int seat, int ferryBits)
            {
                NationId = nationId;
                At = at;
                MovementMode = movementMode;
                Shut = shut;
                Seat = seat;
                FerryBits = ferryBits;
            }

            public bool Equals(CutOffSearchKey other) =>
                NationId == other.NationId && At == other.At && MovementMode == other.MovementMode &&
                Shut == other.Shut && Seat == other.Seat && FerryBits == other.FerryBits;

            public override bool Equals(object obj) => obj is CutOffSearchKey other && Equals(other);

            public override int GetHashCode() => HashCode.Combine(NationId, At, MovementMode, Shut, Seat, FerryBits);
        }

        public readonly struct PocketCutOffKey : IEquatable<PocketCutOffKey>
        {
            public readonly int NationId;
            public readonly int At;
            public readonly int MovementMode;
            public readonly long Shut;
            public readonly int Seat;

            public PocketCutOffKey(int nationId, int at, int movementMode, long shut, int seat)
            {
                NationId = nationId;
                At = at;
                MovementMode = movementMode;
                Shut = shut;
                Seat = seat;
            }

            public bool Equals(PocketCutOffKey other) =>
                NationId == other.NationId && At == other.At && MovementMode == other.MovementMode &&
                Shut == other.Shut && Seat == other.Seat;

            public override bool Equals(object obj) => obj is PocketCutOffKey other && Equals(other);

            public override int GetHashCode() => HashCode.Combine(NationId, At, MovementMode, Shut, Seat);
        }

        public readonly struct PocketCutOffEntry
        {
            public readonly ulong PassableHash;
            public readonly ulong HostileHash;
            public readonly bool HadDepartures;
            public readonly int GlobalEpoch;
            public readonly int[] WatchProvinces;
            public readonly ulong WatchStateHash;

            public PocketCutOffEntry(ulong passableHash, ulong hostileHash, bool hadDepartures,
                int globalEpoch, int[] watchProvinces, ulong watchStateHash)
            {
                PassableHash = passableHash;
                HostileHash = hostileHash;
                HadDepartures = hadDepartures;
                GlobalEpoch = globalEpoch;
                WatchProvinces = watchProvinces;
                WatchStateHash = watchStateHash;
            }
        }

        public const int MaxCutOffEntries = 512;

        public int LastWithdrawChanged;
        public readonly List<SupportFormation> MovementOrdered = new();
        public readonly List<SupportOrder> TrainOrders = new();
        public readonly Dictionary<int, float> RecoverCrowding = new();
        public readonly Dictionary<int, float> RecoverUsedByState = new();
        public readonly HashSet<int> CommandWars = new();
        public readonly Dictionary<int, bool> CommandEnemyFlies = new();
        public readonly List<SupportFormation> ExposeFlights = new();
        public readonly List<(int Province, float Latitude)> ExposeEnemyProvs = new();
        public readonly HashSet<int> ExposeOwn = new();
        public readonly HashSet<int> ExposeEnemy = new();
        public readonly HashSet<int> ExposeEnemyMaps = new();
        public readonly SupportCore.SideReach ExposeOwnReach = new();
        public readonly SupportCore.SideReach ExposeEnemyReach = new();
        public readonly List<SupportFormation> FireDue = new();
        public readonly Dictionary<int, LongRangeStrikes.Sides> FireSides = new();
        public readonly HashSet<int> ProcureAtWar = new();
        public readonly Dictionary<int, float> ProcureUsedByState = new();
        public readonly List<ScenarioState> ProcureTopRegions = new(12);
        public readonly LongRangeStrikes.Sides ProcureSides = new();

        // Cross-day memoization of failed cut-off withdrawal searches:
        // - CutOffFailed covers Air wings and large (>256 province) searches within the same global epoch.
        // - PocketCutOffFailed stores pocket-local WatchProvinces + hashes so landlocked pockets survive
        //   unrelated global wars/battles/captures cleanly with zero stale hits.
        public readonly HashSet<CutOffSearchKey> CutOffFailed = new();
        public readonly Queue<CutOffSearchKey> CutOffOrder = new();
        public readonly Dictionary<PocketCutOffKey, PocketCutOffEntry> PocketCutOffFailed = new();
        public readonly Queue<PocketCutOffKey> PocketCutOffOrder = new();
        public int CutOffGlobalEpoch;
        public ProvinceTopology CutOffMap;
        public int CutOffMapRevision = int.MinValue;
        public int CutOffWarRevision = int.MinValue;
        public int CutOffAllianceRevision = int.MinValue;
        public int CutOffProtectorVersion = int.MinValue;
        public int CutOffTreatyVersion = int.MinValue;
        public int CutOffSeaPassageRevision = int.MinValue;
        public int CutOffDestroyedCount = -1;
        public int CutOffPortDays;
        public float CutOffSeaKm;
        public float CutOffAirKm;
        public float CutOffFerryFactor;
        public float CutOffFerryMin;
        public float CutOffFerryMax;
        public float CutOffSlackKm;
        public ulong[] CutOffBattleWords = Array.Empty<ulong>();
        public int CutOffBattleWordCount;
    }
}
