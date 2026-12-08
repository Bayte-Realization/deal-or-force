using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.Json;

namespace DealOrForce.Launcher;

/// <summary>
/// What one language is, read from the `_language.json` the game keeps beside its tables.
/// The fields are the game's (docs/MODDING_GUIDE.md, "Languages"); the launcher uses the names,
/// the flag, the culture, the typefaces and the direction.
/// </summary>
public sealed class LanguageInfo
{
    public string Id { get; init; } = "";
    public string NativeName { get; set; } = "";
    public string EnglishName { get; set; } = "";
    public string Flag { get; set; } = "";
    public string Culture { get; set; } = "";
    public string[] Fonts { get; set; } = [];
    /// <summary>The folder the `fonts` entry came from: a font file is named relative to it.</summary>
    public string FontsFolder { get; set; } = "";
    public string Direction { get; set; } = "ltr";
    public bool RightToLeft => string.Equals(Direction, "rtl", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// The launcher's languages: every language the game has.
///
/// The launcher used to know two, English and Russian, with the Russian dictionary typed into
/// the code and a button that stepped between them. It reads the game's own language data now:
/// every `localization/&lt;id&gt;/_language.json` in the game folder (and in an enabled mod, which
/// is how a language gets added) names a language, and the launcher's words for it are the rows
/// of its `*launcher*.json` table beside that descriptor - `480_launcher.json` in the base game.
///
/// The tables work the way the game's do: the English text is the key, so the window reads
/// correctly with no table at all; the launcher looks the string up in the chosen language and
/// falls back to English. `L.T` is the single door.
///
/// Which language is decided once, before the window is built: whatever the player last chose
/// inside the game or the launcher, read from the game's own settings.json - the launcher's
/// profile folder IS the game's user:// folder - and failing that, the language Windows is
/// running in. A language the launcher does not know (a mod that is not enabled any more) shows
/// English and is NOT written over: the setting is the game's, and only a choice made in the
/// picker changes it.
///
/// A copy of the shipped descriptors and launcher tables is compiled into the launcher, so the
/// words are there even when it is started away from the game's folder (and in LauncherTests);
/// the folders on disk are read on top of it, a mod's after the game's.
///
/// Nothing in this half touches WPF, so LauncherTests can compile the catalogue, which asks for
/// its words here, without a window toolkit. The half that walks a window is in
/// LauncherTextWindow.cs.
/// </summary>
public static partial class L
{
    private static readonly JsonDocumentOptions Lenient = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    private static readonly Dictionary<string, LanguageInfo> Known = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, Dictionary<string, string>> Tables = new(StringComparer.OrdinalIgnoreCase);
    private static readonly List<string> FlagFolders = [];
    private static string _requested = "";

    static L() => Reload([]);

    /// <summary>The language the launcher speaks now: an id from <see cref="Available"/>.</summary>
    public static string Language { get; private set; } = "english";

    /// <summary>The language the settings named, known or not. Empty when nothing named one.</summary>
    public static string Requested => _requested;

    public static bool IsRussian => string.Equals(Language, "russian", StringComparison.OrdinalIgnoreCase);

    /// <summary>English first, then the others by id.</summary>
    public static IReadOnlyList<LanguageInfo> Available { get; private set; } = [];

    public static LanguageInfo Current => Known.TryGetValue(Language, out var info) ? info : Known["english"];

    public static LanguageInfo? Find(string id) => Known.TryGetValue(id.Trim(), out var info) ? info : null;

    /// <summary>`gfx/flags` folders beside the language folders that were read, for a flag a mod ships.</summary>
    public static IReadOnlyList<string> LooseFlagFolders => FlagFolders;

    /// <summary>
    /// Read the languages again: the compiled-in copy, then each folder of `localization/&lt;id&gt;/`
    /// in the order given (the game's, then the enabled mods' in load order), later rows
    /// replacing earlier ones and a later descriptor changing only the fields it names.
    /// </summary>
    public static void Reload(IEnumerable<string> localizationFolders)
    {
        Known.Clear(); Tables.Clear(); FlagFolders.Clear();
        Known["english"] = new LanguageInfo { Id = "english", NativeName = "English", EnglishName = "English", Flag = "GBR", Culture = "en-US" };
        ReadEmbedded();
        foreach (var folder in localizationFolders)
        {
            ReadFolder(folder);
            var flags = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(folder)) ?? "", "gfx", "flags");
            if (Directory.Exists(flags) && !FlagFolders.Contains(flags, StringComparer.OrdinalIgnoreCase)) FlagFolders.Add(flags);
        }
        Available = Known.Values.OrderBy(l => l.Id == "english" ? 0 : 1).ThenBy(l => l.Id, StringComparer.Ordinal).ToList();
        Resolve();
    }

    private static void ReadEmbedded()
    {
        var assembly = typeof(L).Assembly;
        foreach (var name in assembly.GetManifestResourceNames().Order(StringComparer.Ordinal))
        {
            // MSBuild writes the folder with the separator of the machine that built it.
            var parts = name.Replace('\\', '/').Split('/');
            if (parts.Length != 3 || parts[0] != "loc") continue;
            using var stream = assembly.GetManifestResourceStream(name);
            if (stream is null) continue;
            using var reader = new StreamReader(stream);
            var text = reader.ReadToEnd();
            if (parts[2] == "_language.json") ReadDescriptor(parts[1], text, "");
            else ReadTable(parts[1], text);
        }
    }

    private static void ReadFolder(string folder)
    {
        if (!Directory.Exists(folder)) return;
        foreach (var directory in Directory.GetDirectories(folder).Order(StringComparer.Ordinal))
        {
            var id = System.IO.Path.GetFileName(directory);
            var descriptor = System.IO.Path.Combine(directory, "_language.json");
            if (File.Exists(descriptor)) ReadDescriptor(id, ReadText(descriptor), directory);
            else if (!Known.ContainsKey(id) && !Directory.EnumerateFiles(directory, "*launcher*.json").Any()) continue;
            foreach (var table in Directory.GetFiles(directory, "*launcher*.json").Order(StringComparer.Ordinal))
            {
                // A table without a descriptor beside it still names a language: its folder is its id.
                if (!Known.ContainsKey(id)) Known[id] = new LanguageInfo { Id = id, NativeName = id, EnglishName = id };
                ReadTable(id, ReadText(table));
            }
        }
    }

    private static string ReadText(string path)
    {
        try { return File.ReadAllText(path); }
        catch (IOException) { return ""; }
        catch (UnauthorizedAccessException) { return ""; }
    }

    private static void ReadDescriptor(string id, string text, string folder)
    {
        JsonElement root;
        try
        {
            using var document = JsonDocument.Parse(text, Lenient);
            root = document.RootElement.Clone();
        }
        catch (JsonException) { return; }
        if (root.ValueKind != JsonValueKind.Object) return;
        if (!Known.TryGetValue(id, out var info)) Known[id] = info = new LanguageInfo { Id = id, NativeName = id, EnglishName = id };
        string? Text(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString()!.Trim().Length > 0
            ? v.GetString()!.Trim() : null;
        info.NativeName = Text("native_name") ?? info.NativeName;
        info.EnglishName = Text("english_name") ?? info.EnglishName;
        info.Flag = Text("flag") ?? info.Flag;
        info.Culture = Text("culture") ?? info.Culture;
        info.Direction = Text("direction") ?? info.Direction;
        if (root.TryGetProperty("fonts", out var fonts) && fonts.ValueKind == JsonValueKind.Array)
        {
            info.Fonts = fonts.EnumerateArray().Where(f => f.ValueKind == JsonValueKind.String).Select(f => f.GetString()!.Trim())
                .Where(f => f.Length > 0).ToArray();
            info.FontsFolder = folder;
        }
    }

    private static void ReadTable(string id, string text)
    {
        try
        {
            using var document = JsonDocument.Parse(text, Lenient);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return;
            if (!Tables.TryGetValue(id, out var rows)) Tables[id] = rows = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var row in document.RootElement.EnumerateObject())
                if (row.Value.ValueKind == JsonValueKind.String && row.Value.GetString()!.Length > 0) rows[row.Name] = row.Value.GetString()!;
        }
        catch (JsonException) { }
    }

    /// <summary>The settings' language where the launcher has it, English where it does not.</summary>
    private static void Resolve()
    {
        var wanted = _requested.Length > 0 ? _requested : FromWindows();
        Language = Known.TryGetValue(wanted, out var info) ? info.Id : "english";
    }

    /// <summary>The first run, before the game has written anything: the language Windows runs in.</summary>
    private static string FromWindows()
    {
        var ui = CultureInfo.CurrentUICulture;
        var exact = Known.Values.FirstOrDefault(l => string.Equals(l.Culture, ui.Name, StringComparison.OrdinalIgnoreCase));
        if (exact is not null) return exact.Id;
        // Neutral Chinese is Simplified; Russian, French and the rest are the first of their two letters.
        var near = Known.Values.OrderBy(l => l.Id, StringComparer.Ordinal)
            .FirstOrDefault(l => l.Culture.Length >= 2 && string.Equals(l.Culture[..2], ui.TwoLetterISOLanguageName, StringComparison.OrdinalIgnoreCase));
        return near?.Id ?? "english";
    }

    /// <summary>The game's settings file: `settings/settings.json` inside the one game folder.</summary>
    private static string SettingsFile(string profile) => Path.Combine(profile, "settings", "settings.json");

    /// <summary>Where the file lived before the folders were consolidated.</summary>
    private static string OldSettingsFile(string profile) => Path.Combine(profile, "settings.json");

    /// <summary>Follow the language the game was last set to, if it has been run.</summary>
    public static void Choose(string profile)
    {
        if (!TryRead(SettingsFile(profile))) TryRead(OldSettingsFile(profile));
        Resolve();
    }

    private static bool TryRead(string path)
    {
        try
        {
            if (!File.Exists(path)) return false;
            using var document = JsonDocument.Parse(File.ReadAllText(path), Lenient);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("language", out var value) ||
                value.ValueKind != JsonValueKind.String) return false;
            var chosen = value.GetString()?.Trim().ToLowerInvariant() ?? "";
            if (chosen.Length > 0) _requested = chosen;
            return chosen.Length > 0;
        }
        catch (IOException) { return false; }
        catch (JsonException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    /// <summary>Speak this language from now on, without writing anything. An unknown id is English.</summary>
    public static void Use(string language)
    {
        _requested = language.Trim().ToLowerInvariant();
        Resolve();
    }

    /// <summary>
    /// The picker's choice: speak the language and tell the game too, by writing the id into its
    /// settings.json - the file Choose reads it back from, and the one the game's own options
    /// screen keeps. Every other setting in it is kept as it was. A file that exists and will not
    /// parse is left alone rather than replaced: the player's settings are worth more than the
    /// launcher's convenience. An id the launcher does not have changes nothing at all.
    /// Returns whether the game's settings now hold the language.
    /// </summary>
    public static bool Select(string profile, string language)
    {
        if (Find(language) is not { } info) return false;
        Use(info.Id);
        return Remember(profile, info.Id);
    }

    public static bool Remember(string profile, string language) => GameSettings.Write(profile, "language", language);

    public static string T(string english) =>
        Tables.TryGetValue(Language, out var rows) && rows.TryGetValue(english, out var translated) ? translated : english;

    public static string F(string english, params object[] args) =>
        string.Format(CultureInfo.CurrentCulture, T(english), args);

    /// <summary>The launcher's words in one language, for a test that wants every row. Null when it has none.</summary>
    public static IReadOnlyDictionary<string, string>? Rows(string language) => Tables.TryGetValue(language, out var rows) ? rows : null;
}
