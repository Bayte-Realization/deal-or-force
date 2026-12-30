// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using DealOrForce.Simulation;

internal static class RecordedCountryTitleTests
{
    [TestSuite("--recorded-country-titles-only", IncludeInDefaultRun = false,
        Description = "Dated literal names in integrations and pre-reform reports without rewriting country identities")]
    public static void Run()
    {
        var language = Loc.Language;
        try
        {
            Integration("1619");
            Integration("1854");
            FormerCrown("1854");
            FormerCrown("1986");
            FormerCrown("2024");
            Overrides();
            Console.WriteLine("PASS recorded country titles, historical integrations and dated former crowns");
        }
        finally
        {
            Loc.ResetCatalog();
            Loc.Language = language;
            ScenarioHistory.UseBase();
        }
    }

    private static Campaign World(string year)
    {
        ScenarioHistory.Use(year);
        var c = new Campaign(42) { ScenarioId = year, HistoryFolder = year };
        c.Date = new GameDate(int.Parse(year, System.Globalization.CultureInfo.InvariantCulture), 1, 1);
        return c;
    }

    private static Nation Add(Campaign c, (string Tag, string Name) label)
    {
        int id = c.Nations.Count;
        var n = new Nation
        {
            Id = id, MapIndex = id + 1, Tag = label.Tag, Name = label.Name, Population = 1_000_000,
            StartGovernment = "absolute_monarchy", Government = "absolute_monarchy",
            StartIdeology = "traditionalism", Ideology = "traditionalism"
        };
        c.Nations.Add(n);
        return n;
    }

    private static ChronicleEntry Notice(Campaign c, Nation actor, Nation target) =>
        new(1, 22, c.Date, "subject_integrated", actor.Id, target.Id, actor.Name, target.Name,
            $"({target.Tag})", $"({actor.Tag})", true);

    private static void Integration(string year)
    {
        var c = World(year);
        var actor = Add(c, ("OTT", "Ottoman Empire"));
        var target = Add(c, year == "1619" ? ("ENG", "Kingdom of England") : ("RUS", "Russian Empire"));
        var notice = Notice(c, actor, target);
        var before = CampaignFingerprint.Of(c);
        Loc.Language = "english";
        string first = NewsFeed.TextFor(c, notice);
        Require(first.Contains(actor.Name) && first.Contains(target.Name), year + " original names");
        Loc.Language = "russian";
        var russian = NewsFeed.TextFor(c, notice);
        string name = year == "1619" ? "Королевство Англия" : "Российская империя";
        Require(russian.Contains("Османская империя") && russian.Contains(name), year + " recorded titles");
        Require(NewsFeed.TextFor(c, notice with { Place = "(XXX)" }).Contains(actor.Name), "mismatched tag");
        Loc.Language = "english";
        Require(NewsFeed.TextFor(c, notice) == first && CampaignFingerprint.Of(c) == before, year + " stable");
        Require(notice.ActorName == "Ottoman Empire" && notice.TargetName == target.Name, "record unchanged");
    }

    private static void FormerCrown(string year)
    {
        var c = World(year);
        bool nejd = year == "1854";
        var n = Add(c, ("SAU", nejd ? "Emirate of Nejd" : "Saudi Arabia"));
        n.Government = "presidential_republic";
        n.Ideology = "liberalism";
        n.LastRevolutionDay = n.PoliticsChangedDay = 30;
        var hash = CampaignFingerprint.Of(c);
        Loc.Language = "russian";
        Require(NewsFeed.CountryText(c, n.Id, n.Name, 29) == (nejd ? "Эмират Неджд" : "Саудовская Аравия"), year + " earlier");
        Require(NewsFeed.CountryText(c, n.Id, n.Name, 30) == (nejd ? "Республика Неджд" : "Республика Аравия"), year + " reform");
        Loc.Language = "english";
        Require(NewsFeed.CountryText(c, n.Id, n.Name, 29) == n.Name && CampaignFingerprint.Of(c) == hash, year + " no rewrite");
    }

    private static void Overrides()
    {
        Loc.Language = "russian";
        var c = World("1619");
        var actor = Add(c, ("OTT", "Ottoman Empire"));
        var target = Add(c, ("FRA", "Kingdom of France"));
        var row = Notice(c, actor, target);
        string Read() => NewsFeed.TextFor(c, row);
        Require(Read().Contains("Королевство Франция"), "dated target");
        actor.ExplicitCampaignName = true;
        actor.CustomName = "The Garden";
        Require(Read().Contains(row.ActorName) && !Read().Contains(actor.CustomName), "manual name");
        actor.ExplicitCampaignName = false;
        actor.CustomName = "";
        actor.Name = "Another country";
        Require(Read().Contains(row.ActorName), "later rename");
        actor.Name = row.ActorName;
        Loc.Merge("russian", """{"country.OTT.name":"Изменённая страна"}""", null);
        Require(Read().Contains(row.ActorName) && !Read().Contains("Изменённая страна"), "country override");
        Loc.Merge("russian", """{"Kingdom of France":"Авторская запись"}""", null);
        Require(Read().Contains("Авторская запись"), "literal override");
    }

    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new InvalidDataException("Recorded country titles " + detail);
    }
}
