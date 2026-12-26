using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using DealOrForce.Simulation;

static class ScenarioHistorySourceTests
{
    private static void Check(bool ok, string text)
    {
        if (!ok) throw new Exception("FAIL history source: " + text);
        Console.WriteLine("PASS history source: " + text);
    }

    private static void Refuses(Action action, string message)
    {
        try { action(); }
        catch (InvalidDataException) { Check(true, message); return; }
        Check(false, message);
    }

    [TestSuite("--scenario-sources-only", IncludeInDefaultRun = false, Order = 2773,
        Description = "Source-level scenario editing, native opening history, custom data, neutral start, launch and cold save restore.")]
    public static void Run()
    {
        var root = Path.Combine(Path.GetTempPath(), "dof-history-" + Guid.NewGuid().ToString("N"));
        var restore = ScenarioHistory.Capture();
        var content = ScenarioContent.Folders;
        var layer = ModOverlayPolicy.ScenarioLayer;
        try
        {
            var installed = ScenarioLibrary.Discover(Array.Empty<string>(), null, includeUnlisted: true);
            var modern = installed.Single(entry => entry.Id == "2024");
            var untouched = File.ReadAllText(modern.ManifestFile);
            Refuses(() => ScenarioHistoryDraft.Open(modern, root, "../outside"), "a draft cannot escape its workspace");
            Refuses(() => ScenarioHistoryDraft.Open(modern, Path.GetDirectoryName(modern.ManifestFile)!, "inside_game"),
                "a workspace cannot point into installed scenario data");
            var draft = ScenarioHistoryDraft.Open(modern, root, "port_council");
            Check(!draft.HasSavedVersion && draft.Paths.Count == 8 &&
                draft.Paths.Any(path => path == "history/factions/port_council/00_factions.json"),
                "2024 opens with eight real history files in a private folder");
            string PathOf(string name) => draft.Paths.Single(path => path.EndsWith("/" + name, StringComparison.Ordinal));
            var pacts = PathOf("00_pacts.json");
            var wars = PathOf("05_opening_wars.json");
            var factions = PathOf("00_factions.json");
            var tensions = PathOf("00_tensions_and_backers.json");
            var pactText = draft.Text(pacts);
            draft.SetText(pacts, """{"pacts":[["KOR","KOR"]]}""");
            Refuses(() => draft.Save(), "the two sides of a pact must differ");
            draft.SetText(pacts, """{"pacts":[["KOR","JPN"],["jpn","kor"]]}""");
            Refuses(() => draft.Save(), "a reversed duplicate pact is rejected before publication");
            Check(!Directory.Exists(root), "validation happens before files are created");
            draft.SetText(pacts, pactText.Replace("\"pacts\": [", "\"pacts\": [[\"KOR\", \"JPN\"],", StringComparison.Ordinal));
            draft.SetText(wars, draft.Text(wars).Replace("Russo-Ukrainian War", "Harbour test", StringComparison.Ordinal));
            draft.SetText(factions, draft.Text(factions).Replace("\"Ansar Allah\"", "\"Harbour faction\"", StringComparison.Ordinal));
            draft.Name = "Port council";
            var saved = draft.Save();
            Check(draft.HasSavedVersion && !draft.Dirty && File.ReadAllText(modern.ManifestFile) == untouched &&
                !File.Exists(Path.Combine(root, "scenarios", draft.Id, "world.json")),
                "one generated manifest, no snapshot and no changes to the installed scenario");
            Check(File.ReadAllText(Path.Combine(root, pacts)) == draft.Text(pacts) &&
                File.ReadAllText(Path.Combine(root, tensions)) == draft.Text(tensions), "raw files keep their comments and exact text");
            var entry = ScenarioLibrary.Discover([root], null).Single(x => x.Id == draft.Id);
            Check(entry.WorldFile.Length == 0 && entry.Manifest.StartingWars.Count == 0 &&
                entry.Manifest.StartingDiplomacyJson.Length == 0, "source history is never duplicated into starting_* or world.json");

            CheckOpening(entry, root);
            CheckRoundTrip(root, entry, saved, pacts, wars);
            CheckNeutral(root, entry);
            CheckHandAuthored(root, installed.Single(s => s.Id == "2024_neutral"));
            CheckOtherBookmarks(installed, root);
            CheckMissingAndPaths(root, entry, saved, pacts);
        }
        finally
        {
            restore();
            ScenarioContent.Use(content);
            ModOverlayPolicy.SetScenarioLayer(layer);
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    private static void Attach(Campaign world)
    {
        MapRasterCatalog.ResetCatalog();
        TerrainCatalog.ResetCatalog();
        if (!MapRasterCatalog.TryBuildProvinceTopology(WorldMapSource.States, WorldMapSource.Control,
                WorldMapSource.Width, WorldMapSource.Height, out var map, out var why)) throw new InvalidOperationException(why);
        world.AttachProvinceTopology(map);
    }

    private static void CheckOpening(ScenarioEntry entry, string root)
    {
        var world = ScenarioLibrary.Create(entry, 482);
        Check(world.ScenarioId == entry.Id && world.OwnWorld && world.HistoryFolder == "2024", "copy has its own identity and a stock calendar");
        Check(ScenarioHistory.Files("diplomacy").Count == 5 && ScenarioHistory.Files("conflicts").Count == 2 &&
            ScenarioHistory.Files("factions").Count == 1, "the native readers see exactly one set of documents");
        Check(world.Wars.Count(w => w.Name == "Harbour test") == 1 && world.Wars.All(w => w.Name != "Russo-Ukrainian War"),
            "an edited stock war replaces the original exactly once");
        Check(CampaignDiplomacy.Peek(world, world.NationByTag("KOR").Id, world.NationByTag("JPN").Id)?.NonAggressionPact == true,
            "the new pact reaches the campaign through the standard diplomacy loader");
        Check(Factions.All.Single(f => f.Id == "ansar_allah").Name == "Harbour faction", "the custom faction catalogue is active");
        Attach(world);
        Check(world.Nations.Count(n => n.FactionId == "ansar_allah") == 1, "attaching the map deploys one copy of the uprising");
        var saves = Path.Combine(root, "test-saves");
        var before = CampaignFingerprint.Of(world);
        SaveSystem.Save(saves, "start", world, "");
        ScenarioHistory.UseBase();
        ScenarioHistory.RegisterScenario(entry.Id, Path.Combine(root, "unrelated"));
        var cold = ScenarioHistory.ReadWithRoots([root], () => SaveSystem.Load(saves, "start", ""));
        Check(cold.Success && cold.Campaign.ScenarioId == entry.Id && CampaignFingerprint.Of(cold.Campaign) == before &&
            Factions.All.Single(f => f.Id == "ansar_allah").Name == "Harbour faction",
            "cold save load finds the active package without the chooser and preserves the world fingerprint: " + cold.Warning);
        var absent = ScenarioHistory.ReadWithRoots(Array.Empty<string>(), () => SaveSystem.Load(saves, "start", ""));
        Check(!absent.Success, "a missing or disabled package cannot silently substitute stock history");
    }

    private static void CheckRoundTrip(string root, ScenarioEntry entry, string manifest, string pacts, string wars)
    {
        var warPath = Path.Combine(root, wars);
        var pactPath = Path.Combine(root, pacts);
        var manual = "// hand-edited metadata\n" + File.ReadAllText(manifest).Replace("\"id\":", "\"future\": {\"revision\": 9}, \"id\":", StringComparison.Ordinal);
        File.WriteAllText(manifest, manual);
        var extra = Path.Combine(root, "history", "diplomacy", entry.Id, "92_notes.yaml");
        var yaml = "# belongs to the author\nextra:\n  weight: 2\n";
        File.WriteAllText(extra, yaml);
        var opened = ScenarioHistoryDraft.Open(entry, root, "unused");
        Check(opened.HasSavedVersion && !opened.Dirty && opened.Paths.Count == 9, "manual additions appear on reopen without changing the draft");
        var originalPacts = File.ReadAllText(pactPath);
        var originalWars = File.ReadAllText(warPath);
        opened.SetText(pacts, "// edited pact\n" + originalPacts);
        opened.Name = "Different title";
        File.WriteAllText(warPath, "// concurrent edit\n" + originalWars);
        Refuses(() => opened.Save(), "a change to another history file refuses the entire batch");
        Check(File.ReadAllText(manifest) == manual && File.ReadAllText(pactPath) == originalPacts && opened.Dirty,
            "no partial write and the unsaved draft remains recoverable");
        var reopened = ScenarioHistoryDraft.Open(entry, root, "unused");
        reopened.SetText(wars, reopened.Text(wars).Replace("Harbour test", "Second edition", StringComparison.Ordinal));
        reopened.Name = "Second edition";
        reopened.Save();
        Check(File.ReadAllText(manifest).StartsWith("// hand-edited metadata", StringComparison.Ordinal) &&
            ScenarioJsonFields.Object(File.ReadAllText(manifest))["future"]!["revision"]!.GetValue<int>() == 9 &&
            File.ReadAllText(extra) == yaml && !File.Exists(extra + ".bak") &&
            File.ReadAllText(warPath + ".bak").StartsWith("// concurrent edit", StringComparison.Ordinal),
            "unknown manifest fields, YAML and comments survive, backups cover the edited file");
        var refreshed = ScenarioLibrary.Create(entry, 483);
        Check(refreshed.Wars.Count(w => w.Name == "Second edition") == 1, "a fresh launch of the same id rereads the edited opening");
        var copyRoot = Path.Combine(root, "independent");
        var detached = ScenarioHistoryDraft.Open(entry, copyRoot, "independent");
        var detachedFile = detached.Save();
        Check(ScenarioManifestLoader.TryParseFile(detachedFile, out var savedCopy, out _) &&
            savedCopy.Id == detached.Id && File.ReadAllText(detachedFile).Contains("// hand-edited metadata") &&
            File.ReadAllText(Path.Combine(copyRoot, "history", "diplomacy", detached.Id, "92_notes.yaml")) == yaml,
            "copying an existing generated mod keeps manually added files and metadata");
        var collision = ScenarioHistoryDraft.Open(entry, copyRoot, "independent");
        Refuses(() => collision.Save(), "a detached draft cannot overwrite a pre-existing target");
        var beforeExternal = ScenarioHistoryDraft.Open(entry, root, "unused");
        var extraWar = Path.Combine(Path.GetDirectoryName(warPath)!, "98_war.json");
        File.WriteAllText(extraWar, """{"opening_wars":[{"attacker":"UKR","defender":"RUS"}]}""");
        Refuses(() => beforeExternal.Save(), "a newly added file requires reopening before saving");
        Refuses(() => ScenarioLibrary.Create(entry, 484), "a manual file cannot seed the same opening war twice");
        var duplicates = ScenarioHistoryDraft.Open(entry, root, "unused");
        Refuses(() => duplicates.Save(), "the editor reports duplicate wars across files");
        File.WriteAllText(extraWar, "{");
        Refuses(() => ScenarioLibrary.Create(entry, 484), "a malformed manual file cannot silently remove part of the opening");
        var repair = ScenarioHistoryDraft.Open(entry, root, "unused");
        var repairPath = repair.Paths.Single(path => path.EndsWith("98_war.json"));
        repair.SetText(repairPath, """{"opening_wars":[]}""");
        repair.Save();
        Check(File.ReadAllText(extraWar + ".bak") == "{", "a malformed file can still be opened and fixed in place");
    }

    private static void CheckNeutral(string root, ScenarioEntry entry)
    {
        var draft = ScenarioHistoryDraft.Open(entry, root, "unused");
        var before = draft.Paths.ToDictionary(path => path, draft.Text);
        draft.NeutralStart = true;
        draft.Save();
        var neutral = ScenarioLibrary.Create(entry, 485);
        Attach(neutral);
        Check(neutral.Wars.Count == 0 && neutral.Organizations.Count == 0 &&
            !neutral.Relations.Values.Any(r => r.NonAggressionPact || r.Stance is DiplomaticStance.Allied or DiplomaticStance.AtWar),
            "neutral start has no inherited alliances, pacts or wars after map attachment");
        var map = neutral.ProvinceMap;
        var land = Enumerable.Range(1, map.ProvinceCount).Where(p => !map.IsWater(p) && map.ProvinceToNation[p] > 0).ToArray();
        Check(land.Length > 0 && land.All(p => neutral.ProvinceController[p] == map.ProvinceToNation[p] &&
            neutral.ProvinceOccupation[p] == 0), $"neutral opening preserves domestic control across {land.Length} owned land provinces");
        Check(before.All(p => File.ReadAllText(Path.Combine(root, p.Key)) == p.Value),
            "the neutral switch does not remove any authored history");
        draft.NeutralStart = false;
        draft.Save();
        Check(ScenarioLibrary.Create(entry, 486).Wars.Any(w => w.Name == "Second edition"), "turning neutrality off restores the edited history");
    }

    private static void CheckHandAuthored(string root, ScenarioEntry neutral)
    {
        var noWars = ScenarioHistoryDraft.Open(neutral, root, "peaceful");
        Check(noWars.NeutralStart && noWars.Paths.Count == 8 &&
            ScenarioManifestLoader.TryParseFile(noWars.Save(), out var saved, out _) && saved.NeutralStart,
            "the existing neutral preset also opens directly with stock files and its switch enabled");
        var directory = Path.Combine(root, "scenarios", "homegrown");
        Directory.CreateDirectory(directory);
        var file = Path.Combine(directory, "scenario.json");
        var json = """{"id":"homegrown","name":"Homegrown","history":"homegrown","custom":{"keep":true}}""";
        File.WriteAllText(file, json);
        var sidecar = Path.Combine(root, "history", "conflicts", "homegrown", "notes.yaml");
        Directory.CreateDirectory(Path.GetDirectoryName(sidecar)!);
        const string yaml = "# manual source\nopening_wars: []\n";
        File.WriteAllText(sidecar, yaml);
        var entry = ScenarioLibrary.Discover([root], null).Single(x => x.Id == "homegrown");
        Check(ScenarioHistoryDraft.CanOpen(entry, root) && !ScenarioHistoryDraft.CanOpen(entry, Path.Combine(root, "unrelated")),
            "an independent non-stock mod can edit its own generated scenario only in the selected workspace");
        var draft = ScenarioHistoryDraft.Open(entry, root, "unused");
        draft.SetText(draft.Paths.Single(), yaml + "future_field: 5\n");
        draft.Save();
        Check(File.ReadAllText(file) == json && File.ReadAllText(sidecar) == yaml + "future_field: 5\n" &&
            File.ReadAllText(sidecar + ".bak") == yaml && draft.Id == "homegrown",
            "editing a standalone YAML opening preserves the author's layout, filename, manifest, and id");
    }

    private static void CheckOtherBookmarks(System.Collections.Generic.IReadOnlyList<ScenarioEntry> installed, string root)
    {
        foreach (var id in new[] { "1986", "1854", "1619" })
        {
            var source = installed.Single(s => s.Id == id);
            var draft = ScenarioHistoryDraft.Open(source, root, "from_" + id);
            var file = draft.Save();
            Check(ScenarioManifestLoader.TryParseFile(file, out var manifest, out var errors), $"copy of {id} validates: {string.Join(" ", errors)}");
            var era = ScenarioWorld.From(manifest, file);
            Check(era.HistoryFolder == id && File.Exists(era.PackagePath(manifest.Roster)) &&
                era.ContentFolders().Count == source.Manifest.Content.Count,
                $"{id} reuses its installed country roster and era content without copying the world");
            var scenario = new ScenarioEntry(draft.Id, draft.Name, "", "", file, Manifest: manifest);
            var world = ScenarioLibrary.Create(scenario, 488);
            var firstWar = id switch { "1986" => "Iran-Iraq War", "1854" => "Crimean War", _ => "Bohemian Revolt" };
            Check(world.ScenarioId == draft.Id && world.Date.Year.ToString() == id && world.Wars.Count(w => w.Name == firstWar) == 1,
                $"{id} opens its own calendar and {firstWar} once");
        }
    }

    private static void CheckMissingAndPaths(string root, ScenarioEntry entry, string file, string pacts)
    {
        var current = File.ReadAllText(file);
        var obj = ScenarioJsonFields.Object(current);
        obj["workshop_history"]!["stock"] = "missing_source";
        File.WriteAllText(file, obj.ToJsonString());
        Check(!ScenarioManifestLoader.TryParseFile(file, out var failed, out _) && failed is null,
            "a missing stock source has no fallback to another world");
        obj["workshop_history"]!["stock"] = "../2024";
        File.WriteAllText(file, obj.ToJsonString());
        Check(!ScenarioManifestLoader.TryParseFile(file, out failed, out _) && failed is null,
            "a stock identifier cannot leave its directory");
        obj["workshop_history"]!["stock"] = "2024";
        obj["workshop_history"]!["files"]![0] = "diplomacy/../elsewhere.json";
        File.WriteAllText(file, obj.ToJsonString());
        Check(!ScenarioManifestLoader.TryParseFile(file, out failed, out _) && failed is null, "document paths must be direct children");
        File.WriteAllText(file, current);
        File.Delete(Path.Combine(root, pacts));
        Refuses(() => ScenarioLibrary.Create(entry, 487), "a missing required history file invalidates an already open chooser card");
    }
}
