using System;
using System.Linq;
using DealOrForce.Modding;
using DealOrForce.Simulation;

/// <summary>
/// One scenario's world, checked by id: what a scenario has to pass before it is called playable
/// (ScenarioWorldCheck), and a long run on two seeds. The tool of step E12; the 1986 skeleton by default.
/// </summary>
public static class ScenarioCheckTests
{
    private static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("scenario check: " + label);
        Console.WriteLine("PASS scenario check: " + label);
    }

    /// <summary>
    /// <c>FormableTests --scenario-only [id] [--days N] [--seeds a,b]</c>: one scenario's world checked on
    /// its first morning and run, on two seeds by default for 365 days. Not in the default run.
    /// </summary>
    [TestSuite("--scenario-only", Order = 2923, IncludeInDefaultRun = false,
        Description = "Check one scenario's world by id (default the 1986 skeleton): day-0 checks and a run of --days N (365) on --seeds (1,2).")]
    public static void RunOne(string[] args)
    {
        var at = Array.IndexOf(args, "--scenario-only");
        var id = at >= 0 && at + 1 < args.Length && !args[at + 1].StartsWith("--", StringComparison.Ordinal) ? args[at + 1] : "test_1986_skeleton";
        var daysAt = Array.IndexOf(args, "--days");
        var days = daysAt >= 0 && daysAt + 1 < args.Length && int.TryParse(args[daysAt + 1], out var d) ? d : 365;
        var seedsAt = Array.IndexOf(args, "--seeds");
        var seeds = seedsAt >= 0 && seedsAt + 1 < args.Length
            ? args[seedsAt + 1].Split(',').Select(int.Parse).ToArray()
            : new[] { 1, 2 };
        var entry = ScenarioLibrary.Find(id);
        Check(entry is not null, $"scenario '{id}' is found");
        foreach (var seed in seeds)
        {
            var campaign = ScenarioLibrary.Create(entry!, seed);
            new ModLoader().ApplyCampaignData(campaign);
            Check(ScenarioWorldCheck.AttachMap(campaign, out var message), $"{id} seed {seed}: the map attaches {message}");
            var report = ScenarioWorldCheck.DayZero(campaign, ScenarioWorld.Locate(campaign.ScenarioId));
            foreach (var note in report.Notes) Console.WriteLine($"INFO scenario {id} seed {seed}: {note}");
            Check(report.Passed, $"{id} seed {seed}: day-0 checks: " + string.Join("; ", report.Failures.Take(8)));
            var started = DateTime.UtcNow;
            var fault = ScenarioWorldCheck.Run(campaign, days);
            Check(fault is null, $"{id} seed {seed}: {days} days run without a fault ({(DateTime.UtcNow - started).TotalSeconds:0} s): {fault}");
            Console.WriteLine($"INFO scenario {id} seed {seed}: fingerprint after {days} days {CampaignFingerprint.Of(campaign)}; " +
                              $"{campaign.Nations.Count(n => campaign.HasOwnedLand(n))} countries with land, {campaign.Wars.Count(w => !w.Ended)} wars open");
        }
        ScenarioHistory.UseBase();
        ModOverlayPolicy.SetScenarioLayer(null);
    }
}
