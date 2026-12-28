// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Eras;

internal static class NewspaperArchiveTests
{
    private const string Root = "era_globalisation_bound_volumes";
    private const string Era = "globalisation";
    private static readonly string[] Access = { "archive_exclusive_rights", "archive_reading_pass", "archive_public_index" };

    [TestSuite("--newspaper-archive-only", IncludeInDefaultRun = false,
        Description = "Archive rights, one-off revenue, residents' subscription, expiry and public access")]
    public static void Run()
    {
        ModifierCatalog.ResetCatalog();
        EventCatalog.ResetCatalog();
        var cards = CheckContent();
        var world = World();
        var root = cards.Single(x => x.Id == Root);
        var reader = world.Player;
        var early = World(55);
        Check(!root.Eligible(early, early.Player), "no proposal before eight weeks in this era");
        foreach (var state in world.StatesOf(reader)) state.Urbanization = .40f;
        Check(!root.Eligible(world, reader), "low urbanisation blocks the proposal");
        foreach (var state in world.StatesOf(reader)) state.Urbanization = .60f;
        reader.Literacy = .5f;
        Check(!root.Eligible(world, reader), "low literacy blocks the proposal");
        reader.Literacy = .8f;
        reader.Technologies.Clear();
        Check(!root.Eligible(world, reader), "no digital access yet");
        reader.Technologies.Add("digital_education");
        Check(root.Eligible(world, reader), "digital city qualifies");
        Clock(world, "late_cold_war");
        EventSystem.DealEraEvent(world, reader, world.HistoricalEra.Id);
        Check(!reader.EventMemory.ContainsKey(Root), "the previous era cannot draw this story");
        world.HistoricalEra = null;
        Check(!root.Eligible(world, reader), "a calendar date alone does not grant an era");
        var pilot = World();
        pilot.ScenarioMeta = new ScenarioMetadata { EraSet = LateModernEra.SetId, Era = "late_cold_war" };
        pilot.HistoricalEra = LateModernEra.Restore(pilot, new EraClock(1, 0, 0, 0, 0), true);
        Check(EventSystem.DealEraEvent(pilot, pilot.Player, pilot.HistoricalEra.Id) &&
            pilot.PendingEvents.Single().EraEventId == Root, "globalisation on the shorter timeline");
        foreach (var path in new[] { 0, 1, 2 })
        {
            CheckPath(path, 0);
            CheckPath(path, 1);
            CheckAutomatic(path, cabinet: true);
            CheckAutomatic(path, cabinet: false);
        }
        CheckEndOfEra();
        Console.WriteLine("PASS newspaper archive: gates, three contracts, expiry, AI, private journal and era boundary");
    }

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("Newspaper archive: " + detail);
    }

    private static CampaignEventDefinition[] CheckContent()
    {
        var errors = new List<string>();
        var cards = EventCatalog.Read(File.ReadAllText(GameDataLoader.FindDataFile("events", "68_newspaper_archive.json")), errors).ToArray();
        Check(errors.Count == 0 && cards.Length == 4, string.Join(" / ", errors));
        var root = cards.Single(c => c.Weight > 0);
        Check(root.Options.Length == 3 && root.Options.Select(o => o.Next).ToHashSet().SetEquals(
            cards.Where(c => c.Weight == 0).Select(c => c.Id)), "three independent follow-ups");
        var words = new HashSet<string>();
        foreach (var card in cards)
        {
            Check(card.Era == Era && card.Record && card.ChronicleKind == "era_choice" &&
                !EventCatalog.Ambient.Any(x => x.Id == card.Id) && EventCatalog.ForEra(Era).Any(x => x.Id == card.Id),
                "only in the correct deck " + card.Id);
            words.Add(card.Title);
            words.Add(card.Description);
            foreach (var option in card.Options)
            {
                words.Add(option.Title);
                words.Add(option.Consequence);
                Check(!option.Effect.IsEmpty && (card.Weight > 0 ? option.NextDays == 112 : option.Next.Length == 0),
                    "price or interval " + option.Title);
            }
        }
        foreach (var id in Access)
        {
            var rule = ModifierCatalog.Get(id);
            words.Add(rule.Name);
            words.Add(rule.Description);
        }
        foreach (var language in new[] { "english", "russian" })
            Check(words.IsSubsetOf(Loc.Keys(language)), language + " archive captions");
        return cards;
    }

    // Isolate this story in the real deck. The calendar deliberately stays
    // fixed when changing the era clock in the negative checks.
    private static Campaign World(int day = 56)
    {
        var c = ExclaveSupplyTests.Rack();
        c.ConfigureSinglePlayer(0);
        c.Date = new GameDate(1999, 1, 1);
        Day(c, day);
        c.ScenarioMeta = new ScenarioMetadata { EraSet = EraSets.DefaultSetId, Era = LateModernEra.StageId(0) };
        c.ScenarioFlags = new HashSet<string> { ScenarioWorld.AuthoritativeProvinces };
        Clock(c, Era);
        var n = c.Player;
        n.Technologies.Add("digital_education");
        NationalModifiers.Invalidate(n);
        n.Literacy = .8f;
        n.Stability = n.StandardOfLiving = .5f;
        n.PoliticalPoints = 20;
        n.TaxRate = .25f;
        foreach (var s in c.StatesOf(n)) s.Urbanization = .6f;
        foreach (var e in EventCatalog.ForEra(Era))
            if (e.Id != Root && e.Weight > 0) n.EventMemory[e.Id] = -c.Defines.EraEventSpacingDays;
        return c;
    }

    private static void Clock(Campaign c, string id)
    {
        int stage = Enumerable.Range(0, LateModernEra.StageCount).Single(i => LateModernEra.StageId(i) == id);
        c.HistoricalEra = LateModernEra.Restore(c, new EraClock(stage, 0, 0, 0, 0), true);
    }

    private static void Day(Campaign c, int target)
    {
        var date = c.Date;
        date.Advance((target - c.ElapsedDays) * 24);
        c.Date = date;
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, 24L * target);
    }

    private static void CheckPath(int path, int ending)
    {
        var c = World();
        var n = c.Player;
        var before = n.Treasury;
        var speed = NationalModifiers.Of(n, "research_speed");
        var annual = IncomePenalties.WeeklyBase(c, n) * 52f;
        Check(EventSystem.DealEraEvent(c, n, c.HistoricalEra.Id), "opening draw");
        var offer = c.PendingEvents.Single();
        Check(offer.EraEventId == Root, "a follow-up was drawn before its parent");
        var answer = new ResolveCampaignEventCommand { IssuerId = n.Id, EventId = offer.Id, OptionIndex = path };
        answer.Apply(c);
        answer.Apply(c);
        var bill = path == 0 ? .001f : path == 1 ? 0f : -.002f;
        var paid = n.Treasury;
        var delta = NationalModifiers.Of(n, "research_speed") - speed;
        Check(paid == before + annual * bill && Math.Abs(delta - new[] { -.01f, .01f, .005f }[path]) < .00001f,
            "one payment and one research modifier " + path);
        var next = c.ScheduledEvents.Single();
        Check(next.EventId == offer.Options[path].Next && next.Day == c.ElapsedDays + 112 &&
            ModifierSystem.Has(n, Access[path]), "only the selected contract is active");
        var budget = BudgetCore.Evaluate(n, n.Gdp / 52f, false);
        if (path == 1)
            Check(n.IncomePenalties.Single().UntilDay == next.Day && budget.IncomePenalty > 0 &&
                Math.Abs(budget.IncomePenalty - budget.GrossRevenue * .003f) < .000001f, "subscription appears on the budget");
        else Check(budget.IncomePenalty == 0, "a one-off payment has no recurring bill");
        // A save between payment and review must not restart the term.
        using (var stream = new MemoryStream())
        {
            SaveSystem.WriteBinary(stream, SaveSystem.CampaignSave.Capture(c, ""), null, SaveContainer.BrotliCodec, 1);
            stream.Position = 0;
            c = SaveSystem.ReadBinary(stream).Restore();
            Clock(c, Era);
            n = c.Player;
        }
        Check(c.ScheduledEvents.Single().Day == next.Day && n.Treasury == paid &&
            n.EventMemory.ContainsKey(Root), "contract and advance survived a save");
        Day(c, next.Day - 1);
        EventChains.RaiseDue(c);
        ModifierSystem.Tick(c);
        Check(c.PendingEvents.Count == 0 && ModifierSystem.Has(n, Access[path]), "full term");
        Day(c, next.Day);
        ModifierSystem.Tick(c);
        IncomePenalties.Expire(c, n);
        EventChains.RaiseDue(c);
        Check(ModifierSystem.Has(n, Access[path]) == (path == 2) && n.IncomePenalties is not { Count: > 0 } &&
            BudgetCore.Evaluate(n, n.Gdp / 52f, false).IncomePenalty == 0,
            "paid access ends and the open index survives");
        Check(c.PendingEvents.Single().EraEventId == next.EventId && n.Treasury == paid, "no second advance");
        var reviewBase = IncomePenalties.WeeklyBase(c, n) * 52f;
        var stability = n.Stability;
        var living = n.StandardOfLiving;
        var points = n.PoliticalPoints;
        EventSystem.Resolve(c, c.PendingEvents.Single(), ending);
        Check((path, ending) switch
        {
            (0, 0) => n.Treasury == paid - reviewBase * .0006f && n.Stability == stability + .004f,
            (0, 1) => n.PoliticalPoints == points + 1 && n.Stability == stability - .003f,
            (1, 0) => n.IncomePenalties.Single().UntilDay == next.Day + 84 && n.IncomePenalties[0].Share == .002f &&
                n.StandardOfLiving == living + .003f,
            (1, 1) => n.PoliticalPoints == points - 1 && n.StandardOfLiving == living + .002f,
            (2, 0) => n.PoliticalPoints == points - 1 && n.Stability == stability + .003f,
            (2, 1) => n.Treasury == paid - reviewBase * .0004f && n.Stability == stability + .004f,
            _ => false
        }, $"follow-up consequences {path}/{ending}");
        Check(c.ScheduledEvents.Count == 0 && c.PendingEvents.Count == 0 && c.Chronicle.Entries.Count == 2 &&
            c.DeferredDecisions.Capture().Single().State == FollowUpState.Answered &&
            ModifierSystem.Has(n, Access[2]) == (path == 2) &&
            EventSystem.RaiseEraChoice(c, n, EventCatalog.Find(Root)) is null, "one private case and no second contract");
        Console.WriteLine(FormattableString.Invariant(
            $"ARCHIVE path={path}/{ending} before={before:R} signed={paid:R} final={n.Treasury:R} research={delta:R} weekly_bill={budget.IncomePenalty:R} until={next.Day} open={ModifierSystem.Has(n, Access[2])}"));
    }

    private static void CheckAutomatic(int path, bool cabinet)
    {
        var c = World();
        var n = c.Player;
        n.WeeklyBalance = path == 0 ? -1 : 1;
        n.EducationSpending = path == 2 ? .06f : .03f;
        if (cabinet) Delegation.Set(n, Delegation.Cabinet, true);
        else c.ConfigureSinglePlayer(1);
        Check(EventSystem.DealEraEvent(c, n, Era), "cabinet draw");
        var due = c.ScheduledEvents.Single();
        Check(due.EventId == EventCatalog.Find(Root).Options[path].Next, "fiscal choice " + path);
        var ending = EventCatalog.Find(due.EventId);
        int reply = path == 1 ? 0 : 1;
        Check(ending.AutomaticChoice(c, n) == reply, "automatic follow-up choice " + path);
        Day(c, due.Day);
        EventChains.RaiseDue(c);
        Check(c.PendingEvents.Count == 0 && c.ScheduledEvents.Count == 0 &&
            n.EventMemory.ContainsKey(due.EventId), "automatic reply " + path);
        var notes = c.DeferredDecisions.Capture();
        Check(cabinet ? notes.Single().Reply == ending.Options[reply].Title : notes is not { Length: > 0 },
            "private journal " + path);
    }

    private static void CheckEndOfEra()
    {
        var c = World();
        EventSystem.DealEraEvent(c, c.Player, Era);
        EventSystem.Resolve(c, c.PendingEvents.Single(), 0);
        var received = c.Player.Treasury;
        Day(c, c.ScheduledEvents.Single().Day);
        Clock(c, "multipolar");
        ModifierSystem.Tick(c);
        EventChains.RaiseDue(c);
        Check(c.PendingEvents.Count == 0 && !ModifierSystem.Has(c.Player, Access[0]) &&
            c.Player.Treasury == received && c.DeferredDecisions.Capture().Single().State == FollowUpState.EraChanged,
            "no foreign-era follow-up, extra charge or extension");
    }
}
