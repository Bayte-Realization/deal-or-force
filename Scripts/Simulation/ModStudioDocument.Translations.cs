using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DealOrForce.Simulation;

public sealed partial class ModStudioDocument
{
    private JsonObject _english;
    private JsonObject _russian;
    private string _englishPath;
    private string _russianPath;

    // Re-reading the JSON tab changes the content baseline, not the translation
    // files. Keep unsaved form translations until the batch actually commits.
    private bool TranslationChanged(string field) => _beforeRaw is null
        ? Changed(field) : _beforeRaw.Fields.GetValueOrDefault(field) != GetField(field);

    private string TranslationPath(bool russian)
    {
        if (_openedId == GetField("id") && (russian ? _russianPath : _englishPath) is string opened)
            return opened;
        var name = Category == ModStudioCategory.Localization
            ? Path.GetFileName(SuggestedRelativePath()) : $"99_studio_{GetField("id").Trim()}.json";
        return $"localization/{(russian ? "russian" : "english")}/{name}";
    }

    private void LoadTranslations(string modRoot)
    {
        if (!SafeIdRegex.IsMatch(_openedId)) return;
        var prefix = LocPrefix(Category, _openedId) + ".";
        var referenced = new HashSet<string>(StringComparer.Ordinal);
        if (Category != ModStudioCategory.Localization && _source.Entry is string entry)
            foreach (var binding in TextBindings())
                if (ReadValue(_source.Root[entry]!.AsObject(), binding) is JsonValue scalar &&
                    scalar.GetValueKind() == JsonValueKind.String)
                    referenced.Add(scalar.GetValue<string>());
        JsonObject Read(bool russian, out string relative)
        {
            var primary = TranslationPath(russian);
            var candidates = new List<string> { primary };
            if (Category != ModStudioCategory.Localization)
            {
                var folder = primary[..(primary.LastIndexOf('/') + 1)];
                if (Category != ModStudioCategory.MapPack)
                {
                    var name = Path.GetFileName(_openedRelative);
                    candidates.Add(folder + name);
                    candidates.Add(folder + Path.ChangeExtension(name, ".json"));
                }
                candidates.Add(folder + $"00_{_openedId}.json");
                if (Category == ModStudioCategory.MapPack) candidates.Add(folder + "00_custom_map_pack.json");
            }
            foreach (var candidate in candidates.Distinct(StringComparer.Ordinal))
            {
                var path = ScenarioLibrary.SafePath(modRoot, candidate);
                if (!File.Exists(path)) continue;
                ContentWorkbench.RejectLinks(path);
                var text = _openedFiles.GetValueOrDefault(path) ?? File.ReadAllText(path);
                JsonObject map;
                try { map = ParseObject(StructuredData.ToJson(candidate, text)); }
                catch (Exception ex) when (ex is JsonException or InvalidDataException)
                {
                    if (candidate != primary) continue;
                    throw new InvalidDataException($"{candidate} — {ex.Message}", ex);
                }
                if (candidate != primary && !map.Any(p => p.Key.StartsWith(prefix, StringComparison.Ordinal) || referenced.Contains(p.Key)))
                    continue;
                RememberFile(path, candidate, text, map);
                relative = candidate;
                return map;
            }
            relative = null;
            return null;
        }
        _english = Read(false, out _englishPath);
        _russian = Read(true, out _russianPath);
        if (Category == ModStudioCategory.Localization)
            ReadText(_russian, GetField("loc_key"), "ru_value");
        else
        {
            foreach (var binding in TextBindings())
            {
                var key = TranslationKey(binding);
                if (key is null) continue;
                ReadText(_english, key, binding.Field);
                ReadText(_russian, key, RussianField(binding));
            }
        }
        _source = _source with { Fields = new(_values, StringComparer.Ordinal) };
    }

    private void ReadText(JsonObject map, string key, string field)
    {
        if (map?[key]?.GetValueKind() == JsonValueKind.String)
            _values[field] = map[key]!.GetValue<string>();
    }

    private IEnumerable<Binding> TextBindings()
    {
        if (Category == ModStudioCategory.DefinesOverride)
            yield return new("title", "title", Suffix: ".title");
        else
            foreach (var binding in Bindings())
                if (binding.Suffix is not null) yield return binding;
    }

    private static string RussianField(Binding binding) =>
        binding.Field == "name" ? "title_ru" : binding.Field + "_ru";

    private bool IsTranslationKey(string text) => text.StartsWith("studio.", StringComparison.Ordinal) ||
        _english?.ContainsKey(text) == true || _russian?.ContainsKey(text) == true;

    private string TranslationKey(Binding binding)
    {
        var canonical = LocPrefix(Category, GetField("id").Trim()) + binding.Suffix;
        if (_source?.Entry is null) return canonical;
        var source = _source.Root[_source.Entry]!.AsObject();
        var value = ReadValue(source, binding);
        if (value?.GetValueKind() == JsonValueKind.String)
        {
            var text = value.GetValue<string>();
            if (text == LocPrefix(Category, _source.Fields["id"]) + binding.Suffix) return canonical;
            if (IsTranslationKey(text)) return text;
        }
        // Keep literal English text inline unless an author adds a translation.
        return Changed(RussianField(binding)) ? canonical : null;
    }

    private void EditText(JsonObject body, Binding binding)
    {
        if (!Changed(binding.Field) && !Changed(RussianField(binding)) && !Changed("id")) return;
        var reference = TranslationKey(binding);
        if (reference is null && !Changed(binding.Field)) return;
        WriteValue(body, binding, JsonValue.Create(reference ?? GetField(binding.Field)));
    }

    private JsonObject EditLocalization(JsonObject map, bool russian)
    {
        var key = GetField("loc_key").Trim();
        if (key.Length == 0) key = $"studio.custom.{GetField("id").Trim()}";
        if (_source is not null && (russian ? TranslationChanged("loc_key") : Changed("loc_key")))
            Rename(map, russian ? (_beforeRaw ?? _source).Entry : _source.Entry, key, "loc_key");
        var field = russian ? "ru_value" : "en_value";
        if (!map.ContainsKey(key) || (russian ? TranslationChanged(field) : Changed(field)))
        {
            if (map.ContainsKey(key) && map[key]?.GetValueKind() != JsonValueKind.String)
                throw new GuidedEditException(field);
            var value = GetField(field);
            map[key] = russian && string.IsNullOrWhiteSpace(value) ? GetField("en_value") : value;
        }
        return map;
    }

    private JsonObject BuildTranslations(bool russian)
    {
        var original = russian ? _russian : _english;
        if (Category == ModStudioCategory.Localization && !russian && _source is not null)
            original = _source.Root;
        var map = original?.DeepClone().AsObject() ?? new JsonObject();
        if (Category == ModStudioCategory.Localization) return EditLocalization(map, russian);

        foreach (var binding in TextBindings())
        {
            var key = TranslationKey(binding);
            if (key is null) continue;
            var field = russian ? RussianField(binding) : binding.Field;
            if (!TranslationChanged(field) && !TranslationChanged("id") && (map.ContainsKey(key) ||
                    (_openedRelative is not null && !TranslationChanged(binding.Field) && !TranslationChanged(RussianField(binding)))))
                continue;
            if (map.ContainsKey(key) && map[key]?.GetValueKind() != JsonValueKind.String)
                throw new GuidedEditException(field);
            var value = GetField(field);
            if (russian && string.IsNullOrWhiteSpace(value)) value = GetField(binding.Field);
            if (Category == ModStudioCategory.DefinesOverride && string.IsNullOrWhiteSpace(value)) value = GetField("id");
            map[key] = value;
        }
        var prefix = LocPrefix(Category, GetField("id").Trim());
        if (_source is null || Changed("id"))
        {
            if (Category == ModStudioCategory.Decision)
                map.TryAdd(prefix + ".unavail", russian ? "Условия сейчас не выполнены." : "Requirements not currently met.");
            if (Category is ModStudioCategory.Disease or ModStudioCategory.Disaster &&
                map[prefix + ".summary"] is JsonNode summary)
                map.TryAdd(prefix + ".cause", summary.DeepClone());
        }
        return map;
    }

    public void RenderLocalizationStubs(out string enJson, out string ruJson)
    {
        try
        {
            enJson = WriteIndentedJson(BuildTranslations(false));
            ruJson = WriteIndentedJson(BuildTranslations(true));
        }
        catch (GuidedEditException)
        {
            enJson = WriteIndentedJson(_english ?? new JsonObject());
            ruJson = WriteIndentedJson(_russian ?? new JsonObject());
        }
    }
}
