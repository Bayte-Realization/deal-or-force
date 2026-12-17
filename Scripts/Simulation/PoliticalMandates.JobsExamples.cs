using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

#if DOF_KERNEL_TELEMETRY
// Optional, per-run observers in SimBench only. No campaign save or production
// tick pays for a list of decisions or a scan of open construction projects.
public sealed partial class Campaign
{
    internal Action<Nation, PoliticalMandates.EmploymentAdvice, ConstructionProject> EmploymentOrdered;
    internal Action<Nation, ScenarioState, ConstructionProject> EmploymentCompleted;
}
#endif

public sealed partial class Defines
{
    // The scenario opts in. A saved ruleset written before this option existed
    // keeps its previous construction choices and its previous fingerprint.
    public bool JobsExamplesEnabled { get; set; }
    public int JobsExampleLifetimeDays { get; set; } = 730;
}

// Keep one observation per pledge. The imported method and the project actually
// completed at home are distinct, even if they happen to have the same kind.
public sealed class EmploymentAudit
{
    public int SourceId = -1, SourceDay = -1;
    public string ImportedKind = "";
    public int ImportedDay = -1;
    public bool Redirected;
    public int Region, Level, FinishedDay = -1;
    public string StateId = "", Kind = "";
    public float Before, Employed, OtherJobs;
}

public sealed class EmploymentExample
{
    public int PublishedDay, Adopted, Region, Level;
    public string StateId = "", Kind = "";
    public float Before, After, LocalGain;
}

public static partial class PoliticalMandates
{
    private static bool ShareJobs(Campaign c) => Enabled(c) && c.Defines.JobsExamplesEnabled &&
        c.Date.Year >= 1986 && RegionalPolitics.Enabled(c) && c.FeatureEnabled("construction") &&
        MechanicFeatures.SystemEnabled(c, nameof(ConstructionSystem));

    private static RegionalMemory SurveyOf(Campaign c, Nation n, ScenarioState s)
    {
        if (s is not { MapIndex: > 0, Population: > 0 } || s.NationMapIndex != n.MapIndex ||
            !c.PoliticalRosters.TryGetValue(n.Id, out var roster) || roster.Regional is not { } desk ||
            !desk.Regions.TryGetValue(s.MapIndex, out var history) || history.StateId != s.Id ||
            history.Count == 0 || history.LastDay > c.ElapsedDays ||
            c.ElapsedDays - history.LastDay > Math.Clamp(c.Defines.RegionalReviewDays, 7, 91) + Interval(c))
            return null;
        return history;
    }

    private static float PersistentSpare(Campaign c, Nation n, ScenarioState s) =>
        SurveyOf(c, n, s) is { Count: >= 2 } history
            ? 1f - M.Clamp01(MathF.Max(history.Before, history.Latest)) : 0f;

    // The work was paid for, but no household survey has seen its vacancies yet.
    // Observe the first eligible opening prospectively, never pick a winner after
    // seeing the final unemployment figures.
    internal static void RecordEmploymentProject(Campaign c, Nation n, ScenarioState s, ConstructionProject project)
    {
#if DOF_KERNEL_TELEMETRY
        c.EmploymentCompleted?.Invoke(n, s, project);
#endif
        if (n.InstantConstruction || project.NationId != n.Id || project.StateMapIndex != s.MapIndex ||
            !(project.Cost > 0 && project.Paid >= project.Cost * .999f && project.Progress >= .999f) ||
            !Pursuing(c, n, Jobs, out var pledge) || pledge.JobsAudit is not { FinishedDay: -1 } audit ||
            !ShareJobs(c) || c.ElapsedDays <= pledge.StartDay || c.ElapsedDays >= pledge.DueDay - Interval(c) ||
            Array.IndexOf(EmploymentProjects, project.Building) < 0 || !(s.NonBuildingJobs >= 0) ||
            SurveyOf(c, n, s) is not { } survey || !(Vacancies(c, n, s, project.Building) > 0) ||
            !s.Buildings.TryGetValue(project.Building, out int level) || level < 1) return;
        var before = MathF.Max(s.EmploymentTarget, survey.Latest);
        float labour = HouseholdEconomy.Labour(s);
        float employed = HouseholdEconomy.Employment(s) * labour;
        if (!(before >= 0 && before < 1 && labour > 0 && employed >= 0) ||
            !float.IsFinite(employed + s.NonBuildingJobs)) return;
        audit.Region = s.MapIndex;
        audit.StateId = s.Id;
        audit.Kind = BuildingCatalog.IdOf(project.Building);
        audit.Level = level;
        audit.FinishedDay = c.ElapsedDays;
        audit.Before = before;
        // Households move towards their employment target gradually. Hiring for
        // a vacancy that already existed cannot be credited to a new workplace.
        audit.Employed = MathF.Max(employed, before * labour);
        audit.OtherJobs = s.NonBuildingJobs * (1f - M.Clamp01(s.WarDamage) * .5f);
    }

    // Called when the regional desk drops a territory or replaces its map slot.
    // A later reconquest starts a new observation, never revives old evidence.
    internal static void ForgetEmploymentRegion(Campaign c, Nation n, int region)
    {
        if (PoliticalCareers.Mandate(c, n) is not { } m) return;
        if (m.JobsExample?.Region == region) m.JobsExample = null;
        if (m.JobsAudit is not { } a || a.Region != region) return;
        a.FinishedDay = -1;
        a.Region = a.Level = 0;
        a.Kind = a.StateId = "";
        a.Before = a.Employed = a.OtherJobs = 0;
    }

    private static ScenarioState ExistingSite(Campaign c, Nation n, int region, string id, string kind, int level)
    {
        var s = c.StateByMapIndex(region);
        return s is { Population: > 0 } && s.Id == id && s.NationMapIndex == n.MapIndex &&
            BuildingCatalog.TryParse(kind, out var building) && BuildingCatalog.Contains(building) &&
            s.Buildings.TryGetValue(building, out var count) && count >= level ? s : null;
    }

    private static void PublishEmployment(Campaign c, Nation n, PoliticalMandate pledge)
    {
        if (pledge.JobsAudit is not { FinishedDay: >= 0 } audit || !ShareJobs(c) ||
            ExistingSite(c, n, audit.Region, audit.StateId, audit.Kind, audit.Level) is not { } s ||
            SurveyOf(c, n, s) is not { Count: >= 2 } survey || survey.LastDay <= audit.FinishedDay ||
            !(s.NonBuildingJobs >= 0) || !BuildingCatalog.TryParse(audit.Kind, out var kind)) return;
        float labour = HouseholdEconomy.Labour(s);
        if (!(labour > 0)) return;
        // A shrinking labour force can lift a ratio without adding a single worker.
        // Also deduct growth of non-building employment and cap the evidence by
        // the project's own capacity. Do not assign the whole national gain to it.
        float other = s.NonBuildingJobs * (1f - M.Clamp01(s.WarDamage) * .5f);
        float added = HouseholdEconomy.Employment(s) * labour - audit.Employed - MathF.Max(0, other - audit.OtherJobs);
        float local = MathF.Min(survey.Latest, s.EmploymentTarget) - audit.Before;
        float gain = MathF.Min(local, MathF.Min(added, Vacancies(c, n, s, kind)) / labour);
        if (!(gain > 0) || !float.IsFinite(gain)) return;
        pledge.JobsExample = new EmploymentExample
        {
            PublishedDay = c.ElapsedDays, Region = audit.Region, StateId = audit.StateId,
            Kind = audit.Kind, Level = audit.Level, Before = pledge.Baseline, After = pledge.LastValue, LocalGain = gain
        };
    }

    private static EmploymentExample PublishedEmployment(Campaign c, Nation n)
    {
        if (n is not { Population: > 0, Movement: null } || c.IsRetired(n) ||
            PoliticalCareers.Mandate(c, n)?.JobsExample is not { } item) return null;
        int age = c.ElapsedDays - item.PublishedDay;
        return age >= 0 && age <= Math.Clamp(c.Defines.JobsExampleLifetimeDays, 1, 3650) &&
            ExistingSite(c, n, item.Region, item.StateId, item.Kind, item.Level) is not null ? item : null;
    }

    // No new construction turn or cheaper inputs. On a regular construction
    // decision the imported method must cover at least as much of the remaining
    // gap as the domestic plan, even counting only persistent local vacancies.
    private static EmploymentPlan AdaptEmployment(Campaign c, Nation n, AiFiscalAssessment fiscal,
        float target, int days, int wait, EmploymentPlan domestic, BuildingKind learned)
    {
        if (domestic.Region is null) return default;
        // A pledge only checks feasibility. On an actual building turn a different
        // district may fill more posts even for the very same kind of building.
        if (wait > 0 && domestic.Kind == learned &&
            PersistentSpare(c, n, domestic.Region) >= 1f - M.Clamp01(domestic.Region.EmploymentTarget))
            return domestic;
        float needed = MathF.Min(domestic.Additional, domestic.Required - domestic.Pending);
        return PlanEmployment(c, n, fiscal, target, days, wait, learned, needed, wait == 0 ? domestic : default);
    }

    internal static (Nation Source, EmploymentExample Example, EmploymentPlan Plan, bool Covered) EmploymentOffer(
        Campaign c, Nation n, float rate, float target) =>
        FindEmploymentOffer(c, n, rate, target, Deadline(c, n) - Interval(c) - c.ElapsedDays, 30, null, default);

    private static (Nation Source, EmploymentExample Example, EmploymentPlan Plan, bool Covered) FindEmploymentOffer(
        Campaign c, Nation n, float rate, float target, int days, int wait, AiFiscalAssessment? fiscal, EmploymentPlan domestic)
    {
        if (!ShareJobs(c) || !float.IsFinite(rate) || !(rate > target)) return default;
        Nation best = null;
        EmploymentExample chosen = null;
        EmploymentPlan local = default;
        Dictionary<BuildingKind, EmploymentPlan> byKind = null;
        float distance = float.PositiveInfinity;
        foreach (var mapIndex in CampaignDiplomacy.Neighbours(c, n.MapIndex))
        {
            var candidate = c.NationByMapIndex(mapIndex);
            if (candidate == n || PublishedEmployment(c, candidate) is not { } example ||
                !BuildingCatalog.TryParse(example.Kind, out var kind)) continue;
            var relation = CampaignDiplomacy.Peek(c, n.Id, candidate.Id);
            if (relation is { Stance: DiplomaticStance.AtWar or DiplomaticStance.Rival } ||
                relation?.EmbargoBy(n.Id) == true || relation?.EmbargoBy(candidate.Id) == true) continue;
            if (!fiscal.HasValue)
            {
                fiscal = AiFiscalPolicy.Assess(c, n, c.Defines.AiBuildTreasuryFloor);
                domestic = PlanEmployment(c, n, fiscal.Value, target, days, wait);
            }
            // Countries sharing the same technique need one domestic forecast.
            EmploymentPlan plan = default;
            if (domestic.Region is not null)
            {
                if (wait == 0 && byKind is null) domestic = ProjectEmployment(c, n, domestic, days);
                byKind ??= new();
                if (!byKind.TryGetValue(kind, out plan))
                    byKind[kind] = plan = AdaptEmployment(c, n, fiscal.Value, target, days, wait, domestic, kind);
            }
            float delta = MathF.Abs(rate - example.Before);
            // A feasible example outranks an infeasible one. The latter is still
            // visible to the player when no plan fits, with a refusal.
            if (best is not null && (local.Region is not null && plan.Region is null ||
                (local.Region is null) == (plan.Region is null) &&
                (delta > distance || delta == distance && candidate.Id >= best.Id))) continue;
            best = candidate;
            chosen = example;
            local = plan;
            distance = delta;
        }
        return (best, chosen, local, domestic.Covered && domestic.Region is null);
    }

    internal readonly record struct EmploymentAdvice(int SourceId, EmploymentExample Example,
        EmploymentPlan Domestic, EmploymentPlan Selected)
    {
        public bool Redirected => Domestic.Region != Selected.Region || Domestic.Kind != Selected.Kind;
    }

    // The construction command can be refused, so looking at a proposal is
    // deliberately side-effect free. Record late adoption only after admission.
    internal static void RecordEmploymentAdvice(Campaign c, Nation n, EmploymentAdvice advice, ConstructionProject project)
    {
        if (advice.Selected.Region is null || project.NationId != n.Id ||
            project.StateMapIndex != advice.Selected.Region.MapIndex || project.Building != advice.Selected.Kind) return;
#if DOF_KERNEL_TELEMETRY
        c.EmploymentOrdered?.Invoke(n, advice, project);
#endif
        if (advice.SourceId < 0 || !Pursuing(c, n, Jobs, out var pledge) ||
            pledge.JobsAudit is not { } audit) return;
        if (audit.SourceId >= 0)
        {
            if (audit.SourceId == advice.SourceId && advice.Redirected) audit.Redirected = true;
            return;
        }
        if (advice.Example is not { } example || audit.FinishedDay != -1) return;
        audit.SourceId = advice.SourceId;
        audit.SourceDay = example.PublishedDay;
        audit.ImportedDay = c.ElapsedDays;
        audit.ImportedKind = example.Kind;
        audit.Redirected = advice.Redirected;
        if (example.Adopted < int.MaxValue) example.Adopted++;
    }
}
