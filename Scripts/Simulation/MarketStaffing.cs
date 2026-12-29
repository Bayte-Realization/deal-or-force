// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

public sealed partial class Nation
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool RepriceAfterJobChange;
}

public static partial class MarketSystem
{
    private static volatile int _jobCacheVersion = -1;
    private static float[] _jobOrderJobs = Array.Empty<float>();
    private static bool _hasExtraJobBuildings;

    private static void EnsureJobOrderCache()
    {
        var ver = BuildingCatalog.Version;
        if (_jobCacheVersion == ver && _jobOrderJobs.Length == JobOrder.Length) return;
        var arr = new float[JobOrder.Length];
        for (var i = 0; i < JobOrder.Length; i++)
            arr[i] = BuildingCatalog.Get(JobOrder[i]).Jobs;
        _jobOrderJobs = arr;
        _hasExtraJobBuildings = BuildingCatalog.HasExtraJobBuildings;
        _jobCacheVersion = ver;
    }

    // Preserve the installed base catalogue order for deterministic arithmetic.
    private static readonly BuildingKind[] JobOrder =
    {
        BuildingKind.Agriculture, BuildingKind.CivilianIndustry, BuildingKind.ExtractionIndustry,
        BuildingKind.ArmsIndustry, BuildingKind.PowerPlant, BuildingKind.Infrastructure,
        BuildingKind.Refinery, BuildingKind.ChemicalPlant, BuildingKind.Smelter,
        BuildingKind.ElectronicsPlant, BuildingKind.Shipyard, BuildingKind.Port,
        BuildingKind.RailNetwork, BuildingKind.ResearchLab,
        // Civic jobs share a labour pool with private employers. Mods can staff barracks as well.
        BuildingKind.University, BuildingKind.Hospital, BuildingKind.Barracks
    };

    private static readonly int[] JobSlotByKind = BuildJobSlotByKind();

    private static int[] BuildJobSlotByKind()
    {
        var max = 0;
        for (var i = 0; i < JobOrder.Length; i++)
            if ((int)JobOrder[i] > max) max = (int)JobOrder[i];
        var map = new int[max + 1];
        Array.Fill(map, -1);
        for (var i = 0; i < JobOrder.Length; i++)
            map[(int)JobOrder[i]] = i;
        return map;
    }

    // Raw vacancies remain available for a campaign without the household model.
    internal static float JobsDemanded(ScenarioState state, Nation nation = null) =>
        ShiftDemand(state, nation, new EconomyValueAdded.BuildingScale(state, null, raw: true), null, out _);

    internal static float RegionalJobDemand(Campaign world, Nation nation, ScenarioState state)
    {
        if (!HasHouseholdJobs(world, state))
            return EconomyValueAdded.AdaptiveStaffingJobs(world, nation, state, JobsDemanded(state, nation));
        var scale = new EconomyValueAdded.BuildingScale(state, world.Defines);
        return ShiftDemand(state, nation, scale, null, out _) * EconomyValueAdded.StaffingScale(world, state, null);
    }

    // Earlier saves counted a whole supply chain as the plant's on-site workforce.
    // Keep those residents employed in outside occupations. Never add population,
    // undo an existing shortage, or re-run this on a current save / host snapshot.
    internal static void ReconcileLegacyEmployment(Campaign world)
    {
        if (!world.HouseholdStaffingEnabled) return;
        foreach (var state in world.States)
        {
            if (state.NonBuildingJobs < 0f || state.Buildings.Count == 0 || !HasHouseholdJobs(world, state)) continue;
            var nation = world.NationByMapIndex(state.NationMapIndex);
            if (nation is null || nation.Landless) continue;
            float jobs = RegionalJobDemand(world, nation, state);
            if (jobs <= 0f) continue;
            float employed = WorkersAvailable(state);
            state.NonBuildingJobs = MathF.Max(state.NonBuildingJobs, employed - jobs);
            nation.CapitalIntensityReference = 0f;
            nation.RepriceAfterJobChange = true;
        }
    }

    // Direct shifts in the new building. Infrastructure can also improve
    // productivity at other sites, which is outside the crew of the new site.
    internal static float DirectJobs(Campaign world, Nation nation, ScenarioState state, BuildingKind kind,
        bool additional)
    {
        float baseJobs = BuildingCatalog.Get(kind).Jobs;
        if (baseJobs <= 0f) return 0f;
        baseJobs *= ProductionMethods.StaffingMultiplier(nation, kind);
        if (state is null) return additional ? baseJobs : 0f;
        var plusOne = additional ? kind : (BuildingKind?)null;
        var scale = new EconomyValueAdded.BuildingScale(state, world?.Defines, plusOne, CivilianSites.OrderSize(world, nation, state, plusOne), raw: !HasHouseholdJobs(world, state));
        int count = state.Buildings.GetValueOrDefault(kind);
        float units = scale.EffectiveUnits(kind, count);
        if (additional) units = MathF.Max(0f, scale.EffectiveUnits(kind, count + 1) - units);
        return units * baseJobs * EconomyValueAdded.StaffingScale(world, state, plusOne);
    }

    // Staff a slot once, in the same catalogue order during the market pass,
    // the household review and the preview. Outside occupations are separate.
    private static float ShiftDemand(ScenarioState state, Nation nation, EconomyValueAdded.BuildingScale scale,
        BuildingKind? plusOne, out float publicJobs)
    {
        publicJobs = 0f;
        if (state.Buildings.Count == 0 && !plusOne.HasValue) return 0f;
        EnsureJobOrderCache();
        Span<int> counts = stackalloc int[JobOrder.Length];
        counts.Clear();
        bool extras = CountLevels(state, counts, plusOne);
        float jobs = 0f;
        var weights = _jobOrderJobs;
        for (int k = 0; k < JobOrder.Length; k++)
        {
            if (counts[k] <= 0 || weights[k] <= 0) continue;
            var kind = JobOrder[k];
            float demand = scale.EffectiveUnits(kind, counts[k]) * weights[k] *
                ProductionMethods.StaffingMultiplier(nation, kind);
            jobs += demand;
            if (kind is BuildingKind.University or BuildingKind.Hospital) publicJobs += demand;
        }
        if (extras) AddCustomShifts(state, nation, scale, plusOne, ref jobs);
        return jobs;
    }

    private static bool CountLevels(ScenarioState state, Span<int> counts, BuildingKind? plusOne)
    {
        bool extras = false;
        foreach (var (kind, count) in state.Buildings)
        {
            int k = (int)kind;
            if ((uint)k < (uint)JobSlotByKind.Length && JobSlotByKind[k] >= 0)
                counts[JobSlotByKind[k]] = count;
            else if (count > 0) extras = true;
        }
        if (plusOne is { } next)
        {
            if ((uint)next < (uint)JobSlotByKind.Length && JobSlotByKind[(int)next] >= 0)
                counts[JobSlotByKind[(int)next]]++;
            else extras = true;
        }
        return extras && _hasExtraJobBuildings;
    }

    private static void AddCustomShifts(ScenarioState state, Nation nation, EconomyValueAdded.BuildingScale scale,
        BuildingKind? plusOne, ref float jobs)
    {
        foreach (var (kind, count) in state.Buildings)
        {
            if ((int)kind <= (int)BuildingKind.ResearchLab || count <= 0) continue;
            float effective = scale.EffectiveUnits(kind, count + (kind == plusOne ? 1 : 0));
            jobs += effective * BuildingCatalog.Get(kind).Jobs * ProductionMethods.StaffingMultiplier(nation, kind);
        }
        if (plusOne is { } extra && (int)extra > (int)BuildingKind.ResearchLab &&
            state.Buildings.GetValueOrDefault(extra) <= 0)
            jobs += BuildingCatalog.Get(extra).Jobs * ProductionMethods.StaffingMultiplier(nation, extra);
    }

    // Existing campaigns were calibrated at 62% working age. Preserve their operation order.
    internal static float LegacyWorkersAvailable(ScenarioState state) =>
        state.SowingAbsences > 0 ? MathF.Max(0f, LegacyWorkers(state) - state.SowingAbsences / 1_000_000f) : LegacyWorkers(state);

    private static float LegacyWorkers(ScenarioState state)
    {
        const float WorkingAgeShare = 0.62f;
        if (state.TryGetUnexposedSoASlice(out var soa, out var offset, out var count))
        {
            if (count == 0) return state.Population / 1_000_000f * WorkingAgeShare;
            var sizes = soa.RawSize;
            var emp = soa.RawEmployment;
            var cs = soa.RawClassAndSector;
            var end = offset + count;
            var sum = 0f;
            for (var i = offset; i < end; i++)
            {
                var participation = PopulationSoA.IsUpper(cs[i]) != 0 ? 0.15f : 1f;
                sum += sizes[i] / 1_000_000f * WorkingAgeShare * emp[i] * participation;
            }
            return sum;
        }

        var groups = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(state.PopulationGroups);
        if (groups.Length == 0) return state.Population / 1_000_000f * WorkingAgeShare;

        var workers = 0f;
        for (var i = 0; i < groups.Length; i++)
        {
            var group = groups[i];
            // The upper class runs capital rather than filling a shift; everyone else works.
            var participation = group.Class == SocialClass.Upper ? 0.15f : 1f;
            workers += group.Size / 1_000_000f * WorkingAgeShare * group.Employment * participation;
        }
        return workers;
    }

    /// <summary>Employed working-age residents in millions, using the household participation rules.</summary>
    internal static float WorkersAvailable(ScenarioState state) => CountWorkers(state, out _);

    private static float CountWorkers(ScenarioState state, out float labour)
    {
        float workers = ResidentWorkers(state, out labour);
        if (state.SowingAbsences <= 0) return workers;
        float absent = state.SowingAbsences / 1_000_000f;
        labour = MathF.Max(0f, labour - absent);
        return MathF.Max(0f, workers - absent);
    }

    private static float ResidentWorkers(ScenarioState state, out float labour)
    {
        var share = DemographicCycle.WorkingShare(state);
        labour = Math.Max(0, state.Population) / 1_000_000f * share;
        var workers = 0f;
        var eligible = 0f;
        if (state.TryGetUnexposedSoASlice(out var soa, out var offset, out var count))
        {
            if (count == 0) return labour;
            var sizes = soa.RawSize;
            var emp = soa.RawEmployment;
            var cs = soa.RawClassAndSector;
            var end = offset + count;
            for (var i = offset; i < end; i++)
            {
                var participation = PopulationSoA.IsUpper(cs[i]) != 0 ? 0.15f : 1f;
                var active = sizes[i] / 1_000_000f * share * participation;
                eligible += active;
                workers += active * M.Clamp01(emp[i]);
            }
        }
        else
        {
            var groups = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(state.PopulationGroups);
            if (groups.Length == 0) return labour;
            for (var i = 0; i < groups.Length; i++)
            {
                var group = groups[i];
                var participation = group.Class == SocialClass.Upper ? 0.15f : 1f;
                var active = group.Size / 1_000_000f * share * participation;
                eligible += active;
                workers += active * M.Clamp01(group.Employment);
            }
        }
        labour = MathF.Min(labour, eligible);
        return Math.Clamp(workers, 0f, labour);
    }

    internal readonly record struct RegionStaffing(float Labour, float Employed, float PlantJobs,
        float PublicJobs, float OutsideJobs, float ServiceCoverage)
    {
        internal float ServiceWorkers => MathF.Min(Employed, (PublicJobs + OutsideJobs) * ServiceCoverage);
        internal float PlantWorkers => MathF.Max(0f, Employed - ServiceWorkers);
        internal float PlantCoverage => PlantJobs > 0f ? M.Clamp01(PlantWorkers / PlantJobs) : 1f;
        internal float Employment => Labour > 0f ? M.Clamp01(Employed / Labour) : 0f;
    }

    internal static bool HasHouseholdJobs(Campaign campaign, ScenarioState state) =>
        campaign is { HouseholdStaffingEnabled: true, Defines: { HouseholdDynamicsEnabled: true, OrganicValueAddedGdpEnabled: true } }
            && (state.NonBuildingJobs >= 0f || state.PopulationGroupCount > 0);

    // Until the first household review, outside work is inferred from installed
    // shifts. Capture it before changing the roster, never on a quote or order.
    internal static void PreserveOpeningJobs(Campaign campaign, ScenarioState state, BuildingKind kind,
        Nation nation = null)
    {
        if (state.NonBuildingJobs >= 0f || !HasHouseholdJobs(campaign, state)) return;
        // Transport levels also change staffing at other workplaces.
        if (kind is not (BuildingKind.Infrastructure or BuildingKind.RailNetwork) &&
            BuildingCatalog.Get(kind).Jobs <= 0f) return;
        state.NonBuildingJobs = StaffRegion(campaign, state, nation: nation).OutsideJobs;
    }

    internal static RegionStaffing StaffRegion(Campaign campaign, ScenarioState state, BuildingKind? plusOne = null, Nation nation = null)
    {
        var employed = CountWorkers(state, out var labour);
        nation ??= campaign.NationByMapIndex(state.NationMapIndex);
        var scale = new EconomyValueAdded.BuildingScale(state, campaign.Defines, plusOne, CivilianSites.OrderSize(campaign, nation, state, plusOne));
        var jobs = ShiftDemand(state, nation, scale, plusOne, out var civic);
        var factor = EconomyValueAdded.StaffingScale(campaign, state, plusOne);
        var plant = MathF.Max(0f, jobs - civic) * factor;
        civic *= factor;
        // Outside positions are the household review's existing service and self-employment jobs.
        // At most the whole employed workforce can seek plant shifts. Further vacancies dilute
        // those shifts, while retaining the same headcount in teaching, care and other services.
        // Prorating a shortage leaves a way to reopen a plant even when outside jobs exceed labour.
        // Day-zero prices must already use the same shifts as the first household review.
        // Infer outside jobs from the installed vacancies, as HouseholdEconomy does once.
        // A hypothetical construction preview must not change this opening allocation.
        float outside;
        if (state.NonBuildingJobs >= 0f) outside = MathF.Min(state.NonBuildingJobs, employed);
        else
        {
            float installed = plusOne.HasValue ? RegionalJobDemand(campaign, nation, state) : jobs * factor;
            outside = MathF.Max(0f, employed - installed);
        }
        var claims = outside + civic + MathF.Min(plant, employed);
        var coverage = claims > employed ? employed / claims : 1f;
        return new RegionStaffing(labour, employed, plant, civic, outside, coverage);
    }

    // Shared by native packing, the managed path and the read-only construction preview.
    private struct NationalStaffing
    {
        private float _plantJobs, _plantWorkers;
        private bool _reviewed;
        internal float Jobs, Workers;

        internal void Include(Campaign campaign, Nation nation, ScenarioState state)
        {
            if (HasHouseholdJobs(campaign, state))
            {
                var staff = StaffRegion(campaign, state, nation: nation);
                _reviewed = true;
                Jobs += staff.PlantJobs + staff.PublicJobs;
                Workers += staff.Employed;
                _plantJobs += staff.PlantJobs;
                _plantWorkers += staff.PlantWorkers;
            }
            else
            {
                var jobs = JobsDemanded(state, nation);
                var workers = campaign.HouseholdStaffingEnabled ? WorkersAvailable(state) : LegacyWorkersAvailable(state);
                Jobs += jobs;
                Workers += workers;
                _plantJobs += jobs;
                _plantWorkers += workers;
            }
        }

        internal float Apply(Campaign campaign, Nation nation)
        {
            // Legacy economies and regions without employment data use the original estimate.
            nation.EmployedShare = !_reviewed ? StaffingShare(Jobs, Workers) :
                _plantJobs > 0f ? M.Clamp01(_plantWorkers / _plantJobs) : 1f;
            if (nation.CapitalIntensityReference <= 0f && Jobs > 0.001f && Workers > 0.001f)
                nation.CapitalIntensityReference = Jobs / Workers;
            return NationalOutputFactor(campaign, nation, Jobs, Workers);
        }
    }
}
