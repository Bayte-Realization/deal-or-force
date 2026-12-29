// SPDX-License-Identifier: GPL-3.0-only
using System;
using DealOrForce.Simulation;

internal static class AtlasRegionTests
{
    private static Nation Place(string id, string name) => new()
    {
        Name = name, Tag = "X88", NameConvention = "auto", FoundNameKind = "region", FoundNameId = id,
        FoundNameBase = name, FoundNameForm = "junta", SecededFromId = 8, StartIdeology = "nationalism"
    };

    private static string Caption(Nation n) => CountryAtlasNames.Candidate(n, n.DisplayName);

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("A07 geography " + detail);
    }

    [TestSuite("--atlas-regions-only", IncludeInDefaultRun = false,
        Description = "A07 translated state splits and generated regional prefixes")]
    public static void Run()
    {
        var language = Loc.Language;
        try
        {
            Loc.Language = "english";
            var south = Place("ru_sak_4237", "Southern Sakhalin");
            var east = Place("fr_gf_4258", "Eastern French Guiana 2");
            var west = Place("de_mv_4194_4012", "Western Mecklenburg-Western Pomerania 2");
            var surrey = Place("gb_sry", "National Surrey");
            Check(Caption(south) == "Southern Sakhalin" && Caption(east) == "Eastern French Guiana", "English side");
            Check(Caption(surrey) == "Surrey", "generated prefix");
            Loc.Language = "russian";
            Check(Caption(south) == "Сахалинская область · юг", "south");
            Check(Caption(east) == "Французская Гвиана · восток", "east");
            Check(Caption(west) == "Мекленбург — Передняя Померания · запад", "west, second split");
            Check(Caption(surrey) == "Суррей", "locale after political change");
            Check(Caption(Place("kz_pav", "Free Pavlodar")) == "Павлодарская", "unwrapped region");
            Check(Caption(Place("il_d", "South Military Command of Egypt")) == "Египет · юг",
                "literal in the saved name rather than the present owner");
            var takeover = new Nation
            {
                Tag = "MQ0", Name = "Southern Hodh Ech Chargui", CustomName = "Republic of Eastern Tombouctou 3",
                NameProclaimed = true, NameSettledDay = 54, ReleasedFromId = 3, FoundNameKind = "tag",
                FoundNameId = "MOS", NameConvention = "auto"
            };
            Check(Caption(takeover) == "Республика Томбукту · восток", "old named takeover");
            takeover.CustomName = "Republic of North (1)";
            Check(Caption(takeover) == "Северная Республика", "one recovered compass word");
            takeover.CustomName = "Republic of Northern Territories 2";
            Check(Caption(takeover) is null, "unconfirmed legacy literal keeps its number");
            takeover.CustomName = "Republic of Eastern Tombouctou 3";
            takeover.ExplicitCampaignName = true;
            Check(Caption(takeover) is null, "human title that exactly matches the old recipe");
            var foreign = Place("fr_gf_4258", "Eastern Workshop 2");
            Check(Caption(foreign) is null, "unrelated name with a matching area number");
            var names = new CountryAtlasNames.Choices();
            names.Reserve("Суррей", null);
            names.Reserve(surrey.DisplayName, Caption(surrey));
            Check(names.Choose(surrey.DisplayName, Caption(surrey)) == surrey.DisplayName, "namesake");
            Check(Caption(Place("ru_sak_4237", "Southern Manchuria")) is null, "unrelated parent");
            var authored = Place("gb_sry", "National Surrey");
            authored.NameConvention = "historic";
            Check(Caption(authored) is null, "historical choice");
            authored.NameConvention = "auto";
            authored.ExplicitCampaignName = true;
            authored.CustomName = "Northern Territories 2";
            Check(Caption(authored) is null, "custom name");
            Loc.Language = "english";
            Check(new CountryNameSearch("Сахалинская область · юг").Matches(south), "previous localized caption");
            Check(new CountryNameSearch("Французская Гвиана").Matches(east), "previous regional title");
            Console.WriteLine("PASS A07 regional anchors and selected titles");
        }
        finally { Loc.Language = language; }
    }
}
