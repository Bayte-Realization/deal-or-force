using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DealOrForce.Simulation;

/// <summary>Supported authoring categories in the guided Mod Content Studio.</summary>
public enum ModStudioCategory
{
    Event = 0,
    Decision = 1,
    Modifier = 2,
    StrategicDoctrine = 3,
    Disease = 4,
    Disaster = 5,
    Localization = 6,
    Technology = 7,
    UnitType = 8,
    Building = 9,
    Ideology = 10,
    PolicyLaw = 11,
    GrandProject = 12,
    DefinesOverride = 13,
    FormableNation = 14,
    Country = 15,
    MapPack = 16
}

/// <summary>UI navigation sections grouping the guided authoring categories.</summary>
public enum ModStudioSection
{
    EventsAndDecisions = 0,
    EconomyAndTech = 1,
    MilitaryAndProjects = 2,
    PoliticsAndBalance = 3,
    FormableAndWorld = 4
}

public enum ModStudioFieldKind
{
    Id = 0,
    Text = 1,
    Number = 2,
    Float = 3,
    Bool = 4,
    Choice = 5
}

public sealed record ModStudioField(
    string Key,
    string LabelKey,
    ModStudioFieldKind Kind,
    string DefaultValue,
    float Min = -100000f,
    float Max = 100000f,
    string[] Choices = null,
    bool Required = true,
    string HelpKey = "");

public sealed record ModStudioTemplate(
    ModStudioCategory Category,
    string Folder,
    string TitleKey,
    string DescriptionKey,
    IReadOnlyList<ModStudioField> Fields,
    ModStudioSection Section = ModStudioSection.EventsAndDecisions);

public sealed record ModStudioPreset(
    string Id,
    string TitleKey,
    IReadOnlyDictionary<string, string> Values);

public sealed record ModStudioIssue(bool IsError, string FieldKey, string Message);

public sealed record ModStudioValidationReport(
    bool Valid,
    IReadOnlyList<ModStudioIssue> Issues,
    string SuggestedPath,
    string EngineValidationMessage);

public sealed record ScenarioDraftAudit(
    bool Valid,
    int TotalLandProvinces,
    int AssignedLandProvinces,
    int UnassignedLandProvinces,
    int CountryCount,
    int RegionCount,
    IReadOnlyList<string> LandlessCountries,
    IReadOnlyList<string> EmptyRegions,
    IReadOnlyList<ModStudioIssue> Issues);

/// <summary>
/// Pure-C# schema-driven document model, validator, localization stub generator, and
/// ScenarioMapDraft live health auditor for the Mod Content Studio (simulation layer only).
/// </summary>
public sealed partial class ModStudioDocument
{
    private static readonly Regex SafeIdRegex = new(@"^[a-z][a-z0-9_]{1,63}$", RegexOptions.Compiled);
    private static readonly Regex HexColourRegex = new(@"^#[0-9A-Fa-f]{6}$", RegexOptions.Compiled);
    private static readonly JsonWriterOptions PrettyWriterOptions = new() { Indented = true };

    private static string WriteIndentedJson(JsonNode node)
    {
        var buffer = new ArrayBufferWriter<byte>(512);
        using (var writer = new Utf8JsonWriter(buffer, PrettyWriterOptions))
            node.WriteTo(writer);
        return Encoding.UTF8.GetString(buffer.WrittenSpan) + "\n";
    }

    private static readonly string[] ValidModifierKeys = NationalModifiers.Keys.Select(k => k.Id).ToArray();
    private static readonly string[] ValidTechCategories = TechnologyCatalog.Categories.ToArray();
    private static readonly string[] ValidUnitSymbols = { "infantry", "motorized", "mechanized", "armor", "artillery" };
    private static readonly string[] ValidPolicyScopes = { "nation", "region", "foreign" };
    private static readonly string[] ValidPolicyCategories =
    {
        "Administration", "Civil rights", "Education", "Environmental regulation",
        "Fiscal mandate", "Industrial policy", "Labour regulation", "Migration policy",
        "Military service", "Public information", "Regional autonomy", "Regional recovery",
        "Security mandate", "Social guarantees", "Targeted foreign policy"
    };
    private static readonly string[] ValidGrandProjectCategories =
    {
        "infrastructure", "energy", "industry", "science", "defense",
        "agriculture", "aerospace", "logistics", "maritime", "communications", "reconstruction"
    };
    private static readonly string[] ValidGrandProjectGoods =
    {
        "IndustrialMaterials", "Machinery", "Electronics", "Energy",
        "Aluminium", "Oil", "Uranium", "RareEarths", "Arms", "Fertiliser"
    };

    private static readonly IReadOnlyDictionary<ModStudioCategory, ModStudioTemplate> TemplatesByCategory = BuildTemplates();
    private static readonly IReadOnlyDictionary<ModStudioCategory, IReadOnlyList<ModStudioPreset>> PresetsByCategory = BuildPresets();

    public ModStudioCategory Category { get; }
    public ModStudioTemplate Template { get; }
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);
    // Keep an immutable copy of the complete document. The form only owns a subset
    // of its fields, even when there is just one record in the file.
    private sealed record Source(JsonObject Root, string Entry, Dictionary<string, string> Fields, string CommentedJson);
    private Source _source;
    private Source _beforeRaw;
    private Dictionary<string, string> _beforeRawFields;
    private string _invalidRaw;
    private string _rawError;

    public bool HasRawOverride => _beforeRawFields is not null;
    public bool HasInvalidRaw => _invalidRaw is not null;
    public long? RawErrorLine { get; private set; }
    private bool Changed(string field) => _source is null || _source.Fields.GetValueOrDefault(field) != GetField(field);

    private ModStudioDocument(ModStudioCategory category)
    {
        Category = category;
        Template = TemplatesByCategory[category];
        foreach (var field in Template.Fields)
            _values[field.Key] = field.DefaultValue ?? "";
    }

    public static IReadOnlyList<ModStudioTemplate> AllTemplates => TemplatesByCategory.Values.ToArray();

    public static IReadOnlyList<ModStudioPreset> GetPresets(ModStudioCategory category) =>
        PresetsByCategory.TryGetValue(category, out var list) ? list : Array.Empty<ModStudioPreset>();

    public static string CategoryFolder(ModStudioCategory category) => TemplatesByCategory[category].Folder;

    public static ModStudioDocument CreateFromTemplate(ModStudioCategory category, string id = "", string displayName = "")
    {
        var doc = new ModStudioDocument(category);
        if (!string.IsNullOrWhiteSpace(id)) doc.SetField("id", NormalizeId(id));
        if (!string.IsNullOrWhiteSpace(displayName))
        {
            if (doc._values.ContainsKey("title")) doc.SetField("title", displayName.Trim());
            if (doc._values.ContainsKey("name")) doc.SetField("name", displayName.Trim());
            if (doc._values.ContainsKey("en_value")) doc.SetField("en_value", displayName.Trim());
        }
        return doc;
    }

    public static string NormalizeId(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "custom_entry";
        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw.Trim().ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(ch)) sb.Append(ch);
            else if (ch is '_' or '-' or ' ' or '.') sb.Append('_');
        }
        var cleaned = Regex.Replace(sb.ToString(), "_+", "_").Trim('_');
        if (cleaned.Length < 2) cleaned = "custom_" + cleaned;
        if (!char.IsAsciiLetter(cleaned[0])) cleaned = "m_" + cleaned;
        if (cleaned.Length > 64) cleaned = cleaned[..64];
        return cleaned;
    }

    public string GetField(string key) => _values.TryGetValue(key ?? "", out var v) ? v : "";

    public void SetField(string key, string value)
    {
        if (string.IsNullOrEmpty(key)) return;
        if (key == "title" && !_values.ContainsKey(key) && _values.ContainsKey("name")) key = "name";
        if (string.IsNullOrWhiteSpace(value) && Template.Fields.Any(f =>
                f.Key == key && !f.Required && f.Kind is ModStudioFieldKind.Number or ModStudioFieldKind.Float))
            value = "0";
        _values[key] = value ?? "";
    }

    public void LoadRawOverride(string rawJson)
    {
        if (!HasRawOverride)
        {
            _beforeRaw = _source;
            _beforeRawFields = new(_values, StringComparer.Ordinal);
        }
        var parsed = new ModStudioDocument(Category) { _english = _english, _russian = _russian };
        foreach (var (key, value) in _values) parsed._values[key] = value;
        if (!parsed.TryReadDocument(rawJson, GetField("id"), out _rawError))
        {
            // A half-typed JSON fragment remains visible. Editing a form control
            // cannot silently switch back to a valid, unrelated template.
            _invalidRaw = rawJson ?? "";
            RawErrorLine = parsed.RawErrorLine;
            return;
        }
        _invalidRaw = null;
        RawErrorLine = null;
        foreach (var (key, value) in parsed._values) _values[key] = value;
        _source = parsed._source;
    }

    public void ClearRawOverride()
    {
        if (!HasRawOverride) return;
        foreach (var (key, value) in _beforeRawFields)
            if (_source is null || !Changed(key)) _values[key] = value;
        _source = _beforeRaw;
        _beforeRaw = null;
        _beforeRawFields = null;
        _invalidRaw = _rawError = null;
        RawErrorLine = null;
    }

    public bool ApplyPreset(string presetId)
    {
        if (string.IsNullOrWhiteSpace(presetId)) return false;
        var presets = GetPresets(Category);
        foreach (var preset in presets)
        {
            if (!string.Equals(preset.Id, presetId, StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var (k, v) in preset.Values)
                if (_values.ContainsKey(k)) SetField(k, v);
            return true;
        }
        return false;
    }

    public ModStudioDocument DuplicateAs(string newId, string newDisplayName = "")
    {
        var copy = new ModStudioDocument(Category);
        foreach (var (k, v) in _values) copy._values[k] = v;
        copy._source = _source;
        copy._invalidRaw = _invalidRaw;
        copy._rawError = _rawError;
        copy.RawErrorLine = RawErrorLine;
        copy._beforeRaw = _beforeRaw;
        copy._beforeRawFields = _beforeRawFields;
        copy._english = _english;
        copy._russian = _russian;
        if (!string.IsNullOrWhiteSpace(newId)) copy._values["id"] = NormalizeId(newId);
        if (!string.IsNullOrWhiteSpace(newDisplayName))
        {
            if (copy._values.ContainsKey("title")) copy._values["title"] = newDisplayName.Trim();
            if (copy._values.ContainsKey("name")) copy._values["name"] = newDisplayName.Trim();
        }
        return copy;
    }

    /// <summary>Deterministic FNV-1a 64-bit hash (never calls string.GetHashCode).</summary>
    public static ulong ComputeDocumentHash(string text)
    {
        const ulong offset = 14695981039346656037UL;
        const ulong prime = 1099511628211UL;
        var hash = offset;
        if (!string.IsNullOrEmpty(text))
        {
            for (var i = 0; i < text.Length; i++)
            {
                hash ^= text[i];
                hash *= prime;
            }
        }
        return hash;
    }

    private int ParseInt(string key, int fallback) =>
        int.TryParse(GetField(key).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : fallback;

    private float ParseFloat(string key, float fallback) =>
        float.TryParse(GetField(key).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && float.IsFinite(v) ? v : fallback;

    private bool ParseBool(string key, bool fallback) =>
        bool.TryParse(GetField(key).Trim(), out var v) ? v : fallback;
}
