// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Modding;
using DealOrForce.Simulation;

internal static class Principalities1619Tests
{
    private sealed record Grid(string Original, string Derived, string[] Districts);
    private static readonly Grid Tactical = new(MapCatalog.TacticalId, "world_tactical_1619", new[] { "BAM", "HHL" });
    private static readonly Grid Compact = new(MapCatalog.CompactId, "world_compact_1619", new[]
    {
        "ANS", "BAM", "CLV", "ECHS", "FRG", "FRK", "HHL", "HOZ", "MNS",
        "NAS", "PAD", "SPY", "STR", "SWB", "TRN", "ULC", "WRT", "ZWB", "GNV"
    });

    [TestSuite("--principalities-1619-only", IncludeInDefaultRun = false,
        Description = "Check direct 1619 grids, opening seats, legacy owners, water and German territories")]
    public static void Run()
    {
        var previous = MapCatalog.ActiveMapId;
        try
        {
            var standard = Reference();
            Verify(Tactical, standard);
            Verify(Compact, standard);
        }
        finally
        {
            ScenarioHistory.UseBase();
            ModOverlayPolicy.SetScenarioLayer(null);
            ModOverlayPolicy.Reset();
            MapCatalog.SetActiveMap(previous);
            ProvinceOwnership.ResetCatalog();
        }
    }

    private sealed record Ground(ushort[] Cells, string[] Owners);
    private sealed record Seat(int Province, string City);
    private sealed record Baseline(ushort[] Cells, ushort[] Owners, ushort[] Control,
        WaterAccess[] Water, Dictionary<string, Seat> Seats);

    private static Campaign Open(string map)
    {
        Check(MapCatalog.SetActiveMap(map), "select " + map);
        ProvinceOwnership.ResetCatalog();
        var entry = ScenarioLibrary.Find("1619") ?? throw new InvalidOperationException("1619 not found");
        var world = ScenarioLibrary.Create(entry, 42);
        new ModLoader().ApplyCampaignData(world);
        Check(ScenarioWorldCheck.AttachMap(world, out var error), map + " " + error);
        Check(world.MapId == map && MapCatalog.ActiveMapId == map, "wrong grid " + map);
        return world;
    }

    private static Ground Reference()
    {
        var world = Open(MapCatalog.StandardId);
        var map = world.ProvinceMap;
        var owners = new string[map.ProvinceCount + 1];
        for (int p = 1; p < owners.Length; p++)
            owners[p] = world.NationByMapIndex(map.ProvinceToNation[p])?.Tag;
        return new Ground(map.CellToProvince, owners);
    }

    private static Baseline Capture(Campaign before)
    {
        var ground = before.ProvinceMap;
        var seats = before.Nations.Where(n => n.Movement == null && before.HasOwnedLand(n))
            .ToDictionary(n => n.Tag, n => new Seat(CapitalCore.EffectiveProvinceId(before, n), n.CapitalCityId));
        var water = new WaterAccess[ground.ProvinceCount + 1];
        for (int p = 1; p < water.Length; p++)
            water[p] = Waterfront.OfProvince(ground, p);
        return new Baseline(ground.CellToProvince, ground.ProvinceToNation.ToArray(), before.ProvinceController.ToArray(), water, seats);
    }

    private static void Verify(Grid setup, Ground standard)
    {
        var old = Capture(Open(setup.Original));
        var derived = setup.Derived;
        var tags = setup.Districts;
        var world = Open(derived);
        var start = old.Owners.Length;
        var grid = world.ProvinceMap;
        Check(grid.ProvinceCount == start - 1 + tags.Length, "province count " + derived);
        Check(MapCatalog.MapIdForProvinceCount(derived, grid.ProvinceCount) == derived, "persisted grid " + derived);
        Check(MapCatalog.MapIdForProvinceCount(null, grid.ProvinceCount) != derived, "never infer an edition from the count");
        Cells(grid, old, setup, standard);
        ExistingGround(world, old);
        NewGround(world, start, tags);
        Founding(world);
        Deployment(world);
        Standing(world);
        world.ObserverMode = true;
        world.HumanSeats.Clear();
        foreach (var n in world.Nations) { n.IsHuman = false; n.IsPlayer = false; }
        var failure = ScenarioWorldCheck.Run(world, 7);
        Check(failure == null, derived + " " + failure);
        Standing(world);
        Console.WriteLine($"PASS {derived} {tags.Length} districts and 309 governments after seven days");
    }

    // The Standard grid already includes point corrections such as Ulm.
    private static void Cells(ProvinceTopology map, Baseline old, Grid setup, Ground standard)
    {
        var cells = map.CellToProvince;
        var first = old.Owners.Length;
        var parent = new ushort[setup.Districts.Length];
        Check(cells.Length == old.Cells.Length && cells.Length == standard.Cells.Length, "raster size");
        for (int i = 0; i < cells.Length; i++)
        {
            if (cells[i] == old.Cells[i]) continue;
            var slot = cells[i] - first;
            if ((uint)slot >= (uint)parent.Length || old.Cells[i] == 0)
                throw new InvalidOperationException($"unexpected edit at cell {i}");
            if (parent[slot] == 0) parent[slot] = old.Cells[i];
            Check(parent[slot] == old.Cells[i], $"second parent at cell {i}");
            Check(standard.Owners[standard.Cells[i]] == setup.Districts[slot], $"outside Standard at cell {i}");
        }
        Check(parent.All(p => p > 0), "empty district");
    }

    private static void ExistingGround(Campaign world, Baseline old)
    {
        var grid = world.ProvinceMap;
        for (int p = 1; p < old.Owners.Length; p++)
        {
            // Geneva was represented by two cells inside Constance. The
            // edition gives it a new seat and joins the old cells to CNS.
            if (world.MapId == Compact.Derived && p == 4432)
            {
                var con = world.NationByTag("CNS").MapIndex;
                Check(old.Owners[p] == world.NationByTag("GNV").MapIndex, "old provisional Geneva");
                Check(grid.ProvinceToNation[p] == con && world.ProvinceController[p] == con, "old cell joins Constance");
            }
            else
            {
                Check(grid.ProvinceToNation[p] == old.Owners[p], $"owner #{p}");
                Check(world.ProvinceController[p] == old.Control[p], $"controller #{p}");
            }
            bool sea = Waterfront.OfProvince(grid, p) == WaterAccess.Sea;
            Check(sea == (old.Water[p] == WaterAccess.Sea), $"sea access #{p}");
        }
        ExistingSeats(world, old);
    }

    private static void ExistingSeats(Campaign world, Baseline old)
    {
        foreach (var pair in old.Seats)
        {
            var n = world.NationByTag(pair.Key);
            if (world.MapId == Compact.Derived && pair.Key == "GNV")
            {
                Check(pair.Value.Province == 4432 && CapitalCore.EffectiveProvinceId(world, n) == 10389, "Geneva moved to its own district");
                continue;
            }
            Check(CapitalCore.EffectiveProvinceId(world, n) == pair.Value.Province, "seat " + pair.Key);
            Check(n.CapitalCityId == pair.Value.City, "seat city " + pair.Key);
        }
    }

    private static void NewGround(Campaign world, int start, string[] tags)
    {
        var grid = world.ProvinceMap;
        for (int i = 0; i < tags.Length; i++)
        {
            var n = world.NationByTag(tags[i]) ?? throw new InvalidOperationException(tags[i]);
            int p = start + i;
            Check(grid.ProvinceToNation[p] == n.MapIndex && world.ProvinceController[p] == n.MapIndex, "district " + n.Tag);
            Check(CapitalCore.EffectiveProvinceId(world, n) == p, "new seat " + n.Tag);
            Check(FormableRestorations.Authored(world, n.Tag).Contains(p), "title " + n.Tag);
            Check(Waterfront.OfProvince(grid, p) != WaterAccess.Sea, "false sea " + n.Tag);
        }
    }

    private static void Deployment(Campaign world)
    {
        foreach (var army in world.Armies)
        {
            var country = world.NationById(army.NationId);
            Check(army.ProvinceId > 0 && world.ProvinceMap.ProvinceToNation[army.ProvinceId] == country.MapIndex,
                $"army {army.Id} of {country.Tag} placed outside its territory");
        }
    }

    private static void Founding(Campaign world)
    {
        var rule = FormableNations.Find("german_unification") ?? throw new InvalidOperationException("German unification");
        Check(rule.RequiredTags.Contains("ANS"), "Ansbach must remain a component");
        foreach (var tag in rule.RequiredTags)
            Check(FormableRestorations.Authored(world, tag).Length > 0, "missing component " + tag);
    }

    private static void Standing(Campaign world)
    {
        var countries = world.Nations.Where(n => n.Movement == null && n.Population > 0).ToArray();
        Check(countries.Length == 309, $"{world.MapId} day {world.ElapsedDays} has {countries.Length} governments");
        foreach (var n in countries)
        {
            Check(world.HasOwnedLand(n) && world.StatesOf(n).Length > 0, "no ground " + n.Tag);
            Check(CapitalCore.HasSeat(world, n), "no usable seat " + n.Tag);
            Check(n.Gdp > 0 && n.Market[Commodity.Food].Production > 0, "no economy " + n.Tag);
        }
    }

    private static void Check(bool valid, string message)
    {
        if (!valid) throw new InvalidOperationException(message);
    }
}
