using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

static class ControlTallyTests
{
    static void Check(bool success, string label)
    {
        if (!success) throw new Exception("FAIL control tally: " + label);
        Console.WriteLine("PASS control tally: " + label);
    }

    [TestSuite("--control-tally-only", Phase = ArmySuitePhase.PreCampaign)]
    public static void Run()
    {
        var old = (NativeProvinceGraph.ControlTallyEnabled, NativeKernelsLoader.SimulateUnavailableForTests);
        try
        {
            NativeKernelsLoader.SimulateUnavailableForTests = false;
            NativeProvinceGraph.ControlTallyEnabled = false;
            var managed = Verify(false);
            NativeProvinceGraph.ControlTallyEnabled = true;
            NativeKernelsLoader.SimulateUnavailableForTests = true;
            var absent = Verify(false);
            Check(managed == absent, "an unavailable library keeps every managed count");
            NativeKernelsLoader.SimulateUnavailableForTests = false;
            var native = NativeKernelsLoader.EnableWartimeGraphDefault &&
                NativeKernelsLoader.TryOptionalExport(NativeKernelsLoader.CapWartimeGraph, "dof_control_tally_v1", out _);
            Check(native || Environment.GetEnvironmentVariable("DOF_REQUIRE_NATIVE_KERNELS") != "1",
                native ? "native control census available" : "older library can use managed counts");
            Check(Verify(native) == managed, "all control modes agree across changes to the same map");
        }
        finally
        {
            (NativeProvinceGraph.ControlTallyEnabled, NativeKernelsLoader.SimulateUnavailableForTests) = old;
        }
    }

    static ulong Verify(bool native)
    {
        var c = AdvanceTargetTests.Fixture();
        var map = c.ProvinceMap;
        var war = c.Wars[0];
        c.Nations.Add(new Nation { Id = 2, MapIndex = 502, Tag = "RT2" });
        c.Nations.Add(new Nation { Id = 3, MapIndex = ushort.MaxValue, Tag = "RT3" });
        c.Nations.Add(new Nation { Id = 4, MapIndex = 500, Tag = "RT4" });
        for (int p = 1; p <= map.ProvinceCount; p++)
        {
            map.ProvinceToState[p] = 77;
            var owner = (ushort)(p == 14 ? 500 : p == 29 ? 501 : 502);
            map.ProvinceToNation[p] = owner;
            c.SetProvinceController(p, owner);
        }
        c.MarkMapChanged();
        RegionControl Post() => ControlTally.World(c, 500, 77);
        Check(Post() is { Provinces: 1, Held: 1, Bordered: 0 }, "one region split three ways starts with no hostile contact");
        Check(native ? c.ControlTallyTables.NativeBuffers is not null && c.ControlTallyTables.HostileByFlag.Length == 0
                     : c.ControlTallyTables.HostileByFlag.Length > 0, "requested control census ran");
        map.AttachCrossings(new[] { new ResolvedCrossing { Id = "tally", From = 14, To = 29 } });
        Check(Post().Bordered == 1, "same-day crossing gives a held post a hostile neighbour");
        map.AttachCrossings(Array.Empty<ResolvedCrossing>());
        Check(Post().Bordered == 0, "removing the crossing drops its border immediately");
        map.ProvinceToNation[14] = 502;
        c.InvalidateStateIndex();
        Check(Post().Provinces == 0, "an ownership-only revision drops the former owner's last post");
        map.ProvinceToNation[14] = 500;
        c.InvalidateStateIndex();
        Check(Post().Held == 1, "restoring ownership returns the post without a controller change");
        c.SetProvinceController(15, 501);
        Check(Post().Bordered == 1, "a captured neighbour counts immediately");
        var other = AdvanceTargetTests.Fixture();
        Check(ControlTally.World(other, 500, 77).Provinces == 0 && Post().Bordered == 1,
            "another campaign sharing the same map flags keeps separate counts");
        c.SetProvinceController(14, 501);
        Check(Post() is { Provinces: 1, Held: 0, Bordered: 0 }, "an occupied post cannot be a held frontier");
        c.SetProvinceController(14, 500);
        war.Ended = true;
        c.MarkWarsChanged();
        Check(Post().Bordered == 0, "an empty roster forgets all wartime neighbours");
        war.Ended = false;
        war.AttackerAllies.Add(2);
        war.AttackerAllies.Add(999999);
        war.DefenderAllies.Add(3);
        war.DefenderAllies.Add(4);
        var second = new StrategicWar { Id = 891, AttackerId = 3, DefenderId = 2 };
        c.Wars.Add(second);
        c.MarkWarsChanged();

        var random = new Random(20261226);
        ushort[] flags = { 0, 500, 501, 502, ushort.MaxValue };
        ushort[] regions = { 0, 77, 78, 900, ushort.MaxValue };
        var reference = new Dictionary<int, RegionControl>();
        int checks = 0;
        ulong hash = 14695981039346656037;
        for (int round = 0; round < 48; round++)
        {
            for (int p = 1; p <= map.ProvinceCount; p++)
            {
                map.ProvinceToNation[p] = flags[random.Next(flags.Length)];
                map.ProvinceToState[p] = regions[random.Next(regions.Length)];
                c.SetProvinceController(p, random.Next(3) == 0 ? map.ProvinceToNation[p] : flags[random.Next(flags.Length)]);
            }
            c.MarkMapChanged();
            second.Ended = (round & 1) != 0;
            if (round % 3 == 0) war.AttackerAllies.Add(2);
            else war.AttackerAllies.Remove(2);
            c.MarkWarsChanged();
            foreach (var owner in c.Nations.Take(4))
            {
                var enemies = new HashSet<ushort>();
                foreach (var active in c.Wars.Where(item => !item.Ended))
                foreach (bool attacking in new[] { true, false })
                {
                    if (!active.Side(attacking).Any(id => c.NationById(id)?.MapIndex == owner.MapIndex)) continue;
                    foreach (var id in active.Side(!attacking))
                        if (c.NationById(id) is { } enemy && enemy.MapIndex != owner.MapIndex)
                            enemies.Add((ushort)enemy.MapIndex);
                }
                ControlTally.Of(c, owner, enemies, reference);
                foreach (int region in regions)
                {
                    var expected = reference.GetValueOrDefault(region);
                    var actual = ControlTally.World(c, owner.MapIndex, region);
                    if (expected.Provinces != actual.Provinces || expected.Held != actual.Held ||
                        expected.Bordered != actual.Bordered)
                        throw new Exception($"FAIL control tally: round {round}, flag {owner.MapIndex}, region {region}");
                    uint row = (uint)(actual.Provinces | (actual.Held << 8) | (actual.Bordered << 16));
                    hash = unchecked((hash ^ row) * 1099511628211UL);
                    checks++;
                }
            }
        }
        Check(checks == 960 && (!native || c.ControlTallyTables.HostileByFlag.Length == 0),
            "960 owner-region rows agree with the independent per-country count");
        return hash;
    }
}
