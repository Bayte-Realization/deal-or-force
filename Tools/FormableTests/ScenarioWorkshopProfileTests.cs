using System;
using System.IO;
using System.Linq;
using DealOrForce.Modding;
using DealOrForce.Simulation;
using Caption = DealOrForce.Simulation.ScenarioHistoryDraft.Caption;

static class ScenarioWorkshopProfileTests
{
    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("FAIL scenario profile: " + detail);
        Console.WriteLine("PASS scenario profile: " + detail);
    }

    private const string Id = "harbour_neutral";
    private const string Package = "editor_workspace";
    private static readonly Caption English = new("A quiet harbour", "Choose your first partner.");
    private static readonly Caption Russian = new("Тихая гавань", "Выберите первого партнёра.");

    [TestSuite("--scenario-workshop-profile-only", IncludeInDefaultRun = false,
        Description = "Bilingual native mod, explicit clean profile reload, rollback, neutral day-one pact and cold save.")]
    public static void Run()
    {
        var temp = Path.Combine(Path.GetTempPath(), "dof-workshop-profile-" + Guid.NewGuid().ToString("N"));
        var mods = Path.Combine(temp, "mods");
        var root = Path.Combine(mods, Package);
        var language = Loc.Language;
        var restore = ScenarioHistory.Capture();
        var loader = new ModLoader();
        try
        {
            var stock = ScenarioLibrary.Find("2024_neutral");
            var manifest = Create(root, stock);
            var entry = Preview(root);
            ManualChanges(root, entry);
            PublicationConflict(root, stock);
            var profile = Path.Combine(temp, "profile.json");
            var choice = new ContentSelection();
            choice.Mods[Package] = true;
            choice.Save(profile);
            var world = LoadEnabled(loader, mods, ContentSelection.Load(profile));
            PlayNeutral(world, root, temp);
            Disable(loader, mods, choice, manifest);
        }
        finally
        {
            loader.StopCode();
            MapCatalog.SetModRoots([]);
            Loc.ResetCatalog();
            Loc.Language = language;
            ScenarioContent.Clear();
            restore();
            if (Directory.Exists(temp)) Directory.Delete(temp, true);
        }
    }

    private static string Translation(string root, string language) =>
        Path.Combine(root, ScenarioHistoryDraft.CaptionPath(Id, language));

    private static string Create(string root, ScenarioEntry stock)
    {
        var draft = ScenarioHistoryDraft.Open(stock, root, Id);
        draft.EditCountry("KOR", new(144.25f, .34f, 90234, null), true);
        draft.SetCaptions(English, Russian);
        var manifest = draft.Save();
        Check(!draft.Dirty && File.Exists(Path.Combine(root, "manifest.json")),
            "a standard mod manifest and saved titles are present");
        Check(File.ReadAllText(Translation(root, "russian")).Contains(Russian.Title),
            "Russian text remains directly readable in the native translation file");
        Check(!File.Exists(Path.Combine(root, "scenarios", Id, "world.json")), "the author never has to ship world.json");
        return manifest;
    }

    private static ScenarioEntry Preview(string root)
    {
        Loc.Language = "russian";
        var entry = ScenarioLibrary.Discover([], Path.Combine(root, "scenarios")).Single(s => s.Id == Id);
        Check(entry.Name == Russian.Title && entry.Description == Russian.Brief,
            "a detached workspace shows its own language without loading code or registering a catalogue");
        var draft = ScenarioHistoryDraft.Open(entry, root, "ignored");
        Check(draft.HasTranslations && !draft.Dirty && draft.ReadCaption("english") == English &&
              draft.ReadCaption("russian") == Russian, "reopening the detached draft restores both texts without marking an edit");
        var target = Path.Combine(root, "detached");
        var copied = ScenarioHistoryDraft.Open(entry, target, "harbour_copy");
        var path = copied.Save();
        var data = ScenarioJsonFields.Object(File.ReadAllText(path));
        Check(data["name"]!.GetValue<string>().Contains("harbour_copy") &&
              File.ReadAllText(Path.Combine(target, "localization", "russian", "scenario_harbour_copy.json")).Contains(Russian.Title),
              "copying between packages gives translated texts a new namespace");
        return entry;
    }

    private static void ManualChanges(string root, ScenarioEntry entry)
    {
        var en = Translation(root, "english");
        var ru = Translation(root, "russian");
        var raw = File.ReadAllText(en).Insert(1, "\n// from the translator\n\"manual.key\":\"Keep me\",");
        File.WriteAllText(en, raw);
        var russian = File.ReadAllText(ru);
        var draft = ScenarioHistoryDraft.Open(entry, root, "ignored");
        draft.SetCaptions(English with { Title = "Harbour council" }, Russian with { Title = "Совет гавани" });
        File.WriteAllText(ru, russian + "\n");
        var stale = false;
        try { draft.Save(); } catch (InvalidDataException) { stale = true; }
        Check(stale && File.ReadAllText(en) == raw && draft.Dirty, "an external Russian edit protects both languages");
        File.WriteAllText(ru, russian);
        Directory.CreateDirectory(ru + ".bak");
        var failed = false;
        try { draft.Save(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed = true; }
        Directory.Delete(ru + ".bak");
        Check(failed && File.ReadAllText(en) == raw && File.ReadAllText(ru) == russian && draft.Dirty,
            "a failure on the second replacement restores the first file and preserves the draft");
        draft.Save();
        var after = File.ReadAllText(en);
        Check(after.Contains("manual.key") && after.Contains("// from the translator") && File.ReadAllText(en + ".bak") == raw,
            "manual keys and notes survive with an exact English backup");
        Check(File.ReadAllText(ru + ".bak") == russian, "the Russian file has its own backup");
    }

    private static void PublicationConflict(string root, ScenarioEntry stock)
    {
        var draft = ScenarioHistoryDraft.Open(stock, root, "harbour_clash");
        var yaml = Path.Combine(root, "localization", "russian", "scenario_harbour_clash.yaml");
        const string authored = "# existing translation\nother: value\n";
        File.WriteAllText(yaml, authored);
        draft.SetCaptions(English, Russian);
        var rejected = false;
        try { draft.Save(); } catch (InvalidDataException) { rejected = true; }
        Check(rejected && File.ReadAllText(yaml) == authored &&
              !File.Exists(Path.Combine(root, "scenarios", draft.Id, "scenario.json")),
              "a YAML twin is never shadowed or overwritten");
    }

    private static Campaign LoadEnabled(ModLoader loader, string mods, ContentSelection choice)
    {
        loader.Discover([mods], choice);
        loader.ApplyPresentation();
        var package = loader.Packages.Single(p => p.Manifest.Id == Package);
        var entry = ScenarioLibrary.Discover([package.PhysicalRoot], null).Single(s => s.Id == Id);
        var manifest = entry.Manifest;
        Check(Loc.TextIn("english", manifest.Name) == "Harbour council" &&
            Loc.TextIn("russian", manifest.Name) == "Совет гавани", "a fresh enabled package loads both revised titles");
        Check(Loc.TextIn("russian", manifest.Description) == Russian.Brief &&
            Loc.TextIn("english", manifest.Description) == English.Brief, "the regular loader resolves each opening brief");
        var world = ScenarioLibrary.Create(entry, 932);
        loader.ApplyCampaignData(world);
        Check(world.Player.Tag == "KOR" && world.Player.Treasury == 144.25f && MilitaryBootstrap.Personnel("KOR", 0) == 90234,
            "real package activation retains the scenario's own economy and army");
        return world;
    }

    private static void PlayNeutral(Campaign world, string root, string temp)
    {
        MapRasterCatalog.ResetCatalog();
        TerrainCatalog.ResetCatalog();
        if (!MapRasterCatalog.TryBuildProvinceTopology(WorldMapSource.States, WorldMapSource.Control,
            WorldMapSource.Width, WorldMapSource.Height, out var map, out var why)) throw new InvalidOperationException(why);
        world.AttachProvinceTopology(map);
        Check(world.Wars.Count == 0 && world.Organizations.Count == 0 && world.Nations.All(n => !n.IsSubject),
            "loading the full package introduces no wars, blocs or subjects");
        Check(world.ProvinceController.SequenceEqual(map.ProvinceToNation) && world.ProvinceOccupation.All(v => v == 0),
            "every home province is under domestic control before day one");
        world.IsPaused = false;
        world.TickDay();
        Check(world.ElapsedDays == 1 && world.SimulationFault.Length == 0, "the neutral start completes its first day");
        var player = world.Player.Id;
        var other = world.NationByTag("JPN").Id;
        SignPact(world, player, other);
        var saves = Path.Combine(temp, "saves");
        var fingerprint = CampaignFingerprint.Of(world);
        SaveSystem.Save(saves, "pact", world, "");
        ScenarioHistory.UseBase();
        ScenarioHistory.RegisterScenario(Id, Path.Combine(temp, "other"));
        var load = ScenarioHistory.ReadWithRoots([root], () => SaveSystem.Load(saves, "pact", ""));
        Check(load.Success && load.Campaign.ScenarioId == Id && CampaignFingerprint.Of(load.Campaign) == fingerprint,
            "direct restore after a played day keeps the exact campaign fingerprint: " + load.Warning);
        Check(CampaignDiplomacy.Peek(load.Campaign, player, other)?.NonAggressionPact == true,
            "reloading preserves the new pact and does not reset diplomacy");
    }

    private static void SignPact(Campaign world, int player, int other)
    {
        var offer = new ProposeAgreementCommand { IssuerId = other, TargetId = player, Kind = AgreementKind.NonAggressionPact };
        world.Commands.Enqueue(offer);
        world.Commands.ApplyAll(world);
        Check(offer.Result == AgreementResult.Offered, "a real proposal reaches the player on day one: " + offer.Reason);
        var accept = new AnswerAgreementCommand { IssuerId = player, TargetId = other, Accept = true };
        world.Commands.Enqueue(accept);
        world.Commands.ApplyAll(world);
        Check(accept.Result == AgreementResult.Signed && CampaignDiplomacy.Peek(world, player, other)?.NonAggressionPact == true,
            "the player can sign the first pact through the normal command queue");
    }

    private static void Disable(ModLoader loader, string mods, ContentSelection choice, string manifest)
    {
        var key = ScenarioJsonFields.Object(File.ReadAllText(manifest))["name"]!.GetValue<string>();
        choice.Mods[Package] = false;
        loader.Discover([mods], choice);
        loader.ApplyPresentation();
        var roots = loader.Packages.Select(p => p.PhysicalRoot);
        Check(Loc.TextIn("english", key) is null && Loc.TextIn("russian", key) is null &&
            ScenarioLibrary.Discover(roots, null).All(s => s.Id != Id),
            "disabling the package removes both translations and the scenario from new games");
        var standard = ScenarioLibrary.Create(ScenarioLibrary.Find("2024"), 932);
        Check(standard.Wars.Count > 0 && standard.Nations.Any(n => n.IsSubject), "ordinary 2024 keeps its historical opening");
    }
}
