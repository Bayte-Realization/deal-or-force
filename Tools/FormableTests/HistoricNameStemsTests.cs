using System;
using System.Collections.Generic;
using System.Text.Json;
using DealOrForce.Simulation;

internal static class HistoricNameStemsTests
{
    // Recipe from the May 2091 autosave. The current cabinet need not match
    // the founding form; localisation must honour the recipe stored at birth.
    private static Nation Successor() => new()
    {
        Id = 793, Tag = "MLD", Name = "Republic of Principality of Moldavia",
        FoundNameKind = "tag", FoundNameId = "MOL", FoundNameForm = "republic",
        FoundNameBase = "Principality of Moldavia", Government = "military_junta", Ideology = "nationalism"
    };

    [TestSuite("--historic-name-stems-only", Order = 3464, IncludeInDefaultRun = false,
        Description = "Founding titles, historical rosters, saved recipes and custom names in twelve languages")]
    public static void Run()
    {
        var language = Loc.Language;
        var folder = ScenarioHistory.Folder;
        var root = ScenarioHistory.Root;
        var inherits = ScenarioHistory.Inherits;
        try
        {
            ScenarioHistory.Use("1619");
            var original = new Nation
            {
                Tag = "MOL", Name = "Principality of Moldavia", Government = "absolute_monarchy",
                StartGovernment = "absolute_monarchy", Ideology = "traditionalism", StartIdeology = "traditionalism"
            };
            var successor = Successor();
            (string Locale, string Stem, string Title)[] translations =
            [
                ("english", "Moldavia", "Republic of Moldavia"),
                ("russian", "Молдавия", "Республика Молдавия"),
                ("french", "Moldavie", "République de Moldavie"),
                ("german", "Moldau", "Republik Moldau"),
                ("italian", "Moldavia", "Repubblica di Moldavia"),
                ("portuguese", "Moldávia", "República de Moldávia"),
                ("spanish", "Moldavia", "República de Moldavia"),
                ("turkish", "Boğdan", "Boğdan Cumhuriyeti"),
                ("hindi", "मोल्दाविया", "मोल्दाविया गणराज्य"),
                ("chinese_simplified", "摩尔达维亚", "摩尔达维亚共和国"),
                ("chinese_traditional", "摩爾達維亞", "摩爾達維亞共和國"),
                ("cantonese", "摩爾達維亞", "摩爾達維亞共和國")
            ];
            foreach (var (locale, stem, title) in translations)
            {
                Loc.Language = locale;
                var historical = CountryNames.Of("MOL");
                Equal(original.DisplayName, historical, locale + " original roster");
                if (locale == "english") Equal(historical, "Principality of Moldavia", "English title retained");
                if (locale == "russian") Equal(historical, "Молдавское княжество", "Russian title retained");
                Equal(NationNaming.BaseOf(null, successor), stem, locale + " historic stem");
                Equal(CountryNames.Resolve(successor, true), stem, locale + " short form");
                Equal(successor.DisplayName, title, locale + " composed title");
                Equal(successor.Name, "Republic of Principality of Moldavia", locale + " old record stays intact");
                Equal(successor.FoundNameBase, "Principality of Moldavia", locale + " source remains intact");
                CheckRegionalMigration(locale);
            }
            Loc.Language = "english";
            Equal(successor.DisplayName, "Republic of Moldavia", "switching back");
            foreach (var (raw, expected) in new (string, string)[]
            {
                ("Republic of Principality of Moldavia", "Moldavia"),
                ("Kingdom of South Principality of Moldavia", "South Moldavia"),
                ("Республика Мегрельское княжество", "Мегрелия"),
                ("Княжество Валахия", "Валахия"),
                ("Великое герцогство Тосканское", "Тоскана"),
                ("Миланское герцогство", "Милан"),
                ("Савойское герцогство", "Савойя"),
                ("Мегрельское княжество на юге", "Мегрельское княжество на юге"),
                ("Principauté d'Anhalt", "Anhalt"),
                ("Principauté d’Anhalt", "Anhalt"),
                ("Grand Duchy of Tuscany", "Tuscany"),
                ("托斯卡纳大公国", "托斯卡纳"),
                ("安哈爾特侯國", "安哈爾特"),
                ("Toskana Büyük Dükalığı", "Toskana"),
                ("टस्कनी ग्रैंड डची", "टस्कनी"),
                ("Ducado da Baviera", "Baviera"),
                ("Provisional Government of Andorra", "Andorra"),
                ("Вольная Бавария", "Бавария"),
                ("Central African Republic", "Central African Republic"),
                ("North Central African Republic", "North Central African Republic"),
                ("The Principality of Amber", "The Principality of Amber"),
                ("Principality of", "Principality of"),
                ("公国", "公国")
            }) Equal(NationNaming.WithoutFormOfState(raw), expected, raw);

            successor.CustomName = "Principality of Painted Hills";
            Equal(successor.DisplayName, successor.CustomName, "custom name wins");
            Equal(CountryNames.Resolve(successor, true), successor.CustomName, "custom map name wins");
            successor.CustomName = "";
            var savedTranslation = Loc.TextIn("english", "country.MOL.name");
            try
            {
                var errors = new List<string>();
                Loc.Merge("english", """{"country.MOL.name":"Riverland"}""", errors);
                if (errors.Count != 0) throw new InvalidOperationException(string.Join(", ", errors));
                Equal(successor.DisplayName, "Republic of Riverland", "the mod's own stem wins");
                Loc.Merge("english", """{"country.MOL.name":"Central African Republic"}""", errors);
                Equal(successor.DisplayName, "Central African Republic", "a complete name survives");
                Equal(CountryNames.Resolve(successor, true), "Central African Republic", "complete map name");
            }
            finally
            {
                Loc.Merge("english", JsonSerializer.Serialize(new Dictionary<string, string>
                    { ["country.MOL.name"] = savedTranslation }), new List<string>());
            }
            Equal(successor.DisplayName, "Republic of Moldavia", "original catalogue restored");
            Console.WriteLine("PASS historic name stems: 12 locales, original and successor, custom name, mod and directions");
        }
        finally
        {
            ScenarioHistory.Use(folder, root, inherits);
            Loc.Language = language;
        }
    }

    private static void CheckRegionalMigration(string locale)
    {
        var campaign = new Campaign(20261019);
        campaign.Nations.Add(new Nation { Id = 0, MapIndex = 1, Tag = "CMR", Name = "Cameroon" });
        campaign.States.Add(new ScenarioState { Id = "cm_es", MapIndex = 1, Name = "East", NationMapIndex = 1 });
        campaign.States.Add(new ScenarioState { Id = "cm_en", MapIndex = 2, Name = "Far North", NationMapIndex = 1 });
        var east = new Nation
        {
            Id = 1, Tag = "S09", Name = "Republic of East", ReleasedFromId = 0,
            FoundNameKind = "region", FoundNameId = "cm_es", FoundNameBase = "East", FoundNameForm = "republic"
        };
        var named = new Nation
        {
            Id = 2, Tag = "S10", ReleasedFromId = 0, CustomName = "Amber Hills",
            FoundNameKind = "region", FoundNameId = "cm_es", FoundNameBase = "East"
        };
        var compound = new Nation
        {
            Id = 3, Tag = "S11", ReleasedFromId = 0,
            FoundNameKind = "region", FoundNameId = "cm_en", FoundNameBase = "Far North"
        };
        // Checkpoint 2054-01-01. The save contains a valid region recipe
        // with an existing directional base. The immediate parent differs from the naming anchor.
        var settled = new Nation
        {
            Id = 437, Tag = "N03", Name = "Beti Republic", NameProclaimed = true, NameSettledDay = 10794,
            FoundNameKind = "region", FoundNameId = "cm_es", FoundNameForm = "republic",
            FoundNameBase = "East Republic of Nigeria", ReleasedFromId = 402, SecededFromId = 495
        };
        campaign.Nations.Add(new Nation { Id = 402, Tag = "N02", Name = "Nigeria", CustomName = "Republic of Nigeria" });
        campaign.Nations.Add(new Nation { Id = 495, Tag = "BAM", Name = "Beti Republic" });
        campaign.Nations.Add(settled);
        campaign.Nations.AddRange(new[] { east, named, compound });
        if (NationNaming.MigrateLegacy(campaign) != 1 || NationNaming.MigrateLegacy(campaign) != 0)
            throw new InvalidOperationException(locale + " expected one idempotent regional name repair");
        Equal(east.FoundNameKind, "direction", locale + " bare compass word");
        Equal(east.FoundNameId, "east:tag:CMR", locale + " parent anchor");
        Equal(named.FoundNameKind, "region", locale + " custom recipe intact");
        Equal(named.CustomName, "Amber Hills", locale + " custom name intact");
        Equal(compound.FoundNameKind, "region", locale + " compound region intact");
        Equal(settled.FoundNameKind, "region", locale + " anchored region kind intact");
        Equal(settled.FoundNameId, "cm_es", locale + " anchored region ID intact");
        Equal(settled.FoundNameBase, "East Republic of Nigeria", locale + " anchored base intact");
    }

    private static void Equal(string actual, string expected, string context)
    {
        if (actual != expected)
            throw new InvalidOperationException($"Historic name stems {context}: expected '{expected}', got '{actual}'.");
    }
}
