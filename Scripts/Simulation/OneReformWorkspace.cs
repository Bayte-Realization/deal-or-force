using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DealOrForce.Simulation;

/// <summary>Creates a separate disabled package. The caller supplies the launcher snapshot, never a live campaign.</summary>
internal sealed class OneReformWorkspace
{
    private readonly string _parent;
    private readonly HashSet<string> _reserved;
    private readonly IReadOnlyList<(string Id, string Root)> _packages;

    internal OneReformWorkspace(string parent, IEnumerable<string> reserved, IReadOnlyList<(string Id, string Root)> packages)
    {
        if (string.IsNullOrWhiteSpace(parent)) throw new OneReformProblem(Loc.Get("studio.reform.write_error"));
        _parent = Path.GetFullPath(parent);
        _reserved = reserved.ToHashSet(StringComparer.OrdinalIgnoreCase);
        _packages = packages;
    }

    private string Target(string id) => ScenarioLibrary.SafePath(_parent, id);

    internal IReadOnlyDictionary<string, string> Check(OneReformDraft draft)
    {
        var documents = draft.Files();
        CheckEvent(draft, documents[draft.EventFile]);
        var sources = OneReformSources.Find(draft.Id, _packages);
        if (sources.Count > 0)
            throw new OneReformProblem(Loc.Format("studio.reform.conflict_fmt", draft.Id,
                string.Join(" → ", sources.Select(row => row.Display))));
        if (EventCatalog.Find(draft.Id) is not null)
            throw new OneReformProblem(Loc.Format("studio.reform.active_fmt", draft.Id));
        var target = Target(draft.Id);
        ContentWorkbench.RejectLinks(target);
        // A removed package can still have an explicit ON switch in the
        // profile, which would take precedence over a fresh disabled manifest.
        if (_reserved.Contains(draft.Id) || File.Exists(target) || Directory.Exists(target))
            throw new OneReformProblem(Loc.Format("studio.reform.taken_fmt", draft.Id));
        foreach (var (relative, text) in documents) ContentWorkbench.Validate(relative, text);
        return documents;
    }

    internal string Create(OneReformDraft draft)
    {
        var files = Check(draft);
        var target = Target(draft.Id);
        var stage = Target(".reform-" + Guid.NewGuid().ToString("N"));
        ContentWorkbench.RejectLinks(stage);
        Directory.CreateDirectory(stage);
        try
        {
            var empty = files.Keys.ToDictionary(relative => relative, _ => (string)null);
            ContentWorkbench.WriteBatch(stage, files, empty);
            File.WriteAllText(Path.Combine(stage, "manifest.json"), draft.Manifest());
            ContentWorkbench.RejectLinks(target);
            Directory.Move(stage, target); // Atomic publication, fails if another writer took the id.
            return target;
        }
        finally
        {
            if (Directory.Exists(stage)) DiscardStage(stage, files.Keys);
        }
    }

    private static void DiscardStage(string stage, IEnumerable<string> files)
    {
        // Never sweep a package tree, even if somebody put a file in our
        // temporary directory. Only touch the four names we just produced.
        foreach (var name in files.Append("manifest.json"))
        {
            var file = ScenarioLibrary.SafePath(stage, name);
            ContentWorkbench.RejectLinks(file);
            if (File.Exists(file)) File.Delete(file);
        }
        foreach (var relative in new[] { "localization/english", "localization/russian", "localization", "events", "" })
        {
            var directory = Path.Combine(stage, relative);
            if (Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any()) Directory.Delete(directory);
        }
    }

    internal void CheckSaved(OneReformDraft draft)
    {
        draft.CheckFields();
        var path = ScenarioLibrary.SafePath(Target(draft.Id), draft.EventFile);
        ContentWorkbench.RejectLinks(path);
        CheckEvent(draft, File.ReadAllText(path));
    }

    private static void CheckEvent(OneReformDraft draft, string json)
    {
        var file = draft.EventFile;
        var errors = new List<string>();
        try
        {
            var events = EventCatalog.Read(json, errors);
            var row = events.SingleOrDefault(e => e.Id == draft.Id);
            if (row is null || errors.Count > 0 || !row.Historical || row.Options.Length != 2)
                throw new OneReformProblem(Loc.Format("studio.reform.invalid_fmt", file, 1));
            foreach (var choice in row.Options)
                if (choice.Next.Length > 0 && !events.Any(e => e.Id.Equals(choice.Next, StringComparison.OrdinalIgnoreCase))
                    && EventCatalog.Find(choice.Next) is null)
                    throw ReferenceError(file, json, "next", choice.Next);
            CheckCountry(file, json, draft.Id);
        }
        catch (JsonException ex)
        {
            throw new OneReformProblem(Loc.Format("studio.reform.invalid_fmt", file, (ex.LineNumber ?? 0) + 1));
        }
    }

    private static void CheckCountry(string file, string json, string id)
    {
        using var root = JsonDocument.Parse(json, GameDataLoader.ForgivingJson);
        var body = root.RootElement.GetProperty(id);
        if (!body.TryGetProperty("trigger", out var trigger) || !trigger.TryGetProperty("tags", out var tags) ||
            tags.ValueKind != JsonValueKind.Array || tags.GetArrayLength() == 0)
            throw new OneReformProblem(Loc.Format("studio.reform.invalid_fmt", file, OneReformSources.Line(json, id)));
        var countries = ScenarioHistoryDraft.MapRoster().Select(row => row.Tag).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var tag in tags.EnumerateArray())
            if (tag.ValueKind != JsonValueKind.String || !countries.Contains(tag.GetString()))
                throw ReferenceError(file, json, "tags", tag.ToString());
    }

    private static OneReformProblem ReferenceError(string file, string json, string field, string id) =>
        new(Loc.Format("studio.reform.reference_fmt", file, OneReformSources.Line(json, id, field), field, id));
}
