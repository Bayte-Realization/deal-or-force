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
    private record Cell(int Owner, int State, int Controller, float Occupation);
    private record Edit(Dictionary<int, Cell> Before, Dictionary<int, Cell> After, long BeforeRevision, long AfterRevision,
        string Collection = "", int Index = -1, JsonNode MetadataBefore = null, JsonNode MetadataAfter = null);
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
    private sealed record Origin(string MapId, string Text, string SavedWorld, bool Dirty);
    private Origin _origin;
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
        SaveSystem.ImportScenarioJson(json, id, expectedProvinceCount);
        _world = JsonNode.Parse(json, documentOptions: GameDataLoader.ForgivingJson).AsObject(); Id = id;
        Settings = ReadSettings(new JsonObject { ["Name"] = "My scenario", ["Description"] = "",
            ["Date"] = _world["Date"].DeepClone(), ["Seed"] = _world["Seed"].DeepClone() });
        _owners = ReadArray<int>("ProvinceOwner"); _states = ReadArray<int>("ProvinceState");
        _controllers = ReadArray<int>("ProvinceController"); _occupation = ReadArray<float>("ProvinceOccupation");
        MapId = HomeMapId = ScenarioMapConversion.ReadMap(json).MapId;
        RefreshCatalogs();
    }
    /// <summary>
    /// Reopen a workspace document, or detach a base/mod document into a new copy. It opens on the running
    /// map: the scenario's own version for it when there is one, otherwise its world carried over.
    /// </summary>
    public static ScenarioMapDraft OpenForEditing(ScenarioEntry entry, int expectedProvinceCount, string modRoot, string copyId)
    {
        if (string.IsNullOrEmpty(entry.ManifestFile) || string.IsNullOrEmpty(entry.WorldFile))
            throw new InvalidDataException("This scenario is generated at startup. Create a copy of the current world instead.");
        ContentWorkbench.RejectLinks(entry.ManifestFile);
        var manifestText = File.ReadAllText(entry.ManifestFile);
        var manifest = ScenarioJsonFields.Object(manifestText);
        var manifestWorld = ScenarioLibrary.SafePath(Path.GetDirectoryName(entry.ManifestFile), manifest["world"]?.GetValue<string>());
        if (manifest["id"]?.GetValue<string>() != entry.Id || !SamePath(manifestWorld, entry.WorldFile))
            throw new InvalidDataException("Scenario files changed. Reopen the scenario library before editing.");
        // Only the canonical document pair in our own workspace may be updated in place.
        // Other layouts and every base/mod scenario are copied, even when their IDs collide.
        var local = SamePath(entry.ManifestFile, ScenarioLibrary.SafePath(modRoot, $"scenarios/{entry.Id}/scenario.json")) &&
            SamePath(entry.WorldFile, ScenarioLibrary.SafePath(modRoot, $"scenarios/{entry.Id}/world.json"));
        var mapId = MapCatalog.ActiveMapId;
        var versionFile = ScenarioLibrary.WorldFileFor(entry, mapId);
        ContentWorkbench.RejectLinks(entry.WorldFile);
        ContentWorkbench.RejectLinks(versionFile);
        var homeMap = ScenarioMapConversion.ReadMapOfFile(entry.WorldFile).MapId;
        var worldText = File.ReadAllText(versionFile);
        var versionMap = ScenarioMapConversion.ReadMap(worldText).MapId;
        // Carried when another installed map cut it; a world of its own size opens as it is (ScenarioMapConversion.ForMap).
        var openedText = ScenarioMapConversion.ForMap(worldText, mapId, null, out var carried);
        if (carried is not null) worldText = null;
        var draft = new ScenarioMapDraft(openedText, carried?.ToCount ?? expectedProvinceCount, local ? entry.Id : copyId);
        draft.HomeMapId = homeMap;
        if (carried is not null) { draft.CarriedFrom = versionMap; draft.CarryReport = carried; }
        var name = manifest["name"]?.GetValue<string>();
        var description = manifest["description"]?.GetValue<string>() ?? "";
        draft.UpdateSettings(draft.Settings with { Name = name, Description = description });
        draft._undo.Clear(); draft._redo.Clear(); draft._revision = draft._savedRevision = draft._nextRevision = 0;
        // A world carried to this map is not saved on it yet.
        if (carried is not null) draft._revision = draft._nextRevision = 1;
        var history = ScenarioStartingHistory.Read(manifest, entry.ManifestFile);
        draft._manifest = manifest;
        draft._savedHistory = history;
        // A detached split-history copy can reuse the source as a formatting
        // template. Its destination is still required to be empty.
        if (history is not null) draft._savedManifest = manifestText;
        if (local)
        {
            draft.HasSavedVersion = true; draft._saveRoot = Path.GetFullPath(modRoot);
            draft._savedWorld = worldText; draft._savedManifest = manifestText;
        }
        return draft;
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
        var next = ++_nextRevision;
        _undo.Add(new(new(), new(), _revision, next, "$scenario", -1, before, after.DeepClone()));
        if (_undo.Count > 128) _undo.RemoveAt(0);
        _revision = next; _redo.Clear();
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
        string Str(JsonNode node, string key) => node is JsonObject o && o[key] is JsonValue v && v.TryGetValue<string>(out var t) ? t : "";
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

    /// <summary>Adds a starting relation between two of the scenario's countries; undone like any other edit.</summary>
    public void AddStartingRelation(string kind, string a, string b, string detail = "")
    {
        if (Countries.All(c => c.Tag != a) || Countries.All(c => c.Tag != b) || a == b)
            throw new InvalidDataException("Choose two different countries of this scenario.");
        if (StartingRelations().Any(r => r.Kind == kind && (r.A == a && r.B == b || kind is "alliance" or "truce" or "pact" && r.A == b && r.B == a)))
            throw new InvalidDataException("These two countries already have that relation.");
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
        ChangeManifest(manifest =>
        {
            var key = ListOf(kind);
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
        var next = ++_nextRevision;
        _undo.Add(new(new(), new(), _revision, next, "$manifest", -1, before, after.DeepClone()));
        if (_undo.Count > 128) _undo.RemoveAt(0);
        _revision = next; _redo.Clear();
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
        var untouched = CarryReport is not null && !CanUndo && _origin is not null;
        if (untouched && string.Equals(_origin.MapId, targetMapId, StringComparison.Ordinal))
        {
            var back = new ScenarioMapDraft(_origin.Text, ScenarioMapConversion.ReadMap(_origin.Text).ProvinceCount, Id)
            {
                HomeMapId = HomeMapId, HasSavedVersion = HasSavedVersion, _saveRoot = _saveRoot, _savedManifest = _savedManifest,
                _savedWorld = _origin.SavedWorld, _manifest = _manifest.DeepClone().AsObject(), _savedHistory = _savedHistory
            };
            if (_origin.Dirty) back._revision = back._nextRevision = 1;
            return back;
        }
        string text = null, savedText = null;
        if (HasSavedVersion && _saveRoot is not null)
        {
            var relative = string.Equals(targetMapId, HomeMapId, StringComparison.Ordinal) ? "world.json"
                : _manifest["worlds"] is JsonObject worlds && worlds[targetMapId] is JsonValue v && v.TryGetValue<string>(out var named) ? named : null;
            var path = relative is null ? null : ScenarioLibrary.SafePath(_saveRoot, $"scenarios/{Id}/{relative}");
            if (path is not null && File.Exists(path))
            {
                ContentWorkbench.RejectLinks(path);
                text = savedText = File.ReadAllText(path);
            }
        }
        ScenarioMapConversion.Report report = null;
        Origin origin = null;
        if (text is null)
        {
            // An untouched carry is carried on from the world it came from: one conversion, not a chain of them.
            origin = untouched ? _origin : new Origin(MapId, exported ?? Export(), _savedWorld, Dirty);
            var walk = string.Equals(origin.MapId, MapId, StringComparison.Ordinal)
                ? ProvinceCrosswalk.Between(MapId, targetMapId, known)
                : ProvinceCrosswalk.Between(origin.MapId, targetMapId);
            text = ScenarioMapConversion.Convert(origin.Text, walk, out report);
        }
        var next = new ScenarioMapDraft(text, ScenarioMapConversion.ReadMap(text).ProvinceCount, Id)
        {
            HomeMapId = HomeMapId, HasSavedVersion = HasSavedVersion, _saveRoot = _saveRoot, _savedManifest = _savedManifest,
            _savedWorld = savedText, _manifest = _manifest.DeepClone().AsObject(), _savedHistory = _savedHistory,
            CarriedFrom = report is null ? "" : origin.MapId, CarryReport = report, _origin = origin
        };
        // The scenario's name, description, date and seed are the scenario's, not one map's. Name and
        // description live in the manifest; only a date or seed the saved world disagrees on is a change.
        var differs = next.Settings with { Name = Settings.Name, Description = Settings.Description } != Settings;
        next.RestoreSettings(SettingsSnapshot());
        if (report is not null || differs) next._revision = next._nextRevision = 1;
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
        var next = ++_nextRevision;
        _undo.Add(new(new(), new(), _revision, next, collection, index, before, after.DeepClone()));
        if (_undo.Count > 128) _undo.RemoveAt(0);
        _revision = next; _redo.Clear(); RefreshCatalogs();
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
    public void Undo()
    {
        EndStroke(); if (!CanUndo) return;
        var e = _undo[^1]; _undo.RemoveAt(_undo.Count - 1);
        foreach (var p in e.Before) Put(p.Key, p.Value);
        if (e.Collection == "$blank") ApplyAddition(e.MetadataAfter.AsObject(), false);
        else if (e.Index >= 0) { _world[e.Collection].AsArray()[e.Index] = e.MetadataBefore.DeepClone(); RefreshCatalogs(); }
        else if (e.Collection == "$scenario") RestoreSettings(e.MetadataBefore.AsObject());
        else if (e.Collection == "$manifest") _manifest = e.MetadataBefore.DeepClone().AsObject();
        _revision = e.BeforeRevision; _redo.Add(e);
    }
    public void Redo()
    {
        EndStroke(); if (!CanRedo) return;
        var e = _redo[^1]; _redo.RemoveAt(_redo.Count - 1);
        foreach (var p in e.After) Put(p.Key, p.Value);
        if (e.Collection == "$blank") ApplyAddition(e.MetadataAfter.AsObject(), true);
        else if (e.Index >= 0) { _world[e.Collection].AsArray()[e.Index] = e.MetadataAfter.DeepClone(); RefreshCatalogs(); }
        else if (e.Collection == "$scenario") RestoreSettings(e.MetadataAfter.AsObject());
        else if (e.Collection == "$manifest") _manifest = e.MetadataAfter.DeepClone().AsObject();
        _revision = e.AfterRevision; _undo.Add(e);
    }
    public string Export()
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
        var json = _world.ToJsonString(); SaveSystem.ImportScenarioJson(json, Id, ProvinceCount); return json;
    }
    public string Save(string modRoot, string name = null)
    {
        if (IsBlankWorld && HasUnpaintedRegions())
            throw new InvalidDataException(Loc.Get("editor.blank.paint"));
        if (name is not null) UpdateSettings(Settings with { Name = name });
        if (HasSavedVersion && !SamePath(modRoot, _saveRoot))
            throw new InvalidDataException("The save destination changed. Reopen this scenario from its workspace.");
        // Validate both documents before publishing the discoverable manifest last.
        var world = Export();
        var metadata = _manifest.DeepClone().AsObject();
        // A scenario's first save is on the map it is drawn on: that becomes world.json. A copy of another
        // scenario keeps none of its versions for other maps - their files stayed with the original.
        if (!HasSavedVersion) { HomeMapId = MapId; metadata.Remove("worlds"); }
        var fileName = string.Equals(MapId, HomeMapId, StringComparison.Ordinal) ? "world.json" : $"world.{MapId}.json";
        metadata["id"] = Id; metadata["name"] = Settings.Name;
        metadata["description"] = Settings.Description; metadata["world"] = "world.json";
        if (fileName != "world.json")
        {
            if (metadata["worlds"] is not JsonObject worlds) metadata["worlds"] = worlds = new JsonObject();
            worlds[MapId] = fileName;
        }
        var worldPath = $"scenarios/{Id}/{fileName}";
        var manifestPath = $"scenarios/{Id}/scenario.json";
        var writes = new Dictionary<string, string> { [worldPath] = world };
        var expected = new Dictionary<string, string> { [worldPath] = _savedWorld, [manifestPath] = HasSavedVersion ? _savedManifest : null };
        // Existing inline scenarios keep their layout. A detached new copy never writes
        // to the source package even when the author supplied external history.
        var disk = metadata.DeepClone().AsObject();
        var nextHistory = UsesHistoryFiles
            ? ScenarioStartingHistory.Stage(Id, disk, _savedHistory, writes, expected, detached: !HasSavedVersion) : null;
        if (_savedManifest is not null)
        {
            var before = ScenarioJsonFields.Object(_savedManifest);
            if (!disk.ContainsKey("neutral_start") && before.ContainsKey("neutral_start"))
                disk["neutral_start"] = false;
            if (!HasSavedVersion && before.ContainsKey("worlds")) disk["worlds"] = new JsonObject();
            // The raw editor can remove a whole inline list. The lexical patch
            // needs an explicit empty array so it does not restore the old list.
            if (!UsesHistoryFiles)
                foreach (var key in RelationKinds.Select(ListOf))
                    if (before.ContainsKey(key) && !disk.ContainsKey(key)) disk[key] = new JsonArray();
        }
        var manifest = _savedManifest is null ? disk.ToJsonString(new JsonSerializerOptions { WriteIndented = true })
            : ScenarioJsonFields.Set(_savedManifest, disk);
        ContentWorkbench.Validate($"scenarios/{Id}/scenario.json", manifest);
        ContentWorkbench.EnsureMod(modRoot);
        writes[manifestPath] = manifest;
        ContentWorkbench.WriteBatch(modRoot, writes, expected);
        _savedHistory = nextHistory;
        _savedWorld = world; _savedManifest = manifest; _saveRoot = Path.GetFullPath(modRoot);
        _manifest = metadata; CarriedFrom = ""; CarryReport = null; _origin = null;
        HasSavedVersion = true; _savedRevision = _revision;
        return ScenarioLibrary.SafePath(modRoot, manifestPath);
    }
}
