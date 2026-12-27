using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DealOrForce.Modding;
using DealOrForce.Simulation;

internal static class OpeningBannerTests
{
    [TestSuite("--opening-banners-only", Order = 3196, IncludeInDefaultRun = false,
        Description = "Dated art, workshop overrides and the Gaza Empire tag migration. Optional --legacy-sample PATH.")]
    public static void Run(string[] args)
    {
        int sample = Array.IndexOf(args, "--legacy-sample");
        if (sample >= 0 && sample + 1 == args.Length) throw new ArgumentException("Missing --legacy-sample PATH");
        try
        {
            SpriteCatalog.Load();
            var aliases = ExpectedArt();
            Ming(Historical("1619", 314, aliases)); // 309 landed countries and 5 movements
            var c = Historical("1854", 235, aliases);
            var territory = c.ScenarioTerritories["GZE"].Order().ToArray();
            Empire(c, territory, legacy: false);
            if (sample >= 0)
            {
                var old = Import(File.ReadAllBytes(args[sample + 1]));
                Empire(old, territory);
                Empire(Import(SaveSystem.ExportNetworkSnapshot(old, "")), territory);
                Console.WriteLine("PASS 1854 legacy GZA and second save");
            }
            Collision(c);
            var modern = Start("2024");
            foreach (var tag in new[] { "HMS", "GZA", "ISI" })
                Expect(modern, tag, "flag_" + tag.ToLowerInvariant());
            var movement = modern.NationByTag("HMS");
            Require(FlagCatalog.DisplayOverride(modern, movement, "flag_hms", true) == "flag_hms_insignia" &&
                    FlagCatalog.DisplayOverride(modern, movement, "flag_hms", false) == "",
                "movement artwork respects the alternate banner setting");
            movement.CustomFlag = "flag_fra";
            Require(FlagCatalog.DisplayOverride(modern, movement, "flag_hms", true) == "flag_fra",
                "player artwork takes priority over an insignia");
            Console.WriteLine("PASS modern movements keep their own flags and respect explicit choices");
        }
        finally
        {
            ScenarioHistory.UseBase();
            FlagDesignCatalog.ResetCatalog();
        }
    }

    private static Campaign Start(string year)
    {
        var c = ScenarioLibrary.Create(ScenarioLibrary.Find(year), 42);
        new ModLoader().ApplyCampaignData(c);
        Require(ScenarioWorldCheck.AttachMap(c, out _), year + " map");
        return c;
    }

    private static Dictionary<string, string> ExpectedArt()
    {
        // Independent of the resolver. Later files supplement the original
        // banner catalogue with new paintings and new regime variants.
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var document in GameDataLoader.DataDocuments("common", "flag_designs"))
        using (document)
        {
            if (!document.RootElement.TryGetProperty("opening_banners", out var aliases)) continue;
            foreach (var entry in aliases.EnumerateObject())
                result[entry.Name] = entry.Value.TryGetProperty("art", out var art) ? art.GetString() : entry.Name;
        }
        Require(result["flag_irn_1619"] == "flag_irn_court_1619" &&
            result["flag_mug_1619"] == "flag_mug_court_1619", "later Safavid and Mughal bindings");
        return result;
    }

    private static Campaign Historical(string year, int count, Dictionary<string, string> aliases)
    {
        var c = Start(year);
        Require(c.Nations.Count == count && c.Nations.Any(n => n.Movement != null),
            $"{year} expected {count} including movements, found {c.Nations.Count}");
        foreach (var n in c.Nations)
        {
            string key = $"flag_{n.Tag.ToLowerInvariant()}_{year}";
            string expected = aliases.GetValueOrDefault(key, key);
            Expect(c, n.Tag, expected);
            if (year == "1619" && n.Tag is "VNS" or "VPE" or "GBA" or "KZY" or "KBT" or "MCH")
            {
                Require(expected == key && SpriteCatalog.TextureOf(key) == $"res://game/common/flag_pictures/{key}.png",
                    $"{year} missing dated banner painting for {n.Tag}");
                continue;
            }
            Require(expected == key ? FlagDesignCatalog.Find(key) != null :
                SpriteCatalog.TextureOf(expected).StartsWith("res://game/", StringComparison.Ordinal),
                $"{year} missing design or painting for {n.Tag}: {expected}");
        }
        if (year == "1619")
        {
            var france = c.NationByTag("FRA");
            Expect(c, "FRA", "flag_fra_absolute_monarchy");
            Require(FlagDesignCatalog.Has("flag_fra_1619"), "retains the drawn fallback");
            Require(FlagCatalog.ResolvePreview(c, france, "parliamentary_republic") ==
                "flag_fra_1619_parliamentary_republic", "new regime does not inherit the royal banner");
            const string binding = """{"opening_banners":{"flag_fra_1619":{"art":"flag_missing_test"}},"flag_designs":{}}""";
            using var broken = JsonDocument.Parse(binding);
            FlagDesignCatalog.Merge(broken.RootElement);
            Expect(c, "FRA", "flag_fra_1619");
            FlagDesignCatalog.ResetCatalog();
            FlagDesignCatalog.Put(FlagDesignCatalog.Find("flag_fra_1619"));
            Expect(c, "FRA", "flag_fra_1619");
            FlagDesignCatalog.ResetCatalog();
            Console.WriteLine("PASS period art, regime, missing sprite and explicit workshop override");
        }
        else
        {
            Expect(c, "ESP", "flag_esp_absolute_monarchy");
            Expect(c, "PAP", "flag_ita_theocratic_rule");
            Expect(c, "PRU", "flag_pru_1854");
        }
        Console.WriteLine($"PASS {year} {count} dated banners and aliases");
        return c;
    }

    private static void Ming(Campaign c)
    {
        var ming = c.NationByTag("MIG");
        var design = FlagDesignCatalog.Find("flag_mig_1619");
        var blank = design.Clone();
        Require(blank.Emblems.RemoveAll(e => e.Sprite == "stamp_ming") > 0 &&
            !design.Render(60).Pixels.SequenceEqual(blank.Render(60).Pixels), "Ming seal must change the rendered pixels");
        Require(FlagCatalog.ResolvePreview(c, ming, "constitutional_monarchy") ==
            "flag_mig_1619_constitutional_monarchy", "dated constitutional Ming preview");
        Expect(c, "MIG", "flag_mig_1619");
        blank.Id = "flag_mig";
        FlagDesignCatalog.Put(blank);
        Expect(c, "MIG", "flag_mig");
        ming.CustomFlag = "flag_fra";
        Require(OpeningBanners.Find(c, ming) == "", "explicit custom art bypasses the opening table");
        FlagDesignCatalog.ResetCatalog();
        Console.WriteLine("PASS Ming seal, constitutional government and mod precedence");
    }

    private static void Empire(Campaign c, int[] expected, bool legacy = true)
    {
        var g = c.NationByTag("GZE");
        Require(g is { Name: "Gaza Empire", Population: 950000 } &&
            (!legacy || g is { Id: 214, MapIndex: 1147 }) && c.NationByTag("GZA") == null,
            $"Gaza Empire identity: {g?.Name} {g?.Id} {g?.Population} {g?.MapIndex} {g?.Iso}, legacy={legacy}");
        Require(expected.Length > 0 && !c.ScenarioTerritories.ContainsKey("GZA") &&
            c.ScenarioTerritories["GZE"].Order().SequenceEqual(expected) &&
            c.HasOwnedLand(g) && c.StatesOf(g).Sum(s => s.Population) == g.Population, "Gaza Empire territory and population");
        Expect(c, "GZE", "flag_gze_1854");
    }

    private static void Collision(Campaign c)
    {
        // Recreate a pre-rename save whose mod has independently claimed the new tag.
        var empire = c.NationByTag("GZE");
        var other = c.NationByTag("PRU");
        empire.Tag = empire.Iso = "GZA";
        other.Tag = other.Iso = "GZE";
        var provinces = c.ScenarioTerritories["GZA"] = c.ScenarioTerritories["GZE"];
        c.ScenarioTerritories.Remove("GZE");
        var restored = Import(SaveSystem.ExportNetworkSnapshot(c, ""));
        Require(restored.NationByTag("GZA")?.Id == empire.Id && restored.NationByTag("GZE")?.Id == other.Id &&
            restored.ScenarioTerritories["GZA"].SequenceEqual(provinces), "GZE collision must preserve both identities");
        Console.WriteLine("PASS occupied GZE leaves GZA intact");
    }

    private static Campaign Import(byte[] bytes)
    {
        var result = SaveSystem.ImportNetworkSnapshot(bytes, "");
        Require(result.Success, "import: " + result.Warning);
        Require(ScenarioWorldCheck.AttachMap(result.Campaign, out _), "imported map");
        return result.Campaign;
    }

    private static void Expect(Campaign c, string tag, string expected)
    {
        var n = c.NationByTag(tag);
        var actual = n == null ? "(missing country)" : FlagCatalog.Resolve(c, n);
        Require(expected == actual && SpriteCatalog.Has(actual), $"{c.HistoryFolder} {tag}: expected {expected}, got {actual}");
    }

    private static void Require(bool ok, string description)
    {
        if (!ok) throw new InvalidOperationException("Opening banners: " + description);
    }
}
