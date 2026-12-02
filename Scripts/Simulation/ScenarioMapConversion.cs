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
        name.EndsWith("ProvinceId", StringComparison.Ordinal) || name is "Province" or "FromProvince" or "ToProvince";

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
        var cleared = new SortedSet<string>(StringComparer.Ordinal);
        var unknown = new SortedSet<string>(StringComparer.Ordinal);
        var moved = 0;

        foreach (var key in PoliticalLayer)
        {
            if (world[key] is not JsonArray old || old.Count != count + 1)
                throw new InvalidDataException("Scenario requires a complete political layer for the current map.");
            var fresh = new JsonArray();
            fresh.Add(JsonValue.Create(key == "ProvinceOccupation" ? 0f : 0));
            for (var target = 1; target <= walk.ToCount; target++)
            {
                var source = walk.FromSource(target);
                var value = source > 0 && source < old.Count ? old[source] : null;
                fresh.Add(value?.DeepClone() ?? JsonValue.Create(key == "ProvinceOccupation" ? 0f : 0));
            }
            world[key] = fresh;
        }
        world["ProvinceCount"] = walk.ToCount;
        world["MapId"] = walk.ToMapId;

        // The scenario's territories follow the new owners.
        var owners = world["ProvinceOwner"]!.AsArray();
        var byOwner = new Dictionary<int, List<int>>();
        for (var p = 1; p < owners.Count; p++)
        {
            var owner = owners[p]?.GetValue<int>() ?? 0;
            if (owner == 0) continue;
            if (!byOwner.TryGetValue(owner, out var list)) byOwner[owner] = list = new List<int>();
            list.Add(p);
        }
        var territories = new JsonObject();
        if (world["Nations"] is JsonArray nations)
            foreach (var nation in nations.OfType<JsonObject>())
            {
                var tag = nation["Tag"]?.GetValue<string>() ?? "";
                var index = nation["MapIndex"]?.GetValue<int>() ?? 0;
                if (tag.Length > 0) territories[tag] = JsonSerializer.SerializeToNode(byOwner.GetValueOrDefault(index, new List<int>()).ToArray());
            }
        world["ScenarioTerritories"] = territories;

        foreach (var (name, node) in world.ToArray())
        {
            if (NotAboutPlaces.Contains(name) || Array.IndexOf(PoliticalLayer, name) >= 0 || name is "ProvinceCount" or "MapId") continue;
            Visit(world, name, node, walk, ref moved, cleared, unknown, "");
        }

        report = new Report(walk.FromMapId, walk.ToMapId, walk.FromCount, walk.ToCount, moved, cleared.ToArray(), unknown.ToArray());
        return world.ToJsonString();
    }

    private static void Visit(JsonObject parent, string name, JsonNode? node, ProvinceCrosswalk walk, ref int moved,
        SortedSet<string> cleared, SortedSet<string> unknown, string path)
    {
        if (node is null) return;
        var where = path.Length == 0 ? name : path + "." + name;
        if (Counts.Contains(name) && node is JsonValue) return;
        if (UnderWay.Contains(name) && node is JsonArray underWay)
        {
            if (underWay.Count > 0) cleared.Add(name);
            parent[name] = new JsonArray();
            return;
        }
        if (Routes.Contains(name) && node is JsonArray route)
        {
            if (route.Count > 0) cleared.Add(name);
            parent[name] = new JsonArray();
            return;
        }
        if (node is JsonValue value && IsProvinceScalar(name))
        {
            if (value.TryGetValue<int>(out var province) && province > 0)
            {
                parent[name] = walk.ToTarget(province);
                moved++;
            }
            return;
        }
        if (node is JsonArray list && IsProvinceList(name))
        {
            var seen = new HashSet<int>();
            var fresh = new JsonArray();
            foreach (var item in list)
            {
                if (item is not JsonValue v || !v.TryGetValue<int>(out var province)) continue;
                var target = province > 0 ? walk.ToTarget(province) : 0;
                if (target > 0 && seen.Add(target)) fresh.Add(target);
            }
            moved += list.Count;
            parent[name] = fresh;
            return;
        }
        if (node is JsonObject table && ProvinceKeyed.Contains(name))
        {
            var fresh = new JsonObject();
            foreach (var (key, item) in table)
            {
                if (!int.TryParse(key, NumberStyles.Integer, CultureInfo.InvariantCulture, out var province)) continue;
                var target = province > 0 ? walk.ToTarget(province) : 0;
                var targetKey = target.ToString(CultureInfo.InvariantCulture);
                if (target > 0 && !fresh.ContainsKey(targetKey)) fresh[targetKey] = item?.DeepClone();
            }
            moved += table.Count;
            parent[name] = fresh;
            return;
        }
        if (name.Contains("Province", StringComparison.Ordinal) && node is JsonValue or JsonArray) unknown.Add(where);
        switch (node)
        {
            case JsonObject child:
                foreach (var (childName, childNode) in child.ToArray())
                    Visit(child, childName, childNode, walk, ref moved, cleared, unknown, where);
                break;
            case JsonArray items:
                foreach (var item in items)
                    if (item is JsonObject element)
                        foreach (var (childName, childNode) in element.ToArray())
                            Visit(element, childName, childNode, walk, ref moved, cleared, unknown, where + "[]");
                break;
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
        // Carried only when another installed map cut this world. A world of its own size (a made-up continent of
        // three provinces, a test's one-province world) opens as it is, and the importer judges it as before.
        if (string.IsNullOrWhiteSpace(mapId) || string.Equals(mapId, targetMapId, StringComparison.Ordinal)) return worldJson;
        if (!MapCatalog.TryGet(mapId, out var from))
            throw new InvalidDataException(Loc.Format("This scenario was made on the map '{0}', which is not installed.", mapId));
        if (!from.IsPlayable || from.CompiledProvinceCount <= 0 || from.CompiledProvinceCount != count) return worldJson;
        var walk = ProvinceCrosswalk.Between(mapId, targetMapId, running);
        var converted = Convert(worldJson, walk, out var made);
        report = made;
        DiagnosticLogs.Write("system",
            $"SCENARIO_MAP_CONVERTED {mapId}({made.FromCount})->{targetMapId}({made.ToCount}) places={made.PlacesMoved} " +
            $"cleared=[{string.Join(",", made.Cleared)}] unknown=[{string.Join(",", made.Unknown)}]");
        return converted;
    }
}
