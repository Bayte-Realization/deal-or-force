using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;

/// <summary>
/// The foundation for many interface languages (7 December 2026): a language is a folder with a
/// `_language.json` descriptor, found in the base game and in mods alike; a language with no
/// tables yet reads English; numbers and dates follow the language while casing and comparison
/// stay invariant, so Turkish cannot turn "ita" into "İTA".
/// </summary>
public static class LanguageFoundationTests
{
    static int _passed;

    static readonly string[] Twelve =
    {
        "english", "russian", "french", "spanish", "german", "italian", "portuguese", "turkish",
        "hindi", "chinese_simplified", "chinese_traditional", "cantonese"
    };

    static readonly Dictionary<string, string> Flags = new()
    {
        ["english"] = "GBR", ["russian"] = "RUS", ["french"] = "FRA", ["spanish"] = "ESP",
        ["german"] = "DEU", ["italian"] = "ITA", ["portuguese"] = "BRA", ["turkish"] = "TUR",
        ["hindi"] = "IND", ["chinese_simplified"] = "CHN", ["chinese_traditional"] = "TWN", ["cantonese"] = "HKG"
    };

    static string Repo => Path.GetFullPath(Path.Combine(GameDataLoader.DataFolder(), ".."));

    static void Check(bool ok, string text)
    {
        if (!ok) throw new Exception("FAIL language foundation: " + text);
        _passed++;
        Console.WriteLine("PASS language foundation: " + text);
    }

    [TestSuite("--language-foundation-only", Order = 2918, IncludeInDefaultRun = true,
        Description = "Languages are folders with a descriptor: twelve found with flags, English fallback, mod languages, per-language numbers, Turkish-safe casing")]
    public static void Run()
    {
        _passed = 0;
        var language = Loc.Language;
        var culture = CultureInfo.CurrentCulture;
        try
        {
            Discovery();
            EventReminders();
            CampaignControls();
            Fallback();
            PluralFollowsTheTextRead();
            ModLanguage();
            Template();
            Numbers();
            TurkishIdentifiers();
            CountryEditorLeavesFallbackAlone();
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
            Loc.ResetCatalog();
            Loc.Language = language;
        }
        Console.WriteLine("language foundation: " + _passed + " checks");
    }

    static void EventReminders()
    {
        var previous = Loc.Language;
        try
        {
            foreach (var id in Twelve)
            {
                Loc.Language = id;
                foreach (var key in new[] { "event.read.drag", "event.fold.hide", "event.fold.open",
                    "event.fold.tip", "event.read.previous", "event.read.next", "event.read.deadline" })
                    Check(Loc.TextIn(id, key) is { Length: > 0 }, $"{id} translates {key}");
                foreach (var days in new[] { 0, 1, 2, 5, 11, 21, 182 })
                {
                    var key = Plural.Key("event.fold.due", days);
                    var template = Loc.TextIn(id, key);
                    Check(template?.Contains("{0}") == true && !Loc.Format(key, days).Contains('{'),
                        $"{id} displays the remaining time for {days} days");
                }
            }
        }
        finally { Loc.Language = previous; }
    }

    // Test the effective merged table. TextIn does not silently supply the English fallback.
    static void CampaignControls()
    {
        string[] families =
        {
            "army.workspace.", "army.plan.", "dispatch.inbox.", "clock.dispatch.", "mail.kind.",
            "diplomacy.phone.", "support.phone.", "save.archive.", "battle.nav.", "eco.cause.",
            "eco.hh.", "works.size.", "works.staff.", "peace.outcome.", "era.log.", "war.continue."
        };
        var keys = Loc.Keys("english").ToArray();
        foreach (var family in families)
        {
            var group = keys.Where(k => k.StartsWith(family, StringComparison.Ordinal)).ToArray();
            Check(group.Length > 0, $"campaign controls include {family}");
        }
        // Check shipped tables before loading mod languages. A mod may still rely on fallback.
        foreach (var id in Twelve)
        {
            var missing = keys.Where(k => string.IsNullOrWhiteSpace(Loc.TextIn(id, k))).ToArray();
            Check(missing.Length == 0, $"{id} supplies all {keys.Length} entries, missing {missing.Length} {string.Join(", ", missing.Take(5))}");
        }
    }

    static void Discovery()
    {
        var errors = new List<string>();
        Loc.ResetCatalog(errors);
        Check(errors.Count == 0, $"the base game's descriptors and tables load without a complaint ({string.Join("; ", errors.Take(3))})");
        var languages = Loc.Languages;
        foreach (var id in Twelve)
        {
            Check(languages.Contains(id, StringComparer.Ordinal), $"{id} is discovered from game/localization/{id}/");
            var info = Loc.Describe(id);
            Check(info.HasDescriptor, $"{id} has a _language.json");
            Check(info.NativeName.Length > 0 && info.EnglishName.Length > 0,
                $"{id} names itself ('{info.NativeName}') and in English ('{info.EnglishName}')");
            Check(info.Flag == Flags[id], $"{id} flies {Flags[id]} (got '{info.Flag}')");
            var flag = Path.Combine(Repo, "game", "gfx", "flags", "flag_" + info.Flag.ToLowerInvariant() + ".png");
            Check(File.Exists(flag), $"{id}'s flag exists: {Path.GetFileName(flag)}");
            Check(info.CultureName.Length > 0 && Loc.CultureOf(id).Name == info.CultureName,
                $"{id} writes numbers in {info.CultureName}, a culture that exists");
            Check(Loc.PluralRules.Contains(info.Plural), $"{id} counts by '{info.Plural}', a rule the game knows");
            Check(!info.RightToLeft, $"{id} is written left to right");
            Check(Loc.Problems(id).Count == 0, $"{id} has no translation problem ({string.Join("; ", Loc.Problems(id).Take(2))})");

            // A partial translation is offered marked with its figure, never as a whole game: the
            // declared coverage must be the tables' own, within two points, and a language
            // that has (nearly) every line declares none.
            var english = Loc.Keys("english").Count();
            var actual = english == 0 ? 100.0 : 100.0 * (english - Loc.MissingKeys(id).Count) / english;
            if (actual >= 99.5)
                Check(!info.Partial, $"{id} has {actual:0.0}% of the English lines and is not marked partial");
            else
                Check(info.Partial && Math.Abs(info.Coverage - actual) <= 2.0,
                    $"{id} has {actual:0.0}% of the English lines and its descriptor says {info.Coverage}%");
        }
        Check(Loc.Describe("portuguese").CultureName == "pt-BR" && Loc.Describe("portuguese").NativeName == "Português (Brasil)",
            "Portuguese is the Brazilian text it is: pt-BR, Português (Brasil)");
        Check(Loc.Describe("english").NativeName == "English", "English is called English");
        Check(Loc.Describe("russian").NativeName == "Русский", "Russian keeps its own name, Русский");
        Check(Loc.Describe("chinese_simplified").TextLocale == "zh_CN" && Loc.Describe("cantonese").TextLocale == "zh_HK",
            "the engine's text locale is the culture written the engine's way (zh_CN, zh_HK)");
        foreach (var (id, family) in new[] { ("chinese_simplified", "Microsoft YaHei UI"), ("chinese_traditional", "Microsoft JhengHei UI"),
                     ("cantonese", "Microsoft JhengHei UI"), ("hindi", "Nirmala UI") })
            Check(Loc.FontsOf(id).FirstOrDefault() == family, $"{id}'s first typeface is {family}");
        Check(Loc.FontsOf("chinese_simplified").Any(f => f.StartsWith("Noto Sans CJK", StringComparison.Ordinal)) &&
              Loc.FontsOf("hindi").Any(f => f.StartsWith("Noto Sans Devanagari", StringComparison.Ordinal)),
            "Chinese and Hindi also name the Noto faces other systems ship");
        Check(Loc.FontsOf("french").Count == 0, "a Latin-script language names no typeface of its own");
        Check(Loc.Keys("english").Count() > 1000, "the descriptor is not a table: English still has its whole table");
        Check(!Loc.Keys("english").Any(key => key is "native_name" or "english_name" or "flag"),
            "no descriptor field leaks into a table as a key");
    }

    static void Fallback()
    {
        Loc.ResetCatalog();
        const string probe = "probe.language_foundation.only_in_english";
        Loc.Merge("english", "{ \"" + probe + "\": \"Only in English\", \"probe.language_foundation.both\": \"Both, English\" }", null);
        Loc.Merge("french", "{ \"probe.language_foundation.both\": \"Les deux\", \"probe.language_foundation.empty\": \"\" }", null);
        Loc.Merge("english", "{ \"probe.language_foundation.empty\": \"Empty in French\" }", null);
        Loc.Language = "french";
        Check(Loc.Get(probe) == "Only in English", "a key French does not have reads in English");
        Check(!Loc.IsTranslated(probe), "and the catalogue says so (IsTranslated is false)");
        Check(Loc.Get("probe.language_foundation.both") == "Les deux" && Loc.IsTranslated("probe.language_foundation.both"),
            "a key French has reads in French");
        Check(Loc.Get("probe.language_foundation.empty") == "Empty in French", "an empty French line counts as untranslated and reads in English");
        Check(Loc.Get("probe.language_foundation.nowhere") == "probe.language_foundation.nowhere", "a key nobody has reads as itself");
        Loc.Language = "hindi";
        Check(Loc.Get(probe) == "Only in English" && Loc.DisplayName("hindi") == "हिन्दी",
            "a language with no table at all reads English and still names itself");
        Loc.Language = "english";
    }

    static void PluralFollowsTheTextRead()
    {
        Loc.ResetCatalog();
        const string key = "{0} probe divisions";
        Loc.Merge("english", "{ \"" + key + "\": \"{0} probe division\", \"" + key + "|many\": \"{0} probe divisions\" }", null);
        Loc.Language = "chinese_simplified";
        Check(Plural.Key(key, 5) == key + "|many", "an untranslated line counts by English grammar under Chinese (5 → the plural row)");
        Loc.Merge("chinese_simplified", "{ \"" + key + "\": \"{0} 个探测师\" }", null);
        Check(Plural.Key(key, 5) == key, "a translated line counts by the language's own rule (single → one row)");
        Loc.Language = "russian";
        Check(Loc.PluralRuleOf("russian") == "slavic", "Russian still counts the Slavic way");
        Loc.Language = "english";
    }

    static void ModLanguage()
    {
        var root = Path.Combine(Path.GetTempPath(), "dof-language-mod-" + Guid.NewGuid().ToString("N"));
        try
        {
            var klingon = Path.Combine(root, "localization", "klingon");
            var french = Path.Combine(root, "localization", "french");
            Directory.CreateDirectory(klingon);
            Directory.CreateDirectory(french);
            File.WriteAllText(Path.Combine(klingon, "_language.json"),
                "// a mod's language\n{ \"id\": \"klingon\", \"native_name\": \"tlhIngan Hol\", \"english_name\": \"Klingon\", " +
                "\"flag\": \"mng\", \"culture\": \"en-GB\", \"plural\": \"single\", \"fonts\": \"Some Family, Another Family\", \"direction\": \"ltr\" }");
            File.WriteAllText(Path.Combine(klingon, "00_klingon.json"), "{ \"Settings\": \"SeHlaw\" }");
            File.WriteAllText(Path.Combine(french, "_language.json"), "{ \"flag\": \"BEL\" }");
            File.WriteAllText(Path.Combine(french, "zz_mod_wording.json"), "{ \"Settings\": \"Réglages du mod\" }");

            Loc.ResetCatalog();
            var errors = new List<string>();
            Loc.LoadDirectory(Path.Combine(root, "localization"), errors);
            Check(errors.Count == 0, $"a mod's localization folder loads cleanly ({string.Join("; ", errors.Take(3))})");
            Check(Loc.Languages.Contains("klingon"), "a mod adds a language by adding a folder");
            var info = Loc.Describe("klingon");
            Check(info.NativeName == "tlhIngan Hol" && info.EnglishName == "Klingon" && info.Flag == "MNG" &&
                  info.CultureName == "en-GB" && info.Plural == "single",
                "the mod language's descriptor is read, its flag tag upper-cased");
            Check(info.Fonts.SequenceEqual(new[] { "Some Family", "Another Family" }), "fonts may be one comma-separated string");
            Loc.Language = "klingon";
            Check(Loc.Get("Settings") == "SeHlaw" && Loc.Get("Quit to desktop") == Loc.TextIn("english", "Quit to desktop"),
                "the mod language reads its own lines and English for the rest");
            Loc.Language = "french";
            Check(Loc.Get("Settings") == "Réglages du mod", "a mod overrides one line of an existing language");
            var frenchInfo = Loc.Describe("french");
            Check(frenchInfo.Flag == "BEL" && frenchInfo.NativeName == "Français" && frenchInfo.CultureName == "fr-FR",
                "a mod's descriptor changes only the fields it names (flag BEL, the rest the base game's)");

            var broken = new List<string>();
            LanguageDescriptor.Read(null, "broken", "{ \"plural\": \"dual\", \"direction\": \"up\", \"flag\": 3, \"colour\": \"red\", \"id\": \"other\" }",
                root, "broken/_language.json", broken);
            Check(broken.Count == 5, $"a broken descriptor is reported field by field, never fatal ({broken.Count}: {string.Join(" / ", broken)})");
            var coverageErrors = new List<string>();
            var partial = LanguageDescriptor.Read(null, "partial", "{ \"coverage\": 43.6 }", root, "partial/_language.json", coverageErrors);
            var wrong = LanguageDescriptor.Read(partial, "partial", "{ \"coverage\": 140 }", root, "partial/_language.json", coverageErrors);
            Check(partial.Coverage == 44 && wrong.Coverage == 44 && coverageErrors.Count == 1,
                $"coverage is read as a whole per cent, and a figure over 100 is reported and ignored ({string.Join(" / ", coverageErrors)})");
        }
        finally
        {
            Loc.Language = "english";
            Loc.ResetCatalog();
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    static void Template()
    {
        var template = Path.Combine(Repo, "mods", "_templates", "language_mod", "localization");
        Check(Directory.Exists(template), "mods/_templates/language_mod has a localization folder");
        Loc.ResetCatalog();
        var errors = new List<string>();
        var before = Loc.Languages.ToHashSet(StringComparer.OrdinalIgnoreCase);
        Loc.LoadDirectory(template, errors);
        var added = Loc.Languages.Where(id => !before.Contains(id)).ToList();
        Check(errors.Count == 0 && added.Count == 1, $"the template adds one language with no complaint ({string.Join(", ", added)}; {string.Join("; ", errors.Take(2))})");
        Check(Loc.Problems(added[0]).Count == 0, "the template's language passes the translation check");
        var flag = Path.Combine(Repo, "game", "gfx", "flags", "flag_" + Loc.Describe(added[0]).Flag.ToLowerInvariant() + ".png");
        Check(File.Exists(flag), "the template's flag exists");
        Loc.ResetCatalog();
    }

    static void Numbers()
    {
        Loc.ResetCatalog();
        bool culturesAvailable;
        try { culturesAvailable = CultureInfo.GetCultureInfo("de-DE").NumberFormat.NumberDecimalSeparator == ","; }
        catch (CultureNotFoundException) { culturesAvailable = false; }
        if (!culturesAvailable)
        {
            Console.WriteLine("SKIP language foundation: this runtime has no culture data (invariant globalization)");
            return;
        }

        foreach (var id in Twelve)
        {
            var own = Loc.CultureOf(id);
            var thread = Loc.InterfaceCultureOf(id);
            Check(1234567.891.ToString("N2", thread) == 1234567.891.ToString("N2", own) &&
                  new DateTime(2026, 12, 7).ToString("d", thread) == new DateTime(2026, 12, 7).ToString("d", own),
                $"{id}: the interface culture writes numbers and dates as {own.Name} does ({1234567.891.ToString("N2", thread)}, {new DateTime(2026, 12, 7).ToString("d", thread)})");
            Check(ReferenceEquals(thread.TextInfo, CultureInfo.InvariantCulture.TextInfo) || thread.TextInfo.CultureName.Length == 0,
                $"{id}: and cases text by the invariant rules");
        }
        Check(1234.5.ToString("N1", Loc.InterfaceCultureOf("german")) == "1.234,5", "German: 1.234,5");
        Check(1234.5.ToString("N1", Loc.InterfaceCultureOf("turkish")) == "1.234,5", "Turkish: 1.234,5");
        Check(1234.5.ToString("N1", Loc.InterfaceCultureOf("english")) == "1,234.5", "English: 1,234.5");
        Check(1234.5.ToString("N1", Loc.InterfaceCultureOf("french")).Replace(' ', ' ').Replace(' ', ' ') == "1 234,5",
            "French: 1 234,5 (a narrow space between thousands)");
        Check(1234567.ToString("N0", Loc.InterfaceCultureOf("hindi")) == "12,34,567", "Hindi groups by lakh: 12,34,567");
        Check(new DateTime(2026, 12, 7).ToString("d", Loc.InterfaceCultureOf("german")) == "07.12.2026", "German dates: 07.12.2026");
        Check(new DateTime(2026, 12, 7).ToString("d", Loc.InterfaceCultureOf("chinese_simplified")) == "2026/12/7", "Chinese dates: 2026/12/7");

        CultureInfo.CurrentCulture = Loc.InterfaceCultureOf("spanish");
        Check(Loc.Format("probe {0:N1}", 1234.5).EndsWith("1234,5", StringComparison.Ordinal) ||
              Loc.Format("probe {0:N1}", 1234.5).EndsWith("1.234,5", StringComparison.Ordinal),
            "Loc.Format writes in the thread's culture: a Spanish decimal comma");
    }

    static void TurkishIdentifiers()
    {
        Loc.ResetCatalog();
        CultureInfo raw;
        try { raw = CultureInfo.GetCultureInfo("tr-TR"); }
        catch (CultureNotFoundException) { Console.WriteLine("SKIP language foundation: no tr-TR culture data"); return; }

        // What the decision is about: the language's own culture would break these.
        if (raw.TextInfo.ToUpper('i') == 'İ')
            Check("ita".ToUpper(raw) == "İTA" && !StringComparer.Create(raw, true).Equals("ita", "ITA"),
                "under raw tr-TR, \"ita\".ToUpper() is \"İTA\" - the case this foundation keeps away from the interface thread");

        CultureInfo.CurrentCulture = Loc.InterfaceCultureOf("turkish");
        Check(1234.5.ToString("N1") == "1.234,5", "under the Turkish interface culture numbers are Turkish");
        Check("ita".ToUpper() == "ITA" && "INDIA".ToLower() == "india" && "i".ToUpper(CultureInfo.CurrentCulture) == "I",
            "and casing of tags and ids is invariant: ita → ITA, INDIA → india");
        Check(string.Equals("ita", "ITA", StringComparison.CurrentCultureIgnoreCase) &&
              "INFANTRY".StartsWith("inf", StringComparison.CurrentCultureIgnoreCase),
            "a culture-sensitive case-insensitive comparison of identifiers still matches");
        var ids = new List<string> { "india", "Iran", "iraq", "IRQ", "ind" };
        var invariant = ids.OrderBy(x => x, StringComparer.InvariantCulture).ToList();
        Check(ids.OrderBy(x => x, StringComparer.CurrentCulture).SequenceEqual(invariant),
            "a sort by the thread's culture orders identifiers as the invariant culture does (no Turkish ı before i)");

        // The code paths that take an identifier through casing, run under the Turkish thread
        // culture and under the raw one.
        foreach (var culture in new[] { Loc.InterfaceCultureOf("turkish"), raw })
        {
            CultureInfo.CurrentCulture = culture;
            var name = culture.Name.Length == 0 ? "the Turkish interface culture" : "raw " + culture.Name;
            Loc.Language = "ITALIAN";
            Check(Loc.Language == "italian", $"{name}: a language id is lower-cased invariantly (ITALIAN → italian)");
            Loc.Language = "english";
            Check(LanguageDescriptor.Read(null, "x", "{ \"flag\": \"ita\" }", "", "x", null).Flag == "ITA",
                $"{name}: a descriptor's flag tag is upper-cased invariantly (ita → ITA)");
            Check(FlagCatalog.Slug("ITALIAN_INFANTRY") == "italian_infantry", $"{name}: a flag slug lower-cases invariantly");
            Check(Plural.Of(5, "SINGLE") == Plural.Form.One && Plural.Of(5, "ONE-OTHER") == Plural.Form.Many,
                $"{name}: a plural rule's name is read case-insensitively and invariantly");
            Check(Loc.Describe("turkish").Flag == "TUR" && Loc.Problems("turkish").Count == 0, $"{name}: Turkish describes itself without a problem");
        }
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
    }

    static void CountryEditorLeavesFallbackAlone()
    {
        var document = new CountryEditorDocument { Tag = "ZZQ", Colour = "#336699" };
        document.Names["english"] = ("Probeland", "Probish");
        document.Names["french"] = ("Probeland", "");
        document.Names["german"] = ("Probeland", "Probisch");
        document.Names["russian"] = ("Пробландия", "пробский");
        var files = document.Files();
        Check(files.ContainsKey("localization/english/90_editor_zzq.json") && files.ContainsKey("localization/russian/90_editor_zzq.json"),
            "the country editor writes the names a language has of its own");
        Check(!files.ContainsKey("localization/french/90_editor_zzq.json"),
            "and does not pin the English name into French, where a later translation would be hidden by it");
        Check(files.ContainsKey("localization/german/90_editor_zzq.json"), "a language with its own adjective is still written");
    }
}
