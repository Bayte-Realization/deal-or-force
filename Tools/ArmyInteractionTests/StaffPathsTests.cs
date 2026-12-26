using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

static class StaffPathsTests
{
    static void Check(bool success, string label)
    {
        if (!success) throw new Exception("FAIL staff paths: " + label);
        Console.WriteLine("PASS staff paths: " + label);
    }

    // Ordinary queue as an independent reference. The first path is chosen by
    // adjacency order, so compare parent links and the full visited prefix.
    static int[] Expected(ProvinceTopology map, ushort[] control, bool[] access, int root, int goal,
        int generation, int[] marks, int[] links)
    {
        var queue = new Queue<int>();
        var seen = new List<int> { root };
        queue.Enqueue(root);
        marks[root] = generation;
        links[root] = root;
        while (queue.TryDequeue(out var current) && (goal == 0 || marks[goal] != generation))
        {
            foreach (var next in map.Neighbors[current])
            {
                if (marks[next] == generation || control[next] >= access.Length || !access[control[next]] ||
                    map.IsWater(next)) continue;
                seen.Add(next);
                queue.Enqueue(next);
                marks[next] = generation;
                links[next] = goal == 0 ? root : current;
            }
        }
        return seen.ToArray();
    }

    static int Compare(ProvinceTopology map, ushort[] control, bool[] access, int root, int goal, int generation)
    {
        var seen = new int[control.Length];
        var links = new int[control.Length];
        if ((generation & 1) != 0 && root != 5) { seen[5] = generation; links[5] = 5; }
        var originalSeen = (int[])seen.Clone();
        var originalLinks = (int[])links.Clone();
        var expected = Expected(map, control, access, root, goal, generation, originalSeen, originalLinks);
        if (!NativeProvinceGraph.TryStaffFlood(map, control, access, root, goal, generation, seen, links, out var actual) ||
            !actual.SequenceEqual(expected) || !seen.SequenceEqual(originalSeen) || !links.SequenceEqual(originalLinks))
            throw new Exception($"FAIL staff paths: {root} to {goal}, search {generation}");
        return links[goal];
    }

    [TestSuite("--staff-paths-only", Phase = ArmySuitePhase.PreCampaign)]
    public static void Run()
    {
        ReopenedCorridors();
        ReopenedRearCrossing();
        var old = (NativeProvinceGraph.StaffPathsEnabled, NativeKernelsLoader.SimulateUnavailableForTests);
        try
        {
            var map = FriendlyRouteSearchTests.Map();
            var control = (ushort[])map.ProvinceToNation.Clone();
            var access = new bool[502];
            access[500] = true;
            var marks = new int[control.Length];
            var links = new int[control.Length];
            bool Rejected(int gen = 1) => !NativeProvinceGraph.TryStaffFlood(map, control, access, 1, 4,
                gen, marks, links, out var visited) && visited.IsEmpty &&
                marks.All(v => v == 0) && links.All(v => v == 0);
            NativeProvinceGraph.StaffPathsEnabled = false;
            Check(Rejected(), "disabled path leaves scratch intact");
            NativeProvinceGraph.StaffPathsEnabled = true;
            NativeKernelsLoader.SimulateUnavailableForTests = true;
            Check(Rejected(), "unavailable library leaves scratch intact");
            NativeKernelsLoader.SimulateUnavailableForTests = false;
            if (!NativeKernelsLoader.EnableWartimeGraphDefault ||
                !NativeKernelsLoader.TryOptionalExport(NativeKernelsLoader.CapWartimeGraph, "dof_staff_paths_v1", out _))
            {
                Check(Rejected() && Environment.GetEnvironmentVariable("DOF_REQUIRE_NATIVE_KERNELS") != "1",
                    "optional export unavailable, staff uses the managed search");
                return;
            }

            Check(Rejected(0), "invalid generation rejected before any write");
            int count = 0;
            foreach (bool reversed in new[] { false, true })
            foreach (bool isolated in new[] { false, true })
            {
                var fixture = FriendlyRouteSearchTests.Map(reversed, isolated: isolated);
                fixture.Neighbors[6] = new[] { 7 }; // authored one-way link
                for (int pass = 0; pass < 16; pass++)
                {
                    fixture.WaterByProvince[4] = (pass & 1) != 0;
                    fixture.DestroyedByProvince[3] = (pass & 2) != 0;
                    access[501] = (pass & 4) != 0;
                    control[2] = (ushort)((pass & 8) != 0 ? ushort.MaxValue : 501);
                    for (int start = 1; start <= 8; start++)
                    for (int end = 0; end <= 8; end++)
                    {
                        if (fixture.IsWater(start)) continue;
                        Compare(fixture, control, access, start, end, ++count);
                    }
                }
            }
            Check(count == 4032, "ordered routes and donor labels agree on all 4032 live-mask searches");

            access[501] = true;
            control[2] = 500;
            int before = Compare(map, control, access, 1, 7, 2);
            map.AttachCrossings(new[] { new ResolvedCrossing { Id = "staff", From = 1, To = 7 } });
            int bridged = Compare(map, control, access, 1, 7, 4);
            map.AttachCrossings(Array.Empty<ResolvedCrossing>());
            int removed = Compare(map, control, access, 1, 7, 6);
            Check(before != 1 && bridged == 1 && removed != 1, "adding and removing crossings refreshes the ordered graph");
        }
        finally
        {
            (NativeProvinceGraph.StaffPathsEnabled, NativeKernelsLoader.SimulateUnavailableForTests) = old;
        }
    }

    static void ReopenedCorridors()
    {
        var (world, _) = MarchContinuityTests.World();
        var map = world.ProvinceMap;
        var war = world.Wars[0];
        world.SetProvinceController(5, 502);
        FrontDisengagement.SelectionContext Staff() =>
            FrontDisengagement.SelectionContext.Obtain(world, war, 0, 7);
        using (var blocked = Staff())
        {
            Check(blocked.Route(3).Length == 0, "a neutral transit state blocks the forward march");
            blocked.BeginHole(6);
            Check(blocked.Route(3).Length == 0 && blocked.Route(2).Length == 0,
                "reusing an exhausted search and probing a second origin both refuse the crossing");
            map.AttachCrossings(new[] { new ResolvedCrossing { Id = "reopen", From = 3, To = 7 } });
            Check(!blocked.Matches(world, war, 0), "a new bridge invalidates a live selection");
        }
        using (var bridged = Staff())
        {
            Check(bridged.Route(3).SequenceEqual(new[] { 7 }),
                "a pooled search discards disconnected labels when a bridge opens");
            map.AttachCrossings(Array.Empty<ResolvedCrossing>());
            Check(!bridged.Matches(world, war, 0), "removing a bridge invalidates a live selection");
        }
        var access = CampaignDiplomacy.Get(world, 0, 2);
        using (var barred = Staff())
        {
            Check(barred.Route(3).Length == 0, "the route closes without the bridge");
            access.MilitaryAccessByB = true;
            Check(!barred.Matches(world, war, 0), "a new right of passage invalidates the live search");
        }
        using (var permitted = Staff())
        {
            Check(permitted.Route(3).SequenceEqual(new[] { 4, 5, 6, 7 }),
                "the ordinary land route opens under the new permission");
            access.MilitaryAccessByB = false;
            Check(!permitted.Matches(world, war, 0), "a revoked grant invalidates the live search");
        }
        using var closed = Staff();
        Check(closed.Route(3).Length == 0, "revocation closes the corridor again");
    }

    static void ReopenedRearCrossing()
    {
        var (world, unit) = MarchContinuityTests.World();
        var war = world.Wars[0];
        world.SetProvinceController(5, 502);
        unit.Route.Clear();
        unit.PlannedRoute.Clear();
        unit.OrderKind = ArmyOrder.DefendFront;
        unit.OrderProvinceId = -1;
        unit.MoveProgress = 0;
        FrontManager.Balance(world, war);
        var hits = FrontManager.QuietFrontCacheHits(world);
        FrontManager.Balance(world, war);
        Check(!unit.IsMoving && FrontManager.QuietFrontCacheHits(world) > hits,
            "an unchanged blocked posting can be reused");
        // The crossing joins two rear provinces. The front post and all
        // immediate neighbours of that post are unchanged.
        world.ProvinceMap.AttachCrossings(new[] { new ResolvedCrossing { Id = "rear", From = 3, To = 6 } });
        FrontManager.Balance(world, war);
        Check(unit.OrderProvinceId == 7 && unit.Route.SequenceEqual(new[] { 6, 7 }),
            "the staff retries a blocked march when a rear crossing opens");
    }
}
