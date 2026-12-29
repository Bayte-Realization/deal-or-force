// SPDX-License-Identifier: GPL-3.0-only
using System;
using DealOrForce.Modding;
using DealOrForce.Simulation;

internal static class HistoricalTagReuseTests
{
    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("Historical tag " + detail);
    }

    private static Campaign Open(string year)
    {
        var c = ScenarioLibrary.Create(ScenarioLibrary.Find(year), 42);
        new ModLoader().ApplyCampaignData(c);
        CountryNames.Remember(c);
        return c;
    }

    [TestSuite("--historical-tag-reuse-only", IncludeInDefaultRun = false,
        Description = "A07 two rosters share a tag without inheriting one another's titles after reform")]
    public static void Run()
    {
        var language = Loc.Language;
        try
        {
            Loc.Language = "english";
            var c = Open("1619");
            Check(c.NationByTag("BAM").DisplayName == "Prince-Bishopric of Bamberg", "1619 BAM");
            Check(c.NationByTag("DAH").DisplayName == "Kingdom of Allada", "1619 DAH");
            Check(c.NationByTag("FTJ").DisplayName == "Denanke Empire (Futa Toro)", "1619 FTJ");
            c = Open("1854");
            Check(c.NationByTag("BAM").DisplayName == "Bamana Empire of Segou", "1854 BAM");
            Check(c.NationByTag("DAH").DisplayName == "Kingdom of Dahomey", "1854 DAH");
            Check(c.NationByTag("FTJ").DisplayName == "Imamate of Futa Jalon", "1854 FTJ");
            foreach (var tag in new[] { "BAM", "DAH", "FTJ", "HOL" })
            {
                var country = c.NationByTag(tag);
                var former = country.DisplayName;
                country.Government = "parliamentary_republic";
                country.Ideology = "liberalism";
                foreach (var lang in new[] { "russian", "english" })
                {
                    Loc.Language = lang;
                    var basis = Loc.TextIn(lang, "country." + tag + ".style.national.name.1854");
                    Check(country.MapName.Contains(basis, StringComparison.OrdinalIgnoreCase), $"{tag} {lang} {country.MapName}");
                }
                country.Government = country.StartGovernment;
                country.Ideology = country.StartIdeology;
                Check(country.DisplayName == former, "restored " + tag);
            }

            // A 2054 campaign started on the old 1854 roster still stores this literal.
            var saved = new Nation
            {
                Name = "Bambara", Tag = "BAM", MapIndex = 1122, SecededFromId = 237, RevoltParentId = 3497,
                Government = "one_party_state", StartGovernment = "one_party_state",
                StartIdeology = "socialism", Ideology = "nationalism"
            };
            Check(saved.DisplayName == "Bambara" && saved.MapName == saved.DisplayName, "old saved spelling");
            Check(CountryNames.Resolve(saved, true) == "Bamana Empire of Segou", "simulation lookup unchanged");
            Loc.Language = "russian";
            Check(saved.DisplayName == "Бамбара", "localized saved spelling");
            saved.CustomName = "Собственное имя";
            saved.ExplicitCampaignName = true;
            Check(saved.DisplayName == saved.CustomName, "user choice");
            saved.CustomName = "";
            saved.ExplicitCampaignName = false;
            Loc.Merge("russian", """{"country.BAM.name":"Земли у реки"}""", null);
            Check(saved.DisplayName == "Земли у реки", "undated mod title");
            Loc.Merge("russian", """{"country.BAM.government.one_party_state.name":"Союз у реки"}""", null);
            Check(saved.DisplayName == "Союз у реки", "specific government");
            Loc.ResetCatalog();
            Loc.Language = "english";
            Check(saved.DisplayName == "Bambara", "overlay removed");
            Console.WriteLine("PASS A07 distinct 1619 and 1854 identities, reform, restoration, legacy name and overrides");
        }
        finally
        {
            Loc.ResetCatalog();
            Loc.Language = language;
        }
    }
}
