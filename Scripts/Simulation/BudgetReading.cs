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

    /// <summary>True when the rates now set would settle to another balance than the last weekly pass did.</summary>
    public bool PlannedDiffers => System.MathF.Abs(PlannedBalance - Balance) > Tolerance;

    /// <summary>How much of the meter the coloured fill takes: revenue's share of the larger side.</summary>
    public static float MeterFill(float revenue, float expenses) =>
        System.MathF.Max(0f, revenue) / System.MathF.Max(0.001f, System.MathF.Max(System.MathF.Max(0f, revenue), System.MathF.Max(0f, expenses)));

    /// <summary>Where the tick stands: spending's share of the larger side.</summary>
    public static float MeterMarker(float revenue, float expenses) =>
        System.MathF.Max(0f, expenses) / System.MathF.Max(0.001f, System.MathF.Max(System.MathF.Max(0f, revenue), System.MathF.Max(0f, expenses)));

    private BudgetReading(float revenue, float expenses, float balance, BudgetOutcome planned)
    {
        Revenue = revenue;
        Expenses = expenses;
        Balance = balance;
        PlannedBalance = planned.Balance;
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
            ? new BudgetReading(planned.Revenue, planned.Expenses, planned.Balance, planned)
            : new BudgetReading(nation.WeeklyBalance + nation.WeeklyExpenses, nation.WeeklyExpenses, nation.WeeklyBalance, planned);
    }
}
