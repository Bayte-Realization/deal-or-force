using System;
using System.Linq;
using DealOrForce.Modding;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Eras;

internal static class OpeningBannerEraTests
{
    [TestSuite("--opening-banner-era-only", Order = 3215, IncludeInDefaultRun = false,
        Description = "A continuing FRA switches collections without losing manual or workshop art")]
    public static void Run()
    {
        try
        {
            SpriteCatalog.Load();
            var c = ScenarioLibrary.Create(ScenarioLibrary.Find("1619"), 42);
            new ModLoader().ApplyCampaignData(c);
            Require(ScenarioWorldCheck.AttachMap(c, out _), "1619 map");
            var fra = c.NationByTag("FRA");
            Require(fra != null && c.HistoricalEra is { Continuous: true, Id: "confessional" },
                "1619 starting country and historical progression");
            var original = fra.CustomFlag;
            var random = c.Random.State;

            // Restore just the clock on one isolated campaign, never swap its roster or date.
            void Stage(int index, string id)
            {
                c.HistoricalEra = LateModernEra.Restore(c, new EraClock(index, 0, 0, 0, 0));
                Require(c.HistoricalEra.Id == id && c.HistoryFolder == "1619" &&
                    ReferenceEquals(c.NationByTag("FRA"), fra), "same FRA in " + id);
            }
            void Expect(string expected)
            {
                var before = CampaignFingerprint.Of(c);
                var actual = FlagCatalog.Resolve(c, fra);
                var direct = FlagCatalog.DisplayOverride(c, fra, "flag_fra", true, out var draw);
                Require(actual == expected && direct == expected && !draw && SpriteCatalog.Has(actual),
                    $"{c.HistoricalEra.Id}: wanted {expected}, got {actual}, display {direct}, draw {draw}");
                Require(before == CampaignFingerprint.Of(c) && random == c.Random.State,
                    "flag lookup must leave authority and RNG untouched");
            }

            Expect("flag_fra_absolute_monarchy");
            Stage(2, "revolutions");
            Expect("flag_fra_absolute_monarchy");
            var rus = c.NationByTag("RUS");
            Require(FlagCatalog.Resolve(c, rus) == "flag_rus_court_1619", "early Russian court banner");
            Stage(3, "industrial");
            Require(FlagCatalog.Resolve(c, rus) == "flag_rus", "Russia leaves the court banner behind");
            Expect("flag_fra");
            Require(FlagCatalog.ResolvePreview(c, fra, "presidential_republic") ==
                "flag_fra_1854_presidential_republic", "industrial regime preview");

            // The very same sprite was a roster default in 1854. It is manual in this 1619 game.
            fra.CustomFlag = "fra_absolute_monarchy";
            Expect("flag_fra_absolute_monarchy");
            fra.CustomFlag = original;
            FlagDesignCatalog.Put(new FlagDesign { Id = "flag_fra_1854" });
            Expect("flag_fra_1854");
            fra.CustomFlag = "flag_fra_absolute_monarchy";
            Expect("flag_fra_absolute_monarchy");
            fra.CustomFlag = original;
            FlagDesignCatalog.ResetCatalog();

            Stage(4, "imperialism");
            Expect("flag_fra");
            Stage(5, "total_war");
            Require(!OpeningBanners.TryResolve(c, fra, out _) &&
                FlagCatalog.DisplayOverride(c, fra, "flag_fra", false, out var regional) == "" && !regional,
                "no dated or regional override after imperialism");
            var modern = FlagCatalog.Candidates(c, fra).FirstOrDefault(name => SpriteCatalog.Has(name));
            Require(!string.IsNullOrEmpty(modern) && FlagCatalog.Resolve(c, fra) == modern &&
                fra.CustomFlag == original && random == c.Random.State, "ordinary political resolver");
            Console.WriteLine("PASS 1619 FRA opening, revolutions, industrial, imperialism, total war and overrides");
        }
        finally
        {
            ScenarioHistory.UseBase();
            FlagDesignCatalog.ResetCatalog();
        }
    }

    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("Opening banner continuity: " + detail);
    }
}
