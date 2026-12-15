using System;
using System.Collections.Generic;
using RegionFigures = DealOrForce.Simulation.HistoryDataLoader.RegionFigures;

namespace DealOrForce.Simulation;

internal static class HistoricalSettlement
{
    // Only the inherited counts are weights. A scenario's own regional figures
    // are exact and come out of the national total before distributing the rest.
    // Divide only after multiplying. A rounded 1/3 can otherwise move a
    // resident even when the remaining count is exactly divisible by three.
    internal static void Apply(Campaign campaign, Dictionary<int, RegionFigures> stated)
    {
        foreach (var nation in campaign.Nations)
        {
            if (!nation.StatedFigures.Contains("population")) continue;
            var regions = campaign.StatesOf(nation);
            long weights = 0, reserved = 0;
            foreach (var state in regions)
            {
                if (!stated.TryGetValue(state.MapIndex, out var f) || f.Population is not { } count) continue;
                if (f.IsWeight) weights = checked(weights + count);
                else reserved = checked(reserved + count);
            }
            if (weights == 0) continue;
            var remaining = Math.Max(0L, nation.Population - reserved);
            long cumulative = 0, assigned = 0;
            foreach (var state in regions)
            {
                if (!stated.TryGetValue(state.MapIndex, out var f) || !f.IsWeight) continue;
                cumulative += f.Population.GetValueOrDefault();
                var through = (long)((Int128)remaining * cumulative / weights);
                f.Population = through - assigned;
                f.IsWeight = false;
                assigned = through;
            }
            if (nation.StatedFigures.Contains("urbanisation"))
                ScaleInheritedTowns(regions, stated, nation.Urbanisation);
        }
    }

    // Keep the relative density of the inherited towns. Scale the urban share
    // down, or the rural share down, to reach the country's historical average.
    private static void ScaleInheritedTowns(ScenarioState[] regions, Dictionary<int, RegionFigures> stated, float target)
    {
        double adjustable = 0, urban = 0, fixedUrban = 0, people = 0;
        foreach (var state in regions)
        {
            if (!stated.TryGetValue(state.MapIndex, out var f) ||
                f.Population is not { } count || f.Urbanisation is not { } share) continue;
            people += count;
            if (!f.InheritedUrbanShare) fixedUrban += count * (double)share;
            else
            {
                adjustable += count;
                urban += count * (double)share;
            }
        }
        if (adjustable == 0) return;
        var goal = Math.Clamp(people * target - fixedUrban, 0, adjustable);
        if (goal == urban) return;
        foreach (var state in regions)
        {
            if (!stated.TryGetValue(state.MapIndex, out var f) || !f.InheritedUrbanShare ||
                f.Urbanisation is not { } share) continue;
            f.Urbanisation = (float)(goal < urban ? share * (goal / urban)
                : 1 - (1 - (double)share) * ((adjustable - goal) / (adjustable - urban)));
        }
    }
}
