using System;
using System.Collections.Generic;
using System.Text.Json;

namespace DealOrForce.Simulation;

/// <summary>
/// One template of common/parties (docs/PARTIES_AND_INFLUENCE_DESIGN_RU.md, I.5): a party a country
/// may found for an ideology and, optionally, a form of government, in some countries, when its
/// trigger holds. <see cref="Real"/> marks a real party: it names parties only with the campaign
/// option <c>real_party_names</c>.
/// </summary>
public sealed class PartyTemplate
{
    public string Id = "";
    public string Ideology = "";
    /// <summary>The platform the template fits; "" for any.</summary>
    public string Government = "";
    /// <summary>The country tags it is for; empty for any.</summary>
    public List<string> Countries = new();
    /// <summary>Keys of translation; the first no party of the country bears is taken.</summary>
    public List<string> Names = new();
    public ScriptedTrigger Trigger;
    /// <summary>The promises a coalition partner of this party asks for (step 6).</summary>
    public List<string> Promises = new();
    public bool Real;
}

/// <summary>
/// The names of parties (common/parties): <c>"patterns"</c> - keys of translation by
/// "ideology|form", "ideology", "*|form" and "*" - and templates by id. A mod's new ideology or form
/// of government needs neither: a party of it takes a name from "*". Russian names begin with the
/// noun ("Союз…", "Партия…", "Фронт…") and keep within 28 letters so a row fits 600 px.
/// </summary>
public static class PartyCatalog
{
    private static readonly Dictionary<string, List<string>> Patterns = new(StringComparer.OrdinalIgnoreCase);
    private static readonly List<PartyTemplate> TemplateList = new();
    private static readonly List<string> NoNames = new();

    /// <summary>The name a party takes when the data offers none at all.</summary>
    public const string FallbackName = "party_name.peoples_party";

    /// <summary>The templates, the most particular first: those for given countries, then for a given form, then by id.</summary>
    public static IReadOnlyList<PartyTemplate> Templates => TemplateList;

    /// <summary>The pattern keys and their names, for the tests and the bench.</summary>
    public static IReadOnlyDictionary<string, List<string>> AllPatterns => Patterns;

    /// <summary>The names under one pattern key; empty when there are none. No allocation.</summary>
    public static IReadOnlyList<string> Pattern(string key) =>
        key is not null && Patterns.TryGetValue(key, out var names) ? names : NoNames;

    static PartyCatalog() => ResetCatalog();

    public static void ResetCatalog(List<string> errors = null)
    {
        Patterns.Clear();
        TemplateList.Clear();
        DataCatalogLoader.LoadCommon("parties", root => Merge(root, errors));
        Sort();
    }

    public static void Merge(string json, List<string> errors = null) =>
        DataCatalogLoader.ParseAndMerge(json, root => Merge(root, errors));

    public static void Merge(JsonElement root, List<string> errors = null)
    {
        if (root.ValueKind != JsonValueKind.Object) return;
        foreach (var entry in root.EnumerateObject())
        {
            if (entry.Name.StartsWith("//", StringComparison.Ordinal)) continue;
            if (entry.Name == "patterns")
            {
                ReadPatterns(entry.Value, errors);
                continue;
            }
            if (entry.Value.ValueKind != JsonValueKind.Object)
            {
                errors?.Add($"common/parties: `{entry.Name}` is a template, an object.");
                continue;
            }
            var id = entry.Name.Trim();
            TemplateList.RemoveAll(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase));
            if (GameDataLoader.IsRemoved(entry.Value, "common/parties:" + id)) continue;
            if (Read(id, entry.Value, errors) is { } template) TemplateList.Add(template);
        }
        Sort();
    }

    public static void Validate(JsonElement root, List<string> problems)
    {
        if (root.ValueKind != JsonValueKind.Object) return;
        foreach (var entry in root.EnumerateObject())
        {
            if (entry.Name.StartsWith("//", StringComparison.Ordinal)) continue;
            if (entry.Name == "patterns") { ReadPatterns(entry.Value, problems, into: null); continue; }
            if (entry.Value.ValueKind == JsonValueKind.Object) Read(entry.Name.Trim(), entry.Value, problems);
            else problems?.Add($"common/parties: `{entry.Name}` is a template, an object.");
        }
    }

    private static void ReadPatterns(JsonElement value, List<string> errors) => ReadPatterns(value, errors, Patterns);

    private static void ReadPatterns(JsonElement value, List<string> errors, Dictionary<string, List<string>> into)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            errors?.Add("common/parties: `patterns` is an object of \"ideology|form\" -> [names].");
            return;
        }
        foreach (var pattern in value.EnumerateObject())
        {
            if (pattern.Name.StartsWith("//", StringComparison.Ordinal)) continue;
            var key = pattern.Name.Trim();
            var names = new List<string>();
            if (pattern.Value.ValueKind != JsonValueKind.Array)
            {
                errors?.Add($"common/parties: pattern `{key}` is a list of keys of translation.");
                continue;
            }
            foreach (var name in pattern.Value.EnumerateArray())
                if (name.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(name.GetString())) names.Add(name.GetString().Trim());
                else errors?.Add($"common/parties: pattern `{key}` holds something that is not a key of translation.");
            CheckPatternKey(key, errors);
            if (into is not null) into[key] = names;
        }
    }

    /// <summary>A pattern key names a known ideology (or "*") and, after "|", a known form.</summary>
    private static void CheckPatternKey(string key, List<string> errors)
    {
        var bar = key.IndexOf('|');
        var ideology = bar < 0 ? key : key[..bar];
        var form = bar < 0 ? "" : key[(bar + 1)..];
        if (ideology != "*" && !IdeologyCatalog.Knows(ideology))
            errors?.Add($"common/parties: pattern `{key}` names an ideology the catalogue does not have.");
        if (bar >= 0 && !GovernmentCatalog.Knows(form))
            errors?.Add($"common/parties: pattern `{key}` names a form of government the catalogue does not have.");
    }

    private static PartyTemplate Read(string id, JsonElement element, List<string> errors)
    {
        var template = new PartyTemplate { Id = id };
        var scope = $"common/parties template `{id}`";
        foreach (var field in element.EnumerateObject())
        {
            if (field.Name.StartsWith("//", StringComparison.Ordinal)) continue;
            switch (field.Name.ToLowerInvariant())
            {
                case "ideology": template.Ideology = Text(field.Value); break;
                case "government": template.Government = Text(field.Value); break;
                case "countries": Strings(field.Value, template.Countries, scope, "countries", errors); break;
                case "names": Strings(field.Value, template.Names, scope, "names", errors); break;
                case "promises": Strings(field.Value, template.Promises, scope, "promises", errors); break;
                case "trigger": template.Trigger = ScriptedTrigger.Parse(field.Value, scope, errors); break;
                case "real":
                    if (field.Value.ValueKind is JsonValueKind.True or JsonValueKind.False) template.Real = field.Value.GetBoolean();
                    else errors?.Add($"{scope}: `real` is true or false.");
                    break;
                case "remove": break;
                default: errors?.Add($"{scope}: `{field.Name}` is not a field a party template has."); break;
            }
        }
        if (template.Ideology.Length == 0 || !IdeologyCatalog.Knows(template.Ideology))
        {
            errors?.Add($"{scope}: `ideology` names no ideology of the catalogue.");
            return null;
        }
        if (template.Government.Length > 0 && !GovernmentCatalog.Knows(template.Government))
        {
            errors?.Add($"{scope}: `government` names no form of government of the catalogue.");
            return null;
        }
        if (template.Names.Count == 0)
        {
            errors?.Add($"{scope}: a template needs at least one name.");
            return null;
        }
        return template;
    }

    private static string Text(JsonElement value) => value.ValueKind == JsonValueKind.String ? (value.GetString() ?? "").Trim() : "";

    private static void Strings(JsonElement value, List<string> into, string scope, string field, List<string> errors)
    {
        into.Clear();
        if (value.ValueKind != JsonValueKind.Array)
        {
            errors?.Add($"{scope}: `{field}` is a list of strings.");
            return;
        }
        foreach (var item in value.EnumerateArray())
            if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString())) into.Add(item.GetString().Trim());
    }

    private static void Sort() =>
        TemplateList.Sort(static (a, b) =>
        {
            var byCountry = (a.Countries.Count > 0 ? 0 : 1).CompareTo(b.Countries.Count > 0 ? 0 : 1);
            if (byCountry != 0) return byCountry;
            var byForm = (a.Government.Length > 0 ? 0 : 1).CompareTo(b.Government.Length > 0 ? 0 : 1);
            return byForm != 0 ? byForm : string.CompareOrdinal(a.Id, b.Id);
        });
}
