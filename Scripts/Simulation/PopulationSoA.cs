using System;
using System.Buffers;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace DealOrForce.Simulation;

public sealed partial class Campaign
{
    /// <summary>Contiguous Structure-of-Arrays backing store for all regional population cohorts.</summary>
    public readonly PopulationSoA Population = new();
}

/// <summary>
/// Contiguous Structure-of-Arrays (SoA) population store synchronized lazily and transparently
/// with legacy <see cref="ScenarioState.PopulationGroups"/> lists.
/// Weekly demography, micro-group folding, binary save/load (BDF3), and SIMD kernels read and
/// mutate these flat typed arrays directly without allocating 200k+ managed heap objects.
/// </summary>
public sealed class PopulationSoA
{
    private const int InitialRowCapacity = 1024;
    private const int InitialStateCapacity = 64;

    private int _count;
    private int _liveCount;
    private int _stateCount;
    private int _globalRevision = 1;

    private int[] _stateMapIndex = Array.Empty<int>();
    private ushort[] _cultureId = Array.Empty<ushort>();
    private ushort[] _religionId = Array.Empty<ushort>();
    private ushort[] _professionId = Array.Empty<ushort>();
    private byte[] _classAndSector = Array.Empty<byte>();
    private long[] _size = Array.Empty<long>();
    private float[] _employment = Array.Empty<float>();
    private float[] _wealth = Array.Empty<float>();
    private float[] _standardOfLiving = Array.Empty<float>();
    private float[] _radicalism = Array.Empty<float>();

    private int[] _stateSlotByMapIndex = Array.Empty<int>();
    private int[] _stateMapBySlot = Array.Empty<int>();
    private int[] _stateOffsets = Array.Empty<int>();
    private int[] _stateCounts = Array.Empty<int>();
    private int[] _stateCapacities = Array.Empty<int>();
    private int[] _stateRevisions = Array.Empty<int>();
    private byte[] _stateExposed = Array.Empty<byte>();

    private readonly object _stringGate = new();
    private readonly List<string> _cultures = new() { "" };
    private readonly List<string> _religions = new() { "" };
    private readonly List<string> _professions = new() { "" };
    private readonly Dictionary<string, ushort> _cultureIndex = new(StringComparer.Ordinal) { [""] = 0 };
    private IReadOnlyDictionary<string, ushort> _cultureSnapshot;
    private readonly Dictionary<string, ushort> _religionIndex = new(StringComparer.Ordinal) { [""] = 0 };
    private readonly Dictionary<string, ushort> _professionIndex = new(StringComparer.Ordinal) { [""] = 0 };

    public int Count => _count;
    public int LiveCount => _liveCount;
    public int StateCount => _stateCount;
    public bool IsBound => _stateCount > 0;
    public int GlobalRevision => _globalRevision;

    public Span<int> StateMapIndex => _stateMapIndex.AsSpan(0, _count);
    public Span<ushort> CultureId => _cultureId.AsSpan(0, _count);
    public Span<ushort> ReligionId => _religionId.AsSpan(0, _count);
    public Span<ushort> ProfessionId => _professionId.AsSpan(0, _count);
    public Span<byte> ClassAndSector => _classAndSector.AsSpan(0, _count);
    public Span<long> Size => _size.AsSpan(0, _count);
    public Span<float> Employment => _employment.AsSpan(0, _count);
    public Span<float> Wealth => _wealth.AsSpan(0, _count);
    public Span<float> StandardOfLiving => _standardOfLiving.AsSpan(0, _count);
    public Span<float> Radicalism => _radicalism.AsSpan(0, _count);

    // Direct backing-array spans for pinned native P/Invoke marshaling in Kernels/.
    // Logical slots are stable through compaction. Only expose the active prefix.
    internal ReadOnlySpan<int> StateOffsets => _stateOffsets.AsSpan(0, _stateCount);
    internal ReadOnlySpan<int> StateLengths => _stateCounts.AsSpan(0, _stateCount);
    internal int[] RawStateMapIndex => _stateMapIndex;
    internal ushort[] RawCultureId => _cultureId;
    internal ushort[] RawReligionId => _religionId;
    internal ushort[] RawProfessionId => _professionId;
    internal byte[] RawClassAndSector => _classAndSector;
    internal long[] RawSize => _size;
    internal float[] RawEmployment => _employment;
    internal float[] RawWealth => _wealth;
    internal float[] RawStandardOfLiving => _standardOfLiving;
    internal float[] RawRadicalism => _radicalism;
    internal ReadOnlySpan<int> StateSlotByMapIndexSpan => _stateSlotByMapIndex;

    public IReadOnlyList<string> Cultures => _cultures;
    public IReadOnlyList<string> Religions => _religions;
    public IReadOnlyList<string> Professions => _professions;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte PackClassAndSector(SocialClass socialClass, Sector sector) =>
        (byte)(((int)socialClass & 0x0F) | (((int)sector & 0x0F) << 4));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SocialClass UnpackClass(byte packed) => (SocialClass)(packed & 0x0F);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Sector UnpackSector(byte packed) => (Sector)((packed >> 4) & 0x0F);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte IsUpper(byte packed) => (byte)((packed & 0x0F) == (int)SocialClass.Upper ? 1 : 0);

    public string GetCulture(ushort id) => (uint)id < (uint)_cultures.Count ? _cultures[id] : "";
    public string GetReligion(ushort id) => (uint)id < (uint)_religions.Count ? _religions[id] : "";
    public string GetProfession(ushort id) => (uint)id < (uint)_professions.Count ? _professions[id] : "";

    public ushort InternCulture(string value) => Intern(_cultures, _cultureIndex, value);
    public ushort InternReligion(string value) => Intern(_religions, _religionIndex, value);
    public ushort InternProfession(string value) => Intern(_professions, _professionIndex, value);

    // Parallel assimilation reads known names without contending on the interning lock.
    // IDs only append between table loads. A missing name still goes through InternCulture.
    internal IReadOnlyDictionary<string, ushort> CaptureCultureIds()
    {
        lock (_stringGate)
        {
            if (_cultureSnapshot?.Count != _cultureIndex.Count)
                _cultureSnapshot = new Dictionary<string, ushort>(_cultureIndex, StringComparer.Ordinal);
            return _cultureSnapshot;
        }
    }

    public bool TryGetCultureId(string value, out ushort id)
    {
        if (string.IsNullOrEmpty(value)) { id = 0; return true; }
        lock (_stringGate) return _cultureIndex.TryGetValue(value, out id);
    }

    public bool TryGetReligionId(string value, out ushort id)
    {
        if (string.IsNullOrEmpty(value)) { id = 0; return true; }
        lock (_stringGate) return _religionIndex.TryGetValue(value, out id);
    }

    public bool TryGetProfessionId(string value, out ushort id)
    {
        if (string.IsNullOrEmpty(value)) { id = 0; return true; }
        lock (_stringGate) return _professionIndex.TryGetValue(value, out id);
    }

    private ushort Intern(List<string> table, Dictionary<string, ushort> index, string value)
    {
        if (string.IsNullOrEmpty(value)) return 0;
        lock (_stringGate) return InternLocked(table, index, value);
    }

    private static ushort InternLocked(List<string> table, Dictionary<string, ushort> index, string value)
    {
        if (index.TryGetValue(value, out var existing)) return existing;
        if (table.Count >= ushort.MaxValue)
            throw new InvalidOperationException("PopulationSoA string table overflow (>65534 distinct entries).");
        var id = (ushort)table.Count;
        table.Add(value);
        index[value] = id;
        return id;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ushort ResolveIdLocked(List<string> table, Dictionary<string, ushort> index, string value, ushort prior)
    {
        if (string.IsNullOrEmpty(value)) return 0;
        // Most daily writes change only numbers. For saves with duplicate entries
        // the index still has to canonicalize IDs to the first occurrence.
        if (prior != 0 && table.Count == index.Count && StringMatches(table, prior, value)) return prior;
        return InternLocked(table, index, value);
    }

    internal void SetStringTables(IReadOnlyList<string> cultures, IReadOnlyList<string> religions, IReadOnlyList<string> professions)
    {
        lock (_stringGate)
        {
            _cultureSnapshot = null;
            LoadTable(_cultures, _cultureIndex, cultures);
            LoadTable(_religions, _religionIndex, religions);
            LoadTable(_professions, _professionIndex, professions);
        }
    }

    private static void LoadTable(List<string> target, Dictionary<string, ushort> index, IReadOnlyList<string> source)
    {
        target.Clear();
        index.Clear();
        if (source is null || source.Count == 0)
        {
            target.Add("");
            index[""] = 0;
            return;
        }
        for (var i = 0; i < source.Count; i++)
        {
            var s = source[i] ?? "";
            target.Add(s);
            if (!index.ContainsKey(s)) index[s] = (ushort)i;
        }
        if (target[0].Length != 0)
        {
            target[0] = "";
            index[""] = 0;
        }
    }

    private void EnsureRowCapacity(int required)
    {
        if (required <= _size.Length) return;
        // A relocation appends one state's rows. Leave room past the 1/8 slack
        // compaction threshold without doubling all ten world-sized columns.
        ResizeRows(Math.Max(required, Math.Max(InitialRowCapacity, _size.Length + _size.Length / 4)));
    }

    private void ResizeRows(int next)
    {
        Array.Resize(ref _stateMapIndex, next);
        Array.Resize(ref _cultureId, next);
        Array.Resize(ref _religionId, next);
        Array.Resize(ref _professionId, next);
        Array.Resize(ref _classAndSector, next);
        Array.Resize(ref _size, next);
        Array.Resize(ref _employment, next);
        Array.Resize(ref _wealth, next);
        Array.Resize(ref _standardOfLiving, next);
        Array.Resize(ref _radicalism, next);
    }

    internal void AllocateRaw(int rowCount)
    {
        _count = rowCount;
        _liveCount = rowCount;
        if (rowCount <= _size.Length) return;
        _stateMapIndex = new int[rowCount];
        _cultureId = new ushort[rowCount];
        _religionId = new ushort[rowCount];
        _professionId = new ushort[rowCount];
        _classAndSector = new byte[rowCount];
        _size = new long[rowCount];
        _employment = new float[rowCount];
        _wealth = new float[rowCount];
        _standardOfLiving = new float[rowCount];
        _radicalism = new float[rowCount];
    }

    private void EnsureStateArrays(int stateCount, int maxMapIndex)
    {
        if (stateCount > _stateOffsets.Length)
        {
            var cap = Math.Max(stateCount, Math.Max(InitialStateCapacity, _stateOffsets.Length * 2));
            Array.Resize(ref _stateMapBySlot, cap);
            Array.Resize(ref _stateOffsets, cap);
            Array.Resize(ref _stateCounts, cap);
            Array.Resize(ref _stateCapacities, cap);
            Array.Resize(ref _stateRevisions, cap);
            Array.Resize(ref _stateExposed, cap);
        }
        if (maxMapIndex + 1 > _stateSlotByMapIndex.Length)
        {
            var prev = _stateSlotByMapIndex.Length;
            var cap = Math.Max(maxMapIndex + 1, Math.Max(InitialStateCapacity, prev * 2));
            Array.Resize(ref _stateSlotByMapIndex, cap);
            Array.Fill(_stateSlotByMapIndex, -1, prev, cap - prev);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal int GetStateRevision(int slot) =>
        (uint)slot < (uint)_stateCount ? Volatile.Read(ref _stateRevisions[slot]) : 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void MarkStateExposed(int slot)
    {
        if ((uint)slot < (uint)_stateCount) _stateExposed[slot] = 1;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool IsStateExposed(int slot) =>
        (uint)slot < (uint)_stateCount && _stateExposed[slot] != 0;

    public bool TryGetStateSlice(int stateSlot, out int offset, out int count)
    {
        if ((uint)stateSlot >= (uint)_stateCount)
        {
            offset = 0;
            count = 0;
            return false;
        }
        offset = _stateOffsets[stateSlot];
        count = _stateCounts[stateSlot];
        return true;
    }

    public bool TryGetStateSliceByMapIndex(int stateMapIndex, out int slot, out int offset, out int count)
    {
        if ((uint)stateMapIndex >= (uint)_stateSlotByMapIndex.Length)
        {
            slot = -1;
            offset = 0;
            count = 0;
            return false;
        }
        slot = _stateSlotByMapIndex[stateMapIndex];
        if ((uint)slot >= (uint)_stateCount)
        {
            offset = 0;
            count = 0;
            return false;
        }
        offset = _stateOffsets[slot];
        count = _stateCounts[slot];
        return true;
    }

    public int GetStateGroupCount(int stateSlot) =>
        (uint)stateSlot < (uint)_stateCount ? _stateCounts[stateSlot] : 0;

    internal int GetStateCapacity(int stateSlot) =>
        (uint)stateSlot < (uint)_stateCount ? _stateCapacities[stateSlot] : 0;

    internal int GetStateSlotByMapIndex(int mapIndex) =>
        (uint)mapIndex < (uint)_stateSlotByMapIndex.Length ? _stateSlotByMapIndex[mapIndex] : -1;

    /// <summary>Thread-safe per-slot slice shrink after an in-place edit inside <c>slot</c>'s own bounds.</summary>
    internal int UpdateStateSliceCountParallelSafe(int slot, int newCount)
    {
        if ((uint)slot >= (uint)_stateCount) return 0;
        var offset = _stateOffsets[slot];
        var oldCount = _stateCounts[slot];
        newCount = Math.Clamp(newCount, 0, _stateCapacities[slot]);
        for (var z = offset + newCount; z < offset + oldCount; z++) ClearDeadRow(z);
        _stateCounts[slot] = newCount;
        Volatile.Write(ref _stateExposed[slot], 0);
        // One clock for every writer: a per-slot private counter could run ahead of
        // _globalRevision and later collide with a MarkStateModifiedBySoa stamp, hiding the edit.
        Volatile.Write(ref _stateRevisions[slot], Interlocked.Increment(ref _globalRevision));
        return newCount - oldCount;
    }

    internal void ApplyLiveCountDelta(int delta)
    {
        _liveCount += delta;
        _globalRevision++;
    }

    /// <summary>Live-row bookkeeping for a per-slot edit made inside a parallel pass.</summary>
    internal void ApplyLiveCountDeltaParallelSafe(int delta)
    {
        if (delta == 0) return;
        Interlocked.Add(ref _liveCount, delta);
        Interlocked.Increment(ref _globalRevision);
    }

    /// <summary>
    /// Drops emptied (size &lt;= 0) rows from one state's slice in place, keeping row order: the SoA twin
    /// of <see cref="EconomySystem.CompactEmptiedGroups"/>. It touches only that slice, so it is safe
    /// inside a parallel pass; world compaction waits for the next sequential CompactIfHighSlack.
    /// Returns true when a row was removed (the slice's revision has then moved).
    /// </summary>
    internal bool RemoveEmptiedRowsParallelSafe(int slot)
    {
        if ((uint)slot >= (uint)_stateCount) return false;
        var offset = _stateOffsets[slot];
        var count = _stateCounts[slot];
        var kept = 0;
        while (kept < count && _size[offset + kept] > 0) kept++;
        if (kept == count) return false;
        for (var i = kept + 1; i < count; i++)
        {
            if (_size[offset + i] <= 0) continue;
            CopyRow(offset + kept, offset + i);
            kept++;
        }
        ApplyLiveCountDeltaParallelSafe(UpdateStateSliceCountParallelSafe(slot, kept));
        return true;
    }

    internal void CompactIfHighSlackPublic() => CompactIfHighSlack();

    internal struct PendingSoaRow
    {
        public ushort CultureId;
        public ushort ReligionId;
        public ushort ProfessionId;
        public byte ClassAndSector;
        public long Size;
        public float Employment;
        public float Wealth;
        public float StandardOfLiving;
        public float Radicalism;
    }

    internal void ReplaceStateSliceFromRows(int slot, ReadOnlySpan<PendingSoaRow> rows)
    {
        if ((uint)slot >= (uint)_stateCount) return;
        var oldOffset = _stateOffsets[slot];
        var oldCount = _stateCounts[slot];
        var oldCap = _stateCapacities[slot];
        var needed = rows.Length;
        var mapIndex = _stateMapBySlot[slot];

        if (needed <= oldCap)
        {
            for (var i = 0; i < needed; i++)
            {
                ref readonly var r = ref rows[i];
                SetRow(oldOffset + i, mapIndex, r.CultureId, r.ReligionId, r.ProfessionId, r.ClassAndSector,
                    r.Size, r.Employment, r.Wealth, r.StandardOfLiving, r.Radicalism);
            }
            for (var z = oldOffset + needed; z < oldOffset + oldCount; z++) ClearDeadRow(z);
            _liveCount += needed - oldCount;
            _stateCounts[slot] = needed;
            _stateExposed[slot] = 0;
            _stateRevisions[slot] = ++_globalRevision;
            return;
        }

        for (var z = oldOffset; z < oldOffset + oldCount; z++) ClearDeadRow(z);
        EnsureRowCapacity(_count + needed);
        var start = _count;
        for (var i = 0; i < needed; i++)
        {
            ref readonly var r = ref rows[i];
            SetRow(start + i, mapIndex, r.CultureId, r.ReligionId, r.ProfessionId, r.ClassAndSector,
                r.Size, r.Employment, r.Wealth, r.StandardOfLiving, r.Radicalism);
        }
        _count = start + needed;
        _liveCount += needed - oldCount;
        _stateOffsets[slot] = start;
        _stateCounts[slot] = needed;
        _stateCapacities[slot] = needed;
        _stateExposed[slot] = 0;
        _stateRevisions[slot] = ++_globalRevision;
    }

    /// <summary>Materialize a state's SoA slice into <paramref name="destination"/> (reusing list instance).</summary>
    internal void MaterializeIntoList(int slot, List<PopulationGroup> destination)
    {
        if ((uint)slot >= (uint)_stateCount) { destination.Clear(); return; }
        var offset = _stateOffsets[slot];
        var count = _stateCounts[slot];
        if (count <= 0) { destination.Clear(); return; }

        var existingCount = destination.Count;
        if (existingCount == 0)
        {
            if (destination.Capacity < count) destination.Capacity = count;
            for (var i = 0; i < count; i++)
            {
                var idx = offset + i;
                var packed = _classAndSector[idx];
                destination.Add(new PopulationGroup
                {
                    Class = UnpackClass(packed),
                    Sector = UnpackSector(packed),
                    Culture = GetCulture(_cultureId[idx]),
                    Religion = GetReligion(_religionId[idx]),
                    Profession = GetProfession(_professionId[idx]),
                    Size = _size[idx],
                    Employment = _employment[idx],
                    Wealth = _wealth[idx],
                    StandardOfLiving = _standardOfLiving[idx],
                    Radicalism = _radicalism[idx]
                });
            }
            return;
        }

        // Preserve existing PopulationGroup instances whose identity matches so callers (or
        // long-lived UI/test handles) continue seeing live updates after SoA flush/re-exposure.
        var existing = System.Buffers.ArrayPool<PopulationGroup>.Shared.Rent(existingCount);
        for (var i = 0; i < existingCount; i++) existing[i] = destination[i];
        destination.Clear();
        if (destination.Capacity < count) destination.Capacity = count;
        try
        {
            for (var i = 0; i < count; i++)
            {
                var idx = offset + i;
                var packed = _classAndSector[idx];
                var socialClass = UnpackClass(packed);
                var sector = UnpackSector(packed);
                var culture = GetCulture(_cultureId[idx]);
                var religion = GetReligion(_religionId[idx]);
                var profession = GetProfession(_professionId[idx]);

                PopulationGroup matched = null;
                if (i < existingCount && existing[i] is { } atSame &&
                    atSame.Class == socialClass && atSame.Sector == sector &&
                    string.Equals(atSame.Culture, culture, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(atSame.Religion, religion, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(atSame.Profession, profession, StringComparison.OrdinalIgnoreCase))
                {
                    matched = atSame;
                    existing[i] = null;
                }
                else
                {
                    for (var j = 0; j < existingCount; j++)
                    {
                        var cand = existing[j];
                        if (cand is null || cand.Class != socialClass || cand.Sector != sector) continue;
                        if (!string.Equals(cand.Culture, culture, StringComparison.OrdinalIgnoreCase) ||
                            !string.Equals(cand.Religion, religion, StringComparison.OrdinalIgnoreCase) ||
                            !string.Equals(cand.Profession, profession, StringComparison.OrdinalIgnoreCase))
                            continue;
                        matched = cand;
                        existing[j] = null;
                        break;
                    }
                }

                if (matched is not null)
                {
                    matched.Culture = culture;
                    matched.Religion = religion;
                    matched.Profession = profession;
                    matched.Size = _size[idx];
                    matched.Employment = _employment[idx];
                    matched.Wealth = _wealth[idx];
                    matched.StandardOfLiving = _standardOfLiving[idx];
                    matched.Radicalism = _radicalism[idx];
                    destination.Add(matched);
                }
                else
                {
                    destination.Add(new PopulationGroup
                    {
                        Class = socialClass,
                        Sector = sector,
                        Culture = culture,
                        Religion = religion,
                        Profession = profession,
                        Size = _size[idx],
                        Employment = _employment[idx],
                        Wealth = _wealth[idx],
                        StandardOfLiving = _standardOfLiving[idx],
                        Radicalism = _radicalism[idx]
                    });
                }
            }
        }
        finally
        {
            System.Buffers.ArrayPool<PopulationGroup>.Shared.Return(existing, clearArray: true);
        }
    }

    public List<PopulationGroup> MaterializeStateList(int stateMapIndex)
    {
        if (!TryGetStateSliceByMapIndex(stateMapIndex, out var slot, out _, out var count))
            return new List<PopulationGroup>(0);
        var list = new List<PopulationGroup>(count);
        MaterializeIntoList(slot, list);
        return list;
    }

    /// <summary>Ensure every state in <paramref name="states"/> is bound cleanly to this PopulationSoA store.</summary>
    public void EnsureBound(IReadOnlyList<ScenarioState> states)
    {
        if (states is null) return;
        if (states.Count == _stateCount)
        {
            var allValid = true;
            for (var i = 0; i < states.Count; i++)
            {
                var st = states[i];
                if (!st.IsBoundToPopulationSoa(this, i) || _stateMapBySlot[i] != st.MapIndex)
                {
                    allValid = false;
                    break;
                }
            }
            if (allValid) return;
        }
        BindAndImportFromStates(states);
    }

    /// <summary>Import or re-bind all <paramref name="states"/> from their current population lists.</summary>
    public void BindAndImportFromStates(IReadOnlyList<ScenarioState> states)
    {
        if (states is null || states.Count == 0)
        {
            _count = 0;
            _liveCount = 0;
            _stateCount = 0;
            return;
        }

        // Pull any dirty changes out before rebuilding the state slot layout.
        if (_stateCount > 0) FlushExposedStates(states);

        // A split or reunion may reorder the states. Resolve each old slice
        // before any slot is overwritten. Size and fill must use the same
        // source, even if a stale managed list has more rows than the slice.
        var maxMap = 0;
        var totalRows = 0;
        var sources = new (int Offset, int Count, int Revision)[states.Count];
        for (var i = 0; i < states.Count; i++)
        {
            var s = states[i];
            if (s.MapIndex > maxMap) maxMap = s.MapIndex;
            int oldSlot = s._populationSoaSlot;
            if (ReferenceEquals(s._populationSoa, this) && (uint)oldSlot < (uint)_stateCount &&
                s.HasDetachedOrStaleGroups(_stateRevisions[oldSlot]))
            {
                sources[i] = (_stateOffsets[oldSlot], _stateCounts[oldSlot], _stateRevisions[oldSlot]);
                totalRows += _stateCounts[oldSlot];
            }
            else
            {
                // A region brought over from another store uses different string IDs.
                if (s._populationSoa is { } owner && !ReferenceEquals(owner, this))
                    _ = s.PopulationGroups;
                sources[i].Offset = -1;
                totalRows += s.ReadRawListUnchecked().Count;
            }
        }

        var nextStateMap = new int[totalRows];
        var nextCulture = new ushort[totalRows];
        var nextReligion = new ushort[totalRows];
        var nextProfession = new ushort[totalRows];
        var nextClassSector = new byte[totalRows];
        var nextSize = new long[totalRows];
        var nextEmp = new float[totalRows];
        var nextWealth = new float[totalRows];
        var nextSol = new float[totalRows];
        var nextRad = new float[totalRows];

        EnsureStateArrays(states.Count, maxMap);
        Array.Fill(_stateSlotByMapIndex, -1);
        _stateCount = states.Count;

        var cursor = 0;
        for (var slot = 0; slot < states.Count; slot++)
        {
            var s = states[slot];
            var mapIdx = s.MapIndex;
            _stateMapBySlot[slot] = mapIdx;
            if ((uint)mapIdx < (uint)_stateSlotByMapIndex.Length) _stateSlotByMapIndex[mapIdx] = slot;

            var start = cursor;
            if (sources[slot].Offset >= 0)
            {
                var (oldOffset, oldCount, oldRevision) = sources[slot];
                for (var j = 0; j < oldCount; j++)
                {
                    var src = oldOffset + j;
                    nextStateMap[cursor] = mapIdx;
                    nextCulture[cursor] = _cultureId[src];
                    nextReligion[cursor] = _religionId[src];
                    nextProfession[cursor] = _professionId[src];
                    nextClassSector[cursor] = _classAndSector[src];
                    nextSize[cursor] = _size[src];
                    nextEmp[cursor] = _employment[src];
                    nextWealth[cursor] = _wealth[src];
                    nextSol[cursor] = _standardOfLiving[src];
                    nextRad[cursor] = _radicalism[src];
                    cursor++;
                }
                _stateOffsets[slot] = start;
                _stateCounts[slot] = oldCount;
                _stateCapacities[slot] = oldCount;
                _stateRevisions[slot] = oldRevision;
                if (!s.IsBoundToPopulationSoa(this, slot))
                    s.AttachPopulationSoa(this, slot, -1);
                _stateExposed[slot] = 0;
                continue;
            }

            var groups = s.ReadRawListUnchecked();
            var gCount = groups.Count;
            for (var j = 0; j < gCount; j++)
            {
                var g = groups[j];
                if (g is null) continue;
                nextStateMap[cursor] = mapIdx;
                nextCulture[cursor] = InternCulture(g.Culture);
                nextReligion[cursor] = InternReligion(g.Religion);
                nextProfession[cursor] = InternProfession(g.Profession);
                nextClassSector[cursor] = PackClassAndSector(g.Class, g.Sector);
                nextSize[cursor] = g.Size;
                nextEmp[cursor] = g.Employment;
                nextWealth[cursor] = g.Wealth;
                nextSol[cursor] = g.StandardOfLiving;
                nextRad[cursor] = g.Radicalism;
                cursor++;
            }

            var written = cursor - start;
            _stateOffsets[slot] = start;
            _stateCounts[slot] = written;
            _stateCapacities[slot] = written;
            var rev = ++_globalRevision;
            _stateRevisions[slot] = rev;
            _stateExposed[slot] = 0;
            // If list had the exact elements already, keep materialized revision aligned so reads don't reallocate.
            s.AttachPopulationSoa(this, slot, written == gCount ? rev : -1);
        }

        _stateMapIndex = nextStateMap;
        _cultureId = nextCulture;
        _religionId = nextReligion;
        _professionId = nextProfession;
        _classAndSector = nextClassSector;
        _size = nextSize;
        _employment = nextEmp;
        _wealth = nextWealth;
        _standardOfLiving = nextSol;
        _radicalism = nextRad;
        _count = cursor;
        _liveCount = cursor;
    }

    /// <summary>
    /// Adopt contiguous data from a freshly loaded binary PopulationSoA table and bind all
    /// states without allocating any managed <see cref="PopulationGroup"/> objects.
    /// </summary>
    public void AdoptFrom(PopulationSoA loaded, IReadOnlyList<ScenarioState> states)
    {
        if (loaded is null)
        {
            BindAndImportFromStates(states);
            return;
        }
        SetStringTables(loaded._cultures, loaded._religions, loaded._professions);
        var n = loaded._count;
        AllocateRaw(n);
        if (n > 0)
        {
            Buffer.BlockCopy(loaded._stateMapIndex, 0, _stateMapIndex, 0, n * sizeof(int));
            Buffer.BlockCopy(loaded._cultureId, 0, _cultureId, 0, n * sizeof(ushort));
            Buffer.BlockCopy(loaded._religionId, 0, _religionId, 0, n * sizeof(ushort));
            Buffer.BlockCopy(loaded._professionId, 0, _professionId, 0, n * sizeof(ushort));
            Buffer.BlockCopy(loaded._classAndSector, 0, _classAndSector, 0, n);
            Buffer.BlockCopy(loaded._size, 0, _size, 0, n * sizeof(long));
            Buffer.BlockCopy(loaded._employment, 0, _employment, 0, n * sizeof(float));
            Buffer.BlockCopy(loaded._wealth, 0, _wealth, 0, n * sizeof(float));
            Buffer.BlockCopy(loaded._standardOfLiving, 0, _standardOfLiving, 0, n * sizeof(float));
            Buffer.BlockCopy(loaded._radicalism, 0, _radicalism, 0, n * sizeof(float));
        }
        RebuildStateIndexFromContiguousOrUnsortedRows(states);
    }

    private void RebuildStateIndexFromContiguousOrUnsortedRows(IReadOnlyList<ScenarioState> states)
    {
        if (states is null) { _stateCount = 0; return; }
        var maxMap = 0;
        for (var i = 0; i < states.Count; i++)
            if (states[i].MapIndex > maxMap) maxMap = states[i].MapIndex;
        for (var i = 0; i < _count; i++)
            if (_stateMapIndex[i] > maxMap) maxMap = _stateMapIndex[i];

        EnsureStateArrays(states.Count, maxMap);
        Array.Fill(_stateSlotByMapIndex, -1);
        _stateCount = states.Count;

        for (var s = 0; s < states.Count; s++)
        {
            var mapIdx = states[s].MapIndex;
            _stateMapBySlot[s] = mapIdx;
            if ((uint)mapIdx < (uint)_stateSlotByMapIndex.Length) _stateSlotByMapIndex[mapIdx] = s;
            _stateOffsets[s] = 0;
            _stateCounts[s] = 0;
            _stateCapacities[s] = 0;
            _stateExposed[s] = 0;
            _stateRevisions[s] = _globalRevision;
            states[s].AttachPopulationSoa(this, s, materializedRev: -1);
        }

        // Check if rows are already grouped into contiguous runs by state slot.
        var contiguous = true;
        var seenState = new bool[states.Count];
        var prevSlot = -1;
        for (var i = 0; i < _count; i++)
        {
            var m = _stateMapIndex[i];
            var slot = (uint)m < (uint)_stateSlotByMapIndex.Length ? _stateSlotByMapIndex[m] : -1;
            if (slot < 0) { contiguous = false; break; }
            if (slot != prevSlot)
            {
                if (seenState[slot]) { contiguous = false; break; }
                seenState[slot] = true;
                _stateOffsets[slot] = i;
                prevSlot = slot;
            }
            _stateCounts[slot]++;
            _stateCapacities[slot]++;
        }

        if (contiguous)
        {
            _liveCount = _count;
            return;
        }

        // Counting-sort pass to guarantee every state holds one contiguous slice.
        Array.Clear(_stateCounts, 0, _stateCount);
        var live = 0;
        for (var i = 0; i < _count; i++)
        {
            var m = _stateMapIndex[i];
            var slot = (uint)m < (uint)_stateSlotByMapIndex.Length ? _stateSlotByMapIndex[m] : -1;
            if (slot >= 0) { _stateCounts[slot]++; live++; }
        }
        var cursor = 0;
        var writeCursor = new int[_stateCount];
        for (var s = 0; s < _stateCount; s++)
        {
            _stateOffsets[s] = cursor;
            _stateCapacities[s] = _stateCounts[s];
            writeCursor[s] = cursor;
            cursor += _stateCounts[s];
        }

        var nextMap = new int[live];
        var nextCul = new ushort[live];
        var nextRel = new ushort[live];
        var nextPro = new ushort[live];
        var nextCs = new byte[live];
        var nextSize = new long[live];
        var nextEmp = new float[live];
        var nextWealth = new float[live];
        var nextSol = new float[live];
        var nextRad = new float[live];
        for (var i = 0; i < _count; i++)
        {
            var m = _stateMapIndex[i];
            var slot = (uint)m < (uint)_stateSlotByMapIndex.Length ? _stateSlotByMapIndex[m] : -1;
            if (slot < 0) continue;
            var dst = writeCursor[slot]++;
            nextMap[dst] = m;
            nextCul[dst] = _cultureId[i];
            nextRel[dst] = _religionId[i];
            nextPro[dst] = _professionId[i];
            nextCs[dst] = _classAndSector[i];
            nextSize[dst] = _size[i];
            nextEmp[dst] = _employment[i];
            nextWealth[dst] = _wealth[i];
            nextSol[dst] = _standardOfLiving[i];
            nextRad[dst] = _radicalism[i];
        }
        _stateMapIndex = nextMap;
        _cultureId = nextCul;
        _religionId = nextRel;
        _professionId = nextPro;
        _classAndSector = nextCs;
        _size = nextSize;
        _employment = nextEmp;
        _wealth = nextWealth;
        _standardOfLiving = nextSol;
        _radicalism = nextRad;
        _count = live;
        _liveCount = live;
    }

    /// <summary>Synchronize any state whose <see cref="ScenarioState.PopulationGroups"/> list was accessed by legacy callers.</summary>
    public void FlushExposedStates(IReadOnlyList<ScenarioState> states)
    {
        if (states is null) return;
        FlushExposedRange(states, 0, states.Count);
    }

    private enum FlushStatus : byte { Serial, Unchanged, Numbers }
    [ThreadStatic] private static FlushStatus[] _flushStatus;

    // The store is bound and no region can move during the worker phase. Only
    // disjoint, identity-preserving rows are written here. Publish revisions,
    // intern strings, resize and compact on the owner thread in slot order.
    // Small time-sliced frames keep FlushExposedRange, avoiding a worker
    // barrier per slice. Only whole-world steps take this path.
    internal void FlushDemography(Campaign campaign)
    {
        var end = Math.Min(_stateCount, campaign.States.Count);
        if (!_stateExposed.AsSpan(0, end).Contains((byte)1)) return;
        if (end < 128 || !DeterministicParallel.Enabled(campaign))
        {
            FlushExposedStates(campaign.States);
            return;
        }
        var states = campaign.States;
        if (_flushStatus is null || _flushStatus.Length < _stateCount)
            _flushStatus = new FlushStatus[_stateCount];
        var status = _flushStatus;
        DeterministicParallel.ForRange(campaign, 0, end, (from, to) =>
        {
            for (int slot = from; slot < to; slot++)
            {
                if (_stateExposed[slot] == 0) continue;
                status[slot] = FlushStatus.Serial;
                var state = states[slot];
                if (state is null || !state.IsBoundToPopulationSoa(this, slot) ||
                    state.HasDetachedOrStaleGroups(_stateRevisions[slot])) continue;
                var list = CollectionsMarshal.AsSpan(state.ReadRawListUnchecked());
                if (list.Length != _stateCounts[slot]) continue;
                var offset = _stateOffsets[slot];
                if (SliceMatchesGroups(offset, list, requireKnownIds: true)) status[slot] = FlushStatus.Unchanged;
                else if (RefreshNumbers(offset, state.MapIndex, list)) status[slot] = FlushStatus.Numbers;
            }
        }, minItems: 128);
        for (int slot = 0; slot < end; slot++)
        {
            if (_stateExposed[slot] == 0) continue;
            if (status[slot] == FlushStatus.Serial) FlushExposedState(slot, states[slot]);
            else
            {
                _stateExposed[slot] = 0;
                if (status[slot] == FlushStatus.Numbers) CommitNumbers(slot, states[slot]);
            }
        }
    }

    private void CommitNumbers(int slot, ScenarioState state)
    {
        _stateRevisions[slot] = ++_globalRevision;
        CompactIfHighSlack();
        state.SetMaterializedRevision(_stateRevisions[slot]);
    }

    internal void FlushExposedRange(IReadOnlyList<ScenarioState> states, int first, int endExclusive)
    {
        var limit = Math.Min(_stateCount, Math.Min(endExclusive, states.Count));
        for (var s = first; s < limit; s++)
            if (_stateExposed[s] != 0)
                FlushExposedState(s, states[s]);
    }

    public bool FlushExposedState(int slot, ScenarioState state)
    {
        if ((uint)slot >= (uint)_stateCount || state is null) return false;
        _stateExposed[slot] = 0;
        if (!state.IsBoundToPopulationSoa(this, slot) || state.HasDetachedOrStaleGroups(_stateRevisions[slot]))
            return false;

        var list = state.ReadRawListUnchecked();
        var span = CollectionsMarshal.AsSpan(list);
        var offset = _stateOffsets[slot];
        var oldCount = _stateCounts[slot];
        if (span.Length == oldCount && SliceMatchesGroups(offset, span)) return false;
        if (span.Length == oldCount && RefreshNumbers(offset, state.MapIndex, span))
            CommitNumbers(slot, state);
        else
        {
            ReplaceStateSliceFromGroups(slot, state.MapIndex, span);
            state.SetMaterializedRevision(_stateRevisions[slot]);
        }
        return true;
    }

    // Most changed lists have the same identities. Validate the entire slice
    // before writing, keeping canonicalisation and null filtering in the full
    // replacement path for legacy saves and structural edits.
    private bool RefreshNumbers(int offset, int map, ReadOnlySpan<PopulationGroup> groups)
    {
        if (_cultures.Count != _cultureIndex.Count || _religions.Count != _religionIndex.Count ||
            _professions.Count != _professionIndex.Count) return false;
        var cultures = CollectionsMarshal.AsSpan(_cultures);
        var religions = CollectionsMarshal.AsSpan(_religions);
        var professions = CollectionsMarshal.AsSpan(_professions);
        for (int i = 0; i < groups.Length; i++)
        {
            int row = offset + i;
            var g = groups[i];
            int c = _cultureId[row], r = _religionId[row], p = _professionId[row];
            if (g is null || (uint)c >= (uint)cultures.Length || (uint)r >= (uint)religions.Length ||
                (uint)p >= (uint)professions.Length || !ReferenceEquals(cultures[c], g.Culture) ||
                !ReferenceEquals(religions[r], g.Religion) || !ReferenceEquals(professions[p], g.Profession) ||
                c != 0 && g.Culture.Length == 0 || r != 0 && g.Religion.Length == 0 || p != 0 && g.Profession.Length == 0)
                return false;
        }
        for (int i = 0; i < groups.Length; i++)
            WriteNumbers(offset + i, map, groups[i]);
        return true;
    }

    private bool SliceMatchesGroups(int offset, ReadOnlySpan<PopulationGroup> groups, bool requireKnownIds = false)
    {
        for (var i = 0; i < groups.Length; i++)
        {
            var g = groups[i];
            if (g is null) return false;
            var idx = offset + i;
            if (_size[idx] != g.Size ||
                _classAndSector[idx] != PackClassAndSector(g.Class, g.Sector) ||
                BitConverter.SingleToInt32Bits(_employment[idx]) != BitConverter.SingleToInt32Bits(g.Employment) ||
                BitConverter.SingleToInt32Bits(_wealth[idx]) != BitConverter.SingleToInt32Bits(g.Wealth) ||
                BitConverter.SingleToInt32Bits(_standardOfLiving[idx]) != BitConverter.SingleToInt32Bits(g.StandardOfLiving) ||
                BitConverter.SingleToInt32Bits(_radicalism[idx]) != BitConverter.SingleToInt32Bits(g.Radicalism))
                return false;
            // An earlier structural edit could intern a previously unknown ID.
            // Recheck those rows in slot order, after that edit has been applied.
            if (requireKnownIds && (_cultureId[idx] >= _cultures.Count || _religionId[idx] >= _religions.Count ||
                _professionId[idx] >= _professions.Count)) return false;
            if (!StringMatches(_cultures, _cultureId[idx], g.Culture) ||
                !StringMatches(_religions, _religionId[idx], g.Religion) ||
                !StringMatches(_professions, _professionId[idx], g.Profession))
                return false;
        }
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool StringMatches(List<string> table, ushort id, string value)
    {
        var known = (uint)id < (uint)table.Count ? table[id] : "";
        var incoming = value ?? "";
        return ReferenceEquals(known, incoming) || string.Equals(known, incoming, StringComparison.Ordinal);
    }

    private void ReplaceStateSliceFromGroups(int slot, int mapIndex, ReadOnlySpan<PopulationGroup> groups)
    {
        var oldOffset = _stateOffsets[slot];
        var oldCount = _stateCounts[slot];
        var oldCap = _stateCapacities[slot];
        var needed = 0;
        for (var i = 0; i < groups.Length; i++)
            if (groups[i] is not null) needed++;

        // Keep old rows readable until the replacement is complete, including
        // when this slice outgrows its space and moves to the tail.
        var move = needed > oldCap;
        var start = move ? _count : oldOffset;
        if (move) EnsureRowCapacity(start + needed);
        var dst = start;
        lock (_stringGate)
        {
            for (var i = 0; i < groups.Length; i++)
            {
                var g = groups[i];
                if (g is null) continue;
                var row = dst - start;
                WriteRowLocked(dst++, mapIndex, g, row < oldCount ? oldOffset + row : -1);
            }
        }
        for (var z = move ? oldOffset : dst; z < oldOffset + oldCount; z++) ClearDeadRow(z);
        if (move)
        {
            _count = dst;
            _stateOffsets[slot] = start;
            _stateCapacities[slot] = needed;
        }
        _liveCount += needed - oldCount;
        _stateCounts[slot] = needed;
        _stateRevisions[slot] = ++_globalRevision;
        CompactIfHighSlack();
    }

    private void WriteRowLocked(int dst, int mapIndex, PopulationGroup g, int prior)
    {
        _cultureId[dst] = ResolveIdLocked(_cultures, _cultureIndex, g.Culture, prior >= 0 ? _cultureId[prior] : (ushort)0);
        _religionId[dst] = ResolveIdLocked(_religions, _religionIndex, g.Religion, prior >= 0 ? _religionId[prior] : (ushort)0);
        _professionId[dst] = ResolveIdLocked(_professions, _professionIndex, g.Profession, prior >= 0 ? _professionId[prior] : (ushort)0);
        WriteNumbers(dst, mapIndex, g);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void WriteNumbers(int dst, int mapIndex, PopulationGroup g)
    {
        _stateMapIndex[dst] = mapIndex;
        _classAndSector[dst] = PackClassAndSector(g.Class, g.Sector);
        _size[dst] = g.Size;
        _employment[dst] = g.Employment;
        _wealth[dst] = g.Wealth;
        _standardOfLiving[dst] = g.StandardOfLiving;
        _radicalism[dst] = g.Radicalism;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ClearDeadRow(int idx)
    {
        _stateMapIndex[idx] = 0;
        _size[idx] = 0;
    }

    /// <summary>Update slice count after an in-place shrink or reorder on a state's contiguous slice.</summary>
    public void UpdateStateSliceCountAfterInPlaceEdit(int slot, int newCount, bool mutatedBySoa = true)
    {
        if ((uint)slot >= (uint)_stateCount) return;
        var offset = _stateOffsets[slot];
        var oldCount = _stateCounts[slot];
        newCount = Math.Clamp(newCount, 0, _stateCapacities[slot]);
        for (var z = offset + newCount; z < offset + oldCount; z++) ClearDeadRow(z);
        _liveCount += newCount - oldCount;
        _stateCounts[slot] = newCount;
        if (mutatedBySoa)
        {
            Volatile.Write(ref _stateExposed[slot], 0);
            Volatile.Write(ref _stateRevisions[slot], Interlocked.Increment(ref _globalRevision));
        }
        CompactIfHighSlack();
    }

    /// <summary>Mark a state's slice as modified in-place by an SoA kernel or pass (thread-safe).</summary>
    public void MarkStateModifiedBySoa(int slot)
    {
        if ((uint)slot >= (uint)_stateCount) return;
        Volatile.Write(ref _stateExposed[slot], 0);
        Volatile.Write(ref _stateRevisions[slot], Interlocked.Increment(ref _globalRevision));
    }

    /// <summary>Append a new group row to <paramref name="slot"/>, relocating only that state's slice if needed.</summary>
    public int AppendRowToState(
        int slot, ushort cultureId, ushort religionId, ushort professionId, byte classAndSector,
        long size, float employment, float wealth, float sol, float radicalism)
    {
        if ((uint)slot >= (uint)_stateCount) return -1;
        var offset = _stateOffsets[slot];
        var count = _stateCounts[slot];
        var cap = _stateCapacities[slot];
        var mapIndex = _stateMapBySlot[slot];

        if (count < cap)
        {
            var dst = offset + count;
            SetRow(dst, mapIndex, cultureId, religionId, professionId, classAndSector, size, employment, wealth, sol, radicalism);
            _stateCounts[slot] = count + 1;
            _liveCount++;
            _stateExposed[slot] = 0;
            _stateRevisions[slot] = ++_globalRevision;
            return dst;
        }

        // Fast check: if this slice already sits at the very end of the array, grow in place!
        if (offset + count == _count)
        {
            EnsureRowCapacity(_count + 1);
            var dst = _count;
            SetRow(dst, mapIndex, cultureId, religionId, professionId, classAndSector, size, employment, wealth, sol, radicalism);
            _count++;
            _liveCount++;
            _stateCounts[slot] = count + 1;
            _stateCapacities[slot] = count + 1;
            _stateExposed[slot] = 0;
            _stateRevisions[slot] = ++_globalRevision;
            return dst;
        }

        // Relocate state slice with small headroom (+2) to amortize consecutive appends.
        var newCap = count + 2;
        EnsureRowCapacity(_count + newCap);
        var start = _count;
        for (var i = 0; i < count; i++)
        {
            CopyRow(start + i, offset + i);
            ClearDeadRow(offset + i);
        }
        var appended = start + count;
        SetRow(appended, mapIndex, cultureId, religionId, professionId, classAndSector, size, employment, wealth, sol, radicalism);
        _count = start + count + 1;
        _liveCount++;
        _stateOffsets[slot] = start;
        _stateCounts[slot] = count + 1;
        _stateCapacities[slot] = count + 1;
        _stateExposed[slot] = 0;
        _stateRevisions[slot] = ++_globalRevision;
        CompactIfHighSlack();
        // Automatic compaction may have moved the appended row back into slot order.
        return _stateOffsets[slot] + count;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void SetRow(int dst, int mapIndex, ushort c, ushort r, ushort p, byte cs, long sz, float emp, float w, float sol, float rad)
    {
        _stateMapIndex[dst] = mapIndex;
        _cultureId[dst] = c;
        _religionId[dst] = r;
        _professionId[dst] = p;
        _classAndSector[dst] = cs;
        _size[dst] = sz;
        _employment[dst] = emp;
        _wealth[dst] = w;
        _standardOfLiving[dst] = sol;
        _radicalism[dst] = rad;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void CopyRow(int dst, int src)
    {
        _stateMapIndex[dst] = _stateMapIndex[src];
        _cultureId[dst] = _cultureId[src];
        _religionId[dst] = _religionId[src];
        _professionId[dst] = _professionId[src];
        _classAndSector[dst] = _classAndSector[src];
        _size[dst] = _size[src];
        _employment[dst] = _employment[src];
        _wealth[dst] = _wealth[src];
        _standardOfLiving[dst] = _standardOfLiving[src];
        _radicalism[dst] = _radicalism[src];
    }

    private void CompactIfHighSlack()
    {
        if (_count - _liveCount > Math.Max(256, _count >> 3)) Compact();
    }

    /// <summary>Pack all live state slices contiguously in state order with zero dead slack rows.</summary>
    public void Compact()
    {
        if (_count == _liveCount && _stateCount > 0)
        {
            var monotonic = true;
            var expected = 0;
            for (var s = 0; s < _stateCount; s++)
            {
                if (_stateCounts[s] == 0) continue;
                if (_stateOffsets[s] != expected) { monotonic = false; break; }
                expected += _stateCounts[s];
            }
            if (monotonic && expected == _count) return;
        }

        // A grown state can be at the tail, ahead of still-live rows in slot
        // order. Gather one full column before overwriting it. The largest
        // element is a long, so one rental covers all ten numeric columns.
        // Keep the existing growth room: allocating exact-length columns here
        // forced a second full-world allocation on the very next relocation.
        var buffer = ArrayPool<long>.Shared.Rent(_liveCount);
        try
        {
            CompactColumn(_stateMapIndex, buffer);
            CompactColumn(_cultureId, buffer);
            CompactColumn(_religionId, buffer);
            CompactColumn(_professionId, buffer);
            CompactColumn(_classAndSector, buffer);
            CompactColumn(_size, buffer);
            CompactColumn(_employment, buffer);
            CompactColumn(_wealth, buffer);
            CompactColumn(_standardOfLiving, buffer);
            CompactColumn(_radicalism, buffer);
        }
        finally { ArrayPool<long>.Shared.Return(buffer); }

        var cursor = 0;
        for (var s = 0; s < _stateCount; s++)
        {
            _stateOffsets[s] = cursor;
            _stateCapacities[s] = _stateCounts[s];
            cursor += _stateCounts[s];
        }

        _count = cursor;
        _liveCount = cursor;
        // Release genuinely excessive capacity after large-scale population folding.
        if (_size.Length > InitialRowCapacity && cursor < _size.Length / 3)
            ResizeRows(Math.Max(InitialRowCapacity, cursor + cursor / 4));
    }

    private void CompactColumn<T>(T[] column, long[] buffer) where T : unmanaged
    {
        var packed = MemoryMarshal.Cast<long, T>(buffer.AsSpan());
        var cursor = 0;
        for (var s = 0; s < _stateCount; s++)
        {
            var count = _stateCounts[s];
            if (count == 0) continue;
            column.AsSpan(_stateOffsets[s], count).CopyTo(packed.Slice(cursor, count));
            cursor += count;
        }
        packed[..cursor].CopyTo(column);
    }

    /// <summary>
    /// Produce a self-contained compacted snapshot containing only the contiguous value arrays
    /// and string tables, safe for worker-thread binary compression and text fallback serialization.
    /// </summary>
    public PopulationSoA CloneCompactDataOnly(IReadOnlyList<ScenarioState> states = null)
    {
        if (states is not null)
        {
            EnsureBound(states);
            FlushExposedStates(states);
        }
        var snap = new PopulationSoA();
        lock (_stringGate)
        {
            snap.SetStringTables(_cultures, _religions, _professions);
        }

        var n = _liveCount;
        snap.AllocateRaw(n);
        if (n == 0)
        {
            snap.RebuildStateMetaOnly(_stateCount, _stateMapBySlot);
            return snap;
        }

        var cursor = 0;
        snap.EnsureStateArrays(_stateCount, Math.Max(0, _stateSlotByMapIndex.Length - 1));
        snap._stateCount = _stateCount;
        Array.Fill(snap._stateSlotByMapIndex, -1);

        for (var s = 0; s < _stateCount; s++)
        {
            var mapIdx = _stateMapBySlot[s];
            snap._stateMapBySlot[s] = mapIdx;
            if ((uint)mapIdx < (uint)snap._stateSlotByMapIndex.Length) snap._stateSlotByMapIndex[mapIdx] = s;
            var cnt = _stateCounts[s];
            snap._stateOffsets[s] = cursor;
            snap._stateCounts[s] = cnt;
            snap._stateCapacities[s] = cnt;
            snap._stateRevisions[s] = 1;
            if (cnt <= 0) continue;

            var oldOff = _stateOffsets[s];
            Array.Copy(_stateMapIndex, oldOff, snap._stateMapIndex, cursor, cnt);
            Array.Copy(_cultureId, oldOff, snap._cultureId, cursor, cnt);
            Array.Copy(_religionId, oldOff, snap._religionId, cursor, cnt);
            Array.Copy(_professionId, oldOff, snap._professionId, cursor, cnt);
            Array.Copy(_classAndSector, oldOff, snap._classAndSector, cursor, cnt);
            Array.Copy(_size, oldOff, snap._size, cursor, cnt);
            Array.Copy(_employment, oldOff, snap._employment, cursor, cnt);
            Array.Copy(_wealth, oldOff, snap._wealth, cursor, cnt);
            Array.Copy(_standardOfLiving, oldOff, snap._standardOfLiving, cursor, cnt);
            Array.Copy(_radicalism, oldOff, snap._radicalism, cursor, cnt);
            cursor += cnt;
        }
        snap._count = cursor;
        snap._liveCount = cursor;
        return snap;
    }

    private void RebuildStateMetaOnly(int stateCount, int[] stateMapBySlot)
    {
        var maxMap = 0;
        for (var i = 0; i < stateCount; i++)
            if (stateMapBySlot[i] > maxMap) maxMap = stateMapBySlot[i];
        EnsureStateArrays(stateCount, maxMap);
        _stateCount = stateCount;
        Array.Fill(_stateSlotByMapIndex, -1);
        for (var i = 0; i < stateCount; i++)
        {
            var m = stateMapBySlot[i];
            _stateMapBySlot[i] = m;
            if ((uint)m < (uint)_stateSlotByMapIndex.Length) _stateSlotByMapIndex[m] = i;
        }
    }

    /// <summary>Build SaveStringTable without reading or materializing 268k ScenarioState.PopulationGroups objects.</summary>
    public string[] BuildSaveStringTable(IReadOnlyList<Nation> nations = null)
    {
        var set = new HashSet<string>(StringComparer.Ordinal) { "" };
        if (nations is not null)
            for (var n = 0; n < nations.Count; n++)
            {
                var techs = nations[n].Technologies;
                for (var t = 0; t < techs.Count; t++)
                    if (!string.IsNullOrEmpty(techs[t])) set.Add(techs[t]);
            }
        lock (_stringGate)
        {
            for (var i = 0; i < _cultures.Count; i++) if (!string.IsNullOrEmpty(_cultures[i])) set.Add(_cultures[i]);
            for (var i = 0; i < _religions.Count; i++) if (!string.IsNullOrEmpty(_religions[i])) set.Add(_religions[i]);
            for (var i = 0; i < _professions.Count; i++) if (!string.IsNullOrEmpty(_professions[i])) set.Add(_professions[i]);
        }
        var result = new string[set.Count];
        set.CopyTo(result);
        Array.Sort(result, StringComparer.Ordinal);
        return result;
    }
}

// Reading a clean region must not materialize its list or enroll it for a
// write-back. A detached or exposed list may hold edits newer than the columns.
internal readonly ref struct PopulationIdentityRows
{
    private readonly PopulationSoA _population;
    private readonly ReadOnlySpan<PopulationGroup> _list;
    private readonly int _offset;
    internal readonly int Count;

    internal PopulationIdentityRows(ScenarioState state)
    {
        if (!ScenarioState.SuppressPopulationGroupsJson &&
            state.TryGetUnexposedSoASlice(out _population, out _offset, out Count))
        {
            _list = default;
            return;
        }
        _population = null;
        _offset = 0;
        _list = CollectionsMarshal.AsSpan(state.PopulationGroups);
        Count = _list.Length;
    }

    internal (long Size, string Culture, string Religion) this[int i] =>
        (Size(i), Culture(i), Religion(i));

    internal long Size(int i) => _population is not null ? _population.RawSize[_offset + i] : _list[i].Size;
    internal string Religion(int i) => _population is not null
        ? _population.GetReligion(_population.RawReligionId[_offset + i]) : _list[i].Religion;
    internal string Culture(int i) => _population is not null
        ? _population.GetCulture(_population.RawCultureId[_offset + i]) : _list[i].Culture;
}
