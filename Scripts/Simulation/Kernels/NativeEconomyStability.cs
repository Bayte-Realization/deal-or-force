// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation.Kernels;

/// <summary>One contiguous snapshot for this campaign's economic settlement.
/// Ownership, titles and cultures are queried from the live world. Only numbers
/// cross the boundary, and nothing is published before a successful full batch.</summary>
internal sealed class NativeEconomyStability
{
    internal static bool Enabled { get; set; } =
        Environment.GetEnvironmentVariable("DOF_NATIVE_ECON_STABILITY")?.ToLowerInvariant() is not ("0" or "false");

    [StructLayout(LayoutKind.Sequential)]
    internal struct Rules
    {
        public int Day, Continuous, Capacity;
        public float Base, Tolerance, Living, Radicalism, Minority, Occupation, Literacy;
        public float CapitalShare, War, WarSupport, AllyShare, Imperial, Floor, Ceiling;
        public float MinorityRelief, StrainRelief, AutonomousWeight, ForeignThreshold, FrontierRelief;
    }

    [Flags]
    private enum Conflict : uint { None = 0, AtWar = 1, Principal = 2, LocalDispute = 4, Relocated = 8 }
    [Flags]
    private enum Territory : uint { None = 0, Capital = 1, Unclaimed = 2, Homeland = 4, Autonomous = 8 }

    [StructLayout(LayoutKind.Sequential)]
    private struct Country
    {
        public long Population;
        public uint End;
        public int Subjects;
        public Conflict Flags;
        public int FirstWarDay;
        public float LiteracyOffset, Support, Bias, Governance, Memory, Consent;
        public uint PrimaryStart, PrimaryEnd;
        public float Capital, CountryMean, WarCost, Overstretch, RawTarget, Target;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Region
    {
        public long Population;
        public Territory Flags;
        public int Provinces, Held;
        public float Living, Literacy, Urban, Radicalism, ForeignShare, Accepted, Divergence;
        public float Settled;
        public uint GroupStart, GroupEnd;
        public uint Reserved;
    }

    private const KernelId Kernel = KernelId.EconStability;
    private Country[] _countries = Array.Empty<Country>();
    private Region[] _regions = Array.Empty<Region>();
    private Rules _rules;
    private nint _evaluate;
    private int _regionCount;
    private int _count;
    private bool _estates;
    private long _pack;
    private IReadOnlyDictionary<string, ushort> _cultureSnapshot;
    private readonly Dictionary<string, int> _heads = new(StringComparer.OrdinalIgnoreCase);
    private int[] _sameName = Array.Empty<int>();
    private ushort[] _primary = Array.Empty<ushort>();
    private int _primaryCount;
    private bool _canBorrow;
    internal static unsafe bool CompatibleLayout =>
        sizeof(Rules) == 88 && sizeof(Country) == 80 && sizeof(Region) == 64;

    // SoA names are interned ordinally. PrimarySet is case-insensitive, so
    // every spelling in a loaded or modded table must match the same people.
    private void PrepareCultures(PopulationSoA population)
    {
        _primaryCount = 0;
        _canBorrow = population.IsBound && population.Cultures.Count <= ushort.MaxValue;
        if (!_canBorrow) return;
        var snapshot = population.CaptureCultureIds();
        if (ReferenceEquals(snapshot, _cultureSnapshot)) return;
        var names = population.Cultures;
        _heads.Clear();
        if (_sameName.Length < names.Count) _sameName = new int[names.Count + 16];
        for (int id = 0; id < names.Count; id++)
        {
            var name = names[id];
            _sameName[id] = _heads.GetValueOrDefault(name, -1);
            _heads[name] = id;
        }
        _cultureSnapshot = snapshot;
    }

    private void PackPrimaryCultures(string tag)
    {
        var names = DemographyCatalog.PrimaryCultures(tag);
        for (int i = 0; i < names.Count; i++)
        {
            if (!_heads.TryGetValue(names[i], out var head)) continue;
            for (int id = head; id >= 0; id = _sameName[id])
            {
                if (_primaryCount == _primary.Length) Array.Resize(ref _primary, Math.Max(64, _primaryCount * 2));
                _primary[_primaryCount++] = (ushort)id;
            }
        }
    }

    internal bool Begin(Campaign campaign, int nations, int estimatedRegions)
    {
        if (!Enabled || !NativeKernelsLoader.EnableEconomyDemoDefault)
        {
            KernelTelemetry.RecordFallback(Kernel, KernelFallbackReason.FlagDisabled, 0, nations);
            return false;
        }
        if (!NativeKernelsLoader.TryOptionalExport(NativeKernelsLoader.CapEconomyDemo,
                "dof_economy_stability_soa_v1", out _evaluate))
        {
            KernelTelemetry.RecordFallback(Kernel, KernelFallbackReason.NoCapability, 0, nations);
            return false;
        }
        if (nations <= 0 || !CompatibleLayout)
        {
            KernelTelemetry.RecordFallback(Kernel, KernelFallbackReason.InvalidArgs, 0, nations);
            return false;
        }

        _pack = KernelTelemetry.Begin();
        _count = nations;
        _regionCount = 0;
        PrepareCultures(campaign.Population);
        if (_countries.Length < nations) _countries = new Country[nations + 16];
        if (_regions.Length < estimatedRegions) _regions = new Region[estimatedRegions + 32];
        var weights = StabilityCore.Weights;
        var d = campaign.Defines;
        _estates = EstateCouncil.Active(campaign);
        _rules = new Rules
        {
            Day = campaign.ElapsedDays,
            Continuous = campaign.HistoricalEra?.Continuous == true ? 1 : 0,
            Capacity = d.BaseImperialCapacity,
            Base = weights.Base,
            Tolerance = weights.LivingTolerance,
            Living = weights.Living, Radicalism = weights.Radicalism, Minority = weights.Minority,
            Occupation = weights.Occupation, Literacy = weights.Literacy,
            CapitalShare = weights.CapitalShare,
            War = weights.War, WarSupport = weights.WarSupport, AllyShare = weights.WarAllyShare,
            Imperial = weights.ImperialOverstretch, Floor = weights.Floor, Ceiling = weights.Ceiling,
            MinorityRelief = d.AcceptanceMinorityRelief, StrainRelief = d.AcceptanceOverstretchRelief,
            AutonomousWeight = d.AutonomyOverstretchWeight,
            ForeignThreshold = ConquestAcceptance.UnentitledForeignShare,
            FrontierRelief = EstateCouncil.PreIndustrial(campaign) ? d.FrontierStabilityRelief : 0f
        };
        return true;
    }

    internal void Pack(Campaign campaign, Nation nation, int index, StabilityCore.WeekIndex week)
    {
        // Use the owning country's region order, as in StabilityCore.Target.
        var states = campaign.StatesOf(nation.MapIndex);
        var end = checked(_regionCount + states.Length);
        if (end > _regions.Length) Array.Resize(ref _regions, end + 32);
        var war = week.Wars(nation.Id);
        var primaryStart = _primaryCount;
        var borrow = _canBorrow && !string.IsNullOrEmpty(nation.Tag);
        if (borrow && states.Length != 0) PackPrimaryCultures(nation.Tag);
        _countries[index] = new Country
        {
            Population = nation.Population, End = (uint)end, Subjects = week.Subjects(campaign, nation.Id),
            Flags = (war.Active ? Conflict.AtWar : 0) | (war.Principal ? Conflict.Principal : 0) |
                    (war.SingleBorderWar ? Conflict.LocalDispute : 0) |
                    (nation.GovernmentSeatProvinceId > 0 ? Conflict.Relocated : 0),
            FirstWarDay = war.FirstDay,
            PrimaryStart = (uint)primaryStart, PrimaryEnd = (uint)_primaryCount,
            LiteracyOffset = nation.LiteracyOffset, Support = nation.WarSupport,
            Bias = nation.StabilityBias, Governance = nation.StabilityGovernance,
            Memory = SocialMemory.StabilityEffect(campaign, nation),
            Consent = _estates ? EstateCouncil.Read(nation).Effect(campaign) : 0f
        };
        campaign.Homelands.TryGetValue(nation.Id, out var home);
        foreach (var state in states)
        {
            var control = ControlTally.World(campaign, nation.MapIndex, state.MapIndex);
            int first = 0, count = 0;
            float foreign = 0f;
            if (!borrow || !state.TryGetUnexposedSoASlice(out var population, out first, out count) ||
                !ReferenceEquals(campaign.Population, population))
            {
                first = count = 0;
                foreign = EconomySystem.ForeignShare(state, nation.Tag);
            }
            var homeland = TerritorialClaims.TitleWithHomelands(nation, state, home) == TerritorialTitle.Homeland;
            _regions[_regionCount++] = new Region
            {
                Population = state.Population,
                Flags = (state.MapIndex == nation.CapitalStateMapIndex ? Territory.Capital : 0) |
                        (state.Unclaimed ? Territory.Unclaimed : 0) |
                        (homeland ? Territory.Homeland : 0) |
                        (RegionalAutonomy.Autonomous(state) ? Territory.Autonomous : 0),
                Provinces = control.Provinces, Held = control.Held,
                Living = state.StandardOfLiving, Literacy = state.Literacy, Urban = state.Urbanization,
                Radicalism = state.Radicalism, ForeignShare = foreign,
                GroupStart = (uint)first, GroupEnd = (uint)(first + count),
                Accepted = ConquestAcceptance.Of(state, nation), Divergence = state.PoliticalDivergence
            };
        }
    }

    internal unsafe bool Evaluate(PopulationSoA population)
    {
        KernelTelemetry.EndPack(Kernel, _pack);
        var run = (delegate* unmanaged[Cdecl]<Rules*, Country*, uint, Region*, uint, long*, ushort*, uint, ushort*, uint, int>)_evaluate;
        var start = KernelTelemetry.Begin();
        int rc;
        fixed (Rules* rules = &_rules)
        fixed (Country* countries = _countries)
        fixed (Region* regions = _regions)
        fixed (long* sizes = population.RawSize)
        fixed (ushort* cultures = population.RawCultureId)
        fixed (ushort* primary = _primary)
            rc = run(rules, countries, (uint)_count, regions, (uint)_regionCount, sizes, cultures,
                (uint)population.Count, primary, (uint)_primaryCount);
        if (rc != 0)
        {
            KernelTelemetry.RecordFallback(Kernel, KernelFallbackReason.NativeError, start, _count);
            return false;
        }
        KernelTelemetry.RecordSuccess(Kernel, start, _count);
        return true;
    }

    internal float Apply(Campaign campaign, Nation nation, int index, Breakdown drivers)
    {
        // The v1 row has no field for an additive offset. Recalculate just this country
        // so the target, drivers and stored strain use the same order of float operations.
        if (NationalModifiers.OfSlot(nation, NationalModifiers.SlotOverstretch) != 0f)
            return StabilityCore.Target(campaign, nation, drivers);
        ref readonly var result = ref _countries[index];
        var start = index == 0 ? 0 : (int)_countries[index - 1].End;
        var states = campaign.StatesOf(nation.MapIndex);
        for (int i = 0; i < states.Length; i++)
            states[i].Stability = _regions[start + i].Settled;
        nation.ImperialOverstretch = result.Overstretch;
        if (drivers is not null)
            StabilityCore.RecordDrivers(nation, drivers, StabilityCore.Weights, result.Capital,
                result.CountryMean, result.WarCost, result.Overstretch, result.Memory, result.Consent, result.RawTarget);
        return result.Target;
    }
}
