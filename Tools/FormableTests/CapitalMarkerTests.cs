// SPDX-License-Identifier: GPL-3.0-only
using System;
using DealOrForce.Simulation;

internal static class CapitalMarkerTests
{
    [TestSuite("--capital-markers-only", IncludeInDefaultRun = false,
        Description = "Keep capital markers inside the current seat without moving the saved city")]
    public static void Run()
    {
        var world = Fixture();
        var map = world.ProvinceMap;
        var n = world.Nations[0];
        var home = n.CapitalProvinceId;
        var reserve = map.ProvincesOfState(502)[0];
        var foreign = map.ProvincesOfState(503)[0];

        var point = map.CenterOf(home);
        n.CapitalLatitude = point.Latitude + .01f;
        n.CapitalLongitude = point.Longitude - .01f;
        CheckSeat(world, n, home);
        Check(Marker(world, n) == (n.CapitalLatitude, n.CapitalLongitude), "precise point retained");

        (n.CapitalLatitude, n.CapitalLongitude) = map.CenterOf(foreign);
        CheckSeat(world, n, home);
        (n.CapitalLatitude, n.CapitalLongitude) = map.CenterOf(reserve);
        CheckSeat(world, n, home);
        (n.CapitalLatitude, n.CapitalLongitude) = (82f, 35f);
        Check(CityCatalog.ProvinceUnder(map, 82f, 35f) == 0, "offshore fixture");
        CheckSeat(world, n, home);

        n.GovernmentSeatProvinceId = reserve;
        CheckSeat(world, n, reserve);
        n.GovernmentSeatProvinceId = -1;
        Check(Marker(world, n) == (0f, 0f), "absent government");
        n.GovernmentSeatProvinceId = 0;
        Check(world.SetProvinceController(home, (ushort)world.Nations[1].MapIndex), "occupy seat");
        Check(Marker(world, n) == (0f, 0f), "occupied capital");
        Console.WriteLine("PASS capital markers, government seats and identity");
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new InvalidOperationException("Capital marker: " + label);
    }

    private static (float Latitude, float Longitude) Marker(Campaign world, Nation n) =>
        (CapitalCore.EffectiveLatitude(world, n), CapitalCore.EffectiveLongitude(world, n));

    private static void CheckSeat(Campaign world, Nation n, int expected)
    {
        var before = CampaignFingerprint.Of(world);
        var saved = Identity(n);
        var marker = Marker(world, n);
        Check(CityCatalog.ProvinceUnder(world.ProvinceMap, marker.Latitude, marker.Longitude) == expected,
            $"expected #{expected} for {n.Tag} at {marker}");
        Check(saved == Identity(n), "saved identity changed");
        Check(CampaignFingerprint.Of(world) == before, "fingerprint changed");
    }

    private static (string, string, int, int, float, float) Identity(Nation n) =>
        (n.CapitalCityId, n.CapitalName, n.CapitalProvinceId, n.GovernmentSeatProvinceId,
            n.CapitalLatitude, n.CapitalLongitude);

    private static Campaign Fixture()
    {
        var world = new Campaign(42) { ScenarioId = "marker_test" };
        var first = world.AddNation(new Nation { Tag = "A01", MapIndex = 51, Population = 2000 });
        var second = world.AddNation(new Nation { Tag = "A02", MapIndex = 52, Population = 1000 });
        const int width = 64, height = 32;
        var states = new ushort[width * height];
        var owners = new ushort[states.Length];
        for (var k = 0; k < 3; k++)
        {
            var owner = k == 2 ? second : first;
            world.States.Add(new ScenarioState { Id = "reg" + k, MapIndex = 501 + k,
                NationMapIndex = owner.MapIndex, NationId = owner.Tag, Population = 1000 });
            for (var y = 8; y < 24; y++)
            for (var x = 8 + 16 * k; x < 24 + 16 * k; x++)
            {
                states[y * width + x] = (ushort)(501 + k);
                owners[y * width + x] = (ushort)owner.MapIndex;
            }
        }
        world.AttachProvinceTopology(ProvinceTopology.Build(states, owners, width, height, _ => false));
        first.CapitalStateMapIndex = 501;
        first.CapitalProvinceId = world.ProvinceMap.ProvincesOfState(501)[0];
        first.CapitalName = "Old port";
        first.CapitalCityId = "old_port";
        return world;
    }
}
