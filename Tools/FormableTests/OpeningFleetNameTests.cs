// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DealOrForce.Simulation;

internal static class OpeningFleetNameTests
{
    [TestSuite("--opening-fleet-labels-only", IncludeInDefaultRun = false,
        Description = "Check stock fleet localization, pause, custom labels and detaching or merging ships.")]
    public static void Run()
    {
        var language = Loc.Language;
        try
        {
            CheckNames("1619", 19);
            CheckNames("1854", 24);
            CheckNames("1986", 23);
            CheckNames("2024", 0);
            PauseAndMerge();
        }
        finally { Loc.Language = language; }
    }

    private static void CheckNames(string year, int expected)
    {
        var file = GameDataLoader.FindDataFile("history", "units", year, "01_fleets.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(file), GameDataLoader.ForgivingJson);
        var keys = new HashSet<string>();
        foreach (var country in doc.RootElement.GetProperty("fleets").EnumerateObject())
        foreach (var item in country.Value.EnumerateArray())
        {
            var key = item.GetProperty("name").GetString();
            if (!key.StartsWith("fleet.opening.", StringComparison.Ordinal)) continue;
            Check(key.StartsWith($"fleet.opening.{year}.{country.Name}.", StringComparison.Ordinal) &&
                keys.Add(key), "duplicate or misplaced " + key);
        }
        Check(keys.Count == expected, "registered fleet count in " + year);
        foreach (var language in new[] { "english", "russian" })
            Check(keys.All(k => !string.IsNullOrWhiteSpace(Loc.TextIn(language, k))), year + " " + language);
    }

    private static void PauseAndMerge()
    {
        const string key = "fleet.opening.1854.PRU.preussische_marine";
        var c = new Campaign(42);
        var original = new Fleet { Id = 1, NationId = 0, Name = key, Hulls = 8, Establishment = 8 };
        c.Fleets.Add(original);
        Loc.Language = "english";
        Check(Loc.Get(original.Name) == "Preussische Marine", "English label");
        Loc.Language = "russian";
        Check(Loc.Get(original.Name) == "Прусский флот" && original.Name == key, "same object while paused");
        Check(Loc.Get("Preussische Marine") == "Preussische Marine", "an unkeyed name keeps its spelling");
        var other = FleetGroups.Split(c, original);
        Check(other != null && other.Name != key, "detachment gets a new name");
        other.Name = "Completely custom";
        Check(FleetGroups.Merge(c, other, new[] { original }) == 1 && other.Name == "Completely custom",
            "the retained custom fleet does not inherit the absorbed title");
        Loc.Language = "english";
        Check(Loc.Get(other.Name) == "Completely custom" && other.Hulls == 8, "hulls and author name preserved");
    }

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("Opening fleet names: " + detail);
    }
}
