using System;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation;

public static partial class PoliticalMandates
{
    // Projects with no special geography. The catalogue still controls the
    // workforce, cost, duration, dates, technologies and even availability.
    private static readonly BuildingKind[] EmploymentProjects =
    {
        BuildingKind.Agriculture, BuildingKind.CivilianIndustry,
        BuildingKind.Infrastructure, BuildingKind.Hospital, BuildingKind.University
    };

    internal readonly record struct EmploymentPlan(ScenarioState Region, BuildingKind Kind,
        float Pending, float Additional, float Required, int CompletionDays, float Cost,
        float Score = 0, float ScoreAfterSurvey = 0, float ExpectedWorkers = 0)
    {
        public float Reach => Pending + Additional;
        public bool Covered => Required > 0 && Reach >= Required;
    }

    private static ReadOnlySpan<ConstructionProject> NationalSites(Campaign c, Nation n)
    {
        if (AiStatecraft.TryGetConstructionForNation(c, n.Id, out var projects))
            return CollectionsMarshal.AsSpan(projects);
        int count = c.Caches.FiscalLedger.SitesOf(c, n.Id, out var rows, out var start);
        return rows.AsSpan(start, count);
    }

    internal static bool JobsInvestment(Campaign c, Nation n, AiFiscalAssessment budget,
        out ScenarioState state, out BuildingKind kind) =>
        JobsInvestment(c, n, budget, out state, out kind, out _);

    internal static bool JobsInvestment(Campaign c, Nation n, AiFiscalAssessment budget,
        out ScenarioState state, out BuildingKind kind, out EmploymentAdvice advice)
    {
        advice = default;
        state = null;
        kind = default;
        if (!Pursuing(c, n, Jobs, out var mandate) || !Delegation.RunByAi(n, Delegation.Construction) ||
            mandate.LastValue <= mandate.Target || c.Defines.MandateJobsWeight <= 0f) return false;
        int days = mandate.DueDay - Interval(c) - c.ElapsedDays;
        var plan = PlanEmployment(c, n, budget, mandate.Target, days, 0);
        if (plan.Region is null) return false;
        var domestic = plan;
        int sourceId = -1;
        EmploymentExample source = null;
        if (mandate.JobsAudit is { SourceId: >= 0 } audit && ShareJobs(c) &&
            BuildingCatalog.TryParse(audit.ImportedKind, out var learned))
        {
            sourceId = audit.SourceId;
            domestic = ProjectEmployment(c, n, plan, days);
            var imported = AdaptEmployment(c, n, budget, mandate.Target, days, 0, domestic, learned);
            if (imported.Region is not null) plan = imported;
        }
        else if (mandate.JobsAudit is { SourceId: -1, FinishedDay: -1 } && ShareJobs(c))
        {
            // The cabinet may have had a busy queue or no published neighbour when
            // it pledged. Check again only at a real, already affordable building turn.
            var offer = FindEmploymentOffer(c, n, plan.Required + mandate.Target, mandate.Target,
                days, 0, budget, domestic);
            if (offer.Plan.Region is not null)
            {
                sourceId = offer.Source.Id;
                source = offer.Example;
                domestic = ProjectEmployment(c, n, domestic, days);
                plan = offer.Plan;
            }
        }
        advice = new EmploymentAdvice(sourceId, source, domestic, plan);
        state = plan.Region;
        kind = plan.Kind;
        return true;
    }

    // Count only seats which can be staffed locally, weighted exactly like the
    // national unemployment series. Neither a large capital with no idle workers
    // nor a tiny region with severe unemployment can stand in for the whole country.
    internal static EmploymentPlan PlanEmployment(Campaign c, Nation n, AiFiscalAssessment fiscal,
        float target, int days, int wait, BuildingKind? learned = null, float minimumImpact = 0,
        EmploymentPlan compare = default)
    {
        var regions = c.StatesOf(n);
        float required = MeasuredUnemployment(regions) - target;
        // A completed site is reflected in the next household survey.
        int window = days - Math.Clamp(c.Defines.EconomyTickDays, 1, 365);
        if (!(required > 0) || window <= 0 || !c.FeatureEnabled("construction") ||
            !MechanicFeatures.SystemEnabled(c, nameof(ConstructionSystem))) return default;

        var sites = NationalSites(c, n);
        int crews = ConstructionCost.WorkingSites(c, n);
        int limit = Math.Min(ConstructionCost.Limit(c, n, c.Defines.AiMaxConcurrentProjects),
            ConstructionCost.Limit(c, n, c.Defines.MaxConstructionProjects));
        float pace = ConstructionCost.Pace(c, n);
        float ceiling = ConstructionQueue.WeeklyCeiling(c, n);
        float due = 0f;
        int working = Math.Min(sites.Length, crews);
        for (int i = 0; i < working; i++)
        {
            var site = sites[i];
            if (site.Paid < site.Cost)
                due += site.Cost / Math.Max(1, site.DurationDays) * pace * 7f;
        }
        // A fully occupied queue may already supply the promised jobs. Do not
        // schedule a second site for them, or count queued slots as immediate.
        bool canStart = sites.Length < Math.Min(crews, limit) && window > wait &&
            fiscal.CanSpend && fiscal.Arrears <= 0 && n.EmployedShare >= c.Defines.AiBuildLabourFloor &&
            !AiFiscalPolicy.AtWar(c, n) && due < ceiling && c.Defines.MandateJobsWeight > 0;
        var pending = 0d;
        double population = 0;
        foreach (var s in regions) if (s.Population > 0) population += s.Population;
        if (population <= 0) return default;
        float fundedPace = due > 0 ? pace * M.Clamp01(ceiling / due) : pace;
        for (int i = 0; i < working; i++)
        {
            var site = sites[i];
            if (site.Waiting == ConstructionQueue.Treasury || !BuildingCatalog.Contains(site.Building) ||
                site.DurationDays * (1f - site.Progress) > fundedPace * window) continue;
            var state = c.StateByMapIndex(site.StateMapIndex);
            if (state is null || state.NationMapIndex != n.MapIndex || state.Population <= 0) continue;
            float labour = HouseholdEconomy.Labour(state);
            if (!(labour > 0)) continue;
            float expected = Vacancies(c, n, state, site.Building) / labour;
            // Another site in this region may draw from the same pool.
            float spare = 1 - M.Clamp01(state.EmploymentTarget);
            for (int j = 0; j < i && spare > 0; j++)
                if (sites[j].StateMapIndex == state.MapIndex && BuildingCatalog.Contains(sites[j].Building))
                    spare -= Vacancies(c, n, state, sites[j].Building) / labour;
            pending += Math.Max(0, Math.Min(spare, expected)) * (state.Population / population);
        }

        var best = new EmploymentPlan(null, default, (float)pending, 0, required, 0, 0);
        if (!canStart || best.Covered) return best;
        var available = MathF.Max(0, fiscal.Cash - LiquidReserve(c, n, fiscal));
        float shortfall = required - best.Pending;
        float bestScore = 0;
        foreach (var kind in EmploymentProjects)
        {
            if (learned.HasValue && learned.Value != kind) continue;
            if (!BuildingCatalog.Contains(kind) || !(BuildingCatalog.Get(kind).Jobs > 0f)) continue;
            int duration = ConstructionCost.ExpectedDays(c, n, kind);
            if (duration + wait > window || BuildingRules.Refusal(c, n, kind).Length > 0 ||
                !AiFiscalPolicy.CanStartProject(c, n, kind, fiscal)) continue;

            foreach (var s in regions)
            {
                if (s.Population <= 0 || s.NationMapIndex != n.MapIndex || s.EmploymentTarget >= 1f ||
                    LakeRegions.IsWaterState(s) || HasSite(sites, s.MapIndex)) continue;
                float cost = ConstructionCost.Of(c, n, s, kind);
                if (!float.IsFinite(cost) || cost < 0f) continue;
                var weekly = cost / ConstructionCost.WorkDays(c, n, kind) * pace * 7f;
                float remainingBudget = ceiling - due;
                if (!(remainingBudget > 0)) continue;
                int finish = wait + Math.Max(duration,
                    (int)MathF.Ceiling(7f * cost / remainingBudget));
                if (finish > window) continue;
                // Keep the operating buffer and reserve the negative cash flow.
                // A prospective surplus may cover only the later instalments.
                float flow = MathF.Min(fiscal.WeeklyBalance, n.WeeklyBalance);
                float cash = available + MathF.Min(0, flow) * (finish / 7f);
                if (cash < MathF.Min(cost, MathF.Max(.05f, weekly * c.Defines.AiFiscalReserveWeeks)) ||
                    cost > cash + MathF.Max(0f, flow) * duration / 14f) continue;
                float labour = HouseholdEconomy.Labour(s);
                if (!(labour > 0)) continue;
                float hires = MathF.Min(1f - M.Clamp01(s.EmploymentTarget), Vacancies(c, n, s, kind) / labour);
                if (learned.HasValue) hires = MathF.Min(hires, PersistentSpare(c, n, s));
                float drop = (float)(hires * (s.Population / population));
                if (drop < minimumImpact) continue;
                // Prefer a cheap, timely way to close the gap over a large
                // factory which promises many more jobs than can be staffed.
                float impact = MathF.Min(shortfall, drop);
                float score = impact / (1 + finish / (float)window + cost / MathF.Max(.0001f, available));
                if (!(score > 0) || (compare.Region is null ? score <= bestScore : score < compare.ScoreAfterSurvey)) continue;
                if (ConstructionAdmission.Refusal(c, n, s, kind).Length > 0) continue;
                var candidate = new EmploymentPlan(s, kind, best.Pending, drop, required, finish, cost, score);
                if (compare.Region is not null)
                {
                    candidate = ProjectEmployment(c, n, candidate, days);
                    // A publication lets us compare a proven type. It does not award
                    // extra workers. An equal forecast keeps the domestic selection.
                    if (!PreferEmployment(compare, candidate, best)) continue;
                }
                best = candidate;
                bestScore = score;
            }
        }
        if (best.Region is not null && wait == 0 && !learned.HasValue && c.Defines.JobsExamplesEnabled)
        {
            int survey = Math.Clamp(c.Defines.EconomyTickDays, 1, 365);
            float after = MathF.Min(shortfall, best.Additional) /
                (1 + (best.CompletionDays + survey) / (float)window + best.Cost / MathF.Max(.0001f, available));
            best = best with { ScoreAfterSurvey = after };
        }
        return best;
    }

    // In the household model workers approach the local employment target at
    // each survey. Count the incremental filled positions by the first check,
    // not every advertised post and not hiring into pre-existing vacancies.
    internal static EmploymentPlan ProjectEmployment(Campaign c, Nation n, EmploymentPlan plan, int days)
    {
        var s = plan.Region;
        if (s is null) return plan;
        int surveys = (days - plan.CompletionDays) / Math.Clamp(c.Defines.EconomyTickDays, 1, 365);
        float spare = MathF.Min(1f - M.Clamp01(s.EmploymentTarget), PersistentSpare(c, n, s));
        float labour = HouseholdEconomy.Labour(s);
        if (surveys <= 0 || !(spare > 0 && labour > 0)) return plan;
        float capacity = MathF.Min(Vacancies(c, n, s, plan.Kind), spare * labour);
        float speed = M.Clamp01(c.Defines.HouseholdEmploymentApproach);
        float hired = 0;
        for (int i = 0; i < surveys; i++)
        {
            var next = M.Lerp(hired, capacity, speed);
            if (next == hired) break;
            hired = next;
        }
        return plan with { ExpectedWorkers = float.IsFinite(hired) ? hired : 0 };
    }

    internal static bool PreferEmployment(EmploymentPlan domestic, EmploymentPlan candidate, EmploymentPlan current)
    {
        if (candidate.Region is null || candidate.Score < domestic.ScoreAfterSurvey ||
            candidate.Additional < MathF.Min(domestic.Additional, domestic.Required - domestic.Pending)) return false;
        bool same = candidate.Region == domestic.Region && candidate.Kind == domestic.Kind;
        if (!same && !(candidate.ExpectedWorkers > domestic.ExpectedWorkers)) return false;
        if (current.Region is null) return true;
        if (candidate.ExpectedWorkers != current.ExpectedWorkers)
            return candidate.ExpectedWorkers > current.ExpectedWorkers;
        if (same) return true;
        return candidate.Score > current.Score || candidate.Score == current.Score &&
            candidate.Region.MapIndex < current.Region.MapIndex;
    }

    private static bool HasSite(ReadOnlySpan<ConstructionProject> sites, int region)
    {
        foreach (var site in sites)
            if (site.StateMapIndex == region) return true;
        return false;
    }

    private static float Vacancies(Campaign c, Nation n, ScenarioState s, BuildingKind kind) =>
        EconomyValueAdded.AdaptiveStaffingJobs(c, n, s, BuildingCatalog.Get(kind).Jobs) * CivilianSites.OrderSize(c, n, s, kind) *
        (1 - M.Clamp01(s.WarDamage) * .5f);
}
