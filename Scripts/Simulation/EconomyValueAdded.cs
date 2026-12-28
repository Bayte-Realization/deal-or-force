using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace DealOrForce.Simulation;

public sealed partial class Campaign
{
    // New worlds price output in the household staffing model from their first market.
    // Saves and exported scenarios carry their own choice regardless of the installed rules.
    internal bool HouseholdStaffingEnabled = true;
}

public sealed partial class Defines
{
    /// <summary>When true, GDP converges toward net commodity value-added plus Services/Infrastructure/Knowledge value-added.</summary>
    public bool OrganicValueAddedGdpEnabled { get; set; } = true;

    /// <summary>Smooth floor share of gross commodity output retained by net commodity value-added during severe input shocks.</summary>
    public float CommodityValueAddedFloorShare { get; set; } = 0.24f;

    /// <summary>Global scale multiplier on explicit regional Services/Infrastructure/Knowledge value-added.</summary>
    public float ServicesSectorScale { get; set; } = 1.0f;

    /// <summary>When true, building cost, staffing batch size, upkeep, and regional marginal returns scale by era &amp; regional development.</summary>
    public bool AdaptiveBuildingScaleEnabled { get; set; } = true;

    /// <summary>Minimum marginal output efficiency retained when over-stacking identical buildings in un-urbanized or infra-starved regions.</summary>
    public float BuildingDiminishingReturnsFloor { get; set; } = 0.15f;

    /// <summary>Weekly maintenance/upkeep burn weight per building catalogue cost unit scaled by era &amp; regional development.</summary>
    public float BuildingUpkeepBurnWeight { get; set; } = 0.022f;

    internal const float DefaultEraProductivity1619 = .35f;
    internal const float DefaultEraProductivity1854 = .58f;
    internal const float DefaultEraProductivity1986 = .88f;
    internal const float DefaultEraProductivity2024 = 1f;
    public float EraBaselineProductivity1619 { get; set; } = DefaultEraProductivity1619;
    public float EraBaselineProductivity1854 { get; set; } = DefaultEraProductivity1854;
    public float EraBaselineProductivity1986 { get; set; } = DefaultEraProductivity1986;
    public float EraBaselineProductivity2024 { get; set; } = DefaultEraProductivity2024;

    /// <summary>Scale early site orders like building upkeep. Mods can instead supply their own material bills.</summary>
    public bool HistoricalSiteMaterialsEnabled { get; set; } = true;

    public float EraConstructionCostScale1619 { get; set; } = 0.14f;
    public float EraConstructionCostScale1854 { get; set; } = 0.32f;
    public float EraConstructionCostScale1986 { get; set; } = 0.72f;
    public float EraConstructionCostScale2024 { get; set; } = 1.00f;

    /// <summary>Share of modern on-site shifts at one early workshop or industrial site.
    /// Interpolates to the full crew by 1986, independently of prices and productivity.</summary>
    public float BuildingCrewShare1619 { get; set; } = .125f;
    public float BuildingCrewShare1854 { get; set; } = .33333334f;
}

/// <summary>
/// Organic value-added GDP, Services/Infrastructure/Knowledge output, and adaptive regional/era
/// building scaling. Pure Simulation logic: zero Godot dependencies, deterministic across threads.
/// </summary>
public static class EconomyValueAdded
{
    private static int CampaignYear(Campaign campaign)
    {
        if (campaign is null) return 2024;
        if (campaign.Date.Year > 0) return campaign.Date.Year;
        return campaign.Defines?.StartYear > 0 ? campaign.Defines.StartYear : 2024;
    }

    private static float InterpolateByEra(int year, float v1619, float v1854, float v1986, float v2024, float post2024Slope = 0f, float post2024Cap = 0f)
    {
        if (year <= 1619) return v1619;
        if (year < 1854) return M.Lerp(v1619, v1854, (year - 1619f) / (1854f - 1619f));
        if (year < 1986) return M.Lerp(v1854, v1986, (year - 1854f) / (1986f - 1854f));
        if (year < 2024) return M.Lerp(v1986, v2024, (year - 1986f) / (2024f - 1986f));
        if (year == 2024 || post2024Slope <= 0f) return v2024;
        return v2024 + MathF.Min(post2024Cap, (year - 2024f) * post2024Slope);
    }

    /// <summary>Era productivity multiplier anchored smoothly across 1619 -> 1854 -> 1986 -> 2024.</summary>
    public static float EraProductivityScale(Campaign campaign)
    {
        var d = campaign?.Defines;
        if (d is null) return 1f;
        return MathF.Max(0.15f, InterpolateByEra(
            CampaignYear(campaign),
            d.EraBaselineProductivity1619,
            d.EraBaselineProductivity1854,
            d.EraBaselineProductivity1986,
            d.EraBaselineProductivity2024,
            post2024Slope: 0.004f,
            post2024Cap: 0.25f));
    }

    /// <summary>Era nominal construction cost multiplier (exact 1.0 at 2024 so 2024 baselines keep parity).</summary>
    public static float EraCostScale(Campaign campaign)
    {
        var d = campaign?.Defines;
        if (d is null || !d.AdaptiveBuildingScaleEnabled) return 1f;
        return MathF.Max(0.05f, InterpolateByEra(
            CampaignYear(campaign),
            d.EraConstructionCostScale1619,
            d.EraConstructionCostScale1854,
            d.EraConstructionCostScale1986,
            d.EraConstructionCostScale2024));
    }

    private static float RegionDevelopmentScore(ScenarioState state)
    {
        if (state is null) return 0.45f;
        return 0.45f * M.Clamp01(state.Urbanization) +
               0.35f * M.Clamp01(state.StandardOfLiving) +
               0.20f * M.Clamp01(state.Literacy);
    }

    private static float RegionRawCostFactor(ScenarioState state)
    {
        if (state is null) return 1f;
        var dev = RegionDevelopmentScore(state);
        return M.Clamp(0.76f + 0.56f * dev, 0.76f, 1.32f);
    }

    /// <summary>
    /// Regional development &amp; wage tier construction cost factor.
    /// For a single-region nation, state-specific and nation-average factors agree identically.
    /// Includes a gentle over-stacking congestion surcharge only once existing buildings exceed the regional soft cap.
    /// </summary>
    public static float RegionalDevelopmentCostFactor(Campaign campaign, Nation nation, ScenarioState state, BuildingKind? kind = null)
        => RegionalDevelopmentCostFactor(campaign, nation, state, kind, 0);

    // Price a proposed change without mutating the installed count or invalidating the market.
    internal static float RegionalDevelopmentCostFactor(Campaign campaign, Nation nation, ScenarioState state,
        BuildingKind? kind, int countDelta)
    {
        if (campaign?.Defines is not { AdaptiveBuildingScaleEnabled: true }) return 1f;

        var nationAvg = 1f;
        ScenarioState[] states = Array.Empty<ScenarioState>();
        if (campaign is not null && nation is not null)
        {
            states = campaign.StatesOf(nation);
            if (states.Length > 0)
            {
                double weighted = 0d;
                double totalWeight = 0d;
                for (var i = 0; i < states.Length; i++)
                {
                    var s = states[i];
                    var w = Math.Max(0.05d, s.Population / 1_000_000d);
                    weighted += RegionRawCostFactor(s) * w;
                    totalWeight += w;
                }
                if (totalWeight > 0d) nationAvg = (float)(weighted / totalWeight);
            }
        }

        if (state is null) return nationAvg;

        // If the nation has at most one region (common in historical/test worlds), match the national factor cleanly
        // unless buildings already crowd beyond the regional soft cap.
        var factor = states.Length <= 1
            ? nationAvg
            : RegionRawCostFactor(state);

        if (kind is { } building)
        {
            var existing = Math.Max(0, state.Buildings.GetValueOrDefault(building) + countDelta) *
                CivilianSites.LevelSize(state, building);
            var softCap = RegionBuildingSoftCap(state, building);
            if (existing > softCap)
            {
                var excess = existing - softCap;
                factor *= 1f + MathF.Min(0.65f, excess / MathF.Max(4f, softCap) * 0.25f);
            }
        }
        return M.Clamp(factor, 0.72f, 2.0f);
    }

    /// <summary>Adaptive staffing batch multiplier adjusting jobs demanded by era &amp; regional development tier.</summary>
    public static float AdaptiveStaffingScale(Campaign campaign, Nation nation, ScenarioState state)
        => StaffingScale(campaign, state, null);

    private static float InfrastructureLevels(ScenarioState state, BuildingKind? plusOne) =>
        state.Buildings.GetValueOrDefault(BuildingKind.Infrastructure) + (plusOne == BuildingKind.Infrastructure ? 1 : 0) +
        0.5f * (state.Buildings.GetValueOrDefault(BuildingKind.RailNetwork) + (plusOne == BuildingKind.RailNetwork ? 1 : 0));

    internal static float StaffingScale(Campaign campaign, ScenarioState state, BuildingKind? plusOne)
    {
        if (campaign?.Defines is not { AdaptiveBuildingScaleEnabled: true } || state is null) return 1f;
        var era = EraProductivityScale(campaign);
        var eraFactor = 0.78f + 0.22f * era; // 1.0 at 2024 baseline
        var urban = M.Clamp01(state.Urbanization);
        var infra = InfrastructureLevels(state, plusOne);
        var devFactor = 0.90f + 0.14f * urban + 0.04f * MathF.Min(1f, infra / 4f);
        float shifts = M.Clamp(eraFactor * devFactor, 0.72f, 1.15f);
        if (!HistoricalMarkets.UsesHistoricalUnits(campaign)) return shifts;
        var d = campaign.Defines;
        float crew = InterpolateByEra(CampaignYear(campaign), d.BuildingCrewShare1619, d.BuildingCrewShare1854, 1f, 1f);
        return shifts * M.Clamp(crew, .01f, 1f);
    }

    public static float AdaptiveStaffingJobs(Campaign campaign, Nation nation, ScenarioState state, float rawJobs)
    {
        if (rawJobs <= 0f) return 0f;
        return rawJobs * AdaptiveStaffingScale(campaign, nation, state);
    }

    // One region's inputs are constant for every building evaluated in this pass.
    internal readonly struct BuildingScale
    {
        private readonly float _rootPopulation, _urban, _infra, _floor;
        private readonly bool _adaptive;
        private readonly ScenarioState _state;
        private readonly float _nextSize;

        internal BuildingScale(ScenarioState state, Defines defines, BuildingKind? plusOne = null, float proposed = 1f, bool raw = false)
        {
            _state = state;
            _nextSize = proposed;
            _adaptive = !raw && (defines?.AdaptiveBuildingScaleEnabled ?? true);
            if (!_adaptive) return;
            _rootPopulation = MathF.Sqrt(MathF.Max(0.25f, state.Population / 1_000_000f));
            _urban = Math.Clamp(state.Urbanization, 0.05f, 1f);
            _infra = InfrastructureLevels(state, plusOne);
            _floor = Math.Clamp(defines?.BuildingDiminishingReturnsFloor ?? 0.15f, 0.05f, 1f);
        }

        internal float SoftCap(BuildingKind kind) => kind switch
        {
            BuildingKind.Infrastructure or BuildingKind.RailNetwork =>
                MathF.Max(5f, 5.0f + _rootPopulation * 4.5f),
            BuildingKind.Agriculture =>
                MathF.Max(4f, 4.0f + _rootPopulation * (5.5f - 2.0f * _urban) + _infra * 1.5f),
            BuildingKind.ExtractionIndustry =>
                MathF.Max(4f, 3.5f + _rootPopulation * 3.0f + _infra * 2.5f),
            _ =>
                MathF.Max(3f, 3.0f + _rootPopulation * (2.5f + 5.0f * _urban) + _infra * 2.5f)
        };

        internal float Quantity(BuildingKind kind, int count, float size) => CivilianSites.Units(_state, kind, count, size);

        internal float EffectiveUnits(BuildingKind kind, int count)
        {
            if (count <= 0) return 0f;
            float units = CivilianSites.Units(_state, kind, count, _nextSize);
            if (!_adaptive) return units;
            var softCap = SoftCap(kind);
            if (units <= softCap) return units;
            var excess = units - softCap;
            var capScale = MathF.Max(1.5f, softCap * 0.55f);
            return softCap + (1f - _floor) * capScale * MathF.Log(1f + excess / capScale) + _floor * excess;
        }
    }

    /// <summary>Regional soft cap before identical buildings hit diminishing returns.</summary>
    public static float RegionBuildingSoftCap(ScenarioState state, BuildingKind kind) =>
        state is null ? 6f : new BuildingScale(state, null).SoftCap(kind);

    /// <summary>Effective building count with a positive marginal output past the regional soft cap.</summary>
    public static float EffectiveBuildingUnits(ScenarioState state, BuildingKind kind, int countOverride = -1, Defines defines = null)
    {
        var count = countOverride >= 0 ? countOverride : state?.Buildings.GetValueOrDefault(kind) ?? 0;
        if (count <= 0) return 0f;
        return state is null ? count : new BuildingScale(state, defines).EffectiveUnits(kind, count);
    }

    /// <summary>Marginal effectiveness of adding the next unit of <paramref name="kind"/> in <paramref name="state"/> (0..1].</summary>
    public static float MarginalBuildingFactor(ScenarioState state, BuildingKind kind, int countOverride = -1, Defines defines = null)
    {
        if (state is null) return 1f;
        var count = countOverride >= 0 ? countOverride : state.Buildings.GetValueOrDefault(kind);
        return MarginalBuildingFactor(state, kind, count, defines, 1f);
    }

    internal static float MarginalBuildingFactor(ScenarioState state, BuildingKind kind, int count, Defines defines, float proposed)
    {
        var scale = new BuildingScale(state, defines, proposed: proposed);
        float change = scale.EffectiveUnits(kind, count + 1) - scale.EffectiveUnits(kind, count);
        return Math.Clamp(change / proposed, 0.05f, 1f);
    }

    /// <summary>Weekly building maintenance burn in internal value-added units, scaled by era, regional wage tier, and over-stacking crowding.</summary>
    public static float BuildingWeeklyUpkeepOutputUnits(Campaign campaign, Nation nation, ScenarioState state, BuildingKind kind, int countOverride = -1)
    {
        if (state is null) return 0f;
        var count = countOverride >= 0 ? countOverride : state.Buildings.GetValueOrDefault(kind);
        if (count <= 0) return 0f;
        float proposed = count > state.Buildings.GetValueOrDefault(kind)
            ? CivilianSites.OrderSize(campaign, nation, state, kind) : 1f;
        return new UpkeepRates(campaign, state, proposed).Cost(kind, count);
    }

    private readonly struct UpkeepRates(Campaign campaign, ScenarioState state, float proposed = 1f)
    {
        private readonly BuildingScale _scale = new(state, null);
        private readonly float _size = proposed;
        private readonly float _weight = MathF.Max(0f, campaign?.Defines?.BuildingUpkeepBurnWeight ?? 0.022f);
        private readonly float _era = EraProductivityScale(campaign);
        private readonly float _development = campaign?.Defines is { AdaptiveBuildingScaleEnabled: true }
            ? RegionRawCostFactor(state) : 1f;

        public float Cost(BuildingKind kind, int count)
        {
            if (_weight <= 0f || count <= 0) return 0f;
            var cap = _scale.SoftCap(kind);
            float units = _scale.Quantity(kind, count, _size);
            var crowding = units > cap ? 1f + MathF.Min(1.25f, (units - cap) / MathF.Max(2f, cap) * 0.5f) : 1f;
            return units * BuildingCatalog.Get(kind).Cost * _weight * _era * _development * crowding;
        }
    }

    public static float RegionWeeklyBuildingUpkeep(Campaign campaign, Nation nation, ScenarioState state)
    {
        if (state is null || state.Buildings.Count == 0) return 0f;
        var rates = new UpkeepRates(campaign, state);
        // A save can rebuild the same buildings in another insertion order. Keep
        // float rounding in building-id order, with one pass for ordered regions.
        uint previous = 0;
        var total = 0f;
        foreach (var (kind, count) in state.Buildings)
        {
            if (count <= 0) continue;
            if ((uint)kind < previous) return OrderedCost(state.Buildings, rates);
            previous = (uint)kind;
            total += rates.Cost(kind, count);
        }
        return total;

        static float OrderedCost(Dictionary<BuildingKind, int> buildings, in UpkeepRates rates)
        {
            // The stock catalog fits in one mask. Mods can register sparse ids
            // beyond it, so visit only occupied blocks and keep stack use fixed.
            Span<int> levels = stackalloc int[64];
            uint block = 0;
            float sum = 0f;
            do
            {
                ulong occupied = 0;
                uint next = uint.MaxValue;
                foreach (var (kind, count) in buildings)
                {
                    if (count <= 0) continue;
                    uint page = (uint)kind >> 6;
                    if (page < block) continue;
                    if (page > block) { next = Math.Min(next, page); continue; }
                    int slot = (int)kind & 63;
                    levels[slot] = count;
                    occupied |= 1UL << slot;
                }
                while (occupied != 0)
                {
                    int slot = System.Numerics.BitOperations.TrailingZeroCount(occupied);
                    sum += rates.Cost((BuildingKind)((block << 6) | (uint)slot), levels[slot]);
                    occupied &= occupied - 1;
                }
                block = next;
            } while (block != uint.MaxValue);
            return sum;
        }
    }

    /// <summary>Smoothly floored net commodity value-added = max_smooth(floor * gross, gross - intermediateBurn).</summary>
    public static float SmoothNetCommodityValueAdded(float grossOutput, float intermediateBurn, Defines defines)
    {
        if (grossOutput <= 0f || !float.IsFinite(grossOutput)) return 0f;
        var burn = MathF.Max(0f, float.IsFinite(intermediateBurn) ? intermediateBurn : 0f);
        var floorShare = Math.Clamp(defines?.CommodityValueAddedFloorShare ?? 0.24f, 0.05f, 0.85f);
        var floorVal = grossOutput * floorShare;
        var excess = (grossOutput - burn) - floorVal;
        var smoothEps = grossOutput * 0.08f;
        var smoothExcess = 0.5f * (excess + MathF.Sqrt(excess * excess + smoothEps * smoothEps));
        return Math.Clamp(floorVal + smoothExcess, 0f, grossOutput);
    }

    private static float PolicyFundingFactor(Nation nation, string lineId, float referenceRate, float fallbackRate)
    {
        if (nation is null || referenceRate <= 0f) return 1f;
        var line = BudgetCore.Find(lineId);
        var rate = line is not null
            ? BudgetCore.RateOf(nation, line)
            : nation.PolicyRates.GetValueOrDefault(lineId, fallbackRate);
        return M.Clamp(rate / referenceRate, 0f, 1.5f);
    }

    // Government policy is common to every region in this pass.
    private readonly struct ServiceFunding(Nation nation)
    {
        public readonly float Education = 0.70f + 0.30f * PolicyFundingFactor(nation, "education", 0.045f, nation.EducationSpending);
        public readonly float Health = 0.70f + 0.30f * PolicyFundingFactor(nation, "health_care", 0.030f, 0.030f);
        public readonly float Infrastructure = 0.75f + 0.25f * PolicyFundingFactor(nation, "infrastructure", 0.025f, 0.025f);
        public readonly float Research = 0.70f + 0.30f * PolicyFundingFactor(nation, "research", 0.015f, 0.015f);
    }

    /// <summary>
    /// Explicit weekly Services / Infrastructure / Knowledge value-added for one region
    /// (in internal weekly VA units before Nation.OutputScale).
    /// </summary>
    public static float RegionServicesValueAdded(Campaign campaign, Nation nation, ScenarioState state, BuildingKind? plusOne = null)
        => RegionServicesValueAdded(campaign, nation, state, plusOne, out _);

    internal static float RegionServicesValueAdded(Campaign campaign, Nation nation, ScenarioState state,
        BuildingKind? plusOne, out float localStaffing)
    {
        localStaffing = 1f;
        if (nation is null) return 0f;
        return Services(campaign, nation, state, new ServiceFunding(nation), plusOne, out localStaffing);
    }

    private static float Services(Campaign campaign, Nation nation, ScenarioState state,
        in ServiceFunding funding, BuildingKind? plusOne, out float localStaffing)
    {
        localStaffing = 1f;
        if (state is null || state.Unclaimed || state.Population <= 0) return 0f;
        var d = campaign?.Defines;
        var servicesScale = MathF.Max(0f, d?.ServicesSectorScale ?? 1f);
        if (servicesScale <= 0f) return 0f;

        var households = MarketSystem.HasHouseholdJobs(campaign, state);
        var staffing = households ? M.Clamp01(nation.EmployedShare) :
            Math.Clamp(nation.EmployedShare > 0f ? nation.EmployedShare : 1f, 0.25f, 1f);
        var prod = Math.Clamp(nation.Productivity > 0f ? nation.Productivity : 1f, 0.25f, 4f);
        var eraScale = EraProductivityScale(campaign);
        var worked = campaign is not null ? HeldRegions.WorkedAt(campaign, nation, state) : 1f;
        var warFactor = campaign is not null ? WarDamage.OutputFactor(campaign, nation, state) : 1f;
        var stabilityFactor = 0.85f + 0.15f * M.Clamp01(nation.Stability);
        // Preserve the original multiplication order in existing campaigns.
        var multiplier = (households ? 1f : staffing) * prod * eraScale * worked * warFactor * stabilityFactor * servicesScale;

        var urbanEmployment = 1f;
        var publicCoverage = staffing;
        var plantCoverage = staffing;
        if (households)
        {
            var staff = MarketSystem.StaffRegion(campaign, state, plusOne, nation);
            urbanEmployment = staff.Employment;
            publicCoverage = staff.ServiceCoverage;
            plantCoverage = staff.PlantCoverage;
            localStaffing = plusOne is BuildingKind.University or BuildingKind.Hospital
                ? publicCoverage : staff.PlantCoverage;
        }
        else
        {
            // Unreviewed regions and campaigns with household dynamics disabled keep the
            // pre-existing estimate until a local employment account is available.
            var jobs = MarketSystem.JobsDemanded(state, nation);
            if (plusOne is { } extra) jobs += BuildingCatalog.Get(extra).Jobs * ProductionMethods.StaffingMultiplier(nation, extra) * CivilianSites.OrderSize(campaign, nation, state, extra);
            if (jobs > 0f)
            {
                var demand = jobs * StaffingScale(campaign, state, plusOne);
                var workers = campaign is { HouseholdStaffingEnabled: false }
                    ? MarketSystem.LegacyWorkersAvailable(state) : MarketSystem.WorkersAvailable(state);
                localStaffing = Math.Clamp(workers / demand, 0f, 1f);
            }
            plantCoverage = localStaffing < staffing ? localStaffing / staffing : 1f;
            publicCoverage = plantCoverage;
        }
        var scale = new BuildingScale(state, d, plusOne, CivilianSites.OrderSize(campaign, nation, state, plusOne));
        float Eff(BuildingKind kind)
        {
            var count = state.Buildings.GetValueOrDefault(kind) + (plusOne == kind ? 1 : 0);
            if (count <= 0) return 0f;
            var units = scale.EffectiveUnits(kind, count);
            if (BuildingCatalog.Get(kind).Jobs <= 0f) return units;
            var service = kind is BuildingKind.University or BuildingKind.Hospital;
            return units * (service ? publicCoverage : households ? MathF.Min(staffing, plantCoverage) : plantCoverage);
        }

        var lit = M.Clamp01(state.Literacy);
        var sol = M.Clamp01(state.StandardOfLiving);
        var urban = M.Clamp01(state.Urbanization);
        var popM = MathF.Max(0f, state.Population / 1_000_000f);

        var portYield = campaign is not null ? Waterfront.Yield(campaign, state.MapIndex, BuildingKind.Port) : 1f;

        var civicBuildingsVa =
            Eff(BuildingKind.Infrastructure) * 0.22f * funding.Infrastructure +
            Eff(BuildingKind.University) * (0.24f + 0.12f * lit) * funding.Education +
            Eff(BuildingKind.Hospital) * 0.20f * funding.Health +
            Eff(BuildingKind.ResearchLab) * (0.28f + 0.14f * lit) * funding.Research +
            Eff(BuildingKind.Port) * portYield * 0.22f * funding.Infrastructure +
            Eff(BuildingKind.RailNetwork) * 0.25f * funding.Infrastructure;

        // Urban commerce is value generated by the resident workforce. It follows actual
        // employment, with no second claim on workers for the same activity. Vacancies in
        // surplus plant change utilization of the plant, not the number of people at work.
        var urbanWorkforceVa = popM * urban * urbanEmployment * (0.75f + 0.85f * sol + 0.55f * lit) * 0.90f;

        return MathF.Max(0f, (civicBuildingsVa + urbanWorkforceVa) * multiplier);
    }

    /// <summary>
    /// Computes national organic weekly value-added (net commodity VA + Services/Infrastructure/Knowledge VA)
    /// and stamps <see cref="ScenarioState.RegionalValueAdded"/> across the country's regions.
    /// </summary>
    public static float ComputeNationWeeklyValueAdded(
        Campaign campaign,
        Nation nation,
        out float netCommodityValueAdded,
        out float servicesValueAdded,
        out float intermediateBurn,
        bool updateRegionalStamp = true) =>
        ComputeNationWeeklyValueAdded(campaign, nation, out netCommodityValueAdded, out servicesValueAdded,
            out intermediateBurn, updateRegionalStamp, null);

    // One uninterrupted economy slice. FillEconomyOf reads the same committed occupations as
    // the standalone query, in region order, without scanning the world once per country.
    internal sealed class WeeklyRegions(Campaign world)
    {
        private static readonly ConditionalWeakTable<Campaign, WeeklyRegions> ByWorld = new();
        private readonly List<ScenarioState> _regions = new();
        private readonly HeldRegions.AdministrationIndex _index = new();
        private Dictionary<int, List<ScenarioState>> _held;

        internal static WeeklyRegions Begin(Campaign campaign)
        {
            var slice = ByWorld.GetValue(campaign, static c => new WeeklyRegions(c));
            slice.Invalidate();
            return slice;
        }

        internal void Invalidate() => _held = null;

        internal List<ScenarioState> Of(Campaign campaign, Nation nation) =>
            ReferenceEquals(world, campaign)
                ? HeldRegions.FillEconomyOf(campaign, nation, _regions, refresh: false,
                    administrations: _held ??= HeldRegions.CommittedAdministrations(campaign, _index))
                : HeldRegions.EconomyOf(campaign, nation, refresh: false);
    }

    internal static float ComputeNationWeeklyValueAdded(
        Campaign campaign,
        Nation nation,
        out float netCommodityValueAdded,
        out float servicesValueAdded,
        out float intermediateBurn,
        bool updateRegionalStamp,
        WeeklyRegions slice)
    {
        netCommodityValueAdded = 0f;
        servicesValueAdded = 0f;
        intermediateBurn = 0f;
        if (campaign is null || nation is null) return 0f;

        var states = slice?.Of(campaign, nation) ?? HeldRegions.EconomyOf(campaign, nation, refresh: false);
        var grossCommodity = MathF.Max(0f, nation.GrossOutput);
        var regionGrossSum = 0f;
        var burnSum = 0f;
        var servicesSum = 0f;

        for (var i = 0; i < states.Count; i++)
        {
            var state = states[i];
            regionGrossSum += MathF.Max(0f, state.RegionalOutputValue);
            burnSum += MathF.Max(0f, state.RegionalIntermediateBurn) + RegionWeeklyBuildingUpkeep(campaign, nation, state);
        }

        intermediateBurn = burnSum;
        netCommodityValueAdded = SmoothNetCommodityValueAdded(grossCommodity, burnSum, campaign.Defines);
        var funding = new ServiceFunding(nation);
        for (var i = 0; i < states.Count; i++)
        {
            var state = states[i];
            var services = Services(campaign, nation, state, funding, null, out _);
            servicesSum += services;
            if (!updateRegionalStamp) continue;
            var share = regionGrossSum > 1e-5f
                ? MathF.Max(0f, state.RegionalOutputValue) / regionGrossSum
                : 1f / states.Count;
            state.RegionalValueAdded = netCommodityValueAdded * share + services;
        }
        servicesValueAdded = servicesSum;

        var total = netCommodityValueAdded + servicesValueAdded;
        if (total <= 1e-6f && grossCommodity > 0f)
        {
            netCommodityValueAdded = grossCommodity;
            return grossCommodity;
        }
        return total;
    }
}
