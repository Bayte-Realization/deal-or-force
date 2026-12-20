using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

internal static class FactoryMarketReport
{
    [SimBenchReport("--factory-market", SimBenchPhase.PostOpening, Order = 9378,
        Description = "Measure commissioned and queued plants and global supply. Options --factory-kind ID --factory-every DAYS")]
    public static int Run(SimBenchContext ctx)
    {
        var kindId = ctx.Arg("--factory-kind") ?? "SemiconductorFab";
        int every = ctx.IntArg("--factory-every", 365);
        if (every <= 0 || !BuildingCatalog.TryParse(kindId, out var kind))
        {
            Console.Error.WriteLine("Choose a registered building and a positive sampling interval.");
            return 2;
        }

        var c = ctx.Campaign;
        var made = new List<Commodity>();
        var used = new List<Commodity>();
        ProductionChains.RolesOf(kind, made, used);
        c.IsPaused = false;
        int failed = 0;
        for (int step = 0; step <= ctx.Days; step++)
        {
            if (step > 0 && !SimulationReportProgress.TickDay(c, out var problem))
            {
                Console.Error.WriteLine(problem);
                return 2;
            }
            if (step != ctx.Days && step % every != 0) continue;

            var queued = c.Construction.Where(p => p.Building == kind).ToArray();
            var investors = queued.Select(p => p.NationId).Distinct().ToArray();
            int first = investors.Count(id => c.NationById(id) is { } n &&
                !c.StatesOf(n).Any(s => s.Buildings.GetValueOrDefault(kind) > 0));
            int sites = c.States.Sum(s => s.Buildings.GetValueOrDefault(kind));
            Console.WriteLine($"FACTORIES day={c.ElapsedDays} seed={c.Seed} kind={kindId} built={sites} " +
                $"queued={queued.Length} countries={investors.Length} first={first} active_wars={c.ActiveWars.Count}");
            foreach (var good in made.Concat(used).Distinct().OrderBy(g => g))
            {
                double supply = 0, output = 0, demand = 0, paid = 0, served = 0;
                int shortOf = 0;
                foreach (var n in c.Nations)
                {
                    if (!n.Market.TryGetValue(good, out var q)) continue;
                    supply += q.Production;
                    output += q.Made;
                    demand += q.Demand;
                    paid += (double)q.Price * q.Demand;
                    served += (double)q.Satisfaction * q.Demand;
                    if (q.Demand > .01f && q.IsShortage) shortOf++;
                }
                var basePrice = CommodityCatalog.Get(good).BasePrice;
                double price = demand > 0 && basePrice > 0 ? paid / demand / basePrice : 0;
                Console.WriteLine($"FACTORY_GOOD day={c.ElapsedDays} id={CommodityCatalog.IdOf(good)} " +
                    $"made={output:R} supply={supply:R} demand={demand:R} ratio={(demand > 0 ? supply / demand : 0):R} " +
                    $"price={price:R} satisfaction={(demand > 0 ? served / demand : 0):R} short={shortOf}");
            }
            var issue = BenchChecks.TheWorldMakesWhatItNeeds(c);
            if (issue.Length == 0) Console.WriteLine($"FACTORY_CHECK day={c.ElapsedDays} [ ok ]");
            else
            {
                Console.WriteLine($"FACTORY_CHECK day={c.ElapsedDays} [FAIL] {issue}");
                failed++;
            }
        }
        Console.WriteLine($"FACTORY_END day={c.ElapsedDays} failed_samples={failed}");
        return failed == 0 ? 0 : 1;
    }
}
