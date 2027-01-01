using System;
using DealOrForce.Simulation;

/// <summary>
/// The 2024 reference of step E0 (docs/ERAS_AND_CHARACTERS_DESIGN_RU.md §8.1, §10.1, §11): the base
/// scenario's fingerprint on days 0, 30 and 365 for two seeds, so every later step of the eras and
/// characters plan proves that 2024 has not moved by a bit. The numbers and how they were taken are
/// in docs/ERAS_BASELINES_RU.md.
///
/// The world is the one the game builds: the bootstrap, then the province map with its rivers
/// (as FingerprintPartsTests' 30-day check and SimBench's AttachMap do; SimBench `--fingerprint`
/// gives the same numbers). Days 0 and 30 run in the default stand; day 365 is the slower opt-in
/// `--scenario-2024-golden-365-only`, and the same day is checked in Release by
/// `SimBench 365 &lt;seed&gt; --fingerprint 365 --expect Tools/SimBench/reference/2024-seed&lt;seed&gt;-365.txt`.
///
/// A value here moves only by the owner's word (the one exception the design names: characters
/// switched on in new 2024 campaigns after C2a-C3). To read new values, run the suite with
/// DOF_GOLDEN_PRINT=1: every number is printed as an FPVAL line instead of being checked. Prove an
/// intended move by reverting its cause and getting the old number back.
/// </summary>
public static class Scenario2024GoldenTests
{
    private static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("2024 golden: " + label);
        Console.WriteLine("PASS 2024 golden: " + label);
    }

    // Same generator without the map attachment. Retired 15 December reference: 527268715630846750.
    internal const ulong UnmappedSeed42Day0 = 13452378460742872330UL;

    /// <summary>Seed, then the expected fingerprints on day 0, day 30 and day 365.</summary>
    internal static readonly (int Seed, ulong Day0, ulong Day30, ulong Day365)[] Expected =
    {
        // Measured on 7 December 2026 at work/cores 7446b0ec, in Debug here and in Release by SimBench;
        // the same on 8 December at d071262f (the Antigravity merge).
        // Read again on 8 December 2026 after the merges into work/cores (outlet rule, conflicts of 2024, parties 1-6);
        // the step-E0 values were 14309765154605359053 / 15383027920163059497 / 10309335726405336161 and
        // 6206975937939779497 / 12685313480477621334 / 2285300294342350932.
        // Berlin in two provinces (work/berlin-1986, merged 8 December 2026) moved all twelve numbers; before it they were
        // seed 1: 6540746747391048148 / 2688928515768307357 / 4988141176716349867, seed 42: 6254468247282616409 /
        // 17532842534093717740 / 5890519855119851707 (the pre-Berlin map files give them back; proof in the merge commit).
        // Bug hunt batches 1-3 merged on 8 December 2026 (Kosovo's politics row as KOS moves day 0; the priced cheque to a human seat moves day 30 on):
        // seed 1 were 3150097567898930351 / 1222823905567967662 / 10191575770513506390, seed 42 were 45990602334619442 /
        // 5982270296631178929 / 513539059970287738 (reverting 20_politics.json, 25_rulers.json, Deals.cs and AiDealTerms.cs gives them back at day 0 and 30).
        // Influence steps 9-12 (work/influence-0103) merged on 8 December 2026: day 0 is unchanged, day 30 and 365 moved (foreign sway
        // is a pass of the simulation now). Before: seed 1 day 30 11252956574531188775, day 365 13942555697623945525; seed 42 day 30
        // 17075830387349139837, day 365 13879007855336587806. With ForeignSwayEnabled false the day-30 values come back (FingerprintPartsTests).
        // PortAlpha 0.11.0.0 (14 December 2026): re-blessed for organic Value-Added + Services GDP, adaptive building scale/staffing,
        // 2024 KOR tax restoration (BUG_HUNT #24), Ganghwa Island topology repair (20893, BUG_HUNT #30), and tactical/strategic nuclear
        // warhead stocks & cooldowns. Prior 0.10.2.2 values: seed 1 (16561362617829302110 / 9309849019984112901 / 14480203676239042892),
        // seed 42 (2172464687444251871 / 16934128720877748386 / 9489945285918556826).
        // 15 December 2026, owner-approved. See docs/SERVICE_STAFFING_2026_12_15_RU.md.
        // Old 2024 values reproduced at all 28 checkpoints with the original simulation.
        // 15 December 2026, owner-approved: allied control and AI settlements.
        // Both prior yearly runs reproduced. Archive: Tools/SimBench/reference/archive/2026-12-15-services.
        // 18 December 2026. Service pool, household staffing and state evolution. Prior values in
        // Tools/SimBench/reference/archive/2026-12-18-pre-atlas. Confirmed twice on seeds 1 and 42.
        // 20 December 2026. Army homecoming and peace settlement. Prior values reproduced on
        // both seeds and archived under Tools/SimBench/reference/archive/2026-12-20-pre-homecoming.
        // Power plant inputs (21 Dec). Previous weeks in archive/2026-12-21-pre-power-inputs.
        // Physical trade limits (21 Dec). Two annual repeats and reversal in archive/2026-12-21-pre-trade-limits.
        // Secondary production (20 Dec). Two annual repeats and reversal in archive/2026-12-20-pre-secondary-industry.
        // Industrial demand (20 Dec). Two annual repeats and reversal in archive/2026-12-20-pre-industrial-demand.
        // Maps, ordered upkeep and sponsor payments (20 Dec). Prior values and isolated controls in archive/2026-12-20-pre-islands.
        // Militia pocket casualties first move checkpoints on days 120 and 90 respectively.
        // Control and repeated runs: Tools/SimBench/reference/archive/2026-12-20-pre-militia.
        // 27 December. Local workforce, landless starts and campaign reforms. Both prior years reproduced.
        // Controls with and without native kernels: Tools/SimBench/reference/archive/2026-12-27-pre-rebirth.
        // 27 December. Peacetime reserves and first industry. Opening states are unchanged.
        // Controls with and without native kernels: Tools/SimBench/reference/archive/2026-12-27-pre-local-industry.
        // 27 December. Closed sovereign accounts and small GDP. The first month is unchanged.
        // See Tools/SimBench/reference/archive/2026-12-27-pre-account-closure.
        // 27 December. Early withdrawal now requires regrouping before a return to the same fighting.
        // Controls with and without native kernels: Tools/SimBench/reference/archive/2026-12-27-pre-regroup.
        // 29 December 2026. Preview 6 opening support, map, factions and simulation changes.
        // Previous series and paired controls in Tools/SimBench/reference/archive/2026-12-29-pre-support.
        // 30 December 2026. Owner-approved 0.12.4.4 map and rule changes.
        // Previous series and rollback checks in Tools/SimBench/reference/archive/2026-12-30-pre-0.12.4.4.
        // 1 January 2027. Entry requests and mainland pressure. Both opening states are unchanged.
        // Previous series and rollback checks in Tools/SimBench/reference/archive/2027-01-01-pre-entry-and-mainland.
        (1, 9040860883137105947UL, 12023746092585381964UL, 14136038520144574485UL),
        (42, 5484823775942257770UL, 18254643577209661093UL, 13906700708782960695UL),
    };

    [TestSuite("--scenario-2024-golden-only", Order = 3100, IncludeInDefaultRun = true,
        Description = "E0: the 2024 scenario's fingerprints on days 0 and 30 for seeds 1 and 42 are the reference values")]
    public static void Run() => RunTo(30);

    [TestSuite("--scenario-2024-golden-365-only", Order = 3101, IncludeInDefaultRun = false,
        Description = "E0: the 2024 scenario's fingerprints on days 0, 30 and 365 for seeds 1 and 42 (slow, about 730 Debug days)")]
    public static void RunYear() => RunTo(365);

    private static void RunTo(int lastDay)
    {
        var print = Environment.GetEnvironmentVariable("DOF_GOLDEN_PRINT") == "1";
        foreach (var (seed, day0, day30, day365) in Expected)
        {
            var c = MappedBootstrap(seed);
            Day(c, seed, 0, day0, print);
            c.IsPaused = false;
            for (var day = 1; day <= lastDay; day++)
            {
                c.TickDay();
                if (c.SimulationFault.Length > 0) throw new Exception($"2024 golden: seed {seed} day {day} simulation fault: {c.SimulationFault}");
                if (day == 30) Day(c, seed, 30, day30, print);
                if (day == 365) Day(c, seed, 365, day365, print);
            }
        }
    }

    private static void Day(Campaign c, int seed, int day, ulong expected, bool print)
    {
        var actual = CampaignFingerprint.Of(c);
        if (print)
        {
            Console.WriteLine($"FPVAL seed {seed} day {day}: {actual}");
            return;
        }
        Check(c.ElapsedDays == day, $"seed {seed} is on day {day} ({c.ElapsedDays})");
        Check(actual == expected, $"seed {seed} day {day} fingerprint is the reference {expected} ({actual})");
    }

    /// <summary>The base scenario on its map, as the game and SimBench build it.</summary>
    internal static Campaign MappedBootstrap(int seed)
    {
        var c = Campaign.CreateBootstrap(seed);
        MapRasterCatalog.ResetCatalog();
        HydrologyCatalog.ResetCatalog();
        Check(MapRasterCatalog.TryBuildProvinceTopology(
            WorldMapSource.States, WorldMapSource.Control,
            WorldMapSource.Width, WorldMapSource.Height, out var map, out var message), $"seed {seed}: the province map builds ({message})");
        if (MapRasterCatalog.TryLoadHydrology(WorldMapSource.Width, WorldMapSource.Height, out var hydrology, out _))
            map.AttachHydrology(hydrology);
        c.AttachProvinceTopology(map);
        return c;
    }
}
