using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace DealOrForce.Simulation;

internal sealed record EvolutionRule
{
    public string Id { get; init; } = "";
    public string Style { get; init; } = "";
    public string Flag { get; init; } = "";
    public string BannerPeriod { get; init; } = "inherit";
    public string NameKey { get; init; } = "";
    public string Reason { get; init; } = "institutions";
    public string Condition { get; init; } = "always";
    public string Sovereignty { get; init; } = "any";
    public int Priority { get; init; }
    public int HoldDays { get; init; }
    public int MinStates { get; init; }
    public int MinGrowth { get; init; }
    public int MinSubjects { get; init; }
    public int MinTechnologies { get; init; }
    public float MinStability { get; init; }
    public float MinPrestige { get; init; }
    public float MinLiteracy { get; init; }
    public bool Enabled { get; init; } = true;
    public bool GreatPower { get; init; }
    public string[] Governments { get; init; } = Array.Empty<string>();
    public string[] Ideologies { get; init; } = Array.Empty<string>();
    public string[] Tags { get; init; } = Array.Empty<string>();
    public string[] Eras { get; init; } = Array.Empty<string>();
    public string[] Cultures { get; init; } = Array.Empty<string>();
    public string[] Technologies { get; init; } = Array.Empty<string>();
}

/// <summary>Layers common/state_evolution by rule id. Readers share one sorted array per revision.</summary>
internal static class EvolutionCatalog
{
    private const string Folder = "state_evolution";
    private static readonly object Gate = new();
    private sealed record Snapshot(Dictionary<string, EvolutionRule> ById, EvolutionRule[] Ordered, int Revision);
    private static Snapshot _current;

    // Do not load twice when ModLoader's explicit reset is the first access.
    private static Snapshot Current
    {
        get
        {
            var snapshot = Volatile.Read(ref _current);
            if (snapshot is not null) return snapshot;
            lock (Gate) return _current ?? Reload(null);
        }
    }

    // Disabled definitions stay addressable for subsequent overlays. Consumers skip them when matching.
    internal static EvolutionRule[] Rules => Current.Ordered;
    internal static int Revision => Current.Revision;
    internal static EvolutionRule Find(string id) =>
        id is not null && Current.ById.TryGetValue(id, out var rule) ? rule : null;

    internal static void ResetCatalog(List<string> errors = null)
    {
        lock (Gate) Reload(errors);
    }

    private static Snapshot Reload(List<string> errors)
    {
        var entries = new Dictionary<string, EvolutionRule>(StringComparer.Ordinal);
        DataCatalogLoader.LoadCommon(Folder, root => Apply(root, entries, errors));
        return Publish(entries);
    }

    internal static void Merge(JsonElement root, List<string> errors = null)
    {
        lock (Gate)
        {
            var entries = new Dictionary<string, EvolutionRule>(Current.ById, StringComparer.Ordinal);
            if (Apply(root, entries, errors)) Publish(entries);
        }
    }

    private static Snapshot Publish(Dictionary<string, EvolutionRule> entries)
    {
        var ordered = entries.Values.OrderByDescending(r => r.Priority).ThenBy(r => r.Id, StringComparer.Ordinal).ToArray();
        var snapshot = new Snapshot(entries, ordered, unchecked((_current?.Revision ?? 0) + 1));
        Volatile.Write(ref _current, snapshot);
        CountryNames.InvalidateDisplayNames();
        return snapshot;
    }

    private static bool Apply(JsonElement root, Dictionary<string, EvolutionRule> entries, List<string> errors)
    {
        void Report(string detail)
        {
            var message = "common/state_evolution " + detail;
            if (errors is not null) errors.Add(message);
            else GameDataLoader.RecordWarning(message);
        }

        if (root.ValueKind != JsonValueKind.Object)
        {
            Report("expected an object containing 'rules'.");
            return false;
        }
        JsonElement rules = default;
        foreach (var header in root.EnumerateObject())
        {
            if (header.Name.StartsWith("//", StringComparison.Ordinal)) continue;
            if (header.Name != "rules" || rules.ValueKind != JsonValueKind.Undefined)
            {
                Report($"unexpected or repeated key '{header.Name}', expected only 'rules'.");
                return false;
            }
            rules = header.Value;
        }
        if (rules.ValueKind != JsonValueKind.Object)
        {
            Report("'rules' must be an object keyed by rule id.");
            return false;
        }

        // If a file defines an id twice, reject both declarations, including a possible deletion.
        var declarations = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var pair in rules.EnumerateObject())
        {
            var id = pair.Name;
            if (id.StartsWith("//", StringComparison.Ordinal)) continue;
            if (string.IsNullOrWhiteSpace(id) || id.Any(char.IsWhiteSpace))
            {
                Report($"invalid rule id '{id}'.");
                continue;
            }
            if (!declarations.TryAdd(id, pair.Value))
            {
                Report($"duplicate rule '{id}'.");
                declarations[id] = default;
            }
        }
        var changed = false;
        foreach (var (id, value) in declarations)
        {
            if (value.ValueKind == JsonValueKind.Undefined) continue;
            if (value.ValueKind != JsonValueKind.Object)
            {
                Report($"rule '{id}' must be an object.");
                continue;
            }
            entries.TryGetValue(id, out var previous);
            var candidate = ReadRule(id, value, previous, Report, out var remove);
            if (remove) changed |= entries.Remove(id);
            else if (candidate is not null && candidate != previous)
            {
                entries[id] = candidate;
                changed = true;
            }
        }
        return changed;
    }

    private static EvolutionRule ReadRule(string id, JsonElement value, EvolutionRule previous, Action<string> report,
        out bool remove)
    {
        remove = false;
        bool valid = true;
        void Error(string key, string reason)
        {
            valid = false;
            report($"rule '{id}', field '{key}' {reason}.");
        }

        var fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var field in value.EnumerateObject())
        {
            if (field.Name.StartsWith("//", StringComparison.Ordinal)) continue;
            if (!fields.TryAdd(field.Name, field.Value)) Error(field.Name, "occurs more than once");
        }
        foreach (var key in new[] { "remove", "removed", "disabled" })
        {
            if (!fields.Remove(key, out var deletion)) continue;
            if (deletion.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                Error(key, "must be boolean");
            else if (GameDataLoader.IsRemoved(value, $"common/state_evolution/{id}"))
            {
                if (fields.Count > 0) Error(key, "cannot delete and edit the same rule");
                remove = valid;
                return null;
            }
            break;
        }

        string Text(string key, string fallback)
        {
            if (!fields.Remove(key, out var field)) return fallback;
            if (field.ValueKind == JsonValueKind.String) return field.GetString().Trim();
            Error(key, "must be a string");
            return fallback;
        }
        int Integer(string key, int fallback, int minimum = 0)
        {
            if (!fields.Remove(key, out var field)) return fallback;
            if (field.ValueKind == JsonValueKind.Number && field.TryGetInt32(out var n) && n >= minimum) return n;
            Error(key, minimum == 0 ? "must be a nonnegative integer" : "must be a 32-bit integer");
            return fallback;
        }
        float Number(string key, float fallback, float maximum = 1f)
        {
            if (!fields.Remove(key, out var field)) return fallback;
            if (field.ValueKind == JsonValueKind.Number && field.TryGetDouble(out var n) && n >= 0 && n <= maximum)
                return (float)n;
            Error(key, $"must be a finite number in [0, {maximum}]");
            return fallback;
        }
        bool Toggle(string key, bool fallback)
        {
            if (!fields.Remove(key, out var field)) return fallback;
            if (field.ValueKind is JsonValueKind.True or JsonValueKind.False) return field.GetBoolean();
            Error(key, "must be boolean");
            return fallback;
        }
        string[] Filter(string key, string[] fallback)
        {
            if (!fields.Remove(key, out var field)) return fallback;
            if (field.ValueKind != JsonValueKind.Array)
            {
                Error(key, "must be an array of ids");
                return fallback;
            }
            if (field.GetArrayLength() == 0) return Array.Empty<string>();
            var ids = new string[field.GetArrayLength()];
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var i = 0;
            foreach (var item in field.EnumerateArray())
            {
                var text = item.ValueKind == JsonValueKind.String ? item.GetString().Trim() : "";
                if (key == "tags") text = text.ToUpperInvariant();
                if (text.Length == 0) Error($"{key}[{i}]", "must be a nonempty string");
                else if (key == "tags" && !NewCountries.IsTag(text)) Error($"{key}[{i}]", "must be a country tag");
                else if (!seen.Add(text)) Error(key, $"contains the duplicate id '{text}'");
                ids[i++] = text;
            }
            return ids;
        }

        var basis = previous ?? new EvolutionRule { Id = id };
        var rule = basis with
        {
            Style = Text("style", basis.Style),
            Flag = Text("flag", basis.Flag),
            BannerPeriod = Text("banner_period", basis.BannerPeriod),
            NameKey = Text("name_key", basis.NameKey),
            Reason = Text("reason", basis.Reason),
            Condition = Text("condition", basis.Condition),
            Sovereignty = Text("sovereignty", basis.Sovereignty),
            Priority = Integer("priority", basis.Priority, int.MinValue),
            HoldDays = Integer("hold_days", basis.HoldDays),
            MinStates = Integer("min_states", basis.MinStates),
            MinGrowth = Integer("min_growth", basis.MinGrowth),
            MinSubjects = Integer("min_subjects", basis.MinSubjects),
            MinTechnologies = Integer("min_technologies", basis.MinTechnologies),
            MinStability = Number("min_stability", basis.MinStability),
            MinPrestige = Number("min_prestige", basis.MinPrestige, PrestigeSystem.MaxPrestige),
            MinLiteracy = Number("min_literacy", basis.MinLiteracy),
            Enabled = Toggle("enabled", basis.Enabled),
            GreatPower = Toggle("great_power", basis.GreatPower),
            Governments = Filter("governments", basis.Governments),
            Ideologies = Filter("ideologies", basis.Ideologies),
            Tags = Filter("tags", basis.Tags),
            Eras = Filter("eras", basis.Eras),
            Cultures = Filter("cultures", basis.Cultures),
            Technologies = Filter("technologies", basis.Technologies)
        };
        foreach (var key in fields.Keys) Error(key, "is unknown");
        if (rule.Style.Length == 0 || rule.Style.Any(c => c is not (>= 'a' and <= 'z' or >= '0' and <= '9' or '_')))
            Error("style", "must be a nonempty id using a-z, digits or underscores");
        if (rule.BannerPeriod is not ("inherit" or "current" or "founding"))
            Error("banner_period", "must be inherit, current or founding");
        if (rule.Flag.Length != 0 && !FlagDesignCatalog.IsValidId(rule.Flag))
            Error("flag", "must be a sprite id starting with flag_");
        if (rule.Reason is not ("power" or "government" or "sovereignty" or "institutions" or "opening"))
            Error("reason", $"has unknown value '{rule.Reason}'");
        if (rule.Condition is not ("always" or "changed_government" or "changed_ideology" or "gained_independence" or
            "lost_independence" or "new_era" or "expansion" or "new_institutions"))
            Error("condition", $"has unknown value '{rule.Condition}'");
        if (rule.Sovereignty is not ("any" or "subject" or "independent"))
            Error("sovereignty", $"must be 'any', 'subject' or 'independent', got '{rule.Sovereignty}'");
        return valid ? rule : null;
    }
}
