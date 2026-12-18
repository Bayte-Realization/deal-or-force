using System;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    // Opt in per scenario. Existing campaigns lacking these fields keep their former rules.
    public bool HistoricalAgeStructure { get; set; }
    public float HistoricalMortalityAnnual { get; set; }
}

internal static class HistoricalPopulation
{
    internal static bool Active(Campaign c) => c?.HistoricalEra is { Continuous: true }
        && c.Defines.DemographyAgeStructureEnabled && c.Defines.HistoricalAgeStructure && !DemographyRulesHook.IsCustomInstalled;

    // Relative exposure before the existing health, food, age and war adjustments.
    // Interpolate on the live era clock so a transition never resets population.
    internal static float ExcessMortality(Campaign c)
    {
        if (!Active(c)) return 0f;
        var rate = c.Defines.HistoricalMortalityAnnual;
        if (!(rate > 0f) || !float.IsFinite(rate)) return 0f;
        var era = c.HistoricalEra;
        ReadOnlySpan<float> exposure = [1f, .95f, .80f, .20f, .10f, .04f, 0f, 0f, 0f, 0f];
        int i = era.Clock.Index;
        if ((uint)i >= (uint)exposure.Length) return 0f;
        var previous = exposure[Math.Max(0, i - 1)];
        return Math.Min(.08f, rate) * (previous + (exposure[i] - previous) * era.Transition);
    }

    // Population already includes this review's vital balance. Convert the previous
    // shares to the new denominator, then assign deaths once using relative risks.
    // These are tuning parameters for this scenario model, not historical estimates.
    internal static void StepCohorts(
        float population, long reviewBirths, long reviewDeaths,
        float youngShare, float oldShare,
        float maturationAnnual, float ageingAnnual, float mortalityOldWeight, float interval,
        out float nextYoungShare, out float nextOldShare, out float nextWorkingShare)
    {
        float pop = Math.Max(1f, population);
        float born = Math.Clamp((float)reviewBirths / pop, 0f, .2f);
        float died = Math.Clamp((float)reviewDeaths / pop, 0f, .2f);
        float working = DemographyRulesHook.ManagedWorkingShare(youngShare, oldShare);
        float before = (1f - born) + died;
        float matured = youngShare * maturationAnnual * interval;
        float aged = working * ageingAnnual * interval;
        float youngRisk = youngShare * 2.5f;
        float oldRisk = oldShare * Math.Max(0f, mortalityOldWeight) * 10f;
        float risk = youngRisk + working + oldRisk;
        float youngDeaths = died * youngRisk / risk;
        float oldDeaths = died * oldRisk / risk;
        nextYoungShare = Math.Clamp((youngShare - matured) * before + born - youngDeaths, .05f, .62f);
        nextOldShare = Math.Clamp((oldShare + aged) * before - oldDeaths, .02f, Math.Min(.45f, .95f - nextYoungShare));
        nextWorkingShare = DemographyRulesHook.ManagedWorkingShare(nextYoungShare, nextOldShare);
    }
}
