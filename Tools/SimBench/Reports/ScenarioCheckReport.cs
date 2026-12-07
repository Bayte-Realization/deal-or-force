using System;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

/// <summary>
/// <c>SimBench &lt;days&gt; &lt;seed&gt; --scenario &lt;id&gt;</c>: a scenario's world, checked on its first morning
/// (ScenarioWorldCheck) and run for the days asked, printing its fingerprint. Combined with another
/// report flag (<c>--fingerprint</c>, <c>--soak</c>, <c>--wars</c>) that report runs on the scenario instead.
/// </summary>
internal static class ScenarioCheckReport
{
    [SimBenchReport("--scenario", SimBenchPhase.PostOpening, Order = 100000,
        Description = "Build a scenario by id, check its world on day 0 and run it for the days given")]
    public static int Run(SimBenchContext ctx)
    {
        var campaign = ctx.Campaign;
        if (!ctx.Mapped)
        {
            Console.WriteLine("SCENARIO_FAIL the province map could not be attached");
            return 1;
        }
        var world = ScenarioWorld.Locate(campaign.ScenarioId);
        var report = ScenarioWorldCheck.DayZero(campaign, world);
        Console.WriteLine($"SCENARIO {campaign.ScenarioId}: {campaign.Nations.Count} countries, {campaign.States.Count} regions, " +
                          $"{campaign.Date}, player {campaign.Player?.Tag}");
        foreach (var note in report.Notes) Console.WriteLine("  note: " + note);
        foreach (var failure in report.Failures) Console.WriteLine("  FAIL " + failure);
        var fault = ScenarioWorldCheck.Run(campaign, ctx.Days);
        if (fault is not null) Console.WriteLine("  FAIL the run stopped: " + fault);
        Console.WriteLine($"SCENARIO fingerprint after {ctx.Days} day(s): {CampaignFingerprint.Of(campaign)}");
        var passed = report.Passed && fault is null;
        Console.WriteLine(passed ? $"SCENARIO_OK {campaign.ScenarioId} seed {ctx.Seed} days {ctx.Days}"
                                 : $"SCENARIO_FAIL {campaign.ScenarioId} seed {ctx.Seed}: {report.Failures.Count} check(s){(fault is null ? "" : ", run stopped")}");
        return passed ? 0 : 1;
    }
}
