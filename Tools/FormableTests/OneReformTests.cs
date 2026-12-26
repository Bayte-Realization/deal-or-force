using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using DealOrForce.Modding;
using DealOrForce.Simulation;

static class OneReformTests
{
    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("FAIL one reform: " + detail);
        Console.WriteLine("PASS one reform: " + detail);
    }

    private static void Declines(Action action, string key, string detail)
    {
        try { action(); }
        catch (OneReformProblem problem)
        {
            Check(problem.Message.Contains(key, StringComparison.Ordinal), detail + " | " + problem.Message);
            return;
        }
        Check(false, detail);
    }

    [TestSuite("--one-reform-only", IncludeInDefaultRun = false,
        Description = "Build a disabled bilingual event package, open and edit it, activate, play both choices, save and disable.")]
    public static void Run()
    {
        var temp = Path.Combine(Path.GetTempPath(), "dof-night-" + Guid.NewGuid().ToString("N"));
        var mods = Path.Combine(temp, "mods");
        var restore = ScenarioHistory.Capture();
        var content = ScenarioContent.Folders;
        var language = Loc.Language;
        var loader = new ModLoader();
        try
        {
            Loc.Language = "english";
            ScenarioHistory.UseBase();
            var draft = OneReformDraft.Starter();
            var profile = new ContentSelection();
            var workspace = new OneReformWorkspace(mods, ["old_toggle"], []);
            var root = CreatePackage(workspace, draft, mods);
            Edit(workspace, draft, root);
            loader.Discover([mods], profile);
            Check(loader.AvailableMods.Single().Manifest.Id == draft.Id && loader.Packages.Count == 0,
                "discovery sees a data package and leaves it disabled");
            profile.Mods[draft.Id] = true;
            profile.Save(Path.Combine(temp, "selection.json"));
            loader.Discover([mods], ContentSelection.Load(Path.Combine(temp, "selection.json")));
            loader.ApplyPresentation();
            var world = ScenarioLibrary.Create(ScenarioLibrary.Find("2024"), 472);
            loader.ApplyCampaignData(world);
            Check(loader.Packages.Count == 1 && !loader.HasRuntimeCode && EventCatalog.Find(draft.Id) is not null,
                "a fresh selection activates the event without any runtime code");
            Check(Loc.TextIn("english", draft.TitleKey) == "The second shift" &&
                Loc.TextIn("russian", draft.TitleKey) == draft.Russian, "the native loader reads both edited languages");
            Play(temp, world, draft);
            Disable(loader, mods, draft);
        }
        finally
        {
            loader.StopCode();
            MapCatalog.SetModRoots([]);
            ScenarioContent.Use(content);
            restore();
            EventCatalog.ResetCatalog();
            Loc.ResetCatalog();
            Loc.Language = language;
            if (Directory.Exists(temp)) Directory.Delete(temp, true);
        }
    }

    private static string CreatePackage(OneReformWorkspace workspace, OneReformDraft draft, string mods)
    {
        Declines(() => workspace.Create(draft with { Id = "../outside" }), Loc.Get("studio.reform.id_error"),
            "path traversal cannot name a package");
        Declines(() => workspace.Create(draft with { Id = "old_toggle" }), "old_toggle",
            "a stale launcher preference cannot enable a replacement package");
        Declines(() => workspace.Create(draft with { Id = "year_of_elections_2024" }), "events/60_dated_history.json:2",
            "existing game event reports its relative file and real line");
        Declines(() => workspace.Create(draft with { Tag = "ZZZZ" }), "ZZZZ", "a broken country reference is refused");
        Check(!Directory.Exists(mods), "checking a draft writes no folders and changes no campaign");
        var root = workspace.Create(draft);
        Check(Directory.GetFiles(root, "*", SearchOption.AllDirectories).Length == 4 &&
            File.Exists(Path.Combine(root, draft.EventFile)) && EventCatalog.Find(draft.Id) is null,
            "a normal manifest, event and two translation files are the entire package");
        workspace.CheckSaved(draft);
        var manifest = File.ReadAllText(Path.Combine(root, "manifest.json"));
        Declines(() => workspace.Create(draft), draft.Id, "creating the same mod twice is refused");
        Check(File.ReadAllText(Path.Combine(root, "manifest.json")) == manifest && !manifest.Contains(root),
            "creating a package never publishes a local directory or overwrites a previous manifest");
        return root;
    }

    private static void Edit(OneReformWorkspace workspace, OneReformDraft draft, string root)
    {
        var file = Path.Combine(root, draft.EventFile);
        var original = File.ReadAllText(file);
        var invalid = original.Replace("\"SRB\"", "\"BAD_COUNTRY\"");
        File.WriteAllText(file, invalid);
        var line = invalid.Split("BAD_COUNTRY")[0].Count(c => c == '\n') + 1;
        Declines(() => workspace.CheckSaved(draft), draft.EventFile + " · line " + line,
            "a hand-edit reports the exact line and relative path");
        Check(File.ReadAllText(file) == invalid, "checking never repairs an author's file silently");
        File.WriteAllText(file, original);
        Check(ModStudioDocument.TryLoadFromMod(root, ModStudioCategory.Event, Path.GetFileName(file),
            out var doc, out var error) && doc.GetField("title_ru") == draft.Russian, "normal Studio can reopen the event " + error);
        doc.SetField("title", "The second shift");
        doc.SaveToMod(root);
        var body = JsonNode.Parse(File.ReadAllText(file))![draft.Id]!;
        Check(body["date"]!.GetValue<string>() == OneReformDraft.Opening &&
            body["trigger"]!["tags"]![0]!.GetValue<string>() == draft.Tag &&
            body["options"]![0]!["effects"]!["state.literacy"]!.GetValue<float>() == .002f &&
            File.ReadAllText(file + ".bak") == original, "guided edits preserve date, trigger, extra effect and exact backup");
        workspace.CheckSaved(draft);
    }

    private static void Play(string temp, Campaign world, OneReformDraft draft)
    {
        MapRasterCatalog.ResetCatalog();
        TerrainCatalog.ResetCatalog();
        if (!MapRasterCatalog.TryBuildProvinceTopology(WorldMapSource.States, WorldMapSource.Control,
            WorldMapSource.Width, WorldMapSource.Height, out var map, out var why)) throw new InvalidOperationException(why);
        world.AttachProvinceTopology(map);
        world.IsPaused = false;
        world.TickDay();
        Check(world.Player.Tag == draft.Tag && world.ElapsedDays == 1 && string.IsNullOrEmpty(world.SimulationFault),
            "the normal 2024 start plays the opening day as the selected country");
        var pending = world.PendingEvents.Single(item => item.Title == draft.TitleKey);
        Check(pending.Options.Length == 2 && pending.NationId == world.Player.Id &&
            world.Nations.Count(n => n.EventMemory.ContainsKey("history:" + draft.Id)) == 1,
            "the dated prompt reaches only the target human with two options");
        var saves = Path.Combine(temp, "saves");
        var before = CampaignFingerprint.Of(world);
        SaveSystem.Save(saves, "choice", world, "");
        var load = SaveSystem.Load(saves, "choice", "");
        Check(load.Success && CampaignFingerprint.Of(load.Campaign) == before,
            "saving at the prompt preserves the campaign fingerprint");
        var pilot = load.Campaign;
        var treasury = world.Player.Treasury;
        var political = world.Player.PoliticalPoints;
        var state = world.States.First(s => s.NationMapIndex == world.Player.MapIndex && s.Literacy < .99f);
        var prior = state.Literacy;
        Resolve(world, draft, 0);
        Resolve(pilot, draft, 1);
        Check(world.Player.Treasury < treasury && world.Player.PoliticalPoints == Math.Max(0, political - draft.PoliticalCost) &&
            state.Literacy > prior, "national classes use the chosen grant and political cost and improve regional literacy");
        Check(pilot.Player.Treasury == treasury && pilot.Player.PoliticalPoints == political &&
            pilot.Player.Prestige < world.Player.Prestige, "the pilot preserves both resources and gives a different result");
        HistoricalTimeline.Tick(world);
        Check(!world.PendingEvents.Any(e => e.Title == draft.TitleKey), "re-entering the date window never repeats the reform");
        var other = ScenarioLibrary.Create(ScenarioLibrary.Find("2024_neutral"), 472);
        other.ConfigureSinglePlayer(other.NationByTag("KOR").Id);
        var actor = other.NationByTag(draft.Tag);
        var old = actor.Prestige;
        HistoricalTimeline.Tick(other);
        Check(actor.EventMemory.ContainsKey("history:" + draft.Id) && actor.Prestige < old &&
            !other.PendingEvents.Any(e => e.Title == draft.TitleKey), "the configured AI response resolves on a neutral opening");
    }

    private static void Resolve(Campaign world, OneReformDraft draft, int option)
    {
        var item = world.PendingEvents.Single(e => e.Title == draft.TitleKey);
        world.Commands.Enqueue(new ResolveCampaignEventCommand { IssuerId = world.Player.Id, EventId = item.Id, OptionIndex = option });
        world.Commands.ApplyAll(world);
        Check(!world.PendingEvents.Contains(item), "the ordinary campaign command resolves option " + option);
    }

    private static void Disable(ModLoader loader, string mods, OneReformDraft draft)
    {
        var profile = new ContentSelection();
        profile.Mods[draft.Id] = false;
        loader.Discover([mods], profile);
        loader.ApplyPresentation();
        var game = ScenarioLibrary.Create(ScenarioLibrary.Find("2024"), 472);
        loader.ApplyCampaignData(game);
        HistoricalTimeline.Tick(game);
        Check(EventCatalog.Find(draft.Id) is null && !game.Player.EventMemory.ContainsKey("history:" + draft.Id) &&
            !game.PendingEvents.Any(e => e.Title == draft.TitleKey), "the next campaign has no stale event or trigger");
        Check(Loc.TextIn("english", draft.TitleKey) is null && Loc.TextIn("russian", draft.TitleKey) is null &&
            game.Player.Tag == "SRB", "disabling clears both translation keys and leaves the original country playable");
    }
}
