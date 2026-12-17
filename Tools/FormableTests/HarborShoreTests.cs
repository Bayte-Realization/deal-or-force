using System;
using System.Collections.Generic;
using DealOrForce.Presentation;
using DealOrForce.Simulation;
using Site = DealOrForce.Presentation.CityMiniatureLayout.Placement;

public static class HarborShoreTests
{
    [TestSuite("--harbor-shore-only", Order = 3145, IncludeInDefaultRun = false,
        Description = "Quay placement on a bay, at the date line, in a channel and next to a foreign waterfront")]
    public static void Run()
    {
        var map = Chart();
        Check(MathF.Abs(HarborShore.Land(map, 54.375f, 18.625f) - .5f) < .001f,
            "the middle of a straight beach has equal land and water coverage");
        Check(MathF.Abs(HarborShore.Land(map, 30, -180) - .5f) < .001f &&
              HarborShore.Land(map, 30, -180) == HarborShore.Land(map, 30, 180),
            "the smoothed coast interpolates across the date line");

        foreach (bool smooth in new[] { false, true })
        {
            OpenBay(map, smooth);
            AcrossDateLine(map, smooth);
            Channel(map, smooth);
            ForeignWaterfront(map, smooth);
            Inland(map, smooth);
        }
    }

    // Eight cells per degree. Keep each strip in its own administrative region
    // and prevent automatic subdivisions from introducing accidental borders.
    private static ProvinceTopology Chart()
    {
        const int width = 360 * 8, height = 180 * 8;
        var states = new ushort[width * height];
        var owners = new ushort[states.Length];
        void Land(ushort region, double west, double east, double south, double north)
        {
            for (int y = (int)((90 - north) * 8); y < (90 - south) * 8; ++y)
            for (int x = (int)((180 + west) * 8); x < (180 + east) * 8; ++x)
            {
                int cell = y * width + x % width;
                states[cell] = region;
                owners[cell] = region;
            }
        }

        // A Baltic-sized bay with two uneven headlands and a low offshore island.
        Land(1, 17.375, 19.875, 53.375, 54.375);
        Land(1, 17.375, 18.125, 54.375, 54.75);
        Land(1, 19.25, 19.875, 54.375, 54.625);
        Land(2, 18.75, 19.0, 54.75, 54.875);
        Land(3, 178.875, 180.125, -1, 1);
        Land(4, 179, 180, 29, 31);
        // Channel and barrier island. Open sea beyond the island is reachable
        // within the search radius but is not the town's waterfront.
        Land(5, 38.5, 40, 59, 61);
        Land(6, 40.25, 40.375, 59, 61);
        Land(7, -1.5, 0, 59, 61);
        Land(8, 0, .125, 59, 61);
        Land(9, -101, -99, -1, 1);
        return ProvinceTopology.Build(states, owners, width, height, _ => false,
            new ProvinceBuildProfile(CellsPerProvince: 4096));
    }

    private static Site Town(float lat, float lon, float bearing) =>
        new(0, CityMiniatureLayout.ChunkIndexOf(lat, lon), CityMiniatureKind.PortHarbor,
            lat, lon, .16f, MathF.Cos(lat * MathF.PI / 180), .01f, bearing, 1);

    private static void OpenBay(ProvinceTopology map, bool smooth)
    {
        var town = Town(54.12f, 18.625f, MathF.PI);
        int province = CityCatalog.ProvinceUnder(map, town.Latitude, town.Longitude);
        var fit = HarborShore.Fit(map, town, null, out var before, smooth);
        Check(before.WetEnds == 0 && fit.WetEnds == 4 && fit.DryPads == 5,
            $"an inland anchor reaches the bay, both piers wet and apron dry (smooth={smooth})");
        Check(fit == HarborShore.Fit(map, town, null, out var again, smooth) && before == again &&
              province > 0 && CityCatalog.ProvinceUnder(map, fit.Latitude, fit.Longitude) == province,
            "repeatable fit in the original province");

        // Independent chart check. Resolve the actual globe basis onto local north,
        // then test points on the warehouse, container yard and both outer piers.
        var (x, y, _, _) = CityMiniatureLayout.GlobeBasisColumns(
            fit.Latitude, fit.Longitude, fit.Bearing, town.FootprintDeg);
        float degrees = HarborShore.ModelScale * 180 / (5 * MathF.PI * MathF.Cos(fit.Latitude * MathF.PI / 180));
        float Latitude(float across, float inland) => fit.Latitude + (x.Y * across + y.Y * inland) * degrees;
        const float beach = 54.375f;
        Check(Latitude(-.28f, .12f) < beach && Latitude(-.4f, -.278f) < beach && Latitude(.3f, -.1f) < beach,
            "warehouse, container stack and crane track sit on dry land");
        Check(Latitude(-.35f, -.7f) > beach && Latitude(.30f, -.58f) > beach,
            "the outer jetty and lifting point project into the water");
        Check(HarborShore.Fit(map, town, new HashSet<int> { province }, out var blocked, smooth) == blocked,
            "a destroyed town gets no new berth");
    }

    private static void AcrossDateLine(ProvinceTopology map, bool smooth)
    {
        var town = Town(0, 179.85f, MathF.PI / 2);
        var fit = HarborShore.Fit(map, town, null, out _, smooth);
        Check(fit.Longitude >= -180 && fit.Longitude < -179.875f &&
              fit.WetEnds == 4 && fit.DryPads == 5 &&
              CityCatalog.ProvinceUnder(map, fit.Latitude, fit.Longitude) ==
              CityCatalog.ProvinceUnder(map, town.Latitude, town.Longitude),
            "a quay can cross 180 degrees without crossing into the sea or another province");
    }

    private static void Channel(ProvinceTopology map, bool smooth)
    {
        var town = Town(60, 39.75f, MathF.PI / 2);
        var fit = HarborShore.Fit(map, town, null, out _, smooth);
        // Independently project the -Y axis into longitude at latitude 60.
        float East(float seaward) => fit.Longitude + MathF.Sin(fit.Bearing) * seaward *
            town.FootprintDeg * HarborShore.FootprintScale * HarborShore.ModelScale / town.LongitudeScale;
        Check(fit.Longitude < 40 && fit.DryPads == 5 && fit.WetEnds == 4 &&
              East(.16f) < 40 && East(.64f) > 40 && East(.76f) < 40.25f,
            "the quay uses the near bank and the pier ends in the channel before the barrier island");
    }

    private static void ForeignWaterfront(ProvinceTopology map, bool smooth)
    {
        var town = Town(60, -.01f, MathF.PI / 2);
        var fit = HarborShore.Fit(map, town, null, out _, smooth);
        int home = CityCatalog.ProvinceUnder(map, town.Latitude, town.Longitude);
        Check(home != 0 && home != CityCatalog.ProvinceUnder(map, 60, .06f) &&
              CityCatalog.ProvinceUnder(map, fit.Latitude, fit.Longitude) == home,
            "a dry berth in a neighbouring province does not qualify");
    }

    private static void Inland(ProvinceTopology map, bool smooth)
    {
        var town = Town(0, -100, 0);
        var fit = HarborShore.Fit(map, town, null, out var before, smooth);
        Check(fit == before && fit.WetEnds == 0 && fit.DryPads == 5,
            "unbroken land gives no spurious improvement");
    }

    private static void Check(bool ok, string description)
    {
        if (!ok) throw new InvalidOperationException("Harbor shore: " + description);
        Console.WriteLine("PASS harbor-shore: " + description);
    }
}
