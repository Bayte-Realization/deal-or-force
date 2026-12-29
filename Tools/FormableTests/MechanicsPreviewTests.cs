// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;

internal static class MechanicsPreviewTests
{
    [TestSuite("--mechanics-preview-only", IncludeInDefaultRun = false,
        Description = "Workshop switches match each complete campaign without building a map in the menu.")]
    public static void Run()
    {
        var entries = ScenarioLibrary.Discover(Array.Empty<string>(), null);
        var readings = new Dictionary<string, string[]>();
        foreach (var entry in entries.Where(e => e.WorldFile.Length == 0))
            readings.Add(entry.Id, Preview(entry));
        foreach (var id in new[] { "2024", "2024_neutral", "1986", "1986_neutral", "1854", "1619" })
            Check(readings.ContainsKey(id), $"previewed {id}");
        foreach (var entry in entries.Where(e => readings.ContainsKey(e.Id)))
            CheckOpening(entry, readings[entry.Id]);
        foreach (var entry in entries.Reverse().Where(e => readings.ContainsKey(e.Id)))
            Check(Preview(entry).SequenceEqual(readings[entry.Id]), $"{entry.Id} is independent of the previous bookmark");
    }

    private static string[] Preview(ScenarioEntry entry)
    {
        var before = Sources();
        var control = WorldMapSource.PeekControlIfLoaded();
        var states = WorldMapSource.PeekStatesIfLoaded();
        string[] readings;
        using (new ScenarioCatalogScope(declarePeoples: false))
        {
            var c = ScenarioLibrary.ReadMechanics(entry);
            Check(c.IsPaused && c.Nations.Count == 0 && c.States.Count == 0 && c.Armies.Count == 0,
                $"{entry.Id} reads only the rules");
            readings = Readings(c);
        }
        Check(ReferenceEquals(control, WorldMapSource.PeekControlIfLoaded()) &&
              ReferenceEquals(states, WorldMapSource.PeekStatesIfLoaded()), $"{entry.Id} leaves both map grids alone");
        Check(before == Sources(), $"{entry.Id} restores the menu catalogues");
        return readings;
    }

    private static string Sources() => string.Join("|", ScenarioHistory.Root, ScenarioHistory.Folder,
        string.Join(",", ScenarioContent.Folders), MapCatalog.ActiveMapId, ModOverlayPolicy.ContentSignature);

    private static void CheckOpening(ScenarioEntry entry, string[] shown)
    {
        using var scope = new ScenarioCatalogScope();
        var world = ScenarioLibrary.Create(entry, 20260830);
        Check(world.Nations.Count > 0 && world.States.Count > 0, $"full {entry.Id} has territory");
        var expected = Readings(world);
        var difference = shown.Except(expected).Concat(expected.Except(shown)).Take(6);
        Check(shown.SequenceEqual(expected), $"{entry.Id} matches {expected.Length} readings. {string.Join(", ", difference)}");
    }

    private static string[] Readings(Campaign c)
    {
        var values = new List<string> { c.ScenarioId, c.Date.ToString(), c.MapId };
        foreach (var item in MechanicCatalogue.Known(c))
            values.Add($"{item.Group}/{item.Id}/{item.AtStart}/{MechanicPlan.Baseline(c, item.Id)}/{c.FeatureEnabled(item.Id)}");
        foreach (var preset in MechanicPresets.All)
        {
            var plan = new MechanicPlan();
            plan.Choose(c, preset);
            values.Add($"{preset.Id}/{plan.Matching(c)?.Id}/{string.Join(",", plan.Choices)}");
            foreach (var issue in plan.Problems(c)) values.Add($"{preset.Id}/{issue.Id}");
        }
        return values.ToArray();
    }

    private static void Check(bool success, string note)
    {
        if (!success) throw new InvalidOperationException("Workshop preview: " + note);
        Console.WriteLine("PASS " + note);
    }
}
