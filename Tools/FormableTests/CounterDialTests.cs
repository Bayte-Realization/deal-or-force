// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;

internal static class CounterDialTests
{
    private static readonly string[] Ids = { CounterSizes.ArmyId, CounterSizes.SupportId, CounterSizes.FleetId };

    [TestSuite("--counter-dials-only", IncludeInDefaultRun = false,
        Description = "Shared and per-type military counter preferences, touch minimum and profile reload")]
    public static void Run()
    {
        var previousCampaign = SettingsCatalog.CurrentCampaign;
        var previousTouch = SettingsCatalog.TouchDevice;
        var previousLanguage = Loc.Language;
        var folder = Path.Combine(Path.GetTempPath(), "dof_counter_dials_" + Guid.NewGuid().ToString("N"));
        try
        {
            SettingsCatalog.CurrentCampaign = null;
            PlayerSettings.UseDirectory(folder);
            TestProfile(false);
            TestProfile(true);
            TestPersistence(folder);
            TestCampaignIsolation();
            TestTouchTargets();
        }
        finally
        {
            SettingsCatalog.CurrentCampaign = previousCampaign;
            SettingsCatalog.TouchDevice = previousTouch;
            Loc.Language = previousLanguage;
            PlayerSettings.UseDirectory(null);
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new Exception("FAIL counter dials " + detail);
        Console.WriteLine("PASS counter dials " + detail);
    }

    private static void TestProfile(bool touch)
    {
        SettingsCatalog.TouchDevice = touch;
        foreach (var id in Ids) CheckChoice(id);
        foreach (var (value, fraction) in new[] { ("auto", touch ? 1.2f : 1f), ("1.0", 1f), ("1.2", 1.2f), ("1.4", 1.4f), ("1.6", 1.6f) })
        {
            SettingsCatalog.Store(CounterSizes.SharedId, value);
            Check(CounterSizes.Read(touch) == new CounterSizes(fraction), $"old setting {value} without overrides, touch {touch}");
        }
        SettingsCatalog.Store(CounterSizes.SharedId, "1.6");
        foreach (var id in Ids) CheckOverrides(id);
    }

    private static void CheckChoice(string id)
    {
        bool touch = SettingsCatalog.TouchDevice;
        var setting = SettingsCatalog.Of(id);
        var declared = setting is { Kind: SettingKind.Choice, Campaign: false, Category: "map", DefaultValue: CounterSizes.Inherit };
        Check(declared && SettingsCatalog.Shown(setting) &&
            setting.Values.SequenceEqual(new[] { "inherit", "0.85", "1.0", "1.25", "1.5" }), $"map choice {id}, touch {touch}");
        CheckSearch(setting, "english");
        CheckSearch(setting, "russian");
    }

    private static void CheckSearch(SettingDefinition setting, string language)
    {
        Loc.Language = language;
        bool found = SettingsSections.Search(Loc.Get(setting.Name), Loc.Get).Any(section => section.Found.Contains(setting));
        Check(Loc.Has(setting.Name) && Loc.Has(setting.Labels[0]) && found,
            $"searchable {setting.Id} in {language}, touch {SettingsCatalog.TouchDevice}");
    }

    private static void CheckOverrides(string id)
    {
        bool touch = SettingsCatalog.TouchDevice;
        foreach (var (value, fraction) in new[] { ("0.85", .85f), ("1.0", 1f), ("1.25", 1.25f), ("1.5", 1.5f) })
        {
            SettingsCatalog.Store(id, value);
            var expected = new CounterSizes(1.6f)
            {
                Army = id == CounterSizes.ArmyId ? fraction : 1.6f,
                Support = id == CounterSizes.SupportId ? fraction : 1.6f,
                Fleet = id == CounterSizes.FleetId ? fraction : 1.6f
            };
            Check(CounterSizes.Read(touch) == expected, $"absolute {id} {value} with shared 160%, touch {touch}");
            SettingsCatalog.Reset(id);
        }
    }

    private static void TestPersistence(string folder)
    {
        SettingsCatalog.Store(CounterSizes.ArmyId, "1.5");
        SettingsCatalog.Store(CounterSizes.SupportId, "0.85");
        SettingsCatalog.Store(CounterSizes.FleetId, "1.25");
        SettingsCatalog.Store(CounterSizes.SharedId, "auto");
        PlayerSettings.UseDirectory(folder);
        var expected = new CounterSizes(1.2f) { Army = 1.5f, Support = .85f, Fleet = 1.25f };
        Check(CounterSizes.Read(true) == expected, "three sizes persist across reload");
    }

    private static void TestCampaignIsolation()
    {
        var campaign = new Campaign(391);
        SettingsCatalog.CurrentCampaign = () => campaign;
        foreach (var id in Ids) SettingsCatalog.Store(id, CounterSizes.Inherit);
        Check(CounterSizes.Read(false) == new CounterSizes(1f) &&
            !Ids.Any(campaign.Settings.ContainsKey), "returning to shared leaves the save untouched");
        PlayerSettings.Set(CounterSizes.ArmyId, "NaN");
        Check(CounterSizes.Read(true).Army == 1.2f, "unavailable choice follows the shared size");
    }

    private static void TestTouchTargets()
    {
        foreach (var width in new[] { 12f, 34f, 36f, 38f, 42f, 56f, 64f, 96f })
        {
            var guarded = CounterSizes.TouchFactor(.85f, width);
            bool staysVisible = width * guarded + .001f >= Math.Min(width, 36f);
            bool canShrink = width < 43f || guarded == .85f;
            Check(guarded is >= .85f and <= 1f && staysVisible && canShrink &&
                CounterSizes.TouchFactor(1.5f, width) == 1.5f, $"touch minimum at {width} px");
        }
    }
}
