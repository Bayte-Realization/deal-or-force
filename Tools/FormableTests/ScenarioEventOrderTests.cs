using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using DealOrForce.Modding;
using DealOrForce.Simulation;

static class ScenarioEventOrderTests
{
    private const string Event = "year_of_elections_2024";

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("FAIL event order: " + detail);
        Console.WriteLine("PASS event order: " + detail);
    }

    private static string Current => EventCatalog.Find(Event)?.Title;
    private static string EventText(string title) => new JsonObject
    {
        [Event] = new JsonObject
        {
            ["title"] = title, ["description"] = "One shared key", ["date"] = OneReformDraft.Opening,
            ["effects"] = new JsonObject { ["prestige"] = 1 }
        }
    }.ToJsonString();

    private static string Write(string root, string relative, string text)
    {
        var path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private static string Mod(string mods, string id, string relative)
    {
        var root = Path.Combine(mods, id);
        Write(root, "manifest.json", new JsonObject { ["id"] = id, ["name"] = id, ["enabled"] = false }.ToJsonString());
        return Write(root, "events/" + relative, EventText(id));
    }

    [TestSuite("--scenario-event-order-only", IncludeInDefaultRun = false,
        Description = "Native scenario events, two enabled mods, ordering, removal and refresh without leaking to another campaign.")]
    public static void Run()
    {
        var temp = Path.Combine(Path.GetTempPath(), "dof-event-layer-" + Guid.NewGuid().ToString("N"));
        var restore = ScenarioHistory.Capture();
        var content = ScenarioContent.Folders;
        var layer = ModOverlayPolicy.ScenarioLayer;
        var loader = new ModLoader();
        try
        {
            ScenarioHistory.UseBase();
            EventCatalog.ResetCatalog();
            var original = Current;
            Check(!string.IsNullOrEmpty(original), "the base entry exists");
            var directory = Path.Combine(temp, "scenarios", "school_layer");
            Write(directory, "scenario.json", """
                {"id":"school_layer","name":"School year","generated_world":true,
                 "history":"2024","player_country":"SRB","content":["content/"]}
                """);
            var folder = Path.Combine(directory, "content");
            var path = Write(folder, "events/20_scenario.json", EventText("scenario"));
            Write(folder, "events/other/90_skip.json", EventText("nested"));
            Write(folder, "events/10_older.yaml", Event + ":\n  title: Earlier\n  description: Test\n  date: '2024-01-01'\n  effects:\n    prestige: 1\n");
            var entry = ScenarioLibrary.Discover([temp], null).Single(e => e.Id == "school_layer");
            var world = ScenarioLibrary.Create(entry, 482);
            Check(Current == "scenario", "native content/events layers over the game in filename order, ignoring subdirectories");
            var mods = Path.Combine(temp, "mods");
            Mod(mods, "first", "99_late.json");
            var later = Mod(mods, "second", "00_early.json");
            var profile = new ContentSelection { ModOrder = ["first", "second"] };
            profile.Mods["first"] = profile.Mods["second"] = true;
            void Apply()
            {
                loader.Discover([mods], profile);
                loader.ApplyCampaignData(world);
            }
            Apply();
            Check(Current == "second", "the second active mod wins over the scenario and the first mod's 99 file");
            var packages = loader.Packages.Select(p => (p.Manifest.Id, p.PhysicalRoot)).ToArray();
            var report = OneReformSources.Find(Event, packages);
            Check(report.Select(row => row.File).SequenceEqual(["events/60_dated_history.json", "events/10_older.yaml",
                "events/20_scenario.json", "events/99_late.json", "events/00_early.json"]) &&
                report[0].Line == 2 && report[1].Line is null && report[2].Line == 1,
                "the editor shows the same five declarations without inventing line numbers for converted YAML");
            Check(!report.Any(row => row.Display.Contains(temp)), "the report includes no local paths");
            ScenarioContent.Clear();
            Check(Current == "second", "the active overlay remains when returning from another editor");
            ScenarioContent.Use([folder]);
            Check(Current == "second", "re-entering the scenario keeps enabled overlays");
            profile.ModOrder.Reverse();
            Apply();
            Check(Current == "first", "changing the launch order changes the winning definition");
            profile.ModOrder.Reverse();
            File.WriteAllText(later, """{"year_of_elections_2024":{"remove":true}}""");
            Apply();
            Check(Current is null, "the later package can remove the inherited event");
            ScenarioContent.Clear();
            ScenarioContent.Use([folder]);
            Check(Current is null && OneReformSources.Find(Event, packages).Last().Removed,
                "removals also survive a preview and remain visible in the order report");
            profile.Mods["second"] = false;
            Apply();
            Check(Current == "first", "disabling the removal restores the earlier mod");
            profile.Mods["first"] = false;
            Apply();
            Check(Current == "scenario", "disabling both restores the scenario without stale data");
            File.WriteAllText(path, EventText("revised"));
            ScenarioContent.Use([folder]);
            Check(Current == "revised", "reopening the same scenario sees edits in place");
            File.Delete(path);
            ScenarioContent.Use([folder]);
            Check(Current == "Earlier", "the earlier native YAML entry is effective when the override is absent");
            _ = ScenarioLibrary.Create(ScenarioLibrary.Find("2024"), 482);
            Check(Current == original && !ScenarioContent.IsActive, "an adjoining ordinary campaign restores the base event");
        }
        finally
        {
            loader.StopCode();
            MapCatalog.SetModRoots([]);
            ModOverlayPolicy.SetScenarioLayer(layer);
            ScenarioContent.Use(content);
            restore();
            EventCatalog.ResetCatalog();
            Loc.ResetCatalog();
            if (Directory.Exists(temp)) Directory.Delete(temp, true);
        }
    }
}
