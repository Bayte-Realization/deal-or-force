// SPDX-License-Identifier: GPL-3.0-only
using System;
using DealOrForce.Modding;
using DealOrForce.Simulation;

internal static class CountryNameSearchTests
{
    private static void Check(bool value, string detail)
    {
        if (!value) throw new InvalidOperationException("A07 search " + detail);
    }

    private static bool Find(Nation n, string text) => new CountryNameSearch(text).Matches(n, exactTag: true);

    [TestSuite("--country-name-search-only", IncludeInDefaultRun = false,
        Description = "A07 search by tag, old title, variants and localized atlas names")]
    public static void Run()
    {
        var language = Loc.Language;
        try
        {
            Loc.Language = "english";
            Search1854();
            Search1619();
            Search2024();
            Console.WriteLine("PASS A07 tag, multilingual search, reform, accents, spelling choices and overlay removal");
        }
        finally
        {
            Loc.ResetCatalog();
            Loc.Language = language;
        }
    }

    private static Campaign Opening(string year)
    {
        var c = ScenarioLibrary.Create(ScenarioLibrary.Find(year), 42);
        new ModLoader().ApplyCampaignData(c);
        CountryNames.Remember(c);
        return c;
    }

    private static void Search1854()
    {
        var c = Opening("1854");
        var japan = c.NationByTag("JPN");
        var austria = c.NationByTag("AUT");
        var korea = c.NationByTag("KOR");
        var france = c.NationByTag("FRA");
        Check(Find(japan, "jpn") && Find(japan, "Japan") && Find(japan, "Tokugawa Shogunate"), "tag, caption, full name");
        Check(!Find(korea, "South Korea"), "no modern state on an early bookmark");
        LanguageChange(c, japan, austria);

        var cached = new CountryNameSearch("Japan", c);
        Check(cached.Matches(japan), "cached current identity");
        japan.CustomName = "Northern Territories 2";
        japan.ExplicitCampaignName = true;
        Check(new CountryNameSearch(japan.CustomName, c).Matches(japan), "new title before next publication");
        japan.CustomName = "";
        japan.ExplicitCampaignName = false;
        Check(!new CountryNameSearch("Northern Territories 2", c).Matches(japan), "former manual label released");
        var oldTitle = france.DisplayName;
        c.Chronicle.Record(c, "reform", france.Id, isPublic: false);
        var recorded = c.Chronicle.Entries[^1];
        var reason = PoliticsCore.SetRegime(c, france, "parliamentary_republic", "liberalism", RegimeCause.ConstituentElection);
        Check(reason.Length == 0 && france.DisplayName != oldTitle, "political change " + reason);
        Check(recorded.ActorName == oldTitle && Find(france, oldTitle) && Find(france, france.DisplayName),
            "old title in chronicle, old and new names in search");

        var formed = new Nation { Name = "Ségou", Tag = "KOR", FoundNameKind = "literal", FoundNameBase = "Ségou",
            FoundNameId = "Ségou", SecededFromId = 7 };
        Check(Find(formed, "segou") && !Find(formed, "Joseon") && !Find(formed, "South Korea"), "recycled tag and accent");
        formed.ExplicitCampaignName = true;
        formed.CustomName = "Marches of the North 2";
        Check(Find(formed, "North 2"), "manual name");
    }

    private static void LanguageChange(Campaign c, Nation japan, Nation austria)
    {
        var fingerprint = CampaignFingerprint.Of(c);
        Loc.Language = "russian";
        Check(Find(austria, "Austrian Empire") && Find(austria, "Австрия"), "English opening title after language change");
        Check(Find(japan, "сегунат") && Find(japan, "Япония") && Find(japan, "Japan"), "е, ё, local and previous captions");
        Loc.Language = "english";
        var loaded = Loc.LoadedNameTables().Length;
        Check(Find(austria, "Австрийская империя") && Find(japan, "Япония"), "Russian aliases retained");
        Check(Loc.LoadedNameTables().Length == loaded && CampaignFingerprint.Of(c) == fingerprint,
            "no language preload or simulation change");

        var restored = new Nation { Tag = "BAM", Name = "Bambara", SecededFromId = 237 };
        Check(Find(restored, "Бамбара"), "translation of an old saved literal after language change");
    }

    private static void Search1619()
    {
        var c = Opening("1619");
        // The new scenario owns fresh localization tables. Visit both
        // languages in this world rather than retaining an unloaded mod.
        Loc.Language = "russian";
        var kartli = c.NationByTag("KTL").DisplayName;
        var kakheti = c.NationByTag("KAK").DisplayName;
        Loc.Language = "english";
        Check(kartli == "Картли" && kakheti == "Кахетия" && Find(c.NationByTag("KTL"), kartli) && Find(c.NationByTag("KAK"), kakheti),
            "localized Caucasus opening names over full roster titles");
    }

    private static void Search2024()
    {
        var c = Opening("2024");
        var belarus = c.NationByTag("BLR");
        Check(Find(belarus, "Belarus") && Find(belarus, "Belorussia"), "both selectable spellings");
        var tag = new Nation { Name = "River March", Tag = "TST" };
        Loc.Merge("english", """{"country.TST.name":"River March"}""", null);
        Loc.Merge("russian", """{"country.TST.name":"Речной край"}""", null);
        Check(Find(tag, "Речной край"), "loaded overlay language");
        Loc.ResetCatalog();
        Loc.Language = "english";
        Check(!Find(tag, "Речной край"), "no stale overlay after unloading");
    }
}
