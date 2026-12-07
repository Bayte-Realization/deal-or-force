using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DealOrForce.Simulation;

/// <summary>
/// What a language is, as opposed to what it says: the small `_language.json` beside a
/// language's tables in `localization/&lt;language&gt;/`.
///
/// The folder name is the language's id. The descriptor names it in itself and in English,
/// says which country's flag stands for it on the language list, which culture writes its
/// numbers and dates, which plural rule it counts by, which typefaces carry its script and
/// which way it is written. Every field is optional and a later descriptor - a mod's - changes
/// only the fields it names, so a mod can give an existing language another flag in one line.
///
///     {
///       "id": "french",
///       "native_name": "Français",
///       "english_name": "French",
///       "flag": "FRA",
///       "culture": "fr-FR",
///       "plural": "one-other",
///       "fonts": [],
///       "direction": "ltr"
///     }
///
/// A translation that is not finished says how far it has got with `"coverage": 44` - the
/// share of the English lines it has, in per cent. The language list marks such a language
/// with that figure, so nobody picks it expecting a whole game in it; leave the field out once
/// every line is there. The stand checks the figure against the tables.
///
/// A folder with a descriptor and no tables yet is a language already: it is on the list, and
/// every line shows in English until a table gives it its own. The older way - `language.name`,
/// `language.culture` and `language.plural` rows inside a table - still works for a translation
/// that has no descriptor; where both say something, the descriptor wins.
/// </summary>
public sealed class LanguageDescriptor
{
    /// <summary>The descriptor's file name without its extension (`_language.json`, `.yaml`, ...).</summary>
    public const string FileStem = "_language";

    private static readonly string[] FontFileExtensions = { ".ttf", ".otf", ".ttc", ".otc", ".woff", ".woff2", ".pfb", ".pfm" };
    private static readonly HashSet<string> KnownFields = new(StringComparer.Ordinal)
    {
        "id", "native_name", "english_name", "flag", "culture", "plural", "fonts", "direction", "coverage"
    };

    public string Id { get; private init; } = "";
    public string NativeName { get; private init; } = "";
    public string EnglishName { get; private init; } = "";

    /// <summary>A country tag whose flag stands for the language (`FRA`); upper case, or empty.</summary>
    public string Flag { get; private init; } = "";

    /// <summary>A culture name (`fr-FR`) for numbers and dates; empty for none.</summary>
    public string Culture { get; private init; } = "";

    /// <summary>One of <see cref="Loc.PluralRules"/>, or empty for "whatever the table says".</summary>
    public string Plural { get; private init; } = "";

    /// <summary>
    /// Typefaces for the language's script, first choice first: a system family name
    /// ("Microsoft YaHei UI") or a font file, resolved here to a full path.
    /// </summary>
    public IReadOnlyList<string> Fonts { get; private init; } = Array.Empty<string>();

    /// <summary>`ltr` or `rtl`.</summary>
    public string Direction { get; private init; } = "ltr";

    public bool RightToLeft => string.Equals(Direction, "rtl", StringComparison.Ordinal);

    /// <summary>
    /// How much of the English text the language's tables have, in per cent (0-100), as the
    /// descriptor declares it; -1 when it declares nothing, which means "complete".
    /// </summary>
    public int Coverage { get; private init; } = -1;

    /// <summary>Whether a file is a descriptor rather than a table.</summary>
    public static bool IsDescriptorFile(string path) =>
        !string.IsNullOrEmpty(path) &&
        string.Equals(Path.GetFileNameWithoutExtension(path), FileStem, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a font entry names a file rather than a system family.</summary>
    public static bool IsFontFile(string entry)
    {
        if (string.IsNullOrWhiteSpace(entry)) return false;
        var extension = Path.GetExtension(entry.Trim());
        return FontFileExtensions.Any(known => string.Equals(known, extension, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>An empty descriptor for a language id - every field unset.</summary>
    public static LanguageDescriptor Empty(string id) => new() { Id = id ?? "" };

    /// <summary>
    /// Layer one descriptor document over <paramref name="under"/> (null for none). Fields the
    /// document leaves out keep their old value; a field that is the wrong shape is reported and
    /// ignored, never fatal: a mistake in a mod's descriptor must not take the language away.
    /// </summary>
    public static LanguageDescriptor Read(LanguageDescriptor under, string id, string json, string folder,
        string origin, List<string> errors)
    {
        var current = under ?? Empty(id);
        JsonDocument document;
        try { document = JsonDocument.Parse(json ?? "", GameDataLoader.ForgivingJson); }
        catch (JsonException exception)
        {
            errors?.Add($"{origin}: {exception.Message}");
            return current;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                errors?.Add($"{origin}: a language descriptor is an object of fields");
                return current;
            }

            string Text(string field, string old)
            {
                if (!root.TryGetProperty(field, out var value)) return old;
                if (value.ValueKind == JsonValueKind.String) return (value.GetString() ?? "").Trim();
                errors?.Add($"{origin}: '{field}' must be a string");
                return old;
            }

            foreach (var property in root.EnumerateObject())
                if (!KnownFields.Contains(property.Name))
                    errors?.Add($"{origin}: '{property.Name}' is not a descriptor field ({string.Join(", ", KnownFields)})");

            var declaredId = Text("id", "");
            if (declaredId.Length > 0 && !string.Equals(declaredId, id, StringComparison.OrdinalIgnoreCase))
                errors?.Add($"{origin}: id '{declaredId}' is not the folder's name '{id}'; the folder name is used");

            var culture = Text("culture", current.Culture);
            var plural = Text("plural", current.Plural).ToLowerInvariant();
            if (plural.Length > 0 && !Loc.PluralRules.Contains(plural))
            {
                errors?.Add($"{origin}: plural '{plural}' is not one of {string.Join(", ", Loc.PluralRules)}");
                plural = current.Plural;
            }
            var direction = Text("direction", current.Direction).ToLowerInvariant();
            if (direction is not ("ltr" or "rtl"))
            {
                errors?.Add($"{origin}: direction '{direction}' is neither ltr nor rtl");
                direction = current.Direction;
            }

            return new LanguageDescriptor
            {
                Id = id ?? "",
                NativeName = Text("native_name", current.NativeName),
                EnglishName = Text("english_name", current.EnglishName),
                Flag = Text("flag", current.Flag).ToUpperInvariant(),
                Culture = culture,
                Plural = plural,
                Fonts = ReadFonts(root, current.Fonts, folder, origin, errors),
                Direction = direction,
                Coverage = ReadCoverage(root, current.Coverage, origin, errors)
            };
        }
    }

    private static int ReadCoverage(JsonElement root, int old, string origin, List<string> errors)
    {
        if (!root.TryGetProperty("coverage", out var value)) return old;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var share) && share >= 0 && share <= 100)
            return (int)Math.Round(share, MidpointRounding.AwayFromZero);
        errors?.Add($"{origin}: 'coverage' must be a number from 0 to 100 (per cent of the English lines)");
        return old;
    }

    private static IReadOnlyList<string> ReadFonts(JsonElement root, IReadOnlyList<string> old, string folder,
        string origin, List<string> errors)
    {
        if (!root.TryGetProperty("fonts", out var value)) return old;
        IEnumerable<string> entries;
        if (value.ValueKind == JsonValueKind.String)
            entries = (value.GetString() ?? "").Split(',');
        else if (value.ValueKind == JsonValueKind.Array)
            entries = value.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString() ?? "");
        else
        {
            errors?.Add($"{origin}: 'fonts' must be a list of family names or font files");
            return old;
        }

        var fonts = new List<string>();
        foreach (var raw in entries)
        {
            var entry = raw.Trim();
            if (entry.Length == 0) continue;
            if (IsFontFile(entry) && !entry.StartsWith("res://", StringComparison.Ordinal) &&
                !entry.StartsWith("user://", StringComparison.Ordinal) && !Path.IsPathRooted(entry) &&
                !string.IsNullOrEmpty(folder))
            {
                var full = Path.GetFullPath(Path.Combine(folder, entry));
                if (!File.Exists(full)) errors?.Add($"{origin}: font file '{entry}' is not beside the descriptor");
                entry = full;
            }
            if (!fonts.Contains(entry, StringComparer.OrdinalIgnoreCase)) fonts.Add(entry);
        }
        return fonts;
    }

    /// <summary>The culture this descriptor names, or null when it names none or one that does not exist.</summary>
    public CultureInfo TryCulture()
    {
        if (Culture.Length == 0) return null;
        try { return CultureInfo.GetCultureInfo(Culture); }
        catch (CultureNotFoundException) { return null; }
    }
}

/// <summary>
/// Everything the interface needs to show a language on a list and to set text in it: the
/// descriptor's fields with the older table rows and plain defaults filled in.
/// </summary>
public sealed record LanguageInfo(
    string Id,
    string NativeName,
    string EnglishName,
    string Flag,
    string CultureName,
    string Plural,
    IReadOnlyList<string> Fonts,
    bool RightToLeft,
    bool HasDescriptor)
{
    /// <summary>
    /// Per cent of the English lines the language has: 100 for a finished language, less for one
    /// whose descriptor says it is still being translated.
    /// </summary>
    public int Coverage { get; init; } = 100;

    /// <summary>Whether the language list should mark this language as a partial translation.</summary>
    public bool Partial => Coverage < 100;

    /// <summary>
    /// The locale the engine shapes and breaks text by (`zh_CN`, `hi_IN`): the culture written
    /// the engine's way, or empty for a language that names no culture.
    /// </summary>
    public string TextLocale => CultureName.Replace('-', '_');
}
