using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace DealOrForce.Simulation;

/// <summary>
/// The two things French text needs that a table of strings cannot hold by itself.
///
/// No-break spaces. French sets a space before : ; ! ? and », after « and inside "1 000",
/// "n° 3" and "12 %". The translators wrote ordinary spaces, and an ordinary space is a place
/// a line may break: on a 600-pixel phone window a line began with a lone "?" or ended on "«".
/// <see cref="Apply"/> turns those spaces into U+00A0 as the table loads (the narrow U+202F
/// would be the finer choice before ; ! ?, but Georgia, the face of the map's country names,
/// does not have it). The translators keep typing ordinary spaces.
///
/// Elision at a name. "{0} déclare la guerre à {1}" is a sentence until a name arrives, and
/// "la République de {0}" with "Irak" in it reads "de Irak". <see cref="Elide"/> writes "d'"
/// (and "qu'", "jusqu'", "lorsqu'", "puisqu'") before a name that starts with a vowel, when the
/// sentence is formatted. It cannot give a country its article ("l'Allemagne", "les
/// États-Unis") - that needs a definite form and a gender for every name in the data - so
/// sentences that would need one are worded as headlines in the tables meanwhile.
///
/// Both apply to languages whose culture is French (fr-FR, fr-BE, fr-CA ...).
/// </summary>
public static class FrenchTypography
{
    public const char NoBreakSpace = ' ';

    private static readonly (Regex Pattern, string Replacement)[] Rules =
    {
        // Before the high punctuation and the closing guillemet, after the opening one.
        (new Regex(@"(?<=\S)[ \t]+(?=[:;!?»])", RegexOptions.CultureInvariant | RegexOptions.Compiled), " "),
        (new Regex(@"«[ \t]+", RegexOptions.CultureInvariant | RegexOptions.Compiled), "« "),
        // 1 000 and 2 500 000 written out in the text.
        (new Regex(@"(?<=\d) (?=\d{3}(?!\d))", RegexOptions.CultureInvariant | RegexOptions.Compiled), " "),
        // n° 3, N° 12.
        (new Regex(@"(?<=[nN]°) ", RegexOptions.CultureInvariant | RegexOptions.Compiled), " "),
        // 12 %, 3,5 Md$, {0} k$, {0} $, and a lone unit after a number or placeholder: {0} M.
        (new Regex(@"(?<=[\d}]) (?=%|\$|(?:Md|M|k|T)(?:\$|(?![\p{L}\d])))", RegexOptions.CultureInvariant | RegexOptions.Compiled), " "),
    };

    private static readonly Regex CrutchRx = new(@"\(s\)", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex NumberRx = new(@"\d+(?:[   ]\d{3})*(?:[,.]\d+)?", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>
    /// "{0} jour(s)" read out as "1 jour" or "5 jours": every "(s)" of a formatted sentence takes
    /// the plural of the French rule (nought and one are singular, as <see cref="Plural"/> counts
    /// them) from the nearest number before it, and a "(s)" with no number before it is the plural.
    /// The tables keep the one row for a sentence in which a count shapes several words, and the
    /// reader never meets the crutch.
    /// </summary>
    public static string ResolvePlurals(string text)
    {
        if (string.IsNullOrEmpty(text) || text.IndexOf("(s)", StringComparison.Ordinal) < 0) return text;
        var numbers = NumberRx.Matches(text);
        return CrutchRx.Replace(text, match =>
        {
            Match nearest = null;
            foreach (Match number in numbers)
            {
                if (number.Index + number.Length > match.Index) break;
                nearest = number;
            }
            if (nearest is null) return "s";
            var digits = nearest.Value.Replace(" ", "").Replace(" ", "").Replace(" ", "").Replace(',', '.');
            return double.TryParse(digits, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value) && value < 2
                ? "" : "s";
        });
    }

    private static readonly Regex ElisionRx = new(
        @"(?<![\p{L}\p{M}'’])([Dd]|[Qq]u|[Jj]usqu|[Ll]orsqu|[Pp]uisqu)e (\{(\d+)(?:,[^:}]*)?(?::[^}]*)?\})",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private const string Vowels = "aeiouâàäéèêëîïôöûùüœæAEIOUÂÀÄÉÈÊËÎÏÔÖÛÙÜŒÆ";

    /// <summary>One string with its spaces made unbreakable where French typography wants them.</summary>
    public static string Apply(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        var result = text;
        foreach (var (pattern, replacement) in Rules)
            result = pattern.Replace(result, replacement);
        return result;
    }

    /// <summary>Every value of a loaded table, in place. Running it twice changes nothing more.</summary>
    public static void ApplyToTable(Dictionary<string, string> table)
    {
        if (table is null || table.Count == 0) return;
        List<KeyValuePair<string, string>> changed = null;
        foreach (var entry in table)
        {
            var value = entry.Value;
            if (string.IsNullOrEmpty(value) || value.IndexOf(' ') < 0) continue;
            var typeset = Apply(value);
            if (!ReferenceEquals(typeset, value) && typeset != value)
                (changed ??= new List<KeyValuePair<string, string>>()).Add(new(entry.Key, typeset));
        }
        if (changed is null) return;
        foreach (var (key, value) in changed) table[key] = value;
    }

    /// <summary>
    /// A format string with "de {n}" turned into "d'{n}" (and "que", "jusque", "lorsque",
    /// "puisque" likewise) wherever argument n is text that starts with a vowel.
    /// </summary>
    public static string Elide(string template, object[] arguments)
    {
        if (string.IsNullOrEmpty(template) || arguments is null || arguments.Length == 0) return template;
        if (template.IndexOf("e {", StringComparison.Ordinal) < 0) return template;
        return ElisionRx.Replace(template, match =>
        {
            if (!int.TryParse(match.Groups[3].Value, out var index) || index < 0 || index >= arguments.Length) return match.Value;
            return arguments[index] is string name && StartsWithVowel(name)
                ? match.Groups[1].Value + "'" + match.Groups[2].Value
                : match.Value;
        });
    }

    /// <summary>Whether text begins, past any leading BBCode tag, with a vowel (never an h: "de Hongrie").</summary>
    internal static bool StartsWithVowel(string text)
    {
        var i = 0;
        while (i < text.Length)
        {
            if (text[i] == '[')
            {
                var close = text.IndexOf(']', i);
                if (close < 0) return false;
                i = close + 1;
                continue;
            }
            if (char.IsWhiteSpace(text[i])) { i++; continue; }
            return Vowels.IndexOf(text[i]) >= 0;
        }
        return false;
    }
}
