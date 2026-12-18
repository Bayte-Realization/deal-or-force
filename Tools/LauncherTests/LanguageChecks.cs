using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using DealOrForce.Launcher;

/// <summary>
/// The launcher speaks every language the game has (0.10.3): the tables, the picker, the choice
/// written into the game's settings, the fall back to English, and letters that are not boxes.
/// </summary>
internal static class LanguageChecks
{
    public static void Run(Action<bool, string> check, string temporary)
    {
        var project = FindProject();
        var localization = Path.Combine(project, "game", "localization");
        var folders = Directory.GetDirectories(localization).Where(d => File.Exists(Path.Combine(d, "_language.json")))
            .Select(path => Path.GetFileName(path)!).Order(StringComparer.Ordinal).ToList();
        check(folders.Count >= 12 && folders.Contains("english") && folders.Contains("hindi") && folders.Contains("cantonese"),
            "The game ships its twelve languages as folders with a descriptor");

        // 1. Every string the launcher passes to L.T has a row, with the same {0} slots, in every language folder.
        var keys = SourceKeys(Path.Combine(project, "Tools", "Launcher"));
        check(keys.Count > 100, $"The launcher's source names {keys.Count} strings for L.T");
        var english = Table(Path.Combine(localization, "english", "480_launcher.json"));
        var missingEnglish = keys.Where(k => !english.ContainsKey(k)).ToList();
        check(missingEnglish.Count == 0, "Every string the launcher asks L.T for has an English row: " + string.Join(" | ", missingEnglish.Take(3)));
        var stale = english.Keys.Where(k => !keys.Contains(k)).ToList();
        check(stale.Count == 0, "No row of the table is left over from a string the launcher no longer has: " + string.Join(" | ", stale.Take(3)));
        foreach (var language in folders)
        {
            var path = Path.Combine(localization, language, "480_launcher.json");
            check(File.Exists(path), $"{language} has a launcher table");
            var rows = Table(path);
            var absent = keys.Where(k => !rows.TryGetValue(k, out var v) || v.Trim().Length == 0).ToList();
            check(absent.Count == 0, $"{language} has all {keys.Count} launcher rows: " + string.Join(" | ", absent.Take(3)));
            var slots = keys.Where(k => Slots(k) != Slots(rows[k])).ToList();
            check(slots.Count == 0, $"{language} keeps every {{0}} of the English: " + string.Join(" | ", slots.Take(3)));
            var shape = keys.Where(k => k.Count(c => c == '\n') != rows[k].Count(c => c == '\n')).ToList();
            check(shape.Count == 0, $"{language} keeps the line breaks of the English: " + string.Join(" | ", shape.Take(3)));
            if (language != "english")
                check(keys.Count(k => rows[k] != k) > keys.Count * 0.8, $"{language} is translated, not copied");
        }

        // 2. The picker lists every language folder, each in its own name, with a flag that exists.
        L.Reload([localization]);
        check(L.Available.Select(l => l.Id).Order(StringComparer.Ordinal).SequenceEqual(folders), "L.Available is exactly the language folders");
        check(L.Available[0].Id == "english", "English heads the language list");
        var choices = L.Choices();
        VerifyFlagLayout(check, project, choices);
        check(LauncherNavigation.Destination(0, choices.Count, Key.Up) == choices.Count - 1 &&
              LauncherNavigation.Destination(choices.Count - 1, choices.Count, Key.Down) == 0,
              "Keyboard navigation wraps at both ends of the language list");
        check(LauncherNavigation.Destination(7, choices.Count, Key.Home) == 0 &&
              LauncherNavigation.Destination(3, choices.Count, Key.End) == choices.Count - 1,
              "Home and End find the first and last available language");
        check(LauncherNavigation.Destination(2, 5, Key.Up) == 1 &&
              LauncherNavigation.Destination(4, 5, Key.Down) == 0,
              "The tab switcher moves to the previous or next page");
        check(LauncherNavigation.Destination(1, 5, Key.Enter) == -1 &&
              LauncherNavigation.Destination(1, 5, Key.Space) == -1 &&
              LauncherNavigation.Destination(-1, 0, Key.Down) == -1,
              "Navigation leaves selection to the focused control and skips an empty list");
        check(choices.Count == folders.Count && choices.All(c => c.NativeName.Length > 0 && c.NativeName != c.Id || c.Id == "english"),
            "The picker has a row for every language, in its own name");
        check(choices.Single(c => c.Id == "hindi").NativeName == "हिन्दी" && choices.Single(c => c.Id == "cantonese").NativeName == "粵語" &&
            choices.Single(c => c.Id == "french").NativeName == "Français", "The names come from the descriptors");
        foreach (var info in L.Available)
            check(File.Exists(Path.Combine(project, "game", "gfx", "flags", "flag_" + info.Flag.ToLowerInvariant() + ".png")), $"The flag of {info.Id} ({info.Flag}) exists");
        check(typeof(L).Assembly.GetManifestResourceNames().Count(n => n.StartsWith("loc/") && n.EndsWith("480_launcher.json")) >= 12,
            "A copy of every launcher table is compiled in");

        // 3. Choosing a language writes it into the game's settings, keeps the rest, and the words change.
        var profile = Path.Combine(temporary, "language-profile");
        var settings = Path.Combine(profile, "settings", "settings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(settings)!);
        File.WriteAllText(settings, "{ \"language\": \"english\", \"map_smoothing\": false }");
        L.Choose(profile);
        check(L.Language == "english" && L.T("Play") == "Play", "The game's language is read at start");
        foreach (var info in L.Available.Where(l => l.Id != "english"))
        {
            check(L.Select(profile, info.Id) && L.Language == info.Id, $"Choosing {info.Id} succeeds");
            using var written = JsonDocument.Parse(File.ReadAllText(settings));
            check(written.RootElement.GetProperty("language").GetString() == info.Id && !written.RootElement.GetProperty("map_smoothing").GetBoolean(),
                $"{info.Id} is written into the game's settings and the other settings stay");
            check(L.T("Play") != "Play" && L.T("Play") == Table(Path.Combine(localization, info.Id, "480_launcher.json"))["Play"], $"The launcher says Play in {info.Id}");
            L.Use("english"); L.Choose(profile);
            check(L.Language == info.Id, $"{info.Id} is read back from the settings at the next start");
        }
        check(L.Select(profile, "french") && L.T("Play") == "Jouer" && L.T("Mods") == "Mods" && L.F("Build {0} · {1}", 7, "x") == "Build 7 · x",
            "French: Jouer, and the formats still format");
        check(L.T("A string no table has") == "A string no table has", "A string without a row stays English");

        // 4. A language the launcher does not know shows English and is not written over.
        File.WriteAllText(settings, "{ \"language\": \"klingon\", \"map_smoothing\": true }");
        var before = File.ReadAllText(settings);
        L.Use("english"); L.Choose(profile);
        check(L.Language == "english" && L.Requested == "klingon" && L.T("Play") == "Play", "An unknown language reads as English");
        check(!L.Select(profile, "klingon") && File.ReadAllText(settings) == before && L.Language == "english", "Choosing an unknown language changes nothing");
        check(File.ReadAllText(settings) == before, "The unknown language in the game's settings is left as it was");
        check(L.Select(profile, "GERMAN") && L.Language == "german", "An id is accepted in any case");
        L.Use("english");

        // 5. A language from a mod joins the list; a mod's descriptor changes only the fields it names.
        var mod = Path.Combine(temporary, "language-mod", "localization");
        Directory.CreateDirectory(Path.Combine(mod, "polish")); Directory.CreateDirectory(Path.Combine(mod, "french"));
        File.WriteAllText(Path.Combine(mod, "polish", "_language.json"),
            "// a comment, as in the game's own\n{ \"id\": \"polish\", \"native_name\": \"Polski\", \"english_name\": \"Polish\", \"flag\": \"POL\", \"culture\": \"pl-PL\", \"fonts\": [] }");
        File.WriteAllText(Path.Combine(mod, "polish", "480_launcher.json"), "{ \"Play\": \"Graj\" }");
        File.WriteAllText(Path.Combine(mod, "french", "_language.json"), "{ \"flag\": \"BEL\" }");
        File.WriteAllText(Path.Combine(mod, "french", "zz_launcher_wording.json"), "{ \"Play\": \"Lancer\" }");
        L.Reload([localization, mod]);
        check(L.Available.Count == folders.Count + 1 && L.Find("polish") is { NativeName: "Polski", Flag: "POL" }, "A mod's language is on the list");
        L.Use("polish");
        check(L.T("Play") == "Graj" && L.T("Mods") == "Mods", "The mod's table speaks, and anything it lacks reads English");
        check(L.Find("french") is { Flag: "BEL", NativeName: "Français" }, "A mod's descriptor changes only the fields it names");
        L.Use("french");
        check(L.T("Play") == "Lancer" && L.T("Help") == "Aide", "A mod's launcher table overrides rows of an existing language");
        L.Reload([localization]);
        check(L.Find("polish") is null && L.Language == "french", "Without the mod the language is gone and the rest is as it was");
        L.Use("english");

        // 6. The tables compiled into the launcher speak with no folder at all.
        L.Reload([]);
        L.Use("russian");
        check(L.IsRussian && L.T("Play") == "Играть" && L.Available.Count == folders.Count, "Away from the game's folder the compiled-in copy speaks");
        L.Use("english");

        // 7. Letters, not boxes: Chinese, Cantonese and Hindi are drawn with the face the launcher gives them.
        L.Reload([localization]);
        foreach (var id in new[] { "chinese_simplified", "chinese_traditional", "cantonese", "hindi", "russian", "turkish" })
        {
            var info = L.Find(id)!;
            var text = string.Concat(Table(Path.Combine(localization, id, "480_launcher.json")).Values) + info.NativeName;
            var letters = text.Where(c => c > 127 && !char.IsWhiteSpace(c)).Distinct().ToList();
            var boxes = Boxes(L.FontFor(info), letters);
            check(letters.Count > 10 && boxes.Count == 0, $"{id}: {letters.Count} letters drawn, none as a box" + (boxes.Count > 0 ? " (" + string.Concat(boxes.Take(10)) + ")" : ""));
        }
        check(L.Find("chinese_simplified")!.Fonts.Length > 0 && L.Find("hindi")!.Fonts.Length > 0,
            "The descriptors name the typefaces the launcher uses");
        check(Boxes(new FontFamily("Segoe UI"), ['A', '͸']).SequenceEqual(['͸']), "The box detector tells a letter from a missing glyph");
        VerifyDisplayFace(check);
        L.Reload([]);
        L.Use("english");
    }

    // Inspect the actual glyph runs. A missing pack resource silently renders with a system font.
    private static void VerifyDisplayFace(Action<bool, string> check)
    {
        static IEnumerable<GlyphTypeface> Faces(Drawing drawing) => drawing switch
        {
            GlyphRunDrawing glyphs => [glyphs.GlyphRun.GlyphTypeface],
            DrawingGroup group => group.Children.SelectMany(Faces),
            _ => [],
        };

        var family = L.DisplayFace;
        foreach (var (weight, file) in new[] { (FontWeights.Normal, "Regular"), (FontWeights.SemiBold, "SemiBold"), (FontWeights.Bold, "Bold") })
        {
            var face = new Typeface(family, FontStyles.Normal, weight, FontStretches.Normal);
            var text = new FormattedText("Play Играть Ёж 0123456789", CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, face, 21, Brushes.White, 1.0);
            var drawing = new DrawingGroup();
            using (var context = drawing.Open()) context.DrawText(text, new Point());
            var runs = Faces(drawing).ToList();
            check(runs.Count > 0 && runs.All(f => f.FontUri.Scheme == "pack" &&
                  f.FontUri.AbsolutePath.EndsWith($"BayteSaybo-{file}.ttf", StringComparison.OrdinalIgnoreCase) &&
                  f.StyleSimulations == StyleSimulations.None),
                  $"Latin, Cyrillic and numbers use bundled BayteSaybo {file}: " + string.Join(", ", runs.Select(f => f.FontUri).Distinct()));
        }
    }

    // Measure the WPF template itself, including nonstandard flags that a mod can supply.
    private static void VerifyFlagLayout(Action<bool, string> check, string project, IReadOnlyList<L.LanguageChoice> choices)
    {
        var source = XDocument.Load(Path.Combine(project, "Tools", "Launcher", "MainWindow.xaml"));
        XNamespace ui = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var template = source.Descendants(ui + "DataTemplate").Single(t => (string?)t.Attribute(x + "Key") == "LanguageFace");
        foreach (var name in new[] { "LanguageButton", "LanguageList" })
        {
            var host = source.Descendants().Single(e => (string?)e.Attribute(x + "Name") == name);
            check(host.Descendants(ui + "ContentPresenter").Any(e =>
                (string?)e.Attribute("ContentTemplate") == "{StaticResource LanguageFace}"),
                $"{name} uses the shared flag template");
        }
        template.Attribute(x + "Key")!.Remove();
        var face = (DataTemplate)System.Windows.Markup.XamlReader.Parse(template.ToString());
        foreach (var choice in choices)
        {
            check(choice.Flag is not null, $"The launcher can load the flag of {choice.Id}");
            Verify(choice.Id, choice);
        }
        foreach (var (w, h) in new[] { (72, 36), (20, 20), (12, 24), (90, 15) })
        {
            var bitmap = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, new byte[w * h * 4], w * 4);
            Verify($"{w}x{h}", new L.LanguageChoice { Flag = bitmap });
        }

        void Verify(string name, L.LanguageChoice choice)
        {
            var grid = (System.Windows.Controls.Grid)face.LoadContent();
            grid.DataContext = choice;
            grid.Measure(new Size(205, 80));
            grid.Arrange(new Rect(0, 0, 205, grid.DesiredSize.Height));
            grid.UpdateLayout();
            var image = grid.Children.OfType<System.Windows.Controls.Image>().Single();
            var flag = choice.Flag!;
            var scale = Math.Min(image.Width / flag.Width, image.Height / flag.Height);
            check(image.Stretch == Stretch.Uniform && image.Source == flag &&
                Math.Abs(image.RenderSize.Width - flag.Width * scale) < 0.1 &&
                Math.Abs(image.RenderSize.Height - flag.Height * scale) < 0.1,
                $"The complete {name} flag fits the language slot without distortion ({image.RenderSize})");
        }
    }

    private static string FindProject()
    {
        // An isolated --artifacts-path can put the test assembly outside the checkout.
        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        for (var directory = new DirectoryInfo(start); directory != null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "project.godot")) && Directory.Exists(Path.Combine(directory.FullName, "game", "localization")))
                return directory.FullName;
        throw new DirectoryNotFoundException("project.godot with game/localization was not found above the tests");
    }

    private static Dictionary<string, string> Table(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        return document.RootElement.EnumerateObject().ToDictionary(r => r.Name, r => r.Value.GetString() ?? "", StringComparer.Ordinal);
    }

    private static string Slots(string text) =>
        string.Join(",", Regex.Matches(text, @"(?<!\{)\{(\d+)(?:[,:][^{}]*)?\}").Select(m => m.Groups[1].Value).Distinct().Order());

    private static readonly Regex Literal = new("\"((?:[^\"\\\\]|\\\\.)*)\"", RegexOptions.Compiled);

    /// <summary>Every English string the launcher hands to L.T or L.F, in code and in the window.</summary>
    private static HashSet<string> SourceKeys(string folder)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.GetFiles(folder, "*.cs"))
        {
            var text = File.ReadAllText(file);
            foreach (Match call in Regex.Matches(text, @"\bL\.[TF]\("))
            {
                int depth = 1, i = call.Index + call.Length, first = -1; bool inString = false;
                for (; depth > 0; i++)
                {
                    var c = text[i];
                    if (inString) { if (c == '\\') i++; else if (c == '"') inString = false; }
                    else if (c == '"') inString = true;
                    else if (c is '(' or '[' or '{') depth++;
                    else if (c is ')' or ']' or '}') depth--;
                    else if (c == ',' && depth == 1 && first < 0) first = i;
                }
                var argument = text[(call.Index + call.Length)..(first < 0 ? i - 1 : first)];
                foreach (Match literal in Literal.Matches(argument)) keys.Add(JsonSerializer.Deserialize<string>("\"" + literal.Groups[1].Value + "\"")!);
            }
        }
        var xaml = XDocument.Load(Path.Combine(folder, "MainWindow.xaml"));
        foreach (var attribute in xaml.Descendants().SelectMany(e => e.Attributes()))
        {
            if (attribute.Name.LocalName is not ("Content" or "Text" or "ToolTip" or "Title" or "AutomationProperties.Name")) continue;
            var value = attribute.Value;
            var markup = Regex.Match(value, @"^\{local:T '(.*)'\}$");
            if (markup.Success) keys.Add(markup.Groups[1].Value);
            else if (!value.StartsWith("{") && value.Length > 0) keys.Add(value);
        }
        return keys;
    }

    /// <summary>The letters the face draws as the box of a missing glyph (or draws as nothing).</summary>
    private static List<char> Boxes(FontFamily family, IEnumerable<char> letters)
    {
        List<char> result = [];
        var reference = Draw(family, '͸');
        foreach (var letter in letters)
        {
            var pixels = Draw(family, letter);
            if (pixels.All(b => b == 0) || pixels.SequenceEqual(reference)) result.Add(letter);
        }
        return result;
    }

    private static byte[] Draw(FontFamily family, char letter)
    {
        var typeface = new Typeface(family, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        var text = new FormattedText(letter.ToString(), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 26, Brushes.White, 1.0);
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.DrawRectangle(Brushes.Black, null, new Rect(0, 0, 48, 48));
            context.DrawText(text, new Point(4, 4));
        }
        var bitmap = new RenderTargetBitmap(48, 48, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var pixels = new byte[48 * 48 * 4];
        bitmap.CopyPixels(pixels, 48 * 4, 0);
        // Only the white of the letter counts: the black behind it is the same in every picture.
        return pixels.Where((b, i) => i % 4 != 3).Select(b => b < 32 ? (byte)0 : b).ToArray();
    }
}
