using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DealOrForce.Simulation;

/// <summary>Optional localised names and briefings use the same per-language
/// documents as any other mod. A plain name stays plain until the author
/// edits a translation. No live language table changes during authoring.</summary>
public sealed partial class ScenarioHistoryDraft
{
    public readonly record struct Caption(string Title, string Brief);
    private static readonly string[] Languages = ["english", "russian"];
    private readonly Dictionary<string, Caption> _captions = new();
    private readonly Dictionary<string, Caption> _savedCaptions = new();
    private bool _customBrief;
    private string _name;
    private string _copyTitle;
    private static string CurrentLanguage => Loc.Language == "russian" ? "russian" : "english";
    private static string CaptionKey(string id) => $"scenario.workshop.{id}.name";
    private static string BriefKey(string id) => $"scenario.workshop.{id}.brief";
    internal static string CaptionPath(string id, string language) => $"localization/{language}/scenario_{id}.json";
    public bool HasTranslations => _captions.Count > 0;
    private bool TextsChanged => HasTranslations
        ? _captions.Any(p => _savedCaptions.GetValueOrDefault(p.Key) != p.Value)
        : Name != _savedName;

    public string Name
    {
        get => HasTranslations ? _captions[CurrentLanguage].Title : _name;
        set
        {
            if (HasTranslations) _captions[CurrentLanguage] = _captions[CurrentLanguage] with { Title = value };
            else _name = value;
        }
    }

    public Caption ReadCaption(string language)
    {
        if (!Languages.Contains(language)) throw new ArgumentOutOfRangeException(nameof(language));
        if (_captions.TryGetValue(language, out var item)) return item;
        if (Name == _copyTitle && _copyTitle is not null)
        {
            var sourceName = Loc.TextIn(language, _source.Name) ?? _source.Name;
            var pattern = Loc.TextIn(language, "scenario.source.copy_fmt") ?? "{0}";
            return new(pattern.Replace("{0}", sourceName, StringComparison.Ordinal), "");
        }
        return new(Loc.TextIn(language, Name) ?? Name, "");
    }

    public void SetCaptions(Caption english, Caption russian)
    {
        if (!HasTranslations && english == ReadCaption("english") && russian == ReadCaption("russian")) return;
        _captions["english"] = english;
        _captions["russian"] = russian;
    }

    internal void ValidateCaptions() => SetCaptionKeys(new JsonObject());

    private void ReadCaptions(Origin origin)
    {
        if (origin.Stock) _copyTitle = Name;
        if (_source.Name != CaptionKey(_source.Id)) return;
        _customBrief = _source.Description == BriefKey(_source.Id);
        foreach (var language in Languages)
        {
            var relative = CaptionPath(_source.Id, language);
            var file = ScenarioHistorySource.PathIn(origin.Package, relative);
            if (!File.Exists(file)) throw new InvalidDataException(Loc.Format("scenario.source.missing_file_fmt", relative));
            var text = File.ReadAllText(file);
            _captions[language] = ParseCaption(text, _source);
            if (origin.InPlace) _baseline[relative] = text;
        }
        if (origin.InPlace) AcceptCaptions();
    }

    private static Caption ParseCaption(string text, ScenarioManifest source)
    {
        var table = ScenarioJsonFields.Object(text);
        var title = Value(table[CaptionKey(source.Id)]);
        var brief = source.Description == BriefKey(source.Id) ? Value(table[BriefKey(source.Id)]) : "";
        if (title.Length == 0) throw new InvalidDataException(Loc.Get("scenario.sheet.title_required"));
        return new(title, brief);
    }

    private bool WritesBrief => _customBrief || _captions.Values.Any(p => !string.IsNullOrWhiteSpace(p.Brief));

    private void SetCaptionKeys(JsonObject fields)
    {
        if (!HasTranslations)
        {
            if (Name != _savedName) fields["name"] = Name.Trim();
            return;
        }
        if (_captions.Values.Any(c => string.IsNullOrWhiteSpace(c.Title)))
            throw new InvalidDataException(Loc.Get("scenario.sheet.title_required"));
        if (WritesBrief && _captions.Values.Any(c => string.IsNullOrWhiteSpace(c.Brief)))
            throw new InvalidDataException(Loc.Get("scenario.sheet.brief_required"));
        fields["name"] = CaptionKey(Id);
        if (WritesBrief) fields["description"] = BriefKey(Id);
    }

    private void StageCaptions(Dictionary<string, string> changes)
    {
        if (!HasTranslations || !TextsChanged) return;
        foreach (var (language, caption) in _captions)
        {
            if (_savedCaptions.TryGetValue(language, out var saved) && caption == saved) continue;
            var path = CaptionPath(Id, language);
            if (!_baseline.TryGetValue(path, out var old)) CheckNewTranslation(path);
            var fields = new JsonObject { [CaptionKey(Id)] = caption.Title.Trim() };
            if (WritesBrief) fields[BriefKey(Id)] = caption.Brief.Trim();
            var text = ScenarioJsonFields.Set(old ?? "{\n}\n", fields);
            if (text != old) changes.Add(path, text);
        }
    }

    private void CheckNewTranslation(string relative)
    {
        foreach (var extension in new[] { ".json", ".yaml", ".yml" })
        {
            var file = Path.ChangeExtension(relative, extension);
            if (File.Exists(ScenarioHistorySource.PathIn(_root, file)))
                throw new InvalidDataException(Loc.Format("scenario.sheet.translation_exists_fmt", file));
        }
    }

    private void AcceptCaptions()
    {
        if (!HasTranslations) return;
        _customBrief = WritesBrief;
        foreach (var language in Languages)
        {
            var item = _captions[language];
            _savedCaptions[language] = _captions[language] = new(item.Title.Trim(), item.Brief.Trim());
        }
    }

    // Only the isolated workspace card needs a direct preview. The normal
    // chooser honours already loaded translations and package priority.
    internal static Caption PreviewCaption(ScenarioManifest source, string file, bool workspace)
    {
        var original = new Caption(source.Name, source.Description ?? "");
        if (source.Name != CaptionKey(source.Id) || !workspace && Loc.Has(source.Name)) return original;
        try
        {
            var root = ScenarioHistorySource.Package(file, source.Id);
            var relative = CaptionPath(source.Id, CurrentLanguage);
            var path = ScenarioHistorySource.PathIn(root, relative);
            var local = ParseCaption(File.ReadAllText(path), source);
            return local.Brief.Length > 0 ? local : local with { Brief = original.Brief };
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or UnauthorizedAccessException or ArgumentException)
        {
            return new(source.Id, source.Description == BriefKey(source.Id) ? "" : original.Brief);
        }
    }
}
