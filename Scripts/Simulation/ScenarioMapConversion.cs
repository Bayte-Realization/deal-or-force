#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DealOrForce.Simulation;

/// <summary>
/// A scenario's world, made on one map format, carried to another (<see cref="ProvinceCrosswalk"/>).
///
/// The political layer is read per province of the new map: each takes the owner, region, controller and
/// occupation of the old province that covers most of it. Every other place the world names - a capital,
/// where an army stands, a war's front, a region's provinces in a deal - moves to the new province where
/// the old one mostly lies. What only means something on the map it was made on is emptied and named in
/// the report: a battle under way, a route an army was walking, a landing in progress.
///
/// Countries, regions, people, money, relations, the date and the rules are not about places and stay as
/// they were. Until 2 December a scenario saved as a world file opened only on the map it was made on.
/// </summary>
public static class ScenarioMapConversion
{
    /// <summary>What a conversion did, for the log and the editor's note.</summary>
    public sealed record Report(string FromMapId, string ToMapId, int FromCount, int ToCount, int PlacesMoved,
        IReadOnlyList<string> Cleared, IReadOnlyList<string> Unknown);

    // The world's political layer, one value per province.
    private static readonly string[] PoliticalLayer = { "ProvinceOwner", "ProvinceState", "ProvinceController", "ProvinceOccupation" };

    // Whole parts of the world that are not about places: rules, settings, strings, the calendar, history,
    // relations between countries, regions' homelands (regions are the same on every map).
    private static readonly HashSet<string> NotAboutPlaces = new(StringComparer.Ordinal)
    {
        "EmbeddedMetadata", "ScenarioRules", "Settings", "FeatureDefaults", "FeatureUnlocks", "FeatureCommands",
        "FeatureScreens", "FeatureSystems", "FeatureDefines", "FeatureOverrides", "StringTable", "Calendar",
        "ScenarioMeta", "GoodIds", "BuildingIds", "ModState", "History", "Chronicle", "Chapters", "MapTimeline",
        "Relations", "Homelands", "ScenarioTerritories", "RestrictedFeatures"
    };

    // Lists of provinces whose names do not say so.
    private static readonly HashSet<string> ProvinceSets = new(StringComparer.Ordinal)
    {
        "AttackerFront", "DefenderFront", "ObjectiveSequence", "DefensiveSequence"
    };

    // Tables keyed by province.
    private static readonly HashSet<string> ProvinceKeyed = new(StringComparer.Ordinal)
    {
        "OriginalController", "UnopposedProgress"
    };

    // A walk from one province to the next: on another map it is not a walk any more. Emptied; the army plans anew.
    private static readonly HashSet<string> Routes = new(StringComparer.Ordinal)
    {
        "Route", "PlannedRoute", "PostBattleWaypoints"
    };

    // Things under way between particular provinces, emptied with a note.
    private static readonly HashSet<string> UnderWay = new(StringComparer.Ordinal)
    {
        "Battles", "SeaLifts", "CrossoverScars"
    };

    // Numbers of provinces, not provinces: a war's tally of land taken. Left as they are.
    private static readonly HashSet<string> Counts = new(StringComparer.Ordinal)
    {
        "AnnexedProvinces", "ProvinceCount"
    };

    private static bool IsProvinceScalar(string name) =>
        name.EndsWith("ProvinceId", StringComparison.Ordinal) ||
        name is "Province" or "FromProvince" or "ToProvince" or nameof(Army.RedeployTarget);

    private static bool IsProvinceList(string name) =>
        name.EndsWith("Provinces", StringComparison.Ordinal) || ProvinceSets.Contains(name);

    /// <summary>
    /// The province count a world file was made for, and the map it names. A world names both near its top and
    /// is tens of megabytes, so only its head is read; the whole of it only when the head does not say.
    /// </summary>
    public static (int ProvinceCount, string MapId) ReadMap(string worldJson)
    {
        var headChars = Math.Min(worldJson.Length, HeadBytes);
        var head = System.Text.Encoding.UTF8.GetBytes(worldJson.AsSpan(0, headChars).ToArray());
        if (ReadHead(head, final: headChars == worldJson.Length) is { } quick) return quick;
        using var document = JsonDocument.Parse(worldJson, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        var root = document.RootElement;
        var count = root.TryGetProperty("ProvinceCount", out var c) && c.TryGetInt32(out var n) ? n : 0;
        var named = root.TryGetProperty("MapId", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : "";
        return (count, Resolve(named, count));
    }

    /// <summary><see cref="ReadMap"/> for a file on disk, reading its head only.</summary>
    public static (int ProvinceCount, string MapId) ReadMapOfFile(string path)
    {
        var head = new byte[HeadBytes];
        int length;
        using (var stream = File.OpenRead(path)) length = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        return ReadHead(head.AsSpan(0, length), final: length < head.Length) ?? ReadMap(File.ReadAllText(path));
    }

    private const int HeadBytes = 256 * 1024;

    private static string Resolve(string? named, int count) =>
        MapCatalog.MapIdForProvinceCount(MapCatalog.ResolveSaveMapId(named ?? "", count), count);

    // The two top-level values, read token by token from the head; null when the head does not hold the count.
    private static (int, string)? ReadHead(ReadOnlySpan<byte> head, bool final)
    {
        if (head.Length >= 3 && head[0] == 0xEF && head[1] == 0xBB && head[2] == 0xBF) head = head[3..];
        var reader = new Utf8JsonReader(head, final,
            new JsonReaderState(new JsonReaderOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }));
        int? count = null;
        string? named = null;
        try
        {
            while (reader.Read())
            {
                if (reader.CurrentDepth != 1 || reader.TokenType != JsonTokenType.PropertyName) continue;
                if (reader.ValueTextEquals("ProvinceCount") && reader.Read() && reader.TryGetInt32(out var n)) count = n;
                else if (reader.ValueTextEquals("MapId") && reader.Read() && reader.TokenType == JsonTokenType.String) named = reader.GetString();
                else if (!reader.TrySkip()) break;
                if (count is not null && named is not null) break;
            }
        }
        catch (JsonException) { }
        // An author's MapId can follow a large political layer outside this prefix.
        if (named is null && !final) return null;
        return count is null ? null : (count.Value, Resolve(named, count.Value));
    }

    /// <summary>Carry a world file to the map at the far end of <paramref name="walk"/>.</summary>
    public static string Convert(string worldJson, ProvinceCrosswalk walk, out Report report)
    {
        var world = JsonNode.Parse(worldJson, documentOptions: GameDataLoader.ForgivingJson) as JsonObject
            ?? throw new InvalidDataException("A scenario's world is a JSON object.");
        var count = world["ProvinceCount"]?.GetValue<int>() ?? 0;
        if (count != walk.FromCount)
            throw new InvalidDataException(Loc.Format("This world has {0} provinces; the map it is carried from has {1}.", count, walk.FromCount));
        CarryPoliticalLayer(world, walk);
        RebuildTerritories(world);
        var places = new PlaceConversion(walk);
        places.Apply(world);
        report = places.Result();
        return world.ToJsonString();
    }

    private static void CarryPoliticalLayer(JsonObject world, ProvinceCrosswalk walk)
    {
        foreach (var key in PoliticalLayer)
        {
            if (world[key] is not JsonArray old || old.Count != walk.FromCount + 1)
                throw new InvalidDataException("Scenario requires a complete political layer for the current map.");
            var fresh = new JsonArray();
            fresh.Add(0);
            for (var target = 1; target <= walk.ToCount; target++)
            {
                var source = walk.FromSource(target);
                var value = source > 0 && source < old.Count ? old[source] : null;
                fresh.Add(value?.DeepClone() ?? JsonValue.Create(0));
            }
            world[key] = fresh;
        }
        world["ProvinceCount"] = walk.ToCount;
        world["MapId"] = walk.ToMapId;
    }

    private static Dictionary<int, List<int>> GroupOwners(JsonArray owners)
    {
        var byOwner = new Dictionary<int, List<int>>();
        for (var p = 1; p < owners.Count; p++)
        {
            var owner = owners[p]?.GetValue<int>() ?? 0;
            if (owner == 0) continue;
            if (!byOwner.TryGetValue(owner, out var list)) byOwner[owner] = list = new List<int>();
            list.Add(p);
        }

        return byOwner;
    }

    private static void RebuildTerritories(JsonObject world)
    {
        var byOwner = GroupOwners(world["ProvinceOwner"]!.AsArray());
        var territories = new JsonObject();
        world["ScenarioTerritories"] = territories;
        if (world["Nations"] is not JsonArray nations) return;
        foreach (var nation in nations.OfType<JsonObject>())
        {
            var tag = nation["Tag"]?.GetValue<string>() ?? "";
            var index = nation["MapIndex"]?.GetValue<int>() ?? 0;
            if (tag.Length == 0) continue;
            var provinces = byOwner.TryGetValue(index, out var list) ? list.ToArray() : Array.Empty<int>();
            territories[tag] = JsonSerializer.SerializeToNode(provinces);
        }
    }

    // Only the scenario model defines how to move a place. A mod's own Route, Battles
    // or ProvinceId has no defined meaning here. Resolve each relevant path once per world.
    private static bool DeclaredPath(string path)
    {
        Type? type = typeof(SaveSystem.CampaignSave);
        foreach (var part in path.Split('.'))
        {
            var list = part.EndsWith("[]", StringComparison.Ordinal);
            var field = list ? part[..^2] : part;
            type = type.GetField(field)?.FieldType ?? type.GetProperty(field)?.PropertyType;
            if (list && type is not null) type = ElementType(type);
            if (type is null) return false;
        }
        return true;
    }

    private static Type? ElementType(Type type)
    {
        if (type.IsArray) return type.GetElementType();
        if (type.IsGenericType && type.GetGenericArguments() is [var item]) return item;
        return null;
    }

    private sealed class PlaceConversion(ProvinceCrosswalk walk)
    {
        private readonly SortedSet<string> _cleared = new(StringComparer.Ordinal);
        private readonly SortedSet<string> _unknown = new(StringComparer.Ordinal);
        private readonly HashSet<string> _known = new(StringComparer.Ordinal);
        private int _moved;

        public Report Result() => new(walk.FromMapId, walk.ToMapId, walk.FromCount, walk.ToCount,
            _moved, _cleared.ToArray(), _unknown.ToArray());

        public void Apply(JsonObject world)
        {
            foreach (var field in world.ToArray())
            {
                if (NotAboutPlaces.Contains(field.Key)) continue;
                if (Array.IndexOf(PoliticalLayer, field.Key) >= 0) continue;
                if (field.Key is "ProvinceCount" or "MapId") continue;
                Visit(world, field, "");
            }
        }

        private readonly record struct Field(JsonObject Parent, string Name, string Path)
        {
            public void Set(JsonNode? value) => Parent[Name] = value;
        }

        private bool Declared(Field field)
        {
            if (_known.Contains(field.Path)) return true;
            if (_unknown.Contains(field.Path)) return false;
            if (DeclaredPath(field.Path))
            {
                _known.Add(field.Path);
                return true;
            }
            _unknown.Add(field.Path);
            return false;
        }

        private void Visit(JsonObject parent, KeyValuePair<string, JsonNode?> entry, string path)
        {
            var (name, node) = entry;
            if (node is null || name.AsSpan().IndexOfAny('.', '[', ']') >= 0) return;
            var field = new Field(parent, name, path.Length == 0 ? name : path + "." + name);
            switch (node)
            {
                case JsonValue value:
                    VisitValue(field, value);
                    break;
                case JsonArray items:
                    VisitArray(field, items);
                    break;
                case JsonObject child:
                    if (ProvinceKeyed.Contains(name)) MoveTable(field, child);
                    else VisitFields(child, field.Path);
                    break;
            }
        }

        private void VisitFields(JsonObject child, string path)
        {
            foreach (var property in child.ToArray()) Visit(child, property, path);
        }

        private void NoteUnknown(Field field)
        {
            if (field.Name.Contains("Province", StringComparison.Ordinal)) _unknown.Add(field.Path);
        }

        private void VisitValue(Field field, JsonValue value)
        {
            if (Counts.Contains(field.Name)) return;
            if (!IsProvinceScalar(field.Name))
            {
                NoteUnknown(field);
                return;
            }
            if (!Declared(field)) return;
            if (!value.TryGetValue<int>(out var province) || province <= 0) return;
            field.Set(walk.ToTarget(province));
            _moved++;
        }

        private void VisitArray(Field field, JsonArray items)
        {
            if (UnderWay.Contains(field.Name) || Routes.Contains(field.Name))
            {
                if (!Declared(field)) return;
                if (items.Count > 0) _cleared.Add(field.Name);
                field.Set(new JsonArray());
                return;
            }
            if (IsProvinceList(field.Name))
            {
                MoveList(field, items);
                return;
            }
            NoteUnknown(field);
            foreach (var element in items.OfType<JsonObject>()) VisitFields(element, field.Path + "[]");
        }

        private void MoveList(Field field, JsonArray list)
        {
            if (!Declared(field)) return;
            var seen = new HashSet<int>();
            var fresh = new JsonArray();
            foreach (var item in list)
            {
                if (item is not JsonValue v || !v.TryGetValue<int>(out var province)) continue;
                var target = walk.ToTarget(province);
                if (target > 0 && seen.Add(target)) fresh.Add(target);
            }
            _moved += list.Count;
            field.Set(fresh);
        }

        private void MoveTable(Field field, JsonObject table)
        {
            if (!Declared(field)) return;
            var fresh = new JsonObject();
            foreach (var (key, item) in table)
            {
                if (!int.TryParse(key, NumberStyles.Integer, CultureInfo.InvariantCulture, out var province)) continue;
                var target = walk.ToTarget(province);
                var targetKey = target.ToString(CultureInfo.InvariantCulture);
                if (target > 0 && !fresh.ContainsKey(targetKey)) fresh[targetKey] = item?.DeepClone();
            }
            _moved += table.Count;
            field.Set(fresh);
        }
    }

    /// <summary>
    /// The world file to open on the running map: the scenario's own version for it when there is one, the
    /// file it was made with when that is for this map, and otherwise that file carried over.
    /// </summary>
    public static string ForMap(string worldJson, string targetMapId, MapProvinceGrid? running, out Report? report)
    {
        report = null;
        var (count, mapId) = ReadMap(worldJson);
        if (!NeedsConversion(mapId, count, targetMapId)) return worldJson;
        var walk = ProvinceCrosswalk.Between(mapId, targetMapId, running);
        var converted = Convert(worldJson, walk, out var made);
        report = made;
        DiagnosticLogs.Write("system",
            $"SCENARIO_MAP_CONVERTED {mapId}({made.FromCount})->{targetMapId}({made.ToCount}) places={made.PlacesMoved} " +
            $"cleared=[{string.Join(",", made.Cleared)}] unknown=[{string.Join(",", made.Unknown)}]");
        return converted;
    }

    // Custom worlds of a private size go directly to the importer.
    internal static bool NeedsConversion(string mapId, int count, string targetMapId)
    {
        if (string.IsNullOrWhiteSpace(mapId) || string.Equals(mapId, targetMapId, StringComparison.Ordinal)) return false;
        if (!MapCatalog.TryGet(mapId, out var from))
            throw new InvalidDataException(Loc.Format("This scenario was made on the map '{0}', which is not installed.", mapId));
        return from.IsPlayable && from.CompiledProvinceCount > 0 && from.CompiledProvinceCount == count;
    }
}
