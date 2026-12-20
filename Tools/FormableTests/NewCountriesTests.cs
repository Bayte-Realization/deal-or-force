using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DealOrForce.Modding;
using DealOrForce.Simulation;

/// <summary>A country a mod adds: declared by a tag the world does not have, given ground by regions and by the political map.</summary>
static class NewCountriesTests
{
    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("FAIL new countries: " + label);
        Console.WriteLine("PASS new countries: " + label);
    }

    static ProvinceTopology Earth()
    {
        MapRasterCatalog.ResetCatalog();
        TerrainCatalog.ResetCatalog();
        Check(MapRasterCatalog.TryBuildProvinceTopology(WorldMapSource.States, WorldMapSource.Control,
            WorldMapSource.Width, WorldMapSource.Height, out var map, out var msg), "the world map builds: " + msg);
        return map;
    }

    [TestSuite("--new-countries-only", Description = "A mod's new country: declared in common/countries, given regions and provinces, with people and an economy.")]
    public static void Run()
    {
        var root = Path.Combine(Path.GetTempPath(), "dof-newcountries-" + Guid.NewGuid().ToString("N"));
        var mod = Path.Combine(root, "alt_europe");
        try
        {
            // What the mod will take, read from the world it will be laid on.
            var probe = Campaign.CreateBootstrap(20261202);
            var germany = probe.NationByTag("DEU");
            var austria = probe.NationByTag("AUT");
            Check(germany is not null && austria is not null, "the world has Germany and Austria");
            var german = probe.States.Where(s => s.NationMapIndex == germany.MapIndex).OrderByDescending(s => s.Population).Take(2).ToList();
            Check(german.Count == 2, "Germany has regions to give");
            var map = Earth();
            var austrian = Enumerable.Range(1, map.ProvinceCount)
                .Where(p => map.ProvinceToNation[p] == austria.MapIndex && !map.IsWater(p)).Take(6).ToList();
            Check(austrian.Count == 6, "Austria has provinces to give");

            Directory.CreateDirectory(Path.Combine(mod, "common", "countries"));
            Directory.CreateDirectory(Path.Combine(mod, "history", "provinces"));
            File.WriteAllText(Path.Combine(mod, "manifest.json"), "{ \"id\": \"alt_europe\", \"name\": \"Alt Europe\" }");
            File.WriteAllText(Path.Combine(mod, "common", "countries", "90_alt.json"),
                "{ \"RHEIN\": { \"name\": \"Rhine Confederation\", \"color\": \"#3A5F8F\", \"regions\": [\"" + german[0].Id + "\", \"" + german[1].Id + "\"] }," +
                "  \"OSTM\": { \"name\": \"Ostmark\" }," +
                "  \"GHOST\": { \"name\": \"Nobody's Land\" }," +
                "  \"bad tag\": { \"name\": \"x\" } }");
            File.WriteAllText(Path.Combine(mod, "history", "provinces", "90_alt.csv"),
                "province;owner;controller\n" + string.Join("\n", austrian.Select(p => p + ";OSTM")) + "\n");

            var campaign = Campaign.CreateBootstrap(20261202);
            var before = campaign.Nations.Count;
            var loader = new ModLoader();
            loader.Discover(new[] { root }, new ContentSelection(), includeDlc: false);
            Check(loader.Packages.Any(p => p.Manifest.Id == "alt_europe"), "the mod loads");
            loader.ApplyCampaignData(campaign);
            var errors = loader.Packages.First(p => p.Manifest.Id == "alt_europe").Errors;
            Check(campaign.Nations.Count == before + 3, $"three new countries are declared ({campaign.Nations.Count - before})");
            Check(errors.Any(e => e.Contains("bad tag", StringComparison.Ordinal)), "a key that cannot be a tag is reported, not founded");
            Check(!errors.Any(e => e.Contains("RHEIN.regions", StringComparison.Ordinal)), "the regions list is a field the loader knows");
            var rhein = campaign.NationByTag("RHEIN");
            Check(rhein is not null && rhein.Name == "Rhine Confederation" && rhein.Color == "#3A5F8F" && rhein.MapIndex >= SecessionEvents.FirstDynamicMapIndex,
                "the new country carries its entry's name and colour, on a map index of its own");

            var germanGdp = campaign.NationByTag("DEU").Gdp;
            campaign.AttachProvinceTopology(Earth());
            var rheinRegions = campaign.StatesOf(rhein);
            Check(rheinRegions.Length >= 2 && rheinRegions.Sum(s => s.Population) > 1_000_000, $"the listed regions are its own, with their people ({rheinRegions.Length} regions)");
            Check(rhein.Population > 0 && rhein.Gdp > 1f && rhein.Treasury > 0f, $"it has people and an economy (gdp {rhein.Gdp:0.0})");
            var germanyAfter = campaign.NationByTag("DEU");
            Check(germanyAfter.Gdp < germanGdp - rhein.Gdp * 0.5f, $"and gives up its share of the economy ({germanGdp:0} -> {germanyAfter.Gdp:0})");
            Check(!campaign.StatesOf(germanyAfter).Any(s => s.Id == german[0].Id), "Germany no longer holds them");
            var ostmark = campaign.NationByTag("OSTM");
            var ostProvinces = Enumerable.Range(1, campaign.ProvinceMap.ProvinceCount).Count(p => campaign.ProvinceMap.ProvinceToNation[p] == ostmark.MapIndex);
            Check(ostProvinces == 6 && campaign.StatesOf(ostmark).Length > 0, $"the political map gives the other its provinces, and regions are cut for them ({ostProvinces})");
            Check(campaign.StatesOf(campaign.NationByTag("GHOST")).Length == 0, "a new country given no ground has none");
            Check(campaign.Homelands.TryGetValue(rhein.Id, out var home) && home.Count == rheinRegions.Length, "its regions are its homeland");

            campaign.IsPaused = false;
            campaign.Defines.HoursPerTick = 24;
            for (var day = 0; day < 20; day++) campaign.TickDay();
            Check(NumericIntegrity.FirstLiveIssue(campaign) is null, "twenty days run with the new countries and nothing turns to NaN");
            Check(campaign.StatesOf(campaign.NationByTag("RHEIN")).Length >= 2, "and the new country still stands");
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
            ProvinceOwnership.ResetCatalog();
        }
        MapFormats();
    }

    /// <summary>Province rows belong to one map format; region ids to all of them.</summary>
    static void MapFormats()
    {
        var root = Path.Combine(Path.GetTempPath(), "dof-mapformats-" + Guid.NewGuid().ToString("N"));
        try
        {
            var document = new CountryEditorDocument { Tag = "RHEIN", Colour = "#3A5F8F", MapId = MapCatalog.CompactId, AllMaps = false };
            document.Names["english"] = ("Rhine Confederation", "Rhenish");
            document.Ownership.Add((12, "RHEIN"));
            document.Regions = new() { "b_region", "a_region" };
            var files = document.Files();
            Check(files.ContainsKey($"history/provinces/{MapCatalog.CompactId}/90_editor_rhein.csv") && !files.ContainsKey("history/provinces/90_editor_rhein.csv"),
                "the country editor writes its province table for the map it was drawn on");
            Check(files["common/countries/90_editor_rhein.json"].Contains("\"regions\"") &&
                  files["common/countries/90_editor_rhein.json"].IndexOf("a_region", StringComparison.Ordinal) < files["common/countries/90_editor_rhein.json"].IndexOf("b_region", StringComparison.Ordinal),
                "and a new country's regions by id, which every map shares");
            document.Write(root);
            var back = CountryEditorDocument.Read(root, "RHEIN");
            Check(back is not null && back.Regions.SequenceEqual(new[] { "a_region", "b_region" }), "the regions read back");

            var provinces = Path.Combine(root, "history", "provinces");
            Directory.CreateDirectory(Path.Combine(provinces, MapCatalog.TacticalId));
            File.WriteAllText(Path.Combine(provinces, "90_all.csv"), "province;owner;controller\n5;JPN;JPN\n");
            File.WriteAllText(Path.Combine(provinces, MapCatalog.TacticalId, "90_tactical.csv"), "province;owner;controller\n7;KOR;KOR\n");
            var compact1619 = Directory.CreateDirectory(Path.Combine(provinces, "1619", MapCatalog.CompactId));
            var tactical1854 = Directory.CreateDirectory(Path.Combine(provinces, "1854", MapCatalog.TacticalId));
            File.WriteAllText(Path.Combine(compact1619.FullName, "10_historical.csv"), "5;NUR\n");
            File.WriteAllText(Path.Combine(tactical1854.FullName, "10_historical.csv"), "7;BOH\n");
            ProvinceOwnership.ResetCatalog();
            var errors = new List<string>();
            ProvinceOwnership.LoadDirectory(provinces, errors, MapCatalog.CompactId);
            Check(ProvinceOwnership.ProvincesOf("RHEIN").Contains(12) && ProvinceOwnership.ProvincesOf("JPN").Contains(5) &&
                  !ProvinceOwnership.ProvincesOf("KOR").Contains(7), "on the compact map: its own rows and the shared ones, not the tactical map's");
            Check(errors.Count == 0, "map folders are not reported as stray files: " + string.Join("; ", errors));
            ProvinceOwnership.ResetCatalog();
            ProvinceOwnership.LoadDirectory(provinces, errors, MapCatalog.TacticalId);
            Check(ProvinceOwnership.ProvincesOf("KOR").Contains(7) && !ProvinceOwnership.ProvincesOf("RHEIN").Contains(12), "and on the tactical map, the other way round");

            var unknown = Directory.CreateDirectory(Path.Combine(provinces, "1619", "world_typo"));
            var deeper = compact1619.CreateSubdirectory("extra");
            File.WriteAllText(Path.Combine(unknown.FullName, "10_historical.csv"), "5;NUR\n");
            File.WriteAllText(Path.Combine(deeper.FullName, "nested.csv"), "5;NUR\n");
            GameDataLoader.DrainWarnings();
            ProvinceOwnership.LoadDirectory(provinces, errors, MapCatalog.CompactId);
            var warnings = GameDataLoader.DrainWarnings();
            Check(errors.Count == 2 && errors.SequenceEqual(warnings) &&
                  errors.Any(e => e.Contains("world_typo/10_historical.csv")) &&
                  errors.Any(e => e.Contains($"{MapCatalog.CompactId}/extra/nested.csv")),
                "unknown map folders and deeper CSV files still produce warnings: " + string.Join("; ", errors));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
            ProvinceOwnership.ResetCatalog();
        }
    }
}
