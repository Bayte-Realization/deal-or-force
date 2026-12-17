using System;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Tools;

public static class EraCrisisAuditTests
{
    [TestSuite("--era-crisis-only", Order = 3144, IncludeInDefaultRun = false,
        Description = "Daily crisis episodes, duration, recovery from 10%, disappearances and population at risk")]
    public static void Run()
    {
        ScenarioHistory.UseBase();
        var world = Campaign.CreateBootstrap(42);
        var countries = world.Nations.Where(n => n.Movement is null && world.HasOwnedLand(n)).ToArray();
        var a = countries[0];
        var b = countries[1];
        foreach (var n in countries) n.TroublesDays = 0;
        b.TroublesDays = 7;
        b.Stability = 0.18f;
        var opening = CampaignFingerprint.Of(world);
        var audit = new EraCrisisAudit(world);
        Check(opening == CampaignFingerprint.Of(world), "opening observation is read-only");

        // Isolate the observer from other simulation systems. In the unmapped
        // bootstrap, a population of zero means the country no longer holds land.
        var setHours = typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.GetSetMethod(true)!;
        void Observe(int day)
        {
            setHours.Invoke(world, new object[] { 24L * day });
            audit.Observe(world);
        }

        a.TroublesDays = 7;
        a.Stability = 0.10f;
        b.Population = 0;
        b.TroublesDays = 0;
        Observe(1);
        a.Stability = 0.31f; // SecularCycle holds TroublesDays in the intermediate band.
        b.Population = 123;
        b.TroublesDays = 7;
        b.Stability = 0.09f;
        for (int day = 2; day <= 731; day++) Observe(day);
        audit.Capture(world);
        a.Population = 9_876_543;
        Observe(732);
        audit.Capture(world);
        a.Stability = 0.42f;
        a.TroublesDays = 0;
        Observe(733);
        var before = CampaignFingerprint.Of(world);
        audit.Capture(world);

        var dir = Directory.CreateTempSubdirectory("dof-crises-");
        var prefix = Path.Combine(dir.FullName, "test");
        try
        {
            audit.Write(prefix, 42);
            Check(before == CampaignFingerprint.Of(world), "capture and export are read-only");
            var yearly = File.ReadAllLines(prefix + "_crises_yearly.csv");
            var episodes = File.ReadAllLines(prefix + "_crisis_episodes.csv");
            Check(yearly.Length == 5 && episodes.Length == 4, "opening, two cutoffs, final and three episodes");
            Check(yearly[2].EndsWith(",0,0,730,1,2,0,1,2,0"), "exactly 730 days is not over 730");
            Check(yearly[3].EndsWith(",2,9876666,1,9876543,731,1,2,0,1,2,0"),
                "prolonged crisis uses current population and observed days, not accumulated low weeks");
            Check(yearly[4].EndsWith(",1,123,1,123,731,1,2,1,1,2,1"), "recovery, disappearance and open episode reconcile");
            Check(episodes[1].Contains(",initial,0,1,1,disappeared,"), "loss of land on the day of a reset is not a recovery");
            Check(episodes[2].Contains(",entry,1,733,732,recovered,") && episodes[2].EndsWith(",1,732"),
                "time from 10% to recovery includes intermediate weeks");
            Check(episodes[3].Contains(",entry,2,,731,open,") && episodes[3].EndsWith(",2,"),
                "return of the same ID opens a distinct episode with no invented end date");
        }
        finally
        {
            File.Delete(prefix + "_crises_yearly.csv");
            File.Delete(prefix + "_crisis_episodes.csv");
            dir.Delete();
        }
    }

    private static void Check(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException("Era crisis: " + label);
        Console.WriteLine("PASS era-crisis: " + label);
    }
}
