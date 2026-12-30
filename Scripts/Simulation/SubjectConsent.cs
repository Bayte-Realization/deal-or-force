using System;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    // Save-compatible opt-in for other bookmarks. Historical campaigns use the model by default.
    public bool SubjectLocalConsent { get; set; }
    public float SubjectLocalWeight { get; set; } = .28f;
    public float SubjectCompactSubsidy { get; set; } = .008f;
}

internal static class SubjectConsent
{
    public static bool Active(Campaign c) => c is not null &&
        (c.HistoricalEra is { Continuous: true } || c.Defines.SubjectLocalConsent);

    // Independent of the wealth or size of the senior partner. A larger state
    // can provide more help, but trust cannot be bought with population.
    public static float Local(Campaign c, Nation senior, Nation local)
    {
        float opinion = CampaignDiplomacy.Peek(c, local.Id, senior.Id)?.Opinion ?? 0;
        float fiscal = local.SubjectTributeHolidayUntilDay > c.ElapsedDays ? .12f : 0f;
        float pressure = local.SubjectIntegrating ? .12f : 0f;
        float distress = local.DebtCondition >= DebtCondition.Default ? .12f : 0f;
        return M.Clamp01(.38f + .38f * M.Clamp01(local.Stability) +
            .13f * M.Clamp01(local.StandardOfLiving) + Math.Clamp(opinion, -100f, 100f) * .0025f +
            fiscal - pressure - distress);
    }

    public static bool Ready(Campaign c, Nation senior, Nation local)
    {
        if (SubjectPolitics.Reviewed(c)) return SubjectPolitics.Ready(c, senior, local);
        if (!Active(c)) return true;
        if (SubjectInteractions.PlayedSubject(c, local) ||
            c.ElapsedDays - local.SubjectSinceDay < (SubjectCatalog.Of(local.SubjectType)?.GraceDays ?? 0)) return false;
        return Local(c, senior, local) < .48f || local.SubjectIntegrating ||
            local.SubjectLibertyModifier >= .15f || local.SubjectForeignBackers.Count != 0 ||
            local.LibertyDesire >= .98f;
    }

    public static float Adjust(Campaign c, Nation senior, Nation local, float want)
    {
        float consent = Local(c, senior, local);
        // Existing pressure (war, size, debt) matters less where the bargain works.
        float pressure = want * (1f - .40f * consent);
        return pressure + (.5f - consent) * Math.Clamp(c.Defines.SubjectLocalWeight, 0f, .6f);
    }

    public static float WeeklyRisk(Campaign c, Nation senior, Nation local)
    {
        float threshold = c.Defines.SubjectRebellionThreshold;
        if (local.LibertyDesire < MathF.Max(c.Defines.SubjectSabotageThreshold, threshold) ||
            SubjectPolitics.Settling(c, senior, local, 181) || !Ready(c, senior, local)) return 0f;
        float excess = M.Clamp01((local.LibertyDesire - threshold) / Math.Max(.01f, 1f - threshold));
        return (.012f + .08f * excess + (local.SubjectConspiring ? .018f : 0f)) *
            (1f - Local(c, senior, local));
    }
}
