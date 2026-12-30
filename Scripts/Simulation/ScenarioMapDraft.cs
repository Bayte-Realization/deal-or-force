using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DealOrForce.Simulation;

/// <summary>Detached political-layer editor. Geometry is read-only; a stroke is one undo operation.</summary>
public sealed partial class ScenarioMapDraft
{
    public sealed record Country(int MapIndex, string Tag, string Name, string Color);
    public sealed record Region(int MapIndex, int Owner, string Name);
    public sealed record ScenarioSettings(string Name, string Description, int Year, int Month, int Day, int Hour, int Seed);
    private readonly JsonObject _world;
    private readonly int[] _owners, _states, _controllers;
    private readonly float[] _occupation;
    private readonly Dictionary<int, Cell> _stroke = new();
    private readonly List<Edit> _undo = new(), _redo = new();
    private long _revision, _savedRevision, _nextRevision;
    public readonly record struct Cell(int Owner, int State, int Controller, float Occupation);
    private record Edit(Dictionary<int, Cell> Before, Dictionary<int, Cell> After, long BeforeRevision, long AfterRevision,
        string Collection = "", int Index = -1, JsonNode MetadataBefore = null, JsonNode MetadataAfter = null, string Key = null);
    public Country[] Countries { get; private set; }
    public Region[] Regions { get; private set; }
    public int ProvinceCount => _owners.Length - 1;
    public bool Dirty => _stroke.Count > 0 || _revision != _savedRevision;
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public string Id { get; }
    public ScenarioSettings Settings { get; private set; }
    public bool HasSavedVersion { get; private set; }
    public bool UsesHistoryFiles => !HasSavedVersion || _savedHistory is not null;
    internal ulong GeographyRevision { get; private set; }
    /// <summary>The map format this draft's provinces are numbered for.</summary>
    public string MapId { get; private set; } = "";
    /// <summary>The map the scenario's world.json is for; a version for any other map is world.&lt;map&gt;.json.</summary>
    public string HomeMapId { get; private set; } = "";
    /// <summary>The map this draft was carried from in this editor session, or empty when it opened as saved.</summary>
    public string CarriedFrom { get; private set; } = "";
    /// <summary>What carrying it did (places moved, things under way emptied), or null.</summary>
    public ScenarioMapConversion.Report CarryReport { get; private set; }
    /// <summary>Whether the draft's world is a cut of an installed map, so it can be carried to the other formats.</summary>
    public bool OnCatalogueMap =>
        MapCatalog.TryGet(MapId, out var entry) && entry.IsPlayable && entry.CompiledProvinceCount == ProvinceCount;
    // The world a carried draft came from, as text, with whether it had unsaved edits and what was saved of it.
    // Kept while nothing is changed on the new map; a phone pays one world's text for it, not a second draft.
    private sealed record Origin(string MapId, string Text, string SavedWorld, bool Dirty, MapReference Reference = null);
    private Origin _origin;
    internal bool UnchangedPreview => CarryReport is not null && !CanUndo && _origin is not null;
    private static string NamedVersion(JsonObject manifest, string mapId) =>
        manifest["worlds"] is JsonObject worlds && worlds[mapId] is JsonValue value &&
        value.TryGetValue<string>(out var named) && !string.IsNullOrWhiteSpace(named) ? named : null;
    private string VersionFile(string mapId) => NamedVersion(_manifest, mapId) ?? (mapId == HomeMapId ? "world.json" : null);
    private string SaveFile => HasSavedVersion ? VersionFile(MapId) ?? $"world.{MapId}.json" : "world.json";
    public string WorldFileName => Path.IsPathRooted(SaveFile) ? Path.GetFileName(SaveFile) : SaveFile;
    /// <summary>The other maps this saved scenario has a world of its own for (the manifest's "worlds").</summary>
    public IReadOnlyCollection<string> SavedWorldMaps =>
        HasSavedVersion && _manifest["worlds"] is JsonObject worlds ? worlds.Select(pair => pair.Key).ToArray() : Array.Empty<string>();
    private JsonObject _manifest = new();
    private ScenarioStartingHistory _savedHistory;
    private string _saveRoot, _savedWorld, _savedManifest;

    public ScenarioMapDraft(string json, int expectedProvinceCount, string id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 96 || id.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_' && c != '-'))
            throw new InvalidDataException("Scenario ID must contain only letters, numbers, underscores or hyphens.");
        // The same validator used by the game must accept a draft before it can be edited.
        SaveSystem.PreviewScenarioJson(json, id, expectedProvinceCount);
        _world = JsonNode.Parse(json, documentOptions: GameDataLoader.ForgivingJson).AsObject(); Id = id;
        Settings = ReadSettings(new JsonObject { ["Name"] = "My scenario", ["Description"] = "",
            ["Date"] = _world["Date"].DeepClone(), ["Seed"] = _world["Seed"].DeepClone() });
        _owners = ReadArray<int>("ProvinceOwner"); _states = ReadArray<int>("ProvinceState");
        _controllers = ReadArray<int>("ProvinceController"); _occupation = ReadArray<float>("ProvinceOccupation");
        MapId = HomeMapId = ScenarioMapConversion.ReadMap(json).MapId;
        RefreshCatalogs();
        _reference = CaptureReference();
    }
    private static (string Text, JsonObject Metadata, string MapId) ReadSelectedManifest(ScenarioEntry entry)
    {
        if (string.IsNullOrEmpty(entry.ManifestFile) || string.IsNullOrEmpty(entry.WorldFile))
            throw new InvalidDataException("This scenario is generated at startup. Create a copy of the current world instead.");
        ContentWorkbench.RejectLinks(entry.ManifestFile);
        var text = File.ReadAllText(entry.ManifestFile);
        var manifest = ScenarioJsonFields.Object(text);
        var world = ScenarioLibrary.SafePath(Path.GetDirectoryName(entry.ManifestFile), manifest["world"]?.GetValue<string>());
        if (manifest["id"]?.GetValue<string>() != entry.Id || !SamePath(world, entry.WorldFile))
            throw new InvalidDataException("Scenario files changed. Reopen the scenario library before editing.");
        var mapId = ScenarioMapVersion.Key(MapCatalog.ActiveMapId, entry.Manifest?.Worlds?.Keys);
        if (entry.Manifest is not null && entry.Manifest.Worlds?.GetValueOrDefault(mapId) != NamedVersion(manifest, mapId))
            throw new InvalidDataException("Scenario files changed. Reopen the scenario library before editing.");
        return (text, manifest, mapId);
    }

    /// <summary>
    /// Reopen a workspace document, or detach a base/mod document into a new copy. It opens on the running
    /// map: the scenario's own version for it when there is one, otherwise its world carried over.
    /// </summary>
    public static ScenarioMapDraft OpenForEditing(ScenarioEntry entry, int expectedProvinceCount, string modRoot, string copyId)
    {
        var (manifestText, manifest, mapId) = ReadSelectedManifest(entry);
        var local = IsWorkspacePair(entry, modRoot);
        var versionFile = ScenarioLibrary.WorldFileFor(entry, mapId);
        ContentWorkbench.RejectLinks(entry.WorldFile);
        ContentWorkbench.RejectLinks(versionFile);
        var worldText = File.ReadAllText(versionFile);
        var version = ScenarioMapVersion.Resolve(ScenarioMapConversion.ReadMap(worldText));
        var draft = OpenVersion(version, expectedProvinceCount, local ? entry.Id : copyId, worldText, local);
        draft.HomeMapId = versionFile == entry.WorldFile ? version.Home : ScenarioMapConversion.ReadMapOfFile(entry.WorldFile).MapId;
        draft.LoadPresentation(manifest);
        var history = ScenarioStartingHistory.Read(manifest, entry.ManifestFile);
        if (!local) history ??= ScenarioStartingHistory.FromInline(draft.Id, manifest, ref manifestText);
        draft._manifest = manifest;
        draft._savedHistory = history;
        draft._savedManifest = manifestText;
        if (local)
        {
            draft.HasSavedVersion = true;
            draft._saveRoot = Path.GetFullPath(modRoot);
            if (draft.CarryReport is null) draft._savedWorld = worldText;
        }
        return draft;
    }

    private static ScenarioMapDraft OpenVersion(ScenarioMapVersion version, int expected, string id, string source, bool local)
    {
        var text = ScenarioMapConversion.ForMap(source, version.Target.Id, null, out var carried);
        var draft = new ScenarioMapDraft(text, carried?.ToCount ?? version.EditorSize(expected), id);
        if (carried is null) return draft;
        // A preview on a coarser map must not drop small islands from the source.
        draft.CarriedFrom = version.Home;
        draft.CarryReport = carried;
        draft._origin = new Origin(version.Home, source, local ? source : null, false);
        return draft;
    }

    // Only the canonical pair in the selected workspace can be updated in place.
    private static bool IsWorkspacePair(ScenarioEntry entry, string modRoot) =>
        SamePath(entry.ManifestFile, ScenarioLibrary.SafePath(modRoot, $"scenarios/{entry.Id}/scenario.json")) &&
        SamePath(entry.WorldFile, ScenarioLibrary.SafePath(modRoot, $"scenarios/{entry.Id}/world.json"));

    private void LoadPresentation(JsonObject manifest)
    {
        var name = manifest["name"]?.GetValue<string>();
        var description = manifest["description"]?.GetValue<string>() ?? "";
        UpdateSettings(Settings with { Name = name, Description = description });
        _undo.Clear();
        _redo.Clear();
        // A world carried to this map is not saved on it yet.
        _savedRevision = 0;
        _revision = _nextRevision = CarryReport is null ? 0 : 1;
    }
    private static bool SamePath(string a, string b) => string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), ScenarioHistorySource.FileComparison);
    private void RefreshCatalogs()
    {
        GeographyRevision++;
        Countries = _world["Nations"].AsArray().Select(n => new Country(n["MapIndex"].GetValue<int>(),
            n["Tag"].GetValue<string>(), n["Name"].GetValue<string>(), n["Color"].GetValue<string>())).ToArray();
        Regions = _world["States"].AsArray().Select(n => new Region(n["MapIndex"].GetValue<int>(),
            n["NationMapIndex"].GetValue<int>(), n["Name"].GetValue<string>())).ToArray();
    }
    private T[] ReadArray<T>(string key) => _world[key].Deserialize<T[]>();
    private static ScenarioSettings ReadSettings(JsonObject data) => new(data["Name"].GetValue<string>(),
        data["Description"].GetValue<string>(), data["Date"]["Year"].GetValue<int>(), data["Date"]["Month"].GetValue<int>(),
        data["Date"]["Day"].GetValue<int>(), data["Date"]["Hour"].GetValue<int>(), data["Seed"].GetValue<int>());
    private JsonObject SettingsSnapshot() => new() { ["Name"] = Settings.Name, ["Description"] = Settings.Description,
        ["Date"] = _world["Date"].DeepClone(), ["Seed"] = _world["Seed"].DeepClone(), ["RandomState"] = _world["RandomState"].DeepClone() };
    private void RestoreSettings(JsonObject data)
    {
        Settings = ReadSettings(data);
        foreach (var key in new[] { "Date", "Seed", "RandomState" }) _world[key] = data[key].DeepClone();
    }
    /// <summary>Change scenario presentation and clock without rebasing elapsed-day orders or touching the live game.</summary>
    public void UpdateSettings(ScenarioSettings settings)
    {
        if (settings is null || string.IsNullOrWhiteSpace(settings.Name) || settings.Name.Trim().Length > 160 ||
            (settings.Description?.Length ?? 0) > 4000 || settings.Seed <= 0 || settings.Hour is < 0 or > 23)
            throw new InvalidDataException("Enter a name (up to 160 characters), description (up to 4000), positive seed and valid hour.");
        if (!HistoricalDate.TryCreate(settings.Year, settings.Month, settings.Day, out _))
            throw new InvalidDataException("Choose a valid calendar date (astronomical years -9999 to 9999).");
        settings = settings with { Name = settings.Name.Trim(), Description = settings.Description ?? "" };
        if (settings == Settings) return;
        EndStroke();
        var before = SettingsSnapshot();
        var after = before.DeepClone().AsObject();
        after["Name"] = settings.Name; after["Description"] = settings.Description;
        after["Date"]["Year"] = settings.Year; after["Date"]["Month"] = settings.Month;
        after["Date"]["Day"] = settings.Day; after["Date"]["Hour"] = settings.Hour;
        after["Seed"] = settings.Seed;
        // Renaming or moving the calendar must not reset an already advanced random stream.
        if (settings.Seed != Settings.Seed) after["RandomState"] = new SimRandom(settings.Seed).State;
        RestoreSettings(after);
        try { Export(); }
        catch { RestoreSettings(before); throw; }
        RecordChange("$scenario", before, after);
    }
    /// <summary>
    /// One line of the first morning's diplomacy: <see cref="Kind"/> is war (A attacks B), alliance, truce,
    /// pact (non-aggression), guarantee (A guarantees B) or subject (B answers to A, <see cref="Detail"/> its kind);
    /// <see cref="Index"/> is its place in the manifest's list of that kind.
    /// </summary>
    public sealed record StartingRelation(string Kind, int Index, string A, string B, string Detail = "");

    public static readonly string[] RelationKinds = { "war", "alliance", "truce", "pact", "guarantee", "subject" };
    public bool NeutralStart => _manifest["neutral_start"] is JsonValue value &&
        value.TryGetValue<bool>(out var enabled) && enabled;

    public void SetNeutralStart(bool enabled) => ChangeManifest(manifest =>
    {
        if (enabled) manifest["neutral_start"] = true;
        else manifest.Remove("neutral_start");
    });
    private static string ListOf(string kind) => kind switch
    {
        "war" => "starting_wars", "alliance" => "starting_alliances", "truce" => "starting_truces",
        "pact" => "starting_pacts", "guarantee" => "starting_guarantees", "subject" => "starting_subjects",
        _ => throw new InvalidDataException("Unknown kind of relation.")
    };

    /// <summary>The scenario's starting wars, alliances, truces, pacts, guarantees and subjects, as the manifest holds them.</summary>
    public List<StartingRelation> StartingRelations()
    {
        var result = new List<StartingRelation>();
        string Str(JsonNode node, string key) => node is JsonObject o ? OpeningText(o[key]) : "";
        foreach (var kind in RelationKinds)
        {
            if (_manifest[ListOf(kind)] is not JsonArray list) continue;
            for (var i = 0; i < list.Count; i++)
            {
                var item = list[i];
                switch (kind)
                {
                    case "war": result.Add(new(kind, i, Str(item, "attacker"), Str(item, "defender"), Str(item, "name"))); break;
                    case "alliance":
                    {
                        var members = (item?["members"] as JsonArray)?.Select(m => m?.GetValue<string>() ?? "").ToList() ?? new();
                        result.Add(new(kind, i, members.FirstOrDefault() ?? "", string.Join(", ", members.Skip(1)), Str(item, "name")));
                        break;
                    }
                    case "truce":
                    {
                        var pair = (item?["between"] as JsonArray)?.Select(m => m?.GetValue<string>() ?? "").ToList() ?? new();
                        var days = item?["days"] is JsonValue d && d.TryGetValue<int>(out var n) ? n : 365;
                        result.Add(new(kind, i, pair.ElementAtOrDefault(0) ?? "", pair.ElementAtOrDefault(1) ?? "", days.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                        break;
                    }
                    case "pact":
                    {
                        var pair = (item as JsonArray)?.Select(m => m?.GetValue<string>() ?? "").ToList() ?? new();
                        result.Add(new(kind, i, pair.ElementAtOrDefault(0) ?? "", pair.ElementAtOrDefault(1) ?? ""));
                        break;
                    }
                    case "guarantee":
                        result.Add(new(kind, i, Str(item, "by"), string.Join(", ", (item?["to"] as JsonArray)?.Select(m => m?.GetValue<string>() ?? "") ?? Array.Empty<string>())));
                        break;
                    case "subject": result.Add(new(kind, i, Str(item, "overlord"), Str(item, "subject"), Str(item, "type"))); break;
                }
            }
        }
        return result;
    }

    // Existing authored duplicates can be left alone or repaired. The picker and the
    // text tabs must not add another row that the opening rules merge or ignore.
    private static void CheckOpeningPairs(string name, JsonArray previous, IEnumerable<JsonNode> proposed)
    {
        var counts = proposed.SelectMany(row => OpeningPairs(name, row)).CountBy(pair => pair);
        var duplicates = counts.Where(p => p.Value > 1).ToArray();
        if (duplicates.Length == 0) return;
        var old = (previous ?? new JsonArray()).SelectMany(row => OpeningPairs(name, row)).CountBy(pair => pair).ToDictionary();
        if (duplicates.Any(p => p.Value > old.GetValueOrDefault(p.Key)))
            throw new InvalidDataException("These two countries already have that relation.");
    }

    private static string OpeningText(JsonNode node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : "";

    private static (string, string) OpeningPair(JsonNode first, JsonNode second, bool directed = false)
    {
        var a = OpeningText(first).ToUpperInvariant();
        var b = OpeningText(second).ToUpperInvariant();
        return directed || string.CompareOrdinal(a, b) < 0 ? (a, b) : (b, a);
    }

    private static IEnumerable<(string, string)> OpeningPairs(string name, JsonNode row)
    {
        if (name == "starting_guarantees" && row is JsonObject guarantee)
        {
            if (guarantee["to"] is JsonArray targets)
                foreach (var target in targets) yield return OpeningPair(guarantee["by"], target, directed: true);
            yield break;
        }
        if (BilateralOpening(name, row) is { } pair) yield return pair;
    }

    private static (string, string)? BilateralOpening(string name, JsonNode row)
    {
        if (row is JsonObject item)
        {
            switch (name)
            {
                case "starting_subjects": return OpeningPair(item["overlord"], item["subject"], directed: true);
                // The first row sets the attacker. A reverse row cannot start another war.
                case "starting_wars": return OpeningPair(item["attacker"], item["defender"]);
                case "starting_alliances": row = item["members"]; break;
                case "starting_truces": row = item["between"]; break;
            }
        }
        // Larger alliances can found an organization alongside bilateral alliances.
        return row is JsonArray { Count: 2 } pair ? OpeningPair(pair[0], pair[1]) : null;
    }

    /// <summary>Adds a starting relation between two of the scenario's countries; undone like any other edit.</summary>
    public void AddStartingRelation(string kind, string a, string b, string detail = "")
    {
        if (Countries.All(c => c.Tag != a) || Countries.All(c => c.Tag != b) || a == b)
            throw new InvalidDataException("Choose two different countries of this scenario.");
        JsonNode item = kind switch
        {
            "war" => new JsonObject { ["attacker"] = a, ["defender"] = b, ["name"] = detail.Trim() },
            "alliance" => new JsonObject { ["name"] = detail.Trim(), ["members"] = new JsonArray(a, b) },
            "truce" => new JsonObject { ["between"] = new JsonArray(a, b),
                ["days"] = int.TryParse(detail, out var days) && days > 0 ? days : 365 },
            "pact" => new JsonArray(a, b),
            "guarantee" => new JsonObject { ["by"] = a, ["to"] = new JsonArray(b) },
            "subject" => new JsonObject { ["overlord"] = a, ["subject"] = b,
                ["type"] = SubjectCatalog.Knows(detail) ? detail : throw new InvalidDataException("Choose a kind of dependency.") },
            _ => throw new InvalidDataException("Unknown kind of relation.")
        };
        var key = ListOf(kind);
        if (_manifest[key] is JsonArray prior) CheckOpeningPairs(key, prior, prior.Append(item));
        ChangeManifest(manifest =>
        {
            if (manifest[key] is not JsonArray list) manifest[key] = list = new JsonArray();
            list.Add(item);
        });
    }

    public void RemoveStartingRelation(StartingRelation relation)
    {
        ChangeManifest(manifest =>
        {
            if (manifest[ListOf(relation.Kind)] is JsonArray list && relation.Index >= 0 && relation.Index < list.Count)
                list.RemoveAt(relation.Index);
        });
    }

    private void ChangeManifest(Action<JsonObject> change)
    {
        EndStroke();
        var before = _manifest.DeepClone().AsObject();
        var after = before.DeepClone().AsObject();
        change(after);
        if (JsonNode.DeepEquals(before, after)) return;
        _manifest = after;
        RecordChange("$manifest", before, after);
    }

    /// <summary>
    /// This scenario on another map format: its saved version for that map when there is one (with this
    /// draft's name, date and manifest), otherwise this draft, unsaved edits included, carried over. The new
    /// draft starts its own undo history: an undo step names provinces of one map.
    /// </summary>
    public ScenarioMapDraft CarryTo(string targetMapId, MapProvinceGrid known = null, string exported = null)
    {
        EndStroke();
        if (string.Equals(targetMapId, MapId, StringComparison.Ordinal)) return this;
        // Looked at and not changed: back on the map it came from it is that world again, not one carried twice.
        var untouched = UnchangedPreview;
        if (untouched && _origin.MapId == targetMapId) return RestoreOrigin(_origin);
        var saved = ReadLayer(targetMapId);
        if (saved is not null) return OpenLayer(new LayerDocument(saved, saved));

        // An untouched preview is always carried directly from its source.
        var origin = untouched ? _origin : new Origin(MapId, exported ?? Export(), _savedWorld, Dirty, _reference);
        var walk = ProvinceCrosswalk.Between(origin.MapId, targetMapId, origin.MapId == MapId ? known : null);
        var text = ScenarioMapConversion.Convert(origin.Text, walk, out var report);
        var next = OpenLayer(new LayerDocument(text, null));
        next.CarriedFrom = origin.MapId;
        next.CarryReport = report;
        next._origin = origin;
        next._revision = next._nextRevision = 1;
        return next;
    }

    private string ReadLayer(string mapId)
    {
        if (!HasSavedVersion || _saveRoot is null) return null;
        var relative = VersionFile(mapId);
        if (relative is null) return null;
        var path = ScenarioLibrary.SafePath(Path.Combine(_saveRoot, "scenarios", Id), relative);
        if (!File.Exists(path)) return null;
        ContentWorkbench.RejectLinks(path);
        return File.ReadAllText(path);
    }

    private ScenarioMapDraft RestoreOrigin(Origin source)
    {
        var restored = LayerDraft(new LayerDocument(source.Text, source.SavedWorld));
        restored.Settings = restored.Settings with { Name = Settings.Name, Description = Settings.Description };
        if (source.Reference is not null) restored._reference = source.Reference;
        if (source.Dirty) restored._revision = restored._nextRevision = 1;
        return restored;
    }

    // Keep what is drawn and what was read from disk together across layer switches.
    private readonly record struct LayerDocument(string Text, string SavedText);

    private ScenarioMapDraft LayerDraft(LayerDocument layer) =>
        new(layer.Text, ScenarioMapConversion.ReadMap(layer.Text).ProvinceCount, Id)
        {
            HomeMapId = HomeMapId,
            HasSavedVersion = HasSavedVersion,
            _saveRoot = _saveRoot,
            _savedManifest = _savedManifest,
            _savedWorld = layer.SavedText,
            _manifest = _manifest.DeepClone().AsObject(),
            _savedHistory = _savedHistory
        };

    private ScenarioMapDraft OpenLayer(LayerDocument layer)
    {
        var next = LayerDraft(layer);
        // The scenario's name, description, date and seed are the scenario's, not one map's. Name and
        // description live in the manifest; only a date or seed the saved world disagrees on is a change.
        var differs = next.Settings with { Name = Settings.Name, Description = Settings.Description } != Settings;
        // A saved layer has its own random stream and may have extra fields in its date.
        // Only a different seed should replace the stream.
        if (next.Settings.Seed != Settings.Seed)
        {
            next._world["Seed"] = Settings.Seed;
            next._world["RandomState"] = _world["RandomState"].DeepClone();
        }
        if (differs)
        {
            var date = next._world["Date"];
            date["Year"] = Settings.Year;
            date["Month"] = Settings.Month;
            date["Day"] = Settings.Day;
            date["Hour"] = Settings.Hour;
            next._revision = next._nextRevision = 1;
        }
        next.Settings = Settings;
        return next;
    }

    public string ReadEntity(bool country, int mapIndex)
    {
        var list = _world[country ? "Nations" : "States"].AsArray();
        var entity = list.FirstOrDefault(n => n["MapIndex"].GetValue<int>() == mapIndex)
            ?? throw new InvalidDataException("Select an existing country or region.");
        return entity.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }
    /// <summary>Edit detached scenario data, with bounded per-entity undo and the game's import validation.</summary>
    public void ReplaceEntity(bool country, int mapIndex, string json)
    {
        EndStroke();
        var collection = country ? "Nations" : "States";
        var list = _world[collection].AsArray();
        var index = Enumerable.Range(0, list.Count).FirstOrDefault(i => list[i]["MapIndex"].GetValue<int>() == mapIndex, -1);
        if (index < 0) throw new InvalidDataException("Select an existing country or region.");
        var before = list[index].DeepClone().AsObject();
        var after = ScenarioEntityDocument.Parse(json, country);
        ScenarioEntityDocument.ProtectStoredFields(before, after, country);
        if (JsonNode.DeepEquals(before, after)) return;
        list[index] = after;
        try { Export(); }
        catch { list[index] = before; throw; }
        RecordChange(collection, before, after, index);
        RefreshCatalogs();
    }
    public int OwnerAt(int p) => p > 0 && p <= ProvinceCount ? _owners[p] : 0;
    public int StateAt(int p) => p > 0 && p <= ProvinceCount ? _states[p] : 0;
    private Cell Read(int p) => new(_owners[p], _states[p], _controllers[p], _occupation[p]);
    private void Put(int p, Cell c)
    {
        if (_owners[p] != c.Owner || _states[p] != c.State) GeographyRevision++;
        _owners[p] = c.Owner;
        _states[p] = c.State;
        _controllers[p] = c.Controller;
        _occupation[p] = c.Occupation;
    }
    public bool Paint(int province, int owner, int state)
    {
        if (province <= 0 || province > ProvinceCount) return false;
        if (!Countries.Any(c => c.MapIndex == owner) || !Regions.Any(r => r.MapIndex == state && r.Owner == owner))
            throw new InvalidDataException("Choose a region belonging to the target country.");
        var before = Read(province); var after = new Cell(owner, state, owner, 0);
        if (before == after) return false;
        _stroke.TryAdd(province, before); Put(province, after); return true;
    }
    public void EndStroke()
    {
        var changed = _stroke.Where(p => p.Value != Read(p.Key)).ToDictionary(p => p.Key, p => p.Value);
        _stroke.Clear(); if (changed.Count == 0) return;
        var next = ++_nextRevision;
        _undo.Add(new(changed, changed.Keys.ToDictionary(p => p, Read), _revision, next));
        if (_undo.Count > 128) _undo.RemoveAt(0);
        _revision = next; _redo.Clear();
    }
    public void CancelStroke() { foreach (var p in _stroke) Put(p.Key, p.Value); _stroke.Clear(); }
    private void RecordChange(string collection, JsonNode before, JsonNode after, int index = -1, string key = null)
    {
        var next = ++_nextRevision;
        _undo.Add(new(new(), new(), _revision, next, collection, index, before?.DeepClone(), after?.DeepClone(), key));
        if (_undo.Count > 128) _undo.RemoveAt(0);
        _revision = next;
        _redo.Clear();
    }

    public void Undo() => Step(_undo, _redo, false);
    public void Redo() => Step(_redo, _undo, true);

    private void Step(List<Edit> from, List<Edit> to, bool forward)
    {
        EndStroke();
        if (from.Count == 0) return;
        var edit = from[^1];
        var data = forward ? edit.MetadataAfter : edit.MetadataBefore;
        foreach (var p in forward ? edit.After : edit.Before) Put(p.Key, p.Value);
        switch (edit.Collection)
        {
            case "$blank": ApplyAddition(edit.MetadataAfter.AsObject(), forward); break;
            case "$split": ApplySplit(edit.MetadataAfter.AsObject(), forward); break;
            case "$scenario": RestoreSettings(data.AsObject()); break;
            case "$manifest": _manifest = data.DeepClone().AsObject(); break;
            case "Relations": PutRelation(edit.Key, data); break;
            default:
                if (edit.Index < 0) break;
                _world[edit.Collection].AsArray()[edit.Index] = data.DeepClone();
                if (edit.Collection is "Nations" or "States") RefreshCatalogs();
                break;
        }
        from.RemoveAt(from.Count - 1);
        _revision = forward ? edit.AfterRevision : edit.BeforeRevision;
        to.Add(edit);
    }

    public string Export()
    {
        SaveSystem.PreviewDraft(FlushDraft(), Id, ProvinceCount, export: true, out var json);
        return json;
    }

    internal Campaign PreviewWorld() => SaveSystem.PreviewDraft(FlushDraft(), Id, ProvinceCount, export: false, out _);

    private JsonObject FlushDraft()
    {
        EndStroke(); _world["ScenarioId"] = Id; _world["IsPaused"] = true;
        _world["ProvinceOwner"] = JsonSerializer.SerializeToNode(_owners);
        _world["ProvinceState"] = JsonSerializer.SerializeToNode(_states);
        _world["ProvinceController"] = JsonSerializer.SerializeToNode(_controllers);
        _world["ProvinceOccupation"] = JsonSerializer.SerializeToNode(_occupation);
        // Fresh campaign snapshots already reset history in ExportScenarioJson. Reopening
        // a hand-authored scenario must not silently discard its stored history/extensions.
        var territories = new JsonObject();
        var groups = Enumerable.Range(1, ProvinceCount).GroupBy(p => _owners[p]).ToDictionary(g => g.Key, g => g.ToArray());
        foreach (var c in Countries) territories[c.Tag] = JsonSerializer.SerializeToNode(groups.GetValueOrDefault(c.MapIndex, Array.Empty<int>()));
        _world["ScenarioTerritories"] = territories;
        return _world;
    }
    private void ValidateSave(string modRoot, string name)
    {
        if (IsBlankWorld && HasUnpaintedRegions())
            throw new InvalidDataException(Loc.Get("editor.blank.paint"));
        if (name is not null) UpdateSettings(Settings with { Name = name });
        if (HasSavedVersion && !SamePath(modRoot, _saveRoot))
            throw new InvalidDataException("The save destination changed. Reopen this scenario from its workspace.");
    }

    private IEnumerable<string> ReservedFiles(JsonObject metadata)
    {
        var reserved = new List<string> { "scenario.json" };
        if (HasSavedVersion && MapId != HomeMapId) reserved.Add("world.json");
        if (metadata["worlds"] is not JsonObject layers) return reserved;
        foreach (var (mapId, _) in layers)
        {
            if (mapId == MapId) continue;
            if (NamedVersion(metadata, mapId) is { } path) reserved.Add(path);
        }
        return reserved;
    }

    private JsonObject SaveMetadata(string modRoot, string fileName)
    {
        var metadata = _manifest.DeepClone().AsObject();
        // A scenario's first save is on the map it is drawn on: that becomes world.json. A copy of another
        // scenario keeps none of its versions for other maps - their files stayed with the original.
        if (!HasSavedVersion) metadata.Remove("worlds");
        var directory = Path.Combine(modRoot, "scenarios", Id);
        var target = ScenarioLibrary.SafePath(directory, fileName);
        if (Path.IsPathRooted(fileName) || ReservedFiles(metadata).Any(path =>
            SamePath(target, ScenarioLibrary.SafePath(directory, path))))
            throw new InvalidDataException(Loc.Get("editor.map.layer_conflict"));
        metadata["id"] = Id;
        metadata["name"] = Settings.Name;
        metadata["description"] = Settings.Description;
        metadata["world"] = "world.json";
        if (fileName != "world.json")
        {
            if (metadata["worlds"] is not JsonObject worlds) metadata["worlds"] = worlds = new JsonObject();
            worlds[MapId] = fileName;
        }
        return metadata;
    }

    private string ManifestText(JsonObject disk)
    {
        if (_savedManifest is null) return ScenarioJsonFields.NewDocument(disk);
        var before = ScenarioJsonFields.Object(_savedManifest);
        if (!disk.ContainsKey("neutral_start") && before.ContainsKey("neutral_start")) disk["neutral_start"] = false;
        if (!HasSavedVersion && before.ContainsKey("worlds")) disk["worlds"] = new JsonObject();
        if (!UsesHistoryFiles) ClearRemovedLists(before, disk);
        return ScenarioJsonFields.Set(_savedManifest, disk);
    }

    private static void ClearRemovedLists(JsonObject before, JsonObject disk)
    {
        // The raw editor can remove a whole inline list. The lexical patch needs
        // an explicit empty array so it does not restore the old list.
        foreach (var key in RelationKinds.Select(ListOf))
            if (before.ContainsKey(key) && !disk.ContainsKey(key)) disk[key] = new JsonArray();
    }

    public string Save(string modRoot, string name = null)
    {
        ValidateSave(modRoot, name);
        var world = Export();
        var fileName = SaveFile;
        var metadata = SaveMetadata(modRoot, fileName);
        var worldPath = $"scenarios/{Id}/{fileName}";
        var manifestPath = $"scenarios/{Id}/scenario.json";
        var writes = new Dictionary<string, string> { [worldPath] = world };
        var expected = new Dictionary<string, string> { [worldPath] = _savedWorld, [manifestPath] = HasSavedVersion ? _savedManifest : null };
        // Existing inline scenarios keep their layout. A detached new copy never writes
        // to the source package even when the author supplied external history.
        var disk = metadata.DeepClone().AsObject();
        var nextHistory = UsesHistoryFiles
            ? ScenarioStartingHistory.Stage(Id, disk, _savedHistory, writes, expected, detached: !HasSavedVersion) : null;
        var manifest = ManifestText(disk);
        ContentWorkbench.Validate(manifestPath, manifest);
        var savedMap = CaptureReference();
        writes[manifestPath] = manifest;
        ContentWorkbench.WriteScenarioBatch(modRoot, writes, expected);
        _reference = savedMap;
        if (!HasSavedVersion) HomeMapId = MapId;
        _savedHistory = nextHistory;
        _savedWorld = world;
        _savedManifest = manifest;
        _saveRoot = Path.GetFullPath(modRoot);
        _manifest = metadata;
        CarriedFrom = "";
        CarryReport = null;
        _origin = null;
        HasSavedVersion = true;
        _savedRevision = _revision;
        return ScenarioLibrary.SafePath(modRoot, manifestPath);
    }
}
