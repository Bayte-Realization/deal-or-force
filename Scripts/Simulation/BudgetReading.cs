namespace DealOrForce.Simulation;

/// <summary>
/// The week's money as a window should read it: ONE settled figure, the one the treasury and the top
/// panel follow (<see cref="Nation.WeeklyBalance"/>, set by the weekly pass, macro-wave contraction
/// included), and the planned figure, what every budget line gives at today's rates.
///
/// The economy window used to add up only the lines the player sets (taxes and spending), leaving out
/// administration, policing, tariffs and the trade balance, and so showed +$503M a week beside a top
/// panel that said -$831M. Revenue is settled balance plus settled expenses, so the bar, the label and
/// the ribbon cannot disagree with the top panel; the planned figure is for the moment a slider has
/// moved and the next weekly pass has not yet settled it.
/// </summary>
/// <summary>
/// Authoritative itemized revenue/expense breakdown reconciled to <see cref="BudgetReading.Balance"/>
/// and <see cref="Nation.WeeklyBalance"/>. Returned by <see cref="BudgetReading.BreakdownOf"/>.
/// </summary>
public readonly record struct BudgetBreakdown(
    float Taxes,
    float Tariffs,
    float TradeSoe,
    float TotalRevenue,
    float Military,
    float Admin,
    float Policing,
    float Welfare,
    float Education,
    float Healthcare,
    float DebtService,
    float ForeignAidOther,
    float TotalExpenses,
    float NetBalance);

public readonly struct BudgetReading
{
    public readonly float Revenue;
    public readonly float Expenses;
    public readonly float Balance;
    public readonly float PlannedBalance;
    public readonly float PlannedRevenue;
    public readonly float PlannedExpenses;

    /// <summary>Money amounts are in billions: a half-million difference is rounding, not news.</summary>
    public const float Tolerance = 0.0005f;

    /// <summary>
    /// True when a rate was moved since the last weekly pass. GDP, market and debt drift between passes, so
    /// a fresh evaluation always differs a little from the settled week; only the rates' change is news.
    /// </summary>
    public bool PlannedDiffers => System.MathF.Abs(PlannedBalance - Balance) > Tolerance;

    /// <summary>How much of the meter the coloured fill takes: revenue's share of the larger side.</summary>
    public static float MeterFill(float revenue, float expenses) =>
        RelativeAmount(revenue, expenses);

    /// <summary>Where the tick stands: spending's share of the larger side.</summary>
    public static float MeterMarker(float revenue, float expenses) =>
        RelativeAmount(expenses, revenue);

    // Keep the shape of the meter at any scale, including small historical states.
    private static float RelativeAmount(float amount, float other) =>
        amount > 0f ? amount / System.MathF.Max(amount, other) : 0f;

    private BudgetReading(float revenue, float expenses, float balance, float plannedBalance, BudgetOutcome planned)
    {
        Revenue = revenue;
        Expenses = expenses;
        Balance = balance;
        PlannedBalance = plannedBalance;
        PlannedRevenue = planned.Revenue;
        PlannedExpenses = planned.Expenses;
    }

    public static BudgetReading Of(Nation nation, float weeklyOutput, bool atWar)
    {
        if (nation is null) return default;
        var planned = BudgetCore.Evaluate(nation, weeklyOutput, atWar);
        // Before the first weekly pass nothing has been settled: the plan is the only figure there is.
        var unsettled = nation.WeeklyBalance == 0f && nation.WeeklyExpenses == 0f && nation.WeeklyTaxIncome == 0f;
        return unsettled
            ? new BudgetReading(planned.Revenue, planned.Expenses, planned.Balance, planned.Balance, planned)
            : new BudgetReading(nation.WeeklyBalance + nation.WeeklyExpenses, nation.WeeklyExpenses, nation.WeeklyBalance,
                // The settled week plus what moving the rates since then changes; rates untouched, the plan is the week.
                !nation.SettledPlanKnown || nation.SettledRatesSignature == BudgetCore.RatesSignature(nation)
                    ? nation.WeeklyBalance
                    : nation.WeeklyBalance + planned.Balance - nation.SettledPlanBalance,
                planned);
    }

    /// <summary>
    /// Authoritative itemized Revenue &amp; Expense breakdown reconciled to <see cref="Of"/> (<see cref="Balance"/> == <see cref="Nation.WeeklyBalance"/>).
    /// Zero heap allocations.
    /// </summary>
    public static BudgetBreakdown BreakdownOf(Nation nation, float weeklyOutput, bool atWar) =>
        nation is null ? default : BudgetCore.ComputeBreakdown(nation, weeklyOutput, atWar, Of(nation, weeklyOutput, atWar));
}
