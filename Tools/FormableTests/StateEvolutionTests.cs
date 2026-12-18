using System;
using System.Collections.Generic;
using System.Text.Json;
using DealOrForce.Modding;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Eras;

internal static class StateEvolutionTests
{
    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("State evolution: " + detail);
        Console.WriteLine("PASS evolution " + detail);
    }

    [TestSuite("--state-evolution-only", Order = 4704, IncludeInDefaultRun = false,
        Description = "Political succession, sustained growth, independence, saved tenure, manual titles and mod flags")]
    public static void Run()
    {
        var language = Loc.Language;
        try
        {
            var folder = GameDataLoader.DataFolder();
            foreach (var file in new[] { "zz_858_state_evolution", "zz_859_1854_roster", "zz_860_1619_stems" })
            {
                var path = System.IO.Path.Combine(folder, "localization", "english", file + ".json");
                using var source = JsonDocument.Parse(System.IO.File.ReadAllText(path));
                foreach (var languageId in new[] { "english", "russian", "french", "german", "italian", "portuguese",
                    "spanish", "turkish", "hindi", "chinese_simplified", "chinese_traditional", "cantonese" })
                    foreach (var pair in source.RootElement.EnumerateObject())
                        if (string.IsNullOrWhiteSpace(Loc.TextIn(languageId, pair.Name)))
                            throw new InvalidOperationException($"Missing {languageId} translation for {pair.Name}");
                Check(true, file + " has explicit entries in all twelve languages");
            }
            SpriteCatalog.Load();
            var c = ScenarioLibrary.Create(ScenarioLibrary.Find("1619"), 42);
            new ModLoader().ApplyCampaignData(c);
            Check(ScenarioWorldCheck.AttachMap(c, out _), "map");
            Loc.Language = "russian";
            c.IsPaused = false;
            c.TickDay();
            var n = c.NationByTag("RUS");
            Check(n.Evolution is not null && n.DisplayName == "Русское царство", "initial day retains title");
            int home = n.Evolution.HomeStates;
            n.Stability = .8f;
            n.Prestige = 90;
            void Day(int day, int growth = 4) => StateEvolution.Assess(n, day, "industrial", home + growth, 0, true);
            Day(50, 0);
            Check(n.Evolution.Pending == "" && StateEvolution.Style(n) != "empire", "a date alone grants no empire");
            Day(51);
            Day(780);
            Check(n.Evolution.Pending == "imperial_reach" && StateEvolution.Style(n) != "empire", "729 days is insufficient");
            n.Stability = .1f;
            Day(781);
            Check(n.Evolution.Pending == "", "a collapse interrupts accession");
            n.Stability = .8f;
            Day(800);
            Day(1220);
            var fingerprint = CampaignFingerprint.Of(c);
            var save = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(c, ""), "");
            Check(save.Success && ScenarioWorldCheck.AttachMap(save.Campaign, out _) &&
                CampaignFingerprint.Of(save.Campaign) == fingerprint, "tenure persists in saves and fingerprint");
            var copy = save.Campaign.NationByTag("RUS");
            Check(copy.Evolution.Since == 800 && copy.Evolution.Pending == "imperial_reach", "saved start of reign");
            var priorFlagHash = FlagCatalog.VisualStateHash(c);
            Day(1530);
            Check(FlagCatalog.VisualStateHash(c) != priorFlagHash, "title change invalidates retained map and army flags");
            StateEvolution.Assess(copy, 1530, "industrial", home + 4, 0, true);
            Check(n.DisplayName == "Российская империя" && n.MapName == copy.MapName &&
                FlagCatalog.Resolve(c, n) == "flag_rus_absolute_monarchy", "sustained expansion changes both title and standard");
            var state = c.Random.State;
            var stamp = CampaignFingerprint.Of(c);
            var preview = n.FlagPoliticsPreview("parliamentary_republic", n.Ideology);
            Check(StateEvolution.Style(preview) == "republic" && FlagCatalog.Resolve(c, preview) == "flag_rus" &&
                n.Evolution.Rule == "imperial_reach", "a preview may not write back");
            Loc.Language = "english";
            Check(n.DisplayName == "Russian Empire" && state == c.Random.State && stamp == CampaignFingerprint.Of(c),
                "language and previews leave simulation and random state alone");
            n.CustomName = "My country"; n.CustomFlag = "flag_fra";
            Check(n.DisplayName == "My country" && FlagCatalog.Resolve(c, n) == "flag_fra", "manual choices win");
            n.CustomName = ""; n.CustomFlag = "";
            n.Prestige = 0;
            Day(1531);
            Day(1620);
            Check(StateEvolution.Style(n) == "empire", "short prestige fluctuation does not depose a dynasty");
            Day(1621);
            Check(StateEvolution.Style(n) != "empire", "sustained loss of standing matters");
            var subject = new Nation { Tag = "XYZ", Government = "absolute_monarchy", StartGovernment = "absolute_monarchy",
                Name = "Coast", SubjectType = "vassal", OverlordId = 3, Population = 5, Stability = .8f, Prestige = 80 };
            StateEvolution.Assess(subject, 1, "industrial", 4, 0, false);
            subject.SubjectType = "";
            StateEvolution.Assess(subject, 2, "industrial", 4, 0, false);
            Check(StateEvolution.Style(subject) == "independent", "new mod tag earns independence");
            StateEvolution.Assess(subject, 3, "industrial", 4, 3, true);
            StateEvolution.Assess(subject, 733, "industrial", 4, 3, true);
            Check(StateEvolution.Style(subject) == "empire", "subject network qualifies without annexations");
            subject.SubjectType = "vassal";
            StateEvolution.Assess(subject, 734, "industrial", 4, 3, true);
            Check(StateEvolution.Style(subject) != "empire", "submission overrides tenure");
            var civic = new Nation { Tag = "FRA", Government = "constitutional_monarchy", StartGovernment = "constitutional_monarchy",
                Stability = .8f, Literacy = .65f, Technologies = new() { "a", "b", "c", "d", "e", "f" } };
            StateEvolution.Assess(civic, 1, "industrial", 10, 0, true);
            StateEvolution.Assess(civic, 800, "imperialism", 10, 0, true);
            Check(civic.Evolution.Pending == "" && StateEvolution.Style(civic) == "", "era alone cannot reform government");
            civic.Technologies.Add("railways");
            StateEvolution.Assess(civic, 801, "imperialism", 10, 0, true);
            StateEvolution.Assess(civic, 1166, "imperialism", 10, 0, true);
            Check(StateEvolution.Style(civic) == "national", "institutions and a year of stability");
            var spain = c.NationByTag("ESP");
            var old = spain.Government;
            Check(string.IsNullOrEmpty(PoliticsCore.SetRegime(c, spain, "parliamentary_republic", spain.Ideology, RegimeCause.Reform)),
                "actual reform accepted");
            StateEvolution.Tick(c);
            Check(spain.DisplayName == "Spanish Republic" && spain.MapName == spain.DisplayName, "republican title after reform");
            PoliticsCore.SetRegime(c, spain, old, spain.Ideology, RegimeCause.Reform);
            StateEvolution.Tick(c);
            Check(spain.DisplayName == "Spain", "restoring original institutions restores opening name");

            var errors = new List<string>();
            using var mod = JsonDocument.Parse("""
                {"rules":{"custom_realm":{"style":"realm","priority":900,"tags":["ESP"],"flag":"flag_nld","name_key":"country.NLD.name"}}}
                """);
            EvolutionCatalog.Merge(mod.RootElement, errors);
            StateEvolution.Tick(c);
            Check(errors.Count == 0 && spain.DisplayName == Loc.Get("country.NLD.name") &&
                FlagCatalog.Resolve(c, spain) == "flag_nld", "mod rule drives name and art");
            EvolutionCatalog.ResetCatalog();
            Check(spain.DisplayName == "Spain" && FlagCatalog.Resolve(c, spain) != "flag_nld", "mod removal is reversible");
            CheckContinuity(c);
        }
        finally
        {
            EvolutionCatalog.ResetCatalog();
            Loc.Language = language;
        }
    }

    private static void CheckContinuity(Campaign c)
    {
        var spain = c.NationByTag("ESP");
        var opening = spain.Government;
        c.HistoricalEra = LateModernEra.Restore(c, new EraClock(3, 0, 0, 0, 0));
        StateEvolution.Tick(c);
        Check(FlagCatalog.Resolve(c, spain) == "flag_esp_traditionalism", "industrial era without a revolution");
        var errors = new List<string>();
        void Override(string policy)
        {
            using var doc = JsonDocument.Parse(JsonSerializer.Serialize(new
            {
                rules = new { test_era = new { priority = 900, style = "trial", tags = new[] { "ESP" }, banner_period = policy } }
            }));
            EvolutionCatalog.Merge(doc.RootElement, errors);
            StateEvolution.Tick(c);
        }
        Override("current");
        Check(errors.Count == 0 && FlagCatalog.Resolve(c, spain) == "flag_esp_absolute_monarchy",
            "mod can explicitly use the calendar collection");
        var previous = EvolutionCatalog.Revision;
        Override("unknown");
        Check(errors.Count == 1 && EvolutionCatalog.Revision == previous && OpeningBanners.PeriodFor(c, spain) == "1854",
            "invalid collection policy cannot replace an active rule");
        EvolutionCatalog.ResetCatalog();
        Check(PoliticsCore.SetRegime(c, spain, "parliamentary_republic", spain.Ideology, RegimeCause.Reform) == "",
            "Spanish reform takes effect");
        // The global clock may advance between the command and the next daily pass.
        Check(spain.Banner?.AdoptionEra == "industrial" && FlagCatalog.Resolve(c, spain) == "flag_esp_republic_1854",
            "reform adopts the flag immediately, before the next assessment");
        c.HistoricalEra = LateModernEra.Restore(c, new EraClock(5, 0, 0, 0, 0));
        StateEvolution.Tick(c);
        var before = CampaignFingerprint.Of(c);
        var load = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(c, ""), "");
        Check(load.Success && ScenarioWorldCheck.AttachMap(load.Campaign, out _) &&
            before == CampaignFingerprint.Of(load.Campaign), "reform epoch survives save and load");
        var restored = load.Campaign.NationByTag("ESP");
        Check(restored.Banner?.AdoptionEra == "industrial" &&
            FlagCatalog.Resolve(load.Campaign, restored) == "flag_esp_republic_1854",
            "a later epoch cannot overwrite a republican flag on reload");
        restored.Movement = new MovementState { Exile = true, Landless = true };
        StateEvolution.Tick(load.Campaign);
        Check(restored.Evolution == null && OpeningBanners.PeriodFor(load.Campaign, restored) == "1854" &&
            FlagCatalog.Resolve(load.Campaign, restored) == "flag_esp_republic_1854",
            "a government in exile keeps the reform standard without territorial progression");
        restored.Movement = null;
        var exiledFingerprint = CampaignFingerprint.Of(load.Campaign);
        restored.Banner = restored.Banner with { AdoptionEra = "total_war" };
        Check(CampaignFingerprint.Of(load.Campaign) != exiledFingerprint, "the flag adoption era participates in the fingerprint");
        restored.Banner = restored.Banner with { AdoptionEra = "industrial" };
        errors.Clear();
        Override("founding");
        Check(errors.Count == 0 && OpeningBanners.PeriodFor(c, spain) == "1619", "mod can request the founding period");
        EvolutionCatalog.ResetCatalog();
        Check(PoliticsCore.SetRegime(c, spain, opening, spain.Ideology, RegimeCause.Reform) == "",
            "Spain restores its monarchy");
        StateEvolution.Tick(c);
        Check(spain.Banner?.AdoptionEra == "" && FlagCatalog.Resolve(c, spain) == "flag_esp_traditionalism",
            "restoration recovers the historical crown");
        var france = c.NationByTag("FRA");
        france.StartGovernment = france.StartIdeology = "";
        france.Banner = null;
        france.Evolution = null;
        c.HistoricalEra = LateModernEra.Restore(c, new EraClock(3, 0, 0, 0, 0));
        var projected = FlagCatalog.ResolvePreview(c, france, "presidential_republic", france.Ideology);
        var pristine = CampaignFingerprint.Of(c);
        Check(PoliticsCore.SetRegime(c, france, "no_such_regime", france.Ideology, RegimeCause.Reform).Length > 0 &&
            CampaignFingerprint.Of(c) == pristine, "rejected government cannot create a flag history");
        Check(PoliticsCore.SetRegime(c, france, "presidential_republic", france.Ideology, RegimeCause.Reform) == "" &&
            FlagCatalog.Resolve(c, france) == projected && OpeningBanners.PeriodFor(c, france) == "1854",
            "pre-first-day reform and preview agree");
        var legacy = c.NationByTag("PRU") ?? c.NationByTag("HAB");
        Check(legacy != null, "restoration fixture exists");
        var originalGovernment = legacy.Government;
        Check(PoliticsCore.SetRegime(c, legacy, "parliamentary_republic", legacy.Ideology, RegimeCause.Secession) == "",
            "a restored administration can choose a new government");
        legacy.StartGovernment = legacy.Government;
        Check(OpeningBanners.PeriodFor(c, legacy) == "1854" && legacy.Banner?.OriginalGovernment == originalGovernment,
            "a fresh election baseline cannot erase the flag origin");
    }
}
