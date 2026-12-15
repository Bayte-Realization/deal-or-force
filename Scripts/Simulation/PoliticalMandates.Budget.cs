using System;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    public float MandateRepaymentShare { get; set; } = .45f;
    public float MandateSurplusShare { get; set; } = .65f;
    public float MandateDebtCushion { get; set; } = .0015f;
    public float MandateJobsWeight { get; set; } = 1.5f;
}

public static partial class PoliticalMandates
{
    // An outstanding commitment changes which ordinary action the cabinet favours.
    // No target can alter prices, employment or the balance sheet directly.
    private static bool Pursuing(Campaign c, Nation n, string goal, out PoliticalMandate mandate)
    {
        mandate = PoliticalCareers.Mandate(c, n);
        return mandate is { Active: true } && mandate.Goal == goal && Enabled(c) &&
            mandate.PersonId == PoliticalCareers.Incumbent(c, n) &&
            PartyPolitics.RulingOf(n)?.Id == mandate.PartyId && c.ElapsedDays <= mandate.DueDay;
    }

    internal static bool AvoidConsumptionTax(Campaign c, Nation n) =>
        Pursuing(c, n, Inflation, out var m) && n.Inflation > m.Target;

    internal static float EmploymentPriority(Campaign c, Nation n) =>
        Pursuing(c, n, Jobs, out var m) && m.LastValue > m.Target ? Math.Clamp(c.Defines.MandateJobsWeight, 0, 4) : 0f;

    internal static bool ProtectBalance(Campaign c, Nation n) =>
        AvoidConsumptionTax(c, n) || (Pursuing(c, n, Debt, out var m) &&
            CountryConditions.DebtRatio(n) > m.Target && n.DebtCondition == DebtCondition.Current);

    internal static void PayDownDebt(Campaign c, Nation n, AiFiscalAssessment fiscal, bool standingOrder = false)
    {
        if (!Pursuing(c, n, Debt, out var m) || !CanService(c, n, fiscal)) return;
        // An imported rule has its own schedule. The regular AI budget tick
        // must not issue an additional payment in the same period.
        if (standingOrder != (m.Audit is { SourceId: >= 0 } && ShareExamples(c))) return;
        // A budget order may have changed the balance since the previous read.
        // Never repay money that ManageLiquidity would have to borrow back.
        var live = AiFiscalPolicy.Assess(c, n, c.Defines.AiTreasuryFloor);
        if (!CanService(c, n, live)) return;
        float reserve = MathF.Max(fiscal.Reserve, LiquidReserve(c, n, live));
        float free = MathF.Min(fiscal.Cash, live.Cash) - reserve;
        float weeks = Math.Min(5, Math.Max(0, m.DueDay - c.ElapsedDays + 6) / 7);
        free -= weeks * MathF.Max(0, -live.WeeklyBalance);
        // Aim slightly below the promised ratio so that a small fall in output
        // between the final reviews does not undo a fully funded repayment.
        float cushion = Math.Clamp(c.Defines.MandateDebtCushion, 0, MathF.Max(0f, m.Baseline - m.Target));
        float gap = n.PublicDebt - n.Gdp * MathF.Max(0f, m.Target - cushion);
        float amount = MathF.Min(gap, free * M.Clamp01(c.Defines.MandateRepaymentShare));
        if (standingOrder) amount = MathF.Min(amount, n.Gdp * m.Audit.Limit);
        if (amount > 0 && float.IsFinite(amount))
            new ManageDebtCommand { IssuerId = n.Id, Action = "repay", Amount = amount }.Apply(c);
    }
}
