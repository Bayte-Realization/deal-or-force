using System;
using DealOrForce.Simulation;

internal static class PoliticalMandateBudgetTests
{
    [TestSuite("--political-mandate-budget-only", Order = 3178, IncludeInDefaultRun = false,
        Description = "Conditional cabinet forecasts, finance guardrails and no circular borrowing.")]
    public static void Run()
    {
        ScenarioHistory.UseBase();
        var c = Campaign.CreateBootstrap(42);
        var n = c.NationByTag("POL");
        c.ConfigureSinglePlayer(n.Id);
        new StartPoliticalCareersCommand { IssuerId = n.Id }.Apply(c);
        PartyPolitics.RulingOf(n).Organisation = .8f;
        n.DebtMechanicActive = true;
        n.DebtInitialized = true;
        n.DebtCondition = DebtCondition.Current;
        n.DebtArrears = n.PaymentArrears = n.DebtIssuedWeekly = 0;
        n.PublicDebt = n.Gdp * .8f;
        n.Treasury = n.Gdp * .12f;
        n.WeeklyBalance = 0;
        n.WeeklyExpenses = n.Gdp * .005f;
        n.Inflation = .07f;
        c.Defines.AiLiquidityBorrowing = true;
        c.Defines.AiLiquidityMargin = 1.15f;
        c.Defines.AiFiscalReserveWeeks = 8;
        var d = c.Defines;
        var cash = n.Treasury;
        var debt = n.PublicDebt;
        var fiscal = new AiFiscalAssessment(AiFiscalReason.Ready, cash, 0, n.Gdp * .02f, 0, 0, 0);
        MandateForecast Plan(AiFiscalAssessment budget) =>
            PoliticalMandates.DebtForecast(c, n, .78f, 25, budget);

        var fingerprint = CampaignFingerprint.Of(c);
        var rich = Plan(fiscal);
        Check(rich.Favourable && rich.Estimate > rich.Required && MathF.Abs(rich.Required - .02f) < .00001f,
            "a liquid country can cover two points of GDP");
        var prices = PoliticalMandates.Forecast(c, n, "inflation");
        var jobs = PoliticalMandates.Forecast(c, n, "jobs");
        Check(float.IsFinite(prices.Estimate) && prices.Required < n.Inflation && float.IsFinite(jobs.Required),
            "inflation and work outlooks use real targets");
        _ = PoliticalMandates.Choices(c, n);
        Check(fingerprint == CampaignFingerprint.Of(c), "reading the three forecasts changes neither state nor RNG");
        Check(!Plan(fiscal with { WeeklyBalance = -n.Gdp * .004f }).Favourable,
            "a continuing deficit consumes the free reserve");
        Check(!Plan(fiscal with { Reserve = cash * .9f }).Favourable, "liquidity refill margin stays off limits");
        Check(!Plan(fiscal with { ConstructionPayments = n.Gdp * .045f }).Favourable,
            "construction payments beyond the protected window reduce the estimate");
        Check(!Plan(fiscal with { Arrears = .1f }).Favourable, "unpaid bills disqualify an AI debt pledge");
        var thin = fiscal with { Cash = fiscal.Reserve * d.AiLiquidityMargin + .005f * n.Gdp,
            WeeklyBalance = .002f * n.Gdp };
        Check(!Plan(thin).Favourable, "an unrealised surplus is not spendable");
        n.WeeklyBalance = thin.WeeklyBalance;
        Check(Plan(thin).Favourable, "an established surplus can fund a pledge over time");
        d.MandateSurplusShare = 0;
        Check(!Plan(thin).Favourable, "the mod can prohibit financing promises from future flows");
        d.MandateSurplusShare = .65f;
        n.DebtIssuedWeekly = .1f;
        Check(!Plan(fiscal).Favourable, "new borrowing is not a repayment opportunity");
        new AdoptPoliticalMandateCommand { IssuerId = n.Id, Goal = "debt" }.Apply(c);
        var mandate = PoliticalCareers.Mandate(c, n);
        Check(mandate is { Active: true }, "a forecast remains advice for a player");
        PoliticalMandates.PayDownDebt(c, n, fiscal);
        Check(n.Treasury == cash && n.PublicDebt == debt, "new debt is not borrowed back and forth");
        n.DebtIssuedWeekly = 0;
        var target = mandate.Target;
        var live = AiFiscalPolicy.Assess(c, n, d.AiTreasuryFloor);
        n.Treasury = live.Reserve * d.AiLiquidityMargin;
        PoliticalMandates.PayDownDebt(c, n, fiscal);
        Check(n.PublicDebt == debt, "stale monthly estimate cannot override the live reserve");
        n.Treasury = cash;
        PoliticalMandates.PayDownDebt(c, n, fiscal);
        var paid = debt - n.PublicDebt;
        Check(paid > 0 && MathF.Abs(paid - (cash - n.Treasury)) < .001f && mandate.Target == target,
            "repayment costs actual money without changing the promised ratio");
        var after = AiFiscalPolicy.Assess(c, n, d.AiTreasuryFloor);
        Check(n.Treasury >= after.Reserve * d.AiLiquidityMargin &&
            SovereignFinance.ManageLiquidity(c, n) == 0, "repayment does not immediately trigger a new bond");
    }

    private static void Check(bool success, string detail)
    {
        if (!success) throw new InvalidOperationException("Mandate budget: " + detail);
        Console.WriteLine("PASS mandate budget: " + detail);
    }
}
