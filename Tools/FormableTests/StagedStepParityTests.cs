using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DealOrForce.Simulation;

/// <summary>
/// A day cut into yield points makes the same world as the same day run at once, whoever sits in the
/// human seat.
///
/// The high-perf check (HighPerfLibraryTests, "Fine StageOverdue yield points") runs the bootstrap's
/// seat with the clock deciding where a step yields, so where it yields moves with the load of the
/// machine. This one names its seats - Serbia, the base scenario's, and Russia, with subjects and
/// neighbours at war - and lets a seeded pattern decide every yield (Campaign.StageOverdueOverride),
/// so a failure is the same on every machine. Both worlds advance a step at a time side by side and
/// are compared after every step; a difference names the hour and the fingerprint parts that moved.
/// </summary>
public static class StagedStepParityTests
{
    private static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("staged parity: " + label);
        Console.WriteLine("PASS staged parity: " + label);
    }

    [TestSuite("--staged-parity-only", Order = 2692, IncludeInDefaultRun = true,
        Description = "Eager and seeded-yield steps agree bit for bit for Serbia (eight days) and Russia (five days).")]
    public static void Run()
    {
        // One topology for every world here: two campaigns built from two reads of the shared map cache
        // could start apart, and that would be a different failure from the one this suite looks for.
        if (!MapRasterCatalog.TryBuildProvinceTopology(WorldMapSource.States, WorldMapSource.Control,
                WorldMapSource.Width, WorldMapSource.Height, out var topology, out var message))
            throw new Exception("staged parity: no province topology: " + message);

        // Cross the weekly world cleanup as well as the staggered daily reviews.
        SeatParity(topology, "SRB", yieldSeed: 7101, yieldShare: 0.5, days: 8, subjectsAndWar: false);
        SeatParity(topology, "RUS", yieldSeed: 7102, yieldShare: 0.5, days: 5, subjectsAndWar: true);
    }

    private static Campaign Make(ProvinceTopology topology, string tag)
    {
        var campaign = Campaign.CreateBootstrap(79104);
        campaign.AttachProvinceTopology(topology.CloneForOverrides());
        var seat = campaign.NationByTag(tag) ?? throw new Exception("staged parity: no " + tag + " in the bootstrap world");
        if (campaign.Player?.Id != seat.Id) campaign.ConfigureSinglePlayer(seat.Id);
        campaign.IsPaused = false;
        return campaign;
    }

    private static void SeatParity(ProvinceTopology topology, string tag, int yieldSeed, double yieldShare, int days, bool subjectsAndWar)
    {
        var eager = Make(topology, tag);
        var staged = Make(topology, tag);
        var seat = eager.NationByTag(tag);
        Check(eager.Player?.Id == seat.Id && staged.Player?.Id == staged.NationByTag(tag).Id && seat.IsHuman,
            $"{tag} holds the human seat in both worlds");
        if (subjectsAndWar)
            Check(eager.Nations.Any(n => n.IsSubject && n.OverlordId == seat.Id) &&
                  eager.Wars.Any(w => !w.Ended && w.Involves(seat.Id)),
                $"{tag} opens with subjects of its own and a war");
        Check(CampaignFingerprint.Of(eager) == CampaignFingerprint.Of(staged),
            $"{tag}: the two worlds start identical ({CampaignFingerprint.Of(eager):X16})");

        var random = new Random(yieldSeed);
        var frames = 0;
        var steps = 0;
        try
        {
            while (eager.ElapsedDays < days)
            {
                eager.Tick();
                Campaign.StageOverdueOverride = () => random.NextDouble() < yieldShare;
                try
                {
                    // A step a frame at a time: each call resumes the step for one stage and hands back.
                    while (!staged.StepFor(0.001)) frames++;
                    frames++;
                }
                finally
                {
                    Campaign.StageOverdueOverride = null;
                }
                steps++;
                if (eager.ElapsedHours == staged.ElapsedHours && CampaignFingerprint.Of(eager) == CampaignFingerprint.Of(staged))
                    continue;
                throw new Exception($"staged parity: {tag} staged world left the eager one at hour {eager.ElapsedHours} " +
                                    $"(day {eager.ElapsedDays}, staged hour {staged.ElapsedHours}, frames {frames}): " +
                                    string.Join(", ", DifferingParts(eager, staged)));
            }
        }
        finally
        {
            Campaign.StageOverdueOverride = null;
        }
        Check(staged.ElapsedDays == days && frames > steps * 4,
            $"{tag}: {days} days in {steps} steps and {frames} frames with seeded yields agree after every step " +
            $"({CampaignFingerprint.Of(staged):X16})");
    }

    /// <summary>
    /// The fingerprint parts (CampaignFingerprint.Mix*) that differ, nation parts with the countries
    /// that differ in them: where to start looking. Read by reflection, only when a check fails.
    /// </summary>
    private static IEnumerable<string> DifferingParts(Campaign a, Campaign b)
    {
        const BindingFlags any = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static;
        var byRef = typeof(ulong).MakeByRefType();
        foreach (var method in typeof(CampaignFingerprint).GetMethods(any).Where(m => m.Name.StartsWith("Mix", StringComparison.Ordinal)))
        {
            var parameters = method.GetParameters();
            if (parameters.Length < 2 || parameters[^1].ParameterType != byRef) continue;
            if (parameters.Length == 2 && parameters[0].ParameterType == typeof(Campaign))
            {
                if (Hash(method, a) != Hash(method, b)) yield return method.Name;
            }
            else if (parameters[0].ParameterType == typeof(Nation) &&
                     (parameters.Length == 2 || (parameters.Length == 3 && parameters[1].ParameterType == typeof(bool))))
            {
                var tags = a.Nations.Where(n => b.NationById(n.Id) is not { } other || Hash(method, n) != Hash(method, other))
                    .Select(n => n.Tag).Take(8).ToList();
                if (tags.Count > 0) yield return method.Name + "[" + string.Join(" ", tags) + "]";
            }
            else if (parameters.Length == 2 && parameters[0].ParameterType == typeof(ScenarioState))
            {
                var states = a.States.Where(s => b.States.FirstOrDefault(o => o.MapIndex == s.MapIndex) is not { } other ||
                                                 Hash(method, s) != Hash(method, other))
                    .Select(s => s.MapIndex.ToString()).Take(8).ToList();
                if (states.Count > 0) yield return method.Name + "[states " + string.Join(" ", states) + "]";
            }
        }
    }

    private static ulong Hash(MethodInfo method, object subject)
    {
        var arguments = method.GetParameters().Length == 3
            ? new object[] { subject, true, 14695981039346656037UL }
            : new object[] { subject, 14695981039346656037UL };
        method.Invoke(null, arguments);
        return (ulong)arguments[^1];
    }
}
