// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation.Kernels;

/// <summary>Numeric workspace owned by the campaign's weekly survey. A paused
/// review keeps the survey's starting GDP but reads practice inputs live and
/// rebuilds the exact world sum in C# when a country learns a technology.</summary>
internal sealed class NativeResearchWeek
{
    internal static bool Enabled { get; set; } =
        Environment.GetEnvironmentVariable("DOF_NATIVE_RESEARCH_WEEK")?.ToLowerInvariant() is not ("0" or "false");
    private const KernelId Kernel = KernelId.ResearchWeek;

    [StructLayout(LayoutKind.Sequential)]
    private struct Country
    {
        public float Gdp;
        public int End;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Practice
    {
        public int Id;
        public uint Requirement;
        public float Cost, Familiarity;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Offer
    {
        public uint Active;
        public float Weekly, Share, Ceiling;
        public int Awarded;
        public float Spent;
    }

    private Country[] _countries = Array.Empty<Country>();
    private int[] _acquired = Array.Empty<int>();
    private ulong[] _coverage = Array.Empty<ulong>();
    private float[] _output = Array.Empty<float>();
    private Practice[] _entries = Array.Empty<Practice>();
    private TechnologyDefinition[] _definitions = Array.Empty<TechnologyDefinition>();
    private uint[] _requirements = Array.Empty<uint>();
    private readonly Dictionary<string, int> _ids = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<int> _fighting = new();
    private int _revision = -1, _count, _words;
    private nint _survey, _learned, _practice;
    private bool _ready, _uninterrupted;

    internal static unsafe bool CompatibleLayout =>
        sizeof(Country) == 8 && sizeof(Practice) == 16 && sizeof(Offer) == 24;

    private static void Grow<T>(ref T[] buffer, int required)
    {
        if (buffer.Length < required) buffer = new T[required + Math.Min(8192, 8 + required / 8)];
    }

    private void PrepareDefinitions()
    {
        if (_revision != TechnologyCatalog.Revision)
        {
            var all = TechnologyCatalog.All;
            _definitions = new TechnologyDefinition[all.Count];
            for (int i = 0; i < all.Count; i++) _definitions[i] = all[i];
            Array.Sort(_definitions, static (a, b) => string.CompareOrdinal(a.Id, b.Id));
            _ids.Clear();
            for (int i = 0; i < _definitions.Length; i++) _ids.Add(_definitions[i].Id, i);
            _revision = TechnologyCatalog.Revision;
            _requirements = new uint[all.Count];
        }
        // Category and icon are public. A script can edit them without a merge.
        for (int i = 0; i < _definitions.Length; i++)
            _requirements[i] = ResearchSystem.PracticeRequirement(_definitions[i]);
    }

    private bool Resolve() =>
        NativeKernelsLoader.TryOptionalExport(NativeKernelsLoader.CapAbiV1Base, "dof_research_survey_v1", out _survey) &&
        NativeKernelsLoader.TryOptionalExport(NativeKernelsLoader.CapAbiV1Base, "dof_research_learned_v1", out _learned) &&
        NativeKernelsLoader.TryOptionalExport(NativeKernelsLoader.CapAbiV1Base, "dof_research_practice_v1", out _practice);

    // Retired nations keep their full technology lists in a save. Only
    // positive output contributes to diffusion. An uninterrupted pass also
    // uses this list for practice in populated countries, even with zero GDP.
    private bool NeedsGrants(Nation n) => !(n.Gdp <= 0f) || (_uninterrupted && n.Population > 0);

    internal unsafe bool TrySurvey(Campaign campaign, Dictionary<string, float> known, out float world)
    {
        world = 0;
        _ready = false;
        _uninterrupted = Campaign.IsUnboundedStep;
        var nations = campaign.Nations;
        _count = nations.Count;
        if (!Enabled || !CompatibleLayout || !ResearchSystem.SupportsPracticeMasks || !Resolve())
        {
            KernelTelemetry.RecordFallback(Kernel, Enabled ? KernelFallbackReason.NoCapability :
                KernelFallbackReason.FlagDisabled, elements: _count);
            return false;
        }
        var started = KernelTelemetry.Begin();
        long acquired = 0;
        for (int i = 0; i < _count; i++)
            if (NeedsGrants(nations[i])) acquired += nations[i].Technologies.Count;
        _words = (int)((_count + 63L) / 64L);
        long blocks = (long)_words * TechnologyCatalog.All.Count;
        // A sparse mod can expose many definitions with almost no learners.
        // Leave those worlds on the dictionary path instead of growing a
        // technology-by-country bitmap without bound.
        if (acquired == 0 || blocks == 0 || acquired > 1 << 20 || blocks > 1 << 20)
        {
            KernelTelemetry.EndPack(Kernel, started);
            KernelTelemetry.RecordFallback(Kernel, KernelFallbackReason.ThresholdSkipped, elements: _count);
            return false;
        }

        PrepareDefinitions();
        Grow(ref _countries, _count);
        Grow(ref _acquired, (int)acquired);
        Grow(ref _coverage, (int)blocks);
        Grow(ref _output, _definitions.Length + 1);
        int next = 0;
        for (int i = 0; i < _count; i++)
        {
            var n = nations[i];
            if (!NeedsGrants(n))
            {
                _countries[i] = new Country { Gdp = n.Gdp, End = next };
                continue;
            }
            foreach (var name in n.Technologies)
            {
                if (name is null) continue;
                // Keep unknown grants in the legacy survey. A mod could
                // introduce a definition for one of them during a pause.
                if (!_ids.TryGetValue(name, out int id))
                {
                    KernelTelemetry.EndPack(Kernel, started);
                    KernelTelemetry.RecordFallback(Kernel, KernelFallbackReason.InvalidArgs, elements: _count);
                    return false;
                }
                _acquired[next++] = id;
            }
            _countries[i] = new Country { Gdp = n.Gdp, End = next };
        }
        if (_uninterrupted && ResearchSystem.FieldUseEnabled(campaign))
            ResearchSystem.FindFighters(campaign, _fighting);
        KernelTelemetry.EndPack(Kernel, started);
        if (next == 0) return false;

        var run = (delegate* unmanaged[Cdecl]<Country*, int, int*, int, ulong*, int, float*, int, int>)_survey;
        started = KernelTelemetry.Begin();
        int rc;
        fixed (Country* countries = _countries)
        fixed (int* learned = _acquired)
        fixed (ulong* coverage = _coverage)
        fixed (float* output = _output)
            rc = run(countries, _count, learned, next, coverage, (int)blocks, output, _definitions.Length + 1);
        if (rc != 0)
        {
            KernelTelemetry.RecordFallback(Kernel, KernelFallbackReason.NativeError, started, next);
            return false;
        }
        KernelTelemetry.RecordSuccess(Kernel, started, next);
        started = KernelTelemetry.Begin();
        world = _output[0];
        for (int id = 0; id < _definitions.Length; id++)
            if (_output[id + 1] != 0f) known[_definitions[id].Id] = _output[id + 1];
        KernelTelemetry.EndApply(Kernel, started);
        _ready = true;
        return true;
    }

    private bool Available(Campaign campaign)
    {
        if (!_ready) return false;
        _uninterrupted &= Campaign.IsUnboundedStep;
        if (!Enabled || _revision != TechnologyCatalog.Revision || campaign.Nations.Count != _count ||
            !NativeKernelsLoader.HasCapability(NativeKernelsLoader.CapAbiV1Base))
            _ready = false;
        return _ready;
    }

    internal unsafe bool TryLearned(Campaign campaign, int index, string id, out float output)
    {
        output = 0f;
        if (!Available(campaign) || !_uninterrupted || (uint)index >= (uint)_count ||
            !_ids.TryGetValue(id, out int code)) return false;
        var run = (delegate* unmanaged[Cdecl]<Country*, int, ulong*, int, int, float*, int>)_learned;
        float sum;
        var started = KernelTelemetry.Begin();
        int rc;
        fixed (Country* countries = _countries)
        fixed (ulong* column = &_coverage[code * _words])
            rc = run(countries, _count, column, _words, index, &sum);
        if (rc != 0)
        {
            _ready = false;
            KernelTelemetry.RecordFallback(Kernel, KernelFallbackReason.NativeError, started, _count);
            return false;
        }
        KernelTelemetry.RecordSuccess(Kernel, started, _count);
        output = sum;
        return true;
    }

    internal unsafe bool TryPractice(Campaign c, Nation nation, int index, float points, out float spent)
    {
        spent = 0f;
        if (!Available(c) || (uint)index >= (uint)_count) return false;
        if (!ResearchSystem.FieldUseEnabled(c) || !(points > 0f) || !float.IsFinite(points)) return true;

        var first = index == 0 ? 0 : _countries[index - 1].End;
        var count = _uninterrupted ? _countries[index].End - first : nation.Technologies.Count;
        if (count == 0) return true;
        if (count > 65536) return false;

        var started = KernelTelemetry.Begin();
        Grow(ref _entries, count);
        int used = 0;
        uint wanted = 0;
        for (int i = 0; i < count; i++)
        {
            int id;
            if (_uninterrupted) id = _acquired[first + i];
            else if (string.IsNullOrEmpty(nation.Technologies[i]) ||
                     !_ids.TryGetValue(nation.Technologies[i], out id)) continue;
            var tech = _definitions[id];
            var requirement = _uninterrupted ? _requirements[id] : ResearchSystem.PracticeRequirement(tech);
            if (requirement == 0 || !nation.HasTechnology(tech.Id)) continue;
            wanted |= requirement;
            _entries[used++] = new Practice { Id = id, Requirement = requirement, Cost = tech.Cost };
        }
        var active = ResearchSystem.ActivePractice(c, nation, wanted, _uninterrupted ? _fighting : null);
        if (active == 0)
        {
            KernelTelemetry.EndPack(Kernel, started);
            return true;
        }
        for (int i = 0; i < used; i++)
        {
            ref var entry = ref _entries[i];
            if ((entry.Requirement & active) != 0)
                entry.Familiarity = ResearchSystem.Familiarity(nation, _definitions[entry.Id].Id);
        }

        var offer = new Offer { Active = active, Weekly = points, Share = c.Defines.ResearchUseShare,
            Ceiling = c.Defines.ResearchUseCeiling };
        KernelTelemetry.EndPack(Kernel, started);
        var run = (delegate* unmanaged[Cdecl]<Offer*, Practice*, int, int>)_practice;
        started = KernelTelemetry.Begin();
        int rc;
        fixed (Practice* entries = _entries)
            rc = run(&offer, entries, used);
        if (rc != 0 || (uint)offer.Awarded > (uint)used)
        {
            KernelTelemetry.RecordFallback(Kernel, KernelFallbackReason.NativeError, started, used);
            return false;
        }
        KernelTelemetry.RecordSuccess(Kernel, started, used);
        started = KernelTelemetry.Begin();
        for (int i = 0; i < offer.Awarded; i++)
        {
            ref readonly var row = ref _entries[i];
            nation.TechnologyFamiliarity[_definitions[row.Id].Id] = row.Familiarity;
        }
        spent = offer.Spent;
        KernelTelemetry.EndApply(Kernel, started);
        return true;
    }
}
