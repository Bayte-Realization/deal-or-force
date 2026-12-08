using System;
using System.Threading;
using DealOrForce.Simulation;

/// <summary>
/// 7 December 2026, bug hunt batch 2: the refusal of a peaceful formation without a territorial map says why
/// (it used to return "Territorial map ready", the opposite of a refusal), a figure already in percent is
/// written to one decimal (the custom format "0.1" read 0.5% as "01%"), and two campaigns stepping on two
/// threads reach the same fingerprints as stepping one after the other (CombatCore.ActiveIndex and
/// FrontManager.Active were process-wide statics).
/// </summary>
public static class BugHuntBatch2Tests
{
    static int _passed;

    static void Check(bool ok, string text)
    {
        if (!ok) throw new Exception("FAIL bug hunt batch 2: " + text);
        _passed++;
        Console.WriteLine("PASS bug hunt batch 2: " + text);
    }

    [TestSuite("--bughunt-batch2-only", Order = 2926, IncludeInDefaultRun = true,
        Description = "Refusal without a map says why, percent points keep one decimal, two campaigns stepping on two threads match the sequential run")]
    public static void Run()
    {
        _passed = 0;
        RefusalWithoutMapSaysWhy();
        PercentPointsKeepOneDecimal();
        TwoCampaignsOnTwoThreads();
        Console.WriteLine("bug hunt batch 2: " + _passed + " checks");
    }

    static void RefusalWithoutMapSaysWhy()
    {
        Loc.ResetCatalog();
        var campaign = new Campaign(61201);
        var founder = new Nation { Id = 1, Tag = "QFA" };
        var partner = new Nation { Id = 2, Tag = "QFB" };
        campaign.Nations.Add(founder);
        campaign.Nations.Add(partner);
        var definition = new FormableNation("map_test", "Map test", "", new[] { "QFA" }, Array.Empty<string>(),
            new[] { 1 }, .5f, .01f, 0, 0, Array.Empty<string>(), Array.Empty<string>(), "") { PeacefulAccession = true };
        Check(campaign.ProvinceMap is null, "the fixture campaign has no territorial map");
        var text = PeacefulFormation.Refusal(campaign, founder, partner, definition);
        Check(text.Length > 0 && text != "Territorial map ready" && text.Contains("not ready", StringComparison.OrdinalIgnoreCase),
            "without a map the refusal is a reason, not 'ready': " + text);
        Check(text != "Territorial map ready" && !string.IsNullOrWhiteSpace(Loc.Get(text)), "the refusal text is translatable and not the old checklist label");
    }

    static void PercentPointsKeepOneDecimal()
    {
        Check(Fmt.PercentPoints(0.5f) == "0.5%", "0.5 reads 0.5%, not 01%: " + Fmt.PercentPoints(0.5f));
        Check(Fmt.PercentPoints(1.8f) == "1.8%", "inflation 1.8 reads 1.8%, not 21%: " + Fmt.PercentPoints(1.8f));
        Check(Fmt.PercentPoints(12.34f) == "12.3%", "12.34 reads 12.3%: " + Fmt.PercentPoints(12.34f));
    }

    static void TwoCampaignsOnTwoThreads()
    {
        const int seedA = 42, seedB = 4243, days = 40;
        Campaign Make(int seed)
        {
            var c = Campaign.CreateBootstrap(seed);
            c.AttachProvinceTopology(Topology());
            c.IsPaused = false;
            c.Defines.HoursPerTick = 24;
            return c;
        }
        var a1 = Make(seedA); var b1 = Make(seedB);
        var a2 = Make(seedA); var b2 = Make(seedB);
        // The reference also runs on fresh threads, one after the other: the stand's main thread carries thread-static
        // leftovers of earlier suites, which a new thread does not, and that is not what this test measures.
        void StepAlone(Campaign c) { var t = new Thread(() => { for (var d = 0; d < days; d++) c.TickDay(); }); t.Start(); t.Join(); }
        StepAlone(a1);
        StepAlone(b1);
        var seqA = CampaignFingerprint.Of(a1);
        var seqB = CampaignFingerprint.Of(b1);

        Exception fault = null;
        var start = new Barrier(2);
        void Step(Campaign c)
        {
            try { start.SignalAndWait(); for (var d = 0; d < days; d++) c.TickDay(); }
            catch (Exception e) { fault ??= e; }
        }
        var ta = new Thread(() => Step(a2)); var tb = new Thread(() => Step(b2));
        ta.Start(); tb.Start(); ta.Join(); tb.Join();
        Check(fault is null, "both campaigns stepped on their own thread without a fault " + fault);
        Check(CampaignFingerprint.Of(a2) == seqA && CampaignFingerprint.Of(b2) == seqB,
            $"two campaigns stepped on two threads match the sequential fingerprints ({seqA:X16}, {seqB:X16}; wars {a1.Wars.Count}/{b1.Wars.Count}, armies {a1.Armies.Count}/{b1.Armies.Count})");
        Check(seqA != seqB, "the two worlds differ, so a swapped index could not hide");
    }

    static ProvinceTopology Topology()
    {
        MapRasterCatalog.ResetCatalog();
        TerrainCatalog.ResetCatalog();
        if (!MapRasterCatalog.TryBuildProvinceTopology(WorldMapSource.States, WorldMapSource.Control,
                WorldMapSource.Width, WorldMapSource.Height, out var map, out var msg)) throw new Exception(msg);
        return map;
    }
}
