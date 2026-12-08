using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DealOrForce.Modding;
using DealOrForce.Simulation;

/// <summary>
/// Steps E3 and E4 of docs/ERAS_AND_CHARACTERS_DESIGN_RU.md (3.2, 11): the scenario's patch over the
/// defines, the add-ons as a list, and the order of the six layers the defines are made in.
///   - the add-ons' <c>common/defines</c> lay in the order the manifest lists them, the manifest's own
///     <c>defines</c> after them, and all of it over what the mods wrote;
///   - the era layer (4) beats the patch (3), a pin (6) beats the era, and a save holds layers 1 to 3
///     only: the era's and the pins' values are not in it, and the era's are worked out again on load;
///   - an add-on world and 2024 in one process: 2024 is the reference of E0 after it.
/// </summary>
public static class DefinesLayersTests
{
    private static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("defines layers: " + label);
        Console.WriteLine("PASS defines layers: " + label);
    }

    [TestSuite("--defines-layers-only", Order = 3130, IncludeInDefaultRun = true,
        Description = "E3-E4: scenario defines patch, add-ons as a list, the six layers' order, the era layer not saved and recomputed on load, an add-on world and 2024 in one process give the 2024 reference")]
    public static void Run()
    {
        var root = Path.Combine(Path.GetTempPath(), "dof-defines-layers-" + Guid.NewGuid().ToString("N"));
        try
        {
            LayerOrder();
            var manifest = WritePackage(root);
            AddOnsAsAList(manifest);
            LayersOverASave();
            AddOnWorldAndTwentyTwentyFour(manifest);
        }
        finally
        {
            DefinesLayers.EraSource = null;
            ScenarioHistory.UseBase();
            ModOverlayPolicy.SetScenarioLayer(null);
            ModOverlayPolicy.Reset();
            ProvinceOwnership.ResetCatalog();
            new ModLoader().ApplyCampaignData(Campaign.CreateBootstrap(20261207));
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    private static void LayerOrder()
    {
        Check(DefinesLayers.Order.SequenceEqual(new[]
            {
                DefinesLayer.Base, DefinesLayer.Mods, DefinesLayer.ScenarioPatch,
                DefinesLayer.Era, DefinesLayer.FeatureBound, DefinesLayer.Pinned
            }) && Enum.GetValues<DefinesLayer>().Select(l => (int)l).SequenceEqual(new[] { 1, 2, 3, 4, 5, 6 }),
            "the six layers stand base, mods, scenario patch, era, feature-bound, pinned");
    }

    /// <summary>A package with two add-ons and a scenario that lists them, then its own folder (which does not exist).</summary>
    private static string WritePackage(string root)
    {
        void Put(string relative, string text)
        {
            var path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }
        Put("scenarios/_eras/addon_a/common/defines/10_a.json", "{ \"AiCalmCadenceDays\": 5, \"OrderSettleDays\": 11 // an add-on\n }");
        Put("scenarios/_eras/addon_a/common/defines/20_a2.json", "{ \"ArmyVisionDepth\": 2 }");
        Put("scenarios/_eras/addon_b/common/defines/10_b.json", "{ \"OrderSettleDays\": 12, \"BorderVisionDepth\": 4 }");
        Put("scenarios/addon_world/scenario.json", """
        {
          "id": "addon_world", "name": "Add-on world", "history": "2024", "player_country": "SRB", "listed": false,
          "content": ["../_eras/addon_a/", "../_eras/addon_b/", "content/"],
          "defines": { "BorderVisionDepth": 6 }
        }
        """);
        return Path.Combine(root, "scenarios", "addon_world", "scenario.json");
    }

    private static void AddOnsAsAList(string manifestFile)
    {
        ScenarioManifestLoader.TryParseFile(manifestFile, out var manifest, out var parseErrors);
        Check(manifest is not null && manifest.Content.Count == 3, "the manifest lists three content folders: " + string.Join("; ", parseErrors ?? new()));
        var world = ScenarioWorld.From(manifest!, manifestFile);
        var missing = new List<string>();
        Check(world.ContentFolders(missing).Count == 2 && missing.Count == 1 && missing[0] == "content/",
            "two add-ons are found, the scenario's own folder that is not there is named, not fatal");

        var errors = new List<string>();
        var patches = world.DefinesPatches(errors);
        Check(errors.Count == 0 && patches.Count == 4, $"four patches: two files of the first add-on, one of the second, the manifest's ({patches.Count}, {string.Join("; ", errors)})");
        Check(patches[0].Contains("AiCalmCadenceDays", StringComparison.Ordinal) && patches[1].Contains("ArmyVisionDepth", StringComparison.Ordinal) &&
              patches[2].Contains("\"OrderSettleDays\"", StringComparison.Ordinal) && patches[3].Contains("BorderVisionDepth", StringComparison.Ordinal),
            "they stand in the manifest's list order, files by name inside a folder, the manifest's own last");

        var campaign = new Campaign(1);
        var baseSettle = campaign.Defines.OrderSettleDays;
        var baseAi = campaign.Defines.AiCalmCadenceDays;
        DefinesLayers.SetScenarioPatches(campaign, patches, errors);
        var d = campaign.Defines;
        Check(d.AiCalmCadenceDays == 5 && d.ArmyVisionDepth == 2 && d.OrderSettleDays == 12 && d.BorderVisionDepth == 6,
            $"the later add-on beats the earlier, the manifest beats both ({d.AiCalmCadenceDays}, {d.ArmyVisionDepth}, {d.OrderSettleDays}, {d.BorderVisionDepth})");
        Check(baseSettle != 12 && baseAi != 5, "and the patch is a change over the game's own values");

        // A mod's defines are read after the scenario was made: the scenario's patch stands above them.
        d.OrderSettleDays = 99;
        d.BorderVisionDepth = 77;
        d.ArmyVisionDepth = 8;
        DefinesLayers.AfterMods(campaign);
        Check(d.OrderSettleDays == 12 && d.BorderVisionDepth == 6 && d.ArmyVisionDepth == 2,
            "after the mods the scenario's patch is laid again over them (layer 3 over layer 2)");

        var bad = new List<string>();
        DefinesLayers.SetScenarioPatches(new Campaign(1), new[] { "{ \"NoSuchDefine\": 1, \"OrderSettleDays\": \"many\" }" }, bad);
        Check(bad.Count == 2, "a name the game has not, and a value of the wrong kind, are reported");
    }

    private static void LayersOverASave()
    {
        var c = ExclaveSupplyTests.Rack();
        c.ScenarioId = "defines_layers_fixture";
        var d = c.Defines;
        var baseAi = d.AiCalmCadenceDays;
        var baseBorder = d.BorderVisionDepth;
        DefinesLayers.SetScenarioPatches(c, new[] { "{ \"OrderSettleDays\": 13 }" }, null);
        DefinesLayers.EraSource = _ => new Dictionary<string, object>
        {
            ["OrderSettleDays"] = 20, ["AiCalmCadenceDays"] = 9, ["BorderVisionDepth"] = 6
        };
        DefinesLayers.RecomputeEra(c);
        Check(d.OrderSettleDays == 20 && d.AiCalmCadenceDays == 9 && d.BorderVisionDepth == 6, "the era layer stands above the scenario's patch");
        Check(DefinesLayers.Pin(c, "BorderVisionDepth", "2") && d.BorderVisionDepth == 2 && !DefinesLayers.Pin(c, "NoSuchDefine", 1),
            "a pin stands above the era, and a name the game has not cannot be pinned");
        DefinesLayers.RecomputeEra(c);
        Check(d.BorderVisionDepth == 2 && d.OrderSettleDays == 20, "the era layer, worked out again, does not touch a pinned name");

        var saved = DefinesLayers.ForSave(c);
        Check(!ReferenceEquals(saved, d) && saved.OrderSettleDays == 13 && saved.AiCalmCadenceDays == baseAi && saved.BorderVisionDepth == baseBorder,
            "what a save holds is layers 1 to 3: the patch is in it, the era's and the pin's values are not");
        Check(d.OrderSettleDays == 20 && d.BorderVisionDepth == 2, "and taking it did not touch the running defines");

        // The era layer is worked out again when it changes: what it stops naming goes back to what was under it.
        DefinesLayers.EraSource = _ => new Dictionary<string, object> { ["AiCalmCadenceDays"] = 9 };
        DefinesLayers.RecomputeEra(c);
        Check(d.OrderSettleDays == 13 && d.AiCalmCadenceDays == 9 && d.BorderVisionDepth == 2, "a value the era stops naming goes back to the patch's");

        // A mechanic that is off beats the era (layer 5 over layer 4).
        var bound = ExclaveSupplyTests.Rack();
        var boolDefine = typeof(Defines).GetProperties().First(p => p.PropertyType == typeof(bool) && p.CanWrite && (bool)p.GetValue(bound.Defines)!).Name;
        bound.Defines.FeatureDefines["defines_layers_probe"] = boolDefine;
        bound.FeatureOverrides["defines_layers_probe"] = false;
        DefinesLayers.EraSource = _ => new Dictionary<string, object> { [boolDefine] = true };
        DefinesLayers.RecomputeEra(bound);
        Check(!(bool)typeof(Defines).GetProperty(boolDefine)!.GetValue(bound.Defines)!, $"a mechanic switched off keeps its define off against an era that names it on ({boolDefine})");

        // A save and a load: the patch comes back, the era's values come back from the era, the pin does not.
        var folder = Path.Combine(Path.GetTempPath(), "dof-defines-save-" + Guid.NewGuid().ToString("N"));
        try
        {
            DefinesLayers.EraSource = _ => new Dictionary<string, object> { ["AiCalmCadenceDays"] = 9, ["OrderSettleDays"] = 20 };
            DefinesLayers.RecomputeEra(c);
            SaveSystem.Save(folder, "layers", c, "");
            DefinesLayers.EraSource = null;
            var plain = SaveSystem.Load(folder, "layers", "", c.ProvinceMap.ProvinceCount).Campaign;
            Check(plain.Defines.OrderSettleDays == 13 && plain.Defines.AiCalmCadenceDays == baseAi && plain.Defines.BorderVisionDepth == baseBorder,
                "loaded with no era, the game holds the patch only: nothing of the era or the pin was saved");
            DefinesLayers.EraSource = _ => new Dictionary<string, object> { ["AiCalmCadenceDays"] = 9, ["OrderSettleDays"] = 20 };
            var again = SaveSystem.Load(folder, "layers", "", c.ProvinceMap.ProvinceCount).Campaign;
            Check(again.Defines.OrderSettleDays == 20 && again.Defines.AiCalmCadenceDays == 9 && again.Defines.BorderVisionDepth == baseBorder,
                "loaded with the era's state, the era layer is worked out again and the pin is gone");
            Check(DefinesLayers.ForSave(again).OrderSettleDays == 13, "and a second save of it holds the patch again");
        }
        finally
        {
            DefinesLayers.EraSource = null;
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }

    /// <summary>The design's check of E4: a world with add-ons and 2024 in one process; 2024 is the reference of E0.</summary>
    private static void AddOnWorldAndTwentyTwentyFour(string manifestFile)
    {
        var expected = Scenario2024GoldenTests.Expected.First(e => e.Seed == 42);
        var before = Campaign.CreateBootstrap(42);
        var beforeHash = CampaignFingerprint.Of(before);
        Check(before.DefinesLayerState is null, "2024 has no layers over its defines");

        var world = ScenarioCatalog.CreateBaseCampaign(42, manifestFile);
        var d = world.Defines;
        Check(world.OwnWorld && world.ScenarioId == "addon_world" && d.AiCalmCadenceDays == 5 && d.OrderSettleDays == 12 && d.BorderVisionDepth == 6 && d.ArmyVisionDepth == 2,
            "the add-on world is built with its add-ons' and its manifest's defines");
        Check(world.DefinesLayerState is not null && ScenarioCatalog.LastWorldErrors.All(e => !e.StartsWith("defines", StringComparison.Ordinal)), "and its patch is kept for the mods to be laid under");

        ScenarioHistory.UseBase();
        Check(CampaignFingerprint.Of(Campaign.CreateBootstrap(42)) == beforeHash, "a 2024 bootstrap built after it is the one built before it");
        var after = Scenario2024GoldenTests.MappedBootstrap(42);
        var day0 = CampaignFingerprint.Of(after);
        Check(day0 == expected.Day0 && after.DefinesLayerState is null && after.Defines.OrderSettleDays != 12 && after.Defines.AiCalmCadenceDays != 5,
            $"2024 built after it in the same process keeps its own defines and is the day-0 reference ({day0})");
        after.IsPaused = false;
        for (var day = 1; day <= 30; day++)
        {
            after.TickDay();
            if (after.SimulationFault.Length > 0) throw new Exception($"defines layers: 2024 day {day} simulation fault: {after.SimulationFault}");
        }
        var day30 = CampaignFingerprint.Of(after);
        Check(day30 == expected.Day30, $"and after thirty days it is the day-30 reference ({day30})");
    }
}
