using System;
using System.Linq;
using DealOrForce.Simulation;

internal static class SecondWaveTests
{
    private sealed record Story(string Scenario, string Tag, string Other, string Seat, HistoricalDate Opens,
        int LastYear, int Wait, string Opening, string Mandate, string Alternative);

    [TestSuite("--second-wave-only", Order = 3298, IncludeInDefaultRun = false,
        Description = "France's taille and Japanese railways: calendars, votes, decisions, cabinet and replay.")]
    public static void Run()
    {
        ScenarioHistory.UseBase();
        try
        {
            Exercise(new("1619", "FRA", "NLD", "paris_fra", new(1635, 5, 19), 1644, 90,
                "h1619_taille_roll", "h1619_taille_accord", "h1619_taille_arrears"));
            Exercise(new("1854", "JPN", "GBR", "tokyo_jpn", new(1870, 1, 1), 1879, 60,
                "h1854_rail_survey", "h1854_rail_trunk", "h1854_rail_ports"));
        }
        finally { ScenarioHistory.UseBase(); }
    }

    private static void Exercise(Story s)
    {
        var seed = s.Tag == "JPN" ? 20260830 : 42;
        var c = ScenarioLibrary.Create(ScenarioLibrary.Find(s.Scenario) ?? throw new Exception(s.Scenario), seed);
        var n = c.NationByTag(s.Tag);
        var other = c.NationByTag(s.Other);
        Check(n is not null && other is not null && c.Date.Year == int.Parse(s.Scenario), s.Scenario + " opening");
        c.ConfigureSinglePlayer(other.Id); // The cabinet runs for a real AI country.
        Check(!n.IsHuman && ScenarioWorldCheck.AttachMap(c, out _) &&
            ChapterMandate.HoldsSeat(c, n, s.Seat), s.Tag + " owns " + s.Seat);
        var all = new[] { s.Opening, s.Mandate, s.Alternative };
        foreach (var id in all)
        {
            var d = Def(id);
            Check(d.Chapter is not null && d.AiWillDo == "ai_" + id && ScriptLibrary.HasScore(d.AiWillDo),
                id + " has a timed chapter and a cabinet score");
        }

        // As in ChapterMandateTests, advance the civil date AND the elapsed-day
        // counter without claiming the intervening years were simulated.
        n.Treasury = n.Gdp + 1f;
        n.PoliticalPoints = 100;
        n.PublicDebt = 0f;
        n.Stability = n.CreditConfidence = n.MarketAccess = .5f;
        foreach (var state in c.StatesOf(n)) state.Radicalism = .2f;
        Later(c, s.Opens.DayNumber - Today(c).DayNumber - 1);
        Hidden(c, n, all);
        Later(c, 1);
        Check(Today(c) == s.Opens && Ready(c, n, s.Opening), s.Opening + " opens on the exact date");
        Hidden(c, other, all);
        Hidden(c, n, s.Mandate, s.Alternative);
        var seat = CityCatalog.ProvincesOf(c.ProvinceMap)[CityCatalog.IndexOf(s.Seat)];
        var region = c.StateByMapIndex(c.ProvinceMap.ProvinceToState[seat]);
        var owner = region.NationMapIndex;
        try
        {
            region.NationMapIndex = other.MapIndex;
            Check(!Visible(c, n, s.Opening) && !Visible(c, other, s.Opening),
                s.Seat + " requires both the named country and its jurisdiction");
        }
        finally { region.NationMapIndex = owner; }

        if (s.Tag == "JPN") AdvanceJapaneseCabinet(c, n, s);
        n.PoliticalPoints = 3;
        Inert(c, n, s.Opening);
        n.PoliticalPoints = 100;
        var capacity = n.ConstructionCapacity;
        if (s.Tag == "JPN") HoldRoutineDecisions(c, n);
        Commit(c, n, s.Opening, s.Tag == "FRA" ? .0002f : .0001f, 4, cabinet: s.Tag == "JPN");
        Check(s.Tag == "FRA" ? Near(n.CreditConfidence, .504f) : Near(n.ConstructionCapacity, capacity + .005f),
            s.Opening + " applies its opening effect");
        Later(c, s.Wait - 1);
        foreach (var id in new[] { s.Mandate, s.Alternative })
            Check(Visible(c, n, id) && Def(id).Chapter.Wait(c, n) == 1 && !Ready(c, n, id),
                id + " shows the last waiting day");
        Inert(c, n, s.Mandate, s.Alternative);
        Later(c, 1);
        if (s.Tag == "FRA") Estates(c, n, s);
        else Districts(c, n, s);
        Check(Ready(c, n, s.Mandate) && Ready(c, n, s.Alternative), s.Tag + " permits either choice");
        var rows = AgendaWorkspace.Entries(c, n, AgendaWorkspace.Section.Decisions, filter: AgendaWorkspace.Filter.Ready);
        Check(rows.Take(2).Any(x => x.Id == s.Mandate) && rows.Take(2).Any(x => x.Id == s.Alternative) &&
            Def(s.Mandate).Chapter.WindowSummary(c, n).Contains(Loc.Get(Def(s.Alternative).Name)),
            s.Tag + " shows both choices and discloses the lost alternative");

        // Isolate this pair from unrelated routine decisions, using real scores
        // and the unmodified cabinet threshold for the two contenders.
        HoldRoutineDecisions(c, n);
        var before = CampaignFingerprint.Of(c);
        var fork = SaveSystem.ExportNetworkSnapshot(c, "");
        Choose(c, s, mandate: true, cabinet: false);
        var expected = CampaignFingerprint.Of(c);
        var replay = Load(fork, before, s.Tag);
        Choose(replay, s, mandate: true, cabinet: true);
        Check(CampaignFingerprint.Of(replay) == expected, s.Tag + " cabinet reproduces the manual outcome");
        var signed = Load(SaveSystem.ExportNetworkSnapshot(replay, ""), expected, s.Tag);
        Closed(signed, signed.NationByTag(s.Tag), s, s.Mandate, s.Alternative);

        var late = Load(fork, before, s.Tag);
        var debtor = late.NationByTag(s.Tag);
        Later(late, new HistoricalDate(s.LastYear - 1, 12, 31).DayNumber - Today(late).DayNumber);
        Check(Visible(late, debtor, s.Opening), s.Opening + " includes its last day");
        Later(late, 1);
        Check(!Visible(late, debtor, s.Opening), s.Opening + " closes a year before the choices");
        Later(late, new HistoricalDate(s.LastYear, 12, 31).DayNumber - Today(late).DayNumber);
        debtor.PublicDebt = debtor.Gdp * .30f;
        HoldRoutineDecisions(late, debtor);
        Check(Ready(late, debtor, s.Mandate) && Ready(late, debtor, s.Alternative),
            s.Tag + " both choices remain legal on their last day despite debt");
        Choose(late, s, mandate: false, cabinet: true);
        Later(late, 1);
        Hidden(late, debtor, all);
    }

    private static void AdvanceJapaneseCabinet(Campaign c, Nation n, Story s)
    {
        // The 1854 watch entered imperialism on day 5845, before Japan's first
        // January cabinet meeting. Set up two world signals for the real weekly
        // transition, then restore the countries' original literacy and research.
        Check(c.HistoricalEra?.Id == "industrial" && c.ElapsedDays == 5844,
            "Japan opens the railway survey while the world is industrial");
        Later(c, 1);
        var countries = c.Nations.Where(x => !x.Landless && x.Population > 0 && x.Movement is null)
            .Select(x => (Nation: x, Literacy: x.Literacy, Rail: x.Technologies.Contains("railways"))).ToArray();
        try
        {
            foreach (var row in countries)
            {
                row.Nation.Literacy = 1f;
                if (!row.Rail) row.Nation.Technologies.Add("railways");
            }
            LateModernEra.Tick(c);
        }
        finally
        {
            foreach (var row in countries)
            {
                row.Nation.Literacy = row.Literacy;
                if (!row.Rail) row.Nation.Technologies.Remove("railways");
            }
        }
        Check(Today(c) == new HistoricalDate(1870, 1, 2) && c.HistoricalEra.Id == "imperialism" &&
            c.HistoricalEra.Clock.EnteredDay == 5845 && c.HistoricalEra.ForcedCount == 0,
            "Japan reaches imperialism through the weekly gate on 2 January 1870");
        Check(Visible(c, n, s.Opening) && Ready(c, n, s.Opening) &&
            AgendaWorkspace.Entries(c, n, AgendaWorkspace.Section.Decisions, filter: AgendaWorkspace.Filter.Ready)
                .Any(row => row.Id == s.Opening), "the survey remains actionable after the era transition");
        Hidden(c, n, s.Mandate, s.Alternative);
        Later(c, (30 - (c.ElapsedDays + n.Id) % 30) % 30);
        Check(Today(c) == new HistoricalDate(1870, 1, 4) && Ready(c, n, s.Opening),
            "survey is still open on Japan's first scheduled cabinet day");
    }

    private static void Estates(Campaign c, Nation n, Story s)
    {
        n.PaymentArrears = n.DebtArrears = 0;
        n.WelfareSpending = .065f; n.EducationSpending = .05f;
        n.WarSupport = 1f; n.TaxRate = .36f; n.Inflation = .4f;
        var votes = EstateCouncil.Read(n);
        Check(votes.Towns < .5f && votes.Landholders >= .5f && votes.Clergy >= .5f,
            "France has two signatures without the towns");
        Refused(c, n, s);
        n.TaxRate = .10f; n.Inflation = .01f;
        n.WelfareSpending = n.EducationSpending = 0;
        Check(EstateCouncil.Read(n).Clergy < .5f && Ready(c, n, s.Mandate),
            "towns and landholders alone can sign the accord");
    }

    private static void Districts(Campaign c, Nation n, Story s)
    {
        var states = c.StatesOf(n).Where(x => x.Population > 0 && !x.Unclaimed).ToArray();
        Check(states.Length >= 3, "Japan has at least three voting districts");
        var people = states.Select(x => x.Population).ToArray();
        try
        {
            foreach (var state in states) { state.Population = 0; state.Stability = .5f; }
            states[0].Population = states[1].Population = 100;
            states[2].Population = 200; states[2].Stability = .49f;
            Refused(c, n, s); // Two districts, exactly half the residents.
            states[0].Stability = states[1].Stability = .49f;
            states[2].Stability = .5f; states[2].Population = 201;
            Refused(c, n, s); // A resident majority in just one district.
        }
        finally
        {
            for (var i = 0; i < states.Length; i++) { states[i].Population = people[i]; states[i].Stability = .5f; }
        }
        Check(Ready(c, n, s.Mandate), "Japan counts districts at the exact stability threshold");
    }

    private static void Refused(Campaign c, Nation n, Story s)
    {
        var row = AgendaWorkspace.Entries(c, n, AgendaWorkspace.Section.Decisions).Single(e => e.Id == s.Mandate);
        Check(row.State == AgendaWorkspace.Status.Blocked && row.Reason == Loc.Get("estates.refused") &&
            !Ready(c, n, s.Mandate) && Ready(c, n, s.Alternative) &&
            Def(s.Mandate).Chapter.ConsentSummary(c, n).Length > 0, s.Mandate + " vote fails with an alternative");
        Inert(c, n, s.Mandate);
    }

    private static void Choose(Campaign c, Story s, bool mandate, bool cabinet)
    {
        var n = c.NationByTag(s.Tag);
        var key = mandate ? s.Mandate : s.Alternative;
        var rejected = mandate ? s.Alternative : s.Mandate;
        var capacity = n.ConstructionCapacity;
        var productivity = n.Productivity;
        if (s.Tag == "FRA")
        {
            Commit(c, n, key, mandate ? .0011f : .00025f, mandate ? 9 : 4, cabinet);
            Check(Near(n.Stability, mandate ? .512f : .5f) && Near(n.CreditConfidence, mandate ? .504f : .518f) &&
                c.StatesOf(n).All(x => Near(x.Radicalism, mandate ? .192f : .206f)), key + " national and regional effects");
        }
        else
        {
            Check(c.HistoricalEra?.Id == "imperialism" && c.HistoricalEra.Clock.EnteredDay == 5845,
                key + " uses the same post-transition campaign");
            Commit(c, n, key, mandate ? .0015f : .00035f, mandate ? 10 : 5, cabinet);
            Check(Near(n.ConstructionCapacity, capacity + (mandate ? .015f : 0f)) &&
                Near(n.Productivity, productivity + (mandate ? .006f : 0f)) &&
                Near(n.MarketAccess, mandate ? .5f : .509f), key + " construction, productivity and market effects");
        }
        Closed(c, n, s, key, rejected);
    }

    private static void Closed(Campaign c, Nation n, Story s, string key, string rejected)
    {
        Check(n.DecisionAvailableDay.ContainsKey(key) && !n.DecisionAvailableDay.ContainsKey(rejected) &&
            !Visible(c, n, rejected) && !Ready(c, n, key), key + " locks the other branch");
        Inert(c, n, s.Opening, key, rejected);
    }

    private static void HoldRoutineDecisions(Campaign c, Nation n)
    {
        foreach (var d in DecisionCatalog.All)
            if (d.Chapter is null) n.DecisionAvailableDay[d.Id] = c.ElapsedDays + 1;
    }

    private static void Commit(Campaign c, Nation n, string key, float share, int points, bool cabinet)
    {
        var cash = n.Treasury;
        var political = n.PoliticalPoints;
        var cost = n.Gdp * share;
        Check(Ready(c, n, key) && DecisionCatalog.Cost(n, Def(key)) == cost, key + " quoted charge");
        if (cabinet) AiStatecraft.RunTheCabinet(c, n);
        else Take(c, n, key);
        Check(n.DecisionAvailableDay.TryGetValue(key, out var day) && day == c.ElapsedDays + 3660 &&
            n.PoliticalPoints == political - points && n.Treasury == cash - cost,
            key + (cabinet ? " cabinet" : " direct") + " pays exactly once");
    }

    private static void Hidden(Campaign c, Nation n, params string[] keys)
    {
        var list = AgendaWorkspace.Entries(c, n, AgendaWorkspace.Section.Decisions);
        Check(keys.All(id => !Visible(c, n, id) && !list.Any(e => e.Id == id)), n.Tag + " cannot see " + keys[0]);
        Inert(c, n, keys);
    }

    private static void Inert(Campaign c, Nation n, params string[] keys)
    {
        var before = CampaignFingerprint.Of(c);
        foreach (var id in keys) Take(c, n, id);
        Check(before == CampaignFingerprint.Of(c), string.Join(", ", keys) + " rejected without a state change");
    }

    private static void Take(Campaign c, Nation n, string id) =>
        new TakeDecisionCommand { IssuerId = n.Id, DecisionId = id }.Apply(c);

    private static DecisionDefinition Def(string id) =>
        DecisionCatalog.Find(id) ?? throw new Exception("Missing decision " + id);

    private static bool Visible(Campaign c, Nation n, string id) => DecisionCatalog.Visible(c, n, Def(id));

    private static bool Ready(Campaign c, Nation n, string id)
    {
        var d = Def(id);
        bool ready = !DecisionCatalog.IsBlocked(c, n, d);
        if (ready != (DecisionCatalog.BlockReason(c, n, d).Length == 0)) throw new Exception(id + " cabinet mismatch");
        return ready;
    }

    private static Campaign Load(byte[] data, ulong expected, string tag)
    {
        var result = SaveSystem.ImportNetworkSnapshot(data, "");
        Check(result.Success && ScenarioWorldCheck.AttachMap(result.Campaign, out _) &&
            CampaignFingerprint.Of(result.Campaign) == expected, tag + " snapshot with map and fingerprint");
        return result.Campaign;
    }

    private static HistoricalDate Today(Campaign c) => new(c.Date.Year, c.Date.Month, c.Date.Day);

    private static void Later(Campaign c, int days)
    {
        if (days < 0) throw new Exception("Invalid date fixture");
        var date = c.Date;
        date.Advance(days * 24);
        c.Date = date;
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, c.ElapsedHours + days * 24L);
    }

    private static bool Near(float actual, float expected) => MathF.Abs(actual - expected) < .00001f;

    private static void Check(bool success, string label)
    {
        if (!success) throw new Exception("FAIL: " + label);
        Console.WriteLine("PASS: " + label);
    }
}
