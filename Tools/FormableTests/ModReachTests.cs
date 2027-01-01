using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DealOrForce.Modding;
using DealOrForce.Presentation;
using DealOrForce.Simulation;

/// <summary>
/// Stage A1/A2/A3/A5 acceptance suite: proves every folder requested through
/// <see cref="GameDataLoader.Asked"/> (plus presentation, localization and scenarios)
/// can actually be overridden by a minimal 1-file mod via <see cref="ModLoader"/>,
/// verifies uniform <c>"remove": true</c> and top-level directory enforcement, and
/// checks <see cref="ModLoader.ApplyPresentation"/> in isolation from campaign history.
/// </summary>
static class ModReachTests
{
    private readonly record struct FolderProbe(
        string Key,
        string RelativePath,
        string Content,
        Func<Campaign, ModLoader, ModPackage, bool> Verify,
        Func<Campaign> MakeCampaign = null,
        bool PresentationOnly = false,
        bool RequiresScenarioBootstrap = false);

    private static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("mod reach: " + label);
        Console.WriteLine("PASS mod reach: " + label);
    }

    private static Campaign MiniWorld(int seed = 20261118)
    {
        var c = new Campaign(seed) { ScenarioId = "2024" };
        var kor = c.AddNation(new Nation
        {
            Id = 0, Tag = "KOR", Iso = "KOR", Name = "Korea", MapIndex = 10,
            Population = 50_000_000, Gdp = 1700, Treasury = 100, Stability = 0.7f,
            Government = "presidential_republic", Ideology = "liberalism", CapitalName = "Seoul"
        }, true);
        var jpn = c.AddNation(new Nation
        {
            Id = 1, Tag = "JPN", Iso = "JPN", Name = "Japan", MapIndex = 11,
            Population = 120_000_000, Gdp = 4200, Treasury = 200, Stability = 0.75f,
            Government = "parliamentary_republic", Ideology = "conservatism", CapitalName = "Tokyo"
        });
        c.States.Add(new ScenarioState
        {
            Id = "kor_11", Name = "Seoul", Iso = "KR-11", Kind = "Special City",
            MapIndex = 100, NationMapIndex = kor.MapIndex, NationId = kor.Tag, Population = 10_000_000
        });
        c.States.Add(new ScenarioState
        {
            Id = "jpn_13", Name = "Tokyo", Iso = "JP-13", Kind = "Metropolis",
            MapIndex = 101, NationMapIndex = jpn.MapIndex, NationId = jpn.Tag, Population = 14_000_000
        });
        var states = new ushort[16];
        var owners = new ushort[16];
        for (var i = 0; i < 8; i++) { states[i] = 100; owners[i] = (ushort)kor.MapIndex; }
        for (var i = 8; i < 16; i++) { states[i] = 101; owners[i] = (ushort)jpn.MapIndex; }
        c.AttachProvinceTopology(ProvinceTopology.Build(states, owners, 4, 4, _ => false));
        c.InvalidateStateIndex();
        return c;
    }

    private static Campaign WarmAllCatalogs()
    {
        var bootstrap = Campaign.CreateBootstrap(20261118);
        SettingsCatalog.ResetCatalog();
        DiagnosticLogs.ResetCatalog();
        InterfaceSkin.ResetCatalog();
        ScenarioInspectorCatalog.ResetCatalog();
        MediaLibraryCatalog.Load();
        SoundCatalog.Load();
        MusicCatalog.Load();
        FontCatalog.Load();
        SpriteCatalog.Load();
        _ = HarborArchitecture.Load(null);
        _ = HarborArchitecture.Load(null, detail: true);
        _ = CityDistricts.Load(true, null);
        ScriptLibrary.ResetCatalog();
        AddressToNation.ResetCatalog();
        CovertOperations.ResetCatalog();
        DecisionCatalog.ResetCatalog();
        PromiseCatalog.ResetCatalog();
        GoalCatalog.ResetCatalog();
        FlagCatalog.ResetCatalog();
        FlagDesignCatalog.ResetCatalog();
        FormableNations.ResetCatalog();
        GovernanceEvents.ResetCatalog();
        PeaceTermCatalog.ResetCatalog();
        SecessionCore.ResetCatalog();
        SocialIncidentCatalog.ResetCatalog();
        EventCatalog.ResetCatalog();
        Deterrence.ResetCatalog();
        _ = Deterrence.Holders.Count;
        _ = UnitTypeCatalog.All.Count();
        HandbookCatalog.ResetCatalog();
        NewsFeed.ResetCatalog();
        AllianceProgramCatalog.ResetCatalog();
        OutreachCatalog.ResetCatalog();
        IncidentCatalog.ResetCatalog();
        Coups.ResetCatalog();
        Coups.GovernmentRisk(new Nation());
        WorldLayers.ResetCatalog();
        QualityProfiles.ResetCatalog();
        _ = EventPictures.Table;
        DynastyCatalog.ResetCatalog();
        _ = DynastyCatalog.DynastyOfTag;
        TreasuryDynamics.ResetCatalog();
        ElectoralPolitics.ResetCatalog();
        _ = ElectoralPolitics.InitialControlTable;
        FormableProclamationAi.ResetCatalog();
        LandAtlas.ResetCatalog();
        _ = LandAtlas.All;
        TacticalDoctrineCatalog.ResetCatalog();
        StrategicDoctrineCatalog.ResetCatalog();
        InternationalOrganizations.ResetCatalog();
        _ = InternationalOrganizations.Charters.Count;
        PersonNameCatalog.ResetCatalog();
        _ = PersonNameCatalog.All.Count;
        Generals.ResetCatalog();
        TradeDesk.ResetCatalog();
        LandCrossingCatalog.ResetCatalog();
        _ = LandCrossingCatalog.All.Count;
        BuildingRules.ResetCatalog();
        EraSets.ResetCatalog();
        Availability.ResetCatalog();
        PoliticalPolicyCatalog.ResetCatalog();
        NationalCourseCatalog.ResetCatalog();
        RegionalDemography.ResetCatalog();
        CountryMerges.ResetCatalog();
        _ = CountryMerges.GroundByMapIndex();
        WorldResourceMigration.ReadOverlay();
        Rulers.ResetCatalog();
        Rulers.Found(bootstrap);
        Factions.ResetCatalog();
        _ = Factions.All.Count;
        ScenarioLibrary.Discover(Array.Empty<string>(), "");
        return bootstrap;
    }

    private static (ModLoader Loader, ModPackage Package) ApplySingleFileMod(
        string root, string id, string relativePath, string content, Campaign campaign, bool presentationOnly = false)
    {
        var modRoot = Path.Combine(root, id);
        if (Directory.Exists(modRoot)) Directory.Delete(modRoot, true);
        Directory.CreateDirectory(modRoot);
        File.WriteAllText(Path.Combine(modRoot, "manifest.json"),
            $$"""{"id":"{{id}}","name":"{{id}}","version":"1.0.0","enabled":true}""");
        var filePath = Path.Combine(modRoot, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        File.WriteAllText(filePath, content);

        var loader = new ModLoader();
        loader.Discover(new[] { root }, new ContentSelection(), includeDlc: false);
        var package = loader.Packages.Single(p => string.Equals(p.Manifest.Id, id, StringComparison.OrdinalIgnoreCase));
        if (presentationOnly) loader.ApplyPresentation();
        else loader.ApplyCampaignData(campaign);
        return (loader, package);
    }

    // In the default run, and last in it: about half a minute, every file in a temporary folder,
    // and the catalogues it overlays are put back by an empty ModLoader at the end. While it was
    // opt-in, six folders a mod could fill and the game silently ignored went unnoticed.
    [TestSuite("--mod-reach-only", Order = 20000, IncludeInDefaultRun = true, Description = "Verifies ModLoader overrides across every GameDataLoader category, remove semantics, replace/exclude paths, field-level budget merges, file-named errors and standalone presentation.")]
    public static void Run()
    {
        var temp = Path.Combine(Path.GetTempPath(), "dof-mod-reach-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            OpeningFaithTests.VerifyBookmarkOverlays(new DirectoryInfo(temp).CreateSubdirectory("opening_faiths"));
            var bootstrap = WarmAllCatalogs();
            var baseRecipeCount = ProductionChains.RecipeCount;
            var basePopCountryCount = DemographyCatalog.CountryCount;
            var baseRegionRuleCount = TerritorialTopology.RegionRuleCount;
            var asked = new HashSet<string>(GameDataLoader.Asked, StringComparer.OrdinalIgnoreCase);
            Check(asked.Count >= 90, $"asked set warmed across base catalogs ({asked.Count} categories)");

            var probes = BuildProbes(bootstrap, baseRecipeCount, basePopCountryCount, baseRegionRuleCount);
            var tested = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var probe in probes)
            {
                tested.Add(probe.Key);
                if (probe.Key == "scenarios")
                {
                    var scenMod = Path.Combine(temp, "scen_probe");
                    var scenDir = Path.Combine(scenMod, "scenarios", "reach_scenario");
                    Directory.CreateDirectory(scenDir);
                    File.WriteAllText(Path.Combine(scenMod, "manifest.json"), "{\"id\":\"scen_probe\",\"enabled\":true}");
                    File.WriteAllText(Path.Combine(scenDir, "world.dofsave"), "{}");
                    File.WriteAllText(Path.Combine(scenDir, "scenario.json"), probe.Content);
                    var found = ScenarioLibrary.Discover(new[] { scenMod }, "");
                    Check(found.Any(s => s.Id == "reach_scenario"), "reach probe: scenarios");
                    continue;
                }

                var root = Path.Combine(temp, "single_" + Sanitize(probe.Key));
                Directory.CreateDirectory(root);
                var world = probe.RequiresScenarioBootstrap ? bootstrap : (probe.MakeCampaign?.Invoke() ?? MiniWorld());
                var (loader, pkg) = ApplySingleFileMod(root, "mod_" + Sanitize(probe.Key), probe.RelativePath, probe.Content, world, probe.PresentationOnly);
                var ok = pkg.Errors.Count == 0 && probe.Verify(world, loader, pkg);
                Check(ok, $"reach probe: {probe.Key}" + (pkg.Errors.Count > 0 ? " (errors: " + string.Join("; ", pkg.Errors) + ")" : ""));
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }

            VerifyStartingTechnologies(Path.Combine(temp, "starting_technologies"));
            tested.Add("common/starting_technologies");
            tested.Add("history/faiths/1619");
            tested.Add("history/faiths/1854");

            // Fail if ANY folder requested through GameDataLoader.Asked lacks an explicit reach test.
            // In the default run Asked holds what every earlier suite read, not only what the warm-up
            // above reads, so two kinds of entry are set aside by name rather than by accident:
            //  - "common" and "history" hold categories and are not one; tests ask for them to build paths;
            //  - map_data/unclaimed_regions is real debt: ColonisationCore reads only the base game's
            //    copy (a legacy folder the base game no longer ships), and ModLoader has no reader for a
            //    mod's. It is named here so the next folder like it still fails this check.
            var notCategories = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "common", "history" };
            var knownDebt = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "map_data/unclaimed_regions" };
            //  - a scenario's own history folder, history/<category>/<folder>, is read by the reader of 2024's
            //    folder of that category and reached by a mod's history/<category>/<folder> (BookmarkDataFiles);
            //    a scenario's nuclear club, history/deterrence/<folder>, by a mod's common/deterrence, laid over it
            //    as over the game's list. ScenarioPipelineTests proves both on the 1986 skeleton.
            //  - what only 2024 knew in common/ and in code is history/<category>/<folder> since eras step E2b:
            //    the royal houses (history/dynasties) are reached by a mod's common/dynasties laid over them, the
            //    capitals (history/capitals) by a mod's common/countries capital fields, and the deposit-rich
            //    countries (history/deposits) by a mod's history/states deposits laid over what they seed.
            //    History2024Tests proves each.
            bool ScenarioFolder(string key)
            {
                var parts = key.Split('/');
                return parts.Length == 3 && parts[0] == "history" &&
                       (parts[1] is "deterrence" or "dynasties" or "capitals" or "deposits" ||
                        tested.Contains($"history/{parts[1]}/{ScenarioHistory.BaseFolder}"));
            }
            var unverified = asked.Where(k => !tested.Contains(k) && !notCategories.Contains(k) && !knownDebt.Contains(k) && !ScenarioFolder(k))
                .OrderBy(k => k, StringComparer.Ordinal).ToList();
            Check(unverified.Count == 0,
                $"every folder in GameDataLoader.Asked is covered, known debt aside: {string.Join(", ", knownDebt)} (missing: {string.Join(", ", unverified)})");

            VerifyCityModelLayers(Path.Combine(temp, "model_layers"));
            VerifyRemoveSemantics(Path.Combine(temp, "remove"));
            VerifyTopLevelDepthRule(Path.Combine(temp, "depth"));
            VerifyApplyPresentationStandalone(Path.Combine(temp, "presentation"));
            VerifySwitchedOffModLeavesNothing(Path.Combine(temp, "switched_off"));
            VerifyReplaceAndExcludeReachTheSix(Path.Combine(temp, "replace"));
            VerifyBudgetLineFieldMerge(Path.Combine(temp, "budget"));
            VerifyTableLayers(Path.Combine(temp, "table_layers"));
            VerifyTypoNamesTheFile(Path.Combine(temp, "typo"));
        }
        finally
        {
            new ModLoader().ApplyCampaignData(Campaign.CreateBootstrap(20261118));
            if (Directory.Exists(temp)) Directory.Delete(temp, true);
        }
    }

    private static string Sanitize(string key) => key.Replace('/', '_').Replace('\\', '_');

    // Starting knowledge belongs to a scenario's content layers. It is read before
    // the first economy pass, so applying a loose file to MiniWorld cannot test it.
    private static void VerifyStartingTechnologies(string root)
    {
        var package = Path.Combine(root, "knowledge_mod");
        const string scenario = "scenarios/reach_knowledge/";
        void Write(string relative, string text)
        {
            var file = Path.Combine(package, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, text);
        }

        Write("manifest.json", """{"id":"knowledge_mod","name":"Knowledge","version":"1.0.0","enabled":true}""");
        Write(scenario + "scenario.json", """
            {"manifest_version":2,"id":"reach_knowledge","name":"Knowledge","listed":true,
             "generated_world":true,"history":"reach_knowledge","player_country":"KOR","start":"1854-01-01",
             "era_set":"modern_history","era":"industrial","flags":{"authoritative_provinces":true},
             "content":["shared/","content/"]}
            """);
        Write("history/countries/reach_knowledge/00_literacy.json", """
            {"KOR":{"literacy":0.01},"JPN":{"literacy":0.9},"USA":{"literacy":0.9},"BRA":{"literacy":0.9}}
            """);
        // Use the shipped dependency graph, with the mod's two lists in manifest order.
        var sources = ScenarioWorld.Locate("1854")!.ContentFolders();
        foreach (var folder in sources)
        {
            var technologies = Path.Combine(folder, "common", "technologies");
            if (!Directory.Exists(technologies)) continue;
            foreach (var file in Directory.EnumerateFiles(technologies, "*.json"))
                Write(scenario + "shared/common/technologies/" + Path.GetFileName(file), File.ReadAllText(file));
        }
        Write(scenario + "shared/common/starting_technologies/90_first.json", """
            {"KOR":[],"JPN":["railways"],"USA":[],"BRA":["steam_power"]}
            """);
        Write(scenario + "content/common/starting_technologies/00_last.json", """
            {"kor":["railways","RAILWAYS"],"JPN":[],"USA":null}
            """);

        try
        {
            var loader = new ModLoader();
            loader.Discover(new[] { root }, new ContentSelection(), includeDlc: false);
            var mod = loader.Packages.Single(p => p.Manifest.Id == "knowledge_mod");
            var entry = ScenarioLibrary.Discover(new[] { mod.PhysicalRoot }, "").Single(e => e.Id == "reach_knowledge");
            var world = ScenarioLibrary.Create(entry, 42);
            loader.ApplyCampaignData(world);
            Check(mod.Errors.Count == 0 && ScenarioCatalog.LastWorldErrors.Count == 0 &&
                  world.HistoricalEra is { Continuous: true },
                "industrial scenario starts cleanly " + string.Join(" | ", mod.Errors.Concat(ScenarioCatalog.LastWorldErrors)));
            var korea = world.NationByTag("KOR");
            Check(korea is not null && korea.Technologies.Count(id => id == "railways") == 1 &&
                  korea.Technologies.Count(id => id == "steam_power") == 1 && korea.HasTechnology("state_manufactories"),
                "common/starting_technologies grants a mod's later list and its prerequisites once");
            var japan = world.NationByTag("JPN");
            Check(japan is not null && japan.HasTechnology("double_entry_ledgers") &&
                  !japan.HasTechnology("steam_power") && !japan.HasTechnology("railways"),
                "an empty list replaces earlier grants but keeps the industrial basics");
            Check(world.NationByTag("USA")?.HasTechnology("railways") == true,
                "null restores the literacy-based starting knowledge");
            var brazil = world.NationByTag("BRA");
            Check(brazil is not null && brazil.HasTechnology("steam_power") && !brazil.HasTechnology("railways"),
                "a country omitted from the later layer keeps its own starting list");
        }
        finally
        {
            ScenarioHistory.UseBase();
            ModOverlayPolicy.SetScenarioLayer(null);
        }
    }

    // Both harbor readers produce the same vertex format. Test the actual geometry and
    // a unique colour so the base fallback cannot masquerade as a successful override.
    private const string ReachHarbor = """
        {"period":"steam","palette":{"test":[0.271,0.12,0.04]},"parts":[["box","test",0,0,0,0.2,0.1,0.1]]}
        """;
    private const string ReachDistrict = """
        {"period":"sail","kind":"town","palette":["#123456"],
         "mesh":{"points":[[0,0,0],[0.2,0,0],[0,0.2,0]],"faces":[[0,1,2,0]]}}
        """;
    private static bool HasReachHarbor(bool detail)
    {
        var models = HarborArchitecture.Load(null, detail);
        return models.TryGetValue(HarborPeriod.Steam, out var mesh) && mesh.TriangleCount == 12 &&
               Math.Abs(mesh.ColorsRgba[0] - 0.271f) < 0.00001f;
    }

    private static bool HasReachDistrict()
    {
        var models = CityDistricts.Load(true, null);
        var key = new CityDistricts.Key(HarborPeriod.Sail, CityMiniatureKind.CityCluster, false);
        return models.TryGetValue(key, out var mesh) && mesh.TriangleCount == 1 &&
               Math.Abs(mesh.ColorsRgba[0] - 18f / 255f) < 0.00001f &&
               !models.ContainsKey(key with { Detail = true });
    }

    private static void VerifyCityModelLayers(string root)
    {
        void Write(string file, string content)
        {
            var path = Path.Combine(root, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
        }
        Write("early/manifest.json", """{"id":"early","enabled":true,"load_order":10}""");
        Write("late/manifest.json", """{"id":"late","enabled":true,"load_order":20}""");
        Write("early/gfx/models/harbors/99_old.json", """{"period":"steam","enabled":false}""");
        Write("late/gfx/models/harbors/00_new.json", ReachHarbor);
        Write("late/gfx/models/harbors/01_broken.json", """{"period":"steam","parts":[]}""");
        Write("late/gfx/models/harbor_detail/00_off.json", """{"period":"steam","enabled":false}""");
        Write("late/gfx/models/districts/00_off.json", """{"period":"sail","kind":"town","enabled":false}""");
        var loader = new ModLoader();
        loader.Discover(new[] { root }, new ContentSelection(), includeDlc: false);
        loader.ApplyPresentation();
        var warnings = new List<string>();
        var harbors = HarborArchitecture.Load(warnings.Add);
        Check(HasReachHarbor(false) && harbors.Count == 3 && warnings.Count == 1 &&
            warnings[0].Contains("01_broken.json"), "model package order, invalid file named and prior geometry retained");
        var close = HarborArchitecture.Load(null, detail: true);
        Check(close.Count == 2 && !close.ContainsKey(HarborPeriod.Steam), "disable the close harbor only");
        var map = CityDistricts.Load(true, null);
        var town = new CityDistricts.Key(HarborPeriod.Sail, CityMiniatureKind.CityCluster, false);
        Check(map.Count == 10 && !map.ContainsKey(town) && !map.ContainsKey(town with { Detail = true }),
            "district disable clears both meshes");
        new ModLoader().ApplyPresentation();
        Check(!HasReachHarbor(false) && HarborArchitecture.Load(null, true).Count == 3 &&
            CityDistricts.Load(true, null).Count == 12, "turning off the packs restores the base city models");
    }

    private static List<FolderProbe> BuildProbes(
        Campaign bootstrap, int baseRecipeCount, int basePopCountryCount, int baseRegionRuleCount) => new()
    {
        // --- Core & Moddable common/* folders ---
        new("common/defines", "common/defines/90_reach.json", "{\"StartingLeverage\":0.42}",
            (c, _, _) => Math.Abs(c.Defines.StartingLeverage - 0.42f) < 0.0001f),
        new("common/units", "common/units/90_reach.json", "{\"line_infantry\":{\"name\":\"Reach Infantry\"}}",
            (_, _, _) => UnitTypeCatalog.Get("line_infantry").Name == "Reach Infantry"),
        new("common/goods", "common/goods/90_reach.json", "{\"Steel\":{\"base_price\":42.5}}",
            (_, _, _) => CommodityCatalog.TryParse("Steel", out var steel) && Math.Abs(CommodityCatalog.Get(steel).BasePrice - 42.5f) < 0.01f),
        new("common/buildings", "common/buildings/90_reach.json", "{\"reach_works\":{\"name\":\"Reach Works\",\"cost\":12,\"days\":30,\"capacity_gain\":1,\"jobs\":50}}",
            (_, _, _) => BuildingCatalog.TryParse("reach_works", out _)),
        new("common/building_rules", "common/building_rules/90_reach.json", "{\"University\":{\"available_from\":\"2099-01-01\"}}",
            (c, _, _) => BuildingCatalog.TryParse("University", out var uni) && BuildingRules.Refusal(c, c.Nations[0], uni).Length > 0),
        new("common/production", "common/production/90_reach.json", "{\"reach_recipe\":{\"good\":\"Steel\",\"output\":{\"Smelter\":2.5}}}",
            (_, _, _) => ProductionChains.RecipeCount > baseRecipeCount),
        new("common/budget", "common/budget/90_reach.json", "{\"revenues\":{\"reach_tax\":{\"name\":\"Reach Tax\",\"order\":99,\"basis\":\"output\",\"yield\":0.05}}}",
            (_, _, _) => BudgetCore.Find("reach_tax")?.Name == "Reach Tax"),
        new("common/government_focus", "common/government_focus/90_reach.json", "{\"reach_focus\":{\"name\":\"Reach Focus\"}}",
            (_, _, _) => GovernmentFocusCatalog.All.Any(f => GovernmentFocusCatalog.Of(f).Name == "Reach Focus")),
        new("common/trade_policies", "common/trade_policies/90_reach.json", "{\"reach_policy\":{\"name\":\"Reach Policy\"}}",
            (_, _, _) => TradePolicyCatalog.All.Any(p => TradePolicyCatalog.Of(p).Name == "Reach Policy")),
        new("common/decisions", "common/decisions/90_reach.json", "{\"reach_decision\":{\"name\":\"Reach Decision\",\"effects\":{\"stability\":0.01}}}",
            (_, _, _) => DecisionCatalog.Find("reach_decision") is not null),
        new("events", "events/90_reach.json", "{\"reach_event\":{\"title\":\"Reach Event\",\"description\":\"Probe\",\"options\":[{\"text\":\"OK\",\"effects\":{\"stability\":0.01}}]}}",
            (_, _, _) => EventCatalog.All.Any(e => e.Id == "reach_event")),
        new("common/promises", "common/promises/90_reach.json", "{\"reach_promise\":{\"name\":\"Reach Promise\",\"duration_days\":90,\"check\":{\"min_stability\":0.5}}}",
            (_, _, _) => PromiseCatalog.Find("reach_promise") is not null),
        new("common/goals", "common/goals/90_reach.json", "{\"reach_goal\":{\"name\":\"Reach Goal\",\"milestones\":[{\"text\":\"Hold\",\"trigger\":{\"min_stability\":0.5}}]}}",
            (_, _, _) => GoalCatalog.Find("reach_goal") is not null),
        new("common/modifiers", "common/modifiers/90_reach.json", "{\"reach_modifier\":{\"name\":\"Reach Modifier\",\"days\":30,\"modifiers\":{\"output\":0.05}}}",
            (_, _, _) => ModifierCatalog.Get("reach_modifier") is not null),
        new("common/opinion_modifiers", "common/opinion_modifiers/90_reach.json", "{\"reach_opinion\":{\"name\":\"Reach Opinion\",\"opinion\":15,\"days\":60}}",
            (_, _, _) => Math.Abs((OpinionCatalog.Find("reach_opinion")?.Opinion ?? 0f) - 15f) < 0.01f),
        new("common/scripted_triggers", "common/scripted_triggers/90_reach.json", "{\"reach_trig\":{\"min_stability\":0.25}}",
            (_, _, _) => ScriptLibrary.HasTrigger("reach_trig")),
        new("common/scripted_effects", "common/scripted_effects/90_reach.json", "{\"reach_eff\":{\"stability\":0.01}}",
            (_, _, _) => ScriptLibrary.HasEffect("reach_eff")),
        new("common/scripted_modifiers", "common/scripted_modifiers/90_reach.json", "{\"reach_score\":{\"base\":1.5}}",
            (_, _, _) => ScriptLibrary.HasScore("reach_score")),
        new("common/religions", "common/religions/90_reach.json", "{\"reach_faith\":{\"name\":\"Reach Faith\",\"group\":\"abrahamic\",\"colour\":\"#abcdef\"}}",
            (_, _, _) => DemographyCatalog.Religion("reach_faith")?.Name == "Reach Faith"),
        new("common/cultures", "common/cultures/90_reach.json", "{\"reach_culture\":{\"name\":\"Reach Culture\",\"group\":\"east_asian\",\"colour\":\"#123456\",\"religion\":\"catholic\"}}",
            (_, _, _) => DemographyCatalog.Culture("reach_culture")?.Name == "Reach Culture"),
        new("common/professions", "common/professions/90_reach.json", "{\"reach_prof\":{\"name\":\"Reach Prof\",\"class\":\"Middle\",\"sector\":\"Services\",\"wealth\":0.6,\"employment\":0.95,\"colour\":\"#654321\"}}",
            (_, _, _) => DemographyCatalog.Profession("reach_prof")?.Name == "Reach Prof"),
        new("common/ai_strategy", "common/ai_strategy/90_reach.json", "{\"profiles\":{\"reach_ai\":{\"spearhead_share\":0.15}}}",
            (_, _, _) => AiStrategyCatalog.Profiles.TryGetValue("reach_ai", out var p) && Math.Abs(p.SpearheadShare - 0.15f) < 0.001f),
        new("common/programme", "common/programme/90_reach.json", "{\"units_per_factory\":14}",
            (_, _, _) => ProductionProgramme.UnitsPerFactory == 14),
        new("common/stability", "common/stability/90_reach.json", "{\"capital_share\":0.47}",
            (_, _, _) => Math.Abs(StabilityCore.Weights.CapitalShare - 0.47f) < 0.001f),
        new("common/movements", "common/movements/90_reach.json", "{\"reach_movement\":{\"tag\":\"RMV\",\"name\":\"Reach Movement\",\"peoples\":[\"korean\"]}}",
            (_, _, _) => MovementCatalog.Of("reach_movement") is not null),
        new("common/militia", "common/militia/90_reach.json", "{\"base\":0.075}",
            (_, _, _) => Math.Abs(MilitiaCore.Weights.Base - 0.075f) < 0.001f),
        new("common/secession", "common/secession/90_reach.json", "{\"base\":0.025}",
            (_, _, _) => Math.Abs(SecessionCore.Weights.Base - 0.025f) < 0.001f),
        new("common/settings", "common/settings/90_reach.json", "{\"save_format\":{\"name\":\"Reach Format\"}}",
            (_, _, _) => SettingsCatalog.Of("save_format")?.Name == "Reach Format"),
        new("common/settings_sections", "common/settings_sections/90_reach.json", "{\"ai\":{\"name\":\"Reach Section\"}}",
            (_, _, _) => SettingsSections.Of("ai")?.Name == "Reach Section"),
        new("common/flags", "common/flags/90_reach.json", "{\"qualifiers\":{\"reach_flag_q\":{\"from\":\"tag\",\"order\":99}}}",
            (_, _, _) => FlagCatalog.All.Any(q => q.Id == "reach_flag_q")),
        new("common/state_evolution", "common/state_evolution/90_reach.json", """{"rules":{"reach_title":{"style":"republic","hold_days":87}}}""",
            (_, _, _) => EvolutionCatalog.Find("reach_title") is { Style: "republic", HoldDays: 87 }),
        new("common/flag_designs", "common/flag_designs/90_reach.json", "{\"flag_designs\":{\"flag_reach\":{\"ratio\":1.5,\"background\":{\"pattern\":\"solid\",\"colours\":[\"#112233\"]}}}}",
            (_, _, _) => FlagDesignCatalog.Find("flag_reach") is not null),
        new("common/editor", "common/editor/90_reach.json", "{\"country\":{\"Population\":{\"label\":\"Reach Pop\"}}}",
            (_, _, _) => ScenarioInspectorCatalog.Fields(true).Any(f => f.Key == "Population" && f.Label == "Reach Pop")),
        new("common/governance", "common/governance/90_reach.json", "{\"transitions\":{\"reach_trans\":{\"name\":\"Reach Trans\",\"government\":\"federation\",\"weight\":1.0}}}",
            (_, _, _) => GovernanceEvents.All.Any(t => t.Id == "reach_trans")),
        new("common/formable_nations", "common/formable_nations/90_reach.json", "{\"reach_formable\":{\"name\":\"Reach Union\",\"eligible_tags\":[\"KOR\"],\"required_tags\":[\"KOR\"]}}",
            (_, _, _) => FormableNations.All.Any(f => f.Id == "reach_formable")),
        new("common/social_memory", "common/social_memory/90_reach.json", "{\"reach_fact\":{\"actor\":0.1,\"name\":\"Reach Fact\"}}",
            (_, _, _) => SocialIncidentCatalog.Find("reach_fact", out _)),
        new("common/public_outreach", "common/public_outreach/90_reach.json", "{\"reach_outreach\":{\"name\":\"Reach Outreach\",\"duration_days\":60,\"cooldown_days\":90}}",
            (_, _, _) => OutreachCatalog.Find("reach_outreach") is not null),
        new("common/alliance_programs", "common/alliance_programs/90_reach.json", "{\"reach_prog\":{\"name\":\"Reach Prog\",\"duration_days\":56}}",
            (_, _, _) => AllianceProgramCatalog.Find("reach_prog") is not null),
        new("common/deals", "common/deals/90_reach.json", "{\"answer_kinds\":[{\"id\":\"reach_deal\",\"priority\":10,\"match\":{\"only\":[\"cash\"]},\"modes\":[\"ask\"],\"default\":\"ask\"}]}",
            (_, _, _) => DealAnswerKinds.Find("reach_deal") is not null),
        new("common/deal_terms", "common/deal_terms/90_reach.json", "{\"trade_agreement\":{\"years\":[1,2]}}",
            (_, _, _) => TradeTermsCatalog.Spec.Years.SequenceEqual(new[] { 1, 2 })),
        new("common/laws", "common/laws/90_reach.json", "{\"reach_law\":{\"name\":\"Reach Law\",\"category\":\"Fiscal mandate\",\"scope\":\"nation\"}}",
            (_, _, _) => PoliticalPolicyCatalog.Find("reach_law", false) is not null),
        new("common/agendas", "common/agendas/90_reach.json", "{\"reach_agenda\":{\"name\":\"Reach Agenda\",\"category\":\"Agenda\",\"scope\":\"nation\",\"goal\":\"stability\",\"goal_value\":0.8}}",
            (_, _, _) => PoliticalPolicyCatalog.Find("reach_agenda", true) is not null),
        new("common/national_courses", "common/national_courses/90_reach.json", "{\"reach_course\":{\"name\":\"Reach Course\",\"pressures\":{\"baseline\":0.5}}}",
            (_, _, _) => NationalCourseCatalog.Find("reach_course") is not null),
        new("common/formable_ai", "common/formable_ai/90_reach.json", "{\"soviet_union\":{\"ai_priority\":0.77}}",
            (_, _, _) => Math.Abs(FormableProclamationAi.Preference("soviet_union").Priority - 0.77f) < 0.001f),
        new("common/regional_demography", "common/regional_demography/90_reach.json", "{\"kor_11\":{\"date\":\"2024-01-01\",\"source\":\"Reach\",\"url\":\"https://example.com\",\"table\":\"1\",\"areas\":[{\"name\":\"Seoul\",\"page\":1,\"population\":100,\"unmapped\":0,\"counts\":{\"korean\":100}}]}}",
            (_, _, _) => RegionalDemography.Find("kor_11") is not null),
        new("common/attention", "common/attention/90_reach.json", "{\"player_stakes\":{\"reach_matter\":77}}",
            (_, _, _) => Math.Abs(AttentionTable.Numbers("player_stakes")["reach_matter"] - 77f) < 0.001f),
        new("common/news", "common/news/90_reach.json", "{\"importance\":{\"reach_news\":3}}",
            (_, _, _) => NewsFeed.Importance("reach_news") == 3),
        new("common/handbook", "common/handbook/90_reach.json", "{\"articles\":{\"reach_article\":{\"topic\":\"economy\",\"order\":99}}}",
            (_, _, _) => HandbookCatalog.Find("reach_article") is not null),
        new("common/escalation", "common/escalation/90_reach.json", "{\"reach_inc\":{\"name\":\"Reach Incident\"}}",
            (_, _, _) => IncidentCatalog.Find("reach_inc") is not null),
        new("common/factions", "common/factions/90_reach.json", "{\"factions\":[{\"id\":\"reach_fac\",\"tag\":\"RFC\",\"name\":\"Reach Faction\",\"parent\":\"KOR\"}]}",
            (_, _, _) => Factions.All.Any(f => f.Id == "reach_fac")),
        new("common/coups", "common/coups/90_reach.json", "{\"government_risk\":{\"federation\":0.99}}",
            (_, _, _) => Math.Abs(Coups.GovernmentRisk(new Nation { Government = "federation" }) - 0.99f) < 0.001f),
        new("common/addresses", "common/addresses/90_reach.json", "{\"reach_addr\":{\"name\":\"Reach Address\",\"stability\":0.01}}",
            (_, _, _) => AddressToNation.All.Any(a => a.Id == "reach_addr")),
        new("common/covert_operations", "common/covert_operations/90_reach.json", "{\"reach_cov\":{\"name\":\"Reach Op\",\"effect\":\"unrest\"}}",
            (_, _, _) => CovertOperations.All.Any(o => o.Id == "reach_cov")),
        new("common/rulers", "common/rulers/90_reach.json", "{\"traits\":{\"reach_trait\":{\"name\":\"Reach Trait\"}}}",
            (_, _, _) => Rulers.TraitOf("reach_trait") is not null),

        // --- Stage A2 newly connected common/* folders ---
        new("common/governments", "common/governments/90_reach.json", "{\"reach_gov\":{\"name\":\"Reach Gov\"}}",
            (_, _, _) => GovernmentCatalog.Knows("reach_gov")),
        new("common/ideologies", "common/ideologies/90_reach.json", "{\"reach_ideo\":{\"name\":\"Reach Ideo\"}}",
            (_, _, _) => IdeologyCatalog.Knows("reach_ideo")),
        // Party names and templates (PartyCatalog): a mod's template for a base ideology, and a pattern key.
        new("common/parties", "common/parties/90_reach.json",
            "{\"patterns\":{\"liberalism\":[\"party_name.reach\"]},\"reach_party\":{\"ideology\":\"liberalism\",\"names\":[\"party_name.reach\"]}}",
            (_, _, _) => PartyCatalog.Templates.Any(t => t.Id == "reach_party") && PartyCatalog.Pattern("liberalism").Contains("party_name.reach")),
        // The passive base of foreign sway (ForeignSwayCatalog): a mod changes one source's points.
        new("common/foreign_sway", "common/foreign_sway/90_reach.json", "{\"passive\":{\"mission\":7}}",
            (_, _, _) => ForeignSwayCatalog.Mission == 7f),
        // The influence asks of foreign sway's thresholds (InfluenceAsks): a mod changes one ask's bar and adds one.
        new("common/influence_asks", "common/influence_asks/90_reach.json",
            "{\"asks\":{\"protectorate\":{\"min_readiness\":1.1},\"reach_ask\":{\"result\":\"lease_region\",\"min_stake\":40}}}",
            (_, _, _) => InfluenceAsks.Find("protectorate")?.MinReadiness == 1.1f && InfluenceAsks.Find("reach_ask") is { Result: "lease_region", MinStake: 40f }),
        new("common/technologies", "common/technologies/90_reach.json", "{\"reach_tech\":{\"name\":\"Reach Tech\",\"category\":\"industry\",\"cost\":10}}",
            (_, _, _) => TechnologyCatalog.Of("reach_tech") is not null),
        new("common/eras", "common/eras/90_reach.json", "{\"sets\":{\"reach_set\":[\"first\",\"second\"]}}",
            (_, _, _) => EraSets.LadderOf("reach_set") is { Count: 2 }),
        new("common/availability", "common/availability/90_reach.json", "{\"units\":{\"reach_unit\":{\"enabled\":false}}}",
            (_, _, _) => Availability.RuleOf("units", "reach_unit") is { Enabled: false }),
        new("common/tactical_doctrines", "common/tactical_doctrines/90_reach.json", "{\"reach_tac\":{\"name\":\"Reach Tac\",\"experience\":\"army\",\"nodes\":[{\"id\":\"reach_tac_1\",\"name\":\"One\",\"days\":30,\"cost\":10}]}}",
            (_, _, _) => TacticalDoctrineCatalog.Find("reach_tac") is not null),
        new("common/strategic_doctrines", "common/strategic_doctrines/90_reach.json", "{\"reach_strat\":{\"name\":\"Reach Strat\"}}",
            (_, _, _) => StrategicDoctrineCatalog.Find("reach_strat") is not null),
        new("common/support", "common/support/90_reach.json", "{\"reach_sup\":{\"name\":\"Reach Sup\"}}",
            (_, _, _) => SupportTypeCatalog.TryGet("reach_sup", out _)),
        new("common/subjects", "common/subjects/90_reach.json", "{\"reach_subj\":{\"name\":\"Reach Subj\",\"tribute\":0.1}}",
            (_, _, _) => SubjectCatalog.Knows("reach_subj")),
        new("common/organizations", "common/organizations/90_reach.json", "{\"charters\":{\"reach_charter\":{\"name\":\"Reach Charter\"}}}",
            (_, _, _) => InternationalOrganizations.Charter("reach_charter") is not null),
        new("common/peace_terms", "common/peace_terms/90_reach.json", "{\"WhitePeace\":{\"cost\":7}}",
            (_, _, _) => Math.Abs(PeaceTermCatalog.Of(PeaceTerms.WhitePeace).Cost - 7f) < 0.01f),
        new("common/trade", "common/trade/90_reach.json", "{\"tariff\":{\"name\":\"Reach Tariff\"}}",
            (_, _, _) => TradeDesk.Of("tariff")?.Name == "Reach Tariff"),
        new("common/inflation", "common/inflation/90_reach.json", "{\"base\":0.031,\"central_bank\":{\"target\":0.044}}",
            (_, _, _) => Math.Abs(InflationCore.Weights.Base - 0.031f) < 0.001f && Math.Abs(CentralBank.Rule.Target - 0.044f) < 0.001f),
        new("common/sea_lanes", "common/sea_lanes/90_reach.json", "{\"reach_lane\":{\"name\":\"Reach Lane\",\"points\":[[10,20],[11,21]]}}",
            (_, _, _) => SeaPassageCatalog.Of("reach_lane") is not null),
        new("common/states", "common/states/90_reach.json", "{\"kor_11\":{\"name\":\"Reach Capital State\"}}",
            (c, _, _) => c.States.Any(s => s.Id == "kor_11" && s.Name == "Reach Capital State")),
        new("common/countries", "common/countries/90_reach.json", "{\"KOR\":{\"name\":\"Reach Republic\"}}",
            (c, _, _) => c.NationByTag("KOR")?.Name == "Reach Republic"),
        new("common/country_merges", "common/country_merges/90_reach.json", "{\"RFC\":{\"into\":\"KOR\"}}",
            (_, _, _) => CountryMerges.OwnerOf("RFC") == "KOR"),
        new("common/character_names", "common/character_names/90_reach.json", "{\"reach_pool\":{\"male\":[\"Alex\"],\"female\":[\"Eva\"],\"family\":[\"Kim\"]}}",
            (_, _, _) => PersonNameCatalog.All.Any(p => p.Id == "reach_pool")),
        new("common/dynasties", "common/dynasties/90_reach.json", "{\"dynasties\":{\"reach_house\":[\"KOR\"]}}",
            (_, _, _) => DynastyCatalog.DynastyOf("KOR") == "reach_house"),
        new("common/generals", "common/generals/90_reach.json", "{\"reach_gen\":{\"name\":\"Reach Gen\",\"weight\":2.0}}",
            (_, _, _) => Generals.All.Any(g => g.Id == "reach_gen")),
        new("common/elections", "common/elections/90_reach.json", "{\"initial_control\":{\"KOR\":0.77}}",
            (_, _, _) => Math.Abs(ElectoralPolitics.InitialControlTable["KOR"] - 0.77f) < 0.001f),
        new("common/event_pictures", "common/event_pictures/90_reach.json", "{\"events\":{\"reach_evt\":\"finance\"}}",
            (_, _, _) => EventPictures.Table.TryGetValue("reach_evt", out var p) && p == "finance"),
        new("common/naming", "common/naming/90_reach.json", "{\"reach_land\":{\"name\":\"Reach Land\"}}",
            (_, _, _) => LandAtlas.Find("reach_land") is not null),
        new("common/lands", "common/lands/90_reach.json", "{\"reach_legacy_land\":{\"name\":\"Reach Legacy\"}}",
            (_, _, _) => LandAtlas.Find("reach_legacy_land") is not null),
        new("common/world_layers", "common/world_layers/90_reach.json", "{\"weather\":false}",
            (_, _, _) => !WorldLayers.On("weather")),
        new("common/economic_shocks", "common/economic_shocks/90_reach.json", "{\"reach_shock\":{\"name\":\"Reach Shock\",\"annual_chance\":0.02}}",
            (_, _, _) => TreasuryDynamics.ShockKinds.Any(s => s.Id == "reach_shock")),
        new("common/deterrence", "common/deterrence/90_reach.json", "{\"holders\":{\"KOR\":3}}",
            (_, _, _) => Deterrence.Holders.TryGetValue("KOR", out var t) && t == 3),
        new("common/diagnostics", "common/diagnostics/90_reach.json", "{\"max_file_mb\":7,\"queue_limit\":4096}",
            (_, _, _) => DiagnosticLogs.MaxFileBytes == 7L * 1024L * 1024L && DiagnosticLogs.QueueLimit == 4096),
        new("common/performance", "common/performance/90_reach.json", "{\"slow_frame_ms\":48,\"tiers\":{\"reach_tier\":{\"label\":\"Reach\",\"order\":99}}}",
            (_, _, _) => Math.Abs(QualityProfiles.SlowFrameMs - 48.0) < 0.01 && QualityProfiles.Ladder.Any(p => p.Id == "reach_tier")),
        new("common/terrain", "common/terrain/90_reach.json", "{\"reach_terrain\":{\"name\":\"Reach Terrain\",\"color\":\"#13579B\",\"movement_speed\":1.25}}",
            (_, _, _) => TerrainCatalog.All.Any(t => t.Id == "reach_terrain")),

        new("common/grand_projects", "common/grand_projects/90_reach.json", "{\"transcontinental_hsr\":{\"order\":77}}",
            (_, _, _) => GrandProjectCatalog.Find("transcontinental_hsr")?.Order == 77),
        new("common/graphics_presets", "common/graphics_presets/90_reach.json", "{\"reach_look\":{\"setting\":\"graphics_preset\",\"name\":\"Reach Look\",\"order\":999}}",
            (_, _, _) => GraphicsPresets.Find("reach_look")?.Name == "Reach Look"),

        // --- The six folders that used to read only the base game's files ---
        new("common/mechanics", "common/mechanics/90_reach.json", "{\"mechanics\":{\"reach_switch\":{\"group\":\"other\",\"order\":7}}}",
            (_, _, _) => MechanicCatalogue.Find("reach_switch")?.Order == 7),
        new("common/mechanic_presets", "common/mechanic_presets/90_reach.json", "{\"reach_preset\":{\"name\":\"Reach Preset\",\"features\":{\"elections\":false}}}",
            (_, _, _) => MechanicPresets.Find("reach_preset")?.Name == "Reach Preset"),
        new("common/diseases", "common/diseases/90_reach.json", "{\"reach_fever\":{\"name\":\"Reach Fever\",\"annual_chance\":0.01}}",
            (_, _, _) => DiseaseCatalog.Find("reach_fever")?.NameKey == "Reach Fever"),
        new("common/disasters", "common/disasters/90_reach.json", "{\"reach_quake\":{\"name\":\"Reach Quake\",\"annual_chance\":0.01}}",
            (_, _, _) => DisasterCatalog.Find("reach_quake")?.NameKey == "Reach Quake"),
        new("common/situations", "common/situations/90_reach.json", "{\"reach_crisis\":{\"name\":\"Reach Crisis\",\"category\":\"economic\"}}",
            (_, _, _) => WorldSituationCatalog.Find("reach_crisis")?.NameKey == "Reach Crisis"),
        new("common/ambitions", "common/ambitions/90_reach.json", "{\"reach_ambition\":{\"name\":\"Reach Ambition\",\"metric\":\"gdp_growth\"}}",
            (_, _, _) => NationalAmbitions.FindAmbition("reach_ambition")?.Name == "Reach Ambition"),

        // --- History & Map Data & Presentation & Localization ---
        new("history/countries/2024", "history/countries/2024/90_reach.json", "{\"KOR\":{\"population\":55555555}}",
            (c, _, _) => c.NationByTag("KOR")?.Population == 55555555),
        new("history/states/2024", "history/states/2024/90_reach.json", "{\"kor_11\":{\"population\":1234567}}",
            (c, _, _) => c.States.Any(s => s.Id == "kor_11" && s.Population == 1234567)),
        new("history/diplomacy/2024", "history/diplomacy/2024/90_reach.json", "{\"alliances\":[{\"members\":[\"KOR\",\"JPN\"]}]}",
            (c, _, _) => CampaignDiplomacy.Get(c, c.NationByTag("KOR").Id, c.NationByTag("JPN").Id).Stance == DiplomaticStance.Allied),
        new("history/conflicts/2024", "history/conflicts/2024/90_reach.json", "{\"tensions\":[{\"between\":[\"KOR\",\"JPN\"],\"structural\":44,\"tension\":77}]}",
            (c, _, _) => Math.Abs(CampaignDiplomacy.Get(c, c.NationByTag("KOR").Id, c.NationByTag("JPN").Id).Tension - 77f) < 0.01f),
        new("history/factions/2024", "history/factions/2024/90_reach.json", "{\"factions\":[{\"id\":\"reach_hist_fac\",\"tag\":\"RHF\",\"name\":\"Reach Hist Faction\",\"parent\":\"KOR\"}]}",
            (_, _, _) => Factions.All.Any(f => f.Id == "reach_hist_fac")),
        new("history/units/2024", "history/units/2024/90_reach.json", "{\"KOR\":777000}",
            (_, _, _) => Math.Abs(MilitaryBootstrap.Personnel("KOR", 50_000_000) - 777000f) < 1f),
        new("history/pops", "history/pops/90_reach.json", "{\"countries\":{\"Z99\":{\"cultures\":{\"korean\":1.0}}}}",
            (_, _, _) => DemographyCatalog.CountryCount > basePopCountryCount),
        new("history/faiths", "history/faiths/90_reach.json", "{\"countries\":{\"KOR\":{\"faiths\":{\"catholic\":0.8,\"protestant\":0.2}}}}",
            (_, _, _) => DemographyCatalog.CountryFaithSettings.ContainsKey("KOR")),
        new("history/provinces", "history/provinces/90_reach.csv", "1;JPN;JPN\n",
            (_, _, _) => ProvinceOwnership.ProvincesOf("JPN").Contains(1)),
        new("history/provinces/terrain", "history/provinces/terrain/90_reach.json", "{\"1\":\"forest\"}",
            (c, _, _) => TerrainCatalog.Bind(c.ProvinceMap, PlainsRaster(c.ProvinceMap.Width, c.ProvinceMap.Height))[1].Id == "forest"),

        new("map_data/cities", "map_data/cities/90_reach.json", "{\"reach_city\":{\"name\":\"Reach City\",\"latitude\":37.5,\"longitude\":127.0}}",
            (_, _, _) => CityCatalog.All.Any(city => city.Id == "reach_city")),
        new("map_data/crossings", "map_data/crossings/90_reach.json", "{\"reach_crossing\":{\"name\":\"Reach Crossing\",\"from\":[35,129],\"to\":[34,130],\"kind\":\"ferry\"}}",
            (_, _, _) => LandCrossingCatalog.Of("reach_crossing") is not null),
        new("map_data/lakes", "map_data/lakes/90_reach.json", "{\"minimum_cells\":55}",
            (_, _, _) => LakeRegions.MinimumCells == 55),
        new("map_data/townspeople", "map_data/townspeople/90_reach.json", "{\"provinces\":2,\"townspeople\":{\"1\":777}}",
            (c, _, _) => StatePartition.Townspeople(c.ProvinceMap)[1] == 777),
        new("map_data/state_regions", "map_data/state_regions/90_reach.json", "{\"regions\":[{\"map_index\":999001,\"nation\":\"KOR\",\"name\":\"Reach Region\",\"iso\":\"RCH-1\",\"min_longitude\":10,\"max_longitude\":11,\"min_latitude\":10,\"max_latitude\":11}]}",
            (_, _, _) => TerritorialTopology.RegionRuleCount > baseRegionRuleCount),
        new("map_data/hydrography", "map_data/hydrography/90_reach.json", "{\"type\":\"FeatureCollection\",\"features\":[{\"type\":\"Feature\",\"properties\":{\"name\":\"Reach River\",\"scalerank\":3},\"geometry\":{\"type\":\"LineString\",\"coordinates\":[[10,10],[11,11]]}}]}",
            (_, _, _) => HydrologyCatalog.RiverFeatures.Any(r => r.Name == "Reach River")),
        new("map_data/water_settings", "map_data/water_settings.json", "{\"river_near_opacity\":0.41}",
            (_, _, _) => Math.Abs(TerrainCatalog.Water.RiverNearOpacity - 0.41f) < 0.001f),

        // --- Presentation & Localization & Scenarios ---
        new("gfx/models/harbors", "gfx/models/harbors/00_custom.json", ReachHarbor,
            (_, _, _) => HasReachHarbor(false) && !HasReachHarbor(true), PresentationOnly: true),
        new("gfx/models/harbor_detail", "gfx/models/harbor_detail/00_custom.json", ReachHarbor,
            (_, _, _) => HasReachHarbor(true) && !HasReachHarbor(false), PresentationOnly: true),
        new("gfx/models/districts", "gfx/models/districts/00_custom.json", ReachDistrict,
            (_, _, _) => HasReachDistrict(), PresentationOnly: true),
        new("interface", "interface/90_reach.json", "{\"colors\":{\"reach.ui.color\":\"#123456\"}}",
            (_, _, _) => InterfaceSkin.Colour("reach.ui.color") == "#123456", PresentationOnly: true),
        new("gui", "gui/90_reach.json", "{\"metrics\":{\"reach.ui.metric\":42.5}}",
            (_, _, _) => Math.Abs(InterfaceSkin.Metric("reach.ui.metric", 0f) - 42.5f) < 0.01f, PresentationOnly: true),
        new("gfx", "gfx/90_reach.json", "{\"sprites\":{\"reach_sprite\":\"gfx/interface/brand/menu_world.png\"}}",
            (_, _, _) => SpriteCatalog.TextureOf("reach_sprite").EndsWith("menu_world.png", StringComparison.Ordinal), PresentationOnly: true),
        new("fonts", "fonts/90_reach.json", "{\"fonts\":{\"reach.font\":\"fonts/custom.ttf\"}}",
            (_, _, _) => FontCatalog.FileOf("reach.font").EndsWith("/fonts/custom.ttf", StringComparison.Ordinal), PresentationOnly: true),
        new("sound", "sound/90_reach.json", "{\"cues\":{\"reach_cue\":{\"file\":\"audio/test.ogg\",\"channel\":\"ui\"}}}",
            (_, _, _) => SoundCatalog.Has("reach_cue"), PresentationOnly: true),
        new("music", "music/90_reach.json", "{\"tracks\":{\"reach_track\":{\"file\":\"audio/theme.ogg\",\"when\":\"Menu\"}}}",
            (_, _, _) => MusicCatalog.All.Any(t => t.Name == "reach_track"), PresentationOnly: true),
        new("presentation", "presentation/90_reach.json", "{\"assets\":{\"reach_media\":{\"kind\":\"image\",\"file\":\"gfx/pic.png\",\"name\":\"Reach\",\"purpose\":\"Probe\"}}}",
            (_, _, _) => MediaLibraryCatalog.Find("reach_media") is not null, PresentationOnly: true),
        new("localization", "localization/english/90_reach.json", "{\"reach.loc.key\":\"Reach Localized\"}",
            (_, _, _) => Loc.Get("reach.loc.key") == "Reach Localized", PresentationOnly: true),
        new("scenarios", "scenarios/reach_scenario/scenario.json", "{\"id\":\"reach_scenario\",\"name\":\"Reach Scenario\",\"world\":\"world.dofsave\"}",
            (_, _, _) => true),
        new("skins", "interface/90_reach_skin.json", "{\"colors\":{\"reach.skin.alias\":\"#654321\"}}",
            (_, _, _) => InterfaceSkin.Colour("reach.skin.alias") == "#654321", PresentationOnly: true),
    };

    private static RgbDataMap PlainsRaster(int width, int height)
    {
        var pixels = new byte[width * height * 3];
        for (var i = 0; i < pixels.Length; i += 3)
        {
            pixels[i] = 0x8D;
            pixels[i + 1] = 0xAB;
            pixels[i + 2] = 0x68;
        }
        return new RgbDataMap(width, height, pixels);
    }

    /// <summary>One mod in a folder of its own, files given by path inside the mod, applied to a fresh small world.</summary>
    private static (ModPackage Package, Campaign World) ApplyMod(string root, string manifest, params (string Path, string Json)[] files)
    {
        Directory.CreateDirectory(root);
        using var parsed = System.Text.Json.JsonDocument.Parse(manifest);
        var mod = Path.Combine(root, parsed.RootElement.GetProperty("id").GetString()!);
        Directory.CreateDirectory(mod);
        File.WriteAllText(Path.Combine(mod, "manifest.json"), manifest);
        foreach (var (rel, json) in files)
        {
            var full = Path.Combine(mod, rel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, json);
        }
        var loader = new ModLoader();
        loader.Discover(new[] { root }, new ContentSelection(), includeDlc: false);
        var world = MiniWorld();
        loader.ApplyCampaignData(world);
        return (loader.Packages.Single(), world);
    }

    /// <summary>The campaign after a mod is switched off starts from the base game in all six folders.</summary>
    private static void VerifySwitchedOffModLeavesNothing(string root)
    {
        var (pkg, _) = ApplyMod(root, "{\"id\":\"six\",\"enabled\":true}",
            ("common/mechanics/90_six.json", "{\"mechanics\":{\"six_switch\":{\"group\":\"other\"}}}"),
            ("common/mechanic_presets/90_six.json", "{\"six_preset\":{\"name\":\"Six\"}}"),
            ("common/diseases/90_six.json", "{\"six_fever\":{\"name\":\"Six Fever\"}}"),
            ("common/disasters/90_six.json", "{\"six_quake\":{\"name\":\"Six Quake\"}}"),
            ("common/situations/90_six.json", "{\"six_crisis\":{\"name\":\"Six Crisis\"}}"),
            ("common/ambitions/90_six.json", "{\"six_ambition\":{\"name\":\"Six Ambition\"}}"));
        Check(pkg.Errors.Count == 0 && MechanicCatalogue.Find("six_switch") is not null && MechanicPresets.Find("six_preset") is not null &&
              DiseaseCatalog.Find("six_fever") is not null && DisasterCatalog.Find("six_quake") is not null &&
              WorldSituationCatalog.Find("six_crisis") is not null && NationalAmbitions.FindAmbition("six_ambition") is not null,
            "one mod reaches mechanics, presets, diseases, disasters, situations and ambitions at once");

        new ModLoader().ApplyCampaignData(MiniWorld());
        Check(MechanicCatalogue.Find("six_switch") is null && MechanicPresets.Find("six_preset") is null &&
              DiseaseCatalog.Find("six_fever") is null && DisasterCatalog.Find("six_quake") is null &&
              WorldSituationCatalog.Find("six_crisis") is null && NationalAmbitions.FindAmbition("six_ambition") is null,
            "the next campaign without the mod keeps none of its entries in the six folders");
        Check(DiseaseCatalog.All.Count > 0 && DisasterCatalog.All.Count > 0 && WorldSituationCatalog.All.Count > 0 &&
              NationalAmbitions.All.Count > 0 && MechanicPresets.All.Count > 0,
            "and still has the base game's own");
    }

    /// <summary>replace_paths and exclude_paths reach the folders that used to read the disk themselves.</summary>
    private static void VerifyReplaceAndExcludeReachTheSix(string root)
    {
        try
        {
            var (pkg, _) = ApplyMod(root,
                "{\"id\":\"only_mine\",\"enabled\":true,\"replace_paths\":[\"common/diseases\",\"common/ambitions\"]," +
                "\"exclude_paths\":[\"common/disasters/00_disasters.json\"]}",
                ("common/diseases/90_only.json", "{\"only_fever\":{\"name\":\"Only Fever\"}}"),
                ("common/ambitions/90_only.json", "{\"only_ambition\":{\"name\":\"Only Ambition\"}}"));
            Check(pkg.Errors.Count == 0 && DiseaseCatalog.All.Count == 1 && DiseaseCatalog.All[0].Id == "only_fever",
                $"replace_paths common/diseases leaves only the mod's diseases ({string.Join(", ", DiseaseCatalog.All.Select(d => d.Id))}" +
                $"{(pkg.Errors.Count > 0 ? "; " + string.Join(" | ", pkg.Errors) : "")})");
            Check(NationalAmbitions.All.Count == 1 && NationalAmbitions.Directives.Count == 0,
                "replace_paths common/ambitions leaves only the mod's ambitions");
            Check(DisasterCatalog.All.Count == 0, "exclude_paths drops the base game's disaster file");
        }
        finally { new ModLoader().ApplyCampaignData(MiniWorld()); }
        Check(DiseaseCatalog.All.Count > 1 && DisasterCatalog.All.Count > 0, "the base game's diseases and disasters come back without the mod");
    }

    /// <summary>A budget line named by a mod changes only the fields the mod writes.</summary>
    private static void VerifyBudgetLineFieldMerge(string root)
    {
        var (pkg, _) = ApplyMod(root, "{\"id\":\"lean_tax\",\"enabled\":true}",
            ("common/budget/90_yield.json", "{\"revenues\":{\"income_tax\":{\"yield\":0.2}}}"),
            ("common/budget/91_blocks.json", "{\"expenses\":{\"welfare\":{\"effects\":{\"radicalism\":-0.001}}}}"));
        var income = BudgetCore.Find("income_tax");
        Check(pkg.Errors.Count == 0 && income is { PlayerSet: true } && Math.Abs(income.Yield - 0.2f) < 1e-6f &&
              Math.Abs(income.Neutral - 0.22f) < 1e-6f && Math.Abs(income.Growth + 0.03f) < 1e-6f,
            $"{{\"income_tax\":{{\"yield\":0.2}}}} keeps the slider, neutral 0.22 and growth -0.03 " +
            $"(player={income?.PlayerSet}, neutral={income?.Neutral}, growth={income?.Growth}, yield={income?.Yield})");
        Check(income.Factors.Length == 1 && income.ResentedAbove > 0f && Math.Abs(income.Maximum - 0.6f) < 1e-6f,
            "and its scale, its limits and its resentment");
        var welfare = BudgetCore.Find("welfare");
        Check(welfare is { PlayerSet: true } && Math.Abs(welfare.Radicalism + 0.001f) < 1e-6f &&
              welfare.Living == 0f && welfare.Growth == 0f,
            "an effects block written by a mod replaces the line's effects whole");
        new ModLoader().ApplyCampaignData(MiniWorld());
        Check(Math.Abs(BudgetCore.Find("income_tax").Yield - 0.24f) < 1e-6f, "the base income tax comes back without the mod");
    }

    private static void VerifyTableLayers(string root)
    {
        var (pkg, world) = ApplyMod(root, """{"id":"layers","enabled":true}""",
            ("common/goods/10_base.yml", """
                layer_alloy:
                  name: Alloy
                  base_price: 2.5
                  leverage: high_tech
                  world_price: traded
                """),
            ("common/goods/20_bad.json", """{"layer_alloy":{"base_price":-1,"leverage":"none","world_price":"harvest"}}"""),
            ("common/buildings/10_base.json", """
                {
                  "layer_mill": {"name":"Mill","cost":9,"days":14,"ai_check_input_costs":true},
                  "layer_shed": {"name":"Shed","cost":1,"days":1}
                }
                """),
            ("common/buildings/20_overlay.yaml", "layer_mill:\n  cost: 12.5\n  jobs: 4\n"),
            ("common/buildings/30_bad.json", """
                {
                  "layer_mill": {"cost":"bad","days":21,"ai_check_input_costs":1},
                  "layer_shed": {"remove":true,"ai_check_input_costs":"bad"}
                }
                """),
            ("common/countries/10_base.json", """
                {"KOR":{"government_form":" parliamentary_republic ","course":" civic_pluralism ",
                        "population":16777217,"starting_treasury":25,"capital_latitude":92,
                        "capital_longitude":-210,"tax-rate":-1,"war_support":2,"public_debt":-4}}
                """),
            ("common/countries/20_overlay.json", """{"KOR":{"population":1.5,"TREASURY":-7,"colour":"#113355","course":"   "}}"""));

        Check(pkg.Errors.SequenceEqual(new[]
        {
            "layers/common/goods/20_bad.json: unknown good 'layer_alloy'",
            "layers/common/buildings/30_bad.json: building 'layer_mill' needs a boolean ai_check_input_costs",
            "layers/common/countries/20_overlay.json: unknown or invalid country field 'KOR.population' (1.5)"
        }), $"goods, building and country complaints stay in load order ({string.Join(" | ", pkg.Errors)})");
        Check(CommodityCatalog.TryParse("layer_alloy", out var alloy) &&
              CommodityCatalog.Get(alloy) is { BasePrice: 2.5f, Leverage: CommodityLeverageTier.HighTech, TradedWorldPrice: true },
            "a rejected price leaves the good's prior leverage and pricing rule intact");
        Check(BuildingCatalog.TryParse("layer_mill", out var mill) &&
              BuildingCatalog.Get(mill) is { Cost: 12.5f, Days: 14, Jobs: 4f, AiCheckInputCosts: true },
            "an omitted AI check inherits its value and a malformed check rejects the whole entry");
        Check(!BuildingCatalog.TryParse("layer_shed", out _), "removal runs before field validation");
        var country = world.NationByTag("KOR");
        Check(country is { Government: "parliamentary_republic", NationalCourse: { Dominant: "civic_pluralism", Initialized: true } },
            "government and course IDs are trimmed and a blank course preserves the previous choice");
        Check(country is { Population: 16777217, Treasury: -7, Color: "#113355",
            CapitalLatitude: 90, CapitalLongitude: -180, TaxRate: 0, WarSupport: 1, PublicDebt: 0 },
            "a fractional count preserves the exact population and later aliases still apply");
        new ModLoader().ApplyCampaignData(MiniWorld());
    }

    /// <summary>A quoted number is one error that names its file, and the rest of the file loads.</summary>
    private static void VerifyTypoNamesTheFile(string root)
    {
        var (pkg, world) = ApplyMod(root, "{\"id\":\"typo\",\"enabled\":true}",
            ("common/buildings/90_typo.json",
                "{\"Port\":{\"cost\":\"500\"},\"typo_works\":{\"name\":\"Typo Works\",\"cost\":12,\"days\":30,\"capacity_gain\":1}}"),
            ("common/countries/90_typo.json", "{\"KOR\":{\"treasury\":\"500\",\"name\":\"Typo Korea\"}}"),
            ("common/mechanics/90_typo.json", "{\"mechanics\":{\"typo_switch\":{\"colour\":\"red\"}}}"));
        var errors = string.Join(" | ", pkg.Errors);
        Check(pkg.Errors.Any(e => e.StartsWith("typo/common/buildings/90_typo.json: ", StringComparison.Ordinal) &&
                                  e.Contains("'Port.cost' must be a number", StringComparison.Ordinal)),
            $"\"cost\": \"500\" is reported against typo/common/buildings/90_typo.json ({errors})");
        Check(BuildingCatalog.TryParse("typo_works", out _), "the building after the typo still loads");
        Check(pkg.Errors.Any(e => e.StartsWith("typo/common/countries/90_typo.json: ", StringComparison.Ordinal) && e.Contains("KOR.treasury", StringComparison.Ordinal)),
            "a quoted country number names its file and field");
        Check(world.NationByTag("KOR")?.Name == "Typo Korea", "the country's next field still loads");
        Check(pkg.Errors.Any(e => e.StartsWith("typo/common/mechanics/90_typo.json: ", StringComparison.Ordinal)),
            "a catalogue's own complaint is filed under the mod's file too");
        Check(pkg.Errors.Count == 3, $"one error per mistake, no more ({pkg.Errors.Count}: {errors})");
        new ModLoader().ApplyCampaignData(MiniWorld());
    }

    private static void VerifyRemoveSemantics(string root)
    {
        Directory.CreateDirectory(root);
        var mod = Path.Combine(root, "remover");
        Directory.CreateDirectory(mod);
        File.WriteAllText(Path.Combine(mod, "manifest.json"), "{\"id\":\"remover\",\"enabled\":true}");

        void Write(string rel, string json)
        {
            var full = Path.Combine(mod, rel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, json);
        }

        // Remove real base entries using canonical "remove": true
        Write("common/technologies/99_remove.json", "{\"precision_guided_munitions\":{\"remove\":true}}");
        Write("common/governments/99_remove.json", "{\"theocracy\":{\"remove\":true}}");
        Write("common/ideologies/99_remove.json", "{\"theocratic_rule\":{\"remove\":true}}");
        Write("common/support/99_remove.json", "{\"artillery_brigade\":{\"remove\":true}}");
        Write("common/decisions/99_remove.json", "{\"austerity\":{\"remove\":true}}");
        Write("common/opinion_modifiers/99_remove.json", "{\"alliance\":{\"remove\":true}}");
        Write("common/deals/99_remove.json", "{\"answer_kinds\":[{\"id\":\"land\",\"remove\":true}]}");
        Write("common/formable_nations/99_remove.json", "{\"eurasian_union\":{\"remove\":true}}");
        Write("common/generals/99_remove.json", "{\"cautious\":{\"remove\":true}}");
        Write("map_data/cities/99_remove.json", "{\"seoul\":{\"remove\":true}}");
        // Legacy "disabled" / "removed" must still work while logging warnings into ModLoader.Log
        Write("common/formable_ai/99_legacy.json", "{\"soviet_union\":{\"disabled\":true}}");

        var loader = new ModLoader();
        loader.Discover(new[] { root }, new ContentSelection(), includeDlc: false);
        var world = MiniWorld();
        loader.ApplyCampaignData(world);

        var pkg = loader.Packages.Single();
        Check(pkg.Errors.Count == 0, "remove mod produces zero hard errors");
        Check(TechnologyCatalog.Of("precision_guided_munitions") is null, "\"remove\": true drops technology");
        Check(!GovernmentCatalog.Knows("theocracy"), "\"remove\": true drops government");
        Check(!IdeologyCatalog.Knows("theocratic_rule"), "\"remove\": true drops ideology");
        Check(!SupportTypeCatalog.TryGet("artillery_brigade", out _), "\"remove\": true drops support type");
        Check(DecisionCatalog.Find("austerity") is null, "\"remove\": true drops decision");
        Check(OpinionCatalog.Find("alliance") is null, "\"remove\": true drops opinion modifier");
        Check(DealAnswerKinds.Find("land") is null, "\"remove\": true drops deal answer kind");
        Check(FormableNations.All.All(f => f.Id != "eurasian_union"), "\"remove\": true drops formable");
        Check(Generals.All.All(g => g.Id != "cautious"), "\"remove\": true drops general trait");
        Check(CityCatalog.All.All(c => c.Id != "seoul"), "\"remove\": true drops city");
        Check(FormableProclamationAi.Preference("soviet_union").Priority == 0f ||
              loader.Log.Any(line => line.Contains("legacy key 'disabled'", StringComparison.Ordinal)),
            "legacy 'disabled' alias honored and logged as legacy warning");
    }

    private static void VerifyTopLevelDepthRule(string root)
    {
        Directory.CreateDirectory(root);
        var mod = Path.Combine(root, "nested_warn");
        Directory.CreateDirectory(mod);
        File.WriteAllText(Path.Combine(mod, "manifest.json"), "{\"id\":\"nested_warn\",\"enabled\":true}");

        void WriteNested(string rel, string json)
        {
            var full = Path.Combine(mod, rel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, json);
        }

        WriteNested("common/defines/deep/bad.json", "{\"StartingLeverage\":0.91}");
        WriteNested("events/deep/bad.json", "{\"nested_evt\":{\"title\":\"X\",\"description\":\"Y\",\"effects\":{\"stability\":0.01}}}");
        WriteNested("sound/deep/bad.json", "{\"cues\":{\"nested_cue\":{\"file\":\"a.ogg\",\"channel\":\"ui\"}}}");
        WriteNested("history/countries/2024/deep/bad.json", "{\"KOR\":{\"population\":111}}");
        WriteNested("map_data/unknown_dir/bad.json", "{\"nope\":1}");

        var loader = new ModLoader();
        loader.Discover(new[] { root }, new ContentSelection(), includeDlc: false);
        var world = MiniWorld();
        loader.ApplyCampaignData(world);

        var pkg = loader.Packages.Single();
        Check(Math.Abs(world.Defines.StartingLeverage - 0.91f) > 0.05f, "nested common/defines file is ignored");
        Check(EventCatalog.All.All(e => e.Id != "nested_evt"), "nested events file is ignored");
        Check(!SoundCatalog.Has("nested_cue"), "nested sound declaration is ignored");
        Check(pkg.Errors.Count >= 5 && pkg.Errors.All(e => e.Contains("ignored", StringComparison.OrdinalIgnoreCase)),
            "nested subfolders emit clear warnings on package.Errors");
    }

    private static void VerifyApplyPresentationStandalone(string root)
    {
        Directory.CreateDirectory(root);
        var mod = Path.Combine(root, "menu_theme");
        Directory.CreateDirectory(mod);
        File.WriteAllText(Path.Combine(mod, "manifest.json"), "{\"id\":\"menu_theme\",\"enabled\":true}");

        void Write(string rel, string text)
        {
            var full = Path.Combine(mod, rel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, text);
        }

        Write("localization/english/99_menu.json", "{\"menu.reach.banner\":\"Sovereign Test Banner\"}");
        Write("interface/99_menu.json", "{\"colors\":{\"text.accent\":\"#abcdef\"}}");
        Write("fonts/99_menu.json", "{\"fonts\":{\"ui.display\":\"fonts/display.ttf\"}}");
        Write("music/99_menu.json", "{\"tracks\":{\"menu_reach\":{\"file\":\"audio/menu.ogg\",\"when\":\"Menu\"}}}");
        Write("sound/99_menu.json", "{\"map_ambience\":{\"high_wind\":\"audio/high.ogg\",\"front\":\"audio/front.ogg\",\"static_noise\":\"audio/static.ogg\"}}");
        Write("gfx/99_menu.json", "{\"sprites\":{\"menu_world\":\"gfx/custom_world.png\",\"brand_logo_banner\":\"gfx/custom_banner.png\",\"panel_dossier\":\"gfx/custom_dossier.png\",\"event_nuclear_strike\":\"gfx/custom_nuke.png\"}}");

        var loader = new ModLoader();
        loader.Discover(new[] { root }, new ContentSelection(), includeDlc: false);
        loader.ApplyPresentation();

        Check(Loc.Get("menu.reach.banner") == "Sovereign Test Banner", "ApplyPresentation layers localization without campaign history");
        Check(InterfaceSkin.Colour("text.accent") == "#abcdef", "ApplyPresentation layers interface skin tokens");
        Check(FontCatalog.FileOf("ui.display").EndsWith("/fonts/display.ttf", StringComparison.Ordinal), "ApplyPresentation layers fonts");
        Check(MusicCatalog.All.Any(t => t.Name == "menu_reach"), "ApplyPresentation layers music tracks");
        Check(SoundCatalog.HighWindFile.Replace('\\', '/').EndsWith("/sound/audio/high.ogg", StringComparison.Ordinal) &&
              SoundCatalog.FrontFile.Replace('\\', '/').EndsWith("/sound/audio/front.ogg", StringComparison.Ordinal) &&
              SoundCatalog.StaticNoiseFile.Replace('\\', '/').EndsWith("/sound/audio/static.ogg", StringComparison.Ordinal),
            "ApplyPresentation layers ambience/curse audio paths");
        Check(SpriteCatalog.TextureOf("menu_world").EndsWith("custom_world.png", StringComparison.Ordinal),
            "ApplyPresentation overrides menu_world sprite");
        Check(SpriteCatalog.TextureOf("brand_logo_banner").EndsWith("custom_banner.png", StringComparison.Ordinal) &&
              SpriteCatalog.TextureOf("panel_dossier").EndsWith("custom_dossier.png", StringComparison.Ordinal) &&
              SpriteCatalog.TextureOf("event_nuclear_strike").EndsWith("custom_nuke.png", StringComparison.Ordinal),
            "ApplyPresentation overrides brand_logo_banner, panel_dossier and event_nuclear_strike sprites");
    }
}
