using System;
using System.Diagnostics;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

/// <summary>
/// <c>SimBench &lt;days&gt; &lt;seed&gt; [--scenario &lt;id&gt;] --era-trace</c>: a world run for the days asked, with one
/// line on its first morning, one on each 1 January and one on the last day of how it is evolving
/// (<see cref="EraTrace"/>; the costs are the means over the days since the line before): the instrument of
/// the eras' relay runs, docs/ERAS_AND_CHARACTERS_DESIGN_RU.md 10.3. Step E12 builds the scaffold; the
/// columns the eras' core has not built yet print "-", and the header names the step that fills each.
/// Without <c>--scenario</c> the world is 2024's.
/// </summary>
internal static class EraTraceReport
{
    [SimBenchReport("--era-trace", SimBenchPhase.PostOpening, Order = 99000,
        Description = "One line a year of how the world evolves (era, stages, norms, people, income, literacy, countries, wars, cost of a day, garbage, save, heap); with --scenario <id> on that world")]
    public static int Run(SimBenchContext ctx)
    {
        var campaign = ctx.Campaign;
        var world = ScenarioWorld.Locate(campaign.ScenarioId);
        var manifest = world?.Manifest;
        Console.WriteLine($"ERA_TRACE_BEGIN scenario={(string.IsNullOrEmpty(campaign.ScenarioId) ? ScenarioHistory.BaseScenarioId : campaign.ScenarioId)} " +
                          $"seed={ctx.Seed} days={ctx.Days} start={campaign.Date} era_set={Or(manifest?.EraSet)} start_era={Or(manifest?.Era)} " +
                          $"mapped={(ctx.Mapped ? "yes" : "no")}");
        Console.WriteLine(EraTrace.Header());

        var window = EraTrace.Begin(campaign);
        Console.WriteLine(EraTrace.Format(EraTrace.Measure(campaign, window, saveBytes: SaveSize(campaign))));
        campaign.IsPaused = false;
        var firstDay = campaign.ElapsedDays;
        var rows = 1;
        double milliseconds = 0;
        long allocated = 0;
        var daysInWindow = 0;
        var clock = new Stopwatch();
        var year = campaign.Date.Year;
        for (var day = 1; day <= ctx.Days; day++)
        {
            var before = GC.GetTotalAllocatedBytes(false);
            clock.Restart();
            campaign.TickDay();
            clock.Stop();
            milliseconds += clock.Elapsed.TotalMilliseconds;
            allocated += GC.GetTotalAllocatedBytes(false) - before;
            daysInWindow++;
            if (!string.IsNullOrEmpty(campaign.SimulationFault) || campaign.ElapsedDays != firstDay + day)
            {
                Console.WriteLine($"ERA_TRACE_FAIL day {day}: the world stands at day {campaign.ElapsedDays - firstDay}; {campaign.SimulationFault}");
                return 1;
            }
            if (campaign.Date.Year == year && day != ctx.Days) continue;
            year = campaign.Date.Year;
            var row = EraTrace.Measure(campaign, window, milliseconds / daysInWindow, allocated / 1024.0 / daysInWindow, SaveSize(campaign));
            Console.WriteLine(EraTrace.Format(row));
            rows++;
            window = EraTrace.Begin(campaign);
            milliseconds = 0;
            allocated = 0;
            daysInWindow = 0;
        }
        Console.WriteLine($"ERA_TRACE_END rows={rows} fingerprint={CampaignFingerprint.Of(campaign)}");
        return 0;
    }

    private static string Or(string value) => string.IsNullOrWhiteSpace(value) ? "-" : value;

    /// <summary>The size of the world as a save, or -1 when it cannot be written.</summary>
    private static long SaveSize(Campaign campaign)
    {
        try { return SaveSystem.ExportNetworkSnapshot(campaign, "").LongLength; }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Console.WriteLine("  era trace: the save could not be written: " + exception.Message);
            return -1;
        }
    }
}
