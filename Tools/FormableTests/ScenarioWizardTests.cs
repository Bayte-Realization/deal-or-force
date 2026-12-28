using System;
using System.IO;
using System.Linq;
using DealOrForce.Modding;
using DealOrForce.Simulation;
using Kind = DealOrForce.Simulation.ScenarioHistoryDraft.LinkKind;

static class ScenarioWizardTests
{
    private const string Id = "studio_channel";
    private const string Title = "The Channel";
    private const string Russian = "Ла-Манш";
    private static ModScaffoldRequest Request(string mods) => new(mods, Id, Title, "Studio", ModScaffoldKind.Scenario);

    private static void Check(bool success, string detail)
    {
        if (!success) throw new InvalidOperationException("FAIL scenario wizard " + detail);
        Console.WriteLine("PASS scenario wizard " + detail);
    }

    [TestSuite("--scenario-wizard-only", IncludeInDefaultRun = false,
        Description = "Import a fresh scenario, edit its actual opening and preserve author changes on duplicate creation.")]
    public static void Run()
    {
        var path = Path.Combine(Path.GetTempPath(), "dof-wizard-" + Guid.NewGuid().ToString("N"));
        var restore = ScenarioHistory.Capture();
        var content = ScenarioContent.Folders;
        var layer = ModOverlayPolicy.ScenarioLayer;
        try
        {
            Create(path);
            Edit(path);
            Verify(path);
        }
        finally
        {
            Loc.ResetCatalog();
            MapCatalog.SetModRoots([]);
            restore();
            ScenarioContent.Use(content);
            ModOverlayPolicy.SetScenarioLayer(layer);
            if (Directory.Exists(path)) Directory.Delete(path, true);
        }
    }

    internal static void Create(string path)
    {
        var made = ModStudioScaffolder.Scaffold(Request(Path.Combine(path, "source")));
        var archive = ModPackageTools.Export(made.ModRoot, Path.Combine(path, "exports"));
        using var stream = File.OpenRead(archive);
        var mod = ModPackageTools.Import(stream, Path.Combine(path, "mods"), false, Path.Combine(path, "profile.json"));
        Check(mod.Selected && !mod.Replaced && mod.Id == Id, "data package imported and selected");
        var root = mod.Folder;
        var entry = ScenarioLibrary.Discover([root], null).Single(s => s.Id == Id);
        Check(ScenarioHistoryDraft.CanOpen(entry, root), "the wizard scenario is available in Country & history");
        var draft = ScenarioHistoryDraft.Open(entry, root, "ignored", nativeCopy: true);
        var stock = ScenarioHistorySource.Package(ScenarioHistorySource.StockFile("2024"), "2024");
        var opening = ScenarioHistorySource.Enumerate(stock, "2024", openingOnly: true);
        Check(draft.HasSavedVersion && !draft.Dirty && draft.HistoryFolder == Id &&
            draft.Paths.Count == opening.Count && opening.All(pair =>
                draft.Text(ScenarioHistorySource.Relative(Id, pair.Key)).ReplaceLineEndings() ==
                File.ReadAllText(pair.Value).ReplaceLineEndings()), $"{opening.Count} private opening files");
        Check(ScenarioHistorySource.Details.All(group => entry.Manifest.HistoryInherits[group] == "2024" &&
            !Directory.Exists(Path.Combine(root, "history", group))) && draft.CountryFigures("GBR").Personnel > 0,
            "inherited country and region data without private duplicates");
        Check(draft.HasTranslations && draft.ReadCaption("english").Title == Title &&
            draft.ReadCaption("russian").Brief.Contains("Studio"), "both translations editable");
    }

    private static ScenarioEntry Load(ModLoader loader, string path, out string root)
    {
        loader.Discover([Path.Combine(path, "mods")], ContentSelection.Load(Path.Combine(path, "profile.json")));
        loader.ApplyPresentation();
        root = loader.Packages.Single().PhysicalRoot;
        return ScenarioLibrary.Discover([root], null).Single(s => s.Id == Id);
    }

    private static Campaign Play(ModLoader loader, ScenarioEntry entry)
    {
        var game = ScenarioLibrary.Create(entry, 932);
        loader.ApplyCampaignData(game);
        if (!ScenarioWorldCheck.AttachMap(game, out var reason)) throw new InvalidOperationException(reason);
        Check(loader.ErrorCount == 0, "package data loaded " + string.Join(" | ", loader.Packages.Single().Errors.Take(2)));
        return game;
    }

    private static bool War(Campaign game) => game.Wars.Any(w => !w.Ended &&
        w.Opposes(game.NationByTag("RUS").Id, game.NationByTag("UKR").Id));
    private static bool Pact(Campaign game) =>
        CampaignDiplomacy.Peek(game, game.NationByTag("KOR").Id, game.NationByTag("JPN").Id)?.NonAggressionPact == true;

    internal static void Edit(string path)
    {
        var loader = new ModLoader();
        try
        {
            var entry = Load(loader, path, out var root);
            var game = Play(loader, entry);
            Check(game.Player.Tag == "GBR" && game.Date.Year == 2024 && War(game) && !Pact(game) &&
                game.NationByTag("GZA") != null && game.Organizations.Count > 0, "original 2024 opening");
            var draft = ScenarioHistoryDraft.Open(entry, root, "ignored", true);
            draft.RemoveLink("RUS", "UKR", Kind.War);
            draft.AddLink("KOR", "JPN", Kind.Pact);
            draft.SetCaptions(draft.ReadCaption("english"), new(Russian, "Новый пакт"));
            draft.Save();
            var revised = Load(loader, path, out _);
            var changed = Play(loader, revised);
            Check(!War(changed) && Pact(changed) && changed.NationByTag("GZA") != null &&
                !changed.Sponsorships.Any(s => s.ClientId == changed.NationByTag("UKR").Id) &&
                changed.Organizations.Count == game.Organizations.Count, "guided edits reach play without losing other records");

            // Leave all three opening categories explicitly empty apart from one new pact.
            var clean = ScenarioHistoryDraft.Open(revised, root, "unused", true);
            foreach (var file in clean.Paths.ToArray())
                clean.SetText(file, file.EndsWith("/00_pacts.json") ?
                    "{\n  \"pacts\": [],\n  \"author_data\": 1.230e+4\n}\n" : "{}\n");
            clean.AddLink("KOR", "JPN", Kind.Pact);
            clean.Save();
            ProtectExistingProject(path, root);
        }
        finally { loader.StopCode(); }
    }

    private static void ProtectExistingProject(string path, string root)
    {
        var files = Directory.GetFiles(root, "*", SearchOption.AllDirectories).ToDictionary(f => f, File.ReadAllBytes);
        var blocked = false;
        try { ModStudioScaffolder.Scaffold(Request(Path.Combine(path, "mods"))); }
        catch (InvalidDataException) { blocked = true; }
        Check(blocked && files.Count == Directory.GetFiles(root, "*", SearchOption.AllDirectories).Length &&
            files.All(p => File.ReadAllBytes(p.Key).SequenceEqual(p.Value)), "duplicate creation leaves every author file and backup intact");
    }

    internal static void Verify(string path)
    {
        var loader = new ModLoader();
        try
        {
            var entry = Load(loader, path, out var root);
            var game = Play(loader, entry);
            Check(game.Wars.Count == 0 && game.Sponsorships.Count == 0 && game.Organizations.Count == 0 &&
                game.NationByTag("GZA") == null &&
                game.Nations.All(n => !n.IsSubject) && Pact(game), "no inherited wars, organizations, subjects or factions");
            Check(ScenarioHistorySource.Categories.All(group => ScenarioHistory.Files(group).All(file =>
                Path.GetFullPath(file).StartsWith(root + Path.DirectorySeparatorChar, ScenarioHistorySource.FileComparison))),
                "opening readers use only the imported mod");
            var draft = ScenarioHistoryDraft.Open(entry, root, "unused", true);
            Check(!draft.Dirty && Loc.TextIn("russian", entry.Manifest.Name) == Russian &&
                Loc.TextIn("english", entry.Manifest.Name) == Title &&
                draft.Text(draft.Paths.Single(p => p.EndsWith("/00_pacts.json"))).Contains("1.230e+4"),
                "own translated title and author data on reopen");
            var stock = Play(loader, ScenarioLibrary.Discover([root], null).Single(s => s.Id == "2024"));
            Check(War(stock) && !Pact(stock) && stock.NationByTag("GZA") != null && stock.Organizations.Count > 0,
                "the installed bookmark keeps its opening while the edited package is enabled");
        }
        finally { loader.StopCode(); }
    }
}
