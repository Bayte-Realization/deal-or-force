// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using DealOrForce.Simulation;

internal static class DistrictOpeningTests
{
    private static readonly string[] Industry = { "Chromium", "Manganese", "Nickel", "Phosphates", "Potash", "Rubber" };
    private static readonly string[] Later = { "Graphite", "NobleGases", "PlatinumMetals", "Tungsten" };
    private static readonly string[] Modern = { "Cobalt", "Gallium", "Lithium", "Silica", "Titanium" };

    [TestSuite("--district-transition-only", IncludeInDefaultRun = false,
        Description = "Resource districts follow actual market openings and survive saves without replenishment")]
    public static void Run()
    {
        try
        {
            Layers();
            Advance(Open(1619));
            Restoration(Open(1854));
            foreach (var year in new[] { "1986", "2024" })
            {
                var world = ScenarioLibrary.Create(ScenarioLibrary.Find(year), 42);
                Check(world.ScenarioFlags?.Contains(ScenarioWorld.OpensResourceDistricts) != true, year + " opt in");
                Check(world.HistoricalEra?.Districts == null, year + " altered");
            }
        }
        finally { ScenarioHistory.UseBase(); }
        Console.WriteLine("PASS resource openings");
    }

    private static Campaign Open(int year)
    {
        var id = year.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var world = ScenarioLibrary.Create(ScenarioLibrary.Find(id), 42);
        Check(ScenarioWorldCheck.AttachMap(world, out var error), "map " + error);
        Check(world.HistoricalEra.Districts != null, id + " no plan");
        return world;
    }

    private static void Advance(Campaign world)
    {
        var existing = new[] { "Coal", "Fish", "Cotton" }.ToDictionary(id => id, id => Amount(world, id));
        Check(existing.Values.All(v => v > 0), "opening supplies");
        Week(world, 1720);
        Week(world, 1815);
        Week(world, 1819);
        Check(world.HistoricalEra.Id == "revolutions", "year lower bound");
        Check(Industry.All(id => Amount(world, id) == 0), "premature industry");
        OpenStep(world, 1875, Industry);
        OpenStep(world, 1905, Later);
        Week(world, 1925);
        OpenStep(world, 1960, Modern);
        foreach (var (id, value) in existing)
            Check(Amount(world, id) == value, id + " changed");
    }

    private static void OpenStep(Campaign world, int year, string[] ids)
    {
        Week(world, year);
        Check(world.HistoricalEra.Transition == 0, "entry day " + year);
        foreach (var id in ids) Check(Amount(world, id) == 0, id + " on entry");
        Week(world, year);
        Check(world.HistoricalEra.Transition is > 0 and < 1, "first weekly share " + year);
        var released = ids.ToDictionary(id => id, id => Amount(world, id));
        foreach (var (id, value) in released) Check(value > 0, id + " not released");
        LateModernEra.Tick(world);
        Week(world, year);
        foreach (var (id, value) in released)
            Check(value == Amount(world, id), id + " multiplied");
    }

    private static void Restoration(Campaign world)
    {
        var initial = Amount(world, "Potash");
        Check(initial > 0, "industrial start");
        Week(world, 1905);
        var pending = Copy(world);
        Week(world, 1905);
        Week(pending, 1905);
        var platinum = Amount(world, "PlatinumMetals");
        Check(platinum > 0 && platinum == Amount(pending, "PlatinumMetals"), "saved first week");
        foreach (var r in world.States) r.ResourceDeposits.Remove(Good("PlatinumMetals"));
        var spent = Copy(world);
        Week(spent, 1925);
        Week(spent, 1925);
        Check(Amount(spent, "PlatinumMetals") == 0, "replenished a removed deposit");
        Check(Amount(spent, "Potash") == initial, "replaced opening potash");
        world.ScenarioFlags.Remove(ScenarioWorld.OpensResourceDistricts);
        var old = Copy(world);
        Check(old.HistoricalEra.Districts == null, "legacy opt in");
        Week(old, 1925);
        Week(old, 1960);
        Week(old, 1960);
        Check(Amount(old, "Cobalt") == 0, "legacy deposit migration");
    }

    private static Campaign Copy(Campaign world)
    {
        var bytes = SaveSystem.ExportNetworkSnapshot(world, "districts");
        var copy = SaveSystem.ImportNetworkSnapshot(bytes, "districts");
        Check(copy.Success, "restore " + copy.Warning);
        return copy.Campaign;
    }

    private static void Week(Campaign c, int year)
    {
        c.RestoreRuntimeState(new GameDate(year, 1, 1), c.ElapsedDays + 7, true, c.Random.State,
            c.Player.Id, null, 0, 1, c.MapRevision, true, null, null, null, null);
        LateModernEra.Tick(c);
    }

    private static double Amount(Campaign c, string id)
    {
        var good = Good(id);
        return c.States.Sum(r => (double)r.ResourceDeposits.GetValueOrDefault(good));
    }

    private static Commodity Good(string id) =>
        CommodityCatalog.TryParse(id, out var good) ? good : throw new Exception(id);

    private static void Layers()
    {
        var fields = new Dictionary<string, Dictionary<Commodity, float>>(StringComparer.OrdinalIgnoreCase);
        void Overlay(string rows)
        {
            using var doc = JsonDocument.Parse("{\"market_potential\":" + rows + "}");
            HistoricalResourceGround.MergeMarkets(fields, doc.RootElement);
        }
        Overlay("{\"x\":{\"Potash\":1,\"Rubber\":2},\"y\":{\"Potash\":1}}");
        Overlay("{\"X\":{\"Nickel\":3,\"Rubber\":-2,\"Potash\":0},\"y\":{}}");
        Check(fields.Count == 1 && fields["x"][Good("Nickel")] == 3, "partial mod");
        Check(fields["x"][Good("Rubber")] == 2 && fields["x"][Good("Potash")] == 0, "negative and zero");
        Overlay("{}");
        Check(fields.Count == 0, "empty inherited table");
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new Exception("District transition " + label);
    }
}
