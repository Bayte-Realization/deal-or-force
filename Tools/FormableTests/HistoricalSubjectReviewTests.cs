using System;
using System.Linq;
using DealOrForce.Simulation;

internal static class HistoricalSubjectReviewTests
{
    [TestSuite("--historical-subject-review-only", Order = 3299, IncludeInDefaultRun = false,
        Description = "Staggered early subject reviews, fiscal limits and consent.")]
    public static void Run()
    {
        try
        {
            var later = ScenarioLibrary.Create(ScenarioLibrary.Find("1854"), 7);
            Check(SubjectSystem.HistoricalReviews(later), "industrial bookmark opts in");
            var c = ScenarioLibrary.Create(ScenarioLibrary.Find("1619"), 7);
            Check(ScenarioWorldCheck.AttachMap(c, out _), "1619 map attached");
            var senior = c.NationByTag("OTT");
            var a = c.NationByTag("WAL");
            var b = c.NationByTag("RAG");
            c.Wars.Clear();
            c.MarkWarsChanged();
            senior.IsHuman = false;
            senior.Treasury = .10f;
            senior.Stability = .85f;
            senior.ImperialOverstretch = 0;
            senior.PaymentArrears = senior.DebtArrears = 0;
            senior.DebtCondition = DebtCondition.Current;
            int interval = c.Defines.HistoricalSubjectReviewDays;
            Check(interval == 182 && SubjectSystem.HistoricalReviews(c), "early bookmark opts in");
            void SetDay(int day) => typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!
                .SetValue(c, 24L * day);
            int due = 3656;
            SetDay(due);
            while (!SubjectSystem.ReviewDue(c, senior) && due < 3656 + interval) SetDay(due += 7);
            Check(due < 3656 + interval, "one review scheduled in the interval");
            foreach (var other in c.Nations.Where(n => n.AnswersTo(senior.Id)))
                other.SubjectSinceDay = due;
            foreach (var local in new[] { a, b })
            {
                local.OverlordId = senior.Id;
                local.SubjectType = "satellite";
                local.SubjectSinceDay = -6000;
                local.Stability = .90f;
                local.LibertyDesire = 0;
                local.SubjectConspiring = false;
                local.SubjectIntegrating = false;
                local.DebtCondition = DebtCondition.Current;
                local.PaymentArrears = local.DebtArrears = 0;
                Check(SubjectSystem.MayAnnex(c, senior, local, out var reason), "eligible neighbour " + reason);
            }
            var hash = CampaignFingerprint.Of(c);
            c.Defines.HistoricalSubjectReviewDays = 0;
            Check(!SubjectSystem.HistoricalReviews(c) && CampaignFingerprint.Of(c) != hash, "legacy switch changes fingerprint");
            c.Defines.HistoricalSubjectReviewDays = interval;
            Check(CampaignFingerprint.Of(c) == hash, "review reads no random numbers");
            senior.DebtCondition = DebtCondition.Restructuring;
            Check(!SubjectSystem.CanAbsorb(c, senior, a) && SubjectSystem.MayAnnex(c, senior, a, out _),
                "AI waits during restructuring, manual authority remains");
            senior.DebtCondition = DebtCondition.Current;
            b.PaymentArrears = .001f;
            Check(!SubjectSystem.CanAbsorb(c, senior, b), "no surprise inherited arrears");
            b.PaymentArrears = 0;
            senior.ImperialOverstretch = 1;
            Check(!SubjectSystem.CanAbsorb(c, senior, a), "no expansion under excessive strain");
            senior.ImperialOverstretch = 0;
            a.ReleasedFromId = senior.Id;
            Check(SubjectInteractions.WantsToIntegrateSubject(c, senior, a), "viable below the old fixed cash floor");
            a.ReleasedFromId = -1;
            a.IsHuman = true;
            Check(!SubjectSystem.MayAnnex(c, senior, a, out _), "player consent is still needed");
            a.IsHuman = false;
            a.SubjectIntegrating = true;
            a.SubjectIntegrationProgress = 1f;
            SetDay(due - 7);
            var cash = senior.Treasury;
            SubjectInteractions.TickSubjectWeek(c, senior, a);
            Check(a.IsSubject && senior.Treasury == cash, "completed work waits without another charge");
            SetDay(due);
            SubjectSystem.Tick(c);
            Check(a.IsSubject != b.IsSubject, "one automatic decision across both routes");
            SetDay(due + 7);
            SubjectSystem.Tick(c);
            Check(a.IsSubject != b.IsSubject, "second neighbour waits until a later review");
        }
        finally { ScenarioHistory.UseBase(); }
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new Exception("FAIL subject review: " + label);
        Console.WriteLine("PASS subject review: " + label);
    }
}
