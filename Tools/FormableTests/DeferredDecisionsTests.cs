using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Eras;

internal static class DeferredDecisionsTests
{
    private const string Root = "era_confessional_ploughmen";
    private static readonly AgendaWorkspace.Section History = AgendaWorkspace.Section.History;

    [TestSuite("--deferred-decisions-only", IncludeInDefaultRun = false,
        Description = "Private decision history, interrupted chapters, local saves, expiry and read-only inspection")]
    public static void Run()
    {
        var language = Loc.Language;
        try
        {
            Loc.ResetCatalog();
            EventCatalog.ResetCatalog();
            Loc.Language = "english";
            var root = Start();
            CheckOpening(root);
            CheckOutcomes(root);
            CheckDelayedClosure(Start(1));
            CheckUnrelatedCard(root);
            CheckMatchingOrders(root);
            CheckAutomaticReplies(root);
            CheckLoss();
            CheckStorage();
            CheckBounds(root);
        }
        finally
        {
            Loc.Language = language;
        }
    }

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("FAIL decision history " + detail);
    }

    private static void Clock(Campaign c, string era)
    {
        int stage = Enumerable.Range(0, LateModernEra.StageCount).Single(i => LateModernEra.StageId(i) == era);
        c.ScenarioMeta = new ScenarioMetadata { EraSet = EraSets.DefaultSetId, Era = LateModernEra.StageId(0) };
        c.ScenarioFlags = new HashSet<string> { ScenarioWorld.AuthoritativeProvinces };
        c.HistoricalEra = LateModernEra.Restore(c, new EraClock(stage, stage == 0 ? -1 : 0, 0, 0, 0), freeProgression: true);
    }

    private static void Day(Campaign c, int target)
    {
        var date = c.Date;
        date.Advance((target - c.ElapsedDays) * 24);
        c.Date = date;
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, 24L * target);
    }

    private static Campaign Start(int option = 0)
    {
        var c = ExclaveSupplyTests.Rack();
        c.ConfigureSinglePlayer(0);
        c.Date = new GameDate(1619, 1, 1);
        Day(c, 60);
        Clock(c, "confessional");
        c.Player.Government = "absolute_monarchy";
        var root = EventCatalog.Find(Root);
        Check(root.Eligible(c, c.Player), "historical fixture eligible");
        var pending = EventSystem.RaiseEraChoice(c, c.Player, root);
        Check(pending is not null && Read(c).Count == 0, "no entry before the answer");
        var order = new ResolveCampaignEventCommand { IssuerId = c.Player.Id, EventId = pending.Id, OptionIndex = option };
        var before = c.Player.Treasury;
        order.Apply(c);
        var after = c.Player.Treasury;
        order.Apply(c);
        if (option == 1)
        {
            Check(after < before && c.Player.Treasury == after, "the second crew is paid for only once");
            Console.WriteLine(FormattableString.Invariant($"DECISION paid crew before={before:R} after={after:R}"));
        }
        Check(c.ScheduledEvents.Count == 1 && c.Chronicle.Entries.Count == 1 &&
            c.DeferredDecisions.Capture()?.Length == 1, "one answer, one queued chapter, one note");
        return c;
    }

    private static List<AgendaWorkspace.Entry> Read(Campaign c, string query = "", AgendaWorkspace.Filter filter = AgendaWorkspace.Filter.All) =>
        AgendaWorkspace.Entries(c, c.Player, History, query, filter);

    private static Campaign Reload(Campaign c) => Load(SaveSystem.CampaignSave.Capture(c, ""));

    private static Campaign Load(SaveSystem.CampaignSave payload)
    {
        using var buffer = new MemoryStream();
        SaveSystem.WriteBinary(buffer, payload, null, SaveContainer.BrotliCodec, 1);
        buffer.Position = 0;
        var c = SaveSystem.ReadBinary(buffer).Restore();
        Clock(c, "confessional");
        return c;
    }

    private static void CheckOpening(Campaign c)
    {
        var root = EventCatalog.Find(Root);
        var chapter = EventCatalog.Find(root.Options[0].Next);
        var original = CampaignFingerprint.Of(c);
        var rng = c.Random.State;
        foreach (var language in new[] { "english", "russian" })
        {
            Loc.Language = language;
            var row = Read(c).Single();
            Check(row.HistoryStatus == Loc.Get("history.decision.active"), language + " waiting list label");
            var shown = row.Name + row.Description + row.Reason + row.HistoryStatus + row.Id;
            Check(row.Name == Loc.Get(root.Title) && row.Description.Contains(Loc.Get(root.Options[0].Title)) &&
                row.Reason.Contains(new GameDate(1619, 7, 18).Display(c.Calendar)), language + " real next date");
            Check(!shown.Contains(chapter.Id) && !shown.Contains(Loc.Get(chapter.Title)) &&
                chapter.Options.All(option => !shown.Contains(Loc.Get(option.Title))) &&
                Read(c, chapter.Id).Count == 0, "no future text or searchable future ID");
            Check(Read(c, row.Name, AgendaWorkspace.Filter.Active).Count == 1 &&
                Read(c, row.Reason).Count == 1 && Read(c, filter: AgendaWorkspace.Filter.Completed).Count == 0,
                "localized history filters and search");
        }
        Loc.Language = "english";
        var notes = c.DeferredDecisions.Capture();
        c.DeferredDecisions.Restore(c, null);
        Check(CampaignFingerprint.Of(c) == original && c.Random.State == rng && Read(c).Count == 0,
            "no authority in the optional table");
        c.DeferredDecisions.Restore(c, notes);
        Check(AgendaWorkspace.Entries(c, c.Nations[1], History).Count == 0, "foreign country has no access");
        c.ObserverMode = true;
        Check(Read(c).Count == 0, "no observer access");
        c.ObserverMode = false;
        c.AddHumanSeat(1);
        c.SetPlayer(1);
        Check(AgendaWorkspace.Entries(c, c.Nations[0], History).Count == 0 && Read(c).Count == 0, "other hotseat seat");
        c.ConfigureSinglePlayer(0);
        Check(Read(c).Count == 1 && c.Random.State == rng, "original reader restored");
        Console.WriteLine("PASS decision history: private, translated, read-only and free of spoilers");
    }

    private static void CheckOutcomes(Campaign original)
    {
        int due = original.ScheduledEvents.Single().Day;
        var busy = Reload(original);
        var other = EventSystem.RaiseDefinition(busy, busy.Player.Id, new CampaignEventDefinition
        {
            Id = "qa_other", Title = "Unrelated matter", Options = new[] { new CampaignEventOption { Title = "Close" } }
        });
        Check(other is not null, "unrelated matter opened");
        Day(busy, due);
        EventChains.RaiseDue(busy);
        EventChains.RaiseDue(busy);
        busy = Reload(busy);
        Check(busy.DeferredDecisions.Capture().Single().State == FollowUpState.Busy &&
            Read(busy).Single().Reason == Loc.Format("history.decision.busy", busy.Date.Display(busy.Calendar)) &&
            busy.ScheduledEvents.Count == 1 && busy.PendingEvents.Single().Title == "Unrelated matter",
            "busy desk delays once and survives reload");
        EventSystem.Resolve(busy, busy.PendingEvents.Single(), 0);
        Check(busy.DeferredDecisions.Capture().Single().State == FollowUpState.Busy, "unrelated answer did not finish this case");
        Day(busy, due + 1);
        EventChains.RaiseDue(busy);
        Check(Read(busy).Single().State == AgendaWorkspace.Status.Ready && busy.PendingEvents.Count == 1 &&
            Read(busy).Single().HistoryStatus == Loc.Get("history.decision.open"),
            "first free day delivers the delayed chapter");
        EventSystem.Resolve(busy, busy.PendingEvents.Single(), 1);
        busy = Reload(busy);
        Check(busy.DeferredDecisions.Capture().Single() is { State: FollowUpState.Answered } replyAfterDelay &&
            replyAfterDelay.BusyDay == due && Read(busy).Single().HistoryStatus == Loc.Get("history.decision.replied"),
            "a later answer retains the first postponement in the same record");

        var changed = Reload(original);
        Day(changed, due);
        Clock(changed, "absolutism");
        EventChains.RaiseDue(changed);
        changed = Reload(changed);
        Check(changed.ScheduledEvents.Count == 0 && changed.PendingEvents.Count == 0 &&
            Read(changed).Single().Reason == Loc.Format("history.decision.era", changed.Date.Display(changed.Calendar)) &&
            changed.Chronicle.Entries.Count == 1, "era closes one case without a made-up answer");

        var answered = Reload(original);
        Day(answered, due);
        EventChains.RaiseDue(answered);
        answered = Reload(answered);
        var next = answered.PendingEvents.Single();
        var reply = next.Options[1].Title;
        Check(Read(answered).Single().State == AgendaWorkspace.Status.Ready &&
            !Read(answered).Single().Reason.Contains(Loc.Get(reply)), "pending reply stays concealed after a save");
        EventSystem.Resolve(answered, next, 1);
        answered = Reload(answered);
        var final = Read(answered, filter: AgendaWorkspace.Filter.Completed).Single();
        Check(Read(answered).Count == 1 && final.Reason.Contains(Loc.Get(reply)) &&
            answered.Chronicle.Entries.Count == 2 && answered.ScheduledEvents.Count == 0, "one final record, two actual answers");
        Console.WriteLine("PASS decision history: busy, overdue, new era, delivered and answered forks survive v2 saves");
    }

    private static void CheckDelayedClosure(Campaign original)
    {
        var world = Reload(original);
        var due = world.ScheduledEvents.Single();
        var hidden = EventCatalog.Find(due.EventId);
        EventSystem.RaiseDefinition(world, world.Player.Id, new CampaignEventDefinition
        {
            Id = "qa_blocking_event", Title = "Other question", Options = new[] { new CampaignEventOption { Title = "OK" } }
        });
        Day(world, due.Day);
        var waitingSince = world.Date;
        EventChains.RaiseDue(world);
        var legacy = SaveSystem.CampaignSave.Capture(world, "");
        var old = legacy.DeferredDecisions.Single() with { BusyDay = 0 };
        legacy.DeferredDecisions = new[] { old, old };
        world = Load(legacy);
        Day(world, due.Day + 2);
        Clock(world, "absolutism");
        EventChains.RaiseDue(world);
        Check(Read(world, Loc.Get("history.decision.queued"), AgendaWorkspace.Filter.Active).Single().HistoryStatus ==
            Loc.Get("history.decision.queued") && world.ScheduledEvents.Count == 1,
            "busy desk has precedence over a later eligibility check");
        EventSystem.Resolve(world, world.PendingEvents.Single(), 0);
        Check(Read(world).Single().HistoryStatus == Loc.Get("history.decision.deferred"),
            "after the other answer the queue no longer claims the desk is occupied");
        Day(world, due.Day + 3);
        EventChains.RaiseDue(world);
        world = Reload(Reload(world));
        var note = world.DeferredDecisions.Capture().Single();
        Check(note.State == FollowUpState.EraChanged && note.BusyDay == due.Day && note.ChangedDay == due.Day + 3 &&
            world.PendingEvents.Count == 0 && world.ScheduledEvents.Count == 0 && world.Chronicle.Entries.Count == 1,
            "one closed case retains the first delay across an old save and two more saves");
        Check(world.Player.Treasury == original.Player.Treasury,
            "closing a paid case after a delay does not charge it again or refund it");
        var before = CampaignFingerprint.Of(world);
        var rng = world.Random.State;
        foreach (var language in new[] { "english", "russian" })
        {
            Loc.Language = language;
            var view = Read(world).Single();
            Check(view.HistoryStatus == Loc.Get("history.decision.new_era") &&
                view.Reason.Contains(Loc.Format("history.decision.era", world.Date.Display(world.Calendar))) &&
                view.Reason.Contains(Loc.Format("history.decision.postponed", waitingSince.Display(world.Calendar))) &&
                Read(world, hidden.Id).Count == 0 && Read(world, Loc.Get(hidden.Title)).Count == 0 &&
                hidden.Options.All(o => Read(world, Loc.Get(o.Title)).Count == 0),
                language + " known reason and two dates without unseen chapter or options");
            Console.WriteLine($"DECISION {language} {view.HistoryStatus} | {view.Reason}");
        }
        Loc.Language = "english";
        Check(before == CampaignFingerprint.Of(world) && rng == world.Random.State,
            "reading a delayed closure leaves the world unchanged");
        Console.WriteLine("PASS decision history: a delayed review preserves both dates without spoilers");
    }

    private static void CheckUnrelatedCard(Campaign original)
    {
        var world = Reload(original);
        var due = world.ScheduledEvents.Single();
        Day(world, due.Day);
        // A mod can put the same definition on the desk independently.
        // Its ID and date match the queued chapter, but the queue did not deliver it.
        var other = EventSystem.RaiseDefinition(world, world.Player.Id, EventCatalog.Find(due.EventId));
        Check(other is not null, "same definition can be raised independently");
        EventChains.RaiseDue(world);
        world = Reload(world);
        var pending = world.PendingEvents.Single();
        EventSystem.Resolve(world, pending, 0);
        world = Reload(world);
        Check(world.DeferredDecisions.Capture().Single() is { State: FollowUpState.Busy, Reply: "" } &&
            world.ScheduledEvents.Count == 1, "an independently raised card cannot answer a queued case with the same ID");
        Day(world, due.Day + 1);
        EventChains.RaiseDue(world);
        Check(world.DeferredDecisions.Capture().Single() is { State: FollowUpState.Changed, Reply: "" } &&
            world.PendingEvents.Count == 0, "a consumed one-shot chapter closes without copying the other reply");
        Console.WriteLine("PASS decision history: same ID, distinct deliveries");
    }

    private static void CheckMatchingOrders(Campaign original)
    {
        var world = Reload(original);
        // A non-era mod chapter can be scheduled twice on the same day. Only
        // the second booking belongs to the answer kept in private history.
        const string next = "industrial_bottlenecks";
        world.ScheduledEvents.Clear();
        world.DeferredDecisions.Restore(world, null);
        EventChains.FollowUp(world, world.Player, next, 2);
        EventChains.ContinueAfter(world, world.Player, next, 2, null, world.Chronicle.Entries.Single());
        world = Reload(world);
        Clock(world, "industrial");
        Day(world, world.ScheduledEvents.First().Day);
        EventChains.RaiseDue(world);
        var first = world.PendingEvents.Single();
        EventSystem.Resolve(world, first, 0);
        world = Reload(world);
        var paused = world.DeferredDecisions.Capture().Single();
        Console.WriteLine($"DECISION duplicate appointments: {paused.State}, scheduled={world.ScheduledEvents.Count}");
        Check(paused.State == FollowUpState.Busy && paused.Reply.Length == 0 && world.ScheduledEvents.Count == 1,
            "a prior untracked booking cannot answer this case");
        Clock(world, "industrial");
        Day(world, world.ElapsedDays + 1);
        EventChains.RaiseDue(world);
        var own = world.PendingEvents.Single();
        EventSystem.Resolve(world, own, 1);
        var final = Reload(world).DeferredDecisions.Capture().Single();
        Check(final.State == FollowUpState.Answered && final.Reply == own.Options[1].Title,
            "the matching appointment retains its own answer after reload");
    }

    private static void CheckAutomaticReplies(Campaign original)
    {
        var cabinet = Reload(original);
        var scheduled = cabinet.ScheduledEvents.Single();
        Day(cabinet, scheduled.Day);
        Delegation.Set(cabinet.Player, Delegation.Cabinet, true);
        var card = EventCatalog.Find(scheduled.EventId);
        var expected = card.Options[card.AutomaticChoice(cabinet, cabinet.Player)].Title;
        EventChains.RaiseDue(cabinet);
        var response = Reload(cabinet).DeferredDecisions.Capture().Single();
        Check(cabinet.PendingEvents.Count == 0 && response.State == FollowUpState.Answered &&
            response.Reply == expected, "the cabinet's same-day answer is the actual one");

        var expired = Reload(original);
        Day(expired, scheduled.Day);
        EventChains.RaiseDue(expired);
        var delivered = expired.PendingEvents.Single();
        Day(expired, delivered.ExpiresDay);
        expired.Defines.EventIntervalDays = 0;
        EventSystem.Tick(expired);
        response = Reload(expired).DeferredDecisions.Capture().Single();
        Check(response.State == FollowUpState.Expired && response.Reply == delivered.Options[1].Title &&
            expired.PendingEvents.Count == 0, "the deadline's default answer differs from an active reply");
        var notice = Loc.Format("history.decision.expired", expired.Date.Display(expired.Calendar));
        Check(DecisionNoteText.Describe(expired, response).Reason == notice + "\n" + Loc.Get(response.Reply),
            "an ordinary timeout retains the default notice and actual answer");

        var noClock = Reload(original);
        noClock.HistoricalEra = null;
        Day(noClock, scheduled.Day);
        EventChains.RaiseDue(noClock);
        Check(noClock.DeferredDecisions.Capture().Single().State == FollowUpState.Changed,
            "absence of an era clock is not evidence that the era changed");
        var incompatible = Reload(original);
        var prior = incompatible.DeferredDecisions.Capture().Single();
        incompatible.DeferredDecisions.Restore(incompatible, new[] { prior with { Era = "absolutism" } });
        Clock(incompatible, "absolutism");
        Day(incompatible, scheduled.Day);
        EventChains.RaiseDue(incompatible);
        Check(incompatible.DeferredDecisions.Capture().Single().State == FollowUpState.Changed,
            "an already incompatible mod chapter cannot invent a change of era");
        Console.WriteLine("PASS decision history: delegated, default and unknown outcomes are distinguished");
    }

    private static void CheckLoss()
    {
        var c = Start();
        var nation = c.Player;
        var map = c.ProvinceMap;
        for (int p = 1; p <= map.ProvinceCount; p++)
            if (map.ProvinceToNation[p] == nation.MapIndex) map.ProvinceToNation[p] = (ushort)c.Nations[1].MapIndex;
        c.InvalidateStateIndex();
        nation.Movement = new MovementState { Id = "qa_exile", Landless = true };
        Check(!c.HasOwnedLand(nation), "country lost its last province");
        Day(c, c.ScheduledEvents.Single().Day);
        EventChains.RaiseDue(c);
        c = Reload(c);
        var note = c.DeferredDecisions.Capture().Single();
        Check(note.State == FollowUpState.LandLost && Read(c).Single().HistoryStatus == Loc.Get("history.decision.lost_land") &&
            Read(c).Single().Reason ==
            Loc.Format("history.decision.land", c.Date.Display(c.Calendar)), "territorial closure is not an era change");
        Console.WriteLine("PASS decision history: loss of the last territory closes a country-only case");
    }

    private static void CheckStorage()
    {
        var c = Start();
        var snapshot = SaveSystem.ExportNetworkSnapshot(c, "");
        var peer = SaveSystem.ImportNetworkSnapshot(snapshot, "");
        Check(peer.Success && peer.Campaign.DeferredDecisions.Capture() is null, "LAN snapshot omits private annotations");
        var scenario = SaveSystem.ExportScenarioJson(c, "decision-test");
        Check(!scenario.Contains("DeferredDecisions", StringComparison.OrdinalIgnoreCase), "scenario exports omit the notes");
        var save = SaveSystem.CampaignSave.Capture(c, "");
        var row = save.DeferredDecisions.Single();
        c.Chronicle.Record(c, "era_choice", c.Player.Id, subject: row.Question, place: row.Choice, isPublic: false);
        var duplicate = SaveSystem.CampaignSave.Capture(c, "");
        duplicate.DeferredDecisions = new[] { row, row with { Sequence = c.Chronicle.Entries[^1].Sequence } };
        Check(Read(Load(duplicate)).Count == 1, "two private records cannot claim the same appointment");
        save.DeferredDecisions = null;
        var legacy = Load(save);
        Check(SaveSystem.FormatVersion == 2 && Read(legacy).Count == 0 && legacy.ScheduledEvents.Count == 1,
            "earlier save has no invented decision");
        var missing = row with { Next = "qa_disabled_mod", Question = "qa_disabled_mod.title", Choice = "A stored choice" };
        save.Chronicle[0] = save.Chronicle[0] with { Subject = missing.Question, Place = missing.Choice };
        save.DeferredDecisions = new[] { missing };
        save.ScheduledEvents = new() { new() { NationId = missing.Owner, EventId = missing.Next, Day = missing.Due } };
        var withoutMod = Reload(Load(save));
        Check(withoutMod.DeferredDecisions.Capture().Single() == missing && Read(withoutMod).Single().Description.Contains(missing.Choice),
            "missing catalogue during two saves leaves the original case intact");
        Day(withoutMod, missing.Due);
        EventChains.RaiseDue(withoutMod);
        Check(withoutMod.DeferredDecisions.Capture().Single().State == FollowUpState.Unavailable &&
            !Read(withoutMod).Single().Reason.Contains(missing.Next), "no leaked mod key or fabricated outcome");
        Console.WriteLine("PASS decision history: legacy defaults, absent mod and private network/scenario exports");
    }

    private static void CheckBounds(Campaign c)
    {
        var row = c.DeferredDecisions.Capture().Single();
        var history = new List<DecisionNote> { row, row, row with { Owner = -500 }, row with { Due = -1 } };
        for (int i = 1; i < 80; i++)
        {
            c.Chronicle.Record(c, "era_choice", c.Player.Id, subject: row.Question, place: row.Choice, isPublic: false);
            history.Add(row.Close(FollowUpState.Answered, row.Due) with { Sequence = row.Sequence + i });
        }
        Day(c, row.Due);
        var misattributed = history.Last() with { Owner = c.Nations[1].Id };
        history.Add(misattributed);
        c.DeferredDecisions.Restore(c, history.ToArray());
        var saved = c.DeferredDecisions.Capture();
        Check(saved.Length == DeferredDecisions.PerCountry && saved.First() == row &&
            saved.Last().Sequence == row.Sequence + 79 && saved.All(x => x.Owner == c.Player.Id),
            "one active case survives bounded terminal history and malformed duplicates");
        for (int i = 0; i <= WorldChronicle.Capacity; i++)
            c.Chronicle.Record(c, "qa_activity", c.Player.Id, isPublic: false);
        var copy = Reload(c);
        Check(copy.DeferredDecisions.Capture().SequenceEqual(saved) && copy.Chronicle.Entries.All(e => e.Kind != "era_choice"),
            "global chronicle turnover does not lose a pending review");
        Console.WriteLine("PASS decision history: bounded per country, independent of yearly growth and chronicle rollover");
    }
}
