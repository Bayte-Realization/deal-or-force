using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DealOrForce;
using DealOrForce.Simulation;

/// <summary>
/// The ready sets of graphics settings: that every value in them is one the game has, that the two
/// kinds never touch each other's settings, that a set which is chosen is the set that reads as
/// chosen, and that both languages name all of them.
/// </summary>
public static class GraphicsPresetsTests
{
    private static void Check(bool value, string message)
    {
        if (!value) throw new Exception("graphics presets: " + message);
        Console.WriteLine("PASS graphics presets: " + message);
    }

    [TestSuite("--graphics-presets-only", Order = 2756, IncludeInDefaultRun = true,
        Description = "Ready sets of graphics settings for every device and taste")]
    public static void Run()
    {
        var folder = Path.Combine(Path.GetTempPath(), "dof-graphics-presets-" + Guid.NewGuid().ToString("N"));
        var campaign = SettingsCatalog.CurrentCampaign;
        var touch = SettingsCatalog.TouchDevice;
        try
        {
            SettingsCatalog.CurrentCampaign = null;
            PlayerSettings.UseDirectory(folder);
            var errors = new List<string>();
            SettingsCatalog.ResetCatalog(errors);
            GraphicsPresets.ResetCatalog(errors);
            Check(errors.Count == 0, "the sets are read without a complaint" + (errors.Count > 0 ? ": " + errors[0] : ""));
            TheSetsAreWellMade();
            AChosenSetReadsAsChosen();
            TheSuggestionFollowsTheMachine();
            AFirstStartTakesThePhonesSetOnce();
            BothLanguagesNameThem();
        }
        finally
        {
            SettingsCatalog.CurrentCampaign = campaign;
            SettingsCatalog.TouchDevice = touch;
            PlayerSettings.UseDirectory(Path.Combine(Path.GetTempPath(), "dof-tests-default"));
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }

    private static void TheSetsAreWellMade()
    {
        // Each set heads the section whose settings it mostly writes (0.9.4): the machine's in Graphics,
        // the look in Map style.
        foreach (var (setting, section) in new[] { (GraphicsPresets.DeviceSetting, "video"), (GraphicsPresets.LookSetting, "map_style") })
            Check(SettingsCatalog.Of(setting) is { Kind: SettingKind.Choice, Campaign: false } definition && definition.Category == section,
                $"'{setting}' is a choice in the '{section}' section");
        var all = GraphicsPresets.All;
        Check(all.Count(p => p.Setting == GraphicsPresets.DeviceSetting && p.Touch == false) >= 8 &&
              all.Count(p => p.Setting == GraphicsPresets.DeviceSetting && p.Touch == true) >= 6 &&
              all.Count(p => p.Setting == GraphicsPresets.LookSetting) >= 10,
            $"there is a set for many machines and many tastes ({all.Count} in all)");
        foreach (var preset in all)
        {
            Check(preset.Name.Length > 0 && preset.Description.Length > 0 && GraphicsPresets.IsPresetSetting(preset.Setting), $"'{preset.Id}' has a name, a description and a place");
            foreach (var (id, value) in preset.Values)
            {
                var definition = SettingsCatalog.Of(id);
                var good = definition is not null && definition.Kind switch
                {
                    SettingKind.Toggle => value is "true" or "false",
                    SettingKind.Slider => float.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number) &&
                                          number >= definition.Minimum && number <= definition.Maximum,
                    _ => definition.Values.Contains(value)
                };
                if (!good) Check(false, $"'{preset.Id}' sets {id} to '{value}', which is not a value it has");
            }
        }
        Check(true, "every value of every set is one the game has");

        // The same settings in every set of a kind: else a set would leave behind what another wrote.
        foreach (var group in all.GroupBy(p => (p.Setting, p.Touch)))
        {
            var first = group.First().Values.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray();
            foreach (var preset in group)
                Check(preset.Values.Keys.OrderBy(k => k, StringComparer.Ordinal).SequenceEqual(first), $"'{preset.Id}' names every setting of its kind");
            Check(group.Select(p => string.Join("|", first.Select(k => p.Values[k]))).Distinct().Count() == group.Count(),
                $"no two sets of one kind are the same ({group.Key.Setting}, touch {group.Key.Touch?.ToString() ?? "any"})");
        }
        var device = all.Where(p => p.Setting == GraphicsPresets.DeviceSetting).SelectMany(p => p.Values.Keys).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Check(!all.Where(p => p.Setting == GraphicsPresets.LookSetting).SelectMany(p => p.Values.Keys).Any(device.Contains),
            "a look never touches what a machine is asked to draw, nor the other way round");
        Check(all.Where(p => p.Touch == false).SelectMany(p => p.Values.Keys).All(id => SettingsCatalog.Of(id) is { TouchOnly: false }),
            "a computer's set names no phone's setting");
    }

    private static void AChosenSetReadsAsChosen()
    {
        foreach (var onTouch in new[] { false, true })
        {
            SettingsCatalog.TouchDevice = onTouch;
            Check(GraphicsPresets.Matching(GraphicsPresets.DeviceSetting)?.Id == (onTouch ? "phone_balanced" : "pc_auto") &&
                  GraphicsPresets.Matching(GraphicsPresets.LookSetting)?.Id == "look_earth",
                $"the game as it ships is a set of its own on {(onTouch ? "a phone" : "a computer")}");
            foreach (var setting in new[] { GraphicsPresets.DeviceSetting, GraphicsPresets.LookSetting })
            {
                foreach (var preset in GraphicsPresets.Under(setting).ToList())
                {
                    GraphicsPresets.Choose(preset.Id);
                    if (GraphicsPresets.Matching(setting)?.Id != preset.Id) Check(false, $"'{preset.Id}' does not read as chosen after it was chosen");
                    if (GraphicsPresets.Choose(preset.Id).Count != 0) Check(false, $"choosing '{preset.Id}' twice changes something");
                }
                Check(true, $"each set of '{setting}' reads as chosen once it is chosen ({(onTouch ? "phone" : "computer")})");
            }
            SettingsCatalog.Store("map_clouds", !SettingsCatalog.Flag("map_clouds"));
            SettingsCatalog.Store("render_scale", "0.85");
            Check(GraphicsPresets.Matching(GraphicsPresets.DeviceSetting) is null, "a setting changed by hand makes it the player's own set");
            foreach (var id in GraphicsPresets.All.SelectMany(p => p.Values.Keys).Distinct().ToList()) SettingsCatalog.Reset(id);
        }
        SettingsCatalog.TouchDevice = false;
    }

    private static void TheSuggestionFollowsTheMachine()
    {
        const long Gigabyte = 1024L * 1024 * 1024;
        Check(GraphicsPresets.Recommended(true, 4 * Gigabyte, false, false) == "phone_light" &&
              GraphicsPresets.Recommended(true, (long)(5.5 * Gigabyte), false, false) == "phone_light" &&
              GraphicsPresets.Recommended(true, (long)(7.4 * Gigabyte), false, false) == "phone_balanced" &&
              GraphicsPresets.Recommended(true, 12 * Gigabyte, false, false) == "phone_beauty" &&
              GraphicsPresets.Recommended(true, 0, false, false) == "phone_balanced",
            "a phone is suggested a set by its memory");
        Check(GraphicsPresets.Recommended(false, 0, false, false) == "pc_auto" && GraphicsPresets.Recommended(false, 0, false, true) == "pc_integrated" &&
              GraphicsPresets.Recommended(false, 0, true, false) == "pc_processor", "and a computer by its graphics card");
        foreach (var id in new[] { "phone_light", "phone_balanced", "phone_beauty", "pc_auto", "pc_integrated", "pc_processor" })
            Check(GraphicsPresets.Find(id) is { } found && found.Touch == id.StartsWith("phone", StringComparison.Ordinal), $"the suggested '{id}' is there");
    }

    private static void AFirstStartTakesThePhonesSetOnce()
    {
        const long Gigabyte = 1024L * 1024 * 1024;
        SettingsCatalog.TouchDevice = true;
        Check(!GraphicsPresets.ApplyOnFirstBoot(false, 4 * Gigabyte), "a computer's first start chooses nothing");
        Check(GraphicsPresets.ApplyOnFirstBoot(true, 4 * Gigabyte) && GraphicsPresets.Matching(GraphicsPresets.DeviceSetting)?.Id == "phone_light",
            "a phone with four gigabytes starts with the set made for it");
        SettingsCatalog.Store("map_clouds", true);
        Check(!GraphicsPresets.ApplyOnFirstBoot(true, 4 * Gigabyte) && SettingsCatalog.Flag("map_clouds"), "and the second start leaves the player's change alone");
        SettingsCatalog.TouchDevice = false;
    }

    private static void BothLanguagesNameThem()
    {
        var root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "project.godot"))) root = Path.GetDirectoryName(root);
        foreach (var language in new[] { "english", "russian" })
        {
            using var table = JsonDocument.Parse(File.ReadAllText(Path.Combine(root!, "game", "localization", language, "333_graphics_presets.json")));
            var words = table.RootElement;
            foreach (var preset in GraphicsPresets.All)
                if (!words.TryGetProperty(preset.Name, out _) || !words.TryGetProperty(preset.Description, out _))
                    Check(false, $"'{preset.Id}' has no {language} name or description");
            foreach (var setting in new[] { GraphicsPresets.DeviceSetting, GraphicsPresets.LookSetting })
                if (!words.TryGetProperty(SettingsCatalog.Of(setting).Name, out _) || !words.TryGetProperty(SettingsCatalog.Of(setting).Description, out _))
                    Check(false, $"'{setting}' has no {language} words");
            Check(true, $"every set and both choices are named in {language}");
        }
    }
}
