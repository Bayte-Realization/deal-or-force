using System;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;
using Draft = DealOrForce.Simulation.ScenarioHistoryDraft;
using Position = DealOrForce.Simulation.ScenarioBorderMap.Position;

static partial class ScenarioBorderTests
{
    private const string Standard = MapCatalog.StandardId;
    private const string Compact = MapCatalog.CompactId;
    private static readonly Position Transfer = new("DNK", "NOR");

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("FAIL scenario borders: " + detail);
        Console.WriteLine("PASS scenario borders: " + detail);
    }

    private static void Reject(Action action, string detail)
    {
        try { action(); }
        catch (InvalidDataException) { Check(true, detail); return; }
        Check(false, detail);
    }

    private static void WithTables(Action<string> run)
    {
        var root = Path.Combine(Path.GetTempPath(), "dof-borders-" + Guid.NewGuid().ToString("N"));
        var restore = ScenarioHistory.Capture();
        var layer = ModOverlayPolicy.ScenarioLayer;
        var folders = ScenarioContent.Folders;
        var mapId = MapCatalog.ActiveMapId;
        var cache = ProvinceCrosswalk.CacheDirectory;
        try
        {
            ProvinceCrosswalk.CacheDirectory = Path.Combine(root, "cache");
            SelectMap(Standard);
            run(root);
        }
        finally
        {
            ProvinceCrosswalk.CacheDirectory = cache;
            SelectMap(mapId);
            restore();
            ModOverlayPolicy.SetScenarioLayer(layer);
            ScenarioContent.Use(folders);
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    private static void SelectMap(string id)
    {
        MapCatalog.SetActiveMap(id);
        MapRasterCatalog.ResetCatalog();
        TerrainCatalog.ResetCatalog();
        ProvinceOwnership.ResetCatalog();
    }

    private static ScenarioEntry Find(string root, string id) =>
        ScenarioLibrary.Discover([root], null).Single(entry => entry.Id == id);

    private static ProvinceTopology Topology()
    {
        if (!MapRasterCatalog.TryBuildProvinceTopology(WorldMapSource.States, WorldMapSource.Control,
                WorldMapSource.Width, WorldMapSource.Height, out var map, out var why)) throw new InvalidOperationException(why);
        return map;
    }

    private static int[] Islands(ScenarioBorderMap map) =>
        Enumerable.Range(1, map.Surface.ProvinceCount).Where(p => map.IsLand(p) && map.Read(p).Owner == "ISL").ToArray();

    [TestSuite("--scenario-borders-only", IncludeInDefaultRun = false,
        Description = "Native map-specific scenario borders, undo, transfer, owner/controller, neutral and cold save.")]
    public static void Borders() => WithTables(RoundTrip);

    private static void RoundTrip(string root)
    {
        var stock = ScenarioLibrary.Find("2024");
        var draft = Draft.Open(stock, root, "island_lines");
        draft.Save();
        var map = new ScenarioBorderMap(draft.BorderInput(Standard, []));
        var islands = Islands(map);
        Check(islands.Length > 10 && map.ManagedText is null && !draft.Dirty,
            "a standard map preview opens the Icelandic table without making an override");
        var province = islands.First();
        var before = map.Read(province);
        UndoChanges(draft, map, islands);
        Check(draft.EditBorder(map, province, before, Transfer), "one edit assigns an owner and a distinct controller");
        Reject(() => draft.EditBorder(map, province, before, new("FRA", "FRA")), "a stale preview cannot replace a later edit");
        var review = Draft.PreviewTransfer(draft.PrepareTransfer(map, Compact, []));
        Check(review.Changes.Length > 0 && !draft.Paths.Any(path => path.Contains(Compact)) &&
            MapCatalog.ActiveMapId == Standard, "transfer previews real compact provinces before changing the draft");
        Check(review.Changes.All(row => row.Source == province && row.After == Transfer), "the proposal keeps both tags");
        draft.EditBorder(map, province, Transfer, new("DNK", "DNK"));
        Reject(() => draft.AcceptTransfer(map, review), "a changed source invalidates an outstanding transfer preview");
        draft.StepBorder(map, false);
        draft.AcceptTransfer(map, review);
        Check(draft.Paths.Count == 10, "one private CSV per map joins the eight opening files");
        draft.StepBorder(map, false);
        Check(!draft.Paths.Any(path => path.Contains(Compact)), "one undo removes the entire transferred layer");
        draft.StepBorder(map, true);
        draft.Save();
        var path = Path.Combine(root, map.ManagedPath);
        var text = File.ReadAllText(path);
        Check(text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length == 2 &&
            text.Contains(province + ";DNK;NOR") && !File.Exists(Path.Combine(root, "scenarios", draft.Id, "world.json")),
            "the package contains a one-row native table, no world snapshot");
        var bookmark = Find(root, draft.Id);
        var reopened = Draft.Open(bookmark, root, "unused");
        Check(!reopened.Dirty && new ScenarioBorderMap(reopened.BorderInput(Standard, [])).Read(province) == Transfer,
            "reopening the package recovers the standard table");
        CheckActual(root, bookmark, map.ManagedPath, province, review.Changes[0].Province);
        var neutral = Draft.Open(ScenarioLibrary.Find("2024_neutral"), root, "quiet_lines");
        var peaceful = new ScenarioBorderMap(neutral.BorderInput(Standard, []));
        neutral.EditBorder(peaceful, province, peaceful.Read(province), Transfer);
        neutral.Save();
        var calm = ScenarioLibrary.Create(Find(root, neutral.Id), 818);
        calm.AttachProvinceTopology(Topology());
        Check(calm.Wars.Count == 0 && Holds(calm, province, new("DNK", "DNK")) &&
            File.ReadAllText(Path.Combine(root, peaceful.ManagedPath)).Contains(";DNK;NOR"),
            "neutral keeps a country's home under its own control without erasing the authored distinction");
    }

    private static void UndoChanges(Draft draft, ScenarioBorderMap map, int[] islands)
    {
        var current = ScenarioLibrary.Create(ScenarioLibrary.Find("2024"), 819);
        var before = CampaignFingerprint.Of(current);
        var territory = ProvinceOwnership.ProvincesOf("ISL").ToArray();
        var positions = islands.Select(map.Read).ToArray();
        var layer = ScenarioHistory.Key;
        foreach (var province in islands.Take(10)) draft.EditBorder(map, province, map.Read(province), Transfer);
        for (var index = 0; index < 10; index++) draft.StepBorder(map, false);
        Check(!draft.CanUndoBorder && draft.CanRedoBorder && !draft.Dirty && map.ManagedText is null &&
            positions.SequenceEqual(islands.Select(map.Read)), "ten edits and ten undo actions restore all owner/controller pairs");
        Check(CampaignFingerprint.Of(current) == before && layer == ScenarioHistory.Key &&
            territory.SequenceEqual(ProvinceOwnership.ProvincesOf("ISL")), "population, base country catalogue and active layer remain identical");
        var water = Enumerable.Range(1, map.Surface.ProvinceCount).First(p => !map.IsLand(p));
        Reject(() => draft.EditBorder(map, water, default, Transfer), "the political brush cannot paint water");
    }

    private static bool Holds(Campaign world, int province, Position row) =>
        world.ProvinceMap.ProvinceToNation[province] == world.NationByTag(row.Owner).MapIndex &&
        world.ProvinceController[province] == world.NationByTag(row.Controller).MapIndex;

    private static void CheckActual(string root, ScenarioEntry entry, string file, int province, int compactId)
    {
        var active = ScenarioLibrary.Create(entry, 830);
        active.AttachProvinceTopology(Topology());
        Check(Holds(active, province, Transfer), "an active campaign reads both political tags on the real map");
        var saves = Path.Combine(root, "saves");
        var before = CampaignFingerprint.Of(active);
        SaveSystem.Save(saves, "borders", active, "");
        var path = Path.Combine(root, file);
        File.WriteAllText(path, File.ReadAllText(path).Replace("DNK;NOR", "FRA;FRA"));
        ScenarioHistory.UseBase();
        ScenarioHistory.RegisterScenario(entry.Id, Path.Combine(root, "no-chooser"));
        var restored = ScenarioHistory.ReadWithRoots([root], () => SaveSystem.Load(saves, "borders", ""));
        Check(restored.Success && restored.Campaign.ScenarioId == entry.Id &&
            CampaignFingerprint.Of(restored.Campaign) == before, "cold resume without the chooser keeps the exact saved campaign");
        restored.Campaign.AttachProvinceTopology(Topology());
        Check(Holds(restored.Campaign, province, Transfer), "loading a save overrides a later hand edit to its opening table");
        var revised = ScenarioLibrary.Create(entry, 830);
        revised.AttachProvinceTopology(Topology());
        Check(Holds(revised, province, new("FRA", "FRA")), "a new game does read the revised opening");
        SelectMap(Compact);
        var other = ScenarioLibrary.Create(entry, 830);
        other.AttachProvinceTopology(Topology());
        Check(Holds(other, compactId, Transfer), "the compact map reads its own transferred IDs");
        SelectMap(Standard);
        var notices = new System.Collections.Generic.List<string>();
        ProvinceOwnership.LoadDirectory(Path.Combine(root, "history", "provinces"), notices, Standard);
        Check(notices.Count == 0 && ProvinceOwnership.ProvinceSetOf("ISL").Contains(province),
            "an enabled package's private rows never leak into its global political layer");
        var original = ScenarioLibrary.Create(ScenarioLibrary.Find("2024"), 830);
        original.AttachProvinceTopology(Topology());
        Check(Holds(original, province, new("ISL", "ISL")), "returning to stock restores its untouched owner and controller");
    }
}
