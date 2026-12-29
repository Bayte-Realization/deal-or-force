// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Eras;

internal static partial class PortCourtTests
{
    private const int Port = 3003;
    private const string Root = "era_imperialism_port_court";
    private const string Era = "imperialism";

    [TestSuite("--port-court-only", IncludeInDefaultRun = false,
        Description = "Two-party port hearings on a real lease, notices, control, consent, expiry and private records")]
    public static void Run()
    {
        using var catalogs = new ScenarioCatalogScope();
        EventCatalog.ResetCatalog();
        string language = Loc.Language;
        try
        {
            Rules();
            ExitWarning();
            DataOverride();
            HostAndGuest();
            Conditions();
            Consent();
            Lapse();
            NoPower();
            Cabinets();
            Check(Play("english") == Play("russian"), "different languages, same orders and fingerprint");
            TimeoutReceipt();
        }
        finally { Loc.Language = language; }
    }

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("Port court: " + detail);
    }

    private static void Rules()
    {
        var path = GameDataLoader.FindDataFile("events", "69_port_court.json");
        var text = File.ReadAllText(path);
        var errors = new List<string>();
        var cards = EventCatalog.Read(text, errors);
        Check(errors.Count == 0 && cards.Count == 4, "catalogue " + string.Join(" / ", errors));
        var owner = cards.Single(x => x.Id == Root);
        Check(owner.Options.Length == 3 && owner.Options.All(x => x.NextDays == 21) &&
            cards.All(x => x.PortCourt is not null && x.Weight == 0 && x.Era == Era &&
                !EventCatalog.Ambient.Any(a => a.Id == x.Id)), "isolated, delayed decisions");
        foreach (var language in new[] { "english", "russian" })
        {
            var words = Loc.Keys(language);
            Check(cards.All(x => words.Contains(x.Title) && words.Contains(x.Description) &&
                x.Options.All(o => words.Contains(o.Title) && words.Contains(o.Consequence))), language + " captions");
        }
        foreach (var invalid in new[] { text.Replace("\"owner\"", "\"stranger\""),
                     text.Replace("\"paid_option\": 2", "\"paid_option\": -1"),
                     text.Replace("\"weeks\": 1", "\"weeks\": 0"),
                     text.Replace("\"weight\": 0", "\"weight\": 1"),
                     text.Replace("\"next_days\": 21", "\"next_days\": 0") })
        {
            errors.Clear();
            EventCatalog.Read(invalid, errors);
            Check(errors.Any(e => e.Contains("port_court")), "diagnose unsafe court rule");
        }
        Console.WriteLine("PASS port court: bilingual cards, deterministic routing, invalid mod diagnostics");
    }

    private static void Day(Campaign c, int target)
    {
        var date = c.Date;
        date.Advance((target - c.ElapsedDays) * 24);
        c.Date = date;
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, 24L * target);
    }

    private static void Stage(Campaign c, string id)
    {
        c.ScenarioMeta = new ScenarioMetadata { EraSet = EraSets.DefaultSetId, Era = LateModernEra.StageId(0) };
        c.ScenarioFlags = new HashSet<string> { ScenarioWorld.AuthoritativeProvinces };
        int i = Enumerable.Range(0, LateModernEra.StageCount).Single(k => LateModernEra.StageId(k) == id);
        c.HistoricalEra = LateModernEra.Restore(c, new EraClock(i, 0, 0, 0, 0), true);
    }

    private static Campaign World(bool disputed = true, bool leased = true)
    {
        var c = LandArrangementTests.Fixture();
        c.ConfigureSinglePlayer(1);
        c.AddHumanSeat(0);
        c.Date = new GameDate(1888, 1, 1);
        Stage(c, Era);
        var port = c.StateByMapIndex(Port);
        port.Buildings[BuildingKind.Port] = 1;
        if (disputed) port.Claims.Add(c.Nations[0].Tag);
        foreach (var n in c.Nations) n.PoliticalPoints = 20;
        if (leased) LandArrangementSystem.Grant(c, c.Nations[1], c.Nations[0],
            new[] { Port }, 1, 52f, "naval_base", "agreed");
        return c;
    }

    private static void Week(Campaign c, int day = 5)
    {
        Day(c, day);
        LandArrangementSystem.Tick(c);
        LandArrangementSystem.Enforce(c);
    }

    private static Campaign Reload(Campaign c)
    {
        var map = c.ProvinceMap;
        using var stream = new MemoryStream();
        SaveSystem.WriteBinary(stream, SaveSystem.CampaignSave.Capture(c, ""), null, SaveContainer.BrotliCodec, 1);
        stream.Position = 0;
        var copy = SaveSystem.ReadBinary(stream).Restore();
        // This synthetic scenario supplies its own raster and clock.
        copy.AttachProvinceTopology(map);
        Stage(copy, Era);
        return copy;
    }

    private static void Conditions()
    {
        foreach (var stop in new[] { "no lease", "no dispute", "no port", "presence", "clock", "industrial",
                     "total_war", "notice", "ended", "third party", "disabled" })
        {
            var c = World(stop != "no dispute", stop != "no lease");
            switch (stop)
            {
                case "no port": c.StateByMapIndex(Port).Buildings.Clear(); break;
                case "presence": c.LandArrangements.Single().Kind = "presence"; break;
                case "clock": c.HistoricalEra = null; break;
                case "industrial": case "total_war": Stage(c, stop); break;
                case "notice": End(c); break;
                case "ended": c.LandArrangements.Single().EndDay = 5; break;
                case "third party": Occupy(c); break;
                case "disabled": c.SetFeature("events", false); break;
            }
            Week(c);
            Check(!c.PendingEvents.Any(p => p.Court is not null) && !c.Player.EventMemory.ContainsKey(Root) &&
                EventSystem.RaiseDefinition(c, 1, EventCatalog.Find(Root)) is null, "gate " + stop);
        }
        var unpaid = World(disputed: false);
        unpaid.Nations[0].Treasury = .5f;
        float old = unpaid.Nations[1].Treasury;
        Week(unpaid);
        Check(unpaid.PendingEvents.Single().Court is { Arrears: true } && unpaid.Nations[1].Treasury == old &&
            unpaid.LandArrangements.Single().UnpaidWeeks == 1, "an unpaid week is a dispute, not money");
        var last = World(disputed: false);
        last.Defines.LeaseUnpaidWeeks = 1;
        last.Nations[0].Treasury = .5f;
        Week(last);
        Check(last.PendingEvents.Count == 0 && last.LandArrangements.Single().LeavingOnDay > 5,
            "a final default starts notice before the proposal");
        Console.WriteLine("PASS port court: eleven gates, arrears and automatic notice");
    }

    private static void Answer(Campaign c, int issuer, int id, int index)
    {
        var input = new ResolveCampaignEventCommand { IssuerId = issuer, EventId = id, OptionIndex = index };
        if (!NetworkCommandCodec.TryEncode(input, out var type, out var json) ||
            !NetworkCommandCodec.TryDecode(type, json, out var decoded)) throw new Exception("event codec");
        c.Commands.Enqueue(decoded);
        c.Commands.ApplyAll(c);
    }

    private static void End(Campaign c)
    {
        var command = new LandArrangementCommand
        {
            IssuerId = 1, RegionMapIndex = Port, Action = "end_lease", ArrangementId = c.LandArrangements.Single().Id
        };
        c.Commands.Enqueue(command);
        c.Commands.ApplyAll(c);
        Check(command.Done, "ordinary owner notice");
    }

    private static void Occupy(Campaign c)
    {
        c.AddNation(new Nation { Tag = "CCC", Name = "Third", MapIndex = 502, Population = 900000 });
        c.Wars.Add(new StrategicWar { Id = 5, AttackerId = 2, DefenderId = 1 });
        c.MarkWarsChanged();
        c.SetProvinceController(c.ProvinceMap.ProvincesOfState(Port)[0], 502);
    }

    private static Campaign Proposal(int route)
    {
        var c = World();
        Week(c);
        var motion = c.PendingEvents.Single();
        Check(motion.NationId == 1 && motion.EraEventId == Root && motion.Court is { Hearing: false, Fee: 1f },
            "only the owner gets the motion");
        Answer(c, 1, motion.Id, route);
        var due = c.ScheduledEvents.Single();
        Check(due.NationId == 0 && due.Day == 26 && due.Court is { Hearing: true } &&
            (due.Court.Fee == 1f) == (route == 2), "exact recipient and fee authorization");
        return c;
    }

    private static PendingCampaignEvent Deliver(Campaign c)
    {
        Day(c, c.ScheduledEvents.Single().Day);
        EventChains.RaiseDue(c);
        return c.PendingEvents.Single(p => p.Court is not null);
    }

    private static float Charges(Nation n) => n.LedgerWeek?[MoneyLedger.FlowCount + (int)MoneyFlow.EventsAndDecisions] ?? 0f;

    private static void Consent()
    {
        foreach (int route in new[] { 0, 1, 2 })
        foreach (int reply in new[] { 0, 1 })
        {
            var c = Proposal(route);
            var (owner, tenant) = (c.Nations[1], c.Nations[0]);
            var cash = (owner.Treasury, tenant.Treasury);
            Check(owner.Stability == .6f + new[] { .003f, -.003f, 0f }[route], "owner's chosen policy");
            var hearing = Deliver(c);
            Check(hearing.NationId == 0 && hearing.EraEventId == EventCatalog.Find(Root).Options[route].Next,
                "holder receives the exact case");
            var hash = CampaignFingerprint.ForNetwork(c);
            Answer(c, 1, hearing.Id, reply);
            Answer(c, 0, hearing.Id, -1);
            Answer(c, 0, hearing.Id, hearing.Options.Length);
            Check(hash == CampaignFingerprint.ForNetwork(c) && c.PendingEvents.Contains(hearing), "wrong seat and invalid indexes");
            Answer(c, 0, hearing.Id, reply);
            hash = CampaignFingerprint.ForNetwork(c);
            Answer(c, 0, hearing.Id, reply);
            float fee = route == 2 && reply == 0 ? 1f : 0f;
            Check(hash == CampaignFingerprint.ForNetwork(c) && c.PendingEvents.Count == 0 &&
                owner.Treasury == cash.Item1 - fee && tenant.Treasury == cash.Item2 - fee &&
                Charges(owner) == -fee && Charges(tenant) == -fee, "at most one paired payment");
            float support = reply == 0 ? (route == 2 ? .004f : .003f) : (route == 0 ? -.002f : 0f);
            int points = route == 0 ? (reply == 1 ? 1 : -1) : (reply == 1 ? -1 : 0);
            Check(tenant.Stability == .7f + support && tenant.PoliticalPoints == 20 + points,
                "holder's choice changes public support and political points");
            var relation = CampaignDiplomacy.Peek(c, owner.Id, tenant.Id);
            Check(relation.Reasons.Any(r => r.Id == "joint_port_court") == (fee > 0) &&
                c.Chronicle.Read(1, 1, false).Single(x => x.Kind == "port_court").Subject == hearing.Options[reply].Title &&
                !c.Chronicle.Read(2, 1, false).Any(x => x.Kind == "port_court") &&
                c.DeferredDecisions.Capture().Single().State == FollowUpState.Answered, "outcome and privacy");
            Week(c, 33);
            Check(c.PendingEvents.Count == 0 && c.ScheduledEvents.Count == 0, "the owner does not retry the same case");
        }
        foreach (var poor in new[] { 0, 1 })
        {
            var c = Proposal(2);
            var hearing = Deliver(c);
            c.Nations[poor].Treasury = .99f;
            var cash = c.Nations.Select(n => n.Treasury).ToArray();
            var stability = c.Nations[0].Stability;
            Answer(c, 0, hearing.Id, 0);
            Check(cash.SequenceEqual(c.Nations.Select(n => n.Treasury)) && c.Nations[0].Stability == stability &&
                c.Nations.All(n => Charges(n) == 0) && c.DeferredDecisions.Capture().Single().Reply == "port_court.unfunded",
                "cannot fund the bench on one treasury");
        }
        Console.WriteLine("PASS port court: all six replies, network issuer, replay, ledger and insufficient funds on either side");
    }

    private static void Lapse()
    {
        var c = World();
        c.LandArrangements.Single().EndDay = 26;
        Week(c);
        Answer(c, 1, c.PendingEvents.Single().Id, 1);
        Week(c, 26);
        var offer = c.LeaseOffers.Single();
        Check(offer.State == "pending" && offer.Renewal, "ordinary renewal offered");
        EventChains.RaiseDue(c);
        Check(c.PendingEvents.Count == 0 && c.ScheduledEvents.Count == 0 && offer.State == "pending" &&
            c.LandArrangements.Single().EndDay == 26 && c.DeferredDecisions.Capture().Single().Reply == "port_court.local",
            "expiry on hearing day leaves the renewal to its owner");
        c = World();
        c.LandArrangements.Single().EndDay = 12;
        Week(c);
        Answer(c, 1, c.PendingEvents.Single().Id, 2);
        Week(c, 12);
        Check(LandArrangementSystem.Answer(c, c.Nations[1], c.LeaseOffers.Single().Id, true, out _),
            "owner renews the lease before the old hearing");
        var renewed = c.LandArrangements.Single().EndDay;
        Day(c, 26);
        EventChains.RaiseDue(c);
        Check(c.PendingEvents.Count == 0 && c.ScheduledEvents.Count == 0 &&
            c.LandArrangements.Single().EndDay == renewed && c.Nations.All(n => Charges(n) == 0),
            "same contract number does not carry an earlier consent into the new term");
        c = Proposal(2);
        c.Defines.LeaseGraceDays = 1;
        End(c);
        var lease = c.LandArrangements.Single();
        Check(lease.LeavingOnDay == 12, "minimum notice");
        Day(c, 11);
        LandArrangementSystem.Enforce(c);
        Check(c.LandArrangements.Contains(lease), "no early withdrawal");
        Day(c, 12);
        LandArrangementSystem.Enforce(c);
        Check(c.LandArrangements.Count == 0, "ordinary departure on day seven of notice");
        c = Reload(c);
        Day(c, 26);
        EventChains.RaiseDue(c);
        c = Reload(Reload(c));
        var note = c.DeferredDecisions.Capture().Single();
        Check(c.LandArrangements.Count == 0 && c.PendingEvents.Count == 0 && c.ScheduledEvents.Count == 0 &&
            note.State == FollowUpState.Changed && note.Reply == "port_court.local" &&
            c.Chronicle.Read(1, 1, false).Count(e => e.Kind == "port_court") == 1 &&
            c.Nations.All(n => Charges(n) == 0), "private record survives departure and double reload");
        Console.WriteLine("PASS port court: renewal, notice floor, withdrawal, dated record after the lease disappears");
    }

    private static void NoPower()
    {
        foreach (var why in new[] { "owner", "war", "occupation", "notice", "expiry", "replacement", "era", "timeout" })
        {
            var c = Proposal(2);
            var held = Deliver(c);
            var lease = c.LandArrangements.Single();
            switch (why)
            {
                case "owner": c.StateByMapIndex(Port).NationMapIndex = 502; break;
                case "war":
                    c.Wars.Add(new StrategicWar { Id = 9, AttackerId = 0, DefenderId = 1 });
                    c.MarkWarsChanged();
                    break;
                case "occupation": Occupy(c); break;
                case "notice": End(c); break;
                case "expiry": Day(c, lease.EndDay); break;
                case "replacement":
                    LandArrangementSystem.Withdraw(c, lease);
                    LandArrangementSystem.Grant(c, c.Nations[1], c.Nations[0], new[] { Port }, 1, 52f, "naval_base", "agreed");
                    break;
                case "era": Stage(c, "total_war"); break;
                case "timeout": Day(c, held.ExpiresDay); break;
            }
            var control = c.ProvinceController.ToArray();
            float stability = c.Nations[0].Stability;
            var live = c.LandArrangements.Single();
            var identity = (live.Id, live.EndDay, live.LeavingOnDay);
            Answer(c, 0, held.Id, 0);
            Check(c.PendingEvents.Count == 0 && c.ScheduledEvents.Count == 0 && control.SequenceEqual(c.ProvinceController) &&
                c.Nations.All(n => Charges(n) == 0) && c.Nations[0].Stability == stability &&
                identity == (live.Id, live.EndDay, live.LeavingOnDay) &&
                c.DeferredDecisions.Capture().Single().State != FollowUpState.Answered, "stale hearing " + why);
        }
        var world = World();
        Week(world);
        var proposal = world.PendingEvents.Single();
        End(world);
        Answer(world, 1, proposal.Id, 0);
        Check(world.PendingEvents.Count == 0 && world.ScheduledEvents.Count == 0 && world.Nations[1].Stability == .6f,
            "a stale opening cannot apply even the first effect");
        Console.WriteLine("PASS port court: expiry, notice, war, title, army, replacement, era and late human reply");
    }

    private static void TimeoutReceipt()
    {
        var c = Proposal(2);
        var hearing = Deliver(c);
        Day(c, hearing.ExpiresDay);
        c.Defines.EventIntervalDays = 0;
        EventSystem.Tick(c);
        Check(!c.PendingEvents.Contains(hearing) && c.Nations.All(n => Charges(n) == 0), "expiry cannot charge either party");
        c = Reload(c);
        var note = c.DeferredDecisions.Capture().Single();
        Check(note is { State: FollowUpState.Expired, Reply: "port_court.timeout" }, "hearing lapsed without a ruling");
        foreach (var language in new[] { "english", "russian" })
        {
            Loc.Language = language;
            var view = DecisionNoteText.Describe(c, note);
            string expected = c.Date.Display(c.Calendar) + " · " + Loc.Get("port_court.timeout");
            Check(view.HistoryStatus == Loc.Get("history.decision.timeout") && view.Reason == expected,
                language + " show one dated receipt without a default judgment");
        }
    }

    private static void Cabinets()
    {
        foreach (bool delegated in new[] { true, false })
        foreach (int path in new[] { 0, 1, 2 })
        {
            var c = World();
            if (delegated)
                foreach (var n in c.Nations) Delegation.Set(n, Delegation.Cabinet, true);
            else
            {
                c.HumanSeats.Clear();
                foreach (var n in c.Nations) n.IsHuman = n.IsPlayer = false;
            }
            c.Nations[1].Stability = path == 2 ? .7f : .6f;
            c.Nations[1].WeeklyBalance = path == 0 ? -1 : 1;
            c.Nations[0].WeeklyBalance = 1;
            Week(c);
            var booking = c.ScheduledEvents.Single();
            Check(booking.EventId == EventCatalog.Find(Root).Options[path].Next, "automatic proposal " + path);
            Day(c, booking.Day);
            EventChains.RaiseDue(c);
            Check(c.PendingEvents.Count == 0 && c.ScheduledEvents.Count == 0 &&
                c.Nations.All(n => Charges(n) == (path == 2 ? -1 : 0)) &&
                (!delegated || c.DeferredDecisions.Capture().Single().State == FollowUpState.Answered),
                "automatic review " + path);
        }
        Console.WriteLine("PASS port court: both AI governments and delegated cabinets can answer without a window");
    }

    private static ulong Play(string language)
    {
        Loc.Language = language;
        var c = World();
        Week(c);
        c = Reload(c);
        var motion = c.PendingEvents.Single();
        Check(PortCourt.Article(c, motion).Contains(c.StateByMapIndex(Port).DisplayName) &&
            motion.Court.Price().Contains(language == "russian" ? "млрд" : "bn"), "port and amount " + language);
        Answer(c, 1, motion.Id, 2);
        c = Reload(c);
        var booking = c.ScheduledEvents.Single();
        var original = booking.Court;
        var hash = CampaignFingerprint.ForNetwork(c);
        booking.Court = original with { LeaseId = original.LeaseId + 1 };
        Check(hash != CampaignFingerprint.ForNetwork(c), "schedule fingerprint covers the lease");
        booking.Court = original;
        var other = EventSystem.RaiseDefinition(c, 0, new CampaignEventDefinition
        {
            Id = "other", Options = new[] { new CampaignEventOption { Title = "Read" } }
        });
        Day(c, booking.Day);
        EventChains.RaiseDue(c);
        Check(c.DeferredDecisions.Capture().Single().State == FollowUpState.Busy &&
            c.PendingEvents.Single() == other, "do not replace another event");
        Answer(c, 0, other.Id, 0);
        Day(c, booking.Day + 1);
        EventChains.RaiseDue(c);
        c = Reload(c);
        var hearing = c.PendingEvents.Single();
        var note = c.DeferredDecisions.Capture().Single();
        Check(note.State == FollowUpState.Delivered && note.BusyDay == booking.Day &&
            DecisionNoteText.Describe(c, note).HistoryStatus == Loc.Get("port_court.wait"), "owner sees the pending reply");
        hash = CampaignFingerprint.ForNetwork(c);
        original = hearing.Court;
        hearing.Court = original with { Fee = 2 };
        Check(hash != CampaignFingerprint.ForNetwork(c), "pending fingerprint covers consent and cost");
        hearing.Court = original;
        Answer(c, 0, hearing.Id, 0);
        c = Reload(c);
        Check(c.DeferredDecisions.Capture().Single().State == FollowUpState.Answered &&
            c.Nations.All(n => Charges(n) == -1), "reply and both charges survive reload");
        hash = CampaignFingerprint.ForNetwork(c);
        Console.WriteLine(FormattableString.Invariant(
            $"COURT {language} due={booking.Day} reply={c.ElapsedDays} fee={original.Fee:R} owner={c.Nations[1].Treasury:R} holder={c.Nations[0].Treasury:R} hash={hash:x16}"));
        return hash;
    }


    private static void ExitWarning()
    {
        var c = Proposal(2);
        var lease = c.LandArrangements.Single();
        string warning = Loc.Get("port_court.exit");
        string Preview(string action) => LandArrangementSystem.ExitPreview(c, lease, action, c.StateByMapIndex(Port));
        Check(Preview("end_lease").Contains(warning), "owner knows the court will close");
        c.SetPlayer(0);
        Check(!Preview("withdraw").Contains(warning), "no advance disclosure to the tenant");
        var hearing = Deliver(c);
        Check(Preview("withdraw").Contains(warning), "tenant sees the impact before withdrawing");
        Answer(c, 0, hearing.Id, 0);
        Check(!Preview("withdraw").Contains(warning), "a concluded hearing no longer changes the exit preview");
    }

    private static void DataOverride()
    {
        var path = GameDataLoader.FindDataFile("events", "69_port_court.json");
        var text = File.ReadAllText(path);
        var errors = new List<string>();
        try
        {
            var c = Proposal(2);
            EventCatalog.Load(text.Replace(Root, Root + "_copy"), errors);
            Week(c, 12);
            Check(c.PendingEvents.Count == 0 && c.ScheduledEvents.Count == 1, "one active case per contract");
            EventCatalog.ResetCatalog();
            EventCatalog.Load(text.Replace("\"weeks\": 1", "\"weeks\": 0.5"), errors);
            Check(errors.Count == 0, "valid mod price");
            Day(c, 26);
            EventChains.RaiseDue(c);
            Check(c.PendingEvents.Count == 0 && c.Nations.All(n => Charges(n) == 0),
                "a changed tariff cannot use an earlier approval");
            c = World();
            Week(c);
            var prompt = c.PendingEvents.Single();
            Check(prompt.Court.Fee == .5f, "a new motion uses the new tariff");
            Answer(c, 1, prompt.Id, 2);
            var hearing = Deliver(c);
            Answer(c, 0, hearing.Id, 0);
            Check(c.Nations.All(n => Charges(n) == -.5f), "modified symmetric charge");
            EventCatalog.Load("{\"" + Root + "\":{\"remove\":true}}", errors);
            Check(EventCatalog.Find(Root) is null && errors.Count == 0, "mod removes the petition");
            c = World();
            Week(c);
            Check(c.PendingEvents.Count == 0, "disabled story cannot open");
        }
        finally { EventCatalog.ResetCatalog(); }
        Console.WriteLine("PASS port court: data override, prior consent invalidation and removal");
    }

    private static Campaign Reconnect(Campaign source)
    {
        var bytes = SaveSystem.ExportNetworkSnapshot(source, "court");
        var loaded = SaveSystem.ImportNetworkSnapshot(bytes, "court");
        Check(loaded.Success, "network import " + loaded.Warning);
        var peer = loaded.Campaign;
        if (peer.ProvinceMap is null) peer.AttachProvinceTopology(source.ProvinceMap.CloneForOverrides());
        Stage(peer, Era);
        peer.SetPlayer(0);
        Check(peer.DeferredDecisions.Capture() is null, "local journal is not a wire authority");
        return peer;
    }

    private static void HostAndGuest()
    {
        var host = Reload(Proposal(2));
        var peer = Reconnect(host);
        Check(host.ScheduledEvents.Single().Court == peer.ScheduledEvents.Single().Court, "snapshot retains referral");
        var item = Deliver(host);
        var guestItem = Deliver(peer);
        Check(item.Court == guestItem.Court && item.Id == guestItem.Id, "same appointment after joining");
        peer = Reconnect(host);
        var before = CampaignFingerprint.ForNetwork(peer);
        ICampaignCommand request = null;
        peer.Commands.SubmitInterceptor = input => { request = input; return true; };
        try { Answer(peer, 0, item.Id, 0); }
        finally { peer.Commands.SubmitInterceptor = null; }
        Check(request is ResolveCampaignEventCommand && CampaignFingerprint.ForNetwork(peer) == before &&
            peer.Nations.All(n => Charges(n) == 0), "the guest does not decide the amount or settle the bill");
        if (!NetworkCommandCodec.TryEncode(request, out var type, out var json))
            throw new Exception("court request encoding");
        Check(!json.Contains("Court") && !json.Contains("Fee") && !json.Contains("LeaseId"), "no terms on the wire");
        var supplied = json.TrimEnd('}') + ",\"Fee\":900,\"LeaseId\":111,\"HolderId\":1}";
        if (!NetworkCommandCodec.TryDecode(type, supplied, out var command)) throw new Exception("court command");
        host.Commands.Enqueue(command);
        host.Commands.ApplyAll(host);
        Answer(peer, 0, item.Id, 0);
        Answer(host, 0, item.Id, 0);
        var left = CampaignFingerprint.ForNetwork(host);
        var right = CampaignFingerprint.ForNetwork(peer);
        Check(left == right && host.Nations.All(n => Charges(n) == -1) && peer.Nations.All(n => Charges(n) == -1),
            $"host ruling and replay {left:x16}/{right:x16}");
        End(host);
        var exit = host.LandArrangements.Single().LeavingOnDay;
        Day(host, exit);
        LandArrangementSystem.Enforce(host);
        host = Reload(host);
        var result = host.Chronicle.Read(1, 1, false).Single(e => e.Kind == "port_court");
        Check(host.LandArrangements.Count == 0 && host.DeferredDecisions.Capture().Single().Reply == result.Subject &&
            host.Nations.All(n => Charges(n) == -1), "withdrawal does not reverse or repeat a completed award");
        foreach (var language in new[] { "english", "russian" })
        {
            Loc.Language = language;
            var text = NewsFeed.TextFor(host, result);
            Check(text.Contains(Loc.Get(result.Subject)) && text.Contains(result.Place) && !text.Contains("port_court"),
                "localized decision after withdrawal in " + language);
        }
        Console.WriteLine($"PASS port court: two host snapshots, intercepted guest order and replay {left:x16}");
    }

    [TestSuite("--port-court-worlds-only", IncludeInDefaultRun = false,
        Description = "Actual 1619 and 1854 map, normal era gates, port lease, both replies and an early termination")]
    public static void HistoricalMaps()
    {
        using var catalogs = new ScenarioCatalogScope();
        foreach (var year in new[] { "1854", "1619" }) HistoricalMap(year);
    }

    private static void HistoricalMap(string year)
    {
        var c = ScenarioLibrary.Create(ScenarioLibrary.Find(year), 42);
        Check(ScenarioWorldCheck.AttachMap(c, out var error), year + " map " + error);
        Check(c.HistoricalEra is { Continuous: true } && c.HistoricalEra.Id != Era, year + " opening");
        // Exercise the scenario's own clock at each historical upper bound.
        // This is a jurisdiction test on the opening map, not a long campaign simulation.
        var start = new HistoricalDate(c.Date.Year, c.Date.Month, c.Date.Day);
        foreach (int boundary in new[] { 1720, 1815, 1875, 1905 })
        {
            if (boundary <= start.Year) continue;
            int day = new HistoricalDate(boundary, 1, 1).DayNumber - start.DayNumber;
            Day(c, day + (7 - day % 7) % 7);
            LateModernEra.Tick(c);
        }
        Check(c.HistoricalEra.Id == Era && c.FeatureEnabled("events") && c.FeatureEnabled("land_arrangements"),
            year + " reached " + c.HistoricalEra.Id);
        var coast = c.States.Where(s => !s.Unclaimed && Waterfront.OfRegion(c, s) == WaterAccess.Sea &&
            c.NationByMapIndex(s.NationMapIndex) is { } own && !c.IsRetired(own) &&
            own.CapitalStateMapIndex != s.MapIndex && HeldByOwner(c, s)).OrderBy(s => s.MapIndex).ToArray();
        var sites = coast.Where(s => ConstructionAdmission.Refusal(c, c.NationByMapIndex(s.NationMapIndex),
            s, BuildingKind.Port).Length == 0).ToArray();
        var tenants = c.Nations.Where(n => !c.IsRetired(n) && !n.Landless && n.Movement is null)
            .OrderByDescending(n => n.Treasury).ToArray();
        var claims = (from s in sites from n in tenants
            where s.NationMapIndex != n.MapIndex && TerritorialClaims.TitleOf(c, n, s) != TerritorialTitle.None &&
                LandArrangementSystem.LeaseRefusal(c, n, s).Length == 0
            orderby c.NationByMapIndex(s.NationMapIndex).Treasury descending
            select (s, n)).ToList();
        Check(claims.Count > 0, year + " disputed and affordable port site among " + sites.Length);
        var (port, tenant) = claims[0];
        var owner = c.NationByMapIndex(port.NationMapIndex);
        c.ConfigureSinglePlayer(owner.Id);
        c.AddHumanSeat(tenant.Id);
        int startDay = c.ElapsedDays;
        new QueueConstructionCommand { IssuerId = owner.Id, StateMapIndex = port.MapIndex,
            Building = BuildingKind.Port }.Apply(c);
        var project = c.Construction.Single(site => site.StateMapIndex == port.MapIndex && site.Building == BuildingKind.Port);
        for (int day = 0; day < 730 && c.Construction.Contains(project); day++)
        {
            Day(c, c.ElapsedDays + 1);
            ConstructionSystem.Tick(c);
        }
        Check(!c.Construction.Contains(project) && project.Paid > 0 &&
            port.Buildings.GetValueOrDefault(BuildingKind.Port) > 0,
            $"{year} paid construction at {port.Id}, paid {project.Paid:R}/{project.Cost:R}");
        int buildDays = c.ElapsedDays - startDay;
        new LandArrangementCommand { IssuerId = tenant.Id, Action = "request_lease", RegionMapIndex = port.MapIndex,
            Years = 5 }.Apply(c);
        var offer = c.LeaseOffers.Single(x => x.ToId == owner.Id && x.FromId == tenant.Id && x.Region == port.MapIndex);
        new LandArrangementCommand { IssuerId = owner.Id, Action = "accept_offer", OfferId = offer.Id }.Apply(c);
        var lease = LandArrangementSystem.Covering(c, port.MapIndex);
        Check(lease is not null && lease.HolderId == tenant.Id, year + " signed lease");
        Week(c, c.ElapsedDays + (12 - c.ElapsedDays % 7) % 7);
        var held = c.PendingEvents.Single(p => p.NationId == owner.Id && p.Court?.LeaseId == lease.Id);
        Check(!held.Court.Arrears, "territorial dispute with the first rent paid " + year);
        int route = year == "1854" ? 2 : 1;
        Answer(c, owner.Id, held.Id, route);
        var hearing = c.ScheduledEvents.Single(e => e.Court?.LeaseId == lease.Id);
        var originalEnd = lease.EndDay;
        if (year == "1619")
            new LandArrangementCommand { IssuerId = owner.Id, RegionMapIndex = port.MapIndex, Action = "end_lease",
                ArrangementId = lease.Id }.Apply(c);
        for (int day = c.ElapsedDays + 7; day <= hearing.Day; day += 7) Week(c, day);
        var rentBalance = (owner.Treasury, tenant.Treasury);
        EventChains.RaiseDue(c);
        if (year == "1854")
        {
            var next = c.PendingEvents.Single(p => p.Court?.LeaseId == lease.Id);
            Answer(c, tenant.Id, next.Id, 0);
        }
        float fee = year == "1854" ? lease.RentPerYear / 52f : 0f;
        Check(owner.Treasury == rentBalance.Item1 - fee && tenant.Treasury == rentBalance.Item2 - fee,
            year + " only the agreed amount, separate from ordinary rent");
        var note = c.DeferredDecisions.Capture().Single(n => n.Owner == owner.Id);
        Check(note.State == (year == "1854" ? FollowUpState.Answered : FollowUpState.Changed) &&
            lease.EndDay == originalEnd && (lease.LeavingOnDay >= 0) == (year == "1619") &&
            !c.PendingEvents.Any(p => p.Court?.LeaseId == lease.Id), year + " case outcome and unchanged term");
        Console.WriteLine(FormattableString.Invariant(
            $"PASS port court {year} coasts={coast.Length} buildable={sites.Length} claim_pairs={claims.Count} owner={owner.Tag} tenant={tenant.Tag} area={port.Id} days_built={buildDays} paid={project.Paid:R} annual={lease.RentPerYear:R} court_fee={fee:R} day={hearing.Day} outcome={note.State} leave={lease.LeavingOnDay}"));
    }

    private static bool HeldByOwner(Campaign c, ScenarioState port)
    {
        bool owned = false;
        foreach (int p in c.ProvinceMap.ProvincesOfState(port.MapIndex))
        {
            if (c.ProvinceMap.IsWater(p)) continue;
            if (c.ProvinceMap.ProvinceToNation[p] != port.NationMapIndex ||
                c.ProvinceController[p] != port.NationMapIndex) return false;
            owned = true;
        }
        return owned;
    }
}
