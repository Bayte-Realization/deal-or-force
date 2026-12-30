// SPDX-License-Identifier: GPL-3.0-only
using System;
using DealOrForce.Modding;
using DealOrForce.Simulation;

internal static class AtlasCaptionTests
{
    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("A07 " + detail);
    }

    private static Campaign Opening(string year)
    {
        var world = ScenarioLibrary.Create(ScenarioLibrary.Find(year), 42);
        new ModLoader().ApplyCampaignData(world);
        CountryNames.Remember(world);
        return world;
    }

    private static CampaignRenderSnapshot Read(Campaign c, CampaignRenderSnapshot previous = null) =>
        CampaignRenderSnapshot.Capture(c, previous, CountryRankings.Weights.Default, (previous?.Version ?? 0) + 1);

    private static void Caption(Campaign c, CampaignRenderSnapshot snap, string tag, string expected)
    {
        var n = c.NationByTag(tag);
        Check(snap.TryGetNation(n.Id, out var row), "snapshot " + tag);
        Check(row.DisplayName == n.DisplayName && row.MapName == n.MapName &&
            row.AtlasLabel == CountryAtlasNames.Candidate(n, n.DisplayName), "source " + tag);
        Check((row.AtlasLabel ?? row.MapName) == expected, $"{tag} {row.AtlasLabel ?? row.MapName} vs {expected}");
    }

    [TestSuite("--atlas-captions-only", IncludeInDefaultRun = false,
        Description = "A07 map names, old saves, linguistic collisions, cache and mod overrides")]
    public static void Run()
    {
        var language = Loc.Language;
        try
        {
            Captions1619();
            Captions1854();
            Collisions();
            Generated();
            PoliticalNames();
            Console.WriteLine("PASS A07 atlas captions in two languages, cache, source titles, old recipes, player and overlays");
        }
        finally
        {
            Loc.ResetCatalog();
            Loc.Language = language;
        }
    }

    private static void Captions1619()
    {
        Loc.Language = "english";
        var c = Opening("1619");
        var fingerprint = CampaignFingerprint.Of(c);
        var snap = Read(c);
        Caption(c, snap, "ABK", "Abkhazia");
        Caption(c, snap, "KAK", "Kakheti");
        Caption(c, snap, "KTL", "Kartli");
        Caption(c, snap, "JPN", "Japan");
        Caption(c, snap, "KOR", "Joseon Korea");
        Caption(c, snap, "HAB", "Austria");
        Ottoman(c, snap);
        Check(ReferenceEquals(snap.Nations, Read(c, snap).Nations), "unchanged rows reused");
        Loc.Language = "russian";
        var translated = Read(c, snap);
        Caption(c, translated, "ABK", "Абхазия");
        Caption(c, translated, "JPN", "Япония");
        Ottoman(c, translated);
        Check(snap.TryGetNation(c.NationByTag("JPN").Id, out var old) && old.AtlasLabel == "Japan",
            "previous immutable language");
        Check(CampaignFingerprint.Of(c) == fingerprint, "atlas reads leave the campaign untouched");
    }

    private static void Captions1854()
    {
        var c = Opening("1854");
        Loc.Language = "english";
        var snap = Read(c);
        Caption(c, snap, "AUT", "Austria");
        Caption(c, snap, "ESP", "Spain");
        Ottoman(c, snap);
        Caption(c, snap, "JPN", "Japan");
        var austria = c.NationByTag("AUT");
        Check(austria.DisplayName == "Austrian Empire", "official title retained");
        Loc.Language = "russian";
        snap = Read(c, snap);
        Caption(c, snap, "AUT", "Австрия");
        Caption(c, snap, "ESP", "Испания");
        Ottoman(c, snap);
        Caption(c, snap, "JPN", "Япония");

        austria.FactionId = "temporary";
        var contested = Read(c, snap);
        Check(contested.TryGetNation(austria.Id, out var faction) && faction.AtlasLabel is null &&
            !ReferenceEquals(contested.Nations, snap.Nations), "caption invalidates an otherwise identical row");
        austria.FactionId = "";
        snap = Read(c, contested);
        Caption(c, snap, "AUT", "Австрия");
        const string chosen = "Северная Республика 2";
        austria.ExplicitCampaignName = true;
        austria.CustomName = chosen;
        snap = Read(c, snap);
        Caption(c, snap, "AUT", chosen);
        austria.ExplicitCampaignName = false;
        austria.CustomName = "";
        snap = Read(c, snap);
        Caption(c, snap, "AUT", "Австрия");
        Loc.Merge("russian", """{"country.AUT.name.1854":"Дунайская корона и её земли"}""", null);
        snap = Read(c, snap);
        Caption(c, snap, "AUT", "Дунайская корона и её земли");
        OttomanOverrides(c, snap);
        Loc.ResetCatalog();
        Loc.Language = "russian";
        Caption(c, Read(c, snap), "AUT", "Австрия");
        Caption(c, Read(c, snap), "OTT", "Османы");
        Loc.Language = "english";
        austria.Name = "A different state";
        Check(CountryAtlasNames.Candidate(austria, austria.DisplayName) is null, "same tag, other identity");
    }

    private static void Ottoman(Campaign c, CampaignRenderSnapshot snap)
    {
        var (menu, map) = Loc.Language switch
        {
            "english" => ("Ottoman Empire", "Ottomans"),
            "russian" => ("Османская империя", "Османы"),
            _ => throw new InvalidOperationException("Unexpected Ottoman caption test language")
        };
        var n = c.NationByTag("OTT");
        Check(n.DisplayName == menu && n.MapName == menu, "full Ottoman picker title");
        Caption(c, snap, "OTT", map);
        // Even a long title matching the old roster must not revive the opening dynasty.
        var republic = n.FlagPoliticsPreview("parliamentary_republic", n.Ideology);
        var changed = n.FlagPoliticsPreview(n.Government, "liberalism");
        Check(CountryAtlasNames.Candidate(republic, menu) is null, "Ottoman government changed");
        Check(CountryAtlasNames.Candidate(changed, menu) is null, "Ottoman ideology changed");
    }

    private static void OttomanOverrides(Campaign c, CampaignRenderSnapshot snap)
    {
        Loc.Merge("russian", """{"country.OTT.map.1854":"Порта"}""", null);
        var renamed = Read(c, snap);
        Caption(c, renamed, "OTT", "Порта");
        Loc.Merge("russian", """{"country.OTT.name.1854":"Морская держава"}""", null);
        Caption(c, Read(c, renamed), "OTT", "Морская держава");
    }

    private static void Collisions()
    {
        var choices = new CountryAtlasNames.Choices();
        choices.Reserve("Northern March", "Ségou");
        choices.Reserve("Southern March", "SEGOU");
        choices.Reserve("Federation", "Озёра");
        choices.Reserve("ОЗЕРА", null);
        Check(choices.Choose("Northern March", "Ségou") == "Northern March" &&
            choices.Choose("Southern March", "SEGOU") == "Southern March", "two competing short names");
        Check(choices.Choose("Federation", "Озёра") == "Federation", "full human name reserved first");
        choices.Clear();
        choices.Reserve("Republic of PR9", "Salyan");
        choices.Reserve("Republic of Salyan", "Salyan");
        Check(choices.Choose("Republic of PR9", "Salyan") == "Salyan" &&
            choices.Choose("Republic of Salyan", "Salyan") == "Republic of Salyan", "one damaged candidate");
        choices.Reserve("SALYAN", null);
        Check(choices.Choose("Republic of PR9", "Salyan") == "Republic of PR9", "full human title blocks a repair");
        choices.Clear();
        choices.Reserve("Federation", "Озёра");
        Check(choices.Choose("Federation", "Озёра") == "Озёра", "former conflict released");
    }

    private static void PoliticalNames()
    {
        Loc.Language = "english";
        var c = Opening("2024");
        var n = c.NationByTag("MNG");
        n.FoundNameKind = "culture_adj";
        n.FoundNameId = "han";
        n.FoundNameForm = n.Government = "federation";
        n.FoundNameBase = "Chinese";
        n.NameConvention = "auto";
        n.SecededFromId = c.NationByTag("RUS").Id;
        var initial = Read(c);
        Caption(c, initial, n.Tag, "Chinese Federation");
        Loc.Language = "russian";
        var translated = Read(c, initial);
        Caption(c, translated, n.Tag, "Китайская Федерация");
        Loc.Language = "english";
        Caption(c, Read(c, translated), n.Tag, "Chinese Federation");
        n.FoundNameKind = "culture";
        n.FoundNameForm = "republic";
        Check(CountryAtlasNames.Candidate(n, n.DisplayName) is null, "people's homeland is not a political name");
    }

    private static void Generated()
    {
        var n = new Nation { Tag = "EE3", Name = "E71", FoundNameKind = "region", FoundNameId = "mt_12",
            FoundNameBase = "E71", NameConvention = "auto", FoundNameForm = "republic", SecededFromId = 4 };
        Check(CountryAtlasNames.Candidate(n, n.DisplayName) == "Gżira", "regional key instead of a recycled code");
        n.FoundNameId = "gh_np";
        Check(CountryAtlasNames.Candidate(n, n.DisplayName) == "Northern Region", "compass is anchored in its own region");
        n.FoundNameKind = "literal";
        Check(CountryAtlasNames.Candidate(n, n.DisplayName) is null, "literal is not a recipe");
        var survivor = new Nation
        {
            Name = "Turkey", Tag = "TF4", CustomName = "Republic of Northern Eastern 3",
            Movement = new MovementState { Id = "underground_tf4", Landless = false, Exile = true },
            NameProclaimed = true, NameSettledDay = 39841, ReleasedFromId = 1295, FoundNameKind = "tag",
            FoundNameId = "TB3", Government = "federation", NameConvention = "auto"
        };
        Check(CountryAtlasNames.Candidate(survivor, survivor.DisplayName) == "Turkey · Federation", "landed takeover");
        Loc.Language = "russian";
        Check(CountryAtlasNames.Candidate(survivor, survivor.DisplayName) == "Турция · Федерация", "translated takeover");
        survivor.ExplicitCampaignName = true;
        Check(CountryAtlasNames.Candidate(survivor, survivor.DisplayName) is null, "explicit number is protected");
        survivor.ExplicitCampaignName = false;
        survivor.Movement.Landless = true;
        Check(CountryAtlasNames.Candidate(survivor, survivor.DisplayName) is null, "active movement");
        Loc.Language = "english";
        n.FoundNameKind = "region";
        n.FoundNameId = "fr_gf_4258";
        n.FoundNameBase = "Eastern French Guiana 2";
        Check(CountryAtlasNames.Candidate(n, n.DisplayName) == "Eastern French Guiana", "split serial");
        n.FormedNationId = "example";
        Check(CountryAtlasNames.Candidate(n, "A new federation") is null, "formed identity");
        n.FormedNationId = "";
        n.FactionId = "example";
        Check(CountryAtlasNames.Candidate(n, "A political movement") is null, "political group");
    }
}
