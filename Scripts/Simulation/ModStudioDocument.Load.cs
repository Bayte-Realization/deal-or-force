using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DealOrForce.Simulation;

public sealed partial class ModStudioDocument
{
    public static IReadOnlyList<string> ListSavedEntries(string modRoot, ModStudioCategory category)
    {
        if (string.IsNullOrWhiteSpace(modRoot)) return Array.Empty<string>();
        var dir = Path.Combine(modRoot, CategoryFolder(category).Replace('/', Path.DirectorySeparatorChar));
        if (!Directory.Exists(dir)) return Array.Empty<string>();
        if (category == ModStudioCategory.MapPack)
        {
            var packs = new List<string>();
            foreach (var sub in Directory.EnumerateDirectories(dir).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                var subName = Path.GetFileName(sub);
                if (string.IsNullOrWhiteSpace(subName)) continue;
                var mapFile = Directory.EnumerateFiles(sub, "map.*", SearchOption.TopDirectoryOnly)
                    .FirstOrDefault(StructuredData.IsDocument);
                if (!string.IsNullOrWhiteSpace(mapFile))
                    packs.Add($"{subName}/{Path.GetFileName(mapFile)}");
            }
            return packs.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToArray();
        }
        return Directory.EnumerateFiles(dir, "*.*", SearchOption.TopDirectoryOnly)
            .Where(f => StructuredData.IsDocument(f))
            .Select(Path.GetFileName)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToArray()!;
    }

    public static bool TryLoadFromMod(string modRoot, ModStudioCategory category, string fileName,
        out ModStudioDocument document, out string error)
    {
        document = null;
        error = "";
        if (string.IsNullOrWhiteSpace(modRoot) || string.IsNullOrWhiteSpace(fileName))
        {
            error = "Mod workspace or filename is empty.";
            return false;
        }
        try
        {
            string rel;
            string stem;
            if (category == ModStudioCategory.MapPack)
            {
                var clean = fileName.Replace('\\', '/').Trim().TrimStart('/');
                if (!clean.Contains('/', StringComparison.Ordinal))
                    clean += "/map.json";
                var parts = clean.Split('/', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length != 2)
                {
                    error = "Map pack entry must be '<id>/map.json'.";
                    return false;
                }
                rel = $"{CategoryFolder(category)}/{parts[0]}/{parts[1]}";
                stem = parts[0];
            }
            else
            {
                rel = CategoryFolder(category) + "/" + Path.GetFileName(fileName.Trim());
                stem = Path.GetFileNameWithoutExtension(rel);
                if (stem.StartsWith("99_studio_", StringComparison.OrdinalIgnoreCase)) stem = stem["99_studio_".Length..];
            }
            var path = ScenarioLibrary.SafePath(modRoot, rel);
            if (!File.Exists(path))
            {
                error = $"File not found: {rel}";
                return false;
            }
            ContentWorkbench.RejectLinks(path);
            var raw = File.ReadAllText(path);
            if (!TryLoadJsonIntoDraft(category, StructuredData.ToJson(rel, raw), stem, out document, out error))
                return false;

            document.RememberFile(path, rel, raw, document._source.Root);
            document._openedRelative = rel;
            document._openedId = document.GetField("id");
            document.LoadTranslations(modRoot);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static string LocPrefix(ModStudioCategory category, string id) => category switch
    {
        ModStudioCategory.Event => $"studio.ev.{id}",
        ModStudioCategory.Decision => $"studio.dec.{id}",
        ModStudioCategory.Modifier => $"studio.mod.{id}",
        ModStudioCategory.StrategicDoctrine => $"studio.strat.{id}",
        ModStudioCategory.Disease => $"studio.dis.{id}",
        ModStudioCategory.Disaster => $"studio.haz.{id}",
        ModStudioCategory.Technology => $"studio.tech.{id}",
        ModStudioCategory.UnitType => $"studio.unit.{id}",
        ModStudioCategory.Building => $"studio.bld.{id}",
        ModStudioCategory.Ideology => $"studio.ideo.{id}",
        ModStudioCategory.PolicyLaw => $"studio.law.{id}",
        ModStudioCategory.GrandProject => $"studio.gp.{id}",
        ModStudioCategory.DefinesOverride => $"studio.def.{id}",
        ModStudioCategory.FormableNation => $"studio.form.{id}",
        ModStudioCategory.Country => $"studio.ctry.{id}",
        ModStudioCategory.MapPack => $"studio.map.{id}",
        _ => $"studio.custom.{id}"
    };

    public static bool TryLoadJsonIntoDraft(ModStudioCategory category, string jsonText, string fallbackId,
        out ModStudioDocument document, out string error)
    {
        document = CreateFromTemplate(category, fallbackId);
        // A missing second language is not a request for the example's Russian copy.
        foreach (var field in document.Template.Fields)
            if (field.Key == "ru_value" || field.Key.EndsWith("_ru", StringComparison.Ordinal))
                document._values[field.Key] = "";
        return document.TryReadDocument(jsonText, fallbackId, out error);
    }

    private static JsonObject ParseObject(string json)
    {
        var options = GameDataLoader.ForgivingJson;
        options.AllowDuplicateProperties = false;
        return JsonNode.Parse(json ?? "", documentOptions: options) as JsonObject
            ?? throw new InvalidDataException("Expected a JSON object at the document root.");
    }

    private bool TryReadDocument(string json, string fallbackId, out string error)
    {
        try
        {
            var root = ParseObject(json);
            string entry = null;
            if (Category == ModStudioCategory.Localization)
            {
                entry = SelectEntry(root, fallbackId);
                _values["loc_key"] = entry;
                _values["en_value"] = root[entry]!.GetValue<string>();
            }
            else
            {
                var body = root;
                if (Category == ModStudioCategory.MapPack)
                {
                    if (root["id"]?.GetValueKind() == JsonValueKind.String)
                    {
                        var id = NormalizeId(root["id"]!.GetValue<string>());
                        _values["id"] = id[..Math.Min(id.Length, 48)];
                    }
                }
                else if (Category != ModStudioCategory.DefinesOverride)
                {
                    entry = SelectEntry(root, fallbackId);
                    body = root[entry]!.AsObject();
                    if (Category == ModStudioCategory.Country)
                    {
                        _values["tag"] = entry.Trim().ToUpperInvariant();
                        if (string.IsNullOrWhiteSpace(fallbackId)) _values["id"] = NormalizeId(entry);
                    }
                    else _values["id"] = SafeIdRegex.IsMatch(entry) ? entry : NormalizeId(entry);
                }
                ReadFields(body);
            }
            _source = new(root, entry, new(_values, StringComparer.Ordinal),
                ContainsComments("draft.json", json) ? json : null);
            error = "";
            return true;
        }
        catch (Exception ex)
        {
            if (ex is JsonException jsonError) RawErrorLine = jsonError.LineNumber + 1;
            error = ex.Message;
            return false;
        }
    }

    private bool IsRecord(KeyValuePair<string, JsonNode> entry) =>
        !entry.Key.StartsWith("//", StringComparison.Ordinal) &&
        (Category == ModStudioCategory.Localization
            ? entry.Value?.GetValueKind() == JsonValueKind.String
            : entry.Value is JsonObject);

    private string SelectEntry(JsonObject root, string preferred)
    {
        var records = root.Where(IsRecord);
        var key = records.FirstOrDefault(e => e.Key == preferred).Key ?? records.FirstOrDefault().Key;
        if (string.IsNullOrWhiteSpace(key))
            throw new InvalidDataException(Category == ModStudioCategory.Localization
                ? "No translatable strings found in this document."
                : "No object entries found in this document.");
        return key;
    }

    private void ReadFields(JsonObject body)
    {
        // Several writers deliberately omit zero effects and empty lists. Opening
        // one of these must not present the template's non-zero example to the user.
        foreach (var field in Template.Fields)
            if (!field.Required && field.Kind is ModStudioFieldKind.Number or ModStudioFieldKind.Float)
                _values[field.Key] = "0";
            else if (!field.Required && field.Key is "requires" or "allowed_cultures" or "unlocks_event")
                _values[field.Key] = "";
        foreach (var binding in Bindings())
        {
            var value = ReadValue(body, binding);
            if (value is JsonArray list && IsList(binding.Key))
            {
                _values[binding.Field] = string.Join(", ", list
                    .Where(item => item?.GetValueKind() == JsonValueKind.String)
                    .Select(item => item!.GetValue<string>()));
            }
            else if (value is JsonValue scalar)
            {
                var text = scalar.GetValueKind() == JsonValueKind.String ? scalar.GetValue<string>() : scalar.ToJsonString();
                if (binding.Suffix is null || !IsTranslationKey(text))
                    _values[binding.Field] = text;
            }
        }
        if (ModifierGroup is string group && body[group] is JsonObject modifiers &&
            FirstModifier(modifiers) is string key)
        {
            _values["modifier_key"] = key;
            _values["modifier_value"] = modifiers[key]!.ToJsonString();
        }
    }
}
