using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using DealOrForce.Simulation;
using Kind = DealOrForce.Simulation.ScenarioHistoryDraft.LinkKind;

static partial class ScenarioWorkshopTests
{
    private static void Check(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException("FAIL scenario workshop: " + label);
        Console.WriteLine("PASS scenario workshop: " + label);
    }

    private static void Refuses(Action action, string label)
    {
        try { action(); }
        catch (InvalidDataException) { Check(true, label); return; }
        Check(false, label);
    }

    [TestSuite("--scenario-workshop-only", IncludeInDefaultRun = false,
        Description = "Native country and unit edits, inherited state files, diplomacy, actual play, cold save and old folders.")]
    public static void Run()
    {
        var root = Path.Combine(Path.GetTempPath(), "dof-workshop-" + Guid.NewGuid().ToString("N"));
        var restore = ScenarioHistory.Capture();
        var content = ScenarioContent.Folders;
        var layer = ModOverlayPolicy.ScenarioLayer;
        try
        {
            var installed = ScenarioLibrary.Discover([], null, includeUnlisted: true);
            var modern = installed.Single(s => s.Id == "2024");
            Manual(modern, root);
            var draft = ScenarioHistoryDraft.Open(modern, root, "harbour");
            Country(draft);
            Diplomacy(draft);
            SaveAndPlay(root, draft);
            RoundTrip(root, draft.Id);
            Inherited(root, installed.Single(s => s.Id == "1986"));
            Neutral(root, installed.Single(s => s.Id == "2024_neutral"));
        }
        finally
        {
            restore();
            ScenarioContent.Use(content);
            ModOverlayPolicy.SetScenarioLayer(layer);
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    private static ScenarioEntry Find(string root, string id) =>
        ScenarioLibrary.Discover([root], null).Single(x => x.Id == id);

    private static string PathOf(ScenarioHistoryDraft draft, string key) =>
        ScenarioHistorySource.Relative(draft.Id, key);

    private static void Manual(ScenarioEntry source, string root)
    {
        var draft = ScenarioHistoryDraft.Open(source, root, "preexisting");
        var file = draft.Save();
        var before = File.ReadAllText(file);
        void Put(string category, string json)
        {
            var directory = Path.Combine(root, "history", category, draft.Id);
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "99_local.json"), json);
        }
        Put("countries", """{"KOR":{"treasury":145.75,"tax_rate":0.41}}""");
        Put("units", """{"KOR":76543}""");
        var entry = Find(root, draft.Id);
        var reopened = ScenarioHistoryDraft.Open(entry, root, "ignored");
        Check(!reopened.Dirty && reopened.Paths.Count(p => p.EndsWith("99_local.json")) == 2,
            "an older three-folder draft picks up both hand-authored files");
        reopened.Save();
        Check(File.ReadAllText(file) == before && !File.Exists(file + ".bak"), "browsing a legacy copy does not rewrite it");
        var world = ScenarioLibrary.Create(entry, 778);
        var nation = world.NationByTag("KOR");
        Check(nation.Treasury == 145.75f && nation.TaxRate == .41f &&
            MilitaryBootstrap.Personnel("KOR", 0) == 76543, "the running world reads the author's country and army files");
    }

    private static void Country(ScenarioHistoryDraft draft)
    {
        var capitals = PathOf(draft, "capitals/00_capitals.json");
        var states = PathOf(draft, "states/SRB.json");
        Check(draft.BrowsePaths.Count() > 256 && draft.Paths.Count == 8,
            "all native history is browsable without copying hundreds of state files");
        var stock = draft.Text(capitals);
        draft.SetText(capitals, stock.Replace("Seoul", "Harbour seat", StringComparison.Ordinal));
        draft.SetText(states, draft.Text(states) + "\n// note\n");
        draft.SetText(states, draft.Text(states).Replace("\n// note\n", ""));
        Check(draft.IsInherited(states) && !draft.IsInherited(capitals), "reverting a template avoids an unnecessary copy");
        var sheet = draft.CountryFigures("kor");
        Check(sheet.TaxRate == .2f && sheet.Personnel == 500000, "the sheet reads real stock values");
        Refuses(() => draft.EditCountry("KOR", new(100, .95f, 90000, 50), true), "invalid tax cannot partially update a country");
        Check(draft.PlayerCountry == "SRB" && draft.CountryFigures("KOR") == sheet, "a rejected edit preserves figures and seat");
        draft.EditCountry("KOR", new(145.75f, .41f, 76543, 56.5f), makePlayer: true);
        Check(draft.CountryFigures("KOR") == new ScenarioHistoryDraft.Figures(145.75f, .41f, 76543, 56.5f),
            "guided values are immediately visible through the file reader");
    }

    private static void Diplomacy(ScenarioHistoryDraft draft)
    {
        var pacts = PathOf(draft, "diplomacy/00_pacts.json");
        var original = draft.Text(pacts);
        var notes = original.Split('\n').Where(line => line.TrimStart().StartsWith("//")).ToArray();
        draft.AddLink("KOR", "JPN", Kind.Pact);
        Refuses(() => draft.AddLink("JPN", "KOR", Kind.Pact), "reverse duplicate is blocked before the file changes");
        Refuses(() => draft.AddLink("JPN", "KOR", Kind.War), "a pact and an opening war require an explicit choice");
        draft.RemoveLink("KOR", "JPN", Kind.Pact);
        Check(!draft.Links("KOR", "JPN").Any() && notes.All(n => draft.Text(pacts).Contains(n)),
            "removing one pact preserves every neighbouring comment");
        Refuses(() => draft.RemoveLink("USA", "CAN", Kind.Alliance), "one pair cannot silently dissolve a multilateral alliance");
        draft.AddLink("KOR", "JPN", Kind.Pact);
        draft.AddLink("JPN", "AUS", Kind.Alliance, "Harbour league");
        draft.AddLink("CHL", "ARG", Kind.War, "Harbour dispute");
        Check(notes.All(n => draft.Text(pacts).Contains(n)), "adding diplomacy keeps the author's notes");
    }

    private static void SaveAndPlay(string root, ScenarioHistoryDraft draft)
    {
        var saved = draft.Save();
        Check(!draft.Dirty && draft.Paths.Count == 11 && !File.Exists(Path.Combine(Path.GetDirectoryName(saved)!, "world.json")),
            "only two small figure files and one changed capital file join the opening");
        Check(!Directory.Exists(Path.Combine(root, "history", "states", draft.Id)), "browsing regions writes no state history");
        var entry = Find(root, draft.Id);
        var world = ScenarioLibrary.Create(entry, 778);
        Check(world.Player.Tag == "KOR" && world.Player.Treasury == 145.75f && world.Player.TaxRate == .41f,
            "the selected seat and economy are active at game start");
        Check(CapitalCatalog.TryGet("KOR", out var capital) && capital.Name == "Harbour seat" &&
            ScenarioHistory.Files("capitals").Count == 1, "the changed capitals table replaces exactly one stock source");
        Check(MilitaryBootstrap.Personnel("KOR", 0) == 76543, "the private personnel table reaches military bootstrap");
        var korea = world.Player.Id;
        var japan = world.NationByTag("JPN").Id;
        Check(CampaignDiplomacy.Peek(world, korea, japan)?.NonAggressionPact == true &&
            CampaignDiplomacy.Peek(world, japan, world.NationByTag("AUS").Id)?.Stance == DiplomaticStance.Allied,
            "the pair pact and alliance both reach real relations");
        Check(world.Wars.Count(w => w.Name == "Harbour dispute") == 1, "the new war opens once");
        ColdLoad(root, world);
    }

    private static void ColdLoad(string root, Campaign world)
    {
        MapRasterCatalog.ResetCatalog();
        TerrainCatalog.ResetCatalog();
        if (!MapRasterCatalog.TryBuildProvinceTopology(WorldMapSource.States, WorldMapSource.Control,
                WorldMapSource.Width, WorldMapSource.Height, out var map, out var why)) throw new InvalidOperationException(why);
        world.AttachProvinceTopology(map);
        Check(world.NationByTag("KOR").CapitalName == "Harbour seat" &&
            world.NationByTag("ISL").CapitalCityId == "reykjavik_isl",
            "a private replacement of the stock capital table changes only the chosen country's name on the map");
        world.IsPaused = false;
        world.TickDay();
        Check(world.ElapsedDays == 1 && world.SimulationFault.Length == 0, "the new start completes one full day");
        var saveRoot = Path.Combine(root, "saves");
        var before = CampaignFingerprint.Of(world);
        SaveSystem.Save(saveRoot, "workshop", world, "");
        ScenarioHistory.UseBase();
        ScenarioHistory.RegisterScenario(world.ScenarioId, Path.Combine(root, "unrelated"));
        var result = ScenarioHistory.ReadWithRoots([root], () => SaveSystem.Load(saveRoot, "workshop", ""));
        Check(result.Success && result.Campaign.ScenarioId == world.ScenarioId && CampaignFingerprint.Of(result.Campaign) == before,
            "one played day survives a direct save load without opening the chooser: " + result.Warning);
        Check(CapitalCatalog.TryGet("KOR", out var capital) && capital.Name == "Harbour seat" &&
            result.Campaign.NationByTag("KOR").CapitalName == capital.Name &&
            MilitaryBootstrap.Personnel("KOR", 0) == 76543, "cold load restores the private lazy catalogues");
    }

    private static void RoundTrip(string root, string id)
    {
        var entry = Find(root, id);
        var path = Path.Combine(root, "history", "countries", id, "zz_workshop.json");
        var author = File.ReadAllText(path);
        author = author.Insert(author.IndexOf('{', author.IndexOf("KOR", StringComparison.Ordinal)) + 1,
            "\n// hand authored\n\"unknown\":{\"raw\":1.2300e+4},");
        File.WriteAllText(path, author);
        var draft = ScenarioHistoryDraft.Open(entry, root, "other");
        Check(!draft.Dirty && draft.PlayerCountry == "KOR" && draft.CountryFigures("KOR").TaxRate == .41f,
            "a saved copy restores the visible figures and seat");
        draft.EditCountry("KOR", new(null, .32f, null, null));
        var units = Path.Combine(root, "history", "units", id, "zz_workshop.json");
        var army = File.ReadAllText(units);
        File.WriteAllText(units, army + " ");
        Refuses(() => draft.Save(), "another changed file blocks an entire guided save");
        Check(File.ReadAllText(path) == author && draft.Dirty, "a stale save leaves the author file and draft intact");
        File.WriteAllText(units, army);
        draft.Save();
        var after = File.ReadAllText(path);
        Check(after.Contains("// hand authored") && after.Contains("1.2300e+4") && File.ReadAllText(path + ".bak") == author,
            "unknown fields, original number lexemes, comments and exact backup survive a nested change");
        var fresh = ScenarioLibrary.Create(entry, 778);
        Check(fresh.Player.TaxRate == .32f, "a stale picker card still launches the new version of the same ID");
        File.Delete(units);
        Refuses(() => ScenarioLibrary.Create(entry, 778), "a missing private file cannot silently restore stock values");
        File.WriteAllText(units, army);
    }

    private static void Inherited(string root, ScenarioEntry source)
    {
        var draft = ScenarioHistoryDraft.Open(source, root, "port_1986");
        Check(draft.Countries.Any(c => c.Tag == "SOV") && draft.Countries.All(c => c.Tag != "RUS"),
            "historical choices come from the original CSV roster");
        var states = PathOf(draft, "states/SRB.json");
        var capitals = PathOf(draft, "capitals/00_capitals.json");
        draft.SetText(states, "// pre-existing weight\n" + draft.Text(states));
        draft.SetText(capitals, draft.Text(capitals).Replace("Seoul", "Old seat", StringComparison.Ordinal));
        var world = ScenarioWorld.Read(draft.Save());
        ScenarioHistory.UseWorld(world);
        var files = ScenarioHistory.Files("states", out var inherit);
        var exact = Path.GetFullPath(Path.Combine(root, states));
        Check(files.Count(p => p == exact) == 1 && files.Take(inherit).Contains(exact),
            "an inherited state remains in the weighted layer, exactly once");
        Check(CapitalCatalog.TryGet("KOR", out var capital) && capital.Name == "Old seat",
            "the inherited capital is replaced in the same position");
    }

    private static void Neutral(string root, ScenarioEntry neutral)
    {
        var draft = ScenarioHistoryDraft.Open(neutral, root, "quiet_harbour");
        draft.EditCountry("KOR", new(null, .37f, 54321, null), true);
        Refuses(() => draft.AddLink("KOR", "JPN", Kind.Pact), "the neutral switch explains why a treaty would not start");
        draft.Save();
        var world = ScenarioLibrary.Create(Find(root, draft.Id), 778);
        Check(world.Player.Tag == "KOR" && world.Player.TaxRate == .37f && world.Wars.Count == 0,
            "neutral 2024 retains country edits and opens without wars");
    }
}
