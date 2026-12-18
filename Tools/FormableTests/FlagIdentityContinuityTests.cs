using System;
using System.IO;
using System.Linq;
using DealOrForce.Modding;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Eras;

internal static class FlagIdentityContinuityTests
{
    [TestSuite("--flag-identity-only", Order = 3219, IncludeInDefaultRun = false,
        Description = "Restored roster flags, allocated namesakes, era changes and manual or workshop replacements")]
    public static void Run()
    {
        try
        {
            SpriteCatalog.Load();
            CheckContinuingCourt(Start("1619"));
            var industrial = Start("1854");
            CheckSpanishRepublic(industrial, "1854", "flag_esp_absolute_monarchy");
            CheckCanada(industrial);
        }
        finally
        {
            ScenarioHistory.UseBase();
            ModOverlayPolicy.SetScenarioLayer(null);
            ModOverlayPolicy.Reset();
            FlagDesignCatalog.ResetCatalog();
        }
    }

    private static Campaign Start(string year)
    {
        var world = ScenarioLibrary.Create(ScenarioLibrary.Find(year), 42);
        new ModLoader().ApplyCampaignData(world);
        Require(ScenarioWorldCheck.AttachMap(world, out _) &&
            world.HistoryFolder == year && world.HistoricalEra is { Continuous: true }, year + " map and clock");
        CountryNames.Remember(world);
        return world;
    }

    private static void Expect(Campaign world, Nation nation, string expected)
    {
        var random = world.Random.State;
        var actual = FlagCatalog.Resolve(world, nation);
        var stem = "flag_" + nation.Tag.ToLowerInvariant();
        foreach (var insignia in new[] { false, true })
        {
            var direct = FlagCatalog.DisplayOverride(world, nation, stem, insignia, out var draw);
            var visible = direct.Length == 0 ? actual : direct;
            Require(actual == expected && visible == expected && !draw && SpriteCatalog.Has(expected),
                $"{world.HistoricalEra.Id} {nation.Tag} expected {expected}, resolved {actual}, display {visible}, draw={draw}");
        }
        Require(world.Random.State == random, "flag resolution changed the campaign RNG");
    }

    private static void Choose(Campaign world, Nation nation, string id)
    {
        var order = new SetNationalCosmeticsCommand
        {
            IssuerId = nation.Id, TargetNationId = nation.Id, CustomName = nation.CustomName,
            CustomFlag = id, CustomFlagDesignJson = ""
        };
        order.Apply(world);
        Require(order.Refusal.Length == 0 && nation.CustomFlag == id, $"cannot select '{id}': {order.Refusal}");
    }

    private static void CheckContinuingCourt(Campaign c)
    {
        const string court = "flag_pap_court_1619";
        const string shuisky = "flag_moscow_shuisky_standard";
        var pap = c.NationByTag("PAP");
        var fra = c.NationByTag("FRA");
        var rus = c.NationByTag("RUS");
        var spain = c.NationByTag("ESP");
        const string burgundy = "flag_esp_traditionalism";
        const string republic = "flag_esp_republic_1854";
        Require(pap?.CustomFlag == "vat" && fra != null && rus != null &&
            spain?.StartGovernment == "absolute_monarchy", "1619 baseline and PAP legacy opening value");
        Expect(c, pap, court);
        Expect(c, rus, "flag_rus_court_1619");
        StateEvolution.Assess(spain, 1, "confessional", 1, 0, false);
        Expect(c, spain, burgundy);
        var map = c.ProvinceMap;
        var home = Enumerable.Range(1, map.ProvinceCount).Where(p => map.ProvinceToNation[p] == pap.MapIndex).ToArray();
        Require(home.Length > 0 && c.ScenarioTerritories.ContainsKey("PAP"), "Papal bookmark provinces");
        StatePartition.Annex(c, home, fra, asConquest: false);
        Require(!c.HasOwnedLand(pap), "PAP must be off the map before restoration");
        var regions = home.Select(p => (int)map.ProvinceToState[p]).Distinct()
            .Where(i => i != fra.CapitalStateMapIndex && c.StateByMapIndex(i)?.Population > 0).ToList();
        var restored = CountryRelease.Release(c, fra, new CountryRelease.ReleaseOptions
        {
            StateMapIndices = regions, RestoredTag = "PAP", AsSubject = true, SubjectType = "puppet",
            Government = pap.Government, Ideology = pap.Ideology
        }, out var feedback);
        Require(ReferenceEquals(restored, pap) && pap.AnswersTo(fra.Id) && pap.ReleasedFromId == fra.Id &&
            pap.CustomFlag == "vat", "reactivated PAP as a direct subject: " + feedback);
        Expect(c, pap, court);

        // A temporary country with a matching code must still use regional art.
        var branch = new Nation
        {
            Tag = "PAP", MapIndex = 1220, ReleasedFromId = fra.Id, SecededFromId = fra.Id,
            FoundNameKind = "region", FoundNameId = "fr_33"
        };
        Require(FlagCatalog.Resolve(c, branch) == "" &&
            FlagCatalog.DisplayOverride(c, branch, "flag_pap", true, out var draw) == "" && draw &&
            FlagCatalog.NeedsRegionalBanner(c, branch, ""), "allocated namesake borrowed the Papal flag");
        Console.WriteLine("PASS 1619 papal restoration, direct dependency and regional namesake");

        var originalStamp = OpeningBanners.CollectionStamp(c);
        FlagDesignCatalog.Put(new FlagDesign { Id = "flag_pap_1619" });
        Require(OpeningBanners.CollectionStamp(c) != originalStamp, "workshop change did not invalidate the visible flag");
        Expect(c, pap, "flag_pap_1619");
        Choose(c, pap, shuisky);
        Expect(c, pap, shuisky);
        FlagDesignCatalog.ResetCatalog();
        Expect(c, pap, shuisky);
        Choose(c, pap, "");
        Expect(c, pap, court);
        SubjectSystem.Release(c, pap);
        Require(!pap.IsSubject, "PAP still answers to FRA");
        Expect(c, pap, court);
        Choose(c, rus, shuisky);
        var stamp = OpeningBanners.CollectionStamp(c);
        c.HistoricalEra = LateModernEra.Restore(c, new EraClock(3, 0, 0, 0, 0));
        Require(stamp != OpeningBanners.CollectionStamp(c) && OpeningBanners.RegionalPeriod(c) == "1854",
            "industrial availability must invalidate the catalogue stamp");
        Require(OpeningBanners.PeriodFor(c, pap) == "1619" && OpeningBanners.PeriodFor(c, rus) == "1619",
            "the restored papacy and unchanged Russia keep their original collection");
        Expect(c, pap, court);
        Expect(c, rus, shuisky);
        Choose(c, rus, "");
        Expect(c, rus, "flag_rus_court_1619");
        StateEvolution.Assess(spain, 2, "industrial", 1, 0, false);
        CheckSpanishRepublic(c, "1619", burgundy);
        Require(ReferenceEquals(c.NationByTag("PAP"), pap) && c.HistoryFolder == "1619", "changed opening roster");

        // The reform is enacted in the industrial era. Subsequent assessments
        // can update the world clock without buying another change of flag.
        var projected = FlagCatalog.ResolvePreview(c, spain, "presidential_republic", spain.Ideology);
        spain.Government = "presidential_republic";
        StateEvolution.Assess(spain, 3, "industrial", 1, 0, false);
        Require(projected == republic && OpeningBanners.PeriodFor(c, spain) == "1854",
            "the republic uses the collection available at the time of reform");
        Expect(c, spain, projected);
        stamp = OpeningBanners.CollectionStamp(c);
        foreach (var (index, era) in new[] { (5, "total_war"), (8, "globalisation") })
        {
            c.HistoricalEra = LateModernEra.Restore(c, new EraClock(index, 0, 0, 0, 0));
            Require(c.HistoricalEra.Id == era && stamp != OpeningBanners.CollectionStamp(c) &&
                OpeningBanners.RegionalPeriod(c) == "", "modern calendar after imperialism: " + era);
            StateEvolution.Assess(spain, index, era, 1, 0, false);
            Require(OpeningBanners.PeriodFor(c, spain) == "1854" && OpeningBanners.PeriodFor(c, pap) == "1619" &&
                OpeningBanners.PeriodFor(c, rus) == "1619", "each country keeps its own banner date in " + era);
            Expect(c, spain, republic);
            Expect(c, pap, court);
            Expect(c, rus, "flag_rus_court_1619");
        }
        Choose(c, rus, shuisky);
        Expect(c, rus, shuisky);
        Choose(c, rus, "");
        Expect(c, rus, "flag_rus_court_1619");
        var before = CampaignFingerprint.Of(c);
        Require(FlagCatalog.ResolvePreview(c, spain, spain.StartGovernment, spain.StartIdeology) == burgundy &&
            CampaignFingerprint.Of(c) == before, "restoring the Spanish crown is a read-only preview");
        Expect(c, spain, republic);
        spain.Government = spain.StartGovernment;
        spain.Ideology = spain.StartIdeology;
        StateEvolution.Assess(spain, 9, "globalisation", 1, 0, false);
        Require(OpeningBanners.PeriodFor(c, spain) == "1619", "restoring the starting regime restores its date");
        Expect(c, spain, burgundy);
        Console.WriteLine("PASS dated restoration, manual reset, industrial republic and subsequent Spanish restoration");
    }

    private static void CheckSpanishRepublic(Campaign c, string period, string crown)
    {
        var spain = c.NationByTag("ESP");
        Require(spain != null && spain.StartGovernment == spain.Government &&
            OpeningBanners.PeriodFor(c, spain) == period && OpeningBanners.RegionalPeriod(c) == "1854",
            "Spain's own crown and available collection in " + c.HistoryFolder);
        var before = CampaignFingerprint.Of(c);
        Expect(c, spain, crown);
        foreach (var government in new[] { "parliamentary_republic", "presidential_republic" })
        {
            var preview = spain.FlagPoliticsPreview(government, spain.Ideology);
            Require(OpeningBanners.PeriodFor(c, preview) == "1854" &&
                FlagCatalog.ResolvePreview(c, spain, government, spain.Ideology) == "flag_esp_republic_1854",
                "Spanish reform preview uses industrial art for " + government);
            Expect(c, preview, "flag_esp_republic_1854");
            preview.CustomFlag = "flag_fra";
            Expect(c, preview, "flag_fra");
        }
        Expect(c, spain, crown);
        Require(before == CampaignFingerprint.Of(c), "Spanish previews changed the campaign");
        Console.WriteLine($"PASS {c.HistoryFolder} Spanish flags in the industrial era");
    }

    private static void CheckCanada(Campaign c)
    {
        var original = c.NationByTag("CAN");
        Require(original?.CustomFlag == "can" && c.ScenarioTerritories.ContainsKey("CAN"), "Canadian opening roster");
        var canadian = original.FlagPoliticsPreview("", "");
        var britain = c.NationByTag("GBR");
        canadian.ReleasedFromId = canadian.SecededFromId = canadian.RevoltParentId = britain.Id;
        var before = CampaignFingerprint.Of(c);
        Expect(c, canadian, "flag_can_court_1854");
        canadian.CustomFlag = "flag_fra";
        Expect(c, canadian, "flag_fra");
        canadian.CustomFlag = "";
        Expect(c, canadian, "flag_can_court_1854");
        Require(before == CampaignFingerprint.Of(c), "preview changed the campaign");
        Console.WriteLine("PASS 1854 reactivated Canadian identity does not inherit the modern maple leaf");
    }

    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new InvalidDataException("Flag identity: " + detail);
    }
}
