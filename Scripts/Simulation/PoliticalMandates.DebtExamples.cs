using System;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    public bool DebtExamplesEnabled { get; set; } = true;
    public int DebtExampleLifetimeDays { get; set; } = 730;
    public int DebtExamplePeriodDays { get; set; } = 28;
    public float DebtExampleMinPaidShare { get; set; } = .5f;
    public float DebtExampleMaxPayment { get; set; } = .025f;
}

// One live audit and one public example per country. No references to other
// campaign objects. Changing government cannot rewrite a neighbour's agreement.
public sealed class DebtAudit
{
    public float OpeningPrincipal, OpeningGdp, Paid, Largest, Limit;
    public int SourceId = -1, SourceDay = -1, LastOrderDay = -1, Period;
}

public sealed class DebtExample
{
    public int PublishedDay, Adopted;
    public float Before, After, LargestShare;
}

public static partial class PoliticalMandates
{
    private static bool ShareExamples(Campaign c) => Enabled(c) && c.Defines.DebtExamplesEnabled &&
        c.Date.Year >= 1986 && c.FeatureEnabled("public_debt");

    private static int OrderPeriod(Campaign c) =>
        Math.Clamp(c.Defines.DebtExamplePeriodDays, Interval(c), 180);

    private static float PaymentLimit(Campaign c, DebtExample example) =>
        MathF.Min(example.LargestShare, M.Clamp01(c.Defines.DebtExampleMaxPayment));

    internal static void RecordRepayment(Campaign c, Nation n, float paid)
    {
        if (!(paid > 0) || !float.IsFinite(paid) || !Pursuing(c, n, Debt, out var mandate) ||
            mandate.Audit is not { } audit) return;
        audit.Paid += paid;
        audit.Largest = MathF.Max(audit.Largest, paid);
    }

    private static void PublishExample(Campaign c, Nation n, PoliticalMandate m)
    {
        if (!ShareExamples(c) || m.Goal != Debt || m.Audit is not { } audit ||
            n.DebtCondition != DebtCondition.Current || n.DebtArrears > 0 || n.PaymentArrears > 0 ||
            !(audit.OpeningGdp > 0 && audit.Largest > 0) || !float.IsFinite(n.PublicDebt)) return;
        var required = (m.Baseline - m.Target) * audit.OpeningGdp * M.Clamp01(c.Defines.DebtExampleMinPaidShare);
        var net = audit.OpeningPrincipal - n.PublicDebt;
        if (!(net > 0 && net >= required && audit.Paid >= required)) return;
        m.Example = new DebtExample { PublishedDay = c.ElapsedDays, Before = m.Baseline,
            After = m.LastValue, LargestShare = MathF.Min(1, audit.Largest / audit.OpeningGdp) };
    }

    private static DebtExample PublicExample(Campaign c, Nation n)
    {
        if (n is not { Population: > 0, Movement: null } || c.IsRetired(n) ||
            PoliticalCareers.Mandate(c, n)?.Example is not { } example) return null;
        int age = c.ElapsedDays - example.PublishedDay;
        return age >= 0 && age <= Math.Clamp(c.Defines.DebtExampleLifetimeDays, 1, 3650) ? example : null;
    }

    // One deterministic candidate. Scope the search to actual local contacts,
    // use Peek (no creation of diplomatic records), and never depend on set order.
    internal static Nation ReferenceCabinet(Campaign c, Nation n, float ratio)
    {
        if (!ShareExamples(c) || !float.IsFinite(ratio)) return null;
        Nation best = null;
        float distance = float.PositiveInfinity;
        foreach (var mapIndex in CampaignDiplomacy.Neighbours(c, n.MapIndex))
        {
            var other = c.NationByMapIndex(mapIndex);
            if (other == n || PublicExample(c, other) is not { } record || !(PaymentLimit(c, record) > 0)) continue;
            var relation = CampaignDiplomacy.Peek(c, n.Id, other.Id);
            if (relation is { Stance: DiplomaticStance.AtWar or DiplomaticStance.Rival } ||
                relation?.EmbargoBy(n.Id) == true || relation?.EmbargoBy(other.Id) == true) continue;
            var difference = MathF.Abs(ratio - record.Before);
            if (difference < distance || difference == distance && (best is null || other.Id < best.Id))
            {
                best = other;
                distance = difference;
            }
        }
        return best;
    }

    private static bool CanImport(Campaign c, Nation n, DebtExample record, float target, AiFiscalAssessment fiscal)
    {
        if (!CanService(c, n, fiscal) || fiscal.Cash <= LiquidReserve(c, n, fiscal)) return false;
        int days = Math.Max(0, Deadline(c, n) - Interval(c) - c.ElapsedDays);
        var forecast = DebtForecast(c, n, target, days / 7, fiscal);
        int period = OrderPeriod(c);
        int spacing = (period + Interval(c) - 1) / Interval(c) * Interval(c);
        // A conservative bound. Do not rely on a payment after the first final check.
        return forecast.Favourable && (1 + days / spacing) * PaymentLimit(c, record) >= forecast.Required;
    }

    private static void RunStandingOrder(Campaign c, Nation n, PoliticalMandate m)
    {
        if (m.Audit is not { SourceId: >= 0 } a || !ShareExamples(c) || c.ElapsedDays >= m.DueDay ||
            a.LastOrderDay >= 0 && c.ElapsedDays - a.LastOrderDay < a.Period) return;
        a.LastOrderDay = c.ElapsedDays;
        var fiscal = AiFiscalPolicy.Assess(c, n, c.Defines.AiTreasuryFloor);
        PayDownDebt(c, n, fiscal, standingOrder: true);
    }
}
