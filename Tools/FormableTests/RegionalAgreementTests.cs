// SPDX-License-Identifier: GPL-3.0-only
using System;
using DealOrForce.Simulation;

internal static class RegionalAgreementTests
{
    private static Nation State(string region, string stem, string form) => new()
    {
        Tag = "X51", FoundNameKind = "region", FoundNameId = region,
        Name = stem, FoundNameBase = stem, FoundNameForm = form, NameConvention = "auto"
    };

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("Regional agreement " + detail);
    }

    private static void Confirm(string region, string stem, string form, string expected)
    {
        var n = State(region, stem, form);
        Loc.Language = "english";
        var english = n.DisplayName;
        Loc.Language = "russian";
        Check(n.DisplayName == expected && n.MapName == expected, n.DisplayName + " vs " + expected);
        using (new Loc.StoredNameScope())
            Check(NationNaming.Render(null, n, false) == english, "stored form " + region);
        Check(n.DisplayName == expected && n.Name == stem && n.FoundNameBase == stem, "repeat " + region);
    }

    [TestSuite("--regional-agreement-only", IncludeInDefaultRun = false,
        Description = "A07 Russian regional adjective endings, authorship and stored form")]
    public static void Run()
    {
        var language = Loc.Language;
        try
        {
            Confirm("md_si", "Sîngerei", "junta", "Сынжерейское военное правительство");
            Confirm("md_or", "Orhei", "federation", "Оргеевская Федерация");
            Confirm("az_sal", "Salyan", "republic", "Сальянская Республика");
            Confirm("az_agc", "Aghjabadi", "republic", "Агджабединская Республика");
            Confirm("az_sal", "Salyan", "emirate", "Сальянский эмират");
            Confirm("az_sal", "Salyan", "kingdom", "Сальянское королевство");
            foreach (var (city, adjective) in new[] { ("Новосибирск", "Новосибирская"), ("Омск", "Омская") })
            {
                var once = NationNaming.MakeRussianRegionAdjective(city);
                Check(once == adjective && NationNaming.MakeRussianRegionAdjective(once) == once, city);
            }
            foreach (var name in new[] { "Kowalski", "Ковальский", "Бродский", "Минцкий", "Nguyễn" })
                Check(State("unregistered", name, "republic").DisplayName.Contains(name, StringComparison.Ordinal), name);
            var custom = State("az_sal", "Salyan", "republic");
            custom.CustomName = "Ковальский 2";
            custom.ExplicitCampaignName = true;
            Check(custom.DisplayName == custom.CustomName, "manual title");
            Loc.Merge("english", """{"region.test_district.name":"Test"}""", null);
            Loc.Merge("russian", """{"region.test_district.name":"Донецкий район"}""", null);
            Confirm("test_district", "Test", "republic", "Донецкая Республика");
            Console.WriteLine("PASS A07 four old regional titles, all genders, unchanged cities, surnames and player spelling");
        }
        finally
        {
            Loc.ResetCatalog();
            Loc.Language = language;
        }
    }
}
