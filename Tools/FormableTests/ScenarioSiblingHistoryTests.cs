using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;

static class ScenarioSiblingHistoryTests
{
    private static void Check(bool success, string detail)
    {
        if (!success) throw new InvalidOperationException("FAIL sibling history " + detail);
        Console.WriteLine("PASS sibling history " + detail);
    }

    [TestSuite("--scenario-sibling-history-only", IncludeInDefaultRun = false,
        Description = "An inactive scenario has a legal folder but its contents stay out of the selected bookmark.")]
    public static void Run()
    {
        var root = Path.Combine(Path.GetTempPath(), "dof-siblings-" + Guid.NewGuid().ToString("N"));
        void Write(string relative, string data = "{}")
        {
            var path = Path.Combine(root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, data);
        }
        try
        {
            Write("scenarios/harbour/scenario.json", """
                {"id":"harbour","name":"Harbour","generated_world":true,"history":"harbour"}
                """);
            Write("scenarios/channel/scenario.yaml", "id: channel\nname: Channel\nhistory: channel\n");
            Write("scenarios/mismatch/scenario.json", """
                {"id":"other","name":"Other","history":"other"}
                """);
            Write("scenarios/broken/scenario.json", "{");
            var warnings = new List<string>();
            foreach (var category in new[] { "units", "countries", "states", "conflicts", "diplomacy", "factions" })
            {
                var group = "history/" + category;
                foreach (var name in new[] { "all", "chosen/live", "harbour/first", "channel/second",
                    "harbour/deeper/bad", "typo/unclaimed", "broken/unreadable", "mismatch/wrong" })
                    Write(group + "/" + name + ".json");
                warnings.Clear();
                GameDataLoader.DrainWarnings();
                var files = GameDataLoader.TopLevelDataFiles(Path.Combine(root, group), group, warnings, "chosen");
                Check(files.Select(Path.GetFileName).Order().SequenceEqual(new[] { "all.json", "live.json" }) &&
                    warnings.Count == 4 && new[] { "bad", "unclaimed", "unreadable", "wrong" }
                        .All(key => warnings.Any(message => message.Contains("/" + key + ".json"))) &&
                    GameDataLoader.DrainWarnings().Count == warnings.Count,
                    category + " selects only active data and keeps all four genuine warnings");
            }
            Write("common/units/harbour/unexpected.json");
            warnings.Clear();
            var common = GameDataLoader.TopLevelDataFiles(Path.Combine(root, "common", "units"), "common/units", warnings, "chosen");
            Check(common.Length == 0 && warnings.Count == 1, "other data trees still report invalid subfolders");
        }
        finally
        {
            GameDataLoader.DrainWarnings();
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }
}
