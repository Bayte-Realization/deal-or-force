// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Reflection;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

internal static class NativeKinStatecraftTests
{
    [TestSuite("--native-kin-statecraft-only", IncludeInDefaultRun = false,
        Description = "Monthly kin review, edited residents, first-host ties and interrupted statecraft slices.")]
    public static void Run()
    {
        bool enabled = NativeKernelsLoader.EnableKinStatecraft;
        bool missing = NativeKernelsLoader.SimulateUnavailableForTests;
        try
        {
            NativeKernelsLoader.SimulateUnavailableForTests = false;
            NativeKernelsLoader.EnableKinStatecraft = true;
            bool available = NativeKernelsLoader.TryOptionalExport(NativeKernelsLoader.CapDemographyCensus,
                "dof_kin_statecraft_scan_v1", out _);
            bool groups = NativeKernelsLoader.TryOptionalExport(NativeKernelsLoader.CapDemographyCensus,
                "dof_kin_statecraft_groups_v1", out _);
            if (Environment.GetEnvironmentVariable("DOF_REQUIRE_NATIVE_KERNELS") == "1")
                Check(available && groups, NativeKernelsLoader.Diagnostic);
            CheckSlices(available, groups);
            NativeKernelsLoader.EnableKinStatecraft = false;
            CheckSlices(false, false);
            var expected = CheckMonth();
            NativeKernelsLoader.EnableKinStatecraft = true;
            NativeKernelsLoader.SimulateUnavailableForTests = true;
            CheckSlices(false, false);
            Check(CheckMonth() == expected, "unavailable library changed the monthly review");
            NativeKernelsLoader.SimulateUnavailableForTests = false;
            Check(CheckMonth() == expected, "native and managed monthly results differ");
            CheckTables();
            Console.WriteLine($"PASS kin statecraft native={available}, groups={groups}, interrupted slices and observers. " +
                NativeKernelsLoader.Diagnostic);
        }
        finally
        {
            NativeKernelsLoader.EnableKinStatecraft = enabled;
            NativeKernelsLoader.SimulateUnavailableForTests = missing;
        }
    }

    private static void Check(bool test, string message)
    {
        if (!test) throw new Exception("kin statecraft: " + message);
    }

    private static void Day(Campaign c, int day) =>
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours)).SetValue(c, day * 24L);

    private static void CheckSlices(bool native, bool nativeGroups)
    {
        var world = new Campaign(1901);
        for (int i = 0; i < 128; i++)
        {
            var region = new ScenarioState { Id = "kin" + i, MapIndex = i + 1, Population = 10_000_000_001 };
            region.PopulationGroups.Add(new PopulationGroup { Culture = "été", Size = 2_500_000_000 });
            region.PopulationGroups.Add(new PopulationGroup { Culture = "ÉTÉ", Size = 5_000_000_001 });
            world.States.Add(region);
        }
        var population = world.Population;
        population.BindAndImportFromStates(world.States);
        var batch = new NativeKinStatecraft();
        var claims = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { ["Été"] = 0 };
        // Enough hits to require a second pass in a fresh native workspace.
        const int nations = 19;
        for (int i = 0; i < nations; i++) batch.Countries.Add(i);
        batch.Ends.Add(nations);
        var owners = new byte[nations];
        owners[1] = 1;
        bool grouped = batch.TryGroup(owners, KernelTelemetry.Begin());
        Check(grouped == nativeGroups, "unexpected claim grouping path");
        if (grouped)
            for (int slot = 0; slot < nations; slot++)
                Check(batch.Representative(slot) == (slot == 1 ? 1 : 0), "host shared its own exclusions");
        batch.Begin(population, claims);
        for (int i = 0; i < world.States.Count; i++)
        {
            var state = world.States[i];
            if (i % 2 == 1)
            {
                var groups = state.PopulationGroups;
                groups[0].Size = 1;
                groups.Add(null);
            }
            batch.Add(state, 1, population, claims);
        }
        int count = batch.ReviewSlice(population, nations, 0.5f, KernelTelemetry.Begin(),
            out int evaluated, out bool used);
        Check(used == native, "unexpected execution path in mixed direct and exposed batch");
        Check(count == 128 * (nations - 1) && evaluated == count, "capacity or threshold mismatch");
        for (int j = 0; j < count; j++)
        {
            var hit = batch.Result(j);
            int i = j / (nations - 1), slot = j % (nations - 1);
            Check(hit.Region == i && hit.Country == (slot == 0 ? 0 : slot + 1), "first-claim order");
            long ours = i % 2 == 0 ? 7_500_000_001 : 5_000_000_002;
            float expected = ours / (float)world.States[i].Population;
            Check(BitConverter.SingleToInt32Bits(hit.Share) == BitConverter.SingleToInt32Bits(expected),
                "share was rounded before the final division");
        }
        for (int i = 0; i < world.States.Count; i++)
            Check(population.IsStateExposed(i) == (i % 2 == 1), "review changed list exposure");
    }

    private static Campaign World(int edited = 45)
    {
        var c = new Campaign(20261226);
        Day(c, 1);
        c.Defines.KinAgitationMinShare = 0.15f;
        foreach (var tag in new[] { "kin_one", "kin_two", "kin_host", "kin_second" })
        {
            var n = c.AddNation(new Nation
            {
                Tag = tag, Name = tag, MapIndex = c.Nations.Count + 100, Population = 10_000, Gdp = 1f
            });
            n.IsHuman = true;
        }
        DemographyCatalog.Declare("kin_one", new[] { "Été", "горы", "été" });
        DemographyCatalog.Declare("kin_two", new[] { "ГОРЫ" });
        for (int i = 0; i < 520; i++)
        {
            var r = new ScenarioState
            {
                Id = "reg" + i, MapIndex = i + 1,
                NationMapIndex = i == 17 ? 100 : i == 519 ? 103 : 102, Population = 100
            };
            if (i is 0 or 256 or 510)
                r.PopulationGroups.Add(new PopulationGroup { Culture = "été", Size = i == 0 ? 20 : 65 });
            if (i is 0 or 17 or 256 or 510 or 519)
                r.PopulationGroups.Add(new PopulationGroup
                    { Culture = "ГОРЫ", Size = i == 0 ? 15 : i == 17 ? 100 : 5 });
            c.States.Add(r);
        }
        c.Population.BindAndImportFromStates(c.States);
        c.States[^1].PopulationGroups[0].Size = edited;
        return c;
    }

    private static string CheckMonth()
    {
        var baseline = World();
        string expected = KinStatecraft.ScanSummary(baseline);
        string exact = $"candidates=2 [0:kin_host@257={0.7f:0.##};kin_second@520={0.45f:0.##} | " +
            $"1:kin_host@1={0.15f:0.##};kin_one@18=1;kin_second@520={0.45f:0.##}]";
        Check(expected == exact && KinStatecraft.LastScanKinEvaluations == 9, "first host, ties or host exclusion: " + expected);
        Check(!baseline.Population.IsStateExposed(0) && baseline.Population.IsStateExposed(519),
            "monthly review materialized a direct region");
        var observed = World();
        using (var paused = KinStatecraft.TickStages(observed).GetEnumerator())
        {
            Check(paused.MoveNext(), "first review did not yield");
            Check(KinStatecraft.ScanSummary(observed) == expected, "observer read a partial month");
            Check(!paused.MoveNext(), "finished observation did not retire the paused scan");
        }
        var abandoned = World();
        using (var first = KinStatecraft.TickStages(abandoned).GetEnumerator())
            Check(first.MoveNext(), "cancellation fixture did not yield");
        Check(KinStatecraft.ScanSummary(abandoned) == expected, "cancelled scan stamped a partial result");

        var nested = World();
        using (var outer = KinStatecraft.TickStages(nested).GetEnumerator())
        {
            Check(outer.MoveNext(), "outer scan did not yield");
            using (var inner = KinStatecraft.TickStages(nested).GetEnumerator())
                Check(inner.MoveNext(), "nested scan did not yield");
            while (outer.MoveNext()) { }
        }
        Check(KinStatecraft.ScanSummary(nested) == expected, "abandoned second scan corrupted the first");
        var changed = World(90);
        string second = KinStatecraft.ScanSummary(changed);
        Check(second != expected && KinStatecraft.ScanSummary(observed) == expected, "campaign isolation");
        var crossed = World();
        using (var outer = KinStatecraft.TickStages(crossed).GetEnumerator())
        {
            Check(outer.MoveNext(), "month change fixture did not yield");
            Day(crossed, 30);
            crossed.States[^1].PopulationGroups[0].Size = 90;
            while (outer.MoveNext()) { }
        }
        Check(KinStatecraft.ScanSummary(crossed) == second, "older slice overwrote the new month");

        static Campaign WithTwin()
        {
            var c = World();
            var twin = c.AddNation(new Nation { Tag = "kin_twin", MapIndex = 104 });
            twin.IsHuman = true;
            DemographyCatalog.Declare(twin.Tag, new[] { "горы" });
            return c;
        }
        var peers = WithTwin();
        string peerList = $"kin_host@1={0.15f:0.##};kin_one@18=1;kin_second@520={0.45f:0.##}";
        Check(KinStatecraft.ScanSummary(peers).EndsWith($" | 1:{peerList} | 4:{peerList}]", StringComparison.Ordinal),
            "equal claims lost their individual country order");
        var granted = WithTwin();
        using (var paused = KinStatecraft.TickStages(granted).GetEnumerator())
        {
            Check(paused.MoveNext(), "transfer fixture did not yield");
            granted.States[^1].NationMapIndex = 104;
            while (paused.MoveNext()) { }
        }
        var fresh = WithTwin();
        fresh.States[^1].NationMapIndex = 104;
        var own = KinStatecraft.ScanSummary(granted);
        Check(own == KinStatecraft.ScanSummary(fresh) &&
            own.EndsWith($" | 4:kin_host@1={0.15f:0.##};kin_one@18=1]", StringComparison.Ordinal),
            "a newly landed claimant targeted its own ground");

        var snapshot = World();
        bool observing = false;
        var previous = SimProfiler.StageProbe;
        try
        {
            SimProfiler.StageProbe = name =>
            {
                if (observing || name != "kin:scan") return;
                observing = true;
                Check(KinStatecraft.ScanSummary(snapshot) == expected, "snapshot in a scan scope was partial");
            };
            KinStatecraft.Tick(snapshot);
            Check(observing, "scan observer did not run");
        }
        finally { SimProfiler.StageProbe = previous; }
        return expected;
    }

    private static void CheckTables()
    {
        const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
        var steps = typeof(AiStatecraft).GetMethod("EnsureDailyTablesStages", flags)
            .CreateDelegate<Func<Campaign, IEnumerable<int>>>();
        var ensure = typeof(AiStatecraft).GetMethod("EnsureDailyTables", flags)
            .CreateDelegate<Action<Campaign>>();
        var c = World();
        using (var first = steps(c).GetEnumerator())
        {
            // Four nations fit in a single slice. The next slice adds the first 128 regions.
            Check(first.MoveNext() && first.MoveNext(), "daily tables never paused");
            var tables = c.AiStatecraftTables;
            Check(!tables.Built && tables.GetRegionCount(102) == 127, "wrong partial counts");
            using (var next = steps(c).GetEnumerator())
                Check(next.MoveNext(), "second reader did not advance");
            while (first.MoveNext()) { }
            Check(tables.Built && tables.Day == c.ElapsedDays && tables.GetRegionCount(102) == 518
                && tables.GetRegionCount(100) == 1 && tables.GetRegionCount(103) == 1,
                "cancelled nested reader reset a previous slice");
        }
        Day(c, 2);
        using (var first = steps(c).GetEnumerator())
        {
            Check(first.MoveNext(), "next day did not rebuild");
            ensure(c);
            Check(!first.MoveNext() && c.AiStatecraftTables.GetRegionCount(102) == 518,
                "synchronous observer caused duplicate regions");
        }
        Day(c, 3);
        using (var first = steps(c).GetEnumerator()) Check(first.MoveNext(), "disposal fixture did not start");
        c.States[0].NationMapIndex = 103;
        ensure(c);
        Check(c.AiStatecraftTables.GetRegionCount(103) == 2, "disposed tables ignored changed ownership");

        Day(c, 4);
        bool observing = false;
        var previous = SimProfiler.StageProbe;
        try
        {
            SimProfiler.StageProbe = name =>
            {
                if (observing || name != "  ai:tables") return;
                observing = true;
                ensure(c);
                Check(c.AiStatecraftTables.Built && c.AiStatecraftTables.GetRegionCount(103) == 2,
                    "observer entered an executing daily cursor");
            };
            foreach (var _ in steps(c)) { }
            Check(observing, "daily observer did not run");
        }
        finally { SimProfiler.StageProbe = previous; }

        Day(c, 5);
        for (int id = c.Nations.Count; id <= 65; id++)
            c.AddNation(new Nation { Tag = "kin_dense_" + id, MapIndex = 100 + id, Population = 10_000 });
        for (int i = 0; i < 65; i++)
            for (int j = i + 1; j < 65; j++) CampaignDiplomacy.Get(c, i, j);
        CampaignDiplomacy.Get(c, 63, 64).TradeAgreement = true;
        using (var paused = steps(c).GetEnumerator())
        {
            var tables = c.AiStatecraftTables;
            while (tables.SignedWithRelationCount != -1 && paused.MoveNext()) { }
            Check(!tables.Built && tables.SignedWithRelationCount == -1, "signed relations did not pause");
            CampaignDiplomacy.Get(c, 0, 65).NonAggressionPact = true;
            ensure(c);
            Check(!paused.MoveNext() && tables.GetSignedWith(63) is [64] && tables.GetSignedWith(0) is [65],
                "resumed a stale relation cursor or duplicated a signed relation");
        }

        var shrinking = new AiStatecraft.DailyTables();
        shrinking.ResetNationTables(1500, 650);
        shrinking.SetNationAndStrength(1500, 650, c.Nations[0], 123f);
        shrinking.AddRegionCount(650);
        shrinking.ResetNationTables(45, 80);
        Check(!shrinking.TryGetStrength(1500, out _) && shrinking.GetRegionCount(650) == 0 &&
            shrinking.NationByMapDense[650] is null && !shrinking.ActiveNationDense[1500],
            "retained capacity leaked a retired country or region");
    }
}
