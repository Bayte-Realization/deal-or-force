using System;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    public bool PoliticalMandatesEnabled { get; set; } = true;
    public int MandateDurationDays { get; set; } = 182;
    public int MandatePauseDays { get; set; } = 91;
    public float MandateOrganisationCost { get; set; } = 0.03f;
    public float MandateKeptCohesion { get; set; } = 0.05f;
    public float MandateBrokenCohesion { get; set; } = 0.08f;
    public float MandateInflationStep { get; set; } = 0.005f;
    public float MandateDebtStep { get; set; } = 0.02f;
    public float MandateJobsStep { get; set; } = 0.005f;
    public float MandateInflationFloor { get; set; } = 0.015f;
    public float MandateAiInflation { get; set; } = 0.04f;
    public float MandateAiDebt { get; set; } = 0.6f;
    public float MandateAiJobs { get; set; } = 0.06f;
}

// A single, dated commitment by a particular cabinet. The country retains its
// cooldown and cumulative record across elections. Biographies belong to people.
public sealed class PoliticalMandate
{
    public bool Active;
    public string Goal = "", PartyId = "";
    public int PersonId, StartDay, DueDay, NextDay;
    public float Baseline, Target;
    public int LastReviewDay = -1;
    public bool MetAtReview;
    public float LastValue;
    public int Kept, Broken, Interrupted;
    public DebtAudit Audit;
    public DebtExample Example;
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public EmploymentAudit JobsAudit;
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public EmploymentExample JobsExample;
    public string LastOutcome = "";
}

public sealed class AdoptPoliticalMandateCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public string Goal { get; init; } = "";
    public int SourceId { get; init; } = -1;
    public int SourceDay { get; init; } = -1;

    public void Apply(Campaign campaign)
    {
        if (MechanicFeatures.Allows(campaign, this) && campaign.NationById(IssuerId) is { } nation)
            PoliticalMandates.Adopt(campaign, nation, Goal, SourceId, SourceDay);
    }
}

public static partial class PoliticalMandates
{
    private const string Inflation = "inflation", Debt = "debt", Jobs = "jobs";
    private static readonly string[] Goals = { Inflation, Debt, Jobs };

    private static bool Enabled(Campaign c) => PoliticalCareers.Enabled(c) && c.Defines.PoliticalMandatesEnabled &&
        c.FeatureEnabled("government_promises") && PartyPolitics.CareersAvailable(c);

    private static bool HasCabinet(Campaign c, Nation n, Party p) =>
        n is { Population: > 0, Movement: null } && !c.IsRetired(n) && p is not null &&
        PoliticalCareers.Incumbent(c, n) > 0;

    private static int Interval(Campaign c) => Math.Clamp(c.Defines.PopularityReviewDays, 1, 28);

    // Align the published deadline with the country's existing party review.
    private static int Deadline(Campaign c, Nation n)
    {
        int step = Interval(c);
        int earliest = c.ElapsedDays + Math.Clamp(c.Defines.MandateDurationDays, step * 2, 3650);
        return earliest + (step - (earliest + n.Id) % step) % step;
    }

    private static float Price(Campaign c) => Math.Clamp(c.Defines.MandateOrganisationCost, 0f, 1f);

    private static bool Affordable(Campaign c, Party p) =>
        p.Organisation >= Price(c) + M.Clamp01(c.Defines.OrganisationFloor);

    // An improvement in unemployment must be measured over real households.
    // The party system's ratio returns zero on an empty map, which would otherwise
    // award credit for losing the last region.
    private static float Read(Campaign c, Nation n, string goal)
    {
        if (goal == Inflation) return n.Inflation;
        if (goal == Debt)
            return n.Gdp > 0 && float.IsFinite(n.Gdp) && float.IsFinite(n.PublicDebt)
                ? CountryConditions.DebtRatio(n) : float.NaN;
        if (goal == Jobs) return MeasuredUnemployment(c.StatesOf(n));
        return float.NaN;
    }

    // A method change can record outside work before the first household
    // review. Count only reviewed regions, never a partial denominator.
    internal static float MeasuredUnemployment(ScenarioState[] states)
    {
        double residents = 0, employed = 0;
        foreach (var s in states)
        {
            if (s.Population <= 0) continue;
            if (s.LastHouseholdReviewDay < 0 || !(s.NonBuildingJobs >= 0f) || !float.IsFinite(s.EmploymentTarget))
                return float.NaN;
            residents += s.Population;
            employed += s.Population * (double)M.Clamp01(s.EmploymentTarget);
        }
        return residents > 0 ? CountryConditions.UnemploymentOf(residents, employed) : float.NaN;
    }

    private static bool TargetFor(Defines d, string goal, float baseline, out float target)
    {
        var drop = goal switch
        {
            Inflation => d.MandateInflationStep,
            Debt => d.MandateDebtStep,
            Jobs => d.MandateJobsStep,
            _ => float.NaN
        };
        target = baseline - drop;
        return float.IsFinite(baseline) && float.IsFinite(target) && target < baseline &&
            target >= (goal == Inflation ? MathF.Max(0, d.MandateInflationFloor) : 0f);
    }

    internal static void Adopt(Campaign c, Nation n, string goal, int sourceId = -1, int sourceDay = -1)
    {
        if (!Enabled(c)) return;
        var party = PartyPolitics.RulingOf(n);
        if (!HasCabinet(c, n, party) || !Affordable(c, party)) return;
        var state = PoliticalCareers.Mandate(c, n);
        if (state is not null && (state.Active || c.ElapsedDays < state.NextDay)) return;
        var initial = Read(c, n, goal);
        if (!TargetFor(c.Defines, goal, initial, out var target)) return;
        DebtExample example = null;
        EmploymentExample jobs = null;
        if (sourceId != -1 || sourceDay != -1)
        {
            if (sourceId < 0 || sourceDay < 0) return;
            if (goal == Debt)
            {
                if (ReferenceCabinet(c, n, initial) is not { } source || source.Id != sourceId) return;
                example = PublicExample(c, source);
                if (example is null || example.PublishedDay != sourceDay ||
                    !CanImport(c, n, example, target, AiFiscalPolicy.Assess(c, n, c.Defines.AiTreasuryFloor))) return;
            }
            else if (goal == Jobs)
            {
                var offer = EmploymentOffer(c, n, initial, target);
                if (offer.Source?.Id != sourceId || offer.Example.PublishedDay != sourceDay ||
                    offer.Plan.Region is null) return;
                jobs = offer.Example;
            }
            else return;
        }
        state ??= new PoliticalMandate();
        state.Audit = goal == Debt && ShareExamples(c) ? new DebtAudit
        {
            OpeningPrincipal = n.PublicDebt, OpeningGdp = n.Gdp, SourceId = sourceId, SourceDay = sourceDay,
            Limit = example is null ? 0 : PaymentLimit(c, example), Period = OrderPeriod(c)
        } : null;
        state.JobsAudit = goal == Jobs && ShareJobs(c) ? new EmploymentAudit
        {
            SourceId = sourceId, SourceDay = sourceDay, ImportedKind = jobs?.Kind ?? "",
            ImportedDay = jobs is null ? -1 : c.ElapsedDays
        } : null;
        state.Active = true;
        state.Goal = goal;
        state.PersonId = PoliticalCareers.Incumbent(c, n);
        state.PartyId = party.Id;
        state.StartDay = c.ElapsedDays;
        state.DueDay = Deadline(c, n);
        state.NextDay = state.DueDay + Math.Clamp(c.Defines.MandatePauseDays, 1, 3650);
        state.Baseline = state.LastValue = initial;
        state.Target = target;
        state.LastReviewDay = c.ElapsedDays;
        state.MetAtReview = false;
        party.Organisation -= Price(c);
        PoliticalCareers.SetMandate(c, n, state);
        if (jobs is not null && jobs.Adopted < int.MaxValue) jobs.Adopted++;
        if (example is not null)
        {
            if (example.Adopted < int.MaxValue) example.Adopted++;
            RunStandingOrder(c, n, state);
        }
        c.MarkStrategicChange();
    }

    internal static bool InterruptIfChanged(Campaign c, Nation n)
    {
        if (PoliticalCareers.Mandate(c, n) is not { Active: true } m ||
            (PartyPolitics.RulingOf(n)?.Id == m.PartyId && PoliticalCareers.Incumbent(c, n) == m.PersonId))
            return false;
        m.Active = false;
        m.Interrupted++;
        m.LastOutcome = "interrupted";
        m.LastReviewDay = c.ElapsedDays;
        PoliticalCareers.InterruptMandate(c, n, m.PersonId, m.Goal);
        c.MarkStrategicChange();
        return true;
    }

    public static void Review(Campaign c, Nation n)
    {
        if (!Enabled(c)) return;
        var m = PoliticalCareers.Mandate(c, n);
        if (m is { Active: true })
        {
            var ruling = PartyPolitics.RulingOf(n);
            if (InterruptIfChanged(c, n)) return;
            if (m.LastReviewDay >= c.ElapsedDays) return;
            RunStandingOrder(c, n, m);
            var prior = m.MetAtReview && m.LastReviewDay >= m.DueDay - Interval(c);
            var value = Read(c, n, m.Goal);
            m.LastReviewDay = c.ElapsedDays;
            m.MetAtReview = Reached(m, value);
            if (float.IsFinite(value)) m.LastValue = value;
            if (c.ElapsedDays < m.DueDay) return;

            var kept = prior && m.MetAtReview;
            m.Active = false;
            m.LastOutcome = kept ? "kept" : "broken";
            if (kept)
            {
                m.Kept++;
                PublishExample(c, n, m);
                if (m.Goal == Jobs) PublishEmployment(c, n, m);
            }
            else m.Broken++;
            var change = kept ? M.Clamp01(c.Defines.MandateKeptCohesion) : -M.Clamp01(c.Defines.MandateBrokenCohesion);
            ruling.Cohesion = M.Clamp01(ruling.Cohesion + change);
            PoliticalCareers.RecordMandate(c, n, m.PersonId, m.Goal, kept);
            c.MarkStrategicChange();
            return;
        }

        if (!Delegation.RunByAi(n) || (m is not null && c.ElapsedDays < m.NextDay)) return;
        var party = PartyPolitics.RulingOf(n);
        if (!HasCabinet(c, n, party) || !Affordable(c, party)) return;

        // Prefer the condition furthest above its own threshold. No random draw,
        // country-specific exception or UI strings on this path.
        string chosen = null;
        float strongest = 0f;
        AiFiscalAssessment? forecastBudget = null;
        foreach (var goal in Goals)
        {
            float value = Read(c, n, goal);
            if (!TargetFor(c.Defines, goal, value, out var target)) continue;
            // Do not immediately renew a failed promise while the problem is
            // getting worse. Other objectives remain open under the same rules.
            if (m is { LastOutcome: "broken" } && m.Goal == goal && value >= m.Baseline &&
                c.ElapsedDays - m.NextDay < Math.Clamp(c.Defines.MandateDurationDays, 1, 3650)) continue;
            float threshold = goal switch
            {
                Inflation => c.Defines.MandateAiInflation,
                Debt => c.Defines.MandateAiDebt,
                _ => c.Defines.MandateAiJobs
            };
            var urgency = value / MathF.Max(.001f, threshold);
            // A funded repayment is worth considering before debt reaches the
            // distress threshold, even if it is not the most urgent indicator.
            if (urgency <= 1f && (goal != Debt || urgency < .5f)) continue;
            var priority = Priority(c, n, goal, target, urgency, ref forecastBudget);
            if (priority <= strongest || !float.IsFinite(priority)) continue;
            chosen = goal;
            strongest = priority;
        }
        if (chosen is null) return;
        if (chosen == Jobs && ShareJobs(c))
        {
            var rate = Read(c, n, Jobs);
            if (TargetFor(c.Defines, Jobs, rate, out var target))
            {
                var offer = EmploymentOffer(c, n, rate, target);
                if (offer.Plan.Region is not null)
                {
                    new AdoptPoliticalMandateCommand { IssuerId = n.Id, Goal = Jobs,
                        SourceId = offer.Source.Id, SourceDay = offer.Example.PublishedDay }.Apply(c);
                    if (PoliticalCareers.Mandate(c, n) is { Active: true }) return;
                }
            }
        }
        if (chosen == Debt && forecastBudget.HasValue &&
            ReferenceCabinet(c, n, Read(c, n, Debt)) is { } source &&
            PublicExample(c, source) is { } record &&
            TargetFor(c.Defines, Debt, Read(c, n, Debt), out var debtTarget) &&
            CanImport(c, n, record, debtTarget, forecastBudget.Value))
        {
            new AdoptPoliticalMandateCommand
                { IssuerId = n.Id, Goal = Debt, SourceId = source.Id, SourceDay = record.PublishedDay }.Apply(c);
            if (PoliticalCareers.Mandate(c, n) is { Active: true }) return;
        }
        new AdoptPoliticalMandateCommand { IssuerId = n.Id, Goal = chosen }.Apply(c);
        if (chosen == Debt && forecastBudget.HasValue && Delegation.RunByAi(n, Delegation.Budget))
            PayDownDebt(c, n, forecastBudget.Value);
    }

    private static bool Reached(PoliticalMandate m, float value) =>
        float.IsFinite(value) && value <= m.Target && (m.Goal != Inflation || value >= 0f);

    public static void WriteFingerprint(ref ulong hash, PoliticalMandate m)
    {
        if (m is null) return;
        static void Mix(ref ulong h, int value)
        {
            h = unchecked((h ^ (uint)value) * 1099511628211UL);
        }
        static void Text(ref ulong h, string value)
        {
            Mix(ref h, value?.Length ?? 0);
            if (value is not null) foreach (char ch in value) Mix(ref h, ch);
        }
        Mix(ref hash, m.Active ? 1 : 0);
        Text(ref hash, m.Goal);
        Text(ref hash, m.PartyId);
        Mix(ref hash, m.PersonId);
        Mix(ref hash, m.StartDay);
        Mix(ref hash, m.DueDay);
        Mix(ref hash, m.NextDay);
        Mix(ref hash, BitConverter.SingleToInt32Bits(m.Baseline));
        Mix(ref hash, BitConverter.SingleToInt32Bits(m.Target));
        Mix(ref hash, m.LastReviewDay);
        Mix(ref hash, m.MetAtReview ? 1 : 0);
        Mix(ref hash, BitConverter.SingleToInt32Bits(m.LastValue));
        Mix(ref hash, m.Kept);
        Mix(ref hash, m.Broken);
        Mix(ref hash, m.Interrupted);
        Text(ref hash, m.LastOutcome);
        if (m.Audit is { } a)
        {
            Text(ref hash, "debt_audit");
            Mix(ref hash, a.SourceId);
            Mix(ref hash, a.SourceDay);
            Mix(ref hash, a.LastOrderDay);
            Mix(ref hash, a.Period);
            Mix(ref hash, BitConverter.SingleToInt32Bits(a.OpeningPrincipal));
            Mix(ref hash, BitConverter.SingleToInt32Bits(a.OpeningGdp));
            Mix(ref hash, BitConverter.SingleToInt32Bits(a.Paid));
            Mix(ref hash, BitConverter.SingleToInt32Bits(a.Largest));
            Mix(ref hash, BitConverter.SingleToInt32Bits(a.Limit));
        }
        if (m.Example is { } example)
        {
            Text(ref hash, "debt_example");
            Mix(ref hash, example.PublishedDay);
            Mix(ref hash, example.Adopted);
            Mix(ref hash, BitConverter.SingleToInt32Bits(example.Before));
            Mix(ref hash, BitConverter.SingleToInt32Bits(example.After));
            Mix(ref hash, BitConverter.SingleToInt32Bits(example.LargestShare));
        }
        if (m.JobsAudit is { } jobs)
        {
            Text(ref hash, "jobs_audit");
            Mix(ref hash, jobs.SourceId);
            Mix(ref hash, jobs.SourceDay);
            Mix(ref hash, jobs.ImportedDay);
            Mix(ref hash, jobs.Redirected ? 1 : 0);
            Text(ref hash, jobs.ImportedKind);
            Mix(ref hash, jobs.Region);
            Text(ref hash, jobs.StateId);
            Text(ref hash, jobs.Kind);
            Mix(ref hash, jobs.Level);
            Mix(ref hash, jobs.FinishedDay);
            Mix(ref hash, BitConverter.SingleToInt32Bits(jobs.Before));
            Mix(ref hash, BitConverter.SingleToInt32Bits(jobs.Employed));
            Mix(ref hash, BitConverter.SingleToInt32Bits(jobs.OtherJobs));
        }
        if (m.JobsExample is { } shared)
        {
            Text(ref hash, "jobs_example");
            Mix(ref hash, shared.PublishedDay);
            Mix(ref hash, shared.Adopted);
            Mix(ref hash, shared.Region);
            Text(ref hash, shared.StateId);
            Text(ref hash, shared.Kind);
            Mix(ref hash, shared.Level);
            Mix(ref hash, BitConverter.SingleToInt32Bits(shared.Before));
            Mix(ref hash, BitConverter.SingleToInt32Bits(shared.After));
            Mix(ref hash, BitConverter.SingleToInt32Bits(shared.LocalGain));
        }
    }
}
