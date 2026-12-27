using System;
using System.Linq;
using System.Reflection;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

/// <summary>
/// The supply trace keeps province lists per campaign. A second world in the same
/// process must not be handed the first world's holders, and tracing the second
/// must not rewrite the lists the first still holds.
/// </summary>
static class LogisticsIsolationTests
{
    static void Check(bool ok, string note)
    { if (!ok) throw new Exception("logistics isolation: " + note); Console.WriteLine("PASS logistics isolation: " + note); }

    public static void Run()
    {
        CheckLogisticsTrace();
        CheckCorridors();
        CheckCorridorYield();
        var first = World(new ushort[] { 0, 10, 10, 11 });
        var second = World(new ushort[] { 0, 11, 12, 10 });
        var firstPrint = CampaignFingerprint.Of(first);
        var secondPrint = CampaignFingerprint.Of(second);

        LogisticsSystem.Tick(first);
        var held = Copy(10, first);
        Check(held.SequenceEqual(new[] { 1, 2 }), "the first campaign records provinces 1 and 2 for flag 10");
        Check(Copy(11, first).SequenceEqual(new[] { 3 }), "the first campaign records province 3 for flag 11");
        Check(LogisticsSystem.ControlledProvinces(second, 10).Count == 0 &&
              LogisticsSystem.ControlledProvinces(second, 11).Count == 0,
            "a second campaign does not observe the first campaign's province lists");

        LogisticsSystem.Tick(second);
        var other = Copy(10, second);
        Check(other.SequenceEqual(new[] { 3 }), "the second campaign records only its own province for flag 10");
        Check(Copy(11, second).SequenceEqual(new[] { 1 }), "the second campaign records province 1 for flag 11");
        Check(Copy(12, second).SequenceEqual(new[] { 2 }), "the second campaign records province 2 for flag 12");
        Check(!held.Intersect(other).Any(), "the two campaigns do not share a province under the same flag");
        Check(Copy(10, first).SequenceEqual(held) && Copy(11, first).SequenceEqual(new[] { 3 }),
            "tracing the second campaign leaves the first campaign's province lists in place");
        Check(!ReferenceEquals(LogisticsSystem.ControlledProvinces(first, 10),
                LogisticsSystem.ControlledProvinces(second, 10)),
            "the lists are separate objects");
        Check(CampaignFingerprint.Of(first) == firstPrint && CampaignFingerprint.Of(second) == secondPrint,
            "reading and tracing these empty orders does not change either fingerprint");
    }

    // The usual route to province 3 is cut. One crossing now reaches it through host 1.
    private static Campaign Bridge()
    {
        var c = ExclaveSupplyTests.Rack();
        c.SetProvinceController(5, 101);
        c.ProvinceMap.AttachCrossings(new[] { new ResolvedCrossing { Id = "transit", From = 1, To = 4 } });
        return c;
    }

    private static void CheckCorridors()
    {
        var c = Bridge();
        c.Nations.Add(new Nation { Id = 2, MapIndex = 102, Tag = "EX2", Population = 2000 });
        var guest = c.Nations[0];
        var host = c.Nations[1];
        var treaty = CampaignDiplomacy.Get(c, 0, 1);
        var random = c.Random.State;
        void Open(bool expected, string reason)
        {
            LogisticsSystem.Tick(c);
            var army = c.Armies[0];
            Check(army.CutOff != expected && (army.SupplyDistance >= 0) == expected &&
                  random == c.Random.State, reason);
        }

        Open(false, "independent neighbours offer no route to nation zero");
        host.SubjectType = "puppet";
        host.OverlordId = guest.Id;
        Open(true, "a subject supplies overlord zero");
        host.OverlordId = 2;
        Open(false, "transferring a subject closes the previous route");
        host.SubjectType = "";
        guest.SubjectType = "puppet";
        guest.OverlordId = host.Id;
        Open(true, "the overlord also supplies its subject");
        guest.SubjectType = "";
        treaty.MilitaryAccessByB = true;
        Open(false, "a grant alone does not open a peacetime supply route");
        var war = new StrategicWar { Id = 1, AttackerId = 0, DefenderId = 2 };
        c.Wars.Add(war);
        Open(true, "a host may supply the guest at war");
        var other = Bridge();
        CampaignDiplomacy.Get(other, 0, 1).MilitaryAccessByB = true;
        treaty.MilitaryAccessByB = false;
        treaty.MilitaryAccessByA = true;
        Open(false, "neither the reverse grant nor a grant in another campaign permits transit");
        GC.KeepAlive(other);
        war.AttackerAllies.Add(host.Id);
        Open(true, "a co-belligerent supplies the guest without a grant");
        host.Population = 0;
        Open(true, "coalition access also covers an ally outside the living roster");
        host.Population = 1_000_000;
        war.AttackerAllies.Clear();
        war.DefenderAllies.Add(host.Id);
        host.SubjectType = "puppet";
        host.OverlordId = 0;
        treaty.MilitaryAccessByB = true;
        Open(false, "a hostile subject cannot supply the guest even with a grant");
        war.Ended = true;
        host.SubjectType = "";
        Open(false, "ended wars do not activate grants");
    }

    private static void CheckCorridorYield()
    {
        var c = Bridge();
        var last = c.Nations[0];
        for (int id = 0; id <= 64; ++id)
        {
            if (id == 1) continue;
            var filler = new Nation { Id = id, MapIndex = 200 + id, Tag = "G" + id, Population = 1000 };
            if (id == 0) c.Nations[0] = filler;
            else c.Nations.Add(filler);
            c.Armies.Add(new Army { Id = 100 + id, NationId = id });
        }
        last.Id = c.Nations.Count;
        c.Nations.Add(last);
        c.Armies[0].NationId = last.Id;
        var previous = Campaign.StageOverdueOverride;
        bool changed = false;
        try
        {
            Campaign.StageOverdueOverride = static () => true;
            foreach (var _ in LogisticsSystem.TickStages(c))
            {
                if (changed || !c.Armies[1].CutOff) continue;
                changed = true;
                c.Nations[1].SubjectType = "puppet";
                c.Nations[1].OverlordId = last.Id;
            }
        }
        finally { Campaign.StageOverdueOverride = previous; }
        Check(changed && !c.Armies[0].CutOff && c.Armies[0].SupplyDistance >= 0,
            "a transfer during a supply yield opens the next group's route immediately");
    }

    private static void CheckLogisticsTrace()
    {
        var wasEnabled = NativeKernelsLoader.EnableLogisticsTrace;
        var wasGrouped = NativeKernelsLoader.EnableLogisticsCoasts;
        var wasUnavailable = NativeKernelsLoader.SimulateUnavailableForTests;
        try
        {
            foreach (var trace in new[] { false, true })
            foreach (var barracks in new[] { false, true })
            {
                var managed = ExclaveSupplyTests.Rack(barracks);
                var selected = ExclaveSupplyTests.Rack(barracks);
                var rng = managed.Random.State;
                foreach (var day in new[] { 0, 3, 6, 9 })
                {
                    foreach (var campaign in new[] { managed, selected })
                    {
                        NativeKernelsLoader.EnableLogisticsCoasts = ReferenceEquals(campaign, selected);
                        NativeKernelsLoader.EnableLogisticsTrace = trace && ReferenceEquals(campaign, selected);
                        NativeKernelsLoader.SimulateUnavailableForTests = wasUnavailable || day == 9;
                        if (day == 3) campaign.SetProvinceController(5, 101);
                        if (day == 6) campaign.SetProvinceController(5, 100);
                        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(campaign, day * 24L);
                        LogisticsSystem.Tick(campaign);
                    }
                    var a = managed.Armies[0];
                    var b = selected.Armies[0];
                    Check(a.CutOff == (day == 3) && a.CutOff == b.CutOff &&
                          a.SupplyDistance == b.SupplyDistance && a.SupplySourceStateMapIndex == b.SupplySourceStateMapIndex &&
                          a.SupplyLevel == b.SupplyLevel && managed.Random.State == rng && selected.Random.State == rng &&
                          CampaignFingerprint.Of(managed) == CampaignFingerprint.Of(selected),
                        $"exclave trace agrees on day {day}, local barracks={barracks}, trace={trace}");
                }
            }
            NativeKernelsLoader.SimulateUnavailableForTests = wasUnavailable;
            NativeKernelsLoader.EnableLogisticsTrace = true;
            if (NativeKernelsLoader.HasCapability(NativeKernelsLoader.CapLogisticsTrace))
                CheckNativeBuffers();
        }
        finally
        {
            NativeKernelsLoader.EnableLogisticsTrace = wasEnabled;
            NativeKernelsLoader.EnableLogisticsCoasts = wasGrouped;
            NativeKernelsLoader.SimulateUnavailableForTests = wasUnavailable;
        }
    }

    private static void CheckNativeBuffers()
    {
        // Directed branches exercise the exact CSR order and first-discovery tie break.
        ushort[] controllers = { 0, 1, 2, 1, 1, 1, 1, 0, ushort.MaxValue };
        var map = Map(new ushort[controllers.Length], controllers);
        map.Neighbors[1] = new[] { 2, 7, 8 };
        map.Neighbors[2] = new[] { 3 };
        map.Neighbors[4] = new[] { 5 };
        map.Neighbors[5] = new[] { 3 };
        var graph = NativeProvinceGraph.ForMap(map);
        Check(graph != null, "native graph is available for a directed supply network");
        var starts = new int[ushort.MaxValue + 2];
        var ordered = new NativeProvinceGraph.SupplyCoast[4];
        int[] coastline = { 4, 8, 1, 2 }, seas = { 1, 2, 1, 0 };
        Check(NativeProvinceGraph.TryLogisticsCoasts(controllers, coastline, seas, starts, ordered,
                out var high, out var slots) && high == ushort.MaxValue && slots == 3 &&
              ordered[starts[1]].Province == 4 && ordered[starts[1] + 1].Province == 1 &&
              ordered[starts[high]].Province == 8 && starts[high + 1] == 4,
            "the coast index preserves order and accepts the highest controller code");
        controllers[8] = 1;
        Check(NativeProvinceGraph.TryLogisticsCoasts(controllers, coastline, seas, starts, ordered,
                out high, out _) && high == 2 && starts[2] - starts[1] == 3 &&
              ordered[starts[1] + 1].Province == 8, "new control regroups the same coastline without stale ranges");
        controllers[8] = ushort.MaxValue;
        var corridors = new[] { 2, 0, 2 };
        var reach = new int[controllers.Length];
        var queue = new int[controllers.Length];
        var basins = new int[3];
        var coasts = new[] {
            new NativeProvinceGraph.SupplyCoast(3, 1), new NativeProvinceGraph.SupplyCoast(4, 1),
            new NativeProvinceGraph.SupplyCoast(5, 2), new NativeProvinceGraph.SupplyCoast(6, 2)
        };
        Check(graph.TryLogisticsNetwork(map, controllers, 1, corridors, 2, new[] { 1, 1 },
            coasts, basins, 1, reach, 7, queue) &&
            reach.SequenceEqual(new[] { 0, 7, 7, 7, 7, 7, 0, 0, 0 }) && basins.SequenceEqual(new[] { 0, 1, 0 }),
            "a corridor opens one basin, never a chain of sea jumps or an uncontrolled province");
        Check(graph.TryLogisticsNetwork(map, controllers, 1, corridors, 3, new[] { 1 },
            coasts, basins, 2, reach, 8, queue) && reach[1] == 8 && reach.Count(mark => mark == 8) == 1,
            "a revoked corridor cannot reuse old reach or harbour stamps");

        // Water and destruction change after the static topology is bound.
        map.WaterByProvince[2] = true;
        map.DestroyedByProvince[5] = true;
        var mark = new int[controllers.Length];
        var distance = new int[controllers.Length];
        var source = new int[controllers.Length];
        foreach (var reverse in new[] { false, true })
        {
            var generation = reverse ? 11 : 10;
            queue[0] = reverse ? 4 : 1;
            queue[1] = reverse ? 1 : 4;
            mark[1] = mark[4] = generation;
            source[1] = 50;
            source[4] = 60;
            Check(graph.TryLogisticsDepots(map, controllers, 1, corridors, 2, queue, 2, mark, generation, distance, source) &&
                  distance[2] == 0 && distance[5] == 0 && distance[3] == 1 &&
                  source[3] == (reverse ? 60 : 50) && mark[7] == 0 && mark[8] == 0,
                $"live masks and initial queue order decide depot ties, reverse={reverse}");
        }
        var saved = (int[])mark.Clone();
        queue[0] = queue[1] = 1;
        Check(!graph.TryLogisticsDepots(map, controllers, 1, corridors, 2, queue, 2, mark, 11, distance, source) &&
              mark.SequenceEqual(saved), "rejected duplicate roots leave existing stamps intact");
        map.AttachCrossings(new[] { new ResolvedCrossing { Id = "supply-crossing", From = 1, To = 6 } });
        Check(!graph.TryLogisticsNetwork(map, controllers, 1, corridors, 2, new[] { 1 }, coasts, basins, 3, reach, 9, queue) &&
              NativeProvinceGraph.ForMap(map).TryLogisticsNetwork(map, controllers, 1, corridors, 2, new[] { 1 },
                  coasts, basins, 3, reach, 9, queue) && reach[6] == 9,
            "a changed crossing rejects the stale graph and the replacement reaches the new neighbour");
    }

    static int[] Copy(int flag, Campaign campaign) =>
        LogisticsSystem.ControlledProvinces(campaign, flag).ToArray();

    static Campaign World(ushort[] owners)
    {
        var states = new ushort[owners.Length];
        for (var province = 1; province < states.Length; province++) states[province] = 1;
        var campaign = new Campaign(61108);
        campaign.Nations.Add(new Nation { Id = 0, MapIndex = 10, Tag = "LOG", Population = 1000 });
        var map = Map(states, (ushort[])owners.Clone());
        typeof(Campaign).GetProperty(nameof(Campaign.ProvinceMap))!.SetValue(campaign, map);
        typeof(Campaign).GetProperty(nameof(Campaign.ProvinceController))!.SetValue(campaign, owners);
        return campaign;
    }

    static ProvinceTopology Map(ushort[] state, ushort[] owner)
    {
        var neighbors = new int[state.Length][];
        for (var i = 0; i < neighbors.Length; i++) neighbors[i] = Array.Empty<int>();
        var constructor = typeof(ProvinceTopology).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single();
        return (ProvinceTopology)constructor.Invoke(new object[]
        {
            new ushort[1], state, owner, new int[state.Length], neighbors, 1, 1
        });
    }
}
