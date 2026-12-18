using System;
using System.Linq;
using DealOrForce.Modding;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Eras;

internal static class OpeningBannerEraTests
{
    [TestSuite("--opening-banner-era-only", Order = 3215, IncludeInDefaultRun = false,
        Description = "A continuing crown retains its opening banner until reform, including workshop and manual art")]
    public static void Run()
    {
        try
        {
            SpriteCatalog.Load();
            var c = ScenarioLibrary.Create(ScenarioLibrary.Find("1619"), 42);
            new ModLoader().ApplyCampaignData(c);
            Require(ScenarioWorldCheck.AttachMap(c, out _), "1619 map");
            CountryNames.Remember(c);
            var fra = c.NationByTag("FRA");
            Require(fra != null && c.HistoricalEra is { Continuous: true, Id: "confessional" },
                "1619 starting country and historical progression");
            Require(fra.StartGovernment == "absolute_monarchy" && fra.StartGovernment == fra.Government &&
                fra.StartIdeology == fra.Ideology, "the baseline must describe the actual opening crown");
            var original = fra.CustomFlag;
            var random = c.Random.State;
            const string crown = "flag_fra_absolute_monarchy";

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
                Require(OpeningBanners.PeriodFor(c, fra) == "1619" &&
                    actual == expected && direct == expected && !draw && SpriteCatalog.Has(actual),
                    $"{c.HistoricalEra.Id}: wanted {expected}, got {actual}, display {direct}, draw {draw}");
                Require(before == CampaignFingerprint.Of(c) && random == c.Random.State,
                    "flag lookup must leave authority and RNG untouched");
            }

            Expect(crown);
            StateEvolution.Assess(fra, 1, "confessional", 1, 0, false);
            Stage(2, "revolutions");
            Expect(crown);
            var rus = c.NationByTag("RUS");
            Require(FlagCatalog.Resolve(c, rus) == "flag_rus_court_1619", "early Russian court banner");
            Stage(3, "industrial");
            Require(OpeningBanners.RegionalPeriod(c) == "1854" && OpeningBanners.PeriodFor(c, rus) == "1619" &&
                FlagCatalog.Resolve(c, rus) == "flag_rus_court_1619", "a later collection does not depose the Russian court");
            StateEvolution.Assess(fra, 2, "industrial", 1, 0, false);
            Expect(crown);
            var oldSave = fra.FlagPoliticsPreview("", "");
            oldSave.Evolution = null;
            var beforePreview = CampaignFingerprint.Of(c);
            Require(OpeningBanners.PeriodFor(c, oldSave.FlagPoliticsPreview("presidential_republic", "")) == "1854" &&
                FlagCatalog.ResolvePreview(c, oldSave, "presidential_republic") == "flag_fra_1854_presidential_republic" &&
                oldSave.Government == fra.Government && oldSave.Evolution is null && beforePreview == CampaignFingerprint.Of(c),
                "a pre-evolution save previews the available industrial republic without committing it");
            oldSave.StartGovernment = oldSave.StartIdeology = "";
            Require(OpeningBanners.PeriodFor(c, oldSave) == "1619" && FlagCatalog.Resolve(c, oldSave) == crown,
                "missing start politics do not manufacture a reform in an old save");

            // The very same sprite was a roster default in 1854. It is manual in this 1619 game.
            fra.CustomFlag = "fra_absolute_monarchy";
            Expect(crown);
            fra.CustomFlag = original;
            FlagDesignCatalog.Put(new FlagDesign { Id = "flag_fra_1854" });
            Expect(crown);
            FlagDesignCatalog.Put(new FlagDesign { Id = "flag_fra_1619" });
            Expect("flag_fra_1619");
            fra.CustomFlag = "flag_fra_absolute_monarchy";
            Expect(crown);
            fra.CustomFlag = original;
            Expect("flag_fra_1619");
            FlagDesignCatalog.ResetCatalog();

            Stage(4, "imperialism");
            Expect(crown);
            Stage(5, "total_war");
            Require(OpeningBanners.RegionalPeriod(c) == "" && OpeningBanners.TryResolve(c, fra, out var retained) &&
                retained == crown && FlagCatalog.Resolve(c, oldSave) == crown, "both saves retain the crown after imperialism");
            Expect(crown);
            Stage(9, "multipolar");
            StateEvolution.Assess(fra, 3, "multipolar", 1, 0, false);
            Expect(crown);
            beforePreview = CampaignFingerprint.Of(c);
            var projected = FlagCatalog.ResolvePreview(c, fra, "presidential_republic", "liberalism");
            Require(projected == "flag_fra" && beforePreview == CampaignFingerprint.Of(c),
                "a new republic previews its modern flag without changing the monarchy");
            Expect(crown);
            fra.Government = "presidential_republic";
            fra.Ideology = "liberalism";
            StateEvolution.Assess(fra, 4, "multipolar", 1, 0, false);
            Require(OpeningBanners.PeriodFor(c, fra) == "" && !OpeningBanners.TryResolve(c, fra, out _) &&
                FlagCatalog.DisplayOverride(c, fra, "flag_fra", false, out var regional) == "" && !regional,
                "a genuine modern reform transfers selection to the political resolver");
            var modern = FlagCatalog.Candidates(c, fra).FirstOrDefault(name => SpriteCatalog.Has(name));
            Require(modern == projected && FlagCatalog.Resolve(c, fra) == modern &&
                fra.CustomFlag == original && random == c.Random.State, "the enacted reform matches its preview");
            Require(FlagCatalog.ResolvePreview(c, fra, fra.StartGovernment, fra.StartIdeology) == crown,
                "a restoration previews the original crown");
            fra.Government = fra.StartGovernment;
            fra.Ideology = fra.StartIdeology;
            StateEvolution.Assess(fra, 5, "multipolar", 1, 0, false);
            Expect(crown);
            Console.WriteLine("PASS 1619 FRA retained crown, old saves, workshop priority, modern reform and restoration");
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
