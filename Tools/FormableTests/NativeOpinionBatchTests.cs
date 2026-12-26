// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

internal static class NativeOpinionBatchTests
{
    [TestSuite("--native-opinion-batch-only", Order = 3347, IncludeInDefaultRun = false,
        Description = "Batched opinions, live territorial titles, witness caps, ordered pruning and v1 fallbacks.")]
    public static void Run()
    {
        bool oldDiplomacy = NativeKernelsLoader.EnableDiplomacyDefault;
        bool oldReview = NativeKernelsLoader.EnableOpinionReview;
        bool oldSimulation = NativeKernelsLoader.SimulateUnavailableForTests;
        try
        {
            NativeKernelsLoader.EnableDiplomacyDefault = true;
            NativeKernelsLoader.EnableOpinionReview = true;
            NativeKernelsLoader.SimulateUnavailableForTests = false;
            var available = NativeOpinionReview.SettlementAvailable;
            if (!available && Environment.GetEnvironmentVariable("DOF_REQUIRE_NATIVE_KERNELS") == "1")
                throw new Exception("Missing opinion settlement export. " + NativeKernelsLoader.Diagnostic);
            if (!NativeOpinionTerritory.Available && Environment.GetEnvironmentVariable("DOF_REQUIRE_NATIVE_KERNELS") == "1")
                throw new Exception("Missing territorial dispute export. " + NativeKernelsLoader.Diagnostic);
            if (!NativeOpinionSeaZones.Available && Environment.GetEnvironmentVariable("DOF_REQUIRE_NATIVE_KERNELS") == "1")
                throw new Exception("Missing sea zone export. " + NativeKernelsLoader.Diagnostic);
            if (available) Direct();
            Calendar();
            foreach (int day in new[] { 365, 366, 3650, 73056 }) Weekly(day);
            Titles();
            Harbours();
            Reload();
            NativeKernelsLoader.SimulateUnavailableForTests = true;
            Check(!NativeOpinionReview.SettlementAvailable && !NativeOpinionTerritory.Available &&
                !NativeOpinionSeaZones.Available,
                "unavailability after a successful probe");
            Console.WriteLine($"PASS opinion settlement native={available}");
        }
        finally
        {
            NativeKernelsLoader.EnableDiplomacyDefault = oldDiplomacy;
            NativeKernelsLoader.EnableOpinionReview = oldReview;
            NativeKernelsLoader.SimulateUnavailableForTests = oldSimulation;
        }
    }

    private static void Check(bool success, string why)
    {
        if (!success) throw new Exception("Opinion settlement: " + why);
    }

    private static void Calendar()
    {
        int[] extremes = { int.MinValue, int.MinValue + 1, -6, -1, 0, 1, 6, 365, 73056, int.MaxValue - 1, int.MaxValue };
        foreach (int day in extremes)
        {
            var schedule = new OpinionSystem.WeeklySchedule(day);
            foreach (int a in extremes)
                for (int b = -13; b <= 13; b++)
                    Check(schedule.Includes(a, b) == (unchecked(day + (a + b) % 7) % 7 == 0),
                        "weekly slot across signed remainders and overflow");
        }
    }

    private static Campaign World(int day, int countries)
    {
        var c = new Campaign(20261230);
        DomesticCrisesTests.Day(c, day);
        c.Defines.AiDiplomacyLodMode = "full";
        for (int i = 0; i < countries; i++)
            c.AddNation(new Nation { Tag = $"P{i}", Name = $"P{i}", MapIndex = i + 1,
                Population = 1_000_000, Gdp = 100, Treasury = 100, Stability = .75f,
                Ideology = (i & 1) == 0 ? "liberalism" : "communism", OutputScale = 1 });
        return c;
    }

    private static void Direct()
    {
        const int today = 73056;
        var c = World(today, 3);
        var snapshot = new NativeOpinionReview();
        Check(snapshot.Begin(c, null), "country snapshot");
        foreach (var n in c.Nations) Check(snapshot.Put(n, PoliticsCore.IdeologyOf(n), false), "country input");
        var first = CampaignDiplomacy.Get(c, 0, 1);
        var empty = CampaignDiplomacy.Get(c, 0, 2);
        var repeated = new OpinionReason { Id = "ALLIANCE", Scale = .115f };
        first.Reasons.AddRange(new[] {
            repeated, new OpinionReason { Id = "denounced", GrantedDay = today - 300, ExpiresDay = today + 1 },
            new OpinionReason { Id = "denounced", GrantedDay = today - 299, ExpiresDay = today + 1 },
            new OpinionReason { Id = "removed_by_mod" }, new OpinionReason { Id = "alliance", Scale = .00001f },
            new OpinionReason { Id = "attacked_a_fellow_member", Scale = 3f }, repeated,
            new OpinionReason { Id = "denounced", Scale = float.NaN },
            new OpinionReason { Id = "alliance", ExpiresDay = today }
        });
        var before = first.Reasons.ToArray();
        var rows = new List<(DiplomaticRelation, Nation, Nation)>
        {
            (first, c.Nations[0], c.Nations[1]), (empty, c.Nations[0], c.Nations[2])
        };
        var pairs = new[] { new NativeOpinionReview.Pair { A = 0, B = 1, Base = -.5f },
            new NativeOpinionReview.Pair { A = 0, B = 0, Base = 8f } };
        var results = new float[2];
        NativeOpinionReview.ReasonBatch batch = null;
        var input = new NativeOpinionReview.Settlement(rows, pairs, results);
        Check(!snapshot.TrySettle(ref batch, input, -1, 0) && batch is null, "reject impossible size before allocation");
        Check(!snapshot.TrySettle(ref batch, input, before.Length - 1, 0), "short reason count rejected");
        Check(!snapshot.TrySettle(ref batch, input, before.Length + 1, 0), "trailing reason count rejected");
        Check(!snapshot.TrySettle(ref batch, input, before.Length, 0), "invalid last pair rejected");
        Check(first.Reasons.SequenceEqual(before), "rejection publishes no partial removals");
        pairs[0].Base = -.5f;
        pairs[1].B = 2;
        pairs[1].Base = 8f;
        Check(snapshot.TrySettle(ref batch, input, before.Length, 0), "valid data settled");
        Check(first.Reasons.SequenceEqual(new[] { repeated, before[2], before[4], before[5], repeated }),
            "exact threshold, duplicate references and small surviving reasons");
        Check(pairs[1].Base == 8f && pairs[1].Against == 0f && pairs[1].Support == 0f,
            "empty segment retains sway without inheriting witnesses");
        Check(pairs[0].Against == -90f, "negative witness term kept separately");
    }

    private static void Titles()
    {
        var c = World(73056, 9);
        c.Nations[0].MapIndex = -1;
        c.Nations[1].MapIndex = -1;
        c.Nations[2].MapIndex = 0;
        c.Nations[5].Tag = "ÄBC";
        c.Nations[6].Tag = "äbc";
        var root = new ScenarioState { MapIndex = 10, NationMapIndex = -1 };
        var split = new ScenarioState { MapIndex = 42, ParentMapIndex = 10, NationMapIndex = 0 };
        var third = new ScenarioState { MapIndex = 74, ParentMapIndex = 10, NationMapIndex = 4 };
        var unknown = new ScenarioState { MapIndex = 106, NationMapIndex = 101 };
        c.States.AddRange(new[] { root, split, third, unknown });
        root.Claims.Add("äBc");
        split.CoreTags.Add("P4");
        unknown.Claims.Add("P1");
        c.Homelands[7] = new List<int> { 10 };
        c.Homelands[8] = new List<int> { 42 };
        var index = c.Caches.TerritorialDisputes;

        void Compare(string test)
        {
            var expected = new HashSet<(int, int)>();
            foreach (var state in c.States)
            {
                var owner = c.Nations.FirstOrDefault(n => n.MapIndex == state.NationMapIndex);
                if (owner is null) continue;
                foreach (var n in c.Nations)
                    if (n.Id != owner.Id && TerritorialClaims.TitleOf(c, n, state) != TerritorialTitle.None)
                        expected.Add((n.Id, owner.Id));
            }
            index.WarmForTick(c);
            Check(index.IsActiveFor(c) && index.UsingNative == NativeOpinionTerritory.Available, test + " backend");
            foreach (var a in c.Nations)
                foreach (var b in c.Nations)
                    Check(index.MayHaveDispute(a.Id, b.Id) == expected.Contains((a.Id, b.Id)),
                        $"{test}, {a.Id} -> {b.Id}");
            index.EndTick();
            Check(!index.IsActiveFor(c), test + " ended");
        }

        Compare("duplicate tags and map ids");
        root.Claims[0] = "P3";
        Compare("claim edited in place");
        split.CoreTags = new List<string> { "p1" };
        Compare("same-size cores");
        c.Homelands[7][0] = 106;
        Compare("same-size homeland");
        third.ParentMapIndex = 106;
        Compare("partition origin");
        third.NationMapIndex = 5;
        Compare("ownership changed");
        third.Unclaimed = true;
        Compare("unclaimed land");
        c.Nations[3].Tag = "renamed";
        Compare("renamed claimant");
        c.Nations[0] = new Nation { Id = 0, MapIndex = 101, Tag = "P3" };
        Compare("same-size actor replacement");
        DomesticCrisesTests.Day(c, c.ElapsedDays + 1);
        Compare("unchanged tomorrow");
        NativeKernelsLoader.SimulateUnavailableForTests = true;
        Compare("fallback after native");
        root.NationMapIndex = 0;
        Compare("managed owner transfer");
        NativeKernelsLoader.SimulateUnavailableForTests = false;
        Compare("native after fallback");
    }

    private static void Reload()
    {
        string folder = Path.Combine(Path.GetTempPath(), "dof-opinion-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var c = ExclaveSupplyTests.Rack();
            c.States[0].Claims.Add("EX1");
            c.Homelands[0] = new List<int> { 1003 };
            var original = c.Caches.TerritorialDisputes;
            original.WarmForTick(c);
            Check(original.MayHaveDispute(1, 0) && original.MayHaveDispute(0, 1),
                "claim and homeland before saving");
            SaveSystem.Save(folder, "titles", c, "");
            var restored = SaveSystem.Load(folder, "titles", "");
            Check(restored.Success, "reload " + restored.Warning);
            var copy = restored.Campaign;
            var index = copy.Caches.TerritorialDisputes;
            Check(!ReferenceEquals(original, index), "no shared index after reload");
            var initial = CampaignFingerprint.Of(copy);
            index.WarmForTick(copy);
            foreach (var a in copy.Nations)
                foreach (var b in copy.Nations)
                    Check(index.MayHaveDispute(a.Id, b.Id) == original.MayHaveDispute(a.Id, b.Id),
                        "same titles after reload");
            index.EndTick();
            original.EndTick();
            Check(CampaignFingerprint.Of(copy) == initial, "reindexing leaves the world unchanged");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static void Harbours()
    {
        // Single-pixel islands cross cell, longitude and matrix word boundaries.
        const int width = 720, height = 360, ports = 96;
        var cells = new ushort[width * height];
        var states = new ushort[ports + 1];
        var owners = new ushort[ports + 1];
        var centres = new int[ports + 1];
        var neighbours = new int[ports + 1][];
        neighbours[0] = Array.Empty<int>();
        var c = World(73056, ports + 1);
        c.Nations[ports].MapIndex = 5100;
        for (int i = 1; i <= ports; i++)
        {
            int x = i % 32 == 0 ? 718 : i % 32 * 3;
            centres[i] = (176 + (i - 1) / 32 * 4) * width + x;
            states[i] = owners[i] = cells[centres[i]] = (ushort)i;
            neighbours[i] = Array.Empty<int>();
        }
        var map = (ProvinceTopology)Activator.CreateInstance(typeof(ProvinceTopology),
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
            null, new object[] { cells, states, owners, centres, neighbours, width, height }, null);
        typeof(Campaign).GetProperty(nameof(Campaign.ProvinceMap)).SetValue(c, map);
        typeof(Campaign).GetProperty(nameof(Campaign.ProvinceController)).SetValue(c, owners.Clone());
        typeof(Campaign).GetProperty(nameof(Campaign.ProvinceOccupation)).SetValue(c, new float[ports + 1]);
        c.Defines.AiInvasionSearchDegrees = 15f;
        c.Defines.WitnessNearKm = 0f;
        var lanes = SeaLanes.Harbours(map);
        Check(lanes.Province.Length >= 65, "multiword harbour fixture");

        AiStatecraft.SeaZonePairs Verify(string test)
        {
            var actual = AiStatecraft.AcquireDiplomaticLod(c).SeaZoneNeighbors;
            Check(actual.Projected == NativeOpinionSeaZones.Available, test + " backend");
            var expected = new HashSet<long>();
            for (int i = 0; i < lanes.Province.Length; i++)
                for (int j = i + 1; j < lanes.Province.Length; j++)
                {
                    if (lanes.Basin[i] < 0 || lanes.Basin[i] != lanes.Basin[j] ||
                        NavalOperations.Distance(lanes.Latitude[i], lanes.Longitude[i],
                            lanes.Latitude[j], lanes.Longitude[j]) > c.Defines.AiInvasionSearchDegrees) continue;
                    var a = c.NationByMapIndex(c.ProvinceController[lanes.Province[i]]);
                    var b = c.NationByMapIndex(c.ProvinceController[lanes.Province[j]]);
                    if (a is null || b is null || a == b) continue;
                    expected.Add(((long)Math.Min(a.Id, b.Id) << 32) | (uint)Math.Max(a.Id, b.Id));
                }
            Check(expected.Count > 0 && actual.Count == expected.Count && actual.SetEquals(expected) &&
                expected.All(actual.Contains), test + " exact port pairs");
            return actual;
        }

        var before = Verify("initial ports");
        var preserved = before.ToArray();
        c.SetProvinceController(1, 5100);
        Verify("sparse occupier");
        c.SetProvinceController(2, 5200);
        Verify("unknown occupier");
        c.SetProvinceController(3, 5100);
        Verify("one country controls two ports");
        c.Defines.AiInvasionSearchDegrees = 14.99f;
        Verify("changed radius");
        NativeKernelsLoader.SimulateUnavailableForTests = true;
        c.SetProvinceController(1, 1);
        Verify("managed release");
        NativeKernelsLoader.SimulateUnavailableForTests = false;
        c.SetProvinceController(2, 2);
        c.SetProvinceController(3, 3);
        c.Defines.AiInvasionSearchDegrees = 15f;
        Check(Verify("restored ports").SetEquals(preserved) && before.SetEquals(preserved),
            "retained snapshot remains immutable");

        var sparse = new AiStatecraft.SeaZonePairs(new[] { 4, int.MaxValue }, 2);
        sparse.Add(0, 1);
        sparse.Complete(false);
        Check(sparse.Contains((4L << 32) | int.MaxValue), "sparse country ids use managed storage");
    }

    private static void Weekly(int day)
    {
        static void Fill(Campaign c)
        {
            int today = c.ElapsedDays;
            for (int a = 0; a < c.Nations.Count; a++)
                for (int b = a + 1; b < c.Nations.Count; b++)
                {
                    var r = CampaignDiplomacy.Get(c, a, b);
                    r.Opinion = -999f;
                    if ((a + 3 * b) % 5 == 0) continue;
                    r.SwayOpinion = (a - b) * .037f;
                    r.Reasons.Add(new OpinionReason { Id = "alliance", Stacks = a % 4, Scale = .55f });
                    r.Reasons.Add(new OpinionReason { Id = "denounced", GrantedDay = today - 299, ExpiresDay = today + b % 3 });
                    r.Reasons.Add(new OpinionReason { Id = "attacked_a_fellow_member", Scale = 3f });
                    r.Reasons.Add(new OpinionReason { Id = "absent_reason" });
                    r.Reasons.Add(new OpinionReason { Id = "shared_border", Scale = (b & 1) == 0 ? -1f : .002f });
                }
        }
        var a = World(day, 84);
        var b = World(day, 84);
        Fill(a);
        Fill(b);
        var random = a.Random.State;
        NativeKernelsLoader.SimulateUnavailableForTests = true;
        var expectedYields = OpinionSystem.TickStages(a).Count();
        NativeKernelsLoader.SimulateUnavailableForTests = false;
        Check(OpinionSystem.TickStages(b).Count() == expectedYields, "same suspension boundaries");
        foreach (var (key, left) in a.Relations)
        {
            var right = b.Relations[key];
            Check(BitConverter.SingleToInt32Bits(left.Opinion) == BitConverter.SingleToInt32Bits(right.Opinion)
                && left.Reasons.Select(t => (t.Id, t.ExpiresDay, t.Stacks)).SequenceEqual(
                    right.Reasons.Select(t => (t.Id, t.ExpiresDay, t.Stacks))),
                $"day {day}, pair {left.A}/{left.B}");
        }
        Check(random == a.Random.State && random == b.Random.State, "no random draws");
    }
}
