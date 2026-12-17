using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

public sealed record PoliticalMandateChoice(string Goal, string Label, string Detail, string Refusal,
    int SourceId = -1, int SourceDay = -1);

public static partial class PoliticalMandates
{
    public static string Title => Loc.Get("mandate.title");
    public static string GoalName(string goal) => goal switch
    {
        Inflation => Loc.Get("mandate.inflation"),
        Debt => Loc.Get("mandate.debt"),
        Jobs => Loc.Get("mandate.jobs"),
        _ => ""
    };

    private static string Points(float fraction) => (fraction * 100).ToString("0.##");
    private static string Percent(float fraction) => float.IsFinite(fraction) ? Points(fraction) + "%" : "—";

    public static string Summary(Campaign c, Nation n)
    {
        if (!Enabled(c)) return Loc.Get("mandate.disabled");
        var m = PoliticalCareers.Mandate(c, n);
        var d = c.Defines;
        var stakes = Loc.Format("mandate.stakes", Points(d.CareerKeptTrust), Points(d.CareerBrokenTrust),
            Points(M.Clamp01(d.MandateKeptCohesion)), Points(M.Clamp01(d.MandateBrokenCohesion)));
        if (m is { Active: true })
        {
            var progress = Loc.Format("mandate.progress", GoalName(m.Goal), Percent(m.Baseline),
                Percent(Read(c, n, m.Goal)), Percent(m.Target), Math.Max(0, m.DueDay - c.ElapsedDays));
            var check = m.LastReviewDay <= m.StartDay ? "waiting" : m.MetAtReview ? "on_track" : "off_track";
            return progress + "\n" + Loc.Get("mandate." + check) + " " + Loc.Get("mandate.hold") + "\n" + stakes +
                "\n" + Loc.Get("mandate." + m.Goal + "_hint") + " " + Loc.Get("mandate.uncertain");
        }

        string previous = "";
        if (m is not null && m.LastOutcome is "kept" or "broken" or "interrupted")
        {
            previous = Loc.Format("mandate." + m.LastOutcome, GoalName(m.Goal)) + " ";
            if (m.LastOutcome != "interrupted")
                previous += Loc.Format("mandate.result", Percent(m.LastValue), Percent(m.Target)) + " ";
        }
        if (m is not null && m.NextDay > c.ElapsedDays)
            return previous + Loc.Format("mandate.pause", m.NextDay - c.ElapsedDays);
        if (!HasCabinet(c, n, PartyPolitics.RulingOf(n))) return previous + Loc.Get("mandate.cabinet");
        return previous + Loc.Format("mandate.start", Deadline(c, n) - c.ElapsedDays, Points(Price(c))) +
            " " + Loc.Get("mandate.hold") + "\n" + stakes + "\n" + Loc.Get("mandate.uncertain");
    }

    public static IReadOnlyList<PoliticalMandateChoice> Choices(Campaign c, Nation n)
    {
        if (!Enabled(c)) return Array.Empty<PoliticalMandateChoice>();
        var m = PoliticalCareers.Mandate(c, n);
        var party = PartyPolitics.RulingOf(n);
        if (!HasCabinet(c, n, party) || (m is not null && (m.Active || c.ElapsedDays < m.NextDay)))
            return Array.Empty<PoliticalMandateChoice>();

        var choices = new PoliticalMandateChoice[Goals.Length];
        AiFiscalAssessment? fiscal = null;
        for (int i = 0; i < Goals.Length; i++)
        {
            var goal = Goals[i];
            var baseline = Read(c, n, goal);
            bool possible = TargetFor(c.Defines, goal, baseline, out var target);
            var reason = goal == Jobs && !float.IsFinite(baseline) ? Loc.Get("mandate.employment.waiting")
                : !possible ? Loc.Get("mandate.no_target")
                : !Affordable(c, party) ? Loc.Get("mandate.cost") : "";
            string detail = possible ? Percent(baseline) + " → " + Percent(target) : Percent(baseline);
            if (possible && goal == Inflation) detail += " · " + Loc.Get("mandate.positive");
            if (possible)
            {
                var forecast = Forecast(c, n, goal, target, ref fiscal);
                var note = goal switch
                {
                    Debt => Loc.Format(forecast.Favourable ? "mandate.outlook.debt" : "mandate.outlook.deficit",
                        Percent(forecast.Estimate), Percent(forecast.Required)),
                    Inflation => Loc.Format("mandate.outlook.prices", Percent(forecast.Estimate)),
                    _ => Loc.Format(forecast.Favourable ? "mandate.employment.coverage" : "mandate.employment.shortfall",
                        Points(forecast.Estimate), Points(forecast.Required))
                };
                detail += "\n" + note + "\n" + Loc.Get("mandate." + goal + "_hint");
            }
            choices[i] = new PoliticalMandateChoice(goal, GoalName(goal), detail, reason);
        }
        // The normal domestic option remains available on the same screen.
        if (fiscal.HasValue && TargetFor(c.Defines, Debt, Read(c, n, Debt), out var targetDebt) &&
            ReferenceCabinet(c, n, Read(c, n, Debt)) is { } source &&
            PublicExample(c, source) is { } example)
        {
            var reason = !Affordable(c, party) ? Loc.Get("mandate.cost")
                : !CanImport(c, n, example, targetDebt, fiscal.Value) ? Loc.Get("debt_example.finance") : "";
            var detail = Loc.Format("debt_example.offer", source.DisplayName, Percent(example.Before),
                Percent(example.After), Percent(PaymentLimit(c, example)), OrderPeriod(c), Points(Price(c)));
            Array.Resize(ref choices, choices.Length + 1);
            choices[^1] = new PoliticalMandateChoice(Debt, Loc.Get("debt_example.adopt"), detail, reason,
                source.Id, example.PublishedDay);
        }
        float rate = Read(c, n, Jobs);
        if (ShareJobs(c) && TargetFor(c.Defines, Jobs, rate, out var jobsTarget))
        {
            var offer = EmploymentOffer(c, n, rate, jobsTarget);
            if (offer.Example is { } proof)
            {
                var plan = offer.Plan;
                var reason = !Affordable(c, party) ? Loc.Get("mandate.cost")
                    : offer.Covered ? Loc.Get("jobs_example.covered")
                    : plan.Region is null ? Loc.Get("jobs_example.refusal") : "";
                var detail = Loc.Format("jobs_example.offer", offer.Source.DisplayName,
                    Percent(proof.Before), Percent(proof.After), JobSiteName(proof.Kind));
                if (plan.Region is not null)
                    detail += "\n" + Loc.Format("jobs_example.plan", plan.Region.DisplayName, Fmt.Money(plan.Cost),
                        Percent(jobsTarget), Points(Price(c)));
                Array.Resize(ref choices, choices.Length + 1);
                choices[^1] = new PoliticalMandateChoice(Jobs, Loc.Get("jobs_example.adopt"), detail, reason,
                    offer.Source.Id, proof.PublishedDay);
            }
        }
        return choices;
    }

    private static string JobSiteName(string id) =>
        BuildingCatalog.TryParse(id, out var kind) && BuildingCatalog.Contains(kind)
            ? Loc.Get(BuildingCatalog.Get(kind).Name) : id;

    public static string ExampleSummary(Campaign c, Nation n, bool own)
    {
        var summary = DebtSummary(c, n, own);
        if (!ShareJobs(c)) return summary;
        var pledge = PoliticalCareers.Mandate(c, n);
        if (pledge is { Active: true, JobsAudit.SourceId: >= 0 } &&
            c.NationById(pledge.JobsAudit.SourceId) is { } source)
            summary += "\n" + Loc.Format("jobs_example.active", source.DisplayName,
                JobSiteName(pledge.JobsAudit.ImportedKind));
        if (PublishedEmployment(c, n) is { } proof)
            summary += "\n" + Loc.Format("jobs_example.published", JobSiteName(proof.Kind),
                c.StateByMapIndex(proof.Region).DisplayName, Points(proof.LocalGain), proof.Adopted);
        else if (own && pledge is { Goal: Jobs })
            summary += "\n" + Loc.Get("jobs_example.proof");
        return summary;
    }

    private static string DebtSummary(Campaign c, Nation n, bool own)
    {
        if (!ShareExamples(c)) return "";
        var m = PoliticalCareers.Mandate(c, n);
        var summary = "";
        if (m is { Active: true, Audit.SourceId: >= 0 } &&
            c.NationById(m.Audit.SourceId) is { } source)
            summary = "\n" + Loc.Format("debt_example.active", source.DisplayName,
                Percent(m.Audit.Limit), m.Audit.Period);
        if (PublicExample(c, n) is { } example)
            return summary + "\n" + Loc.Format("debt_example.published", Percent(example.Before),
                Percent(example.After), example.Adopted);
        return summary.Length == 0 && own && (m is not { Active: true } || m.Goal == Debt)
            ? "\n" + Loc.Get("debt_example.hidden") : summary;
    }
}
