using System;

namespace DealOrForce.Simulation;

// A country's estates assess what the ruler actually funds. These are levels
// of consent, not shares of a vote. Reading the panel never casts a vote.
internal readonly record struct EstateCouncil(float Landholders, float Clergy, float Towns)
{
    internal static bool Active(Campaign c) => c?.HistoricalEra is
        { Continuous: true, Id: "confessional" or "absolutism" } && c.FeatureEnabled("politics");

    internal static bool PreIndustrial(Campaign c) => c?.HistoricalEra is
        { Continuous: true, Id: "confessional" or "absolutism" or "revolutions" };
    internal static bool BeforeMassPolitics(Campaign c) => PreIndustrial(c) ||
        c?.HistoricalEra is { Continuous: true, Id: "industrial" or "imperialism" };

    internal static string Title(Campaign c) => Active(c) ? "court.title" : "careers.title";

    internal static EstateCouncil Read(Nation n) =>
        Assess(n, n.TaxRate, n.WelfareSpending, n.EducationSpending);

    // Price and arrears are held constant in the budget preview. A draft can
    // change the estates' verdict, never the treasury or the campaign.
    internal static EstateCouncil Preview(Nation n, BudgetLine line, float rate)
    {
        rate = Math.Clamp(rate, line.Minimum, line.Maximum);
        return Assess(n,
            line.Store == BudgetStore.TaxRate ? rate : n.TaxRate,
            line.Store == BudgetStore.WelfareSpending ? rate : n.WelfareSpending,
            line.Store == BudgetStore.EducationSpending ? rate : n.EducationSpending);
    }

    private static EstateCouncil Assess(Nation n, float taxRate, float welfare, float education)
    {
        float arrears = M.Clamp01((n.PaymentArrears + n.DebtArrears) / MathF.Max(1e-8f, n.Gdp / 52f));
        float tax = M.Clamp01((taxRate - .10f) / .26f);
        float relief = M.Clamp01(welfare / .065f);
        float schools = M.Clamp01(education / .05f);
        return new(
            M.Clamp01(.88f - .35f * tax - .42f * arrears - .20f * (1f - n.WarSupport)),
            M.Clamp01(.26f + (.44f * relief + .25f * schools) * (1f - .7f * arrears)),
            M.Clamp01(.95f - .55f * tax - .35f * M.Clamp01(n.Inflation / .30f) - .16f * arrears));
    }

    // One estate cannot secure cooperation by itself. A compact works best
    // when the towns can pay and the other estates can fulfil their duties.
    internal float Majority => MathF.Max(MathF.Min(Landholders, Clergy),
        MathF.Min(Towns, MathF.Max(Landholders, Clergy)));
    internal float Effect(Campaign c) => (Majority - .5f) * 2f * Math.Clamp(c.Defines.EstateConsentWeight, 0f, .20f);

    internal static float Approach(Campaign c, Nation n, float target)
    {
        var rate = M.Clamp01(StabilityCore.Weights.Approach);
        if (target >= n.Stability) return rate;
        // Historical bookmarks retain their slower, moddable rate. After mass
        // politics starts, a downturn likewise leaves time to respond.
        return rate * (BeforeMassPolitics(c)
            ? Math.Clamp(c.Defines.HistoricalStabilityLossRate, .1f, 1f)
            : M.Clamp01(StabilityCore.Weights.DeclineRate));
    }

    internal static float Governance(Campaign c, float value)
    {
        float decay = M.Clamp01(StabilityCore.Weights.GovernanceDecay);
        if (value < 0f)
        {
            // Fade only the extra recovery of an earlier era. A bookmark
            // opening directly in total_war already has a completed transition.
            if (BeforeMassPolitics(c))
                decay = MathF.Max(decay, M.Clamp01(c.Defines.HistoricalGrievanceDecay));
            else if (c?.HistoricalEra is { Continuous: true, Id: "total_war", Transition: < 1f } era)
            {
                var previous = MathF.Max(decay, M.Clamp01(c.Defines.HistoricalGrievanceDecay));
                decay = M.Lerp(previous, decay, era.Transition);
            }
        }
        return value - value * decay;
    }

    internal static float Floor(Campaign c) => StabilityCore.Weights.Floor;
}

public sealed partial class Defines
{
    public float EstateConsentWeight { get; set; } = .10f;
    public float HistoricalStabilityLossRate { get; set; } = .50f;
    public float HistoricalGrievanceDecay { get; set; } = .045f;
    public float HistoricalReviewCostCap { get; set; } = .0025f;
}
