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
            CheckSpanishRepublic(industrial);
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
        Require(pap?.CustomFlag == "vat" && fra != null && rus != null, "PAP legacy opening value");
        Expect(c, pap, court);
        Expect(c, rus, "flag_rus_court_1619");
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
        Require(stamp != OpeningBanners.CollectionStamp(c), "industrial collection did not invalidate the visible flag");
        Expect(c, pap, "flag_ita_theocratic_rule");
        Expect(c, rus, shuisky);
        Choose(c, rus, "");
        Expect(c, rus, "flag_rus");
        CheckSpanishRepublic(c);
        Require(ReferenceEquals(c.NationByTag("PAP"), pap) && c.HistoryFolder == "1619", "changed opening roster");
        stamp = OpeningBanners.CollectionStamp(c);
        c.HistoricalEra = LateModernEra.Restore(c, new EraClock(8, 0, 0, 0, 0));
        Require(stamp != OpeningBanners.CollectionStamp(c) && !OpeningBanners.TryResolve(c, pap, out _),
            "modern collection still forced dated art");
        var modern = FlagCatalog.Candidates(c, rus).FirstOrDefault(name => SpriteCatalog.Has(name));
        Require(!string.IsNullOrEmpty(modern) && FlagCatalog.Resolve(c, rus) == modern, "modern political resolver");
        Console.WriteLine("PASS workshop override, manual choice and reset across the 1619/1854/modern collections");
    }

    private static void CheckSpanishRepublic(Campaign c)
    {
        var spain = c.NationByTag("ESP");
        var before = CampaignFingerprint.Of(c);
        Expect(c, spain, "flag_esp_absolute_monarchy");
        foreach (var government in new[] { "parliamentary_republic", "presidential_republic" })
        {
            var preview = spain.FlagPoliticsPreview(government, spain.Ideology);
            Expect(c, preview, "flag_esp_republic_1854");
            preview.CustomFlag = "flag_fra";
            Expect(c, preview, "flag_fra");
        }
        Expect(c, spain, "flag_esp_absolute_monarchy");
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
