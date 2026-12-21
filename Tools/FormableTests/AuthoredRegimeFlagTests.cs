using System;
using System.Linq;
using DealOrForce.Simulation;

internal static class AuthoredRegimeFlagTests
{
    private static void Check(bool ok, string message)
    { if (!ok) throw new Exception("FAIL authored flags: " + message); Console.WriteLine("PASS authored flags: " + message); }

    internal static void Run()
    {
        SpriteCatalog.Load(); FlagCatalog.ResetCatalog(); FlagDesignCatalog.ResetCatalog();
        var c = Campaign.CreateBootstrap(1206); var rng = c.Random.State;
        const string commonwealth = "polish_lithuanian";
        const string plain = "flag_formable_polish_lithuanian";
        const string crowned = "flag_formable_polish_lithuanian_crowned";
        // Nationalism is a political change in Poland. Only a proclamation
        // between the two founders supplies the Commonwealth identity.
        var savedLanguage = Loc.Language;
        try
        {
            foreach (var (language, polish, union) in new[] {
                         ("english", "Polish Commonwealth", "Polish-Lithuanian Commonwealth"),
                         ("russian", "Польское Содружество", "Речь Посполитая") })
            {
                Loc.Language = language;
                foreach (var tag in new[] { "POL", "LTU" })
                {
                    var seat = c.NationByTag(tag).FlagPoliticsPreview("parliamentary_republic", "nationalism");
                    seat.StartGovernment = seat.Government;
                    seat.StartIdeology = "liberalism";
                    if (tag == "POL")
                    {
                        Check(CountryNames.Resolve(seat, false) == polish && CountryNames.Resolve(seat, true) == polish &&
                            FlagCatalog.Resolve(c, seat) == "flag_pol",
                            language + " Polish nationalism alone keeps the Polish title and bicolour");
                    }
                    seat.FormedNationId = commonwealth;
                    Check(CountryNames.Resolve(seat, false) == union && CountryNames.Resolve(seat, true) == union &&
                        FlagCatalog.Resolve(c, seat) == plain,
                        language + " " + tag + " proclamation takes the joint name and triband");
                }
            }
        }
        finally { Loc.Language = savedLanguage; }
        var banner = SpriteCatalog.ActiveDesign(plain);
        Check(banner is not null && banner.Emblems.Count == 0, "formed Commonwealth replaces the placeholder with a plain triband");
        var flag = banner.Render(36);
        (byte R, byte G, byte B) Pixel(int x, int y)
        {
            var i = (y * flag.Width + x) * 4;
            return (flag.Pixels[i], flag.Pixels[i + 1], flag.Pixels[i + 2]);
        }
        Check(Pixel(flag.Width / 2, 6) == (208, 0, 0) && Pixel(flag.Width / 2, 18) == (255, 255, 255) &&
              Pixel(flag.Width / 2, 30) == (208, 0, 0), "the Commonwealth paints red / true white / red");
        foreach (var tag in new[] { "POL", "LTU" })
        {
            var founder = c.NationByTag(tag);
            var unformed = FlagCatalog.Resolve(c, founder);
            var republic = founder.FlagPoliticsPreview("parliamentary_republic", "liberalism");
            Check(FlagCatalog.ResolveFormationPreview(c, republic, commonwealth) == plain, tag + " previews the plain Commonwealth");
            republic.FormedNationId = commonwealth;
            Check(FlagCatalog.Resolve(c, republic) == plain, tag + " flies the same plain Commonwealth after formation");
            foreach (var (government, ideology) in new[] {
                         ("constitutional_monarchy", "conservatism"), ("absolute_monarchy", "traditionalism") })
            {
                var royal = founder.FlagPoliticsPreview(government, ideology);
                Check(FlagCatalog.ResolveFormationPreview(c, royal, commonwealth) == crowned,
                    tag + " previews sourced crowned artwork under " + government);
                royal.FormedNationId = commonwealth;
                Check(FlagCatalog.Resolve(c, royal) == crowned, tag + " flies the crowned variant after formation");
            }
            Check(FlagCatalog.Resolve(c, founder) == unformed, tag + " retains its own original flag");
        }
        Check(SpriteCatalog.TextureOf(crowned) == "res://game/gfx/flags/flag_pol_absolute_monarchy.png",
            "the crowned variant uses the existing credited texture without duplication");
        var historical = new Campaign(1619) { ScenarioId = "1619", HistoryFolder = "1619", OwnWorld = true };
        var historicalFounder = new Nation { Id = 0, Tag = "LTU", Government = "constitutional_monarchy", Ideology = "conservatism" };
        Check(FlagCatalog.ResolveFormationPreview(historical, historicalFounder, commonwealth) == crowned,
            "early-era fallback still uses the formed Commonwealth's explicit royal variant");
        var afghan = c.NationByTag("AFG");
        Check(FlagCatalog.Resolve(c, afghan) == "flag_afg_theocratic_rule", "2024 Taliban government actually flies the white banner");
        Check(SpriteCatalog.TextureOf(FlagCatalog.Resolve(c, afghan)).EndsWith("flag_afg_theocratic_rule.png", StringComparison.Ordinal),
            "the chosen sprite resolves to white-banner artwork rather than the old republic texture");
        Check(FlagCatalog.Resolve(c, afghan.FlagPoliticsPreview("presidential_republic", "liberalism")) == "flag_afg_liberalism",
            "a restored Afghan republic automatically uses its authored republican alternative");
        Check(FlagCatalog.Resolve(c, afghan.FlagPoliticsPreview("absolute_monarchy", "traditionalism")) == "flag_afg_absolute_monarchy",
            "an Afghan restoration can use its authored historical royal alternative");
        var count = 0;
        var russia = c.NationByTag("RUS");
        Check(FlagCatalog.ResolvePreview(c, russia, ideology: "communism") == "flag_rus_communism",
            "a communist Russia automatically flies its authored Russian Soviet banner");
        Check(FlagCatalog.ResolvePreview(c, russia, "absolute_monarchy", "traditionalism") is "flag_rus_absolute_monarchy" or "flag_rus_traditionalism",
            "an actual Russian monarchy uses its authored royal alternative");
        Check(FlagCatalog.ResolvePreview(c, russia, ideology: "nationalism") == "flag_rus",
            "a nationalist Russia does not borrow a monarchy merely through an ideology alias");
        var templateFixture = new Nation { Id = -600, Tag = "ABZ", Government = "presidential_republic", Ideology = "communism" };
        Check(SpriteCatalog.Has("flag_abz_communism") && !FlagCatalog.HasAutomaticVariantArt("flag_abz_communism") &&
            !FlagCatalog.Candidates(c, templateFixture).Contains("flag_abz_communism") && FlagCatalog.Resolve(c, templateFixture) != "flag_abz_communism",
            "a legacy workshop template does not replace a country's national artwork");
        foreach (var tag in new[] { "USA", "CAN", "MEX", "BRA", "ARG", "CHL", "POL", "UKR", "FIN", "SWE", "NOR", "DNK", "DEU", "FRA", "GBR", "KOR",
            "RUS", "ITA", "ESP", "PRT", "GRC", "TUR", "AUS", "NZL", "IND", "PAK", "IDN", "JPN", "CHN", "TWN", "ZAF", "ROU" })
        {
            var nation = c.NationByTag(tag);
            Check(nation is not null && SpriteCatalog.Has(FlagCatalog.Resolve(c, nation)) &&
                FlagCatalog.HasAutomaticVariantArt(FlagCatalog.Resolve(c, nation)), tag + " starts with existing non-template national artwork");
            foreach (var (government, ideology, suffix) in new[] {
                ("military_junta", "despotism", "defence_council"), ("theocracy", "theocratic_rule", "covenant") })
            {
                var preview = nation.FlagPoliticsPreview(government, ideology);
                var sprite = "flag_" + tag.ToLowerInvariant() + "_" + suffix;
                Check(FlagCatalog.Resolve(c, preview) == sprite, tag + " resolves its explicit alternate " + suffix);
                var design = FlagDesignCatalog.All.First(d => d.Id == sprite);
                var pixels = design.Render(96).Pixels;
                Check(pixels.Distinct().Count() > 3 && CountryNames.Resolve(preview, false) != CountryNames.Resolve(nation, false),
                    tag + " alternate has non-empty scalable art and its own displayed country name");
                count++;
            }
        }
        Check(count == 64 && c.Random.State == rng, "all 64 alternatives resolve without changing the campaign RNG");
        var custom = c.NationByTag("USA").FlagPoliticsPreview("military_junta", "despotism");
        custom.CustomFlag = "flag_can";
        Check(FlagCatalog.Resolve(c, custom) == "flag_can", "explicit player/mod flag still outranks authored political rules");
        try
        {
            FlagCatalog.Merge("""{"regime_flags":{"AFG":[]}}""");
            Check(FlagCatalog.Resolve(c, afghan) == "flag_afg_theocratic_rule", "removing explicit exceptions does not suppress an exact authored filename variant");
            var errors = new System.Collections.Generic.List<string>();
            FlagCatalog.Merge("""{"regime_flags":{"USA":[{"sprite":"flag_usa","requires":{"invented":"x"}}]}}""", errors);
            Check(errors.Count > 0 && FlagCatalog.Resolve(c, custom) == "flag_can", "unknown predicates are diagnosed without replacing valid rules");
        }
        finally { FlagCatalog.ResetCatalog(); }
    }
}
