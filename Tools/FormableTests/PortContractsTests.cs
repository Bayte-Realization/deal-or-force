// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using DealOrForce.Simulation;

internal static class PortContractsTests
{
    private sealed record Choice(string Name, string Stat, float Change, float Build, float Gdp, int Points);
    private sealed record Story(string Year, string Owner, string Seat, string Port, Choice First, Choice Second)
    {
        public string Id(Choice option) => $"h{Year}_{Port}_{option.Name}";
        public string Spirit(Choice option) => $"port_{Port}_{option.Name}";
    }

    private static readonly Story Aberdeen = new("1619", "SCO", "aberdeen_gbr", "aberdeen",
        new("casks", "trade_reach", .05f, -.08f, .0003f, 5),
        new("planks", "trade_reach", -.025f, .10f, .00055f, 7));

    private static readonly Story Danzig = new("1854", "PRU", "gdansk_pol", "danzig",
        new("slips", "naval_speed", -.04f, .10f, .0001f, 7),
        new("rigging", "naval_speed", .06f, -.08f, .00008f, 6));

    [TestSuite("--port-contracts-only", IncludeInDefaultRun = false,
        Description = "Two mutually exclusive harbour contracts per early bookmark and their expiry")]
    public static void Run()
    {
        try
        {
            Modern("2024");
            Exercise(Aberdeen, Aberdeen.First);
            Exercise(Danzig, Danzig.Second);
            Exercise(Aberdeen, Aberdeen.Second);
            Exercise(Danzig, Danzig.First);
            Overlay();
            Modern("1986");
            Modern("2024");
        }
        finally
        {
            ScenarioHistory.UseBase();
            ModifierCatalog.ResetCatalog();
            DecisionCatalog.ResetCatalog();
        }
        Console.WriteLine("PASS port contracts");
    }

    private static Campaign Open(string id) =>
        ScenarioLibrary.Create(ScenarioLibrary.Find(id) ?? throw new Exception(id), 42);

    private static void Modern(string year)
    {
        var c = Open(year);
        foreach (var s in new[] { Aberdeen, Danzig })
        foreach (var option in new[] { s.First, s.Second })
        {
            var id = s.Id(option);
            Check(DecisionCatalog.Find(id) is null && !ScriptLibrary.HasScore("ai_" + id), year + " " + id);
            Check(c.Nations.All(n => n.Modifiers.All(m => m.Id != s.Spirit(option))), year + " inert definitions");
        }
    }

    private static Campaign Start(Story s)
    {
        var c = Open(s.Year);
        Check(ScenarioWorldCheck.AttachMap(c, out _), s.Year + " map");
        var n = c.NationByTag(s.Owner) ?? throw new Exception(s.Owner);
        c.ConfigureSinglePlayer(n.Id);
        n.PoliticalPoints = 100;
        Check(ChapterMandate.HoldsSeat(c, n, s.Seat), s.Seat);
        return c;
    }

    private static void Exercise(Story s, Choice option)
    {
        var c = Start(s);
        var n = c.Player;
        var chosen = Find(s.Id(option));
        var alternate = Find(s.Id(option == s.First ? s.Second : s.First));
        Eligibility(c, s, chosen);
        Check(chosen.Chapter.WindowSummary(c, n).Contains(Loc.Get(alternate.Name)), chosen.Id + " disclosed choice");
        Check(DecisionCatalog.Cost(n, chosen) == n.Gdp * option.Gdp, chosen.Id + " price");
        var cash = n.Treasury;
        var build = NationalModifiers.Of(n, "shipbuilding_speed");
        var other = NationalModifiers.Of(n, option.Stat);
        var days = Shipbuilding.BuildDays(c, n);
        Take(c, chosen);
        Check(n.Treasury == cash - n.Gdp * option.Gdp && n.PoliticalPoints == 100 - option.Points, "one debit");
        Near(NationalModifiers.Of(n, "shipbuilding_speed") - build, option.Build);
        Near(NationalModifiers.Of(n, option.Stat) - other, option.Change);
        Check((Shipbuilding.BuildDays(c, n) - days) * option.Build < 0, "actual shipyard speed");
        Check(!DecisionCatalog.Visible(c, n, alternate), "other contract closed");
        Reject(c, alternate);
        Reject(c, chosen);
        var spirit = s.Spirit(option);
        Check(n.Modifiers.Single(m => m.Id == spirit).ExpiresDay == c.ElapsedDays + 365, spirit + " deadline");
        Later(c, 364);
        ModifierSystem.Tick(c);
        Check(n.Modifiers.Any(m => m.Id == spirit), spirit + " last active day");
        Later(c, 1);
        ModifierSystem.Tick(c);
        Check(n.Modifiers.All(m => m.Id != spirit), spirit + " expiry");
        Reject(c, chosen);
        Reject(c, alternate);
        Later(c, 3650);
        Check(!DecisionCatalog.Visible(c, n, chosen), "calendar gate after the cooldown");
    }

    private static void Eligibility(Campaign c, Story s, DecisionDefinition d)
    {
        var n = c.Player;
        var other = c.Nations.First(x => x.Id != n.Id && x.Population > 0);
        Check(!DecisionCatalog.Visible(c, other, d) && !DecisionCatalog.IsBlocked(c, n, d), d.Id + " jurisdiction");
        Check(ScriptLibrary.Score(c, n, d.AiWillDo) > c.Defines.AiDecisionThreshold, d.Id + " cabinet");
        var province = CityCatalog.ProvincesOf(c.ProvinceMap)[CityCatalog.IndexOf(s.Seat)];
        var region = c.StateByMapIndex(c.ProvinceMap.ProvinceToState[province]);
        var owner = region.NationMapIndex;
        try
        {
            region.NationMapIndex = other.MapIndex;
            Check(!DecisionCatalog.Visible(c, n, d), "lost port");
            Reject(c, d);
        }
        finally { region.NationMapIndex = owner; }
        var cash = n.Treasury;
        n.Treasury = 0;
        Reject(c, d);
        n.Treasury = cash;
        n.PoliticalPoints = 0;
        Reject(c, d);
        n.PoliticalPoints = 100;
        if (d.Id == Danzig.Id(Danzig.Second)) NoFleet(c, d);
    }

    private static void NoFleet(Campaign c, DecisionDefinition d)
    {
        var ships = c.Fleets.Where(f => f.NationId == c.Player.Id).ToArray();
        var counts = ships.Select(f => f.Hulls).ToArray();
        foreach (var ship in ships) ship.Hulls = 0;
        Check(!DecisionCatalog.Visible(c, c.Player, d), "no squadron to refit");
        Reject(c, d);
        for (int i = 0; i < ships.Length; i++) ships[i].Hulls = counts[i];
    }

    private static void Overlay()
    {
        var c = Start(Aberdeen);
        var id = Aberdeen.Id(Aberdeen.First);
        var errors = new List<string>();
        using var tooShort = JsonDocument.Parse("""{"cooldown_days":365}""");
        Check(!DecisionCatalog.Apply(id, tooShort.RootElement, errors) && errors.Count == 1, "reject short overlay");
        errors.Clear();
        using var price = JsonDocument.Parse("""{"gdp_cost_share":0.0007}""");
        Check(DecisionCatalog.Apply(id, price.RootElement, errors), "override price without replacing chapter");
        Check(ModifierCatalog.Load("""
            {"port_aberdeen_casks":{"days":17,"modifiers":{"trade_reach":0.02,"shipbuilding_speed":-0.03}}}
            """, errors) && errors.Count == 0, "override modifier in the last layer");
        var n = c.Player;
        var cash = n.Treasury;
        Take(c, Find(id));
        Check(n.Treasury == cash - n.Gdp * .0007f, "overlay price");
        Check(n.Modifiers.Single(m => m.Id == Aberdeen.Spirit(Aberdeen.First)).ExpiresDay == c.ElapsedDays + 17,
            "definition controls duration");
        Reject(c, Find(Aberdeen.Id(Aberdeen.Second)));
        ModifierCatalog.ResetCatalog();
    }

    private static DecisionDefinition Find(string id) => DecisionCatalog.Find(id) ?? throw new Exception(id);

    private static void Take(Campaign c, DecisionDefinition d) =>
        new TakeDecisionCommand { IssuerId = c.Player.Id, DecisionId = d.Id }.Apply(c);

    private static void Reject(Campaign c, DecisionDefinition d)
    {
        var before = CampaignFingerprint.Of(c);
        Take(c, d);
        Check(CampaignFingerprint.Of(c) == before, d.Id + " blocked without effects");
    }

    private static void Later(Campaign c, int days)
    {
        var date = c.Date;
        date.Advance(days * 24);
        c.Date = date;
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, c.ElapsedHours + days * 24L);
    }

    private static void Near(float actual, float expected) =>
        Check(MathF.Abs(actual - expected) < .00001f, $"{actual} vs {expected}");

    private static void Check(bool success, string label)
    {
        if (!success) throw new Exception("Port contract " + label);
    }
}
