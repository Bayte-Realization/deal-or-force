using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using DealOrForce.Simulation;

static class ScenarioIslandTests
{
    private const string Standard = MapCatalog.StandardId, Compact = MapCatalog.CompactId;
    private static void Check(bool ok, string action)
    {
        if (!ok) throw new Exception("FAIL editor islands " + action);
        Console.WriteLine("PASS editor islands " + action);
    }

    private static void Reject(Action action, string label)
    {
        try { action(); }
        catch (InvalidDataException) { Check(true, label); return; }
        throw new Exception("FAIL editor islands accepted " + label);
    }

    [TestSuite("--scenario-islands-only", IncludeInDefaultRun = false,
        Description = "Edit an Icelandic archipelago, undo and redo ten actions, carry map layers and reopen an authored mod.")]
    public static void Run()
    {
        var before = MapCatalog.ActiveMapId;
        var cache = ProvinceCrosswalk.CacheDirectory;
        var restore = ScenarioHistory.Capture();
        var content = ScenarioContent.Folders;
        var layer = ModOverlayPolicy.ScenarioLayer;
        var temp = Path.Combine(Path.GetTempPath(), "dof-islands-" + Guid.NewGuid().ToString("N"));
        try
        {
            ProvinceCrosswalk.CacheDirectory = temp;
            MapCatalog.SetActiveMap(Standard);
            Check(MapRasterCatalog.TryBuildProvinceTopology(WorldMapSource.States, WorldMapSource.Control,
                WorldMapSource.Width, WorldMapSource.Height, out var map, out var why), "real standard map " + why);
            Exercise(new DirectoryInfo(temp), new IslandMap(map));
        }
        finally
        {
            restore();
            ScenarioContent.Use(content);
            ModOverlayPolicy.SetScenarioLayer(layer);
            MapCatalog.SetActiveMap(before);
            ProvinceCrosswalk.CacheDirectory = cache;
            if (Directory.Exists(temp)) Directory.Delete(temp, true);
        }
    }

    private sealed class IslandMap
    {
        public ProvinceTopology Topology { get; }
        public ScenarioMapSurface Surface { get; }
        public ProvinceCrosswalk Walk { get; }
        public int Small { get; }
        private readonly int[] _stable;
        public int this[int index] => _stable[index];

        public IslandMap(ProvinceTopology map)
        {
            Topology = map;
            Surface = ScenarioMapSurface.FromTopology(Standard, map);
            Walk = ProvinceCrosswalk.Between(Standard, Compact);
            var reverse = ProvinceCrosswalk.Between(Compact, Standard);
            var iceland = int.Parse(WorldMapTables.CountryRows.Select(row => row.Split('|')).Single(row => row[1] == "ISL")[0]);
            var islands = Enumerable.Range(1, map.ProvinceCount).Where(p => map.ProvinceToNation[p] == iceland &&
                !Surface.WaterByProvince[p] && Surface.CellToProvince[Surface.ProvinceCenterCell[p]] == p).ToArray();
            _stable = islands.Where(p => Walk.FromSource(Walk.ToTarget(p)) == p).ToArray();
            Check(_stable.Length >= 7, $"Iceland has {islands.Length} provinces and {_stable.Length} direct compact matches");
            // This island loses its owner if returning to Standard mistakenly uses a second conversion.
            Small = islands.First(p => !Walk.SourceOf.Contains((ushort)p) &&
                !_stable.Take(4).Contains(Walk.FromSource(reverse.FromSource(p))));
        }
    }

    private sealed class Workspace(DirectoryInfo temp, ScenarioMapDraft source)
    {
        public string Root { get; } = Path.Combine(temp.FullName, "workspace");
        public string Id { get; } = source.Id;
        public string Folder => Path.Combine(Root, "scenarios", Id);
        public string Manifest => Path.Combine(Folder, "scenario.json");
        public string Descriptor => Path.Combine(Root, "manifest.json");
        public string Home => Path.Combine(Folder, "world.json");
        public string History => Path.Combine(Root, "history", "diplomacy", Id, "00_pacts.json");
        public string Copy => Path.Combine(temp.FullName, "copy");
        public string Blocked => Path.Combine(temp.FullName, "blocked");
        public string Detached => Path.Combine(temp.FullName, "detached");
        public ScenarioEntry Entry() => ScenarioLibrary.Discover(new[] { Root }, null).Single(e => e.Id == Id);
        public ScenarioMapDraft Open(int count) => ScenarioMapDraft.OpenForEditing(Entry(), count, Root, "other");
        public string[] NativeFiles() => Files(Root).Where(f => f.Contains(HistoryId, StringComparison.Ordinal)).ToArray();
    }

    private static ScenarioMapDraft Empty(ScenarioMapSurface surface)
    {
        // Keep a tiny two-country fixture on the real raster rather than exporting a full campaign.
        var payload = SaveSystem.CampaignSave.Capture(new Campaign(42), "");
        payload.ProvinceCount = surface.ProvinceCount;
        payload.MapId = surface.MapId;
        payload.PlayerId = 0;
        payload.Nations.Add(new Nation { MapIndex = 1, Tag = "ISL", Name = "Ice", Id = 0 });
        payload.States.Add(new ScenarioState { MapIndex = 1, NationMapIndex = 1, Id = "isle" });
        payload.ProvinceOwner = new ushort[surface.ProvinceCount + 1];
        payload.ProvinceState = new ushort[surface.ProvinceCount + 1];
        payload.ProvinceController = new ushort[surface.ProvinceCount + 1];
        payload.ProvinceOccupation = new float[surface.ProvinceCount + 1];
        var seed = new ScenarioMapDraft(SaveSystem.BlankScenarioNode(payload).ToJsonString(), surface.ProvinceCount, "isle");
        return seed.NewBlank("ISL", "Ice", "#336699", "North", 81001);
    }

    private static string[] Files(string root) => Directory.GetFiles(root, "*", SearchOption.AllDirectories)
        .Order().Select(p => Path.GetRelativePath(root, p) + " " +
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(p)))).ToArray();

    private const string HistoryId = "islands_book_1986";
    private const string CustomDescriptor = "{ \"id\": \"islands_personal\", \"name\": \"Ice\", \"enabled\": false, \"load_order\": 72, \"local\": [8,7] }";

    private static void Exercise(DirectoryInfo temp, IslandMap sites)
    {
        var seed = CreateMap(sites);
        var files = new Workspace(temp, seed);
        seed.Save(files.Root);
        var native = PrepareWorkspace(files, sites);
        var (world, history) = AddHandwrittenData(files, sites);
        var draft = files.Open(sites.Topology.ProvinceCount);
        var original = draft.Export();
        var initial = draft.Settings;
        CheckPreview(draft, sites, original, initial);
        Seats(world, sites);
        CheckDetachedCopy(files, sites, initial);
        RejectUnsafeEdits(draft, sites);
        var regions = ApplyTenEdits(draft, sites);
        var changed = JsonNode.Parse(draft.Export());
        CheckChanges(draft, sites, regions, changed);
        CheckUndo(draft, original);
        CheckRedo(draft, changed);
        CheckCarryWithEdits(draft, files, initial);
        SaveWithConflict(draft, files, sites, history);
        CheckGameImport(files, sites, regions, changed);
        CustomLayer(files, original, sites.Walk);
        CheckOriginalFiles(files, native);
    }

    private static ScenarioMapDraft CreateMap(IslandMap p)
    {
        var surface = p.Surface;
        var d = Empty(surface);
        d.AddBlankCountry("SOU", "South", "#446699", "Bay", 10001);
        foreach (var province in new[] { p[0], p[1], p[2], p.Small }) d.Paint(province, 1, 1);
        d.Paint(p[3], 2, 2);
        d.EndStroke();
        d.PlaceCapital(surface, p[0], "Old town");
        d.UpdateSettings(d.Settings with { Name = "Arctic Islands", Description = "Authored islands" });
        return d;
    }

    private static string[] PrepareWorkspace(Workspace files, IslandMap sites)
    {
        var descriptor = files.Descriptor;
        var generated = JsonNode.Parse(File.ReadAllText(descriptor));
        Check(generated["id"].GetValue<string>() == "editor_workspace" && generated["enabled"].GetValue<bool>() &&
            generated["load_order"].GetValue<int>() == 10000, "first complete save creates the standard workspace descriptor");
        File.WriteAllText(descriptor, CustomDescriptor);
        var stock = ScenarioLibrary.Discover([], null).Single(s => s.Id == "1986");
        ScenarioHistoryDraft.Open(stock, files.Root, HistoryId, nativeCopy: true).Save();
        var native = files.NativeFiles();
        var historical = ScenarioLibrary.Discover(new[] { files.Root }, null).Single(s => s.Id == HistoryId);
        Reject(() => ScenarioMapDraft.OpenForEditing(historical, sites.Topology.ProvinceCount, files.Root, "other"),
            "a native bookmark is never opened for in-place snapshot replacement");
        return native;
    }

    private static (JsonNode World, string History) AddHandwrittenData(Workspace files, IslandMap p)
    {
        var home = files.Home;
        var history = files.History;
        var small = p.Small;
        var book = File.ReadAllText(history).Insert(1, "\n// preserved by the author\n\"local\": [8, 7],");
        File.WriteAllText(history, book);
        var world = JsonNode.Parse(File.ReadAllText(home));
        world["ProvinceController"][small] = 2;
        world["ProvinceOccupation"][small] = 0.375;
        world["Armies"].AsArray().Add(new JsonObject { ["Id"] = 1, ["NationId"] = 0, ["StateMapIndex"] = 1,
            ["ProvinceId"] = p[0], ["Author"] = "guard" });
        var groups = world["States"][0]["PopulationGroups"].AsArray();
        groups[0][5] = 41001;
        groups.Add(new JsonObject { ["size"] = 40000, ["Culture"] = "coastal", ["note"] = "keep" });
        world["States"][0]["AuthorNote"] = "original";
        world["AuthorMarker"] = new JsonArray("island", "untouched");
        File.WriteAllText(home, world.ToJsonString());
        return (world, book);
    }

    private static void CheckPreview(ScenarioMapDraft d, IslandMap sites, string original, ScenarioMapDraft.ScenarioSettings initial)
    {
        Check(!d.CompareMap().HasChanges && !d.Dirty, "an unopened edit stack means no net map changes");
        var looked = d.CarryTo(Compact, sites.Surface.Grid, original).CarryTo(MapCatalog.TacticalId).CarryTo(Standard);
        Check(looked.Settings == initial && !looked.Dirty && JsonNode.DeepEquals(JsonNode.Parse(looked.Export()), JsonNode.Parse(original)),
            "viewing both other formats keeps the authored title, description and entire home world");
    }

    private static void CheckDetachedCopy(Workspace files, IslandMap sites, ScenarioMapDraft.ScenarioSettings initial)
    {
        var source = Files(files.Root);
        MapCatalog.SetActiveMap(Compact);
        var copy = ScenarioMapDraft.OpenForEditing(files.Entry(), sites.Walk.ToCount, files.Copy, "independent");
        Check(copy.UnchangedPreview && !copy.HasSavedVersion, "opening a foreign mod on a different map is a preview");
        RejectFirstSaveCollision(copy, files);
        RejectBlockedDescriptor(copy, files);
        var restored = copy.CarryTo(Standard);
        Check(restored.OwnerAt(sites.Small) == 1 && restored.MapId == Standard && restored.Settings == initial &&
            restored.CarryReport is null && MapCatalog.ActiveMapId == Compact, $"island #{sites.Small} survives opening on a coarser map and returning");
        restored.Save(files.Detached);
        Check(Files(files.Root).SequenceEqual(source), "a detached save never writes to the original mod or its history");
        MapCatalog.SetActiveMap(Standard);
    }

    private static void RejectFirstSaveCollision(ScenarioMapDraft copy, Workspace files)
    {
        var copyRoot = files.Copy;
        var collision = Path.Combine(copyRoot, "scenarios", "independent", "world.json");
        Directory.CreateDirectory(Path.GetDirectoryName(collision));
        File.WriteAllText(collision, "reserved");
        Reject(() => copy.Save(copyRoot), "foreign first-save collision");
        Check(copy.HomeMapId == Standard && copy.UnchangedPreview && File.ReadAllText(collision) == "reserved" &&
            Files(copyRoot).Length == 1 && !File.Exists(Path.Combine(copyRoot, "manifest.json")),
            "failed first save neither rebases the draft nor creates a discoverable mod");
    }

    private static void RejectBlockedDescriptor(ScenarioMapDraft copy, Workspace files)
    {
        var blocked = files.Blocked;
        Directory.CreateDirectory(Path.Combine(blocked, "manifest.json"));
        try
        {
            copy.Save(blocked);
            throw new Exception("FAIL editor islands descriptor conflict accepted");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Check(Files(blocked).Length == 0 && copy.HomeMapId == Standard && copy.UnchangedPreview,
                "late descriptor failure rolls back every staged map and history document");
        }
    }

    private static void RejectUnsafeEdits(ScenarioMapDraft d, IslandMap p)
    {
        Reject(() => d.SplitRegion(p.Surface, p[0], "All", 81001), "emptying a region");
        Reject(() => d.SplitRegion(p.Surface, p[3], "Only", 2), "splitting a region with no land left");
        Reject(() => d.PlaceCapital(p.Surface, p.Small, "Occupied"), "placing a capital on foreign-controlled ground");
        Check(!d.CanUndo && !d.Dirty && !d.CompareMap().HasChanges, "rejected actions leave the map and undo history alone");
    }

    private readonly record struct NewRegions(int West, int Port, int Outer);

    private static NewRegions ApplyTenEdits(ScenarioMapDraft d, IslandMap p)
    {
        var surface = p.Surface;
        void Stroke(int i, int owner, int region)
        {
            Check(d.Paint(p[i], owner, region), "stroke on #" + p[i]);
            d.EndStroke();
        }
        Stroke(4, 1, 1);
        Stroke(5, 2, 2);
        var west = d.AddBlankRegion(1, "West", 603);
        Stroke(1, 1, west);
        var port = d.SplitRegion(surface, p[0], "Port", 15001);
        var standing = JsonNode.Parse(d.Export())["Armies"][0];
        Check(JsonNode.Parse(d.ReadEntity(true, 1))["CapitalStateMapIndex"].GetValue<int>() == port &&
            standing["StateMapIndex"].GetValue<int>() == port && standing["ProvinceId"].GetValue<int>() == p[0] &&
            standing["Author"].GetValue<string>() == "guard", "capital and formation stay on their province in its new region");
        d.PlaceCapital(surface, p[2], "Haven");
        Stroke(6, 1, port);
        var outer = d.SplitRegion(surface, p.Small, "Outer", 7123);
        Stroke(4, 2, 2);
        d.PlaceCapital(surface, p[1], "West port");
        return new(west, port, outer);
    }

    private static void CheckChanges(ScenarioMapDraft d, IslandMap p, NewRegions regions, JsonNode changed)
    {
        var comparison = d.CompareMap();
        Check(comparison.ChangedProvinces == 6 && comparison.RegionsBefore == 2 && comparison.RegionsAfter == 5 &&
            comparison.ResidentsBefore == 91002 && comparison.ResidentsAfter == 91605 &&
            comparison.Countries.Single().After.CapitalProvince == p[1], "comparison reports net changes across ten real actions");
        CheckOccupiedIsland(d, p, regions, changed);
        Check(changed["States"].AsArray().Where(s => s["NationMapIndex"].GetValue<int>() == 1).All(s =>
            s["PopulationGroups"].AsArray().Sum(g => g is JsonObject ? g["size"].GetValue<long>() : g[5].GetValue<long>()) ==
                s["Population"].GetValue<long>()) && changed["States"][regions.Port - 1]["PopulationGroups"][1]["note"].GetValue<string>() == "keep",
            "both compact and authored population rows retain their totals and custom columns");
    }

    private static void CheckOccupiedIsland(ScenarioMapDraft d, IslandMap sites, NewRegions regions, JsonNode changed)
    {
        var small = sites.Small;
        Check(changed["ProvinceController"][small].GetValue<int>() == 2 && changed["ProvinceOccupation"][small].GetValue<float>() == .375f &&
            changed["States"][0]["AuthorNote"].GetValue<string>() == "original" &&
            changed["Nations"][0]["Population"].GetValue<long>() == 81604 && d.StateAt(small) == regions.Outer,
            "occupied island keeps control, occupation, extensions and the country's population after splitting");
    }

    private static void CheckUndo(ScenarioMapDraft d, string original)
    {
        for (int i = 0; i < 10; i++)
        {
            Check(d.CanUndo, "undo " + (i + 1));
            d.Undo();
        }
        Check(!d.CanUndo && !d.Dirty && !d.CompareMap().HasChanges && d.MapId == Standard && MapCatalog.ActiveMapId == Standard &&
            JsonNode.DeepEquals(JsonNode.Parse(original), JsonNode.Parse(d.Export())), "ten undos restore the whole layer and both populations exactly");
    }

    private static void CheckRedo(ScenarioMapDraft d, JsonNode changed)
    {
        for (int i = 0; i < 10; i++)
        {
            Check(d.CanRedo, "redo " + (i + 1));
            d.Redo();
        }
        Check(!d.CanRedo && d.Dirty && JsonNode.DeepEquals(changed, JsonNode.Parse(d.Export())), "ten redos reproduce the complete world");
    }

    private static void CheckCarryWithEdits(ScenarioMapDraft d, Workspace files, ScenarioMapDraft.ScenarioSettings initial)
    {
        var root = files.Root;
        var preview = d.CarryTo(Compact);
        var published = Files(root);
        Reject(() => preview.Save(root), "a blank layer cannot silently drop a whole small region on conversion");
        Check(published.SequenceEqual(Files(root)), "saving a lost region leaves every layer intact");
        var returned = preview.CarryTo(Standard);
        Check(returned.CompareMap().ChangedProvinces == 6 && returned.Settings == initial && returned.Dirty,
            "returning from a preview retains the source comparison even with pending changes");
    }

    private static void SaveWithConflict(ScenarioMapDraft d, Workspace files, IslandMap p, string book)
    {
        var root = files.Root;
        var history = files.History;
        File.AppendAllText(history, "\n// an external edit\n");
        var conflict = Files(root);
        Reject(() => d.Save(root), "manual history edit during a map session");
        Check(Files(root).SequenceEqual(conflict) && d.Dirty && d.CanUndo && d.CompareMap().HasChanges,
            "failed publication leaves every file, backup and draft intact");
        File.WriteAllText(history, book);
        d.Save(root);
        Check(!d.CompareMap().HasChanges && !d.Dirty && File.ReadAllText(history) == book, "successful retry resets comparison and retains authored history bytes");
        d.Undo();
        Check(d.CompareMap().Countries.Single().After.CapitalProvince == p[2], "undo across a save compares against that save");
        d.Redo();
    }

    private static void CheckGameImport(Workspace files, IslandMap p, NewRegions regions, JsonNode changed)
    {
        var map = p.Topology;
        var fresh = files.Open(map.ProvinceCount);
        Check(!fresh.CompareMap().HasChanges && JsonNode.DeepEquals(changed, JsonNode.Parse(fresh.Export())), "reopening the mod reads the authored layer exactly");
        var play = ScenarioLibrary.Create(files.Entry(), 42, map.ProvinceCount);
        play.AttachProvinceTopology(map);
        var country = play.NationByTag("ISL");
        Check(country.CapitalProvinceId == p[1] && country.CapitalStateMapIndex == regions.West && country.CapitalName == "West port" &&
            map.ProvinceToNation[p[4]] == 2 && map.ProvinceToState[p.Small] == regions.Outer && play.StateByMapIndex(regions.Outer).Population == 7123,
            "game import and real map attachment keep the authored capital, transferred land and split island");
    }

    private static void CheckOriginalFiles(Workspace files, string[] native)
    {
        var descriptor = files.Descriptor;
        Check(native.Length > 1 && files.NativeFiles().SequenceEqual(native) &&
            !File.Exists(Path.Combine(files.Root, "scenarios", HistoryId, "world.json")),
            $"all {native.Length} native 1986 scenario documents in the same mod stay byte-identical");
        Check(File.ReadAllText(descriptor) == CustomDescriptor && !File.Exists(descriptor + ".bak") &&
            !ContentWorkbench.IsEditable("manifest.json"), "ordinary saves retain all authored descriptor bytes and keep it outside the raw editor");
    }

    private readonly record struct Seat(int Capital, int Temporary, int Effective, string City);

    private static void Seats(JsonNode initial, IslandMap p)
    {
        var surface = p.Surface;
        var map = p.Topology;
        int owner = 1;
        var source = initial.DeepClone();
        var country = source["Nations"][0].AsObject();
        var mismatch = initial.DeepClone();
        mismatch["States"][0]["Population"] = 81002;
        var invalid = new ScenarioMapDraft(mismatch.ToJsonString(), map.ProvinceCount, "mismatch");
        var untouched = invalid.ReadEntity(false, owner);
        Reject(() => invalid.SplitRegion(surface, p[0], "Unsafe", 234), "population groups that do not sum to the region");
        Check(untouched == invalid.ReadEntity(false, owner) && !invalid.Dirty && !invalid.CanUndo,
            "inconsistent population leaves the original rows and editor history untouched");
        country["CapitalCityId"] = "old_local_city";
        var d = new ScenarioMapDraft(source.ToJsonString(), map.ProvinceCount, "seats");
        void View(Seat seat, string label)
        {
            var preview = d.CreateMapPreview();
            preview.UpdateEditorMap(d, map);
            var n = preview.NationByTag("ISL");
            Check(n.CapitalProvinceId == seat.Capital && n.GovernmentSeatProvinceId == seat.Temporary &&
                n.CapitalStateMapIndex == 1 && n.CapitalCityId == seat.City &&
                CapitalCore.EffectiveProvinceId(preview, n) == seat.Effective,
                $"{label} · legal #{n.CapitalProvinceId}, temporary #{n.GovernmentSeatProvinceId}, effective #{CapitalCore.EffectiveProvinceId(preview, n)}");
        }
        View(new(p[0], 0, p[0], "old_local_city"), "normal capital before");
        d.Paint(p[1], 2, 2);
        d.EndStroke();
        d.Paint(p[1], 1, 1);
        d.EndStroke();
        Check(d.Dirty && !d.CompareMap().HasChanges, "two inverse strokes are explicitly a net zero in map review");
        d.PlaceCapital(surface, p[1], "New town");
        View(new(p[1], 0, p[1], ""), "normal capital after");
        d.Paint(p[1], 2, 2);
        d.EndStroke();
        var ceded = d.CreateMapPreview();
        ceded.UpdateEditorMap(d, map);
        Check(!CapitalCore.HasSeat(ceded, ceded.NationByTag("ISL")), "losing the new capital's province removes the usable seat");
        d.Undo();
        View(new(p[1], 0, p[1], ""), "undo cession");
        d.Undo();
        View(new(p[0], 0, p[0], "old_local_city"), "undo placement restores city key");
        source["ProvinceController"][p[0]] = 2;
        country["GovernmentSeatProvinceId"] = p[2];
        d = new ScenarioMapDraft(source.ToJsonString(), map.ProvinceCount, "seats");
        View(new(p[0], p[2], p[2], "old_local_city"), "evacuation before");
        d.PlaceCapital(surface, p[1], "New town");
        View(new(p[1], 0, p[1], ""), "evacuation after");
        d.Undo();
        View(new(p[0], p[2], p[2], "old_local_city"), "undo restores evacuation");
        source["ProvinceController"][p[0]] = owner;
        foreach (var key in new[] { "CapitalCityId", "CapitalProvinceId", "GovernmentSeatProvinceId" }) country.Remove(key);
        d = new ScenarioMapDraft(source.ToJsonString(), map.ProvinceCount, "seats");
        View(new(0, 0, 0, null), "legacy capital has only a region");
        d.PlaceCapital(surface, p[1], "Old town");
        d.Undo();
        Check(!d.CompareMap().HasChanges && JsonNode.DeepEquals(country, JsonNode.Parse(d.ReadEntity(true, owner))),
            "undo restores absent legacy fields instead of inventing a city or seat");
    }

    private static void CustomLayer(Workspace files, string original, ProvinceCrosswalk walk)
    {
        var manifest = files.Manifest;
        var root = files.Root;
        var folder = Path.GetDirectoryName(manifest);
        var home = Path.Combine(folder, "world.json");
        var savedHome = File.ReadAllBytes(home);
        const string relative = "atlas/compact.json";
        var file = Path.Combine(folder, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(file));
        var compact = JsonNode.Parse(ScenarioMapConversion.Convert(original, walk, out _));
        compact["Date"]["author"] = "frost";
        compact["RandomState"] = new SimRandom(593).State;
        File.WriteAllText(file, compact.ToJsonString());
        var metadata = JsonNode.Parse(File.ReadAllText(manifest));
        var stale = files.Entry();
        metadata["worlds"] = new JsonObject { [Compact] = relative };
        File.WriteAllText(manifest, metadata.ToJsonString());
        MapCatalog.SetActiveMap(Compact);
        Reject(() => ScenarioMapDraft.OpenForEditing(stale, walk.ToCount, root, "unused"),
            "a stale scenario picker cannot substitute a different map version");
        MapCatalog.SetActiveMap(Standard);
        var standard = ScenarioMapDraft.OpenForEditing(files.Entry(), walk.FromCount, root, "unused");
        var layer = standard.CarryTo(Compact);
        var item = JsonNode.Parse(layer.Export());
        Check(!layer.Dirty && layer.WorldFileName == relative && JsonNode.DeepEquals(item["RandomState"], compact["RandomState"]) &&
            JsonNode.DeepEquals(item["Date"], compact["Date"]), "saved alternate world keeps its own stream, calendar extensions and filename");
        layer.UpdateSettings(layer.Settings with { Description = "Updated description" });
        layer.Save(root);
        MapCatalog.SetActiveMap(Compact);
        var reopened = ScenarioMapDraft.OpenForEditing(files.Entry(), walk.ToCount, root, "unused");
        Check(reopened.WorldFileName == relative && reopened.Settings.Description == "Updated description" &&
            File.ReadAllBytes(home).SequenceEqual(savedHome) && File.Exists(file + ".bak") &&
            !File.Exists(Path.Combine(folder, "world." + Compact + ".json")), "custom layer saves to the declared path only, leaving the home layer intact");
        CheckExternalChange(reopened, files, file);
        RejectSharedPath(files, walk, relative);
    }

    private static void CheckExternalChange(ScenarioMapDraft reopened, Workspace files, string file)
    {
        var root = files.Root;
        var authorText = File.ReadAllText(file);
        File.AppendAllText(file, "\n// map revised by another editor\n");
        var manual = Files(root);
        reopened.UpdateSettings(reopened.Settings with { Name = "Later edit" });
        Reject(() => reopened.Save(root), "manual edit of a custom map version");
        Check(manual.SequenceEqual(Files(root)) && reopened.Dirty, "stale layer does not replace the author's correction or lose the draft");
        File.WriteAllText(file, authorText);
    }

    private static void RejectSharedPath(Workspace files, ProvinceCrosswalk walk, string relative)
    {
        var root = files.Root;
        var manifest = files.Manifest;
        var alias = JsonNode.Parse(File.ReadAllText(manifest));
        alias["worlds"][MapCatalog.TacticalId] = relative;
        File.WriteAllText(manifest, alias.ToJsonString());
        var ambiguous = ScenarioMapDraft.OpenForEditing(files.Entry(), walk.ToCount, root, "unused");
        var guard = Files(root);
        Reject(() => ambiguous.Save(root), "two different maps mapped to the same file");
        Check(guard.SequenceEqual(Files(root)), "ambiguous map destinations never replace authored documents");
    }
}
