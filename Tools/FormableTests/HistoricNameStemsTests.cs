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

    private static void VerifySnapshotTitles()
    {
        VerifyQualifiedSeat();
        VerifyDividedRegion();
        VerifyUnionTitles();
    }

    private static void VerifyDividedRegion()
    {
        var north = new Nation
        {
            Tag = "Z40", Name = "Z38", FoundNameKind = "region", FoundNameId = "cf_vk_4663",
            FoundNameBase = "Northern Vakaga", FoundNameForm = "federation",
            NameConvention = "auto", ReleasedFromId = 32
        };
        Loc.Language = "english";
        var title = north.DisplayName;
        Loc.Language = "russian";
        Equal(north.DisplayName, "Федерация Вакага · север", "translated partition in a dispatch");
        using (new Loc.StoredNameScope())
            Equal(NationNaming.Render(null, north, false), title, "partition title stays stable on disk");
        north.RetiredDay = 66472;
        Equal(north.DisplayName, "Федерация Вакага · север", "a retired source remains readable in history");
        north.FoundNameBase = "Northern Vakaga 2";
        Equal(north.DisplayName, "Федерация Вакага · север 2", "preserve a split ordinal");
        north.FoundNameId = "tr_07_4663";
        Equal(north.DisplayName, "Федерация Northern Vakaga 2", "unrelated parent remains literal");
    }

    private static void VerifyQualifiedSeat()
    {
        ScenarioHistory.UseBase();
        var seat = new Nation
        {
            Tag = "TB8", Name = "National Antalya", FoundNameKind = "region", FoundNameId = "tr_07",
            FoundNameBase = "National Antalya", FoundNameForm = "republic", StartIdeology = "nationalism",
            Ideology = "socialism", NameConvention = "auto"
        };
        Loc.Language = "english";
        var storedTitle = seat.DisplayName;
        Loc.Language = "russian";
        const string expected = "Национальная Республика Анталья";
        Equal(seat.DisplayName, expected, "snapshot keeps the founding prefix in Russian");
        Equal(seat.MapName, expected, "same title on the map");
        var campaign = new Campaign(2054);
        campaign.States.Add(new ScenarioState { Id = "tr_07", MapIndex = 1, Name = "Antalya" });
        Equal(NationNaming.Render(campaign, seat, false), expected, "campaign and snapshot agree");
        using (new Loc.StoredNameScope())
            Equal(NationNaming.Render(null, seat, false), storedTitle, "storage remains in the source language");
        Equal(seat.FoundNameBase, "National Antalya", "display leaves the saved recipe intact");
        seat.FoundNameId = "cm_es";
        Equal(seat.DisplayName, "Республика National Antalya", "mismatched seat is not guessed");
        seat.FoundNameId = "tr_07";
        seat.ExplicitCampaignName = true;
        seat.CustomName = "National Antalya";
        Equal(seat.DisplayName, "National Antalya", "custom title belongs to the player");
    }

    private static void VerifyUnionTitles()
    {
        ScenarioHistory.UseBase();
        var parent = new Nation
        {
            Tag = "RUS", Id = 46, Name = "Union State", FormedNationId = "union_state",
            Government = "presidential_republic", StartGovernment = "absolute_monarchy"
        };
        var victor = new Nation
        {
            Tag = "R07", Id = 338, Name = "Union State", CustomName = "Republic of Union State",
            FoundNameKind = "tag", FoundNameId = "RUS", NameConvention = "auto",
            NameProclaimed = true, NameSettledDay = 11189, ReleasedFromId = 46, RevoltParentId = 46,
            Government = "parliamentary_republic", FoundNameForm = "republic"
        };
        Loc.Language = "english";
        var campaign = new Campaign(42);
        campaign.Nations.Add(parent);
        campaign.Nations.Add(victor);
        foreach (var language in new[] { "english", "russian", "french", "german", "italian", "spanish",
            "portuguese", "turkish", "hindi", "chinese_simplified", "chinese_traditional", "cantonese" })
        {
            Loc.Language = language;
            var expected = Loc.Get("Union State");
            Equal(victor.MapName, expected, language + " inherited union on map");
            Equal(victor.DisplayName, expected, language + " inherited union in dossier");
            Equal(Loc.Get(NationNaming.TakeoverName(campaign, victor, parent)), expected, language + " new takeover");
            Equal(parent.DisplayName, Loc.GetOr("formable.union_state.name", expected), language + " formed union");
        }
        Loc.Language = "english";
        foreach (var (name, old) in new[] {
            ("Central African Republic", "Republic of Central African Republic"),
            ("Amazonian Federation", "Federation of Amazonian Federation"),
            ("Caspian Basin Federation", "Republic of Caspian Basin Federation") })
        {
            victor.NameConvention = name == "Amazonian Federation" ? "historic" : "auto";
            victor.Name = name;
            victor.CustomName = old;
            Equal(victor.MapName, name, old);
        }
        victor.CustomName = "Republic of Union State";
        victor.Name = "Russia";
        victor.FormedNationId = "restore_rus";
        victor.FormedNationDay = 23812;
        var restored = new Nation { Tag = "RUS", Name = "Russia", Government = victor.Government };
        foreach (var language in new[] { "english", "russian" })
        {
            Loc.Language = language;
            Equal(victor.DisplayName, restored.DisplayName, language + " later restoration supersedes automatic title");
            Equal(victor.CustomName, "Republic of Union State", "reading leaves the save intact");
        }
        Loc.Language = "english";
        victor.Name = "America";
        victor.FoundNameId = "USA";
        victor.FormedNationId = "restore_usa";
        victor.FormedNationDay = -1;
        victor.CustomName = "Republic of North Atlantic Continental Union";
        Equal(victor.DisplayName, new Nation { Tag = "USA", Name = "America", Government = victor.Government }.DisplayName,
            "undated restoration no longer repeats a former union");
        victor.Name = "Russia";
        victor.FoundNameId = "RUS";
        victor.FormedNationId = "restore_rus";
        victor.FormedNationDay = 23812;
        victor.CustomName = "Republic of Union State";
        victor.ExplicitCampaignName = true;
        Equal(victor.DisplayName, "Republic of Union State", "explicitly edited takeover");
        victor.ExplicitCampaignName = false;
        victor.CustomName = "Golden Union";
        Equal(victor.DisplayName, "Golden Union", "unrelated name remains");
        victor.CustomName = "Republic of Union State";
        victor.ReleasedFromId = victor.RevoltParentId = -1;
        Equal(victor.DisplayName, victor.CustomName, "no takeover provenance");
        var fsm = new Nation { Tag = "FSM", Name = "Federated States of Micronesia",
            StartGovernment = "absolute_monarchy", Government = "federation" };
        Equal(fsm.DisplayName, "Federated States of Micronesia", "Micronesia");
        if (NationNaming.IsCompleteTitle("Reunion") || NationNaming.IsCompleteTitle("Unionville"))
            throw new InvalidOperationException("Title detection needs a whole word");
    }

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
            VerifySnapshotTitles();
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
                // Keep the full catalogue title for historical records. The dated picker uses the short place name.
                Equal(original.DisplayName, stem, locale + " 1619 roster");
                Equal(original.MapName, stem, locale + " 1619 map");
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
        if (NationNaming.MigrateSaved(campaign, "0.12.2.1") != 0)
            throw new InvalidOperationException(locale + " a current archive must not rename a past government");
        Equal(east.FoundNameKind, "region", locale + " existing regional identity survives disk reload");
        Equal(east.FoundNameBase, "East", locale + " the recorded base survives unchanged");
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
        var newSeat = new Nation { Id = 496, Tag = "S12", FoundNameKind = "region", FoundNameId = "cm_es" };
        using (new Loc.StoredNameScope())
            NationNaming.RecordSeatName(campaign, newSeat, campaign.Nations[0], "Eastern");
        Equal(newSeat.FoundNameKind, "direction", locale + " anchor chosen before the first save");
        Equal(newSeat.FoundNameId, "east:tag:CMR", locale + " live parent stored as a recipe");
        Equal(newSeat.FoundNameBase, "East Cameroon", locale + " recorded in the source language");
        Equal(newSeat.Name, newSeat.FoundNameBase, locale + " no bare compass name in the chronicle");
    }

    private static void Equal(string actual, string expected, string context)
    {
        if (actual != expected)
            throw new InvalidOperationException($"Historic name stems {context}: expected '{expected}', got '{actual}'.");
    }
}
