#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DealOrForce.Simulation;

/// <summary>
/// One file of events in a mod, as the event editor edits it: <c>events/&lt;name&gt;.json</c>, an object of event
/// id → event. Every field the editor does not show (a date, a war declaration, a chronicle kind) is kept as it
/// was, and so is the order of the events. Each change is one undo step; saving writes the file through
/// <see cref="ContentWorkbench.WriteBatch"/>, which keeps a backup and refuses a file changed on disk since it was read.
/// </summary>
public sealed class EventFileDocument
{
    private JsonObject _root;
    private readonly List<string> _undo = new(), _redo = new();
    private string _savedText;

    /// <summary>Where the file goes in the mod: <c>events/90_my_story.json</c>.</summary>
    public string RelativePath { get; }
    /// <summary>The file as it was on disk when opened or last saved; null for a file not written yet.</summary>
    public string? DiskText { get; private set; }
    public bool Dirty => Text != _savedText;
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private EventFileDocument(string relativePath, JsonObject root, string? diskText)
    {
        RelativePath = relativePath;
        _root = root;
        DiskText = diskText;
        _savedText = diskText is null ? "" : Text;
    }

    /// <summary>The file as it will be written.</summary>
    public string Text => _root.ToJsonString(Indented) + "\n";

    public IReadOnlyList<string> EventIds => _root.Select(pair => pair.Key).Where(id => !id.StartsWith("//", StringComparison.Ordinal)).ToList();

    /// <summary>A new, empty file for <c>events/&lt;name&gt;.json</c>.</summary>
    public static EventFileDocument Create(string name) => new(PathFor(name), new JsonObject(), null);

    /// <summary>A file of the mod, or a copy of another file (the base game's, another mod's) to become one of the mod's.</summary>
    public static EventFileDocument Open(string sourcePath, string relativePath, bool isTheModsOwn)
    {
        var text = File.ReadAllText(sourcePath);
        var root = JsonNode.Parse(text, documentOptions: GameDataLoader.ForgivingJson) as JsonObject
            ?? throw new InvalidDataException("An event file is a JSON object of event id → event.");
        var document = new EventFileDocument(relativePath, root, isTheModsOwn ? text : null);
        if (!isTheModsOwn) document._savedText = "";
        return document;
    }

    /// <summary><c>events/&lt;name&gt;.json</c> for a name typed by a person: letters, digits and underscores.</summary>
    public static string PathFor(string name)
    {
        var clean = new string((name ?? "").Trim().ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) || c == '_' ? c : '_').ToArray()).Trim('_');
        if (clean.Length == 0) clean = "my_events";
        if (clean.EndsWith(".json", StringComparison.Ordinal)) clean = clean[..^5];
        return $"events/{clean}.json";
    }

    public JsonObject? Event(string id) => _root[id] as JsonObject;

    /// <summary>Change the file through one function; the change is one undo step, and nothing if it changed nothing.</summary>
    public void Change(Action<JsonObject> change)
    {
        var before = Text;
        var working = _root.DeepClone().AsObject();
        change(working);
        var after = working.ToJsonString(Indented) + "\n";
        if (after == before) return;
        _undo.Add(before);
        if (_undo.Count > 100) _undo.RemoveAt(0);
        _redo.Clear();
        _root = working;
    }

    public void Undo()
    {
        if (!CanUndo) return;
        _redo.Add(Text);
        _root = JsonNode.Parse(_undo[^1])!.AsObject();
        _undo.RemoveAt(_undo.Count - 1);
    }

    public void Redo()
    {
        if (!CanRedo) return;
        _undo.Add(Text);
        _root = JsonNode.Parse(_redo[^1])!.AsObject();
        _redo.RemoveAt(_redo.Count - 1);
    }

    /// <summary>An id not used in this file yet: <c>my_event</c>, <c>my_event_2</c>…</summary>
    public string FreeId(string wanted)
    {
        var stem = new string((wanted ?? "").Trim().ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) || c == '_' ? c : '_').ToArray()).Trim('_');
        if (stem.Length == 0) stem = "event";
        var id = stem;
        for (var n = 2; _root.ContainsKey(id); n++) id = $"{stem}_{n}";
        return id;
    }

    /// <summary>A new event with one answer, ready to be filled in; returns its id.</summary>
    public string AddEvent(string title)
    {
        var id = FreeId(title);
        Change(root => root[id] = new JsonObject
        {
            ["title"] = string.IsNullOrWhiteSpace(title) ? Loc.Get("New event") : title.Trim(),
            ["description"] = "",
            ["weight"] = 1.0,
            ["options"] = new JsonArray(new JsonObject { ["title"] = Loc.Get("Very well"), ["effects"] = new JsonObject() })
        });
        return id;
    }

    public string DuplicateEvent(string id)
    {
        if (Event(id) is not { } source) return id;
        var copy = FreeId(id + "_copy");
        Change(root =>
        {
            var ordered = new JsonObject();
            foreach (var (key, value) in root.ToList())
            {
                root.Remove(key);
                ordered[key] = value;
                if (key == id) ordered[copy] = source.DeepClone();
            }
            foreach (var (key, value) in ordered.ToList()) { ordered.Remove(key); root[key] = value; }
        });
        return copy;
    }

    /// <summary>Remove an event. Answers that led to it are left pointing nowhere; <see cref="Problems"/> names them.</summary>
    public void DeleteEvent(string id) => Change(root => root.Remove(id));

    /// <summary>Give an event a new id, and every answer in this file that leads to it the new id too.</summary>
    public void RenameEvent(string id, string newId)
    {
        newId = (newId ?? "").Trim();
        if (newId.Length == 0 || newId == id || Event(id) is null) return;
        if (_root.ContainsKey(newId)) throw new InvalidDataException(Loc.Format("This file already has an event '{0}'.", newId));
        if (newId.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_'))
            throw new InvalidDataException(Loc.Get("An event id is letters, digits and underscores."));
        Change(root =>
        {
            var ordered = root.ToList();
            foreach (var (key, _) in ordered) root.Remove(key);
            foreach (var (key, value) in ordered) root[key == id ? newId : key] = value;
            foreach (var (_, value) in root)
                if (value is JsonObject ev && ev["options"] is JsonArray options)
                    foreach (var option in options.OfType<JsonObject>())
                        if (option["next"] is JsonValue next && next.TryGetValue<string>(out var target) && target == id) option["next"] = newId;
        });
    }

    /// <summary>One arrow of the chain graph: answer <see cref="Option"/> of <see cref="From"/> leads to <see cref="To"/>.</summary>
    public readonly record struct Link(string From, int Option, string OptionTitle, string To, int Days);

    public IReadOnlyList<Link> Links()
    {
        var links = new List<Link>();
        foreach (var id in EventIds)
            if (Event(id)?["options"] is JsonArray options)
                for (var i = 0; i < options.Count; i++)
                    if (options[i] is JsonObject option && option["next"] is JsonValue next && next.TryGetValue<string>(out var to) && to.Length > 0)
                        links.Add(new Link(id, i, Str(option, "title"), to,
                            option["next_days"] is JsonValue d && d.TryGetValue<int>(out var days) ? days : 0));
        return links;
    }

    private static string Str(JsonObject node, string key) => node[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    /// <summary>
    /// What the game would say about this file, then what only a chain can get wrong: an answer leading to an event
    /// neither this file nor the loaded game has, and a loop of answers that come the same day.
    /// </summary>
    public IReadOnlyList<string> Problems(IEnumerable<string>? otherEventIds = null)
    {
        var problems = new List<string>();
        try { EventCatalog.Read(Text, problems); }
        catch (JsonException e) { problems.Add(e.Message); }
        var known = new HashSet<string>(EventIds, StringComparer.OrdinalIgnoreCase);
        foreach (var other in otherEventIds ?? EventCatalog.All.Select(d => d.Id)) known.Add(other);
        var links = Links();
        foreach (var link in links.Where(l => !known.Contains(l.To)))
            problems.Add(Loc.Format("Event '{0}': answer {1} leads to '{2}', which no file has.", link.From, link.Option + 1, link.To));
        // A loop with no days in it would ask the same question again the moment it was answered.
        var sameDay = links.Where(l => l.Days == 0).GroupBy(l => l.From).ToDictionary(g => g.Key, g => g.Select(l => l.To).ToList());
        foreach (var start in sameDay.Keys)
        {
            var seen = new HashSet<string>();
            var stack = new Stack<string>(sameDay[start]);
            while (stack.Count > 0)
            {
                var at = stack.Pop();
                if (at == start) { problems.Add(Loc.Format("Event '{0}' comes back to itself the same day. Give one answer on the way some days.", start)); break; }
                if (!seen.Add(at) || !sameDay.TryGetValue(at, out var onward)) continue;
                foreach (var next in onward) stack.Push(next);
            }
        }
        return problems;
    }

    /// <summary>Write the file into the mod. Returns the path written.</summary>
    public string Save(string modRoot)
    {
        var text = Text;
        ContentWorkbench.Validate(RelativePath, text);
        var problems = new List<string>();
        EventCatalog.Read(text, problems);
        if (problems.Count > 0) throw new InvalidDataException(string.Join("\n", problems));
        ContentWorkbench.EnsureMod(modRoot);
        var path = ScenarioLibrary.SafePath(modRoot, RelativePath);
        var onDisk = File.Exists(path) ? File.ReadAllText(path) : null;
        // The file this editor opened, or none if it opened a copy: a different one on disk was written by someone else.
        var expected = new Dictionary<string, string> { [RelativePath] = DiskText! };
        if (DiskText is null && onDisk is not null)
            throw new InvalidDataException(Loc.Format("Your mod already has {0}. Open it from the list instead of writing over it.", RelativePath));
        ContentWorkbench.WriteBatch(modRoot, new Dictionary<string, string> { [RelativePath] = text }, expected);
        DiskText = text;
        _savedText = text;
        return path;
    }
}
