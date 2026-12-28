// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using DealOrForce.Simulation;

internal static class ScenarioLayerLoadTests
{
    private const string Excluded = "common/movements/40_movements_2024.json";
    private const string ModernEvent = "w6g_taiwan_strait_crossroads";
    private const string OverlayEvent = "saved_layer_event";

    [TestSuite("--scenario-layer-load-only", Order = 3444, IncludeInDefaultRun = false,
        Description = "Cold disk entry restores scenario exclusions, active mods, archived slots and authored worlds.")]
    public static void Run()
    {
        var saves = Path.Combine(Path.GetTempPath(), "dof-layer-" + Guid.NewGuid().ToString("N"));
        var language = Loc.Language;
        try
        {
            using var catalogs = new ScenarioCatalogScope();
            Check(MapCatalog.SetActiveMap(MapCatalog.StandardId), "the standard map is available");
            var original = ScenarioLibrary.Create(ScenarioLibrary.Find("1619"), 42);
            MovementCatalog.ResetCatalog();
            EventCatalog.ResetCatalog();
            Attach(original);
            var expected = ModOverlayPolicy.ContentSignature;
            Check(expected.Length > 0 && ModOverlayPolicy.IsBaseFileExcluded(Excluded) && ModernRows(false),
                "the 1619 opening excludes contemporary movements and events");
            var fingerprint = CampaignFingerprint.Of(original);
            var rng = original.Random.State;
            SaveSystem.Save(saves, "historical", original, "");
            var week = NextWeek(original);
            foreach (var languageId in new[] { "english", "russian" })
            {
                Loc.Language = languageId;
                WarmModernCatalogues();
                var result = ScenarioHistory.ReadWithRoots(Array.Empty<string>(),
                    () => SaveSystem.Load(saves, "historical", ""));
                Check(result.Success, languageId + " disk load " + result.Warning);
                var loaded = result.Campaign;
                Check(CampaignFingerprint.Of(loaded) == fingerprint && loaded.Random.State == rng,
                    languageId + " opening preserves fingerprint and RNG");
                Check(ScenarioHistory.Folder == "1619" && ModOverlayPolicy.ContentSignature == expected &&
                      ModOverlayPolicy.IsBaseFileExcluded(Excluded) && ModernRows(false),
                    $"{languageId} restores 1619 rules, expected {expected}, active '{ModOverlayPolicy.ContentSignature}'");
                Attach(loaded);
                Check(NextWeek(loaded) == week, languageId + " replay matches the live week and RNG");
            }
            RejectedHistory(saves);
            ChangedMods(saves, expected);
            ArchiveAndSnapshot(saves, expected);
        }
        finally
        {
            Loc.Language = language;
            MovementCatalog.ResetCatalog();
            EventCatalog.ResetCatalog();
            if (Directory.Exists(saves)) Directory.Delete(saves, true);
        }
    }

    private static void WarmModernCatalogues()
    {
        ModOverlayPolicy.SetScenarioLayer(null);
        ScenarioHistory.UseBase();
        MovementCatalog.ResetCatalog();
        EventCatalog.ResetCatalog();
        Check(ModernRows(true), "the previous world has its own events and movements");
    }

    private static bool ModernRows(bool present) =>
        (MovementCatalog.Of("pkk") is not null) == present && (EventCatalog.Find(ModernEvent) is not null) == present;

    private static void RejectedHistory(string saves)
    {
        var root = Path.Combine(saves, "source");
        var key = ScenarioHistory.Key;
        var signature = ModOverlayPolicy.ContentSignature;
        using (var isolated = new ScenarioCatalogScope())
        {
            var draft = ScenarioHistoryDraft.Open(ScenarioLibrary.Find("2024"), root, "unreadable_opening");
            draft.Save();
            var path = Path.Combine(root, "scenarios", draft.Id, "scenario.json");
            var authored = ScenarioLibrary.Create(new ScenarioEntry(draft.Id, "Source", "", "", path), 42);
            Attach(authored);
            SaveSystem.Save(saves, "edited", authored, "");
            var pacts = draft.Paths.Single(name => name.EndsWith("/00_pacts.json", StringComparison.Ordinal));
            File.WriteAllText(Path.Combine(root, pacts), """{"pacts":[["KOR","KOR"]]}""");
        }
        foreach (var language in new[] { "english", "russian" })
        {
            Loc.Language = language;
            var failure = ScenarioHistory.ReadWithRoots([root], () => SaveSystem.Load(saves, "edited", ""));
            Check(!failure.Success && !string.IsNullOrEmpty(failure.Warning) && ScenarioHistory.Key == key &&
                  ModOverlayPolicy.ContentSignature == signature && ModernRows(false),
                language + " rejected opening leaves the live scenario intact");
        }
    }

    private static void ChangedMods(string saves, string saved)
    {
        WarmModernCatalogues();
        const string extra = "events/optional_test.json";
        using var mods = ModOverlayPolicy.PushScope([new ModLayerSpec("overlay", false, [], [extra])], out var errors);
        using var preview = new ScenarioCatalogScope();
        using (var json = JsonDocument.Parse("""{"saved_layer_group":{"tag":"XYZ","template":true}}"""))
            MovementCatalog.Merge(json.RootElement, errors);
        EventCatalog.LoadPackage("""{"saved_layer_event":{"title":"Trial","description":"Trial","weight":0,"options":[{"title":"Continue"}]}}""", errors);
        Check(errors.Count == 0, "package rows accepted " + string.Join(", ", errors));
        var result = SaveSystem.Load(saves, "historical", "different");
        Check(result.Success && result.Warning == Loc.Get("save.load.different_mods") &&
              result.Campaign.ScenarioMeta.ContentSignature == saved && ModOverlayPolicy.ContentSignature != saved,
            "a changed mod set warns without replacing the saved identity");
        Check(ModOverlayPolicy.IsBaseFileExcluded(extra) && ModOverlayPolicy.IsBaseFileExcluded(Excluded) &&
              MovementCatalog.Of("saved_layer_group")?.Tag == "XYZ" && EventCatalog.Find(OverlayEvent) is not null &&
              ModernRows(false), "enabled package rows and exclusions survive the switch");
    }

    private static void ArchiveAndSnapshot(string saves, string expected)
    {
        Check(ScenarioHistory.ReadsBaseFolder && ModOverlayPolicy.ScenarioLayer is null && ModernRows(true),
            "leaving an isolated load restores the previous world's catalogues");
        WarmModernCatalogues();
        var original = ScenarioLibrary.Create(ScenarioLibrary.Find("2024"), 42);
        Attach(original);
        SaveSystem.Save(saves, "historical", original, "");
        var archive = SaveSystem.LoadPrevious(saves, "historical", "");
        Check(archive.Success && ModOverlayPolicy.ContentSignature == expected && ModernRows(false),
            "the backup has its own scenario layer");
        var current = SaveSystem.Load(saves, "historical", "");
        Check(current.Success && ModOverlayPolicy.ScenarioLayer is null && ModernRows(true),
            "returning to 2024 clears only the earlier scenario's restrictions");

        const string id = "author_archive";
        var author = Path.Combine(saves, "author");
        var folder = Path.Combine(author, "scenarios", "nested", "opening");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "scenario.json");
        var snapshot = Path.Combine(folder, "world.json");
        File.WriteAllText(path, """
            {"id":"author_archive","name":"Archive","world":"world.json","replace_paths":["events"],
             "exclude_paths":["common/movements/40_movements_2024.json"]}
            """);
        File.WriteAllText(snapshot, SaveSystem.ExportScenarioJson(original, id));
        Check(ScenarioManifestLoader.TryParseFile(path, out var manifest, out _), "authored manifest accepted");
        var entry = new ScenarioEntry(id, "Archive", "", snapshot, path, "", manifest);
        var custom = ScenarioLibrary.Create(entry, 42, original.ProvinceMap.ProvinceCount);
        Attach(custom);
        Check(ModOverlayPolicy.IsBasePathReplaced("events") && ModOverlayPolicy.IsBaseFileExcluded(Excluded),
            "independent snapshot keeps its author's manifest during import");
        SaveSystem.Save(saves, "custom", custom, "");
        WarmModernCatalogues();
        var restored = ScenarioHistory.ReadWithRoots([author], () => SaveSystem.Load(saves, "custom", ""));
        Check(restored.Success && ModOverlayPolicy.IsBasePathReplaced("events") &&
              ModOverlayPolicy.IsBaseFileExcluded(Excluded), "cold snapshot honours the enabled author's rules");
        var without = ScenarioHistory.ReadWithRoots(Array.Empty<string>(), () => SaveSystem.Load(saves, "custom", "changed"));
        Check(without.Success && ModOverlayPolicy.ScenarioLayer is null && ModernRows(true),
            "a self-contained snapshot does not inherit a disabled author's exclusions");
    }

    private static void Attach(Campaign campaign)
    {
        if (!ScenarioWorldCheck.AttachMap(campaign, out var error)) throw new InvalidDataException(error);
    }

    private static string NextWeek(Campaign campaign)
    {
        campaign.IsPaused = false;
        int before = campaign.ElapsedDays;
        for (int i = 0; i < 7; i++) campaign.TickDay();
        Check(campaign.ElapsedDays == before + 7 && string.IsNullOrEmpty(campaign.SimulationFault), "seven days elapsed");
        return $"{campaign.Random.State}/{CampaignFingerprint.Of(campaign):X16}";
    }

    private static void Check(bool success, string detail)
    {
        if (!success) throw new InvalidOperationException("scenario layer " + detail);
        Console.WriteLine("PASS scenario layer " + detail);
    }
}
