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
            Estates(Open("1619"));

            var industrial = Open("1854");
            Check(DecisionCatalog.Find("h1619_diet_rolls") is null && !ScriptLibrary.HasScore("ai_h1619_diet_rolls"),
                "1619 choices and scores leave with the scenario");
            Story(industrial, "PRU", "ostbahn", "survey", "public", "concession", 120);
            Story(industrial, "EIC", "bombay", "petition", "supply", "training", 90);
            Districts(Open("1854"));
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
            !ScriptLibrary.HasScore("ai_h1854_ostbahn_survey") && !ScriptLibrary.HasScore("ai_h1619_diet_rolls") &&
            !ScriptLibrary.HasScore("ai_h1854_districts_stops") && !ScriptLibrary.HasScore("ai_h1619_estates_joint"),
            id + " has no historical choices or AI scores");

    private static DecisionDefinition Decision(string id) =>
        DecisionCatalog.Find(id) ?? throw new Exception("Missing decision " + id);

    private static void Take(Campaign c, Nation n, string id) =>
        new TakeDecisionCommand { IssuerId = n.Id, DecisionId = id }.Apply(c);

    private static void Later(Campaign c, int days)
    {
        var date = c.Date;
        date.Advance(days * 24);
        c.Date = date;
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, c.ElapsedHours + days * 24L);
    }

    private static void Refused(Campaign c, Nation n, DecisionDefinition motion, DecisionDefinition alternative)
    {
        var before = CampaignFingerprint.Of(c);
        var row = AgendaWorkspace.Entries(c, n, AgendaWorkspace.Section.Decisions).Single(e => e.Id == motion.Id);
        Check(row.State == AgendaWorkspace.Status.Blocked && row.Reason == Loc.Get("estates.refused") &&
            DecisionCatalog.IsBlocked(c, n, motion) && !DecisionCatalog.IsBlocked(c, n, alternative),
            n.Tag + " refusal agrees with the cabinet and keeps the alternative available");
        Check(motion.Chapter.ConsentSummary(c, n).Length > 0, n.Tag + " vote shown in the card");
        Take(c, n, motion.Id);
        Check(CampaignFingerprint.Of(c) == before && !n.DecisionAvailableDay.ContainsKey(motion.Id),
            n.Tag + " refused vote and its preview leave the world unchanged");
    }

    // Let the real cabinet rank this pair without unrelated monthly business competing.
    private static void Cabinet(Campaign c, Nation n)
    {
        foreach (var d in DecisionCatalog.All)
            if (d.Chapter is null) n.DecisionAvailableDay[d.Id] = c.ElapsedDays + 1;
        AiStatecraft.RunTheCabinet(c, n);
    }

    private static void CheckClock(Campaign c, Nation n, string decision)
    {
        var clocks = n.DecisionAvailableDay;
        var expected = CampaignFingerprint.Of(c);
        clocks[decision]++;
        Check(CampaignFingerprint.Of(c) != expected, decision + " deadline alone changes the world fingerprint");
        clocks[decision]--;
        var reversed = clocks.Reverse().ToArray();
        clocks.Clear();
        foreach (var entry in reversed) clocks.Add(entry.Key, entry.Value);
        Check(CampaignFingerprint.Of(c) == expected, decision + " fingerprint ignores dictionary insertion order");
    }

    private static void Estates(Campaign c)
    {
        var joint = Decision("h1619_estates_joint");
        var farm = Decision("h1619_estates_farm");
        var court = c.NationByTag("HAB");
        var bohemia = c.NationByTag("BOH");
        using (var badRule = JsonDocument.Parse("""
            {"chapter":{"available":{"from":"1619-01-01","until":"1620-12-31"},
              "consent":{"kind":"estates","backing":"h1619_diet_audit","max_tax":15,"min_stability":0.55}}}
            """))
        {
            var errors = new List<string>();
            Check(!DecisionCatalog.Apply(joint.Id, badRule.RootElement, errors) &&
                errors.Any(e => e.Contains("consent")) && Decision(joint.Id).Chapter == joint.Chapter,
                "a malformed percentage in an overlay cannot silently remove the veto");
        }
        foreach (var n in new[] { court, bohemia })
        {
            n.Treasury = 1f;
            n.PoliticalPoints = 100;
            Check(!DecisionCatalog.Visible(c, n, joint), n.Tag + " cannot vote before the rolls");
            Take(c, n, "h1619_diet_rolls");
        }
        Later(c, 149);
        Check(DecisionCatalog.IsBlocked(c, court, joint) && DecisionCatalog.IsBlocked(c, court, farm),
            "both forms of collection wait for the hearing");
        Later(c, 1);
        court.Stability = .4f;
        court.TaxRate = .12f;
        Refused(c, court, joint, farm);
        Take(c, court, "h1619_diet_audit");
        Check(!DecisionCatalog.IsBlocked(c, court, joint) && court.Stability < .55f,
            "the audit wins landholders even with low stability");
        court.TaxRate = .16f;
        Refused(c, court, joint, farm);
        court.TaxRate = .15f;
        c.SetFeature("decisions", false);
        Take(c, court, joint.Id);
        Check(DecisionCatalog.IsBlocked(c, court, joint) && !court.DecisionAvailableDay.ContainsKey(joint.Id),
            "consent never bypasses the campaign decision switch");
        c.SetFeature("decisions", true);
        var cash = court.Treasury;
        var points = court.PoliticalPoints;
        var confidence = court.CreditConfidence;
        Take(c, court, joint.Id);
        Check(court.CreditConfidence > confidence && court.PoliticalPoints == points - 10 &&
            Math.Abs(cash - court.Treasury - DecisionCatalog.Cost(court, joint)) < .000001f &&
            !DecisionCatalog.Visible(c, court, farm), "at the tax ceiling both estates agree, cost paid once");
        var paid = CampaignFingerprint.Of(c);
        Take(c, court, farm.Id);
        Take(c, court, joint.Id);
        Check(CampaignFingerprint.Of(c) == paid, "a replay cannot switch tax systems or charge again");
        CheckClock(c, court, joint.Id);

        Take(c, bohemia, "h1619_diet_levy");
        bohemia.Stability = .4f;
        bohemia.TaxRate = .12f;
        Refused(c, bohemia, joint, farm);
        bohemia.PublicDebt = 0;
        Check(ScriptLibrary.Score(c, bohemia, joint.AiWillDo) > ScriptLibrary.Score(c, bohemia, farm.AiWillDo),
            "the cabinet would prefer the joint collection without a veto");
        cash = bohemia.Treasury;
        Cabinet(c, bohemia);
        Check(bohemia.DecisionAvailableDay.ContainsKey(farm.Id) && bohemia.Treasury > cash &&
            !DecisionCatalog.Visible(c, bohemia, joint), "another country's audit gives no vote to the Bohemian cabinet");
    }

    private static void Districts(Campaign c)
    {
        Check(ScenarioWorldCheck.AttachMap(c, out _), "Prussia uses the historical province map");
        var pru = c.NationByTag("PRU");
        var stops = Decision("h1854_districts_stops");
        var freight = Decision("h1854_districts_freight");
        pru.Treasury = 1f;
        pru.PoliticalPoints = 100;
        Take(c, pru, "h1854_ostbahn_survey");
        Later(c, 180);
        var districts = c.StatesOf(pru).Where(s => s.Population > 0).ToArray();
        Check(districts.Length > 0, "Prussia has represented districts");
        var residents = districts.Select(s => s.Population).ToArray();
        foreach (var district in districts) { district.Population = 0; district.Stability = .45f; }
        Refused(c, pru, stops, freight);
        districts[0].Population = residents[0];
        districts[0].Stability = .55f;
        Check(!DecisionCatalog.IsBlocked(c, pru, stops), "one represented district can carry the vote");
        if (districts.Length >= 2)
        {
            districts[1].Population = residents[1];
            Refused(c, pru, stops, freight);
            Check(stops.Chapter.ConsentSummary(c, pru).Contains("1/2"), "one of two districts is a tie");
        }
        for (int i = 0; i < districts.Length; i++)
        {
            districts[i].Population = residents[i];
            districts[i].Stability = .45f;
        }
        Refused(c, pru, stops, freight);
        Take(c, pru, "h1854_ostbahn_public");
        Check(!DecisionCatalog.IsBlocked(c, pru, stops) && stops.Chapter.ConsentSummary(c, pru).Contains(Fmt.Percent(.4f)),
            "a public guarantee changes each local threshold and its displayed value");
        pru.MarketAccess = .7f;
        var debt = pru.PublicDebt;
        pru.PublicDebt = pru.Gdp;
        Check(ScriptLibrary.Score(c, pru, freight.AiWillDo) > ScriptLibrary.Score(c, pru, stops.AiWillDo),
            "a heavily indebted cabinet can prefer cheaper freight yards even with a majority");
        pru.PublicDebt = debt;
        Cabinet(c, pru);
        Check(pru.DecisionAvailableDay.ContainsKey(stops.Id) && pru.MarketAccess > .7f &&
            !DecisionCatalog.Visible(c, pru, freight), "the cabinet can use the majority for local stations");
        CheckClock(c, pru, stops.Id);
        var beforeSave = CampaignFingerprint.Of(c);
        var restored = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(c, ""), "");
        Check(restored.Success && ScenarioWorldCheck.AttachMap(restored.Campaign, out _),
            "restore the vote with the historical map: " + restored.Warning);
        Check(restored.Campaign.NationByTag("PRU").DecisionAvailableDay.GetValueOrDefault(stops.Id) ==
            pru.DecisionAvailableDay[stops.Id] &&
            !DecisionCatalog.Visible(restored.Campaign, restored.Campaign.NationByTag("PRU"), freight),
            "a restored majority cannot sell the same project a second time");
        Check(CampaignFingerprint.Of(restored.Campaign) == beforeSave, "district vote keeps the full fingerprint after reload");
    }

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
