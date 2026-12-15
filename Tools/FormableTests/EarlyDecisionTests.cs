using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using DealOrForce.Simulation;

internal static class EarlyDecisionTests
{
    [TestSuite("--early-decisions-only", Order = 3149, IncludeInDefaultRun = false,
        Description = "Dated stories for 1619 and 1854, AI and player eligibility, country-local choices and clean scenario switches.")]
    public static void Run()
    {
        ScenarioHistory.UseBase();
        var baseline = CampaignFingerprint.Of(Campaign.CreateBootstrap(42));
        try
        {
            var early = Open("1619");
            var errors = new List<string>();
            using (var overlay = JsonDocument.Parse("""{"cooldown_days":7}"""))
                Check(!DecisionCatalog.Apply("h1619_diet_rolls", overlay.RootElement, errors) &&
                    errors.Count == 1 && DecisionCatalog.Find("h1619_diet_rolls")?.CooldownDays == 731,
                    "a bad override cannot forget a parliamentary vote while its alternatives are open");
            Story(early, "HAB", "diet", "rolls", "audit", "levy", 90);
            Story(early, "BOH", "diet", "rolls", "levy", "audit", 90);
            Story(early, "JPN", "kyoto", "edition", "school", "shops", 120);
            Check(!AgendaWorkspace.Entries(early, early.NationByTag("JPN"), AgendaWorkspace.Section.Decisions)
                .Any(e => e.Id.StartsWith("h1619_diet_", StringComparison.Ordinal)), "Kyoto never sees the Habsburg diet");

            var industrial = Open("1854");
            Check(DecisionCatalog.Find("h1619_diet_rolls") is null && !ScriptLibrary.HasScore("ai_h1619_diet_rolls"),
                "1619 choices and scores leave with the scenario");
            Story(industrial, "PRU", "ostbahn", "survey", "public", "concession", 120);
            Story(industrial, "EIC", "bombay", "petition", "supply", "training", 90);
            Open("1986");
            NoStories("1986");
        }
        finally { ScenarioHistory.UseBase(); }
        var restored = Campaign.CreateBootstrap(42);
        NoStories("2024");
        Check(CampaignFingerprint.Of(restored) == baseline, "return to 2024 restores its opening state");
    }

    private static Campaign Open(string id) =>
        ScenarioLibrary.Create(ScenarioLibrary.Find(id) ?? throw new Exception("Missing scenario " + id), 42);

    private static void NoStories(string id) =>
        Check(!DecisionCatalog.All.Any(d => d.Id.StartsWith("h1619_", StringComparison.Ordinal) ||
            d.Id.StartsWith("h1854_", StringComparison.Ordinal)) &&
            !ScriptLibrary.HasScore("ai_h1854_ostbahn_survey") && !ScriptLibrary.HasScore("ai_h1619_diet_rolls"),
            id + " has no historical choices or AI scores");

    private static void Story(Campaign c, string tag, string story, string entry, string choice, string other, int days)
    {
        var n = c.NationByTag(tag) ?? throw new Exception("Missing nation " + tag);
        var prefix = $"h{c.Date.Year}_{story}_";
        DecisionDefinition Get(string suffix) => DecisionCatalog.Find(prefix + suffix) ??
            throw new Exception("Missing decision " + prefix + suffix);
        var start = Get(entry);
        var selected = Get(choice);
        var alternate = Get(other);
        bool Ready(DecisionDefinition d) => !DecisionCatalog.IsBlocked(c, n, d) && DecisionCatalog.BlockReason(c, n, d).Length == 0;
        void Take(DecisionDefinition d) => new TakeDecisionCommand { IssuerId = n.Id, DecisionId = d.Id }.Apply(c);
        void Advance(int count) => typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!
            .SetValue(c, c.ElapsedHours + count * 24L);
        n.PoliticalPoints = 100;
        Check(start.MinimumCost == 0f && DecisionCatalog.Cost(n, start) == n.Gdp * start.GdpCostShare,
            tag + " pays its own GDP share");
        n.Treasury = 0;
        Take(start);
        Check(!n.DecisionAvailableDay.ContainsKey(start.Id) && n.PoliticalPoints == 100, tag + " unpaid action is a no-op");
        n.Treasury = Math.Max(1f, n.Gdp);
        Check(Ready(start) && ScriptLibrary.Score(c, n, start.AiWillDo) > c.Defines.AiDecisionThreshold &&
            !DecisionCatalog.Visible(c, n, selected), tag + " first step visible and scored before either branch");
        Take(start);
        Check(!Ready(start) && n.PoliticalPoints < 100 && DecisionCatalog.Visible(c, n, selected),
            tag + " first step paid once, follow-up visible");
        Advance(days - 1);
        Take(selected);
        Check(!n.DecisionAvailableDay.ContainsKey(selected.Id) && !Ready(alternate), tag + " wait applies to both branches");
        Advance(1);
        if (tag == "PRU")
        {
            n.Technologies.Remove("railways");
            Check(!Ready(selected) && !Ready(alternate), "Prussia needs railway technology");
            n.Technologies.Add("railways");
        }
        Check(Ready(selected) && Ready(alternate), tag + " both alternatives available at the deadline");
        // Leave headroom for the bounded market-access effect.
        if (choice == "supply") n.MarketAccess = .7f;
        var (cash, stability, literacy, capacity, access) =
            (n.Treasury, n.Stability, n.Literacy, n.ConstructionCapacity, n.MarketAccess);
        Take(selected);
        bool effect = choice switch
        {
            "audit" => n.Stability > stability,
            "levy" => n.Treasury > cash && n.Stability < stability,
            "school" => n.Literacy > literacy,
            "public" => n.ConstructionCapacity > capacity,
            "supply" => n.MarketAccess > access,
            _ => false
        };
        Check(effect, tag + " " + choice + " changes the promised indicators");
        var after = CampaignFingerprint.Of(c);
        Take(alternate);
        Take(selected);
        Check(n.DecisionAvailableDay.ContainsKey(selected.Id) && !DecisionCatalog.Visible(c, n, alternate) &&
            !Ready(alternate) && CampaignFingerprint.Of(c) == after, tag + " branch excludes reversal and replay");
        var date = c.Date;
        c.Date = new GameDate(date.Year + 40, 1, 1);
        Check(!DecisionCatalog.Visible(c, n, start) && !DecisionCatalog.Visible(c, n, selected),
            tag + " past the historical window");
        c.Date = date;
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new InvalidOperationException("FAIL early decisions: " + label);
        Console.WriteLine("PASS early decisions: " + label);
    }
}
