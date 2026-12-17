using System;
using System.Linq;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

/// <summary>Observe regular daily ticks, with no free money, forced rolls or player orders.</summary>
internal static class ColonisationReport
{
    [SimBenchReport("--colonies-trace", SimBenchPhase.AfterMap,
        Description = "Report reachable unclaimed land, prices, AI reserves, starts and completed colonies")]
    public static int Run(SimBenchContext ctx)
    {
        var c = ctx.Campaign;
        if (!ctx.Mapped) throw new InvalidOperationException("Colonisation requires a map.");
        c.IsPaused = false;
        Console.WriteLine($"COLONIES scenario={c.ScenarioId} seed={c.Seed} days={ctx.Days} " +
            $"enabled={MechanicFeatures.SystemEnabled(c, nameof(ColonisationCore))} chance={ColonisationCore.AiMonthlyChance(c):G5} reserve={c.Defines.AiColonisationTreasuryMultiple}");
        Census(c);
        SimProfiler.Reset();
        double last = 0, peak = 0;
        long bytes = 0;
        int peakDay = 0;
        var before = c.States.Where(s => s.ColonistMapIndex != 0)
            .ToDictionary(s => s, s => c.ProvinceMap.ProvincesOfState(s.MapIndex).ToArray());
        int starts = 0, founded = 0;
        for (int day = 1; day <= ctx.Days; day++)
        {
            int previous = c.ElapsedDays;
            c.TickDay();
            if (c.ElapsedDays != previous + 1 || !string.IsNullOrEmpty(c.SimulationFault))
                throw new InvalidOperationException($"Colonisation trace stopped on day {previous}: {c.SimulationFault}");
            if (SimProfiler.All.FirstOrDefault(s => s.Name == "colonisation") is { } sample)
            {
                var elapsed = sample.TotalMilliseconds - last;
                if (elapsed > peak) { peak = elapsed; peakDay = c.ElapsedDays; }
                last = sample.TotalMilliseconds;
                bytes = sample.AllocatedBytes;
            }
            // A newly settled part of a region can be absorbed into the parent
            // later in this very tick. Follow the actual site until the day ends.
            foreach (var (site, provinces) in before.ToArray())
            {
                bool merged = !c.States.Contains(site);
                if (!merged && site.ColonistMapIndex != 0) continue;
                before.Remove(site);
                if (site.ColonisedDay != c.ElapsedDays) continue;
                founded++;
                int kept = provinces.Count(p => c.ProvinceMap.ProvinceToNation[p] == site.NationMapIndex);
                Console.WriteLine($"COLONY_FOUNDED day={c.ElapsedDays} tag={site.NationId} state={site.Id} " +
                    $"retained={kept}/{provinces.Length} merged={merged} population={site.Population}");
            }
            foreach (var s in c.States)
            {
                if (s.ColonistMapIndex == 0 || before.ContainsKey(s)) continue;
                before.Add(s, c.ProvinceMap.ProvincesOfState(s.MapIndex).ToArray());
                var n = ColonisationCore.Colonist(c, s);
                starts++;
                Console.WriteLine($"COLONY_START day={c.ElapsedDays} tag={n.Tag} state={s.Id} " +
                    $"price={ColonisationCore.CostFor(c, n, s):F6} cashLeft={n.Treasury:F5} days={ColonisationCore.DaysFor(c, n, s)}");
            }
            if (day == 30 || day % 365 == 0 || day == ctx.Days) Census(c);
        }
        Console.WriteLine($"COLONIES_END day={c.ElapsedDays} starts={starts} founded={founded} settling={before.Count}");
        Console.WriteLine($"COLONIES_PERF meanMs={last / Math.Max(1, ctx.Days):F4} peakMs={peak:F4} peakDay={peakDay} bytes={bytes}");
        return 0;
    }

    private static void Census(Campaign c)
    {
        var land = c.States.Where(ColonisationCore.IsUnclaimed).ToArray();
        var open = land.Where(s => s.ColonistMapIndex == 0 &&
            (c.Defines.AiColonisesTreatyLand || string.IsNullOrEmpty(s.Treaty))).ToArray();
        int reachable = 0, affordable = 0, ready = 0;
        var nations = c.Nations.Where(n => !n.IsHuman && n.Population > 0 && c.HasOwnedLand(n))
            .OrderByDescending(n => n.Treasury).ToArray();
        foreach (var n in nations)
        {
            float price = float.PositiveInfinity;
            foreach (var s in open)
            {
                var cost = ColonisationCore.CostFor(c, n, s);
                if (cost < price && ColonisationCore.Reaches(c, n, s)) price = cost;
            }
            if (float.IsFinite(price)) reachable++;
            if (price <= n.Treasury) affordable++;
            if (price * c.Defines.AiColonisationTreasuryMultiple <= n.Treasury &&
                ColonisationCore.Settling(c, n) < c.Defines.MaxColoniesAtOnce &&
                !Warfare.OpenWars(c).Any(w => !w.Ended && w.Involves(n.Id))) ready++;
            if (n == nations[0] || n.Tag is "ENG" or "ESP" or "PRT" or "FRA" or "NED" or "GBR")
                Console.WriteLine($"COLONY_BUDGET tag={n.Tag} cash={n.Treasury:F5} " +
                    $"incomeWeek={ConstructionQueue.WeeklyIncome(c, n):F5} cheapest={price:F6}");
        }
        Console.WriteLine($"COLONY_CENSUS day={c.ElapsedDays} unclaimed={land.Length} open={open.Length} " +
            $"regions={open.Count(s => ColonisationCore.Provinces(c, s) > 0)} nations={nations.Length} " +
            $"reachable={reachable} affordable={affordable} readyBeforeRoll={ready}");
    }
}
