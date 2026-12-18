using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    // opt-in through ServicePoolEnabled. The reference is the share of residents
    // of working age implicit in the era norms, not a second draft percentage.
    public float ServiceReferenceWorkingShare { get; set; } = .62f;
    public float ServiceFitShare { get; set; } = .35f;
    public float ServiceLocalLevyWorkingLimit { get; set; } = .05f;
}

public readonly record struct ServiceLimits(long WorkingAge, long Eligible, float CeilingShare, float IntakeFactor);

/// <summary>Demographic and institutional limits only. No military scan, RNG, change to a
/// population group, issue of recruits or assumption about a country's wars.</summary>
public static class ServiceEligibility
{
    // The scenario may replace the default law. Look up the slot, not a fixed law ID.
    private static readonly PoliticalPolicy ServiceSlot = new() { Category = "Military service" };

    internal static PoliticalPolicy Policy(Nation n) =>
        n is { LawsActive: true } ? PoliticalPolicies.Effective(n, ServiceSlot) : null;

    // NationalModifiers/PoliticalPolicies normally initialise this cache already.
    // A modded day-zero market can be the first consumer, before any worker runs.
    internal static void PrepareMarket(Campaign c)
    {
        if (!ServicePool.Enabled(c)) return;
        _ = PoliticalPolicyCatalog.Baseline(ServiceSlot);
        ServicePool.PrepareEconomy(c);
    }

    private static float Unit(float value, float fallback) =>
        float.IsFinite(value) ? Math.Clamp(value, 0f, 1f) : fallback;

    private static long Part(long total, double fraction) =>
        total <= 0 || !(fraction > 0) ? 0 : fraction >= 1 ? total : (long)(total * fraction);

    private static float WorkingShare(Campaign c, Nation n) =>
        c.Defines.DemographyAgeStructureEnabled ? Unit(n.WorkingShare, .62f) : .62f;

    internal static long FitPopulation(Campaign c, long workingAge) =>
        Part(workingAge, Unit(c.Defines.ServiceFitShare, .35f));

    // The year selects a row (or an interpolation) in the existing norm table.
    // The actual campaign gate and its eased transition determine when that row
    // applies. A delayed industrial revolution must not grant a 1914 levy by date.
    private static float Norm(Campaign c, int anchor) =>
        Unit((c.EraNorms.Active
            ? c.EraNorms.EvaluateCurrent(anchor, c.ElapsedDays)
            : EraNormsState.EvaluateAtYear(anchor)).ConscriptPopCap, 0f);

    internal static float EraShare(Campaign c)
    {
        if (c.HistoricalEra is not { } era)
            return c.EraNorms.Active ? Norm(c, c.Date.Year) : EraNormsSnapshot.Neutral2024.ConscriptPopCap;
        ReadOnlySpan<int> anchors = [1619, 1685, 1790, 1854, 1885, 1914, 1946, 1986, 2000, 2024];
        // The separate, non-continuous late modern ladder has only the last three gates.
        int index = era.Clock.Index + (era.Continuous ? 0 : 7);
        if ((uint)index >= (uint)anchors.Length) return EraNormsSnapshot.Neutral2024.ConscriptPopCap;
        float current = Norm(c, anchors[index]);
        if (index == 0 || era.Clock.EnteredDay < 0 || era.Transition >= 1f) return current;
        float previous = Norm(c, anchors[index - 1]);
        return previous + (current - previous) * era.Transition;
    }

    public static ServiceLimits Evaluate(Campaign c, Nation n)
    {
        if (c is null || n is null || !ServicePool.Enabled(c) || n.Population <= 0) return default;
        var d = c.Defines;
        long working = Part(n.Population, WorkingShare(c, n));
        long fit = FitPopulation(c, working);
        float reference = Math.Max(.05f, Unit(d.ServiceReferenceWorkingShare, .62f));
        var law = Policy(n);
        float coverage = law?.ServiceCoverage ?? 1f;
        long eligible = Math.Min(fit, Part(working, EraShare(c) * (double)coverage / reference));

        // A small community can authorise one local muster under an expanded
        // service law. This opens headroom only. The order must still find actual
        // reserves, cash, a depot and a valid site, exactly as for any other unit.
        if (eligible < HistoricalLevy.People && fit >= HistoricalLevy.People &&
            law is { ServiceCoverage: > 1f } && n.Movement is null && n.Population <= 150_000 &&
            Part(working, Unit(d.ServiceLocalLevyWorkingLimit, .05f)) >= HistoricalLevy.People &&
            HistoricalLevy.Window(c))
            eligible = HistoricalLevy.People;

        float share = (float)((double)eligible / n.Population);
        float intake = eligible == 0 ? 0f :
            (float)(working / (double)n.Population / reference * (law?.ServiceIntake ?? 1f));
        return new ServiceLimits(working, eligible, share, intake);
    }

    /// <summary>Additional civilian labour withheld, as a fraction of the working-age
    /// cohort. A reserve is employed normally until it actually enters training or service.
    /// Credit the service law's existing output reduction before pricing the same absences.</summary>
    internal static float AbsenceShare(Campaign c, Nation n, long unavailable)
    {
        if (unavailable <= 0 || n.Population <= 0 || !ServicePool.Enabled(c)) return 0f;
        long working = Part(n.Population, WorkingShare(c, n));
        if (working == 0) return 0f;
        float away = (float)(Math.Min(working, unavailable) / (double)working);
        float included = Math.Clamp(-(Policy(n)?.Modifiers.GetValueOrDefault("output") ?? 0f), 0f, 1f);
        return away <= included ? 0f : Math.Clamp((away - included) / (1f - included), 0f, 1f);
    }

    // Only the market pass reads the precomputed, context-local military snapshot.
    // Household employment and capital calibration retain their own denominators.
    // The standing shortage is transmitted once via the saved EmployedShare.
    internal static float CivilianStaffing(Campaign c, Nation n, List<ScenarioState> states,
        float jobs, float workers)
    {
        if (jobs <= .001f || workers <= 0f || !ServicePool.Enabled(c))
            return MarketSystem.StaffingShare(jobs, workers);
        float absent = AbsenceShare(c, n, ServicePool.UnavailableWorkers(c, n));
        return MarketSystem.StaffingShare(jobs, CivilianWorkers(n, states, workers, absent));
    }

    internal static float CivilianWorkers(Nation n, List<ScenarioState> states, float workers, float absent)
    {
        if (absent <= 0f) return workers;
        // FillEconomyOf appends foreign administrations after owned regions.
        // Never charge an occupier's conscription against its foreign workforce.
        float domestic = workers;
        for (int i = states.Count - 1; i >= 0 && states[i].NationMapIndex != n.MapIndex; --i)
            domestic -= MarketSystem.WorkersAvailable(states[i]);
        return workers - Math.Max(0f, domestic) * absent;
    }
}
