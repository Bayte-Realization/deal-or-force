// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using DealOrForce.Modding;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Eras;

internal static class HistoricalCrownA06Tests
{
    private static readonly (string Tag, string Court, string Republic)[] Cases =
    {
        ("FRA", "flag_fra_absolute_monarchy", "flag_fra"),
        ("ESP", "flag_esp_traditionalism", "flag_esp_republic_1854"),
        ("RUS", "flag_rus_court_1619", "flag_rus"),
        ("QXM", "flag_prt_court_1619", "flag_prt")
    };

    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("Crown continuity: " + detail);
    }

    // A mod reuses a landed roster slot, not a fictitious country without a map.
    // Its two bindings reference the installed pictures; nothing is drawn or written.
    private static void ModTag(Campaign c)
    {
        var n = c.NationByTag("PRT");
        n.Tag = n.Iso = "QXM";
        n.CustomFlag = "";
        foreach (var state in c.States.Where(s => s.NationMapIndex == n.MapIndex)) state.NationId = n.Tag;
        if (c.ScenarioTerritories.Remove("PRT", out var home)) c.ScenarioTerritories[n.Tag] = home;
        c.InvalidateStateIndex();
        ModPictures();
    }

    private static void ModPictures()
    {
        using var doc = JsonDocument.Parse("""
            {"flag_designs":{},"opening_banners":{
                "flag_qxm_1619":{"art":"flag_prt_court_1619"},
                "flag_qxm_1854":{"art":"flag_prt"},
                "flag_qxm_style_republic":{"art":"flag_prt"}}}
            """);
        var errors = new List<string>();
        FlagDesignCatalog.Merge(doc.RootElement, errors);
        Require(errors.Count == 0, string.Join(", ", errors));
    }

    private static void Expect(Campaign c, Nation n, string expected, string phase)
    {
        var actual = FlagCatalog.Resolve(c, n);
        Require(actual == expected && SpriteCatalog.Has(actual) && FlagCatalog.HasAutomaticVariantArt(actual),
            $"{phase} {n.Tag}: {actual}, expected {expected}");
        foreach (var insignia in new[] { false, true })
        {
            var direct = FlagCatalog.DisplayOverride(c, n, "flag_" + n.Tag.ToLowerInvariant(), insignia, out var draw);
            Require(!draw && direct == expected, $"{phase} {n.Tag}: displayed {direct}, draw={draw}");
        }
    }

    private static void CheckAll(Campaign c, string phase, bool republic)
    {
        var before = CampaignFingerprint.Of(c);
        var random = c.Random.State;
        foreach (var (tag, court, republicFlag) in Cases)
        {
            var n = c.NationByTag(tag);
            Require(OpeningBanners.PeriodFor(c, n) == (republic ? "1854" : "1619"), phase + " collection " + tag);
            Expect(c, n, republic ? republicFlag : court, phase);
        }
        Require(before == CampaignFingerprint.Of(c) && random == c.Random.State, "reading flags changed " + phase);
        Console.WriteLine($"PASS A06 {phase} day={c.ElapsedDays} era={c.HistoricalEra.Id} FRA ESP RUS QXM");
    }

    private static void Set(Campaign c, Nation n, string government, string ideology, RegimeCause cause, string expected)
    {
        var before = CampaignFingerprint.Of(c);
        var preview = FlagCatalog.ResolvePreview(c, n, government, ideology);
        Require(preview == expected && before == CampaignFingerprint.Of(c), $"{n.Tag} preview {government} returned {preview}");
        var refusal = PoliticsCore.SetRegime(c, n, government, ideology, cause);
        Require(refusal.Length == 0 && n.Government == government, $"{n.Tag} {government}: {refusal}");
        Expect(c, n, expected, "immediate");
    }

    private static Campaign Reload(Campaign c, string phase, bool republic)
    {
        c.FinishStep();
        var before = CampaignFingerprint.Of(c);
        var result = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(c, "crown-check"), "crown-check");
        Require(result.Success && ScenarioWorldCheck.AttachMap(result.Campaign, out _), phase + " reload " + result.Warning);
        ModPictures();
        Require(before == CampaignFingerprint.Of(result.Campaign), phase + " fingerprint");
        CheckAll(result.Campaign, phase + " reloaded", republic);
        return result.Campaign;
    }

    [TestSuite("--crown-continuity-only", Order = 3220, IncludeInDefaultRun = false,
        Description = "A06: continuing crown, charter, revolution and restoration on the same day")]
    public static void Run()
    {
        try
        {
            SpriteCatalog.Load();
            var c = ScenarioLibrary.Create(ScenarioLibrary.Find("1619"), 42);
            new ModLoader().ApplyCampaignData(c);
            Require(ScenarioWorldCheck.AttachMap(c, out _), "1619 map");
            CountryNames.Remember(c);
            ModTag(c);
            c.IsPaused = false;
            c.TickDay();
            c.IsPaused = true;
            var day = c.ElapsedDays;
            CheckAll(c, "opening", false);
            var rulers = Cases.ToDictionary(row => row.Tag, row => Rulers.HeadOfState(c, c.NationByTag(row.Tag)).Name);
            c.HistoricalEra = LateModernEra.Restore(c, new EraClock(2, 0, 0, 0, 0));
            StateEvolution.Tick(c);
            CheckAll(c, "age of revolutions", false);
            LegacyRepublic(c);
            foreach (var tag in new[] { "FRA", "ESP" })
                Require(FlagCatalog.ResolvePreview(c, c.NationByTag(tag), "provisional_government", "socialism") ==
                    "flag_" + tag.ToLowerInvariant() + "_1619_parliamentary_republic", tag + " early provisional flag");

            c.HistoricalEra = LateModernEra.Restore(c, new EraClock(3, 0, 0, 0, 0));
            StateEvolution.Tick(c);
            CheckAll(c, "calendar", false);

            foreach (var (tag, court, _) in Cases)
            {
                var n = c.NationByTag(tag);
                var history = n.Banner;
                Set(c, n, "constitutional_monarchy", n.StartIdeology, RegimeCause.Reform, court);
                Require(Rulers.HeadOfState(c, n).Name == rulers[tag] && n.Banner == history, tag + " continuing crown");
            }
            StateEvolution.Tick(c);
            CheckAll(c, "charter", false);
            foreach (var (tag, court, _) in Cases)
            {
                var n = c.NationByTag(tag);
                Set(c, n, n.StartGovernment, n.StartIdeology, RegimeCause.Reform, court);
            }
            StateEvolution.Tick(c);
            CheckAll(c, "repeal", false);

            var previous = FlagCatalog.VisualStateHash(c);
            var chance = c.Defines.RevolutionCivilWarChance;
            c.Defines.RevolutionCivilWarChance = 0;
            foreach (var (tag, _, flag) in Cases)
            {
                var n = c.NationByTag(tag);
                StateFailure.Revolution(c, n);
                Require(n.LastRevolutionDay == day && c.Chronicle.Entries.Any(e => e.Kind == "revolution" && e.ActorId == n.Id),
                    tag + " real revolution");
                Require(n.Government == "provisional_government", tag + " interim government");
                Expect(c, n, flag, "provisional government");
                Set(c, n, "parliamentary_republic", "liberalism", RegimeCause.ConstituentElection, flag);
            }
            c.Defines.RevolutionCivilWarChance = chance;
            StateEvolution.Tick(c);
            CheckAll(c, "republic", true);
            Require(previous != FlagCatalog.VisualStateHash(c), "stationary armies invalidated after revolution");
            c = Reload(c, "republic", true);
            previous = FlagCatalog.VisualStateHash(c);
            foreach (var (tag, court, _) in Cases)
            {
                var n = c.NationByTag(tag);
                Set(c, n, n.StartGovernment, n.StartIdeology, RegimeCause.Reform, court);
                Require(n.Banner?.AdoptionEra == "", tag + " old crown restored");
            }
            StateEvolution.Tick(c);
            Require(previous != FlagCatalog.VisualStateHash(c), "stationary armies invalidated after restoration");
            CheckAll(c, "restoration", false);
            c = Reload(c, "restoration", false);
            Require(c.ElapsedDays == day, "all forks share one day");
            Overrides(c);
            HistoricalCharters();
        }
        finally
        {
            ScenarioHistory.UseBase();
            ModOverlayPolicy.SetScenarioLayer(null);
            ModOverlayPolicy.Reset();
            FlagDesignCatalog.ResetCatalog();
        }
    }

    private static void LegacyRepublic(Campaign source)
    {
        // Use the ordinary save reader on a separate branch of this same day.
        static Campaign Load(Campaign world)
        {
            var hash = CampaignFingerprint.Of(world);
            var saved = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(world, "old-crown"), "old-crown");
            Require(saved.Success && ScenarioWorldCheck.AttachMap(saved.Campaign, out _) &&
                    hash == CampaignFingerprint.Of(saved.Campaign), "old crown snapshot");
            ModPictures();
            return saved.Campaign;
        }
        var c = Load(source);
        c.Defines.RevolutionCivilWarChance = 0;
        foreach (var (tag, _, _) in Cases)
        {
            var n = c.NationByTag(tag);
            StateFailure.Revolution(c, n);
            Require(PoliticsCore.SetRegime(c, n, "parliamentary_republic", "liberalism",
                RegimeCause.ConstituentElection).Length == 0 && n.Government == "parliamentary_republic", "new republic " + tag);
        }
        StateEvolution.Tick(c);
        c.FinishStep();
        var expected = Cases.ToDictionary(row => row.Tag, row =>
        {
            var n = c.NationByTag(row.Tag);
            return (n.DisplayName, Flag: FlagCatalog.Resolve(c, n));
        });
        foreach (var (tag, _, _) in Cases)
        {
            var n = c.NationByTag(tag);
            n.Evolution = null;
            if (tag is "FRA" or "QXM") n.Banner = null;
        }
        c = Load(c);
        var before = CampaignFingerprint.Of(c);
        foreach (var (tag, _, _) in Cases)
        {
            var n = c.NationByTag(tag);
            Require(n.Evolution is null && n.MapName == expected[tag].DisplayName, "republican title before tick " + tag);
            Expect(c, n, expected[tag].Flag, "restored before first assessment");
        }
        var copy = c.NationByTag("RUS").FlagPoliticsPreview("", "");
        copy.CustomFlag = "flag_moscow_shuisky_standard";
        Require(FlagCatalog.Resolve(c, copy) == copy.CustomFlag, "manual flag before first assessment");
        copy.CustomFlag = "";
        using var rules = JsonDocument.Parse("""
            {"rules":{
              "claim":{"priority":903,"style":"realm","hold_days":20,"tags":["RUS"]},
              "growth":{"priority":902,"style":"realm","condition":"new_institutions","tags":["RUS"]},
              "charter":{"priority":901,"style":"realm","condition":"changed_government","tags":["RUS"],
                         "name_key":"country.NLD.name","flag":"flag_nld"}}}
            """);
        try
        {
            EvolutionCatalog.Merge(rules.RootElement);
            Require(StateEvolution.Key(copy) == "charter" && FlagCatalog.Resolve(c, copy) == "flag_nld" &&
                    copy.DisplayName == Loc.Get("country.NLD.name"), "only an eligible immediate mod rule may override the republic");
        }
        finally { EvolutionCatalog.ResetCatalog(); }
        copy.LastRevolutionDay = -1;
        Require(StateEvolution.Current(copy) is null && CampaignFingerprint.Of(c) == before,
            "no revolution inferred from the calendar or political preview");
        StateEvolution.Tick(c);
        foreach (var (tag, _, _) in Cases)
            Expect(c, c.NationByTag(tag), expected[tag].Flag, "after first assessment");
        Console.WriteLine("PASS A06 pre-assessment republics restore their own titles and flags");
    }

    private static void HistoricalCharters()
    {
        var language = Loc.Language;
        try
        {
            var c = ScenarioLibrary.Create(ScenarioLibrary.Find("1854"), 42);
            new ModLoader().ApplyCampaignData(c);
            Require(ScenarioWorldCheck.AttachMap(c, out _), "1854 map");
            CountryNames.Remember(c);
            StateEvolution.Tick(c);
            var fingerprint = CampaignFingerprint.Of(c);
            foreach (var locale in new[] { "english", "russian" })
            {
                Loc.Language = locale;
                foreach (var tag in new[] { "FRA", "RUS", "KOR", "BRA" })
                {
                    var n = c.NationByTag(tag);
                    var other = n.Government == "absolute_monarchy" ? "constitutional_monarchy" : "absolute_monarchy";
                    var preview = n.FlagPoliticsPreview(other, n.Ideology);
                    var title = n.DisplayName;
                    Require(preview.MapName == title && CountryNames.Compact(preview) == title &&
                            FlagCatalog.Resolve(c, preview) == FlagCatalog.Resolve(c, n),
                        $"{locale} {tag} keeps {title} and its flag when the crown changes powers");
                    preview.Banner = null;
                    preview.Evolution = null;
                    Require(preview.DisplayName == title, $"{locale} {tag} charter before first daily assessment");
                }
            }
            Require(fingerprint == CampaignFingerprint.Of(c), "charter previews are read-only");
            var france = c.NationByTag("FRA");
            var charter = france.FlagPoliticsPreview("constitutional_monarchy", france.Ideology);
            var republic = france.FlagPoliticsPreview("parliamentary_republic", "liberalism");
            Loc.Language = "english";
            var opening = france.DisplayName;
            Require(opening == "Second French Empire" && republic.MapName == "French Republic", "separate 1854 titles");
            var bay = charter.FlagPoliticsPreview("", "");
            bay.Tag = bay.Iso = "QXM";
            Loc.Merge("english", """
                {"country.FRA.style.constitutional_monarchy.name":"Chartered Empire",
                 "country.QXM.style.constitutional_monarchy.name":"Bay Duchy"}
                """, null);
            Require(charter.DisplayName == "Chartered Empire" && republic.MapName == "French Republic", "mod style");
            Loc.Language = "russian";
            Require(charter.MapName == france.DisplayName, "English override does not replace a localized title");
            Require(bay.MapName == "Bay Duchy", "fallback follows the English mod when a translation is missing");
            Loc.Merge("russian", """{"country.FRA.government.constitutional_monarchy.name":"Империя с хартией"}""", null);
            var cache = new CountryNames.DisplayNameCache();
            cache.Prepare(1);
            Require(cache.Get(charter, 0) == "Империя с хартией", "localized mod government");
            charter.CustomName = "By decree";
            Require(charter.DisplayName == "By decree", "personal title precedes a mod");
            charter.CustomName = "";
            Loc.ResetCatalog();
            Loc.Language = "english";
            cache.Prepare(1);
            Require(cache.Get(charter, 0) == opening && charter.MapName == opening,
                "removed mod cannot claim the built-in kingdom translation");
            Console.WriteLine("PASS A06 1854 charter, pre-assessment, localization and catalogue reset");
        }
        finally
        {
            Loc.ResetCatalog();
            Loc.Language = language;
        }
    }

    private static void Overrides(Campaign c)
    {
        var fra = c.NationByTag("FRA");
        const string choice = "flag_moscow_shuisky_standard";
        fra.CustomFlag = choice;
        Require(FlagCatalog.ResolvePreview(c, fra, "constitutional_monarchy") == choice, "manual selection");
        fra.CustomFlag = "";
        using var doc = JsonDocument.Parse("""
            {"flag_designs":{},"opening_banners":{"flag_fra_1619_constitutional_monarchy":{"art":"flag_moscow_shuisky_standard"}}}
            """);
        FlagDesignCatalog.Merge(doc.RootElement);
        Require(FlagCatalog.ResolvePreview(c, fra, "constitutional_monarchy") == choice, "explicit mod binding");
        Require(FlagCatalog.ResolvePreview(c, c.NationByTag("MIG"), "constitutional_monarchy") ==
            "flag_mig_1619_constitutional_monarchy", "drawn Ming variant is still selectable");
        Console.WriteLine("PASS A06 player choice, mod binding and Ming variant");
    }
}
