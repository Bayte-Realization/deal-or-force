using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Shell;

/// <summary>
/// Which three matters stand under the date, and why: the ranking on numbers made up here, the
/// reading of a small made-up world, and that nothing is lost behind the "more" row. For a watcher,
/// that the list is the world's and never a played country's.
/// </summary>
static class ThreeMattersTests
{
    static void Check(bool ok, string note)
    { if (!ok) throw new Exception("three matters: " + note); Console.WriteLine("PASS three matters: " + note); }

    static string Repo => Path.GetFullPath(Path.Combine(GameDataLoader.DataFolder(), ".."));
    static string Source(string relative) => File.ReadAllText(Path.Combine(Repo, relative));

    [TestSuite("--three-matters-only", Order = 2810,
        Description = "The three matters under the date: ranking, reasons, the more row, the watcher's world and the shell switch")]
    public static void Run()
    {
        AttentionTable.ResetCatalog();
        InterfaceSkin.ResetCatalog();
        Ranking();
        Tables();
        Player();
        Everything();
        Capital();
        World();
        Watcher();
        Shells();
        Localization();
    }

    static MatterWeights Weights(float deadlineBoost = 1f, float freshBoost = 0f) => new()
    {
        Floor = 0.5f, DeadlineDays = 20f, DeadlineBoost = deadlineBoost, FreshBoost = freshBoost, DefaultStake = 10f,
        Stakes = new Dictionary<string, float> { ["war"] = 60f, ["war.losing"] = 100f, ["deal"] = 40f, ["idle"] = 20f }
    };

    static void Ranking()
    {
        var w = Weights();
        Check(MathF.Abs(MatterRanking.Score(new("a", "deal", 0f), w) - 20f) < 1e-4f, "the mildest case still carries the floor's share of its stake");
        Check(MathF.Abs(MatterRanking.Score(new("a", "deal", 1f), w) - 40f) < 1e-4f, "the worst case carries the whole of it");
        Check(MathF.Abs(MatterRanking.Score(new("a", "deal", 1f, 0), w) - 80f) < 1e-4f, "a deadline that is today adds the whole boost");
        Check(MathF.Abs(MatterRanking.Score(new("a", "deal", 1f, 10), w) - 60f) < 1e-4f, "one half way off adds half of it");
        Check(MathF.Abs(MatterRanking.Score(new("a", "deal", 1f, 400), w) - 40f) < 1e-4f, "one far off adds nothing, and never takes away");
        Check(MathF.Abs(MatterRanking.Score(new("a", "war.even", 1f), w) - 60f) < 1e-4f, "a kind with no line of its own takes its family's stake");
        Check(MathF.Abs(MatterRanking.Score(new("a", "unheard", 1f), w) - 10f) < 1e-4f, "and a kind nobody wrote down takes the default");
        Check(MatterRanking.Score(new("a", "deal", float.NaN), w) == MatterRanking.Score(new("a", "deal", 0f), w) &&
              MatterRanking.Score(new("a", "deal", 7f), w) == MatterRanking.Score(new("a", "deal", 1f), w),
            "a severity that is no share at all is read as one");
        var fresh = Weights(freshBoost: 0.5f);
        Check(MathF.Abs(MatterRanking.Score(new("a", "deal", 1f, -1, 1f), fresh) - 60f) < 1e-4f, "news adds its boost while it is new");

        var matters = new[]
        {
            new Matter("idle", "idle", 1f), new Matter("deal:far", "deal", 0.5f, 15), new Matter("deal:near", "deal", 0.5f, 2),
            new Matter("war:1", "war.losing", 0.8f), new Matter("war:2", "war.even", 0.4f)
        };
        var order = MatterRanking.Rank(matters, m => m, w).Select(m => m.Id).ToArray();
        Check(string.Join(" ", order) == "war:1 deal:near war:2 deal:far idle", "costliest first, the nearer deadline before the farther: " + string.Join(" ", order));
        foreach (var shuffled in new[] { matters.Reverse().ToArray(), matters.OrderBy(m => m.Id, StringComparer.Ordinal).ToArray() })
            Check(MatterRanking.Rank(shuffled, m => m, w).Select(m => m.Id).SequenceEqual(order), "the order does not depend on the order they were read in");
        Check(MatterRanking.Rank(matters, m => m, w).Count == matters.Length, "nothing is dropped");
        var tie = new[] { new Matter("b", "deal", 1f), new Matter("a", "deal", 1f), new Matter("c", "deal", 1f, 400) };
        Check(string.Join(" ", MatterRanking.Rank(tie, m => m, w).Select(m => m.Id)) == "c a b", "a tie goes to the dated one, then by name, and never flickers");
    }

    static void Tables()
    {
        var player = MatterWeights.Player;
        var world = MatterWeights.World;
        Check(player.Stakes.Count > 40 && world.Stakes.Count >= 12, "the game's own stakes are loaded for a player and for a watcher");
        Check(player.Stakes.Values.Concat(world.Stakes.Values).All(v => v is >= 0f and <= 100f), "every stake is 0 to 100");
        Check(player.StakeOf("war.losing") > player.StakeOf("construction_frozen") && player.StakeOf("construction_frozen") > player.StakeOf("available_decisions") &&
              player.StakeOf("available_decisions") > player.StakeOf("cabinet_vacancies"),
            "a war being lost costs more than stopped building, that more than a decision waiting, that more than an empty post");
        Check(player.StakeOf("ultimatum") > player.StakeOf("deal"), "an ultimatum costs more to leave than an offer");
        var kinds = AttentionTable.Words("world_events").Values.Distinct().ToArray();
        Check(kinds.Length > 0 && kinds.All(k => world.Stakes.ContainsKey(k)), "every kind of world event has a stake");
        Check(AttentionTable.Words("world_events").Keys.Concat(AttentionTable.Words("director_events").Keys).All(k => Loc.Has("chronicle." + k) || k.StartsWith("organization_", StringComparison.Ordinal)),
            "and every line of the chronicle named there is one the chronicle can say");

        var before = AttentionTable.Revision;
        using (var mod = System.Text.Json.JsonDocument.Parse("{\"player_stakes\":{\"deal\":99,\"mod.matter\":12},\"player\":{\"floor\":0.1},\"nonsense\":4}"))
        {
            var errors = new List<string>();
            AttentionTable.Merge(mod.RootElement, errors);
            Check(errors.Count == 1 && AttentionTable.Revision > before, "a mod's mistake is reported and the rest of its file still read");
        }
        Check(MatterWeights.Player.StakeOf("deal") == 99f && MatterWeights.Player.StakeOf("mod.matter") == 12f &&
              MatterWeights.Player.Floor == 0.1f && MatterWeights.Player.StakeOf("war.losing") == player.StakeOf("war.losing"),
            "a mod changes one line and adds another without restating the table");
        AttentionTable.ResetCatalog();
        Check(MatterWeights.Player.StakeOf("deal") == 40f, "and the game's own comes back with it gone");
    }

    // ---- a made-up world ------------------------------------------------------------------------

    // A strip of eight columns, one province a column, two regions a country: columns 1-4 are Red's
    // (capital in column 2), columns 5-8 Blue's (capital in column 7).
    static Campaign Strip(out Nation red, out Nation blue, int player = 0)
    {
        var c = new Campaign(20261201) { ScenarioId = "three_matters_fixture" };
        red = c.AddNation(new Nation { Tag = "TMR", Name = "Red", MapIndex = 601, Population = 9_000_000, Gdp = 300, Treasury = 100, Stability = .6f });
        blue = c.AddNation(new Nation { Tag = "TMB", Name = "Blue", MapIndex = 602, Population = 3_000_000, Gdp = 90, Treasury = 60, Stability = .6f });
        const int width = 64, height = 32, strip = 8;
        var regionOf = new ushort[width * height];
        var ownerOf = new ushort[width * height];
        for (var y = 8; y < 24; y++)
            for (var x = 8; x < 8 + strip * 4; x++)
            {
                var column = (x - 8) / 4;
                regionOf[y * width + x] = (ushort)(5001 + column);
                ownerOf[y * width + x] = (ushort)(column < 4 ? 601 : 602);
            }
        for (var i = 0; i < strip; i++)
            c.States.Add(new ScenarioState { Id = "tm_" + i, Name = "Region " + i, MapIndex = 5001 + i, NationMapIndex = i < 4 ? 601 : 602,
                NationId = i < 4 ? "TMR" : "TMB", Population = 1_000_000, Stability = .6f });
        c.AttachProvinceTopology(ProvinceTopology.Build(regionOf, ownerOf, width, height, _ => false));
        if (player >= 0) c.ConfigureSinglePlayer(player); else { c.SetPlayer(-1); c.ObserverMode = true; }
        c.Wars.Clear();
        c.PendingEvents.Clear();
        return c;
    }

    static int ProvinceIn(Campaign c, int column) => c.ProvinceMap.ProvincesOfState(5001 + column)[0];

    static void Seat(Campaign c, Nation n, int column)
    {
        n.CapitalProvinceId = ProvinceIn(c, column);
        n.CapitalStateMapIndex = 5001 + column;
        (n.CapitalLatitude, n.CapitalLongitude) = c.ProvinceMap.CenterOf(n.CapitalProvinceId);
    }

    static void Take(Campaign c, int column, Nation by)
    { foreach (var province in c.ProvinceMap.ProvincesOfState(5001 + column)) c.ProvinceController[province] = (ushort)by.MapIndex; }

    static StrategicWar Fight(Campaign c, Nation attacker, Nation defender, float score = 0f)
    {
        var war = new StrategicWar { Id = c.Wars.Count + 1, Name = "Strip war", AttackerId = attacker.Id, DefenderId = defender.Id,
            StartedDay = c.ElapsedDays, WarScore = score };
        c.Wars.Add(war);
        Warfare.OpenWars(c);
        return war;
    }

    [TestSuite("--takeover-alert-only", Order = 2811, IncludeInDefaultRun = false,
        Description = "A live claim on the government, its next review and the existing war row.")]
    static void GovernmentAlerts()
    {
        var old = Loc.Language;
        try
        {
            foreach (var language in new[] { "english", "russian" })
            {
                Loc.Language = language;
                var c = Strip(out var red, out var blue);
                Seat(c, red, 1);
                var war = Fight(c, blue, red);
                blue.SecededFromId = red.Id;
                war.CivilConflict = true;
                war.Justification = "uprising";
                var id = "war:" + war.Id;
                CampaignAlert Alert() => CampaignAlerts.Read(c, red).Single(a => a.Id == id);
                ShellAlertSnapshot Sheet(CampaignAlertSnoozes hidden = null) =>
                    ShellAlerts.BuildSnapshot(c, red, false, false, snoozes: hidden);
                void Day(int day) => typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, day * 24L);
                Day(3);
                Take(c, 1, blue);
                Check(Alert().GovernmentReviewDays == 0, "losing the city alone is still an ordinary war alert");
                Take(c, 2, blue);
                var fp = CampaignFingerprint.Of(c);
                var random = c.Random.State;
                var sheet = Sheet();
                var row = sheet.Alerts.Single(a => a.Id == id);
                Check(row.Title.Contains(language == "english" ? "Government at risk" : "смены власти") &&
                      row.Why.Contains(blue.DisplayName) && (row.Title + row.Why).Contains(language == "english" ? "Retake the capital" : "Верните столицу"),
                    language + " identifies the challenger and the control that stops it");
                Check(row.Route == CampaignAlertRoute.War && row.TargetId == war.Id &&
                      row.DaysRemaining == 1 && row.DeadlineLabel == ShellAlerts.FormatDeadline(1) &&
                      !sheet.Rest.Any(a => a.Id == id) && row.Snoozable,
                    "one row opens the actual war with the next review in one day");
                var hidden = new CampaignAlertSnoozes();
                hidden.Hide(Alert(), c.ElapsedDays, 7);
                var muted = Sheet(hidden);
                Check(!muted.Alerts.Concat(muted.Rest).Any(a => a.Id == id) && Sheet().Alerts.Any(a => a.Id == id),
                    "hiding the warning belongs to this view");
                Check(!ShellAlerts.BuildSnapshot(c, red, false, false, observer: true).Alerts.Any() &&
                      CampaignAlerts.Read(c, blue).All(a => a.GovernmentReviewDays == 0),
                    "observers and the other side do not get the seat's warning");
                Check(CampaignFingerprint.Of(c) == fp && c.Random.State == random, "repeated reviews never play or sign a turn");
                Day(4);
                Check(Alert().GovernmentReviewDays == 7, "the next completed-day warning uses the following week");
                Day(10);
                Check(Sheet(hidden).Alerts.Any(a => a.Id == id && a.DaysRemaining == 1),
                    "a hidden matter returns on time");
                Take(c, 1, red);
                Check(Alert().GovernmentReviewDays == 0, "recovering the city withdraws the warning");
                Take(c, 1, blue);
                Take(c, 3, blue);
                Take(c, 0, blue);
                c.Armies.Clear();
                Check(Alert().GovernmentReviewDays == 0, "no instruction to fight after every position and formation is gone");
                Take(c, 0, red);
                var patron = c.AddNation(new Nation { Tag = "TMP", Name = "Patron", MapIndex = 603, Population = 10_000 });
                war.AttackerId = patron.Id;
                war.AttackerAllies.Add(blue.Id);
                c.MarkWarsChanged();
                Check(Alert().GovernmentReviewDays == 0, "a junior cannot create a deadline through an unrelated war");
                war.AttackerAllies.Clear();
                war.AttackerId = blue.Id;
                c.MarkWarsChanged();
                Check(Alert().GovernmentReviewDays == 1, "an eligible direct challenge still has a deadline");
                Day(11);
                Factions.Tick(c);
                Check(war.Ended && war.WinnerId == blue.Id && !CampaignAlerts.Read(c, red).Any(a => a.Id == id),
                    "the next simulation review settles the same claim and removes its row");
            }
            TakeoverSeats();
            VisibleSupport();
        }
        finally { Loc.Language = old; }
    }

    static void VisibleSupport()
    {
        var c = Strip(out var red, out var blue);
        Seat(c, red, 1);
        blue.SecededFromId = red.Id;
        var ally = c.AddNation(new Nation { Tag = "TXA", Name = "Partner", MapIndex = 603, Population = 10_000 });
        var war = Fight(c, blue, red);
        war.CivilConflict = true;
        war.Justification = "uprising";
        war.DefenderAllies.Add(ally.Id);
        c.MarkWarsChanged();
        c.FeatureOverrides["intelligence"] = true;
        c.Armies.Clear();
        for (var i = 0; i < 4; i++) Take(c, i, blue);
        bool Warned() => CampaignAlerts.Read(c, red).Any(a => a.GovernmentReviewDays > 0);

        ally.FightersGoneToGround[5001] = 18_000f;
        Check(Partisans.DetachmentsInHiding(c, ally) > 0, "the partner has a real hidden detachment");
        Check(!Warned(), "allied reserves remain private");
        var unit = new Army { Id = 72, NationId = ally.Id, ProvinceId = ProvinceIn(c, 7), Strength = 1f, Divisions = 1 };
        c.Armies.Add(unit);
        CampaignIntel.Invalidate(c);
        Check(!CampaignIntel.CanSeeArmy(c, red.Id, unit) && !Warned(), "an unseen allied formation cannot switch the warning on");
        red.IntelNetworks[blue.Id] = 1f;
        CampaignIntel.Invalidate(c);
        var fp = CampaignFingerprint.Of(c);
        var random = c.Random.State;
        Check(CampaignIntel.CanSeeArmy(c, red.Id, unit) && Warned() && Warned() &&
              CampaignFingerprint.Of(c) == fp && c.Random.State == random,
            "visible support can still help without spending a turn");
        red.IntelNetworks.Clear();
        CampaignIntel.Invalidate(c);
        Check(!Warned(), "losing sight of the formation restores the ordinary alert");
        red.FightersGoneToGround[5001] = 18_000f;
        Check(Warned(), "the player can still see the warning with their own reserve");
    }

    static void TakeoverSeats()
    {
        var c = Strip(out var red, out var blue);
        Seat(c, red, 1);
        for (var i = 0; i < 6; i++)
        {
            var ally = c.AddNation(new Nation { Tag = "TX" + i, Name = "Other " + i, MapIndex = 603 + i, Population = 10_000 });
            Fight(c, ally, red);
        }
        var challenge = Fight(c, blue, red);
        blue.SecededFromId = red.Id;
        challenge.CivilConflict = true;
        challenge.Justification = "uprising";
        Take(c, 1, blue);
        Take(c, 2, blue);
        c.MarkWarsChanged();
        var rows = CampaignAlerts.Read(c, red).Where(a => a.Route == CampaignAlertRoute.War).ToArray();
        Check(rows.Length == 6 && rows.Single(a => a.GovernmentReviewDays > 0).TargetId == challenge.Id,
            "a seventh war with an imminent change of government fits the six-row limit");
        var other = Strip(out var first, out var second);
        Seat(other, first, 1);
        Fight(other, second, first);
        Take(other, 1, second);
        Check(CampaignAlerts.Read(other, first).All(a => a.GovernmentReviewDays == 0),
            "another campaign sharing the same seat numbers does not inherit the warning");
        c.AddHumanSeat(blue.Id);
        c.NextSeat();
        Check(c.Player == blue && CampaignAlerts.Read(c, red).All(a => a.GovernmentReviewDays == 0),
            "a hotseat switch hides the previous player's alert");
        c.NextSeat();
        Check(c.Player == red && CampaignAlerts.Read(c, red).Count(a => a.GovernmentReviewDays > 0) == 1,
            "the warning is live again on the original seat");
    }

    static void Player()
    {
        var c = Strip(out var red, out var blue);
        Seat(c, red, 1); Seat(c, blue, 6);
        var fp = CampaignFingerprint.Of(c);
        var random = c.Random.State;
        var war = Fight(c, blue, red, score: 45f);
        var losing = PlayerMatters.Of(c, red, new CampaignAlert("war:" + war.Id, CampaignAlertGroup.Important, "War in progress", "x", CampaignAlertRoute.War, war.Id), -1);
        Check(losing.Matter.Key == "war.losing" && losing.Matter.Severity > 0.6f, $"a war the attacker is winning is one the defender is losing ({losing.Matter})");
        Check(losing.Title != "War in progress" && losing.Why.Contains("45"), $"it goes by its own name and says the score: {losing.Title} / {losing.Why}");
        var winning = PlayerMatters.Of(c, blue, losing.Alert, -1);
        Check(winning.Matter.Key == "war.winning", "and the other side reads the same war as won");
        war.WarScore = 3f;
        Check(PlayerMatters.Of(c, red, losing.Alert, -1).Matter.Key == "war.even", "a war nobody is winning is neither");
        Take(c, 3, blue);
        var danger = PlayerMatters.Of(c, red, losing.Alert, -1);
        Check(danger.Matter.Key == "war.capital_danger" && danger.Why.Contains("2"), $"an enemy two provinces from the capital is said before the score: {danger.Why}");
        Take(c, 1, blue);
        Check(PlayerMatters.Of(c, red, losing.Alert, -1).Matter.Key == "war.capital_lost", "and a capital taken before that");
        Check(MatterRanking.Score(PlayerMatters.Of(c, red, losing.Alert, -1).Matter, MatterWeights.Player) >
              MatterRanking.Score(losing.Matter, MatterWeights.Player) &&
              MatterRanking.Score(losing.Matter, MatterWeights.Player) > MatterRanking.Score(winning.Matter, MatterWeights.Player),
            "the worse the war stands, the more it counts");

        c.Wars.Clear();
        foreach (var column in new[] { 1, 3 }) Take(c, column, red);
        red.ArmyExperience = 60f;
        var xp = PlayerMatters.Of(c, red, new CampaignAlert("unspent_army_xp", CampaignAlertGroup.Could, "t", "s", CampaignAlertRoute.Doctrine), -1);
        Check(xp.Why.Contains("60"), "idle experience says how much: " + xp.Why);
        red.ArmyExperience = 0f;
        var ultimatum = PlayerMatters.Of(c, red, new CampaignAlert("ultimatum:7", CampaignAlertGroup.Must, "t", "s", CampaignAlertRoute.Situation), 2);
        Check(ultimatum.Why.Contains("2") && ultimatum.Why == PlayerMatters.Deadline("ultimatum", 2), "a dated matter says the days and what follows: " + ultimatum.Why);
        Check(PlayerMatters.Deadline("a_kind_nobody_wrote", 5).Contains("5"), "and a dated matter of any kind says at least the days");
        var plain = PlayerMatters.Of(c, red, new CampaignAlert("regional_unrest:5", CampaignAlertGroup.Should, "t", "The region is restless.", CampaignAlertRoute.Situation), -1);
        Check(plain.Why == "The region is restless." && plain.Matter.Key == "regional_unrest", "a matter with no figures of its own keeps the report's sentence");
        Check(CampaignFingerprint.Of(c) == fp && c.Random.State == random, "reading matters changes neither the campaign nor its luck");
    }

    static void Everything()
    {
        // A full world, so that the list is long: every alert the country has must be on the sheet or behind "more".
        var c = Campaign.CreateBootstrap(20261201);
        var n = c.NationByTag("POL") ?? c.Nations[0];
        c.ConfigureSinglePlayer(n.Id);
        n.Cabinet.Clear();
        n.CurrentResearch = "";
        n.PoliticalPoints = 130f;
        n.ArmyExperience = 80f;
        for (var i = 0; i < 4; i++)
            c.PendingEvents.Add(new PendingCampaignEvent { Id = 700 + i, NationId = n.Id, Title = "Event " + i, Description = "d", ExpiresDay = c.ElapsedDays + 2 + i * 4 });
        var alerts = CampaignAlerts.Read(c, n);
        foreach (var outliner in new[] { false, true })
        {
            var snap = ShellAlerts.BuildSnapshot(c, n, outliner, nextHintsEnabled: false);
            Check(snap.Alerts.Count == Math.Min(ShellAlerts.TopCount, alerts.Count) && ShellAlerts.TopCount == 3, $"three stand on the sheet of {alerts.Count}");
            var reach = snap.Alerts.Concat(snap.Rest).Select(a => a.Id).ToArray();
            Check(reach.Length == alerts.Count && alerts.All(a => reach.Contains(a.Id)), "and every other one is behind the more row");
            Check(snap.HiddenAlertCount == snap.Rest.Count, "whose count is how many they are");
            Check(snap.Alerts.All(a => !string.IsNullOrWhiteSpace(a.Why)), "each of the three says why it counts now");
            Check(snap.Alerts.Concat(snap.Rest).All(a => !a.Why.Contains("matter.", StringComparison.Ordinal) && !a.Why.Contains("{0}", StringComparison.Ordinal)),
                "no reason shows a key or an unfilled place");
        }
        var first = ShellAlerts.BuildSnapshot(c, n, false, false);
        var scores = first.Alerts.Concat(first.Rest).Select(a => a.Id).ToArray();
        Check(Array.IndexOf(scores, "event:700") < Array.IndexOf(scores, "event:703"), "of two events the one that expires first stands first");
        Check(Array.IndexOf(scores, "event:700") < Array.IndexOf(scores, "cabinet_vacancies"), "and a deadline stands before an empty post");

        var hints = ShellAlerts.BuildSnapshot(c, n, false, nextHintsEnabled: true);
        Check(!hints.NextHintShown && hints.Rest[^1].IsNextHint && hints.Alerts.All(a => !a.IsNextHint),
            "with a more row the opening hint closes the list behind it, and takes no matter's place");
        var snoozes = new CampaignAlertSnoozes();
        snoozes.Hide(alerts.First(a => a.Id == "cabinet_vacancies"), c.ElapsedDays, 7);
        var hidden = ShellAlerts.BuildSnapshot(c, n, false, false, false, null, snoozes);
        Check(hidden.Alerts.Concat(hidden.Rest).All(a => a.Id != "cabinet_vacancies") && snoozes.Count == 1, "a hidden hint is off both lists and still counted as hidden");
        snoozes.Clear();
        Check(ShellAlerts.BuildSnapshot(c, n, false, false, false, null, snoozes).Alerts.Count == 3, "and comes back when asked for");
        var viewed = new HashSet<string> { "battles" };
        Check(ShellAlerts.BuildSnapshot(c, n, false, false, false, viewed).Alerts.Count == 3, "a topic ticked as seen is read by its own name");
    }

    static void Capital()
    {
        var c = Strip(out var red, out var blue);
        Seat(c, red, 1); Seat(c, blue, 6);
        Check(CapitalPeril.Of(c, red).Danger == 0f, "no war, no peril");
        Fight(c, blue, red);
        Check(CapitalPeril.Of(c, red).Danger == 0f, "an enemy behind the border is not at the gates");
        Take(c, 3, blue);
        var two = CapitalPeril.Of(c, red);
        Check(two is { Fallen: false, Provinces: 2 } && two.EnemyId == blue.Id, $"occupied ground two provinces off is seen ({two})");
        Take(c, 2, blue);
        var one = CapitalPeril.Of(c, red);
        Check(one.Provinces == 1 && one.Danger > two.Danger, "nearer is worse");
        Check(CapitalPeril.Of(c, red, rings: 1).Danger == 1f, "at the gates is as bad as it gets before the fall");
        Take(c, 1, blue);
        Check(CapitalPeril.Of(c, red) is { Fallen: true, Danger: 1f }, "a capital in enemy hands has fallen");
        Check(CapitalPeril.Of(c, blue).Danger == 0f, "and the victor's own is in no danger");
        Check(CapitalPeril.Of(null, red) == default && CapitalPeril.Of(c, null) == default, "nothing is asked of nobody");
    }

    static void World()
    {
        var c = Strip(out var red, out var blue, player: -1);
        Seat(c, red, 1); Seat(c, blue, 6);
        Check(WorldMatters.Read(c).Count == 0, "a world at peace has nothing to say");
        Check(WorldMatters.Read(null).Count == 0, "and no world has no matters");
        var war = Fight(c, blue, red, 20f);
        var list = WorldMatters.Read(c);
        Check(list.Count == 1 && list[0].Matter.Key == "war.new" && list[0].Route == "Wars" && list[0].TargetId == war.Id, "a war just begun is the world's matter");
        Take(c, 3, blue); Take(c, 2, blue);
        list = WorldMatters.Read(c);
        Check(list.Any(e => e.Matter.Key == "capital_danger" && e.TargetId == red.Id && e.Route == "Place"), "a capital about to fall is one too");
        c.Chronicle.Record(c, "state_collapse", red.Id);
        c.Chronicle.Record(c, "accession_signed", blue.Id, red.Id, "Purple Union");
        c.Chronicle.Record(c, "law_enacted", blue.Id);
        list = WorldMatters.Read(c);
        Check(list.Any(e => e.Matter.Key == "collapse" && e.TargetId == red.Id) && list.Any(e => e.Matter.Key == "union" && e.TargetId == blue.Id), "unions and collapses are");
        Check(list.Count == 4, "and a law passed is not");
        Check(list.All(e => e.Title.Length > 0 && e.Why.Length > 0 && !e.Title.Contains("matter.", StringComparison.Ordinal)), "each has a title and a reason in words");
        var weights = MatterWeights.World;
        for (var i = 1; i < list.Count; i++)
            Check(MatterRanking.Compare(list[i - 1].Matter, list[i].Matter, weights) <= 0, "in the order of their weight");
        Check(WorldMatters.Read(c).Select(e => e.Matter.Id).SequenceEqual(list.Select(e => e.Matter.Id)), "read twice the same");
        c.Wars.Clear();
        Take(c, 3, red); Take(c, 2, red);
        var still = CampaignFingerprint.Of(c);
        WorldMatters.Read(c);
        Check(CampaignFingerprint.Of(c) == still, "reading the world's matters leaves the fingerprint alone");

        var sizes = new WorldSizes(c, 1f);
        Check(sizes.Of(red) > sizes.Of(blue) && sizes.Of(red) <= 1f && sizes.Of((Nation)null) == 0f, "the bigger country weighs more");

        // The same war, long after: no longer new, and worth less than a fresh one between the same two.
        var old = Fight(c, blue, red);
        old.StartedDay = c.ElapsedDays - 400;
        var asOld = WorldMatters.Read(c).Single(e => e.TargetId == old.Id && e.Route == "Wars").Matter;
        old.StartedDay = c.ElapsedDays;
        var asNew = WorldMatters.Read(c).Single(e => e.TargetId == old.Id && e.Route == "Wars").Matter;
        Check(asOld.Key == "war.old" && asNew.Key == "war.new" && MatterRanking.Score(asNew, weights) > MatterRanking.Score(asOld, weights), "a war a year old counts less than one begun today");
        c.Wars.Clear();
    }

    static void Watcher()
    {
        // The state a probe met: a country was being played - no cabinet, no research - and the world is watched now.
        var c = Campaign.CreateBootstrap(20261202);
        var n = c.NationByTag("POL") ?? c.Nations[0];
        c.ConfigureSinglePlayer(n.Id);
        n.Cabinet.Clear();
        n.CurrentResearch = "";
        var own = CampaignAlerts.Read(c, n).Select(a => a.Id).ToHashSet(StringComparer.Ordinal);
        Check(own.Contains("cabinet_vacancies"), "the played country has vacancies to be told of");
        c.ObserverMode = true;
        var watching = ObserverModeUiTests.BuildWorldObserverSnapshot(c, outlinerOpen: true);
        Check(watching.Alerts.Concat(watching.Rest).All(a => a.Id.StartsWith("obs_", StringComparison.Ordinal) && !own.Contains(a.Id)),
            "none of the played country's matters is among the watcher's");
        Check(watching.Alerts.Count <= ShellAlerts.TopCount && watching.HiddenAlertCount == watching.Rest.Count, "the watcher has three and the rest behind the row as well");
        Check(watching.Alerts.Concat(watching.Rest).Select(a => a.Id).Distinct().Count() == watching.Alerts.Count + watching.Rest.Count, "no matter twice");
        var open = Warfare.OpenWars(c).Count(w => !w.Ended);
        Check(watching.Alerts.Concat(watching.Rest).Count(a => a.Id.StartsWith("obs_war:", StringComparison.Ordinal)) == open, $"every one of the {open} open wars is in reach");
        var shown = watching.Alerts.Select(a => a.TopicKey).ToHashSet(StringComparer.Ordinal);
        Check(watching.OutlinerGroups.SelectMany(g => g.Rows).All(r => !shown.Contains(r.TopicKey)), "and a war on the sheet is not repeated under Watching");
        Check(ShellAlerts.BuildSnapshot(c, n, false, true, observer: true).Alerts.Count == 0, "a country's own list is empty for a watcher");
        c.SetPlayer(-1);
        Check(ObserverModeUiTests.BuildWorldObserverSnapshot(c).Alerts.All(a => a.Id.StartsWith("obs_", StringComparison.Ordinal)), "with nobody in the seat as well");

        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 50; i++) WorldMatters.Read(c);
        Console.WriteLine($"INFO three matters: the opening world's matters read in {clock.Elapsed.TotalMilliseconds / 50.0:0.00} ms");
    }

    static void Shells()
    {
        var column = Source("Scripts/ui/Shell/ShellAlertColumnView.cs");
        var matters = Source("Scripts/ui/Shell/ShellAlertColumnMatters.cs");
        Check(column.Contains("partial class ShellAlertColumnView") && matters.Contains("partial class ShellAlertColumnView"), "the column is one view in two files");
        Check(matters.Contains("\"ShellMattersMore\"") && matters.Contains("\"ShellMattersRest\"") && matters.Contains("matter.more"), "it has the more row and the list behind it");
        Check(matters.Contains("MattersTouch ? (_outlinerOpen || _moreOpen ? 48f : 54f)") &&
              matters.Contains("RestRowHeight => MattersTouch ? 44f"),
            "touch rows keep 54 pixels folded, 48 alongside either open list and 44 in the overflow");
        Check(matters.Contains("_mattersObserving ? 0 : _snoozes.Count") && column.Contains("SyncMattersSeat(world, player, isObs);"),
            "what a player has hidden is not shown to a watcher, and another seat starts clean");
        Check(column.Contains("_ctx.OpenDefconOverview?.Invoke()") && column.Contains("_ctx.ShowCountryOnMap?.Invoke(targetId)"), "a watcher's matters lead somewhere");
        Check(Source("Scripts/ui/Shell/NewShellUI.cs").Contains("ctx.FollowAlert = FollowCampaignAlert"), "and a player's lead where the alert itself does");

        // The classic list must not come up by the switch of shells with the rows of the last country played.
        var shell = Source("Scripts/ui/Shell/NewShellUI.cs");
        Check(shell.Contains("AddClassicNode(_alertListPanel, showWhenClassic: false);") &&
              shell.Contains("\"SituationDesk\" or \"CampaignAlertPopup\")"), "switching to the classic shell shows neither the alert list nor the whole list by itself");
        Check(shell.Contains("_situationCheckedAt = 0; LayoutCampaignShell(); Refresh();"), "it is read anew at once instead");
        Check(Source("Scripts/DealOrForceGame.HudRefresh.cs").Contains("else RefreshAlertsOfNobody();"), "and a world with nobody in the seat refreshes it too");
        var ui = Source("Scripts/ui/CampaignAlertsUI.cs");
        Check(ui.Contains("RefreshCampaignAlerts(Array.Empty<SituationItem>());"), "with no country's report");
    }

    static void Localization()
    {
        var english = Table("english");
        var russian = Table("russian");
        Check(english.Count > 60 && english.Keys.All(russian.ContainsKey) && russian.Keys.All(english.ContainsKey), "both languages have every line of the matters and of the director");
        foreach (var (key, text) in english)
            for (var i = 0; i < 4; i++)
                Check(text.Contains("{" + i + "}") == russian[key].Contains("{" + i + "}"), $"{key}: the same places to fill in both languages");
        foreach (var kind in AttentionTable.Numbers("director_weights").Keys)
            Check(english.ContainsKey("director.kind." + kind), "the director can name " + kind);
        foreach (var kind in AttentionTable.Words("world_events").Values.Distinct())
            Check(english.ContainsKey("matter.world.kind." + kind), "a watcher's list can name " + kind);
    }

    static Dictionary<string, string> Table(string language)
    {
        using var document = System.Text.Json.JsonDocument.Parse(Source($"game/localization/{language}/341_three_matters.json"));
        return document.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString(), StringComparer.Ordinal);
    }
}
