using System;
using System.Linq;
using DealOrForce.Simulation;

internal static class CourtRecoveryTests
{
    [TestSuite("--court-recovery-only", Order = 3279, IncludeInDefaultRun = false,
        Description = "Estate support, stability recovery and self-government under historical rules.")]
    public static void Run()
    {
        try
        {
            var c = ScenarioLibrary.Create(ScenarioLibrary.Find("1619"), 42);
            Check(ScenarioWorldCheck.AttachMap(c, out _), "map attached");
            var n = c.NationByTag("FRA");
            Check(EstateCouncil.Active(c), "early court");
            n.DebtArrears = n.PaymentArrears = 0;
            n.WarSupport = .65f;
            n.TaxRate = .38f;
            n.EducationSpending = n.WelfareSpending = 0;
            n.Inflation = .35f;
            var strained = EstateCouncil.Read(n);
            var fingerprint = CampaignFingerprint.Of(c);
            var tax = BudgetCore.Find("income_tax");
            var school = BudgetCore.Find("education");
            var relief = BudgetCore.Find("welfare");
            var lighter = EstateCouncil.Preview(n, tax, .13f);
            Check(lighter.Towns > strained.Towns && lighter.Landholders > strained.Landholders &&
                lighter.Clergy == strained.Clergy, "tax preview reaches the relevant estates");
            Check(EstateCouncil.Preview(n, school, .05f).Clergy > strained.Clergy &&
                EstateCouncil.Preview(n, relief, .05f).Clergy > strained.Clergy, "spending preview reaches clergy");
            Check(EstateCouncil.Preview(n, school, 1f) == EstateCouncil.Preview(n, school, school.Maximum) &&
                EstateCouncil.Preview(n, new BudgetLine { Store = BudgetStore.Policy }, .2f) == strained,
                "respects mod caps and leaves unrelated budget lines alone");
            Check(CampaignFingerprint.Of(c) == fingerprint, "preview never writes to the nation");
            n.TaxRate = .13f;
            Check(EstateCouncil.Read(n) == lighter, "preview matches the budget when adopted");
            n.TaxRate = .38f;
            n.Stability = .10f;
            n.StabilityGovernance = -.15f;
            float target = StabilityCore.Preview(c, n);
            n.TaxRate = .13f;
            n.EducationSpending = n.WelfareSpending = .05f;
            n.Inflation = .02f;
            var supported = EstateCouncil.Read(n);
            Check(supported.Majority > strained.Majority && supported.Towns > strained.Towns &&
                supported.Landholders > strained.Landholders && supported.Clergy > strained.Clergy, "support responds to budgets");
            Check(StabilityCore.Preview(c, n) > target, "consent is a real stability driver");
            Check(new EstateCouncil(.01f,.55f,.80f).Majority == .55f, "middle rating, not a vote share");
            Check(EstateCouncil.Governance(c, -.15f) > -.145f, "damage can recede within a season");
            Check(EstateCouncil.Approach(c,n,.05f) < EstateCouncil.Approach(c,n,.45f), "decline is slower than recovery");
            Check(StabilityOutlook.Read(c,n).NextReviewChange > 0, "can recover from ten percent");
            Check(DomesticCrises.Cost(c,n,"institutional_review") <= .00251f*n.Gdp, "historical review within scale");
            var exiled = new Nation { Id = 98765, Movement = new MovementState { Exile = true, Militancy = .99f } };
            Check(MovementMethods.StageOf(c, exiled) == MovementStage.Armed &&
                MovementTraits.Label(c,"armed_wing") == "court.retainers", "period methods and retainers");
            Check(MovementDealings.Refusal(c, n, exiled, "designate").Length > 0, "modern list blocked at command boundary");

            var lord = c.NationByTag("SCO");
            var subject = c.NationByTag("ENG");
            subject.OverlordId = lord.Id;
            subject.SubjectType = "satellite";
            subject.SubjectSinceDay = c.ElapsedDays;
            subject.LibertyDesire = .95f;
            subject.SubjectConspiring = true;
            Check(SubjectConsent.WeeklyRisk(c, lord, subject) == 0, "no automatic rising in the grace period");
            subject.SubjectSinceDay -= 5000;
            subject.Stability = .85f;
            subject.StandardOfLiving = .75f;
            var relation = CampaignDiplomacy.Get(c, subject.Id, lord.Id);
            relation.Opinion = 90f;
            float loyal = SubjectSystem.LibertyDesireOf(c, subject);
            Check(SubjectConsent.WeeklyRisk(c, lord, subject) == 0, "old conspiracy alone does not force a content subject into war");
            subject.Stability = .12f;
            subject.StandardOfLiving = .15f;
            relation.Opinion = -95f;
            Check(SubjectConsent.WeeklyRisk(c,lord,subject) > 0 && SubjectSystem.LibertyDesireOf(c, subject) > loyal,
                "same size, different prospects under distress");
            float desire = SubjectSystem.LibertyDesireOf(c, subject);
            subject.SubjectTributeHolidayUntilDay = c.ElapsedDays + 365;
            Check(SubjectSystem.LibertyDesireOf(c, subject) < desire, "tax relief lowers pressure");
            Check(SubjectInteractions.SubsidyCost(c, subject) < .02f*subject.Gdp, "support scales with the local economy");
            subject.SubjectTributeHolidayUntilDay = -1;
            subject.SubjectSinceDay = c.ElapsedDays;
            subject.LibertyDesire = .20f;
            subject.SubjectConspiring = false;
            subject.Treasury = .00001f;
            subject.WeeklyTaxIncome = .05f;
            SubjectSystem.Tick(c);
            Check(subject.Treasury >= 0f && subject.TributePaidWeekly > 0f &&
                subject.TributePaidWeekly <= .00001f, "small overlord receives actual money, no unfunded tribute");
            var later = ScenarioLibrary.Create(ScenarioLibrary.Find("1854"), 42);
            Check(!EstateCouncil.Active(later) && EstateCouncil.BeforeMassPolitics(later), "industrial politics differ");
        }
        finally { ScenarioHistory.UseBase(); }
        var modern = Campaign.CreateBootstrap(42);
        Check(!EstateCouncil.Active(modern) && !SubjectConsent.Active(modern) &&
            MovementTraits.Label(modern, "armed_wing") == "trait.armed_wing", "modern rules preserved");
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new Exception("FAIL court: " + label);
        Console.WriteLine("PASS court: " + label);
    }
}
