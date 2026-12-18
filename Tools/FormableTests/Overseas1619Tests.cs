using System;
using System.Linq;
using DealOrForce.Simulation;

internal static class Overseas1619Tests
{
    [TestSuite("--overseas-1619-only", Order = 3197, IncludeInDefaultRun = false,
        Description = "Check 1619 overseas governments, capitals and ledgers, save transfer and scenario isolation.")]
    public static void Run()
    {
        var language = Loc.Language;
        try
        {
            ScenarioHistory.UseBase();
            Check(!SubjectCatalog.Knows("colony"), "no inherited colonial type in base rules");
            var c = ScenarioLibrary.Create(ScenarioLibrary.Find("1619"), 42);
            Check(ScenarioWorldCheck.AttachMap(c, out _), "1619 map attached");
            Check(ScenarioCatalog.LastWorldErrors.Count == 0, "valid roster and dependencies");
            Check(c.Nations.Count(n => n.Movement is null && c.HasOwnedLand(n)) == 309, "309 landed countries");
            var countries = c.Nations.Where(n => n.Movement is null).ToArray();
            // The new Caucasus holdings draw residents from previously unclaimed states.
            Check(countries.Where(n => n.Tag is "KZY" or "KBT" or "MCH").Sum(n => n.Population) == 345_637L,
                "Caucasus population transferred from unclaimed states");
            Check(countries.Sum(n => n.Population) == 601_690_000L + 345_637L,
                "original national population preserved alongside the three new holdings");
            CheckSum(c, new[] { "ESP", "VNS", "VPE" }, 14500000, .62, .0403);
            CheckSum(c, new[] { "PRT", "GBA" }, 2300000, .09, .0059);
            CheckSites(c);
            Loc.Language = "russian";
            Check(c.NationByTag("VNS").DisplayName == "Вице-королевство Новая Испания" &&
                  c.NationByTag("VPE").DisplayName == "Вице-королевство Перу" &&
                  c.NationByTag("GBA").DisplayName == "Генерал-губернаторство Бразилия", "localized titles");
            Loc.Language = language;

            var failure = ScenarioWorldCheck.Run(c, 4);
            Check(failure is null, "opening simulation " + failure);
            CheckSites(c);
            var before = CampaignFingerprint.Of(c);
            var save = SaveSystem.ExportNetworkSnapshot(c, "");
            var other = ScenarioLibrary.Create(ScenarioLibrary.Find("1854"), 42);
            Check(!SubjectCatalog.Knows("colony") && other.NationByTag("VNS") is null,
                "the 1854 bookmark does not inherit the 1619 type or roster");
            var result = SaveSystem.ImportNetworkSnapshot(save, "");
            Check(result.Success && ScenarioWorldCheck.AttachMap(result.Campaign, out _), "reload " + result.Warning);
            CheckSites(result.Campaign);
            Check(CampaignFingerprint.Of(result.Campaign) == before, "unchanged fingerprint after reload");
            ScenarioLibrary.Create(ScenarioLibrary.Find("2024"), 42);
            Check(!SubjectCatalog.Knows("colony"), "leaving restored 1619 removes the type in 2024");
        }
        finally
        {
            Loc.Language = language;
            ScenarioHistory.UseBase();
        }
    }

    private static void CheckSum(Campaign c, string[] tags, long people, double gdp, double cash)
    {
        var nations = tags.Select(tag => c.NationByTag(tag)).ToArray();
        Check(nations.Sum(n => n.Population) == people && Math.Abs(nations.Sum(n => (double)n.Gdp) - gdp) < 1e-6 &&
              Math.Abs(nations.Sum(n => (double)n.Treasury) - cash) < 1e-6, tags[0] + " unduplicated totals");
    }

    private static void CheckSites(Campaign c)
    {
        Check(SubjectCatalog.Of("colony") is { Imposable: false, MayDeclareWar: false, AnnexAfterDays: -1,
              Tribute: > 0 and < .10f }, "scenario-only dependency rules");
        var map = c.ProvinceMap;
        foreach (var (tag, crown) in new[] { ("VNS", "ESP"), ("VPE", "ESP"), ("GBA", "PRT") })
        {
            var n = c.NationByTag(tag);
            Check(n.SubjectType == "colony" && SubjectSystem.OverlordOf(c, n)?.Tag == crown, tag + " answers to " + crown);
            int x = (int)((n.CapitalLongitude + 180) * map.Width / 360);
            int y = (int)((90 - n.CapitalLatitude) * map.Height / 180);
            int p = map.CellToProvince[y * map.Width + x];
            Check(p != 0 && map.ProvinceToNation[p] == n.MapIndex && c.ProvinceController[p] == n.MapIndex &&
                  c.StatesOf(n).Length > 0 && c.HasOwnedLand(n), tag + " governs the capital on the ground");
        }
        Check(c.NationByTag("PRT").AnswersTo(c.NationByTag("ESP").Id), "the Iberian union still exists");
    }

    private static void Check(bool success, string text)
    {
        if (!success) throw new InvalidOperationException(text);
        Console.WriteLine("PASS 1619 overseas " + text);
    }
}
