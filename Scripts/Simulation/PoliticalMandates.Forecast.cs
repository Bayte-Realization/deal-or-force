using System;

namespace DealOrForce.Simulation;

// Rates and cost estimates are fractions of GDP. A forecast is a decision aid,
// never a substitute for observing the actual indicator twice at the deadline.
public readonly record struct MandateForecast(bool Favourable, float Estimate, float Required);

public static partial class PoliticalMandates
{
    public static MandateForecast Forecast(Campaign c, Nation n, string goal)
    {
        if (c is null || n is null || !Enabled(c)) return default;
        var current = Read(c, n, goal);
        if (!TargetFor(c.Defines, goal, current, out var target)) return default;
        AiFiscalAssessment? fiscal = null;
        return Forecast(c, n, goal, target, ref fiscal);
    }

    private static MandateForecast Forecast(Campaign c, Nation n, string goal, float target,
        ref AiFiscalAssessment? fiscal)
    {
        // Both final checks must pass. Count only the time before the earlier one.
        int days = Math.Max(0, Deadline(c, n) - Interval(c) - c.ElapsedDays);
        int weeks = days / 7;
        if (goal == Inflation)
        {
            // Hold the current policy and shortages fixed. The bank may change
            // rates later, so this is deliberately not a promise of future CPI.
            float scarcity = MathF.Max(0f, n.ShortageIndex - c.Defines.ScarcityTolerance);
            float equilibrium = InflationCore.Target(c, n, n.Gdp / 52f, AiFiscalPolicy.AtWar(c, n), scarcity);
            float estimate = equilibrium + (n.Inflation - equilibrium) *
                MathF.Pow(1f - M.Clamp01(InflationCore.Weights.Approach), weeks);
            return new(estimate >= 0 && estimate <= target, estimate, target);
        }

        fiscal ??= AiFiscalPolicy.Assess(c, n, c.Defines.AiTreasuryFloor);
        if (goal == Debt)
            return DebtForecast(c, n, target, weeks, fiscal.Value);

        // A pledge does not create an extra construction turn. Reserve time for
        // the next monthly decision and the final two employment observations.
        var plan = PlanEmployment(c, n, fiscal.Value, target, days, 30);
        return new(plan.Covered, plan.Reach, plan.Required);
    }

    private static float LiquidReserve(Campaign c, Nation n, AiFiscalAssessment fiscal) =>
        fiscal.Reserve * (c.Defines.AiLiquidityBorrowing && n.DebtMechanicActive
            ? MathF.Max(1f, c.Defines.AiLiquidityMargin) : 1f);

    private static bool CanService(Campaign c, Nation n, AiFiscalAssessment fiscal) =>
        c.FeatureEnabled("public_debt") && n.Gdp > 0 && n.DebtCondition == DebtCondition.Current &&
        fiscal.CanSpend && fiscal.Arrears <= 0 && n.DebtIssuedWeekly <= 0 &&
        !AiFiscalPolicy.AtWar(c, n) && c.Defines.MandateRepaymentShare > 0;

    internal static MandateForecast DebtForecast(Campaign c, Nation n, float target, int weeks,
        AiFiscalAssessment fiscal)
    {
        float required = MathF.Max(0f, CountryConditions.DebtRatio(n) - target);
        if (!CanService(c, n, fiscal) || weeks < 1) return new(false, 0, required);

        // Assess already includes interest in the live balance, and pending
        // transfers, construction and a deficit runway in the reserve. Protect
        // that runway for the whole term; count only cash above the refill line.
        float free = fiscal.Cash - LiquidReserve(c, n, fiscal);
        float flow = fiscal.WeeklyBalance;
        if (n.WeeklyExpenses > 0) flow = MathF.Min(flow, n.WeeklyBalance);
        if (flow > 0) flow *= M.Clamp01(c.Defines.MandateSurplusShare);
        // Only the additional weeks of the current sites fall outside Assess.
        int covered = Math.Clamp(c.Defines.AiFiscalReserveWeeks, 0, 104);
        float extraSites = covered > 0 ? fiscal.ConstructionPayments / covered * Math.Max(0, weeks - covered) : 0f;
        float projected = (free + weeks * flow - extraSites) / n.Gdp;
        // A fraction of available cash can be allocated each month. Later
        // surpluses have fewer payment dates than today's free balance.
        float left = 1f - M.Clamp01(c.Defines.MandateRepaymentShare);
        int months = Math.Max(1, weeks * 7 / 30);
        float payable = MathF.Max(0f, projected - MathF.Max(0, free / n.Gdp) * MathF.Pow(left, months)
            - MathF.Max(0, flow / n.Gdp) * Math.Min(weeks, 4));
        return new(payable >= required && required > 0, payable, required);
    }

    // Urgency alone can make a distressed treasury repeatedly announce a
    // reduction it would need to borrow to fund. Prefer another useful goal.
    private static float Priority(Campaign c, Nation n, string goal, float target, float pressure,
        ref AiFiscalAssessment? fiscal)
    {
        var forecast = Forecast(c, n, goal, target, ref fiscal);
        if (goal == Debt)
        {
            if (!forecast.Favourable || !Delegation.RunByAi(n, Delegation.Budget)) return 0f;
            // Governments below the debt alert need cash in hand for the
            // full instalment, in addition to the term's projected surplus.
            var budget = fiscal.Value;
            float cover = (budget.Cash - LiquidReserve(c, n, budget)) /
                (n.Gdp * forecast.Required);
            if (pressure <= 1f && cover < 1.5f) return 0f;
            return pressure * 1.25f + Math.Clamp(cover - 1f, 0, 1) * .5f;
        }
        if (goal == Inflation) return forecast.Favourable ? pressure * 1.2f : pressure * .55f;
        if (!Delegation.RunByAi(n, Delegation.Construction)) return 0f;
        if (forecast.Favourable) return pressure * Math.Clamp(c.Defines.MandateJobsWeight, 0, 4);
        // Some recoveries come from existing employers. One observed monthly
        // improvement permits a risk, but it does not lower the eventual target.
        if (forecast.Required <= 0 || (forecast.Estimate <= 0 &&
            RegionalPolitics.RecentEmploymentGain(c, n) < forecast.Required * .25f)) return 0f;
        return pressure * .70f;
    }
}
