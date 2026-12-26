// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation.Kernels;

/// <summary>
/// Reusable recipe tables and per-worker numeric buffers. The daily selector reads
/// the current laws, studies and governments. Rust evaluates the ordered totals.
/// UI and mod queries that arrive between payments still rebuild a dirty country
/// immediately through the ordinary NationalModifiers path.
/// </summary>
internal sealed partial class NativeNationalModifiers
{
    internal static bool Enabled { get; set; } =
        Environment.GetEnvironmentVariable("DOF_NATIVE_NATIONAL_MODIFIERS")?.ToLowerInvariant() is not ("0" or "false");
    private const KernelId Kernel = KernelId.NationalModifiers;
    private const int BatchSize = 96;
    private static volatile NativeNationalModifiers _current, _managed;
    [ThreadStatic] private static Worker _worker;

    [StructLayout(LayoutKind.Sequential)]
    private struct Keys
    {
        public int Count, Stability, Radicalism, Living, Support, Reinforcement, Recruitment;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct Term(int slot, float value)
    {
        public readonly int Slot = slot;
        public readonly float Value = value;
    }

    [Flags]
    private enum Flags { None = 0, Formed = 1, BudgetCut = 2, PeaceMandate = 4 }

    [StructLayout(LayoutKind.Sequential)]
    private struct Country
    {
        public int CourseEnd, StrategyEnd, CabinetEnd, TermsEnd, ShelvesEnd, SelectedEnd;
        public Flags Flags;
        public float Cohesion, WorkingShare, OldExcess, YoungShare, ShelfFraction;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct Shelf(int leftEnd, int rightEnd)
    {
        public readonly int LeftEnd = leftEnd, RightEnd = rightEnd;
    }

    private static readonly Keys Slots = new()
    {
        Count = NationalModifiers.Keys.Count,
        Stability = NationalModifiers.SlotStabilityWeekly,
        Radicalism = NationalModifiers.SlotRadicalismWeekly,
        Living = NationalModifiers.SlotLivingWeekly,
        Support = NationalModifiers.SlotWarSupportWeekly,
        Reinforcement = NationalModifiers.SlotIndex("reinforcement_rate"),
        Recruitment = NationalModifiers.SlotIndex("recruitment_speed")
    };

    internal static unsafe bool CompatibleLayout =>
        sizeof(Keys) == 28 && sizeof(Country) == 48 && sizeof(Term) == 8 && sizeof(Shelf) == 8 && Slots.Count <= 64;

    private readonly int _technologyRevision = TechnologyCatalog.Revision;
    private readonly int _doctrineRevision = TacticalDoctrineCatalog.Revision;
    private readonly Dictionary<string, int> _technologies = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Dictionary<string, int>> _branches = new(StringComparer.Ordinal);
    private readonly string[] _names;
    private readonly int[] _offsets;
    private readonly Term[] _recipes;
    private readonly nint _run;

    private NativeNationalModifiers(nint run, nint v2)
    {
        _run = run;
        _v2 = v2;
        var offsets = new List<int> { 0 };
        var effects = new List<Term>();
        int Register(IReadOnlyDictionary<string, float> modifiers)
        {
            foreach (var (key, value) in modifiers)
            {
                var slot = NationalModifiers.SlotIndex(key);
                if (slot < 0)
                {
                    // A script can read a nonstandard key. Keep the whole fold
                    // in C# when someone actually selects this recipe.
                    effects.RemoveRange(offsets[^1], effects.Count - offsets[^1]);
                    return -1;
                }
                effects.Add(new Term(slot, value));
            }
            offsets.Add(effects.Count);
            return offsets.Count - 2;
        }

        var names = new List<string>();
        foreach (var technology in TechnologyCatalog.All)
        {
            var id = Register(technology.Effects);
            _technologies[technology.Id] = id;
            if (id >= 0) names.Add(technology.Id);
        }
        // A missing technology contributes no terms. Give it one empty
        // recipe so the ordered list can be copied without filtering.
        offsets.Add(offsets[^1]);
        if (run != 0)
        {
            // IDs must follow article order within the branch.
            foreach (var branch in TacticalDoctrineCatalog.All)
            {
                var indexed = new Dictionary<string, int>(branch.Nodes.Count, StringComparer.Ordinal);
                foreach (var node in branch.Nodes) indexed[node.Id] = Register(node.Modifiers);
                _branches.Add(branch.Id, indexed);
            }
        }
        if (v2 != 0)
        {
            int RegisterLaw(PoliticalPolicy policy)
            {
                if (!NationalModifiers.TryPolicyTerms(policy, out var terms)) return -1;
                foreach (var (slot, value) in terms) effects.Add(new Term(slot, value));
                offsets.Add(effects.Count);
                return offsets.Count - 2;
            }
            _programs = new Programs(names.Count, RegisterLaw, Register);
        }
        _names = names.ToArray();
        _offsets = offsets.ToArray();
        _recipes = effects.ToArray();
    }

    // Merge increments the revision, while a script can edit a technology's
    // public effects dictionary directly. Check it once for all countries.
    private bool CurrentEffects()
    {
        var all = TechnologyCatalog.All;
        for (int i = 0; i < all.Count; i++)
        {
            var definition = all[i];
            if (!_technologies.TryGetValue(definition.Id, out var id)) return false;
            if (!Matches(definition.Effects, id)) return false;
        }
        return _programs is null || _programs.Current(this);
    }

    internal static unsafe NativeNationalModifiers Prepare(int count)
    {
        if (count == 0) return null;
        if (!Enabled || !CompatibleLayout)
        {
            KernelTelemetry.RecordFallback(Kernel, Enabled ? KernelFallbackReason.InvalidArgs :
                KernelFallbackReason.FlagDisabled, elements: count);
            return null;
        }
        if (!NativeKernelsLoader.TryOptionalExport(NativeKernelsLoader.CapAbiV1Base,
                "dof_national_modifiers_v1", out var run))
        {
            KernelTelemetry.RecordFallback(Kernel, KernelFallbackReason.NoCapability, elements: count);
            return null;
        }
        nint v2 = 0;
        if (EnablePrograms && sizeof(Government) == 16 && PoliticalPolicyCatalog.NationalCategories.Count <= 64)
            NativeKernelsLoader.TryOptionalExport(NativeKernelsLoader.CapAbiV1Base, "dof_national_modifiers_v2", out v2);
        return Snapshot(run, v2);
    }

    internal static NativeNationalModifiers PrepareDaily(int count) =>
        count > 0 ? Prepare(count) ?? Snapshot(0) : null;

    private static NativeNationalModifiers Snapshot(nint run, nint v2 = 0)
    {
        var started = run == 0 ? 0L : KernelTelemetry.Begin();
        var snapshot = run == 0 ? _managed : _current;
        if (snapshot is null || snapshot._technologyRevision != TechnologyCatalog.Revision ||
            snapshot._doctrineRevision != TacticalDoctrineCatalog.Revision || snapshot._run != run ||
            snapshot._v2 != v2 || !snapshot.CurrentEffects())
        {
            snapshot = new NativeNationalModifiers(run, v2);
            if (run == 0) _managed = snapshot;
            else _current = snapshot;
        }
        KernelTelemetry.EndPack(Kernel, started);
        return snapshot;
    }

    internal static void BuildRange(NativeNationalModifiers table, IReadOnlyList<Nation> nations, int from, int to)
    {
        for (int first = from; first < to; first += BatchSize)
        {
            var count = Math.Min(BatchSize, to - first);
            if (table is not null && table._run != 0)
            {
                var worker = _worker ??= new Worker();
                var success = worker.Build(table, nations, first, count);
                if (worker.Oversized) _worker = null;
                if (success) continue;
            }
            for (int i = first; i < first + count; i++) NationalModifiers.Build(nations[i], table);
        }
    }

    // Both daily paths bind in acquisition order. Check every public name even
    // on a same-length edit. An unsupported key falls back before adding any term.
    private bool BindTechnologies(Nation nation, out ReadOnlySpan<int> ids)
    {
        ids = default;
        var tech = CollectionsMarshal.AsSpan(nation.Technologies);
        if (tech.IsEmpty) return true;
        var cached = nation.ModifierTechnologyIds;
        if (cached is null || cached.Length < tech.Length)
            nation.ModifierTechnologyIds = cached = new int[tech.Length + 4];
        var names = _names;
        for (int i = 0; i < tech.Length; i++)
        {
            var id = cached[i];
            var name = tech[i];
            // Saved names usually have exactly the catalogue spelling. Keep
            // the case-insensitive comparison for scripts and older grants.
            if ((uint)id < (uint)names.Length &&
                (names[id] == name || string.Equals(names[id], name, StringComparison.OrdinalIgnoreCase)))
                continue;
            if (name is null || !_technologies.TryGetValue(name, out id)) id = names.Length;
            if (id < 0) return false;
            cached[i] = id;
        }
        ids = cached.AsSpan(0, tech.Length);
        return true;
    }

    internal bool TryAddTechnologies(Nation nation, float[] slots)
    {
        if (!BindTechnologies(nation, out var ids)) return false;
        foreach (var id in ids)
        {
            var end = _offsets[id + 1];
            for (int i = _offsets[id]; i < end; i++)
            {
                var term = _recipes[i];
                slots[term.Slot] += term.Value;
            }
        }
        return true;
    }

    // Only numeric storage is kept on the worker. Large one-off mod tables are
    // dropped rather than reserving their peak size on every thread forever.
    internal sealed partial class Worker
    {
        private readonly Country[] _countries = new Country[BatchSize];
        private readonly float[] _result = new float[BatchSize * Slots.Count];
        private readonly Shelf[] _shelves = new Shelf[BatchSize * DoctrineSlots.All.Length];
        private Term[] _terms = new Term[BatchSize * 16];
        private int[] _selected = new int[BatchSize * 4];
        private int _termCount, _shelfCount, _selectedCount, _index;
        internal bool Oversized => _terms.Length > 8192 || _selected.Length > 32768;

        internal void Add(int slot, float value)
        {
            if (_termCount == _terms.Length) Array.Resize(ref _terms, _termCount * 2);
            _terms[_termCount++] = new Term(slot, value);
        }

        internal void CourseDone() => _countries[_index].CourseEnd = _termCount;
        internal void StrategyDone() => _countries[_index].StrategyEnd = _termCount;
        internal void CabinetDone() => _countries[_index].CabinetEnd = _termCount;

        private void Select(int id)
        {
            if (_selectedCount == _selected.Length) Array.Resize(ref _selected, _selectedCount * 2);
            _selected[_selectedCount++] = id;
        }

        private bool Book(NativeNationalModifiers table, DoctrineTrack track)
        {
            if (track is not { Branch.Length: > 0, Known.Count: > 0 } ||
                !table._branches.TryGetValue(track.Branch, out var book)) return true;
            foreach (var key in track.Known)
            {
                if (key is null || !book.TryGetValue(key, out var id)) continue;
                if (id < 0) return false;
                Select(id);
            }
            return true;
        }

        private bool Pack(NativeNationalModifiers table, Nation nation)
        {
            TacticalDoctrines.EnsureShelves(nation);
            var prior = _shelfCount;
            var tracks = nation.TacticalDoctrine.Tracks;
            if (tracks.Count != 0)
            {
                foreach (var slot in DoctrineSlots.All)
                {
                    if (!tracks.TryGetValue(slot, out var track) || track is null) continue;
                    var first = _selectedCount;
                    if (!Book(table, track)) return false;
                    var middle = _selectedCount;
                    if (!Book(table, track.Companion)) return false;
                    if (first != _selectedCount) _shelves[_shelfCount++] = new Shelf(middle, _selectedCount);
                }
            }

            SelectPrograms(table._programs, nation);
            if (!table.BindTechnologies(nation, out var ids)) return false;
            var end = checked(_selectedCount + ids.Length);
            if (_selected.Length < end) Array.Resize(ref _selected, Math.Max(end, _selected.Length * 2));
            ids.CopyTo(_selected.AsSpan(_selectedCount));
            _selectedCount = end;

            ref var row = ref _countries[_index];
            row.ShelvesEnd = _shelfCount;
            row.SelectedEnd = _selectedCount;
            row.Cohesion = nation.UnionCohesion;
            row.WorkingShare = nation.WorkingShare;
            row.OldExcess = nation.OldShareExcess;
            row.YoungShare = nation.YoungShare;
            row.ShelfFraction = prior == _shelfCount ? 0f : TacticalDoctrines.SameShelfFraction(nation);
            row.Flags = (string.IsNullOrEmpty(nation.FormedNationId) ? 0 : Flags.Formed) |
                (nation.Parliament?.MilitaryBudgetCutActive == true ? Flags.BudgetCut : 0) |
                (nation.Parliament?.PeaceMandateActive == true ? Flags.PeaceMandate : 0);
            NationalModifiers.Pack(nation, this);
            row.TermsEnd = _termCount;
            return true;
        }

        internal unsafe bool Build(NativeNationalModifiers table, IReadOnlyList<Nation> nations, int first, int count)
        {
            var started = KernelTelemetry.Begin();
            _termCount = _shelfCount = _selectedCount = 0;
            for (_index = 0; _index < count; _index++)
            {
                if (Pack(table, nations[first + _index])) continue;
                KernelTelemetry.EndPack(Kernel, started);
                KernelTelemetry.RecordFallback(Kernel, KernelFallbackReason.InvalidArgs, elements: count);
                return false;
            }
            KernelTelemetry.EndPack(Kernel, started);

            var keys = Slots;
            started = KernelTelemetry.Begin();
            int rc = Evaluate(table, count, keys);
            if (rc != 0)
            {
                KernelTelemetry.RecordFallback(Kernel, KernelFallbackReason.NativeError, started, count);
                return false;
            }
            KernelTelemetry.RecordSuccess(Kernel, started, count);
            started = KernelTelemetry.Begin();
            for (int i = 0; i < count; i++)
            {
                var nation = nations[first + i];
                var slots = nation.ModifierSlots ??= new float[keys.Count];
                _result.AsSpan(i * keys.Count, keys.Count).CopyTo(slots);
                NationalModifiers.Publish(nation);
            }
            KernelTelemetry.EndApply(Kernel, started);
            return true;
        }

        private unsafe int Evaluate(NativeNationalModifiers table, int count, Keys keys)
        {
            fixed (Country* countries = _countries)
            fixed (Term* terms = _terms, recipes = table._recipes)
            fixed (Shelf* shelves = _shelves)
            fixed (int* selected = _selected, offsets = table._offsets)
            fixed (float* result = _result)
            {
                if (table._v2 != 0)
                {
                    var run = (delegate* unmanaged[Cdecl]<Keys*, Country*, int, Term*, int, Shelf*, int, int*, int,
                        int*, int, Term*, int, float*, int, Government*, int*, int, int>)table._v2;
                    fixed (Government* rows = _government)
                    fixed (int* defaults = table._programs.Defaults)
                        return run(&keys, countries, count, terms, _termCount, shelves, _shelfCount, selected,
                            _selectedCount, offsets, table._offsets.Length, recipes, table._recipes.Length,
                            result, count * keys.Count, rows, defaults, table._programs.Defaults.Length);
                }
                var legacy = (delegate* unmanaged[Cdecl]<Keys*, Country*, int, Term*, int, Shelf*, int, int*, int,
                    int*, int, Term*, int, float*, int, int>)table._run;
                return legacy(&keys, countries, count, terms, _termCount, shelves, _shelfCount,
                    selected, _selectedCount, offsets, table._offsets.Length, recipes, table._recipes.Length,
                    result, count * keys.Count);
            }
        }
    }
}
