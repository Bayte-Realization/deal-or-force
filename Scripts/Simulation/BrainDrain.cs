using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    public bool BrainDrainEnabled { get; set; } = true;
    public float BrainDrainMaxWeeklyShare { get; set; } = 0.00032f;
    public float BrainDrainStabilityThreshold { get; set; } = 0.48f;
    public float BrainDrainLivingThreshold { get; set; } = 0.52f;
    public float BrainDrainLiteracyWeight { get; set; } = 0.25f;
    /// <summary>
    /// The most a country takes in across its borders in a week, as a share of its own people.
    /// 0.0001 is about one in two hundred a year - a busy immigration country; the Gulf states at
    /// their busiest took twice that. Without it every Chinese region under pressure sent its
    /// emigrants to the one most attractive region of one country, and an independent Texas was
    /// 38% Han by 2046.
    /// </summary>
    public float BrainDrainMaxIntakeWeeklyShare { get; set; } = 0.0001f;
    /// <summary>How many of a destination's best regions share its arrivals.</summary>
    public int BrainDrainReceptionRegions { get; set; } = 4;
}

public sealed partial class ScenarioState
{
    /// <summary>Net people gained (+) or lost (−) through migration in the latest weekly review.</summary>
    public long ReviewNetMigration;

    /// <summary>Current push pressure on educated specialists and households to leave this region (0..1).</summary>
    public float BrainDrainPressure;
}

public sealed partial class Nation
{
    /// <summary>Net population change from cross-border migration in the latest weekly review.</summary>
    public long WeeklyNetMigration;

    /// <summary>Cumulative net migration since the campaign began.</summary>
    public long CumulativeNetMigration;

    /// <summary>Signed human-capital flow (−1..+1): negative means brain drain, positive means talent inflow.</summary>
    public float BrainDrainRate;

    /// <summary>Primary country receiving emigrants from this nation, or -1 when none.</summary>
    public int BrainDrainDestinationId = -1;

    /// <summary>Primary country sending skilled migrants to this nation, or -1 when none.</summary>
    public int BrainGainSourceId = -1;
}

/// <summary>
/// Demographic migration and brain drain: when war, instability, shortages or lack of opportunity
/// strike an educated region, skilled households and specialists emigrate to peaceful, prosperous
/// partner countries. Every person who leaves one region arrives in another — global population is
/// conserved to the exact person, and human capital (literacy and productivity) shifts with them.
/// </summary>
public static partial class BrainDrain
{
    private readonly struct Departure
    {
        internal readonly bool War, Retention, Strict;
        internal readonly float Food;

        internal Departure(Nation nation, bool war)
        {
            War = war;
            Food = nation.Market.TryGetValue(Commodity.Food, out var quote)
                ? Math.Clamp(quote.Satisfaction, 0f, 1f) : 1f;
            Retention = ModifierSystem.Has(nation, "talent_retention");
            Strict = ModifierSystem.Has(nation, "strict_border_controls");
        }
    }

    public static float CalculatePressure(Campaign c, Nation n, ScenarioState s, bool atWar, Breakdown explain = null)
    {
        if (c is null || n is null || s is null || s.Unclaimed || s.Population <= 0) return 0f;
        return CalculatePressureCore(c, n, s, new Departure(n, atWar), explain);
    }

    private static float CalculatePressureCore(Campaign c, Nation n, ScenarioState s, in Departure policy, Breakdown explain = null)
    {
        var foodSatisfaction = policy.Food;
        var retentionSpirit = policy.Retention ? .22f : 0f;
        var strictBorders = policy.Strict;
        var atWar = policy.War;
        var d = c.Defines;
        var damage = M.Clamp01(s.WarDamage);
        var stress = M.Clamp01(s.LivelihoodStress);
        var lowStability = MathF.Max(0f, d.BrainDrainStabilityThreshold - s.Stability);
        var radicalism = MathF.Max(0f, s.Radicalism - 0.30f);
        var unemployment = MathF.Max(0f, 0.88f - s.EmploymentTarget);
        var politicalAlienation = s.PoliticalDivergence >= 0.45f && s.GovernmentApproval >= 0f && s.GovernmentApproval < 0.40f
            ? (s.PoliticalDivergence - 0.40f) * 0.22f
            : 0f;
        var identityAlienation = StateIdentity.RegionAlienation(c, n, s) * 0.18f;
        var inflationPush = n.Inflation > 0.12f ? M.Clamp(n.Inflation - 0.12f, 0f, 0.40f) * 0.25f : 0f;
        var youthBulgePush = s.StandardOfLiving < 0.42f && s.Literacy < 0.72f && stress > 0.15f ? 0.12f : 0f;

        var refugeeSurge = damage > 0.10f ? (damage - 0.10f) * 0.55f : 0f;
        var faminePush = foodSatisfaction < 0.45f ? (0.45f - foodSatisfaction) * 0.65f : 0f;

        var warPush = atWar ? 0.18f : 0f;
        var damagePush = damage * 0.45f;
        var stressPush = stress * 0.30f;
        var stabilityPush = lowStability * 0.65f;
        var radicalismPush = radicalism * 0.32f;
        var jobPush = unemployment * 0.35f;

        var push = warPush + damagePush + stressPush + stabilityPush + radicalismPush + jobPush +
                   politicalAlienation + identityAlienation + inflationPush + youthBulgePush +
                   refugeeSurge + faminePush;

        var universities = s.Buildings.GetValueOrDefault(BuildingKind.University);
        var labs = s.Buildings.GetValueOrDefault(BuildingKind.ResearchLab);
        var highLiving = MathF.Max(0f, s.StandardOfLiving - d.BrainDrainLivingThreshold);
        var borderControls = strictBorders ? 0.18f : 0f;
        var educationFocus = n.GovernmentFocus == GovernmentFocus.SocialCohesion ? 0.05f : 0f;

        var livingAnchor = highLiving * 0.55f;
        var campusAnchor = MathF.Min(0.24f, universities * 0.04f + labs * 0.06f);
        var anchor = livingAnchor + campusAnchor + retentionSpirit + borderControls + educationFocus;

        var net = MathF.Max(0f, push - anchor);
        // Educated specialists relocate fastest, but war devastation displaces refugees regardless of education.
        var baseMobility = 0.40f + 0.60f * M.Clamp01(s.Literacy) + (damage > 0.10f ? 0.35f : 0f);
        var mobility = baseMobility * (strictBorders ? 0.55f : 1f);
        var result = M.Clamp01(net * mobility);

        if (explain is not null)
        {
            explain.Begin(Loc.Get("Emigration & brain-drain pressure"), "share");
            if (warPush > 0f) explain.Add(Loc.Get("Active war"), warPush * mobility);
            if (damagePush > 0.0005f) explain.Add(Loc.Get("Local war damage"), damagePush * mobility);
            if (refugeeSurge > 0.0005f) explain.Add(Loc.Get("War refugee displacement"), refugeeSurge * mobility);
            if (faminePush > 0.0005f) explain.Add(Loc.Get("Famine & starvation flight"), faminePush * mobility);
            if (stressPush > 0.0005f) explain.Add(Loc.Get("Household livelihood stress"), stressPush * mobility);
            if (stabilityPush > 0.0005f) explain.Add(Loc.Get("Low regional stability"), stabilityPush * mobility);
            if (radicalismPush > 0.0005f) explain.Add(Loc.Get("Social radicalism"), radicalismPush * mobility);
            if (jobPush > 0.0005f) explain.Add(Loc.Get("Unemployment"), jobPush * mobility);
            if (politicalAlienation > 0.0005f) explain.Add(Loc.Get("Political cohort rejection"), politicalAlienation * mobility);
            if (identityAlienation > 0.0005f) explain.Add(Loc.Get("State identity alienation"), identityAlienation * mobility);
            if (inflationPush > 0.0005f) explain.Add(Loc.Get("Runaway inflation"), inflationPush * mobility);
            if (youthBulgePush > 0.0005f) explain.Add(Loc.Get("Demographic overcrowding pressure"), youthBulgePush * mobility);
            if (livingAnchor > 0.0005f) explain.Add(Loc.Get("High standard of living (retention)"), -livingAnchor * mobility);
            if (campusAnchor > 0.0005f) explain.Add(Loc.Get("Universities & research laboratories"), -campusAnchor * mobility);
            if (retentionSpirit > 0.0005f) explain.Add(Loc.Get("Talent retention programme"), -retentionSpirit * mobility);
            if (borderControls > 0.0005f) explain.Add(Loc.Get("Strict border controls"), -borderControls * mobility);
            if (educationFocus > 0.0005f) explain.Add(Loc.Get("Social cohesion focus"), -educationFocus * mobility);
            explain.Settle(result, Loc.Get("Mobility & bounds"));
        }

        return result;
    }

    private readonly struct DestCandidate
    {
        public readonly Nation Nation;
        public readonly float StabilityBonus;
        public readonly float ProductivityBonus;
        public readonly float OpenDoors;
        public readonly float LaborShortagePull;
        public readonly double DoorMultiplier;
        public readonly IReadOnlySet<string> PrimarySet;

        public DestCandidate(Nation candidate)
        {
            Nation = candidate;
            StabilityBonus = (candidate.Stability - 0.50f) * 0.55f;
            ProductivityBonus = M.Clamp(candidate.Productivity - 1f, -0.2f, 0.5f) * 0.25f;
            var hasOpen = ModifierSystem.Has(candidate, "open_migration_doors");
            OpenDoors = hasOpen ? 0.35f : 0f;
            LaborShortagePull = MathF.Max(0f, 0.62f - candidate.WorkingShare) * 1.5f;
            DoorMultiplier = hasOpen ? 1.65d : 1.0d;
            PrimarySet = DemographyCatalog.PrimarySet(candidate.Tag);
        }
    }

    private static Nation BestDestinationFromPool(Campaign c, Nation source, List<DestCandidate> pool, out double doorMultiplier)
    {
        doorMultiplier = 1.0d;
        if (c is null || source is null || pool.Count == 0) return null;
        Nation best = null;
        var bestScore = 0.12f; // Minimum pull threshold required to attract cross-border migrants.
        var sourcePrimary = DemographyCatalog.PrimaryCulture(source.Tag);
        var hasSourcePrimary = !string.IsNullOrEmpty(sourcePrimary);

        for (var i = 0; i < pool.Count; i++)
        {
            var entry = pool[i];
            var candidate = entry.Nation;
            if (candidate.Id == source.Id) continue;
            if (candidate.StandardOfLiving <= source.StandardOfLiving + 0.05f) continue;

            var rel = CampaignDiplomacy.Peek(c, source.Id, candidate.Id);
            if (rel is not null && (rel.EmbargoByA || rel.EmbargoByB || rel.Stance == DiplomaticStance.Rival)) continue;

            var livingGap = candidate.StandardOfLiving - source.StandardOfLiving;
            var tradeLink = source.TradePartners.Count > 0 ? source.TradePartners.GetValueOrDefault(candidate.Id) * 0.85f : 0f;
            var sameContinent = string.Equals(candidate.Continent, source.Continent, StringComparison.OrdinalIgnoreCase) ? 0.18f : 0f;
            var friendly = rel is not null && rel.Opinion > 15f ? 0.12f : 0f;
            var kinship = StateIdentity.ShareDeclaredFaith(source, candidate) ||
                          (hasSourcePrimary && entry.PrimarySet is not null && entry.PrimarySet.Contains(sourcePrimary))
                ? 0.16f : 0f;

            var score = livingGap * 1.35f + entry.StabilityBonus + tradeLink + sameContinent + friendly +
                        entry.ProductivityBonus + kinship + entry.OpenDoors + entry.LaborShortagePull;
            if (score > bestScore)
            {
                bestScore = score;
                best = candidate;
                doorMultiplier = entry.DoorMultiplier;
            }
        }

        return best;
    }

    private static void FillReceptionStates(Campaign c, Nation destination, List<ScenarioState> into,
        List<(ScenarioState State, float Score)> scored)
    {
        into.Clear();
        var states = c.StatesOf(destination);
        if (states.Length == 0) return;
        scored.Clear();
        var capitalIdx = destination.CapitalStateMapIndex;
        for (var i = 0; i < states.Length; i++)
        {
            var s = states[i];
            if (s.Unclaimed || s.Population <= 0) continue;
            var isCap = s.MapIndex == capitalIdx ? 0.35f : 0f;
            var research = s.Buildings.GetValueOrDefault(BuildingKind.University) * 0.05f +
                           s.Buildings.GetValueOrDefault(BuildingKind.ResearchLab) * 0.08f;
            scored.Add((s, s.StandardOfLiving + isCap + research - s.WarDamage));
        }
        if (scored.Count > 1)
            scored.Sort(static (left, right) =>
            {
                var byAttraction = right.Score.CompareTo(left.Score);
                return byAttraction != 0 ? byAttraction : left.State.MapIndex.CompareTo(right.State.MapIndex);
            });
        var take = Math.Min(Math.Max(1, c.Defines.BrainDrainReceptionRegions), scored.Count);
        for (var i = 0; i < take; i++) into.Add(scored[i].State);
        scored.Clear();
    }

    public static void Tick(Campaign c)
    {
        foreach (var _ in Stages(c)) { }
    }

    /// <summary>How many source countries one stage works through before the frame gets its turn back.</summary>
    private const int StageCountries = 32;

    /// <summary>Day-of-cycle slot on which weekly skilled emigration runs (offset 1 from market day 0).</summary>
    internal static int ScheduleSlot(int cycle) => cycle > 1 ? 1 % cycle : 0;

    /// <summary>
    /// The week's emigration in stages: the same countries in the same order, yielding on frame budget.
    /// </summary>
    public static IEnumerable<int> Stages(Campaign c)
    {
        if (c is null || !c.Defines.BrainDrainEnabled || !c.Defines.HouseholdDynamicsEnabled) yield break;
        var every = Math.Max(1, c.Defines.EconomyTickDays);
        if (c.ElapsedDays <= 0 || c.ElapsedDays % every != ScheduleSlot(every)) yield break;
        if (c.Nations.Count < 2 || c.States.Count < 2) yield break;

        using var week = Review.Begin(c);
        var active = week.Prepare(c);
        for (int i = 0; i < active.Count; i++)
        {
            if (i % StageCountries == 0)
            {
                if (i > 0 && Campaign.StageOverdue()) yield return 0;
                week.PrepareWindow(c, active, i);
            }
            week.Migrate(c, active[i]);
        }
        week.CreditDestinations(c);
    }
}
