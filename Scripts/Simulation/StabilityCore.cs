using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace DealOrForce.Simulation;

/// <summary>
/// How settled a country is, worked out from the country rather than stored as a number.
///
/// Stability used to be a single figure that drifted by a thousandth a week. It could not
/// answer the question a player actually asks - *why* is my country coming apart - because
/// there was nothing underneath it to point at, and it could not be pushed by anything
/// local: a region could be starving, foreign and furious, and the national figure would
/// not notice.
///
/// Now every region has a stability of its own, and the country's is what those add up to.
/// The capital counts for far more than its population, which is the historically honest
/// part: a state survives a furious province and falls to a furious capital. Petrograd in
/// 1917 was one city in an empire of a hundred and fifty million.
///
/// ═══════════════════════════════════════════════════════════════════════════════
/// PIPELINE РАСЧЁТА СТАБИЛЬНОСТИ (STABILITY AGGREGATION PIPELINE):
/// ═══════════════════════════════════════════════════════════════════════════════
///
///  [ Рез-ты по регионам: RegionStability ]
///  Base (0.62) + LivingDelta * Living (0.55) - Radicalism (0.85)
///  - ForeignShare * Minority (0.30) * (1 - 0.5 * Acceptance)
///  - OccupiedShare * Occupation (0.55) + Literacy (0.04)
///           │
///           ▼
///  [ Агрегация по стране ]
///  Geography = CapitalStability * 35% + PopulationWeightedMean * 65%
///           │
///           ▼
///  [ Национальные вычеты и надбавки ]
///  - Война (WarCost = WarStanding * Stake + (1 - WarSupport) * 0.10)
///  - Имперское перенапряжение (ImperialOverstretch * 0.18)
///  - Перемещение правительства в военное время (-0.05)
///  + Исторический базис (StabilityBias)
///  + Эффект недавнего управления (StabilityGovernance)
///  + Социальная память (SocialMemory / институты и ожидания)
///           │
///           ▼
///  Target = Clamp(Target, Floor (0.00), Ceiling (0.98))
///  Недельный дрейф: Stability += (Target - Stability) * Approach (0.10)
///
/// ═══════════════════════════════════════════════════════════════════════════════
/// ДЛЯ МОДДЕРОВ (FOR MODDERS) — Настройка в common/stability/*.json:
/// ═══════════════════════════════════════════════════════════════════════════════
/// • Base: базовый уровень спокойного региона (0.62).
/// • CapitalShare: доля влияния столичного региона (по умолчанию 35%).
/// • Living, LivingTolerance: порог терпимости уровня жизни (0.45) и вес влияния.
/// • Minority: цена межнациональной напряжённости в некоренных регионах (0.30).
/// • ImperialOverstretch: штраф за перенапряжение административного аппарата (0.18).
/// • BaseImperialCapacity: число некоренных/напряжённых регионов до наступления
///   перенапряжения (в Defines, по умолчанию 4).
/// ═══════════════════════════════════════════════════════════════════════════════
/// </summary>
public sealed class StabilityWeights
{
    /// <summary>What a region with nothing wrong with it is worth.</summary>
    public float Base = 0.62f;

    /// <summary>Standard of living above <see cref="LivingTolerance"/> settles a region; below it does not.</summary>
    public float Living = 0.55f;
    public float LivingTolerance = 0.45f;

    /// <summary>How much of a region's stability its radicalism takes away.</summary>
    public float Radicalism = 0.85f;

    /// <summary>
    /// How much a national minority costs. Not because people of another nationality are
    /// trouble, but because a state that is not theirs has less of their consent - which is
    /// the same reason the secession rules will read this number.
    /// </summary>
    public float Minority = 0.30f;

    /// <summary>What it costs to have someone else's army standing in the region.</summary>
    public float Occupation = 0.55f;

    /// <summary>A literate population is harder to govern badly. Small, and deliberately so.</summary>
    public float Literacy = 0.04f;

    /// <summary>
    /// The share of national stability the capital's own region decides. The rest is the
    /// country by population.
    /// </summary>
    public float CapitalShare = 0.35f;

    /// <summary>What being at war costs, and what each point of lost war support adds to it.</summary>
    public float War = 0.06f;
    public float WarSupport = 0.10f;
    /// <summary>
    /// The share of a war's standing cost an ally pays - a country that joined someone else's
    /// war rather than fought its own. Its war support still falls with the losses, and that part
    /// it pays in full.
    /// </summary>
    public float WarAllyShare = 1f;

    /// <summary>How much of the gap to its target a country closes in a week.</summary>
    public float Approach = 0.10f;
    /// <summary>Modern declines close only this share of the normal weekly recovery rate.</summary>
    public float DeclineRate = 0.55f;

    /// <summary>
    /// The most that how a country is being governed can be worth, either way, and how much
    /// of that it gives back each week when the governing stops. Bounded on purpose: a
    /// cabinet should be able to steady a country, not to make it permanently unfallable.
    /// </summary>
    public float GovernanceLimit = 0.15f;
    public float GovernanceDecay = 0.004f;

    /// <summary>Cost to national stability per point of imperial overstretch.</summary>
    public float ImperialOverstretch = 0.18f;

    public float Floor = 0f;
    public float Ceiling = 0.98f;
}

public static class StabilityCore
{
    public static StabilityWeights Weights { get; private set; } = new();

    static StabilityCore() => ResetCatalog();

    public static void ResetCatalog(List<string> errors = null)
    {
        Weights = new StabilityWeights();
        foreach (var document in GameDataLoader.DataDocuments("common", "stability"))
            using (document)
                Merge(document.RootElement, errors);
    }

    public static void Merge(string json, List<string> errors = null)
    {
        using var document = JsonDocument.Parse(json, GameDataLoader.ForgivingJson);
        Merge(document.RootElement, errors);
    }

    /// <summary>Later files win, field by field, so a mod names only what it disagrees with.</summary>
    public static void Merge(JsonElement root, List<string> errors = null)
    {
        if (root.ValueKind != JsonValueKind.Object) return;
        foreach (var entry in root.EnumerateObject())
        {
            if (entry.Value.ValueKind != JsonValueKind.Number) continue;
            var value = entry.Value.GetSingle();
            switch (entry.Name.ToLowerInvariant())
            {
                case "base": Weights.Base = value; break;
                case "living": Weights.Living = value; break;
                case "living_tolerance": Weights.LivingTolerance = value; break;
                case "radicalism": Weights.Radicalism = value; break;
                case "minority": Weights.Minority = value; break;
                case "occupation": Weights.Occupation = value; break;
                case "literacy": Weights.Literacy = value; break;
                case "capital_share": Weights.CapitalShare = value; break;
                case "war": Weights.War = value; break;
                case "war_support": Weights.WarSupport = value; break;
                case "war_ally_share": Weights.WarAllyShare = value; break;
                case "approach": Weights.Approach = value; break;
                case "decline_rate": Weights.DeclineRate = value; break;
                case "governance_limit": Weights.GovernanceLimit = value; break;
                case "governance_decay": Weights.GovernanceDecay = value; break;
                case "imperial_overstretch": Weights.ImperialOverstretch = value; break;
                case "floor": Weights.Floor = value; break;
                case "ceiling": Weights.Ceiling = value; break;
                default: errors?.Add($"common/stability: '{entry.Name}' is not a weight this game has."); break;
            }
        }
    }

    /// <summary>
    /// How settled one region is: what it lives on, what it thinks, who it is, and whose
    /// soldiers are standing in it.
    /// </summary>
    public static float RegionStability(Campaign campaign, Nation owner, ScenarioState state)
    {
        return RegionStability(owner, state,
            ControlTally.World(campaign, owner?.MapIndex ?? 0, state?.MapIndex ?? 0), campaign?.Defines,
            campaign?.ElapsedDays ?? 0);
    }

    /// <summary>The same, against a tally already taken. Used inside the weekly pass.</summary>
    private static float RegionStability(Nation owner, ScenarioState state,
        RegionControl control, Defines defines, int elapsedDays = 0)
    {
        if (state is null || owner is null) return Weights.Base;
        var weights = Weights;
        // As societies urbanize and educate over decades, expectations rise with them so high-SoL states
        // still feel recessions after Year 2 instead of sitting behind a permanent +0.22 buffer.
        var ramp = M.Clamp01((elapsedDays - 365f) / 1095f);
        var adaptiveExpectation = M.Clamp(0.45f + 0.16f * M.Clamp01(state.Literacy) + 0.10f * M.Clamp01(state.Urbanization), 0.45f, 0.68f);
        var livingExpectation = M.Lerp(weights.LivingTolerance, adaptiveExpectation, ramp);
        // The minority's cost eases as the region comes to accept its holder (ConquestAcceptance),
        // by at most half; at no acceptance the factor is exactly one.
        var value = weights.Base
                    + (state.StandardOfLiving - livingExpectation) * weights.Living
                    - state.Radicalism * weights.Radicalism
                    - EconomySystem.ForeignShare(state, owner.Tag) * weights.Minority * ConquestAcceptance.MinorityFactor(defines, state, owner)
                    + (state.Literacy + owner.LiteracyOffset - 0.5f) * weights.Literacy
                    - control.OccupiedShare * weights.Occupation;
        return M.Clamp(value, 0f, 1f);
    }

    /// <summary>How much of a region is under somebody else's flag right now.</summary>
    public static float OccupiedShare(Campaign campaign, ScenarioState state, Nation owner)
    {
        var control = ControlTally.World(campaign, owner?.MapIndex ?? 0, state?.MapIndex ?? 0);
        return control.OccupiedShare;
    }

    /// <summary>The exact weekly step used by the economy and the read-only country outlook.</summary>
    internal static float NextReview(Campaign c, Nation n, float target)
    {
        var rate = EstateCouncil.Approach(c, n, target);
        var next = M.Lerp(n.Stability, target, rate);
        // An exponential approach to 0 must not leave the simulation permanently
        // above it by a rounding remainder. A modded freeze (zero rate) still freezes.
        return rate > 0f && target == 0f && next < .00005f ? 0f : next;
    }

    // Rebuilt on the calling thread. Only integer IDs and value types are kept:
    // suspended turns in another campaign must never borrow these counts.
    internal sealed class WeekIndex
    {
        private static readonly ConditionalWeakTable<Campaign, WeekIndex> ByWorld = new();
        private readonly Dictionary<int, int> _subjects = new();
        private readonly Dictionary<int, Conflict> _wars = new();
        internal readonly Kernels.NativeEconomyStability Native = new();
        private bool _counted;

        internal static WeekIndex Begin(Campaign campaign)
        {
            var index = ByWorld.GetOrCreateValue(campaign);
            index.Invalidate();
            return index;
        }

        internal void Invalidate() => _counted = false;

        internal int Subjects(Campaign campaign, int id)
        {
            if (!_counted)
            {
                _subjects.Clear();
                // Zero is a valid overlord ID. Just as in Nation.AnswersTo,
                // the subject type decides whether that number means anything.
                foreach (var other in campaign.Nations)
                    if (other.IsSubject)
                        _subjects[other.OverlordId] = _subjects.GetValueOrDefault(other.OverlordId) + 1;
                _counted = true;
            }
            return _subjects.GetValueOrDefault(id);
        }

        // The household pass can follow one or more yields during budget
        // preparation. Start the final settlement from the live subjects and wars.
        internal void PrepareSettlement(Campaign campaign)
        {
            Invalidate();
            _wars.Clear();
            var live = Warfare.LiveWars(campaign);
            for (int i = 0; i < live.Count; i++)
            {
                var war = live[i];
                Include(war.AttackerId, war, i);
                Include(war.DefenderId, war, i);
                foreach (var id in war.AttackerAllies) Include(id, war, i);
                foreach (var id in war.DefenderAllies) Include(id, war, i);
            }
        }

        private void Include(int id, StrategicWar war, int index)
        {
            var conflict = _wars.GetValueOrDefault(id);
            conflict.Include(war, index, id);
            _wars[id] = conflict;
        }

        internal Conflict Wars(int id) => _wars.GetValueOrDefault(id);
    }

    internal struct Conflict
    {
        private int _last;
        internal int FirstDay;
        internal bool Principal;
        internal bool SingleBorderWar;
        internal readonly bool Active => _last > 0;

        internal void Include(StrategicWar war, int index, int id)
        {
            // A malformed or modded coalition can name a leader as its own ally.
            // The original scan counted the war once per participating country.
            if (_last == index + 1) return;
            if (!Active) FirstDay = war.StartedDay;
            SingleBorderWar = !Active && war is { Limited: true, CivilConflict: false, Justification: "border_war" };
            Principal |= war.AttackerId == id || war.DefenderId == id;
            _last = index + 1;
        }
    }

    private static Conflict CurrentWars(Campaign campaign, Nation nation)
    {
        Conflict conflict = default;
        var live = Warfare.LiveWars(campaign);
        for (int i = 0; i < live.Count; i++)
            if (live[i].Involves(nation.Id)) conflict.Include(live[i], i, nation.Id);
        return conflict;
    }

    /// <summary>
    /// What the country's stability is being pulled towards: its capital, weighted far
    /// above its size, the rest of it by population, what the war is costing, and the
    /// country's own baseline.
    /// </summary>
    public static float Target(Campaign campaign, Nation nation, Breakdown drivers = null)
        => CalculateTarget(campaign, nation, drivers, updateState: true);

    internal static float WeeklyTarget(Campaign campaign, Nation nation, Breakdown drivers, WeekIndex week)
        => CalculateTarget(campaign, nation, drivers, updateState: true, week);

    /// <summary>The existing rule's target under current conditions, without writing regional stability
    /// or imperial overstretch. Inspecting conditions on pause must not advance the world.</summary>
    public static float Preview(Campaign campaign, Nation nation, Breakdown drivers = null)
        => CalculateTarget(campaign, nation, drivers, updateState: false);
    // drivers — заполняемый результат. Для UI передавайте новый Breakdown, а не
    // nation.StabilityDrivers: «без записи состояния» не превращает аргумент в immutable.

    private static float CalculateTarget(Campaign campaign, Nation nation, Breakdown drivers, bool updateState,
        WeekIndex week = null)
    {
        if (campaign is null || nation is null) return Weights.Base;
        var weights = Weights;

        var capitalStability = -1f;
        double weighted = 0;
        double occupiedPeople = 0;
        var localRelief = EstateCouncil.PreIndustrial(campaign)
            ? M.Clamp01(campaign.Defines.FrontierStabilityRelief) : 0f;
        long people = 0;
        foreach (var state in campaign.StatesOf(nation.MapIndex))
        {
            // One walk of the map a day for the whole world, shared with everything that asks.
            var control = ControlTally.World(campaign, nation.MapIndex, state.MapIndex);
            var settled = RegionStability(nation, state, control, campaign.Defines, campaign.ElapsedDays);
            if (updateState) state.Stability = settled;
            if (state.MapIndex == nation.CapitalStateMapIndex) capitalStability = settled;
            if (state.Population <= 0) continue;
            if (localRelief > 0f && control.Held < control.Provinces)
                occupiedPeople += control.OccupiedShare * (double)state.Population;
            weighted += settled * (double)state.Population;
            people += state.Population;
        }

        var country = people > 0 ? (float)(weighted / people) : weights.Base;
        // A country whose capital has been lost, or that never had one on the map, is
        // judged by the rest of itself rather than by nothing, with a mild prestige/authority drag.
        if (capitalStability < 0f) capitalStability = country * 0.85f;

        var share = M.Clamp01(weights.CapitalShare);
        var geography = capitalStability * share + country * (1f - share);

        // The standing cost of a war is the country's own war's, or a share of it when every war
        // it is in is someone else's: the United States joined each of its allies' wars and paid
        // for each as if its own homeland were the front, and fell from 0.75 to 0.12 in ten years
        // of other people's wars.
        var wars = week?.Wars(nation.Id) ?? CurrentWars(campaign, nation);
        var stake = wars.Principal ? 1f : M.Clamp01(weights.WarAllyShare);
        var warCost = wars.Active ? weights.War * stake + (1f - nation.WarSupport) * weights.WarSupport : 0f;
        // A single short dispute has a smaller national impact. Local occupation
        // still weighs in full on each region. After a year, at 10% exposed
        // population, or when the government moves, the normal cost applies.
        if (localRelief > 0f && people > 0 && nation.GovernmentSeatProvinceId <= 0 && wars.SingleBorderWar)
        {
            var duration = M.Clamp01((campaign.ElapsedDays - wars.FirstDay) / 365f);
            var exposure = M.Clamp01((float)(10d * occupiedPeople / people));
            warCost *= 1f - localRelief * (1f - duration) * (1f - exposure);
        }

        var overstretch = Overstretch(campaign, nation, week);
        if (updateState) nation.ImperialOverstretch = overstretch;
        var overstretchCost = overstretch * weights.ImperialOverstretch;

        var relocationCost = nation.GovernmentSeatProvinceId > 0 ? 0.05f : 0f;

        var memory = SocialMemory.StabilityEffect(campaign, nation);
        var target = geography - warCost - overstretchCost - relocationCost + nation.StabilityBias + nation.StabilityGovernance + memory;
        var consent = EstateCouncil.Active(campaign) ? EstateCouncil.Read(nation).Effect(campaign) : 0f;
        if (consent != 0f) target += consent;

        if (drivers is not null)
            RecordDrivers(nation, drivers, weights, capitalStability, country, warCost, overstretch, memory, consent, target);
        return M.Clamp(target, weights.Floor, weights.Ceiling);
    }

    internal static void RecordDrivers(Nation nation, Breakdown drivers, StabilityWeights weights, float capitalStability,
        float country, float warCost, float overstretch, float memory, float consent, float target)
    {
        var share = M.Clamp01(weights.CapitalShare);
        var overstretchCost = overstretch * weights.ImperialOverstretch;
        var relocationCost = nation.GovernmentSeatProvinceId > 0 ? 0.05f : 0f;
        drivers.Begin("What the country is settled at", "share");
        drivers.Add("The capital and the region around it", capitalStability * share);
        drivers.Add("The rest of the country, by population", country * (1f - share));
        if (warCost > 0f) drivers.Add("The war", -warCost);
        if (overstretchCost > 0f) drivers.Add(Loc.Get("Imperial overstretch"), -overstretchCost);
        if (relocationCost > 0f) drivers.Add(Loc.Get("Wartime government relocation"), -relocationCost);
        drivers.Add("What this country is, beyond its conditions", nation.StabilityBias);
        if (consent != 0f) drivers.Add(Loc.Get("court.consent"), consent);
        if (MathF.Abs(nation.StabilityGovernance) > 0.0005f)
            drivers.Add("How it has been governed lately", nation.StabilityGovernance);
        if (MathF.Abs(memory) > 0.0005f)
            drivers.Add(Loc.Get("Institutions and living-standard expectations"), memory);
        drivers.Settle(M.Clamp(target, weights.Floor, weights.Ceiling),
            target > weights.Ceiling ? "already as settled as a country gets"
                : target < weights.Floor ? "held up off the floor" : "rounding");
    }

    /// <summary>
    /// Imperial overstretch: when an empire annexes non-homeland territories with substantial
    /// foreign populations beyond its administrative capacity, governance strains, stability
    /// drops, and peripheral radicalism rises until regional movements break away ("nothing is forever").
    /// </summary>
    public static float Overstretch(Campaign campaign, Nation nation) => Overstretch(campaign, nation, null);

    internal static float Overstretch(Campaign campaign, Nation nation, WeekIndex week)
    {
        if (campaign is null || nation is null) return 0f;
        var capacity = campaign.Defines?.BaseImperialCapacity ?? 4;
        var strainedStates = StrainedWeight(campaign, nation, week);
        return LoadPenalty(strainedStates, capacity, NationalModifiers.OfSlot(nation, NationalModifiers.SlotOverstretch));
    }

    internal const float OverstretchPerUnit = .08f;

    // A temporary charter changes the capped result, never last week's stored value.
    internal static float LoadPenalty(float weight, int capacity, float adjustment)
    {
        float baseline = M.Clamp01((weight - capacity) * OverstretchPerUnit);
        return M.Clamp01(baseline + adjustment);
    }

    /// <summary>
    /// What the overstretch is made of before the capacity is taken off: every region the country
    /// has no title to and whose people are a third or more not its own, at the weight
    /// ConquestAcceptance.StrainWeight gives it (its anger, eased by acceptance and autonomy); every
    /// other region whose politics have drifted far from the centre; and subjects beyond two.
    /// Public so the stability breakdown can say what the figure is weighed against.
    /// </summary>
    public static float StrainedWeight(Campaign campaign, Nation nation) => StrainedWeight(campaign, nation, null);

    internal static float StrainedWeight(Campaign campaign, Nation nation, WeekIndex week,
        ImperialStrainReport report = null)
    {
        if (campaign is null || nation is null) return 0f;
        var strainedStates = 0f;
        // Keep the same population and severity scale across the historical ladder.
        // Otherwise 33 small districts at the threshold can exhaust the whole
        // administration on the day mass politics begins. Standalone rules stay intact.
        var continuous = campaign.HistoricalEra?.Continuous == true;
        foreach (var state in campaign.StatesOf(nation.MapIndex))
        {
            if (state is null || state.Unclaimed) continue;
            var isHomeland = TerritorialClaims.TitleOf(campaign, nation, state) == TerritorialTitle.Homeland;
            if (!isHomeland && EconomySystem.ForeignShare(state, nation.Tag) >= ConquestAcceptance.UnentitledForeignShare)
            {
                var weight = ConquestAcceptance.StrainWeight(campaign, state, nation);
                strainedStates += weight;
                report?.Region(new(state, weight, report.Acceptance));
            }
            else if (campaign.ElapsedDays > 0 && state.MapIndex != nation.CapitalStateMapIndex)
            {
                var weight = PoliticalWeight(continuous, nation, state, state.PoliticalDivergence);
                strainedStates += weight;
                report?.Region(new(state, weight, report.Politics));
            }
        }
        if (campaign.ElapsedDays > 0)
        {
            var subjects = week?.Subjects(campaign, nation.Id) ?? SubjectSystem.SubjectCount(campaign, nation);
            if (subjects > 2)
            {
                var weight = (subjects - 2) * 0.5f;
                strainedStates += weight;
                report?.Dependencies((subjects, weight));
            }
        }
        return strainedStates;
    }

    internal static float PoliticalWeight(bool continuous, Nation nation, ScenarioState state, float divergence)
    {
        if (!(divergence >= .50f)) return 0f;
        return continuous
            ? MathF.Min(.5f, 10f * Math.Max(0L, state.Population) / Math.Max(1L, nation.Population)) *
              M.Clamp01((divergence - .5f) / .30f)
            : .5f;
    }

    /// <summary>
    /// Whether this world has had its baselines taken.
    ///
    /// Asked of the world rather than remembered in a field, because a world can arrive from
    /// somewhere else - a multiplayer snapshot, a save - already calibrated, and a flag that
    /// lives in this process would say otherwise. A world nobody has calibrated has every
    /// baseline at exactly zero, which no calibrated world does.
    /// </summary>
    public static bool IsCalibrated(Campaign campaign)
    {
        if (campaign is null) return true;
        foreach (var nation in campaign.Nations)
            if (MathF.Abs(nation.StabilityBias) > 0.0001f) return true;
        return false;
    }

    /// <summary>
    /// Make the formula agree with the scenario it is being switched on in.
    ///
    /// Every country in 2024 is authored with a stability the scenario means: 74 % for
    /// South Korea is a statement about South Korea, not an accident of its regions'
    /// radicalism. The bias is the difference between that and what conditions alone
    /// explain - institutions, legitimacy, a century of habit - and it is what the formula
    /// carries forward. Without it, switching stability to a formula would quietly restate
    /// the settledness of all 261 countries on the first week.
    /// </summary>
    public static void Calibrate(Campaign campaign)
    {
        if (campaign is null) return;
        foreach (var nation in campaign.Nations)
        {
            nation.StabilityBias = 0f;
            nation.StabilityGovernance = 0f;
            var conditions = Target(campaign, nation);
            nation.StabilityBias = nation.Stability - conditions;
        }
    }
}
