using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using DealOrForce.Simulation;

internal static class ChapterMandateTests
{
    [TestSuite("--chapter-mandates-only", Order = 3297, IncludeInDefaultRun = false,
        Description = "Historical charters, double majorities, city ownership, cabinet and save/load.")]
    public static void Run()
    {
        ScenarioHistory.UseBase();
        try
        {
            Validate();
            Town();
            Boards();
            Ports("1619", "NLD", "wisselbank", "ledger", "assay", "bills", 0, 60);
            Ports("1854", "JPN", "kanagawa", "shimoda", "supply", "stores", 89, 120);
            foreach (var id in new[] { "1986", "2024" })
            {
                Open(id);
                Check(!GovernmentCatalog.Knows("chartered_company"), id + " unloads the EIC government");
                Check(!DecisionCatalog.All.Any(d => d.Id.StartsWith("h1619_") || d.Id.StartsWith("h1854_")),
                    id + " has no early choices");
            }
        }
        finally { ScenarioHistory.UseBase(); }
    }

    private static void Validate()
    {
        foreach (var json in new[] { "null", "[]", "{}", "{\"kind\":\"town_compact\"}",
            "{\"kind\":\"double_majority\",\"threshold\":1.1}", "{\"kind\":\"unknown\",\"threshold\":0.5}",
            "{\"kind\":\"town_compact\",\"threshold\":0.5,\"threshold\":0.4}",
            "{\"kind\":\"town_compact\",\"threshold\":0.5,\"other\":0}" })
        {
            using var doc = JsonDocument.Parse(json);
            Check(!ChapterMandate.TryRead(doc.RootElement, out _), "refuse " + json);
        }
    }

    private static Campaign Open(string id) =>
        ScenarioLibrary.Create(ScenarioLibrary.Find(id) ?? throw new Exception(id), 42);

    private static void Later(Campaign c, int days)
    {
        var date = c.Date;
        date.Advance(days * 24);
        c.Date = date;
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, c.ElapsedHours + days * 24L);
    }

    private static DecisionDefinition Def(string id) =>
        DecisionCatalog.Find(id) ?? throw new Exception("Missing decision " + id);

    private static bool Ready(Campaign c, Nation n, string key)
    {
        var d = Def(key);
        var ok = !DecisionCatalog.IsBlocked(c, n, d);
        Check(ok == (DecisionCatalog.BlockReason(c, n, d).Length == 0), key + " cabinet agrees with command");
        return ok;
    }

    private static void Take(Campaign c, Nation n, string key) =>
        new TakeDecisionCommand { IssuerId = n.Id, DecisionId = key }.Apply(c);

    private static void Prepare(Campaign c, Nation n, string start, string selected, string alternate, int wait)
    {
        n.PoliticalPoints = 100;
        n.Treasury = 0f;
        var fp = CampaignFingerprint.Of(c);
        Take(c, n, start);
        Check(fp == CampaignFingerprint.Of(c), start + " unpaid command is inert");
        n.Treasury = n.Gdp + 1f;
        var price = DecisionCatalog.Cost(n, Def(start));
        var cash = n.Treasury;
        Check(Ready(c, n, start) && !DecisionCatalog.Visible(c, n, Def(selected)), start + " opens first");
        Take(c, n, start);
        Check(n.Treasury == cash - price && n.DecisionAvailableDay.ContainsKey(start), start + " price and clock");
        Later(c, wait - 1);
        Check(!Ready(c, n, selected) && !Ready(c, n, alternate), start + " both alternatives wait");
        Later(c, 1);
        Check(Ready(c, n, alternate), start + " ordinary route at deadline");
        var list = AgendaWorkspace.Entries(c, n, AgendaWorkspace.Section.Decisions);
        Check(list[0].State == AgendaWorkspace.Status.Ready && (list[0].Id == selected || list[0].Id == alternate) &&
            list.Take(2).Any(x => x.Id == selected) && list.Take(2).Any(x => x.Id == alternate), "both choices above the regular catalogue");
        Check(AgendaWorkspace.Entries(c, n, AgendaWorkspace.Section.Decisions, alternate, AgendaWorkspace.Filter.Ready)
            .Any(e => e.Id == alternate), "search and readiness retain the second choice");
        Check(Def(selected).Chapter.WindowSummary(c, n).Contains(Loc.Get(Def(alternate).Name)), "names the foregone option");
        foreach (var k in new[] { start, selected, alternate })
            Check(ScriptLibrary.HasScore(Def(k).AiWillDo), k + " has a score");
    }

    private static void Refused(Campaign c, Nation n, string key, string alternative)
    {
        var before = CampaignFingerprint.Of(c);
        var row = AgendaWorkspace.Entries(c, n, AgendaWorkspace.Section.Decisions).Single(e => e.Id == key);
        Check(row.State == AgendaWorkspace.Status.Blocked && row.Reason == Loc.Get("estates.refused") &&
            !Ready(c, n, key) && Ready(c, n, alternative), key + " refuses with alternative");
        Console.WriteLine("MANDATE " + Def(key).Chapter.ConsentSummary(c, n));
        Take(c, n, key);
        Check(before == CampaignFingerprint.Of(c), key + " preview and refusal do not mutate");
    }

    private static void Town()
    {
        var c = Open("1619");
        var n = c.NationByTag("PLC");
        const string start = "h1619_vistula_roll", charter = "h1619_vistula_charter", brokers = "h1619_vistula_brokers";
        Check(!ChapterMandate.HoldsSeat(c, n, "no_such_city"), "unknown seat is closed");
        Check(ScenarioWorldCheck.AttachMap(c, out _), "attach 1619 map");
        Check(ChapterMandate.HoldsSeat(c, n, "gdansk_pol") &&
            !ChapterMandate.HoldsSeat(c, c.NationByTag("HAB"), "gdansk_pol"), "Gdańsk belongs to the Commonwealth");
        Prepare(c, n, start, charter, brokers, 90);
        n.PaymentArrears = n.DebtArrears = 0;
        n.WelfareSpending = .065f; n.EducationSpending = .05f;
        n.WarSupport = 1; n.Inflation = .4f; n.TaxRate = .36f;
        Check(EstateCouncil.Read(n).Majority >= .5f, "two estates in favour");
        Refused(c, n, charter, brokers);
        n.TaxRate = .10f; n.Inflation = .01f;
        Check(Ready(c, n, charter), "towns join and approve");
        n.MarketAccess = .3f; n.PublicDebt = 0f;
        foreach (var d in DecisionCatalog.All)
            if (d.Chapter is null) n.DecisionAvailableDay[d.Id] = c.ElapsedDays + 1;
        AiStatecraft.RunTheCabinet(c, n);
        Check(n.DecisionAvailableDay.ContainsKey(charter) && n.MarketAccess > .3f &&
              !DecisionCatalog.Visible(c, n, Def(brokers)), "cabinet signs one charter");
        var fp = CampaignFingerprint.Of(c);
        Take(c, n, brokers);
        Check(fp == CampaignFingerprint.Of(c), "no double collection");
        var loaded = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(c, ""), "");
        Check(loaded.Success && ScenarioWorldCheck.AttachMap(loaded.Campaign, out _) &&
            CampaignFingerprint.Of(loaded.Campaign) == fp &&
            !DecisionCatalog.Visible(loaded.Campaign, loaded.Campaign.NationByTag("PLC"), Def(brokers)), "charter survives save and map reload");
    }

    private static void Boards()
    {
        var c = Open("1854");
        var n = c.NationByTag("GBR");
        var company = c.NationByTag("EIC");
        Check(company.Government == "chartered_company" && GovernmentCatalog.Knows(company.Government) &&
            Availability.Allowed(c, company, Availability.Governments, company.Government) &&
            !Availability.Allowed(c, n, Availability.Governments, company.Government),
            "company rule belongs to the EIC and is not an ordinary government for Britain");
        const string start = "h1854_health_survey", works = "h1854_health_works", visits = "h1854_health_visits";
        Check(ScenarioWorldCheck.AttachMap(c, out _), "attach 1854 map");
        var reload = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(c, ""), "");
        Check(reload.Success && ScenarioWorldCheck.AttachMap(reload.Campaign, out _) &&
            reload.Campaign.NationByTag("EIC").Government == company.Government,
            "opening snapshot keeps the chartered company");
        Later(c, 210);
        Check(!DecisionCatalog.Visible(c, n, Def(start)), "before the July sitting");
        Later(c, 1);
        Prepare(c, n, start, works, visits, 60);
        var states = c.StatesOf(n).Where(s => s.Population > 0 && !s.Unclaimed).ToArray();
        Check(states.Length >= 3, "three districts available");
        foreach (var state in states) { state.Population = 0; state.Stability = .5f; }
        Refused(c, n, works, visits);
        states[0].Population = states[1].Population = 100;
        states[2].Population = 201; states[2].Stability = .49f;
        Refused(c, n, works, visits);
        states[2].Population = 200;
        Refused(c, n, works, visits);
        states[0].Stability = states[1].Stability = .49f;
        states[2].Stability = .5f; states[2].Population = 500;
        Refused(c, n, works, visits);
        states[0].Stability = .5f;
        Check(Ready(c, n, works), "both majorities, exact stability threshold");
        var capacity = n.ConstructionCapacity;
        Take(c, n, works);
        Check(n.ConstructionCapacity > capacity && !DecisionCatalog.Visible(c, n, Def(visits)), "works funded once");
    }

    private static void Ports(string id, string tag, string stem, string first, string a, string b, int offset, int wait)
    {
        var c = Open(id);
        var n = c.NationByTag(tag);
        var prefix = "h" + id + "_" + stem + "_";
        if (offset > 0)
        {
            Later(c, offset - 1);
            Check(!DecisionCatalog.Visible(c, n, Def(prefix + first)), stem + " is not available early");
            Later(c, 1);
        }
        Prepare(c, n, prefix + first, prefix + a, prefix + b, wait);
        Check(Ready(c, n, prefix + a), "both paths open in " + tag);
        Take(c, n, prefix + a);
        Check(n.DecisionAvailableDay.ContainsKey(prefix + a) && !DecisionCatalog.Visible(c, n, Def(prefix + b)), "alternative gone in " + tag);
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new Exception("FAIL mandate " + label);
        Console.WriteLine("PASS mandate " + label);
    }
}
