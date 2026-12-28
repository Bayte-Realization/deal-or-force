using System;
using System.IO;
using System.Linq;
using DealOrForce.Modding;
using DealOrForce.Simulation;
using Caption = DealOrForce.Simulation.ScenarioHistoryDraft.Caption;

static class ScenarioAuthorDiskTests
{
    internal const string Package = "port_studio";
    internal static readonly string[] Bookmarks = ["1986", "2024", "1986_neutral", "2024_neutral"];
    private const string Tag = "KOR";
    private const string Extra = "\"port_note\":{\"line\":[null,1.2300e+4,\"Берег\"]}, // author\n";
    private static string Figure(string id, string group) => $"history/{group}/{id}/zz_workshop.json";
    private static Caption En(string source) => new($"Eastern ports ({source})", "Review the coast.");
    private static Caption Ru(string source, bool revised = false) =>
        new($"Восточные порты ({source})", revised ? "Проверьте гавани." : "Осмотрите берег.");

    private static void Check(bool success, string detail)
    {
        if (!success) throw new InvalidOperationException("FAIL author disk " + detail);
        Console.WriteLine("PASS author disk " + detail);
    }

    [TestSuite("--scenario-author-disk-only", IncludeInDefaultRun = false,
        Description = "Native bookmarks in one author package, bilingual picker, mixed-case rows and profile isolation.")]
    public static void Run()
    {
        var path = Path.Combine(Path.GetTempPath(), "dof-author-" + Guid.NewGuid().ToString("N"));
        var language = Loc.Language;
        var restore = ScenarioHistory.Capture();
        var content = ScenarioContent.Folders;
        var layer = ModOverlayPolicy.ScenarioLayer;
        try
        {
            Seed(path);
            Reopen(path, false);
            Reopen(path, true);
            Disable(path);
        }
        finally
        {
            MapCatalog.SetModRoots([]);
            Loc.ResetCatalog();
            Loc.Language = language;
            restore();
            ScenarioContent.Use(content);
            ModOverlayPolicy.SetScenarioLayer(layer);
            if (Directory.Exists(path)) Directory.Delete(path, true);
        }
    }

    internal static void Seed(string path)
    {
        var made = ModStudioScaffolder.Scaffold(new(Path.Combine(path, "mods"), Package,
            "Eastern ports", "Studio", ModScaffoldKind.Scenario));
        var existing = made.CreatedFiles.ToDictionary(file => file, File.ReadAllText);
        var installed = ScenarioLibrary.Discover([], null, includeUnlisted: true);
        foreach (var source in Bookmarks)
        {
            var id = "port_" + source;
            var draft = ScenarioHistoryDraft.Open(installed.Single(s => s.Id == source), made.ModRoot, id, nativeCopy: true);
            draft.SetCaptions(En(source), Ru(source));
            draft.EditCountry(Tag, new(317.25f, .32f, 145678, null), true);
            var file = draft.Save();
            var raw = File.ReadAllText(file);
            File.WriteAllText(file, raw.Insert(raw.IndexOf('{') + 1, "\n" + Extra));
            foreach (var language in new[] { "english", "russian" })
            {
                var caption = Path.Combine(made.ModRoot, ScenarioHistoryDraft.CaptionPath(id, language));
                File.WriteAllText(caption, File.ReadAllText(caption).Insert(1, "\n// translator\n\"port." + id + "\":\"OK\","));
            }
            // Existing hand-edited rows use the game's case-insensitive spelling.
            File.WriteAllText(Path.Combine(made.ModRoot, Figure(id, "countries")),
                "{\n  \"kOr\": {" + Extra + " \"treasury\": 317.25, \"tax_rate\": 0.32 }\n}\n");
            File.WriteAllText(Path.Combine(made.ModRoot, Figure(id, "units")),
                "{\n  " + Extra + " \"koR\": 145678\n}\n");
            File.WriteAllText(Path.Combine(made.ModRoot, $"history/diplomacy/{id}/91_notes.json"),
                "{\n" + Extra + "\"port_extension\":[[\"KOR\",\"JPN\"]]\n}\n");
            Check(!draft.Dirty && draft.NeutralStart == source.EndsWith("_neutral"), id + " saved with own history");
        }
        Check(existing.All(pair => File.ReadAllText(pair.Key) == pair.Value), "starter and descriptor retained");
        var choice = new ContentSelection();
        choice.Mods[Package] = true;
        choice.Save(Path.Combine(path, "profile.json"));
    }

    private static string[] Load(ModLoader loader, string path)
    {
        loader.Discover([Path.Combine(path, "mods")], ContentSelection.Load(Path.Combine(path, "profile.json")));
        loader.ApplyPresentation();
        return loader.Packages.Select(p => p.PhysicalRoot).ToArray();
    }

    internal static void Reopen(string path, bool revised)
    {
        var loader = new ModLoader();
        try
        {
            var roots = Load(loader, path);
            var root = roots.Single();
            var installed = ScenarioLibrary.Discover(roots, null);
            Loc.Language = "russian";
            var local = ScenarioLibrary.Discover(roots, Path.Combine(root, "scenarios"));
            foreach (var source in Bookmarks)
            {
                var id = "port_" + source;
                var entry = installed.Single(s => s.Id == id);
                var preview = local.Single(s => s.Id == id);
                var draft = ScenarioHistoryDraft.Open(preview, root, "ignored", nativeCopy: true);
                var ru = Ru(source, revised);
                Check(draft.Id == id && draft.HasSavedVersion && !draft.Dirty &&
                    draft.ReadCaption("english") == En(source) && draft.ReadCaption("russian") == ru &&
                    preview.Name == ru.Title && preview.Description == ru.Brief &&
                    Loc.TextIn("english", entry.Manifest.Name) == En(source).Title &&
                    Loc.TextIn("english", entry.Manifest.Description) == En(source).Brief &&
                    Loc.TextIn("russian", entry.Manifest.Name) == ru.Title &&
                    Loc.TextIn("russian", entry.Manifest.Description) == ru.Brief &&
                    Loc.TextIn("russian", "port." + id) == "OK", id + " both languages and local preview");
                var game = ScenarioLibrary.Create(entry, 932);
                loader.ApplyCampaignData(game);
                Check(loader.ErrorCount == 0, id + " package load " + string.Join(" | ", loader.Packages.Single().Errors.Take(2)));
                var cash = revised ? 319.75f : 317.25f;
                var army = revised ? 145789 : 145678;
                Check(game.Player.Tag == Tag && game.Player.Treasury == cash && game.Player.TaxRate == .32f &&
                    MilitaryBootstrap.Personnel(Tag, 0) == army && game.Date.Year.ToString() == source[..4],
                    $"{id} in play {game.Player.Tag} {game.Player.Treasury} {MilitaryBootstrap.Personnel(Tag, 0)} {game.Player.TaxRate}");
                var figures = draft.CountryFigures(Tag);
                Check(figures.Treasury == cash && figures.Personnel == army && figures.TaxRate == .32f,
                    $"{id} in form {figures.Treasury} {figures.Personnel} {figures.TaxRate}");
                if (!revised) Revise(root, draft, source);
                else
                {
                    if (!ScenarioWorldCheck.AttachMap(game, out var reason)) throw new InvalidOperationException(reason);
                    if (source.EndsWith("_neutral"))
                        Check(game.Wars.Count == 0 && game.Organizations.Count == 0 && game.Nations.All(n => !n.IsSubject),
                            id + " neutral after full map attachment");
                    else Check(game.Wars.Count > 0, id + " still has opening wars");
                    if (source == "2024") ProtectHandwrittenRows(draft);
                    draft.Save();
                }
            }
        }
        finally { loader.StopCode(); }
    }

    private static void Revise(string root, ScenarioHistoryDraft draft, string source)
    {
        var id = draft.Id;
        var countries = Figure(id, "countries");
        var units = Figure(id, "units");
        var country = draft.Text(countries);
        var army = draft.Text(units);
        var file = ScenarioHistoryDraft.CaptionPath(id, "russian");
        var ru = File.ReadAllText(Path.Combine(root, file));
        var untouched = new[] { "manifest.json", $"scenarios/{id}/scenario.json",
            $"history/diplomacy/{id}/91_notes.json", ScenarioHistoryDraft.CaptionPath(id, "english") }
            .Select(name => Path.Combine(root, name)).ToDictionary(name => name, File.ReadAllBytes);
        draft.EditCountry("kor", new(319.75f, null, 145789, null));
        draft.SetCaptions(En(source), Ru(source, true));
        draft.Save();
        Check(draft.Text(countries) == country.Replace("317.25", "319.75") &&
            draft.Text(units) == army.Replace("145678", "145789") &&
            File.ReadAllText(Path.Combine(root, file)) == ru.Replace(Ru(source).Brief, Ru(source, true).Brief) &&
            File.ReadAllText(Path.Combine(root, countries + ".bak")) == country &&
            File.ReadAllText(Path.Combine(root, units + ".bak")) == army &&
            File.ReadAllText(Path.Combine(root, file + ".bak")) == ru,
            id + " exact same keys, private fields, translator comments and backups");
        Check(untouched.All(pair => File.ReadAllBytes(pair.Key).SequenceEqual(pair.Value) && !File.Exists(pair.Key + ".bak")),
            id + " no rewrite of descriptors, English or unknown diplomacy");
    }

    private static void ProtectHandwrittenRows(ScenarioHistoryDraft draft)
    {
        var country = Figure(draft.Id, "countries");
        var units = Figure(draft.Id, "units");
        foreach (var (path, raw) in new[] {
            (country, """{"JPN":{"treasury":1},"jPn":{"tax_rate":0.41}}"""),
            (units, """{"JPN":13,"jpN":20}"""),
            (units, """{"jpN":{"mod_cost":1.230e+4}}""") })
        {
            var old = draft.Text(path);
            draft.SetText(path, raw);
            var before = (draft.Text(country), draft.Text(units), draft.PlayerCountry);
            if (path == country)
            {
                var values = draft.CountryFigures("JPN");
                Check(values.Treasury == 1 && values.TaxRate == .41f, "partial rows layer in file order");
            }
            var blocked = false;
            try { draft.EditCountry("JPN", new(19.25f, null, 1900, null), true); }
            catch (InvalidDataException ex) { blocked = ex.Message.Contains(path) && ex.Message.Contains("JPN"); }
            Check(blocked && before == (draft.Text(country), draft.Text(units), draft.PlayerCountry),
                "ambiguous or custom value protected with file and country " + path);
            draft.SetText(path, old);
            Check(!draft.Dirty, "raw repair restores the clean draft");
        }
    }

    internal static void Disable(string path)
    {
        var choice = new ContentSelection();
        choice.Mods[Package] = false;
        choice.Save(Path.Combine(path, "profile.json"));
        var loader = new ModLoader();
        try
        {
            var roots = Load(loader, path);
            var installed = ScenarioLibrary.Discover(roots, null);
            Check(roots.Length == 0 && Bookmarks.All(source =>
                installed.All(s => s.Id != "port_" + source) &&
                Loc.TextIn("russian", "port.port_" + source) is null && Loc.TextIn("english", "port.port_" + source) is null),
                "package disabled, no scenarios or captions left behind");
        }
        finally { loader.StopCode(); }
    }
}
