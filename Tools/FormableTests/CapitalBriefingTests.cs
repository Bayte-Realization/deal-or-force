// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Shell;

internal static class CapitalBriefingTests
{
    [TestSuite("--capital-briefing-only", Order = 3487, IncludeInDefaultRun = false,
        Description = "Three capitals, overlapping wars, read marks, separate seats and live inbox offers.")]
    public static void Run()
    {
        var old = Loc.Language;
        try
        {
            foreach (var language in new[] { "english", "russian" })
            {
                Loc.Language = language;
                Crisis();
                Review();
                BattleScore();
            }
        }
        finally { Loc.Language = old; }
    }

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new Exception("Capital briefing: " + detail);
        Console.WriteLine("PASS capital briefing: " + detail);
    }

    private static Campaign Fixture()
    {
        var world = new Campaign(20261228) { ScenarioId = "capital_test" };
        const int width = 112, height = 32;
        var states = new ushort[width * height];
        var owners = new ushort[states.Length];
        foreach (var tag in new[] { "ALP", "BAY", "COR", "DUN", "EST", "FOX" })
        {
            var n = world.AddNation(new Nation { Tag = tag, Name = tag, MapIndex = 611 + world.Nations.Count,
                Population = 4_000_000, Gdp = 100, Treasury = 100, Stability = .8f });
            for (var k = 0; k < 4; k++)
            {
                var j = 4 * n.Id + k;
                world.States.Add(new ScenarioState { Id = "reg" + j, Name = "Bank " + k, MapIndex = 5001 + j,
                    NationMapIndex = n.MapIndex, NationId = tag, Population = 1_000_000, Stability = .8f });
                for (int y = 8; y < 24; y++)
                    for (int x = 8 + 4 * j; x < 12 + 4 * j; x++)
                    {
                        states[y * width + x] = (ushort)(5001 + j);
                        owners[y * width + x] = (ushort)n.MapIndex;
                    }
            }
        }
        world.AttachProvinceTopology(ProvinceTopology.Build(states, owners, width, height, _ => false));
        foreach (var n in world.Nations)
        {
            n.CapitalStateMapIndex = 5002 + 4 * n.Id;
            n.CapitalProvinceId = world.ProvinceMap.ProvincesOfState(n.CapitalStateMapIndex)[0];
        }
        for (int i = 0; i < 4; i++)
            world.Wars.Add(new StrategicWar { Id = 401 + i, Name = "Front " + i, AttackerId = i == 3 ? 4 : 3,
                DefenderId = i % 3, WarScore = 12f + i });
        world.Wars[^1].Join(3, attacking: true);
        world.SetPlayer(-1);
        world.ObserverMode = true;
        return world;
    }

    private static void BattleScore()
    {
        var c = Fixture();
        var war = c.Wars.Single(w => w.Id == 404);
        c.ObserverMode = false;
        c.ConfigureSinglePlayer(3); // Attacking ally, not party leader 4.
        WarScoreBadge Read()
        {
            var sheet = ShellAlerts.BuildSnapshot(c, c.Player, true, false, moreOpen: true);
            return sheet.Alerts.Concat(sheet.Rest).Single(a => a.Id == "war:404").Score;
        }
        var amount = Fmt.Pc("+58%");
        war.WarScore = 58;
        var ours = Read();
        Check(ours.Advantage == 58 && ours.Text == Loc.Format("war.badge.ours", amount), "attacking ally sees its lead");
        var before = WarScoreBadge.Revision(c, c.Player);
        war.WarScore = -58;
        Check(WarScoreBadge.Revision(c, c.Player) != before, "a reversal is visible on the same day");
        var theirs = Read();
        Check(theirs.Advantage == -58 && theirs.Text == Loc.Format("war.badge.theirs", amount), "ally sees the opposing lead");
        Check(WarScoreBadge.Read(c, war, c.Nations[0]) == ours, "defender sees its own lead");
        var observer = WorldMatters.Read(c).Single(x => x.Route == "Wars" && x.TargetId == war.Id);
        Check(ShellAlerts.WorldRow(observer).Score.Text == "ALP " + amount, "observer sees the leading side");
        war.WarScore = -.02f;
        var even = Read();
        Check(even.Advantage == 0 && even.Text == Loc.Get("war.badge.even"), "a narrow margin never reads enemy +0");
    }

    private static void Review()
    {
        var c = Fixture();
        c.ObserverMode = false;
        c.ConfigureSinglePlayer(0);
        var claimant = c.Nations[3];
        claimant.SecededFromId = 0;
        var war = c.Wars[0];
        war.CivilConflict = true;
        war.Justification = "uprising";
        foreach (var state in new[] { 5002, 5003 })
            foreach (var p in c.ProvinceMap.ProvincesOfState(state)) c.ProvinceController[p] = (ushort)claimant.MapIndex;
        var marks = new CapitalReadMarks();
        ShellAlertEntry On(int day)
        {
            typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, day * 24L);
            var view = ShellAlerts.BuildSnapshot(c, c.Player, false, false, confirmations: marks);
            return view.Alerts.Concat(view.Rest).Single(a => a.Id == "war:401");
        }
        var first = On(2);
        marks.Confirm(first, 2);
        var closer = On(3);
        Check(first.DaysRemaining == 2 && closer.DaysRemaining == 1 && closer.ConfirmedDay == 2,
            "a countdown to the same takeover review keeps its mark");
        var following = On(4);
        Check(following.DaysRemaining == 7 && !following.IsViewed, "a different review reopens the warning");
    }

    private static void Crisis()
    {
        var c = Fixture();
        var red = c.Nations[0];
        void Day(int day) => typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, day * 24L);
        void Hold(int nation, int offset, int by)
        {
            foreach (var p in c.ProvinceMap.ProvincesOfState(5001 + 4 * nation + offset))
                c.ProvinceController[p] = (ushort)c.Nations[by].MapIndex;
        }
        var seen = new CapitalReadMarks();
        ShellAlertSnapshot Watch(bool more = false) => ObserverModeUiTests.BuildWorldObserverSnapshot(c, true, more, seen);
        static ShellAlertEntry[] Rows(ShellAlertSnapshot s) => s.Alerts.Concat(s.Rest).ToArray();
        ShellAlertEntry City(int id) => Rows(Watch()).Single(a => a.Id == "obs_capital:" + id);
        static bool RepeatsWar(ShellAlertSnapshot sheet)
        {
            var topics = Rows(sheet).Where(a => a.Route == CampaignAlertRoute.War).Select(a => a.TopicKey).ToHashSet();
            return sheet.OutlinerGroups.SelectMany(g => g.Rows).Any(r => topics.Contains(r.TopicKey));
        }
        Day(11);
        for (int n = 0; n < 3; n++) Hold(n, 2, 3);
        var fp = CampaignFingerprint.Of(c);
        var rng = c.Random.State;
        var sheet = Watch();
        var places = Rows(sheet).Where(a => a.Capital.Active).ToArray();
        Check(places.Length == 3 && places.All(a => a.RouteKind == "Place" && a.TargetId == a.Capital.Country) &&
            places.Select(a => a.TargetId).Distinct().Count() == 3, "overlapping wars leave three independent map links");
        Check(RepeatsWar(sheet) && !RepeatsWar(Watch(true)) && RepeatsWar(Watch()) &&
            Rows(Watch(true)).Count(a => a.RouteKind == "Wars") == 4, "only an expanded overflow replaces matching Watching links");
        seen.Confirm(City(0), c.ElapsedDays);
        Check(City(0).IsViewed && !City(1).IsViewed && !City(2).IsViewed && fp == CampaignFingerprint.Of(c) &&
            rng == c.Random.State, "acknowledging one city changes only that local mark");
        Day(12);
        var language = Loc.Language;
        Loc.Language = language == "english" ? "russian" : "english";
        Check(City(0).ConfirmedDay == 11, "a continuing report retains the actual read date through translation and a day change");
        Loc.Language = language;
        seen.Confirm(City(0), c.ElapsedDays);
        Check(City(0).ConfirmedDay == 12, "opening it again replaces the previous confirmation");
        Hold(0, 1, 3);
        Check(!City(0).IsViewed && City(0).Severity == ShellAlertSeverity.Critical, "a fall is new and remains critical");
        seen.Confirm(City(0), c.ElapsedDays);
        Hold(0, 1, 4);
        Check(!City(0).IsViewed, "a different occupier reopens the warning");
        Hold(0, 1, 0);
        seen.Confirm(City(0), c.ElapsedDays);
        Hold(0, 2, 0);
        Check(!Rows(Watch()).Any(a => a.Id == "obs_capital:0"), "relief removes this city");
        Hold(0, 2, 3);
        Check(!City(0).IsViewed, "the same enemy returning on the same day is a fresh report");

        seen.Clear();
        c.ObserverMode = false;
        c.ConfigureSinglePlayer(red.Id);
        var agreement = CampaignDiplomacy.Get(c, 5, red.Id);
        agreement.AgreementOfferedBy = 5;
        agreement.AgreementOfferedDay = c.ElapsedDays;
        c.PendingEvents.Add(new PendingCampaignEvent { Id = 600, NationId = 0, Title = "Decision", ExpiresDay = 15 });
        c.PendingEvents.Add(new PendingCampaignEvent { Id = 601, NationId = 1, Title = "Decision", ExpiresDay = 16 });
        var ordinary = new HashSet<string> { "war:401", "war:404" };
        var hidden = new CampaignAlertSnoozes();
        void Hide(ShellAlertEntry row) => hidden.Hide(new CampaignAlert(row.Id, CampaignAlertGroup.Should,
            row.Title, row.Summary, row.Route, row.TargetId), c.ElapsedDays, 7, row.Capital);
        ShellAlertSnapshot Play(bool more = true) => ShellAlerts.BuildSnapshot(c, red, true, false,
            viewedIds: ordinary, snoozes: hidden, moreOpen: more, confirmations: seen);
        var live = Rows(Play());
        var own = live.Single(a => a.Capital.Active);
        Check(!own.IsViewed && own.Route == CampaignAlertRoute.War && live.Count(a => a.Route == CampaignAlertRoute.War) == 2 &&
            live.Any(a => a.Id == "war:404" && !a.Capital.Active && a.Why.Contains("15")) &&
            !RepeatsWar(Play()), "one warning and both real wars with their own scores and routes");
        seen.Confirm(own, c.ElapsedDays);
        Check(Rows(Play()).Single(a => a.Capital.Active).IsViewed, "the player sees the confirmation on the correct war");
        var letters = new List<PlayerLetter>();
        PlayerCorrespondence.Read(c, 0, letters);
        Check(live.Any(a => a.Id == "event:600") && !live.Any(a => a.Id == "event:601") &&
            letters.Any(p => p.Kind == LetterKind.Agreement && p.From == 5 && p.Issued == 12) &&
            letters.Any(p => p.Kind == LetterKind.Event && p.Id == 600) && !letters.Any(p => p.Id == 601),
            "a live agreement and a decision addressed to this player remain actionable");
        Hold(0, 2, 0);
        Check(!Rows(Play()).Any(a => a.Capital.Active), "peace around the capital ends its episode without ending the war");
        Hide(Rows(Play()).Single(a => a.Id == "war:401"));
        Day(13);
        Check(!Rows(Play()).Any(a => a.Id == "war:401") &&
            !Play(false).OutlinerGroups.SelectMany(g => g.Rows).Any(r => r.TopicKey == "war:401"),
            "an unchanged hidden report stays off the sheet and watch list");
        Hold(0, 2, 3);
        var renewed = Rows(Play()).Single(a => a.Capital.Active);
        Check(!renewed.IsViewed && renewed.Id == "war:401" && hidden.Count == 0,
            "neither an old war mark nor a snooze hides a renewed threat");
        Hide(renewed);
        Day(14);
        Check(!Rows(Play()).Any(a => a.Capital.Active) && hidden.Count == 1,
            "the same hidden warning stays quiet even if a second war shares its enemy");
        Hold(0, 1, 3);
        var lost = Rows(Play()).Single(a => a.Capital.Active);
        Check(lost.Id == renewed.Id && lost.Capital.Distance == 0 && !lost.IsViewed && hidden.Count == 0,
            "capture overrides the earlier warning's snooze");
        Hide(lost);
        Hold(0, 1, 0);
        Hold(0, 2, 0);
        Check(!Rows(Play()).Any(a => a.Capital.Active) && hidden.Count == 0, "relief retires the hidden episode");
        Hold(0, 1, 3);
        Check(Rows(Play()).Any(a => a.Capital.Active && !a.IsViewed), "a second occupation reappears within seven days");
        c.ObserverMode = true;
        seen.Clear();
        Check(PlayerCorrespondence.Read(c, 0) == 0 && Rows(Watch(true)).All(a => a.Id.StartsWith("obs_", StringComparison.Ordinal)) &&
            !City(0).IsViewed, "a watcher receives neither private letters nor the player's confirmations");
    }
}
