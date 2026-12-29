// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DealOrForce.Modding;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Controls;
using DealOrForce.Simulation.Eras;

internal static class LevyHarvestTests
{
    private const string Root = "era_confessional_ploughmen";

    [TestSuite("--levy-harvest-only", IncludeInDefaultRun = false,
        Description = "A real muster, district labour, paid relief, saved replies, disbanding and the harvest")]
    public static void Run()
    {
        using var catalogs = new ScenarioCatalogScope();
        string language = Loc.Language;
        try
        {
            Loc.ResetCatalog();
            EventCatalog.ResetCatalog();
            Gates();
            Recruitment();
            for (int branch = 0; branch < 3; branch++)
            {
                Check(Play(branch, "english") == Play(branch, "russian"), "language changed orders");
                Cabinet(branch);
            }
            Interruptions();
            Mod();
        }
        finally { Loc.Language = language; EventCatalog.ResetCatalog(); }
    }

    [TestSuite("--levy-harvest-1619-only", IncludeInDefaultRun = false,
        Description = "A paid MLT opening, the historical map and a muster saved at deployment")]
    public static void HistoricalStart()
    {
        using var catalogs = new ScenarioCatalogScope();
        string oldLanguage = Loc.Language;
        try
        {
            var c = ScenarioLibrary.Create(ScenarioLibrary.Find("1619"), 42);
            new ModLoader().ApplyCampaignData(c);
            Check(ScenarioWorldCheck.AttachMap(c, out string reason), "1619 map " + reason);
            // Malta can fund 1,500 people at the opening, but lacks the 3,000 for a regular regiment.
            var n = c.NationByTag("MLT");
            c.ConfigureSinglePlayer(n.Id);
            var home = QuickAmountRules.EligibleRecruitRegions(c, n, preferBarracks: false).First();
            string why = RecruitmentSystem.Validate(c, n.Id, home.MapIndex, HistoricalLevy.Id, 1);
            Check(why.Length == 0, "MLT opening " + why);
            float treasury = n.Treasury;
            new RaiseArmyCommand { IssuerId = n.Id, StateMapIndex = home.MapIndex, TemplateId = HistoricalLevy.Id, Divisions = 1 }.Apply(c);
            float reserve = n.ManpowerReserve;
            int days = c.Recruitment.Single(o => o.NationId == n.Id).DurationDays;
            for (int i = 0; i < days; i++)
            {
                Check(!c.ScheduledEvents.Any(e => e.Muster != null), "the order is not yet a company");
                Day(c, c.ElapsedDays + 1);
                RecruitmentSystem.Tick(c);
            }
            EventChains.RaiseDue(c);
            var p = c.PendingEvents.Single(e => e.NationId == n.Id);
            Check(p.Muster is { Men: 1500, Hands: 500 } && p.Muster.Region == home.MapIndex && n.Treasury < treasury,
                "MLT paid levy and district");
            Console.WriteLine(FormattableString.Invariant($"MLT day={days} cash={treasury:R}->{n.Treasury:R} reserve={reserve:R}"));
            foreach (var language in new[] { "english", "russian" })
            {
                Loc.Language = language;
                Console.WriteLine(LevyHarvest.Article(c, p));
                for (int i = 0; i < 3; i++) Console.WriteLine(LevyHarvest.Summary(c, p, i));
            }
            new ResolveCampaignEventCommand { IssuerId = n.Id, EventId = p.Id, OptionIndex = 0 }.Apply(c);
            var snapshot = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(c, ""), "");
            Check(snapshot.Success && ScenarioWorldCheck.AttachMap(snapshot.Campaign, out reason), "MLT reload " + reason);
            c = snapshot.Campaign;
            var a = c.Armies.Single(x => x.Id == p.Muster.ArmyId);
            Check(a.Personnel == 1000 && a.SowingLeave == 500, "MLT carried its leave across a real save");
            Day(c, c.ScheduledEvents.Single(e => e.Muster != null).Day);
            EventChains.RaiseDue(c);
            Check(a.Personnel == 1500 && a.Sowing == null && c.NationById(n.Id).ManpowerReserve == reserve &&
                c.PendingEvents.Single(e => e.NationId == n.Id).Muster.Returned == 500, "MLT harvest");
            Console.WriteLine($"PASS 1619 MLT: {home.Name}, {a.Name}, day {c.ElapsedDays}, 500 returned, reserve unchanged");
        }
        finally
        {
            Loc.Language = oldLanguage;
            ModOverlayPolicy.SetScenarioLayer(null);
            ModOverlayPolicy.Reset();
            Availability.ResetCatalog();
            EraSets.ResetCatalog();
        }
    }

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("Levy harvest: " + detail);
    }

    private static void Day(Campaign c, int target)
    {
        var date = c.Date;
        date.Advance((target - c.ElapsedDays) * 24);
        c.Date = date;
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, 24L * target);
    }

    private static void Clock(Campaign c, int stage = 0)
    {
        c.ScenarioMeta = new ScenarioMetadata { EraSet = EraSets.DefaultSetId, Era = LateModernEra.StageId(0) };
        c.ScenarioFlags = new HashSet<string> { ScenarioWorld.AuthoritativeProvinces };
        c.HistoricalEra = LateModernEra.Restore(c, new EraClock(stage, stage == 0 ? -1 : 0, 0, 0, 0), true);
    }

    private static Campaign World(bool war = false)
    {
        var c = ExclaveSupplyTests.Rack();
        c.ConfigureSinglePlayer(0);
        c.InheritedIdentity = "1619";
        c.Date = new GameDate(1619, 1, 1);
        Day(c, 60);
        Clock(c);
        c.Armies.Clear();
        c.States[0].Population = c.States[1].Population = 60_000;
        c.States[0].Name = "Birch Ford";
        c.States[1].Name = "Alder Ford";
        var n = c.Player;
        n.Population = 120_000;
        n.Government = "absolute_monarchy";
        n.ManpowerReserve = 2_500;
        n.WeeklyGrossIncome = .1f;
        n.Treasury = 20;
        if (war) c.Wars.Add(new StrategicWar { Id = 7, AttackerId = 1, DefenderId = 0 });
        return c;
    }

    private static Campaign Reload(Campaign c)
    {
        using var stream = new MemoryStream();
        SaveSystem.WriteBinary(stream, SaveSystem.CampaignSave.Capture(c, ""), null, SaveContainer.BrotliCodec, 1);
        stream.Position = 0;
        var copy = SaveSystem.ReadBinary(stream).Restore();
        copy.AttachProvinceTopology(c.ProvinceMap);
        Clock(copy);
        return copy;
    }

    private static void Raise(Campaign c)
    {
        Check(MilitiaCore.Found(c, c.Nations[0], c.States[0]), "district could not raise its militia");
        EventChains.RaiseDue(c);
    }

    private static ResolveCampaignEventCommand Reply(Campaign c, int path)
    {
        var command = new ResolveCampaignEventCommand { IssuerId = 0, EventId = c.PendingEvents.Single().Id, OptionIndex = path };
        command.Apply(c);
        return command;
    }

    private static void Gates()
    {
        foreach (var reason in new[] { "later", "start", "events", "seen", "idle", "clock", "militia" })
        {
            var c = World();
            if (reason == "later") Clock(c, 1);
            if (reason == "start") c.InheritedIdentity = "1854";
            if (reason == "events") c.SetFeature("events", false);
            if (reason == "clock") c.HistoricalEra = null;
            if (reason == "seen") c.Player.EventMemory[Root] = 4;
            if (reason == "militia") c.SetFeature("militia", false);
            if (reason == "idle")
            {
                foreach (var card in EventCatalog.ForEra("confessional"))
                    if (card.Id != Root) c.Player.EventMemory[card.Id] = -10000;
                for (int day = 60; day <= 180; day++)
                {
                    Day(c, day);
                    Check(!EventSystem.DealEraEvent(c, c.Player, "confessional"), "calendar opened the petition");
                }
            }
            else MilitiaCore.Found(c, c.Player, c.States[0]);
            Check(c.PendingEvents.Count == 0 && c.ScheduledEvents.Count == 0, reason);
        }
        var invalid = World();
        Raise(invalid);
        var p = invalid.PendingEvents.Single();
        new ResolveCampaignEventCommand { IssuerId = 1, EventId = p.Id, OptionIndex = 0 }.Apply(invalid);
        Reply(invalid, -1);
        invalid.Player.Treasury = 0;
        Reply(invalid, 1);
        Check(invalid.PendingEvents.Single() == p && LevyHarvest.Blocked(invalid, p, 1) &&
            invalid.Player.Treasury == 0 && invalid.Armies.Single().Sowing is { Away: 0 }, "wrong desk, index or unpaid crew");
        Day(invalid, p.ExpiresDay);
        Reply(invalid, 0);
        EventSystem.Tick(invalid);
        Check(invalid.ScheduledEvents.Single(s => s.Muster != null).Muster.Choice == 2 && invalid.Player.Treasury == 0,
            "timeout must not hire");
        CheckExpiredMuster(invalid, p);
        var old = World();
        old.InheritedIdentity = "2024";
        EventSystem.RaiseEraChoice(old, old.Player, EventCatalog.Find(Root));
        old.InheritedIdentity = "1619";
        old = Reload(old);
        Reply(old, 0);
        Raise(old);
        Check(old.ScheduledEvents.Single().Muster == null && old.Armies.Single().Sowing == null,
            "a saved generic answer cannot conscript a later formation");
        Console.WriteLine("PASS muster: calendar, era, start, options, memory, client authority, funds, deadline, old answer");
    }

    private static void CheckExpiredMuster(Campaign c, PendingCampaignEvent petition)
    {
        var note = c.DeferredDecisions.Capture().Single();
        Check(note.Choice == petition.Options[2].Title, "the guard remains on duty when the petition expires");
        Day(c, note.Due);
        EventChains.RaiseDue(c);
        c = ExpireHarvest(c);
        note = c.DeferredDecisions.Capture().Single();
        var expected = Loc.Format("history.decision.expired", c.Date.Display(c.Calendar)) + "\n" + Loc.Get(note.Reply);
        Check(DecisionNoteText.Describe(c, note).Reason == expected, "the dated harvest entry names the default answer");
    }

    private static Campaign ExpireHarvest(Campaign c)
    {
        var receipt = c.PendingEvents.Single(p => p.Muster is not null);
        Day(c, receipt.ExpiresDay);
        c.Defines.EventIntervalDays = 0;
        var before = CampaignFingerprint.Of(c);
        Reply(c, 0);
        Check(c.PendingEvents.Contains(receipt) && CampaignFingerprint.Of(c) == before,
            "a late harvest reply cannot replace the default before the daily tick");
        EventSystem.Tick(c);
        c = Reload(c);
        var note = c.DeferredDecisions.Capture().Single();
        Check(note.State == FollowUpState.Expired && note.Reply == receipt.Options[1].Title, "harvest default");
        return c;
    }

    private static void Recruitment()
    {
        var c = World();
        var n = c.Player;
        n.ManpowerReserve = 1_500;
        // The map fixture already has support personnel on the national roll.
        var servingBefore = ServicePool.Read(c, n).Serving;
        string why = RecruitmentSystem.Validate(c, n.Id, 1001, HistoricalLevy.Id, 1);
        Check(why.Length == 0, "paid muster " + why);
        new RaiseArmyCommand { IssuerId = n.Id, StateMapIndex = 1001, TemplateId = HistoricalLevy.Id, Divisions = 1 }.Apply(c);
        int days = c.Recruitment.Single().DurationDays;
        Check(n.Treasury < 20 && n.ManpowerReserve == 0, "training paid");
        for (int i = 0; i < days; i++)
        {
            Check(c.ScheduledEvents.Count == 0, "answer before deployment");
            Day(c, c.ElapsedDays + 1);
            RecruitmentSystem.Tick(c);
        }
        EventChains.RaiseDue(c);
        Check(c.PendingEvents.Single().Muster is { Men: 1500, Hands: 500 }, "trained levy roll");
        Reply(c, 0);
        var a = c.Armies.Single();
        var serving = ServicePool.Read(c, n).Serving;
        Check(a.Personnel == 1000 && a.Divisions == .1f && a.MaxPersonnel == 1500 && serving - servingBefore == 1500,
            $"guard {a.Personnel}/{a.MaxPersonnel}, field weight {a.Divisions}, rolls {servingBefore} to {serving}");
        Day(c, c.ScheduledEvents.Single().Day);
        EventChains.RaiseDue(c);
        Check(a.Personnel == 1500 && n.ManpowerReserve == 0 && a.SowingLeave == 0, "no reserve duplication");
        Console.WriteLine($"PASS paid muster: {days} days, 1500 -> 1000 -> 1500, 0.1 division, reserve 0");
    }

    private static ulong Play(int path, string language)
    {
        Loc.Language = language;
        var c = World();
        c.Player.Government = "presidential_republic";
        c.PendingEvents.Add(new PendingCampaignEvent { Id = 401, NationId = 0 });
        Raise(c);
        Check(c.PendingEvents.Single().Id == 401 && c.ScheduledEvents.Single().Muster.Choice == -1, "busy first desk");
        c.PendingEvents.Clear();
        EventChains.RaiseDue(c);
        c = Reload(c);
        var p = c.PendingEvents.Single();
        var m = p.Muster;
        Check(m != null && m.Hands > 0 && m.Men == c.Armies.Single().Personnel, "preserved first muster");
        var before = CampaignFingerprint.Of(c);
        var article = LevyHarvest.Article(c, p);
        Check(article.Contains(c.States[0].DisplayName) && article.Contains(m.Men.ToString()) &&
            Enumerable.Range(0, 3).All(i => LevyHarvest.Summary(c, p, i).Contains(m.Hands.ToString())) &&
            CampaignFingerprint.Of(c) == before, "live names, numbers and read-only previews " + article);
        var cash = c.Player.Treasury;
        var paid = cash - IncomePenalties.WeeklyBase(c, c.Player) * 52f * .003f;
        var workers = MarketSystem.WorkersAvailable(c.States[0]);
        Check(workers == MarketSystem.WorkersAvailable(c.States[1]), "matching districts");
        var first = Reply(c, path);
        var till = c.Player.Treasury;
        first.Apply(c);
        Check(till == (path == 1 ? paid : cash) && till == c.Player.Treasury && c.ScheduledEvents.Count == 1,
            "pay once, one return");
        var queue = c.ScheduledEvents.Single();
        int due = queue.Day;
        Check(queue.Muster.Choice == path && due == c.ElapsedDays + p.Options[path].NextDays, "exact branch");
        c = Reload(c);
        var garrison = c.Armies.Single();
        Check(garrison.Personnel == m.Men - (path == 0 ? m.Hands : 0) &&
            (garrison.Strength < 1) == (path == 0) && c.Player.Treasury == till, "saved military and treasury");
        Check(MarketSystem.StaffRegion(c, c.States[0]).Employed == MarketSystem.WorkersAvailable(c.States[0]),
            "the market sees the district shift");
        int shortfall = (int)MathF.Round((workers - MarketSystem.WorkersAvailable(c.States[0])) * 1_000_000);
        Check(shortfall == (path == 2 ? m.Hands : 0) && MarketSystem.WorkersAvailable(c.States[1]) == workers,
            "district burden only at the ford");
        Day(c, due - 1);
        EventChains.RaiseDue(c);
        Check(c.PendingEvents.Count == 0 && c.ScheduledEvents.Single().Muster.Returned < 0, "early receipt");
        c.PendingEvents.Add(new PendingCampaignEvent { Id = 402, NationId = 0 });
        Day(c, due);
        EventChains.RaiseDue(c);
        Check(garrison.Personnel == m.Men && garrison.SowingLeave == 0 && c.States[0].SowingAbsences == 0 &&
            MarketSystem.WorkersAvailable(c.States[0]) == workers &&
            c.DeferredDecisions.Capture().Single().State == FollowUpState.Busy, "receipt waits, work and leave end on time");
        c = Reload(c);
        c.PendingEvents.Clear();
        Day(c, due + 2);
        EventChains.RaiseDue(c);
        c = Reload(c);
        var ending = c.PendingEvents.Single();
        Check(ending.Muster.Returned == (path == 0 ? m.Hands : 0) && c.Player.Treasury == till &&
            c.Armies.Single().Personnel == m.Men && c.DeferredDecisions.Capture().Single().State == FollowUpState.Delivered,
            "one saved receipt");
        string receipt = LevyHarvest.Article(c, ending);
        var receiptKey = new[] { "muster.back", "muster.paid", "muster.short" }[path];
        Check(receipt.Contains(m.Hands.ToString()) && !receipt.Contains(receiptKey) && receipt.Contains(Loc.Get(ending.Description)),
            "localized receipt " + receipt);
        ExpireHarvest(Reload(c));
        Reply(c, 0).Apply(c);
        Check(c.PendingEvents.Count == 0 && c.ScheduledEvents.Count == 0 &&
            c.DeferredDecisions.Capture().Single().State == FollowUpState.Answered, "closed once");
        Console.WriteLine(FormattableString.Invariant($"PASS {language} branch {path}, shortfall {shortfall}, cash {cash:R} -> {till:R}, due {due}. {receipt.Split('\n')[1]}"));
        return CampaignFingerprint.Of(c);
    }

    private static void Cabinet(int path)
    {
        var c = World(path == 2);
        c.ConfigureSinglePlayer(1);
        var n = c.Nations[0];
        n.CreditConfidence = path == 0 ? .4f : .8f;
        n.WeeklyBalance = .1f;
        var paid = n.Treasury - IncomePenalties.WeeklyBase(c, n) * 52f * .003f;
        Raise(c);
        var q = c.ScheduledEvents.Single();
        var m = q.Muster;
        Check(m.Choice == path && c.PendingEvents.Count == 0 && c.Armies.Single().Personnel == (path == 0 ? m.Men - m.Hands : m.Men) &&
            c.States[0].SowingAbsences == (path == 2 ? m.Hands : 0) && n.Treasury == (path == 1 ? paid : 20),
            "same AI cost " + path);
        Day(c, q.Day);
        EventChains.RaiseDue(c);
        Check(c.PendingEvents.Count == 0 && c.ScheduledEvents.Count == 0 && c.Armies.Single().Personnel == m.Men &&
            c.States[0].SowingAbsences == 0, "cabinet closes harvest");
    }

    private static void Interruptions()
    {
        foreach (var why in new[] { "disband", "control", "region", "peace", "era", "merge", "disabled", "loss" })
        {
            var c = World(true);
            Raise(c);
            var n = c.Player;
            Reply(c, why == "region" ? 2 : 0);
            var a = c.Armies.Single();
            var q = c.ScheduledEvents.Single();
            int id = a.Id;
            switch (why)
            {
                case "disband":
                    new DisbandArmiesCommand { IssuerId = 0, ArmyIds = new[] { id } }.Apply(c);
                    var replacement = MilitiaCore.FoundAt(c, n, c.States[0], a.ProvinceId, 120, .5f);
                    Check(replacement.Id == id && replacement.SowingLeave == 0, "recycled id");
                    break;
                case "control": c.ProvinceController[a.ProvinceId] = (ushort)c.Nations[1].MapIndex; break;
                case "region": c.States[0].NationMapIndex = c.Nations[1].MapIndex; break;
                case "peace": c.Wars.Single().Ended = true; break;
                case "era": Clock(c, 1); break;
                case "merge":
                    var second = MilitiaCore.FoundAt(c, n, c.States[0], a.ProvinceId, 100, .5f);
                    var merge = new ConsolidateArmiesCommand { IssuerId = 0, ArmyIds = new[] { id, second.Id } };
                    merge.Apply(c);
                    Check(merge.Merged == 1 && c.Armies.Single().Id == id, "surviving formation lost the old roll");
                    break;
                case "disabled": c.SetFeature("events", false); break;
                case "loss":
                    a.Personnel -= 80;
                    a.Strength -= 80f / a.MaxPersonnel;
                    Day(c, q.Day);
                    EventChains.RaiseDue(c);
                    Check(a.Personnel == q.Muster.Men - 80 && a.Strength < 1, "return erased losses");
                    continue;
            }
            int men = c.Armies.Sum(x => x.Personnel);
            var reserve = n.ManpowerReserve;
            Day(c, c.ElapsedDays + 1);
            EventChains.RaiseDue(c);
            Check(c.ScheduledEvents.Count == 0 && c.States[0].SowingAbsences == 0 && c.Armies.All(x => x.SowingLeave == 0) &&
                c.Armies.Sum(x => x.Personnel) == men && n.ManpowerReserve == reserve, "phantom return after " + why);
            if (why == "merge")
                Check(Reload(c).DeferredDecisions.Capture().Single().State == FollowUpState.Changed,
                    "early closure lost after save");
            Day(c, q.Day);
            EventChains.RaiseDue(c);
            Check(c.PendingEvents.Count == 0 && c.Armies.Sum(x => x.Personnel) == men, "late duplicate " + why);
        }
        var duty = World(true);
        Raise(duty);
        Reply(duty, 0);
        var company = duty.Armies.Single();
        int strength = company.Personnel;
        MilitiaCore.Tick(duty);
        Check(company.Personnel == strength && company.ReplacementRoom < 1f, "leave is not a vacancy");
        company.Personnel -= 80;
        company.Strength -= 80f / company.MaxPersonnel;
        MilitiaCore.Tick(duty);
        Check(company.Personnel > strength - 80 && company.Personnel <= strength, "real casualties still admit volunteers");
        Console.WriteLine("PASS muster: volunteers, casualties, disband and ID reuse, occupation, transfer, peace, new era, merger, disabled");
    }

    private static void Mod()
    {
        var raw = File.ReadAllText(GameDataLoader.FindDataFile("events", "67_historical_choices.json"));
        var errors = new List<string>();
        foreach (var malformed in new[] { raw.Replace("0.33333334", "1.5"), raw.Replace("\"trigger\": {}", "\"trigger\": null") })
        {
            errors.Clear();
            EventCatalog.Read(malformed, errors);
            Check(errors.Any(e => e.Contains("muster")), "invalid labour gate diagnostic");
        }
        errors.Clear();
        EventCatalog.Load(raw.Replace("0.33333334", "0.2").Replace("\"next_days\": 138", "\"next_days\": 25"), errors);
        var c = World();
        Raise(c);
        var a = c.Armies.Single();
        Reply(c, 0);
        Check(errors.Count == 0 && a.SowingLeave == a.MaxPersonnel / 5 && c.ScheduledEvents.Single().Day == c.ElapsedDays + 25,
            "modded district share and days " + string.Join(" / ", errors));
        EventCatalog.Load(raw.Replace("0.33333334", "0"), errors);
        var off = World();
        Raise(off);
        Check(off.PendingEvents.Count == 0 && off.ScheduledEvents.Count == 0, "mod disabled");
        Console.WriteLine("PASS muster: user share, next_days, zero switch and invalid data");
    }
}
