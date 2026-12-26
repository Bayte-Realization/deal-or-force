using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using YamlDotNet.Core;

namespace DealOrForce.Simulation;

public sealed partial class ModStudioDocument
{
    // Keep the version actually opened, not a fresh read taken just before an overwrite.
    private readonly Dictionary<string, string> _openedFiles = new(OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private string _openedRelative;
    private string _openedId;
    private sealed record DraftFile(JsonObject Document, string Text, bool Commented = false);
    private readonly Dictionary<string, DraftFile> _originals = new(StringComparer.Ordinal);

    private void RememberFile(string path, string relative, string text, JsonObject document)
    {
        _openedFiles[path] = text;
        _originals[relative] = new(document, text, ContainsComments(relative, text));
    }

    private static bool ContainsComments(string relative, string text)
    {
        if (StructuredData.IsYaml(relative))
        {
            if (!text.Contains('#')) return false;
            using var input = new StringReader(text);
            var scanner = new Scanner(input, skipComments: false);
            while (scanner.MoveNext())
                if (scanner.Current is YamlDotNet.Core.Tokens.Comment) return true;
        }
        else if (text.Contains("//", StringComparison.Ordinal) || text.Contains("/*", StringComparison.Ordinal))
        {
            var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(text),
                new JsonReaderOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Allow });
            while (reader.Read()) if (reader.TokenType == JsonTokenType.Comment) return true;
        }
        return false;
    }

    private DraftFile PrepareFile(string relative, JsonObject document)
    {
        if (_source?.CommentedJson is string raw && relative == SuggestedRelativePath())
        {
            if (StructuredData.IsYaml(relative) || !JsonNode.DeepEquals(_source.Root, document))
                throw new GuidedEditException(relative, "studio.care.comments");
            return new(document, raw, true);
        }
        if (_originals.TryGetValue(relative, out var original))
        {
            if (JsonNode.DeepEquals(original.Document, document)) return original;
            if (original.Commented) throw new GuidedEditException(relative, "studio.care.comments");
        }
        var text = StructuredData.FormatJson(relative, WriteIndentedJson(document));
        if (StructuredData.IsYaml(relative) && !JsonNode.DeepEquals(document, ParseObject(StructuredData.ToJson(relative, text))))
            throw new GuidedEditException(relative, "studio.care.yaml");
        return new(document, text);
    }

    private Dictionary<string, DraftFile> PrepareFiles(bool withTranslations)
    {
        var relative = SuggestedRelativePath();
        var files = new Dictionary<string, DraftFile> { [relative] = PrepareFile(relative, BuildRoot()) };
        if (!withTranslations)
        {
            if (_source is not null && (Category == ModStudioCategory.Localization
                    ? TranslationChanged("ru_value") || TranslationChanged("loc_key") && _russian is not null
                    : TextBindings().Any(b => TranslationChanged(RussianField(b)) ||
                        TranslationChanged(b.Field) && Category != ModStudioCategory.MapPack && TranslationKey(b) is not null)))
                throw new GuidedEditException("EN + RU", "studio.care.translations_required");
            return files;
        }
        void AddLanguage(bool russian)
        {
            var path = TranslationPath(russian);
            var translations = BuildTranslations(russian);
            if (translations.Count > 0 || _originals.ContainsKey(path))
                files[path] = PrepareFile(path, translations);
        }
        if (Category != ModStudioCategory.Localization) AddLanguage(false);
        AddLanguage(true);
        return files;
    }

    public string SuggestedRelativePath()
    {
        var id = GetField("id").Trim();
        if (_openedRelative is not null && id == _openedId) return _openedRelative;
        var fileId = SafeIdRegex.IsMatch(id) ? id : "custom_entry";
        if (Category == ModStudioCategory.MapPack)
            return $"maps/{fileId}/map.json";
        return $"{CategoryFolder(Category)}/99_studio_{fileId}.json";
    }

    public string SaveToMod(string modRoot, bool writeLocalizationStubs = true)
    {
        if (string.IsNullOrWhiteSpace(modRoot))
            throw new InvalidDataException("Mod workspace folder is not configured.");
        var report = Validate(writeLocalizationStubs, out var files);
        if (!report.Valid)
            throw new InvalidDataException(string.Join("\n", report.Issues.Where(i => i.IsError).Select(i => i.Message)));

        ContentWorkbench.EnsureMod(modRoot);
        var writes = files.ToDictionary(p => p.Key, p => p.Value.Text);
        var expected = writes.Keys.ToDictionary(relative => relative,
            relative => _openedFiles.GetValueOrDefault(ScenarioLibrary.SafePath(modRoot, relative)));
        ContentWorkbench.WriteBatch(modRoot, writes, expected);
        foreach (var (relative, file) in files)
        {
            _openedFiles[ScenarioLibrary.SafePath(modRoot, relative)] = file.Text;
            _originals[relative] = file;
        }
        if (_source is not null) AcceptSavedDraft(report.SuggestedPath, files);
        return ScenarioLibrary.SafePath(modRoot, report.SuggestedPath);
    }

    private void AcceptSavedDraft(string path, Dictionary<string, DraftFile> files)
    {
        var saved = files[path];
        var entry = Category switch
        {
            ModStudioCategory.Localization => GetField("loc_key").Trim(),
            ModStudioCategory.Country => Changed("tag") ? GetField("tag").Trim().ToUpperInvariant() : _source.Entry,
            ModStudioCategory.MapPack or ModStudioCategory.DefinesOverride => null,
            _ => Changed("id") ? GetField("id").Trim() : _source.Entry
        };
        var en = TranslationPath(false);
        var ru = TranslationPath(true);
        if (files.TryGetValue(en, out var english)) { _english = english.Document; _englishPath = en; }
        if (files.TryGetValue(ru, out var russian)) { _russian = russian.Document; _russianPath = ru; }
        _openedId = GetField("id");
        _openedRelative = path;
        _source = new(saved.Document, entry, new(_values, StringComparer.Ordinal),
            saved.Commented && !StructuredData.IsYaml(path) ? saved.Text : null);
        _beforeRaw = null;
        _beforeRawFields = null;
    }
}
