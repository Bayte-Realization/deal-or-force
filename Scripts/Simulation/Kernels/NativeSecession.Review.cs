// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation.Kernels;

internal static partial class NativeSecession
{
    private const uint Blocked = 1, ListShare = 2, CanSplit = 4, National = 8, Federal = 16,
        Losing = 32, Torn = 64, Ripe = 128;
    private const KernelId Kernel = KernelId.Secession;
    private const int Limit = 1_048_576;

    [StructLayout(LayoutKind.Sequential)]
    private struct Rules
    {
        public float ForeignMinimum, DivergenceMinimum, ApprovalCeiling, StabilityCeiling,
            Base, RadicalismFloor, Radicalism, WeaknessFloor, Weakness,
            War, CivilWar, FederalScale, Overstretch;

        public Rules(SecessionWeights weights, Defines defines)
        {
            ForeignMinimum = weights.MinimumForeignShare;
            DivergenceMinimum = defines.CenterRegionIdeologySplit;
            ApprovalCeiling = defines.FederalGovernmentApprovalCeiling;
            StabilityCeiling = defines.FederalStabilityCeiling;
            Base = weights.Base;
            RadicalismFloor = weights.RadicalismFloor;
            Radicalism = weights.Radicalism;
            WeaknessFloor = weights.WeaknessFloor;
            Weakness = weights.Weakness;
            War = weights.WarMultiplier;
            CivilWar = defines.SecessionCivilWarMultiplier;
            FederalScale = defines.FederalPressureScale;
            Overstretch = defines.SecessionOverstretchMultiplier;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Region
    {
        public int Start, Count, PrimaryStart, PrimaryCount;
        public uint Flags;
        public float Pressure, Stability, Radicalism, Divergence, Approval, OwnerStability,
            Overstretch, Foreign, IdentityWeight, Cycle, Relief;
    }

    [ThreadStatic] private static Review _review;

    /// <summary>
    /// Review one uninterrupted stretch of countries. Commit only through the
    /// first country that may transfer land. Its resolution may change ownership,
    /// primary cultures or war status for everyone still to come.
    /// </summary>
    internal static bool TryAdvance(Campaign campaign, IReadOnlyList<Nation> nations, int first, int end,
        out int last, out List<ScenarioState> ripe)
    {
        last = first;
        ripe = null;
        if (first < 0 || first >= end || end > nations.Count ||
            !NativeKernelsLoader.TrySecession("dof_secession_census_v1", out var census) ||
            !NativeKernelsLoader.TrySecession("dof_secession_advance_v1", out var advance)) return false;
        var population = campaign.Population;
        if (population.Count <= 0 || population.Count > population.RawSize.Length ||
            population.RawSize.Length != population.RawCultureId.Length ||
            population.Cultures.Count is < 1 or > 65536) return false;

        var review = _review ??= new Review();
        try
        {
            var pack = KernelTelemetry.Begin();
            var rules = new Rules(SecessionCore.Weights, campaign.Defines);
            bool packed = review.Pack(campaign, nations, first, end);
            KernelTelemetry.EndPack(Kernel, pack);
            if (!packed)
            {
                KernelTelemetry.RecordFallback(Kernel, KernelFallbackReason.ThresholdSkipped);
                return false;
            }
            if (!review.Run(census, advance, rules, campaign, nations)) return false;
            var apply = KernelTelemetry.Begin();
            last = review.Apply(campaign, nations, end, out ripe);
            KernelTelemetry.EndApply(Kernel, apply);
            return true;
        }
        finally
        {
            review.Clear();
        }
    }

    private sealed class Review
    {
        // A culture id table is ordinal, while a country's primary set is
        // ordinal-ignore-case. Multiple spellings can therefore share one code.
        // PopulationSoA replaces the read-only snapshot on append or reload,
        // including a different campaign that happens to have the same counts.
        private IReadOnlyDictionary<string, ushort> _source;
        private readonly Dictionary<string, int> _classes = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<int> _maps = new();
        private int[] _keys = Array.Empty<int>();
        private int[] _primaries = new int[64];
        private Region[] _regions = new Region[64];
        private int[] _owners = new int[64];
        private ScenarioState[] _states = new ScenarioState[64];
        private int _count, _primaryCount;

        public void Clear()
        {
            Array.Clear(_states, 0, _count);
            _count = _primaryCount = 0;
            _maps.Clear();
        }

        private void Index(PopulationSoA population)
        {
            var source = population.CaptureCultureIds();
            var names = population.Cultures;
            if (ReferenceEquals(_source, source) && _keys.Length >= names.Count) return;
            if (_keys.Length < names.Count) _keys = new int[names.Count];
            _classes.Clear();
            for (int i = 0; i < names.Count; i++)
            {
                if (!_classes.TryGetValue(names[i], out int key)) _classes.Add(names[i], key = i);
                _keys[i] = key;
            }
            _source = source;
        }

        public bool Pack(Campaign campaign, IReadOnlyList<Nation> nations, int first, int end)
        {
            var population = campaign.Population;
            Index(population);
            var federal = campaign.FeatureEnabled("federal_fracture") &&
                campaign.FeatureEnabled("political_cohorts") && campaign.FeatureEnabled("secession");
            var minimum = SecessionCore.Weights.MinimumPopulation;
            for (int ni = first; ni < end; ni++)
            {
                var owner = nations[ni];
                if (owner.Population <= 0 || owner.Movement is not null) continue;
                var states = campaign.StatesOf(owner.MapIndex);
                if (states.Length == 0) continue;
                // Two aliases for the same holder could update one state twice.
                if (!_maps.Add(owner.MapIndex) || states.Length > Limit - _count) return false;
                int primaryStart = _primaryCount;
                if (DemographyCatalog.PrimarySet(owner.Tag) is HashSet<string> own)
                {
                    if (own.Count > Limit - _primaryCount) return false;
                    if (own.Count > _primaries.Length - _primaryCount)
                        Array.Resize(ref _primaries, Math.Max(_primaryCount + own.Count, _primaries.Length * 2));
                    foreach (var culture in own)
                        if (culture is not null && _classes.TryGetValue(culture, out int key))
                            _primaries[_primaryCount++] = key;
                }
                if (states.Length > _regions.Length - _count)
                {
                    int capacity = Math.Max(_count + states.Length, _regions.Length * 2);
                    Array.Resize(ref _regions, capacity);
                    Array.Resize(ref _owners, capacity);
                    Array.Resize(ref _states, capacity);
                }
                foreach (var state in states)
                {
                    _states[_count] = state;
                    _owners[_count] = ni;
                    ref var region = ref _regions[_count++];
                    region = new Region { Pressure = state.SecessionPressure };
                    if (state.Population < minimum || RevoltRecovery.DaysLeft(campaign, owner, state) > 0)
                    {
                        region.Flags = Blocked;
                        continue;
                    }
                    region.PrimaryStart = primaryStart;
                    region.PrimaryCount = _primaryCount - primaryStart;
                    if (string.IsNullOrEmpty(owner.Tag) ||
                        !state.TryGetUnexposedSoASlice(out var soa, out region.Start, out region.Count) ||
                        !ReferenceEquals(soa, population))
                    {
                        // An edited list, when present, is still authoritative.
                        region.Flags = ListShare;
                        region.Foreign = EconomySystem.ForeignShare(state, owner.Tag);
                    }
                    if (federal && state.MapIndex != owner.CapitalStateMapIndex) region.Flags |= CanSplit;
                    region.Stability = state.Stability;
                    region.Radicalism = state.Radicalism;
                    region.Divergence = state.PoliticalDivergence;
                    region.Approval = state.GovernmentApproval;
                    region.OwnerStability = owner.Stability;
                    region.Overstretch = owner.ImperialOverstretch;
                }
            }
            return _count >= 8;
        }

        private void Complete(Campaign campaign, IReadOnlyList<Nation> nations)
        {
            var exponent = MathF.Max(0.01f, SecessionCore.Weights.Nationality);
            int previous = -1;
            uint war = 0;
            float cycle = 0;
            for (int i = 0; i < _count; i++)
            {
                ref var region = ref _regions[i];
                if ((region.Flags & (National | Federal)) == 0) continue;
                var owner = nations[_owners[i]];
                var state = _states[i];
                bool federal = (region.Flags & Federal) != 0;
                if (federal && !SecessionCore.TailFederalCheck(campaign, owner, state))
                {
                    region.Flags &= ~Federal;
                    continue;
                }
                if (previous != _owners[i])
                {
                    previous = _owners[i];
                    var (losing, torn) = SecessionCore.WarStatus(campaign, owner);
                    war = (losing ? Losing : 0) | (torn ? Torn : 0);
                    cycle = SecessionCore.CycleScale(campaign, owner);
                }
                // Rust's powf need not round as the host's MathF.Pow does.
                var identity = federal ? region.Divergence : region.Foreign;
                region.IdentityWeight = MathF.Pow(M.Clamp01(identity), exponent);
                region.Flags |= war;
                region.Cycle = cycle;
                region.Relief = SocialMemory.BorderRelief(campaign, state);
            }
        }

        public unsafe bool Run(nint census, nint advance, Rules rules, Campaign campaign, IReadOnlyList<Nation> nations)
        {
            var population = campaign.Population;
            var classify = (delegate* unmanaged[Cdecl]<Rules*, Region*, int, long*, ushort*, int,
                int*, int, int*, int, int>)census;
            int status;
            long started = KernelTelemetry.Begin();
            fixed (Region* regions = _regions)
            fixed (long* sizes = population.RawSize)
            fixed (ushort* cultures = population.RawCultureId)
            fixed (int* keys = _keys, primary = _primaries)
                status = classify(&rules, regions, _count, sizes, cultures, population.Count,
                    keys, population.Cultures.Count, primary, _primaryCount);
            if (!Success(started, status)) return false;
            var pack = KernelTelemetry.Begin();
            Complete(campaign, nations);
            KernelTelemetry.EndPack(Kernel, pack);
            var step = (delegate* unmanaged[Cdecl]<Rules*, Region*, int, int>)advance;
            started = KernelTelemetry.Begin();
            fixed (Region* regions = _regions) status = step(&rules, regions, _count);
            return Success(started, status);
        }

        private bool Success(long started, int status)
        {
            if (status != 1)
            {
                KernelTelemetry.RecordFallback(Kernel, status == -2
                    ? KernelFallbackReason.InvalidArgs : KernelFallbackReason.NativeError, started, _count);
                return false;
            }
            KernelTelemetry.RecordSuccess(Kernel, started, _count);
            return true;
        }

        public int Apply(Campaign campaign, IReadOnlyList<Nation> nations, int end, out List<ScenarioState> ripe)
        {
            int last = end - 1;
            ripe = null;
            for (int i = 0; i < _count && _owners[i] <= last; i++)
            {
                ref var region = ref _regions[i];
                _states[i].SecessionPressure = region.Pressure;
                if ((region.Flags & Ripe) == 0 ||
                    campaign.ElapsedDays - nations[_owners[i]].LastSecessionDay < SecessionCore.Weights.CooldownDays)
                    continue;
                last = _owners[i];
                (ripe ??= new List<ScenarioState>()).Add(_states[i]);
            }
            return last;
        }
    }
}
