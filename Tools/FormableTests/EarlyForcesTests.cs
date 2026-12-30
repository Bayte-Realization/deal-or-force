// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DealOrForce.Simulation;

internal static class EarlyForcesTests
{
    [TestSuite("--early-forces-only", IncludeInDefaultRun = false,
        Description = "Historical opening rolls, established strength, reserve ceilings and modern reset")]
    public static void Run()
    {
        try
        {
            var entries = ScenarioLibrary.Discover(Array.Empty<string>(), null);
            foreach (var year in new[] { "1619", "1854", "1986", "2024" })
                Verify(ScenarioLibrary.Create(entries.Single(e => e.Id == year), 42), year);
            Console.WriteLine("PASS opening forces, grouped regiments, reserves and history overlays");
        }
        finally
        {
            MilitaryBootstrap.ResetPersonnel();
            ScenarioHistory.UseBase();
            ModOverlayPolicy.SetScenarioLayer(null);
            ModOverlayPolicy.Reset();
            Availability.ResetCatalog();
            EraSets.ResetCatalog();
        }
    }

    internal static void Verify(Campaign c, string year)
    {
        var infantry = HistoricalInfantry.Current(c);
        if (year is "1986" or "2024")
        {
            CheckModern(year, infantry);
            return;
        }
        Require(infantry.HistoricalInfantry, year + " model");
        var byOwner = c.Armies.ToLookup(a => a.NationId);
        var checkedRows = 0;
        foreach (var entry in Rolls())
        {
            var nation = c.NationByTag(entry.Name);
            Require(nation != null, year + " missing " + entry.Name);
            CheckCountry(c, nation, byOwner[nation.Id].ToArray(), entry.Value);
            checkedRows++;
        }
        Require(checkedRows == (year == "1619" ? 309 : 230), year + " coverage");
        Overlays(c, c.NationByTag(year == "1619" ? "SCO" : "QIN"), infantry);
    }

    private static void CheckModern(string year, UnitTypeDefinition infantry)
    {
        Require(!infantry.HistoricalInfantry, year + " model");
        Require(HistoricalOpeningForces.Read() is null, year + " roll leaked");
        var numbers = ScenarioHistory.NumberMap("units");
        Require(numbers.Count > 0, year + " numeric history");
        foreach (var (tag, count) in numbers)
            Require(MilitaryBootstrap.Personnel(tag, 0) == count, year + " numeric " + tag);
    }

    private static IEnumerable<JsonProperty> Rolls()
    {
        foreach (var doc in ScenarioHistory.Documents("units"))
            using (doc)
                foreach (var entry in doc.RootElement.EnumerateObject())
                    if (entry.Value.ValueKind == JsonValueKind.Object && entry.Value.TryGetProperty("active", out _))
                        yield return entry;
    }

    private static void CheckCountry(Campaign c, Nation n, Army[] units, JsonElement row)
    {
        var people = row.GetProperty("active").GetInt32();
        var reserves = row.GetProperty("reserves").GetInt32();
        var field = people < 1_000 ? 0 : people;
        Require(units.Sum(a => a.Personnel) == field, n.Tag + " active");
        var pool = ServicePool.Read(c, n);
        var busy = pool.Serving + pool.Training + pool.Recovering + pool.Captive;
        var ceiling = Math.Max(0, pool.Eligible - busy);
        Require(n.ManpowerReserve >= Math.Min(reserves, ceiling) && n.ManpowerReserve <= ceiling, n.Tag + " reserves");
        var recruits = n.Population * c.Defines.MobilisationBaseShare - field;
        Require(n.ManpowerReserve >= Math.Min(recruits, ceiling), n.Tag + " repeated deduction");
        Require(units.Length < 150, n.Tag + " ungrouped regiments");
        foreach (var unit in units)
        {
            var model = UnitTypeCatalog.Get(unit.TemplateId);
            Require(unit.MaxPersonnel % model.RecruitmentPersonnel == 0, n.Tag + " establishment");
            Require(unit.Personnel <= unit.MaxPersonnel && unit.Personnel > 0, n.Tag + " vacancies");
            Require(unit.Divisions is >= .1f and < 2f, n.Tag + " split threshold");
            Require(unit.Strength > c.Defines.DivisionBrokenStrength, n.Tag + " broken at opening");
            Require(unit.Strength == unit.Personnel / (float)unit.MaxPersonnel, n.Tag + " strength");
            Require(unit.Divisions == HistoricalInfantry.Weight(model, unit.MaxPersonnel), n.Tag + " weight");
        }
        if (n.Tag == "SCO")
            Require(units.Length == 2 && units.All(a => a.MaxPersonnel == 3000 && a.Personnel == 2500), "Scotland");
    }

    private static void Overlays(Campaign c, Nation n, UnitTypeDefinition infantry)
    {
        var history = new HistoricalOpeningForces();
        var lower = n.Tag.ToLowerInvariant();
        void Merge(string data)
        {
            using var doc = JsonDocument.Parse("{\"" + lower + "\":" + data + "}");
            history.Merge(doc.RootElement);
        }
        Merge("{\"active\":1800,\"reserves\":400}");
        Merge("{\"active\":-1,\"reserves\":20}");
        Merge("{\"active\":1.5}");
        Merge("{\"active\":700,\"reserves\":\"unknown\"}");
        Merge("[]");
        Require(history.Opening(c, n, infantry) == new HistoricalOpeningForces.Roll(1800, 400), "invalid layer");
        Merge("500");
        Require(history.Opening(c, n, infantry) == new HistoricalOpeningForces.Roll(500, null), "scalar override");
        Merge("{\"active\":1000,\"reserves\":9900}");
        Require(history.Opening(c, n, infantry)?.Active == 1000, "minimum field unit");
        Merge("{\"active\":0,\"reserves\":0}");
        Require(history.Opening(c, n, infantry) == new HistoricalOpeningForces.Roll(0, 0), "zero override");
        Require(history.Numbers[n.Tag] == 500, "legacy daily figure");
    }

    private static void Require(bool result, string label)
    {
        if (!result) throw new InvalidDataException("Opening forces " + label);
    }
}
