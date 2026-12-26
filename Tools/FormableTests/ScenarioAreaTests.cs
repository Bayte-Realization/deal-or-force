using System;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;
using Draft = DealOrForce.Simulation.ScenarioHistoryDraft;

static class ScenarioAreaTests
{
    private static readonly Draft.Location East = new("ISL", "is_7");

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("FAIL scenario region: " + detail);
        Console.WriteLine("PASS scenario region: " + detail);
    }

    private static void Declines(Action edit, string detail)
    {
        try { edit(); }
        catch (InvalidDataException) { Check(true, detail); return; }
        Check(false, detail);
    }

    [TestSuite("--scenario-areas-only", IncludeInDefaultRun = false,
        Description = "2024 regional figures and capitals, ten edits and undo, native overrides, rollback and neutral restart.")]
    public static void Run()
    {
        var root = Path.Combine(Path.GetTempPath(), "dof-island-" + Guid.NewGuid().ToString("N"));
        var restore = ScenarioHistory.Capture();
        var layer = ModOverlayPolicy.ScenarioLayer;
        var content = ScenarioContent.Folders;
        try
        {
            var installed = ScenarioLibrary.Discover([], null);
            var modern = installed.Single(s => s.Id == "2024");
            var draft = Draft.Open(modern, root, "eastern_port");
            var stock = Start(draft);
            draft.Save();
            var entry = Find(root, draft.Id);
            var first = ScenarioLibrary.Create(entry, 918);
            var before = CampaignFingerprint.Of(first);
            var id = first.NationByTag("ISL").MapIndex;
            var untouched = first.NationByTag("NOR");
            Check(first.NationByTag("ISL").CapitalCityId == "reykjavik_isl" && !untouched.PendingCapitalName,
                "an unchanged private copy keeps the game's authored city links");
            var expected = ExerciseEdits(draft, stock);
            Check(CampaignFingerprint.Of(first) == before, "the running campaign is unchanged during preview and editing");
            draft.Save();
            var saved = Draft.Open(entry, root, "unused");
            Check(!saved.Dirty && saved.ReadArea(East) == expected, "reopen restores every edited figure");
            Check(!draft.CanUndoRegion && !draft.CanRedoRegion, "successful publication ends this undo session");
            var edited = ScenarioLibrary.Create(entry, 918);
            CompareWorld(edited, id, expected);
            Check(edited.NationByTag("NOR").CapitalCityId == untouched.CapitalCityId &&
                edited.NationByTag("NOR").CapitalName == untouched.CapitalName,
                "a neighbouring country keeps its own city and name");
            AttachPlayAndReload(root, edited, expected);
            CheckManual(root, entry);
            CheckNeutral(installed.Single(s => s.Id == "2024_neutral"), root);
            var era = Draft.Open(installed.Single(s => s.Id == "1986"), root, "older_port");
            Check(!era.CanEditRegions && era.BrowsePaths.Any(path => path.EndsWith("/ISL.json")),
                "earlier historical populations remain in the native source editor");
        }
        finally
        {
            restore();
            ModOverlayPolicy.SetScenarioLayer(layer);
            ScenarioContent.Use(content);
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    private static ScenarioEntry Find(string root, string id) =>
        ScenarioLibrary.Discover([root], null).Single(s => s.Id == id);

    private static Draft.Area Start(Draft draft)
    {
        var regions = draft.Regions(East.Tag);
        Check(regions.Count == 6 && regions.Any(r => r.Id == East.State && r.Name == "Austurland"),
            "Iceland has six named regions from its native table");
        var stock = draft.ReadArea(East);
        Check(stock.Residents.Population == 7847 && stock.Buildings.Infrastructure == 3 &&
            stock.Capital?.Name == "Reykjavik", "opening figures and capital come from the selected bookmark");
        Check(draft.Paths.Count == 8, "reading a country adds no private files");
        return stock;
    }

    private static Draft.Area ExerciseEdits(Draft draft, Draft.Area stock)
    {
        var layer = ScenarioHistory.Key;
        var final = stock;
        for (var turn = 1; turn <= 10; turn++)
        {
            var next = new Draft.Area(new(8000 + turn, .82f, .72f), new(3 + turn, 2),
                new Draft.Capital("East harbour " + turn, 65.26f, -14.4f));
            draft.EditArea(East, final, next);
            final = next;
        }
        Check(draft.Dirty && draft.ReadArea(East) == final && draft.Paths.Count == 10,
            "ten edits are represented by only two private documents");
        Declines(() => draft.EditArea(East, stock, final), "a stale preview cannot undo a later change");
        for (var i = 0; i < 10; i++) draft.UndoRegion();
        Check(!draft.Dirty && !draft.CanUndoRegion && draft.Paths.Count == 8 &&
            draft.ReadArea(East) == stock && ScenarioHistory.Key == layer,
            "ten undo operations restore the data, document set and live history layer");
        for (var i = 0; i < 10; i++) draft.RedoRegion();
        Check(!draft.CanRedoRegion && draft.ReadArea(East) == final, "ten redo operations restore the exact draft");
        var bad = final with { Residents = new(7, .5f, .1f), Capital = new("No", 93, -20) };
        Declines(() => draft.EditArea(East, final, bad), "invalid coordinates reject the entire change");
        Check(draft.ReadArea(East) == final, "a rejected capital move cannot alter population");
        return final;
    }

    private static void CompareWorld(Campaign world, int owner, Draft.Area expected)
    {
        var state = world.States.Single(s => s.Id == East.State);
        Check(state.NationMapIndex == owner && state.Population == expected.Residents.Population,
            "the real generator applies regional population and keeps the original owner");
        Check(state.Literacy == expected.Residents.Literacy && state.Urbanization == expected.Residents.Urbanization,
            "literacy and urbanization reach the generated population");
        Check(state.Buildings[BuildingKind.Infrastructure] == expected.Buildings.Infrastructure &&
            state.Buildings[BuildingKind.CivilianIndustry] == expected.Buildings.CivilianIndustry,
            "both construction levels reach the real state");
        var nation = world.NationByTag(East.Tag);
        var seat = expected.Capital.Value;
        Check(nation.CapitalName == seat.Name && nation.CapitalLatitude == seat.Latitude &&
            nation.CapitalLongitude == seat.Longitude, "the country uses the new capital and coordinates");
        Check(world.Wars.Count > 0, "the ordinary 2024 copy keeps its historical wars");
    }

    private static void AttachPlayAndReload(string root, Campaign world, Draft.Area expected)
    {
        MapRasterCatalog.ResetCatalog();
        TerrainCatalog.ResetCatalog();
        if (!MapRasterCatalog.TryBuildProvinceTopology(WorldMapSource.States, WorldMapSource.Control,
                WorldMapSource.Width, WorldMapSource.Height, out var map, out var why)) throw new InvalidOperationException(why);
        world.AttachProvinceTopology(map);
        var nation = world.NationByTag(East.Tag);
        Check(nation.CapitalName == expected.Capital.Value.Name && !nation.PendingCapitalName &&
            nation.CapitalProvinceId > 0 && map.ProvinceToNation[nation.CapitalProvinceId] == nation.MapIndex &&
            nation.CapitalCityId != "reykjavik_isl",
            "map attachment places the renamed capital on Icelandic land away from the previous seat");
        var region = world.States.Single(s => s.Id == East.State);
        Check(region.Population == expected.Residents.Population && region.Buildings[BuildingKind.Infrastructure] == 13,
            "the real map keeps authored regional figures");
        world.IsPaused = false;
        world.TickDay();
        Check(world.ElapsedDays == 1 && string.IsNullOrEmpty(world.SimulationFault), "the edited opening plays through day one");
        var saves = Path.Combine(root, "saves");
        var before = CampaignFingerprint.Of(world);
        SaveSystem.Save(saves, "island", world, "");
        ScenarioHistory.UseBase();
        ScenarioHistory.RegisterScenario(world.ScenarioId, Path.Combine(root, "no-chooser"));
        var load = ScenarioHistory.ReadWithRoots([root], () => SaveSystem.Load(saves, "island", ""));
        Check(load.Success && load.Campaign.ScenarioId == world.ScenarioId && CampaignFingerprint.Of(load.Campaign) == before,
            "a cold save reload without the chooser has the same fingerprint");
        load.Campaign.AttachProvinceTopology(map);
        var restored = load.Campaign.NationByTag(East.Tag);
        Check(restored.CapitalName == nation.CapitalName && restored.CapitalCityId == nation.CapitalCityId &&
            restored.CapitalLatitude == nation.CapitalLatitude && restored.CapitalLongitude == nation.CapitalLongitude &&
            restored.CapitalProvinceId == nation.CapitalProvinceId,
            "the city, custom name, point and legal province survive save and map reattachment");
    }

    private static void CheckManual(string root, ScenarioEntry entry)
    {
        var path = Path.Combine(root, "history", "states", entry.Id, "zz_workshop.json");
        var text = File.ReadAllText(path);
        var position = text.IndexOf('{', text.IndexOf("buildings", StringComparison.Ordinal)) + 1;
        var manual = text.Insert(position, "\n// manually commissioned\n\"Agriculture\":4,")
            .Replace("\"is_7\"", "\"IS-7\"").Replace("\"Infrastructure\"", "\"infrastructure\"");
        File.WriteAllText(path, manual);
        var seatPath = Path.Combine(root, "history", "capitals", entry.Id, "zz_workshop.json");
        var capital = File.ReadAllText(seatPath).Replace("\"ISL\"", "\"isl\"");
        File.WriteAllText(seatPath, capital);
        var draft = Draft.Open(entry, root, "unused");
        var baseline = draft.ReadArea(East);
        Check(baseline.Buildings.Infrastructure == 13 && baseline.Capital?.Name == "East harbour 10",
            "ISO and case aliases match the game's native state and capital readers");
        var changed = baseline with { Buildings = new(7, 4), Capital = new("East harbour", 65, -14) };
        draft.EditArea(East, baseline, changed);
        draft.Save();
        var saved = File.ReadAllText(path);
        Check(saved.Contains("// manually commissioned") && saved.Contains("\"Agriculture\":4") &&
            File.ReadAllText(path + ".bak") == manual, "neighbouring building keys, notes and exact backup survive");
        var seat = File.ReadAllText(seatPath);
        Check(saved.Contains("\"IS-7\"") && !saved.Contains("\"is_7\"") && !saved.Contains("\"Infrastructure\"") &&
            seat.Contains("\"isl\"") && !seat.Contains("\"ISL\"") && draft.ReadArea(East) == changed,
            "visual edits preserve author spelling without creating a second alias");
        var raw = ScenarioHistorySource.Relative(draft.Id, "states/zz_workshop.json");
        baseline = draft.ReadArea(East);
        draft.EditArea(East, baseline, baseline with { Buildings = new(8, 4) });
        draft.SetText(raw, "// manual draft\n" + draft.Text(raw));
        Check(!draft.CanUndoRegion && draft.Text(raw).StartsWith("// manual draft"),
            "a raw edit prevents an outdated visual undo from replacing it");
        var aliases = saved.Insert(saved.IndexOf('{') + 1, "\"is_7\":{\"population\":42},");
        draft.SetText(raw, aliases);
        var current = draft.ReadArea(East);
        Declines(() => draft.EditArea(East, current, current with { Buildings = new(12, 4) }),
            "a file containing both aliases is left for its author to disambiguate");
        Check(draft.Text(raw) == aliases && File.ReadAllText(path) == saved,
            "a refused edit preserves the draft and the last good publication");
    }

    private static void CheckNeutral(ScenarioEntry source, string root)
    {
        var draft = Draft.Open(source, root, "quiet_port");
        var before = draft.ReadArea(East);
        var after = before with { Residents = before.Residents with { Population = 10000 } };
        draft.EditArea(East, before, after);
        draft.Save();
        var world = ScenarioLibrary.Create(Find(root, draft.Id), 918);
        Check(world.Wars.Count == 0 && world.States.Single(s => s.Id == East.State).Population == 10000,
            "neutral 2024 accepts the same region change without introducing wars");
        Check(!File.Exists(Path.Combine(root, "history", "capitals", draft.Id, "zz_workshop.json")) &&
            !File.Exists(Path.Combine(root, "scenarios", draft.Id, "world.json")), "a population edit writes neither capitals nor a world snapshot");
    }
}
