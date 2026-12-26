using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Eras;

internal static class EraChoicesTests
{
    const string Muster = "era_confessional_ploughmen";
    const string Drawing = "era_industrial_valve_drawing";
    const string Radio = "era_late_cold_war_last_hour";

    [TestSuite("--era-choices-only", IncludeInDefaultRun = false,
        Description = "Historical story branches, government and ballot gates, private answers, AI and reloads")]
    public static void Run()
    {
        var language = Loc.Language;
        try
        {
            Loc.ResetCatalog();
            EventCatalog.ResetCatalog();
            CheckDeck();
            CheckFilters();
            CheckBranches();
            CheckAutomaticAnswers();
            CheckReload();
            CheckOpenings();
        }
        finally
        {
            ScenarioHistory.UseBase();
            ModOverlayPolicy.SetScenarioLayer(null);
            ModOverlayPolicy.Reset();
            ScenarioContent.Clear();
            EventCatalog.ResetCatalog();
            Loc.ResetCatalog();
            Loc.Language = language;
        }
    }

    static void Check(bool success, string detail)
    {
        if (!success) throw new InvalidOperationException("FAIL era choices " + detail);
    }

    static void CheckDeck()
    {
        var errors = new List<string>();
        var cards = EventCatalog.Read(File.ReadAllText(
            GameDataLoader.FindDataFile("events", "67_historical_choices.json")), errors).ToArray();
        Check(errors.Count == 0, string.Join(" / ", errors));
        var roots = cards.Where(e => e.Weight > 0).ToArray();
        Check(cards.Length == 12 && roots.Select(e => e.Id).ToHashSet().SetEquals(new[] { Muster, Drawing, Radio }),
            "three starters and nine chapters");
        var linked = new HashSet<string>();
        var words = new HashSet<string>
        {
            "chronicle.era_choice", "story_filter.forms_help", "story_filter.careers",
            "story_filter.careers_help", "story_filter.contest", "story_filter.contest_help"
        };
        foreach (var e in cards)
        {
            Check(EventCatalog.Find(e.Id)?.Title == e.Title && EventCatalog.ForEra(e.Era).Any(a => a.Id == e.Id) &&
                !EventCatalog.Ambient.Any(a => a.Id == e.Id) && !e.Historical && e.Record && e.ChronicleKind == "era_choice",
                "registered only on its own clock " + e.Id);
            var expected = e.Era switch
            {
                "confessional" => ("ploughmen", .46f),
                "industrial" => ("valve_drawing", .46f),
                "late_cold_war" => ("last_hour", .44f),
                _ => throw new InvalidOperationException("unexpected period " + e.Era)
            };
            Check((e.Picture, e.PictureFocusY) == expected &&
                EventPictures.PathFor(e) == $"res://game/gfx/events/event_{e.Picture}.jpg", "story picture " + e.Id);
            Check(e.Options.Length == (e.Weight > 0 ? 3 : 2) && e.AiOption == 1 && e.AiWhen is { IsEmpty: false } &&
                (e.Weight == 0 || e.AiAlternatives.Any(a => a.Option == 2)), "AI coverage " + e.Id);
            words.Add(e.Title);
            words.Add(e.Description);
            foreach (var option in e.Options)
            {
                words.Add(option.Title);
                words.Add(option.Consequence);
                var effect = option.Effect;
                Check(!effect.IsEmpty && effect.Entries.Count + effect.Grants.Count + effect.IncomePenalties.Count >= 2,
                    "material tradeoff " + option.Title);
                if (e.Weight == 0) Check(option.Next.Length == 0, "ending reopens " + e.Id);
                else Check(option.NextDays > 0 && linked.Add(option.Next) &&
                    EventCatalog.Find(option.Next) is { Weight: 0 } next && next.Era == e.Era,
                    "exclusive continuation " + option.Title);
            }
        }
        Check(linked.SetEquals(cards.Where(e => e.Weight == 0).Select(e => e.Id)), "orphan or shared ending");
        const string invalidFocus = """
            {"bad_art":{"title":"Bad focus","description":"Example","picture_focus_y":1.1,
              "options":[{"title":"OK","effects":{"stability":0.001}}]}}
            """;
        Check(EventCatalog.Read(invalidFocus, errors).Single().PictureFocusY == .5f &&
            errors.Any(e => e.Contains("picture_focus_y")) && EventCatalog.Find("era_confessional_grease").PictureFocusY == .5f,
            "out-of-range focus warns and existing art stays centred");
        var sample = World(Muster);
        foreach (var language in new[] { "english", "russian" })
        {
            Loc.Language = language;
            using var json = JsonDocument.Parse(File.ReadAllText(
                GameDataLoader.FindDataFile("localization", language, "488_historical_choices.json")));
            var table = json.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString());
            Check(words.SetEquals(table.Keys), "language key parity " + language);
            foreach (var (key, value) in table)
                Check(!string.IsNullOrWhiteSpace(value) && Loc.Has(key) && Loc.Get(key) == value &&
                    (language != "russian" || value != key), language + " active translation " + key);
            foreach (var option in cards.SelectMany(e => e.Options))
            {
                var summary = ScriptedEffects.InlineSummary(sample, sample.Player, option.Effect);
                var details = ScriptedEffects.PreviewForNation(sample, sample.Player, option.Effect);
                // A temporary modifier expands under its heading into one line per affected field.
                var nested = details.Count(s => s.StartsWith("  ", StringComparison.Ordinal));
                Check(summary.Contains(" · ") && !summary.Contains('_') && details.Count - nested == 2 &&
                    (nested > 0) == (option.Effect.Grants.Count > 0) && details.All(s => !s.Contains('_')),
                    language + " effect preview " + option.Title + " " + summary + " / " + string.Join(" / ", details));
                // Both the button and the breakdown show annual income shares to one decimal percent.
                foreach (var cost in option.Effect.Entries.Where(e => e.Key == "income_share"))
                    Check(Math.Abs(cost.Value * 1000 - Math.Round(cost.Value * 1000)) < 1e-5,
                        "hidden price precision " + option.Title);
            }
            var forms = JsonNode.Parse("""["absolute_monarchy","unloaded_mod"]""");
            var labels = ScriptVocabulary.DescribeCondition("governments", forms);
            Check(ScriptVocabulary.Condition("governments")?.Kind == ScriptTermKind.Governments &&
                labels.Contains(Loc.Get(GovernmentCatalog.Of("absolute_monarchy").Name)) &&
                labels.Contains("unloaded_mod") && forms![1]!.GetValue<string>() == "unloaded_mod",
                "picker preserves an inactive mod's id " + labels);
            foreach (var key in new[] { "governments", "days_to_contested_election", "political_careers" })
            {
                var term = ScriptVocabulary.Condition(key)!;
                Check(term.Group == "Politics" && !term.Label.Contains('_') && !ScriptVocabulary.HelpOf(term).Contains('_'),
                    "translated editor label and hint " + key);
            }
        }
        Console.WriteLine("PASS era choices: three exclusive story trees, 27 priced answers, both active languages");
    }

    static void SetDay(Campaign c, int day) =>
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, 24L * day);

    static void Clock(Campaign c, string era)
    {
        var stage = Enumerable.Range(0, LateModernEra.StageCount).Single(i => LateModernEra.StageId(i) == era);
        c.ScenarioMeta = new ScenarioMetadata { EraSet = EraSets.DefaultSetId, Era = LateModernEra.StageId(0) };
        c.ScenarioFlags = new HashSet<string> { ScenarioWorld.AuthoritativeProvinces };
        c.HistoricalEra = LateModernEra.Restore(c, new EraClock(stage, stage == 0 ? -1 : 0, 0, 0, 0), freeProgression: true);
    }

    // Isolate each fork at the same non-saturated values so a missing cost is observable.
    static Campaign World(string id)
    {
        var c = ExclaveSupplyTests.Rack();
        c.ConfigureSinglePlayer(0);
        c.Date = new GameDate(id == Muster ? 1619 : id == Drawing ? 1854 : 1986, 3, 1);
        SetDay(c, 60);
        Clock(c, EventCatalog.Find(id).Era);
        c.Defines.PoliticsStrikesPlayers = true;
        foreach (var n in c.Nations)
        {
            n.Government = id == Radio ? "presidential_republic" : "absolute_monarchy";
            n.Stability = n.WarSupport = n.StandardOfLiving = n.CreditConfidence = .5f;
            n.PoliticalPoints = 20;
            n.WeeklyBalance = 1f;
            n.PublicDebt = 0f;
            n.Literacy = .2f;
            if (id == Drawing) n.Technologies.Add("steam_power");
            if (id != Radio) continue;
            c.PoliticalRosters ??= new();
            n.Parties = new PartySystemState
            {
                Initialized = true,
                Parties = new()
                {
                    new Party { Id = "incumbent", Role = PartyRole.Ruling },
                    new Party { Id = "challenger", Role = PartyRole.Opposition }
                }
            };
            n.Elections = new ElectionState { Government = n.Government };
            n.NextElectionDay = c.ElapsedDays + 90;
        }
        return c;
    }

    static void CheckFilters()
    {
        static ScriptedTrigger Parse(string json, bool invalid = false)
        {
            using var doc = JsonDocument.Parse(json);
            var errors = new List<string>();
            var filter = ScriptedTrigger.Parse(doc.RootElement, "choices", errors);
            Check((errors.Count > 0) == invalid, "trigger diagnostic " + json);
            return filter;
        }

        var c = World(Muster);
        var n = c.Player;
        Check(Parse("{}").Matches(c, n), "legacy missing government condition");
        Check(Parse("""{"tags":["EX0"]}""").Matches(c, n) &&
            ScriptVocabulary.Condition("tags")?.Kind == ScriptTermKind.Countries,
            "country tags are independent of the government catalogue");
        foreach (var json in new[]
        {
            """{"governments":[]}""", """{"governments":"absolute_monarchy"}""",
            """{"governments":[null]}""", """{"governments":[" "]}""",
            """{"governments":["absolute_monarchy","unknown_form"]}"""
        })
        {
            var filter = Parse(json, invalid: true);
            Check(!filter.IsEmpty && !filter.Matches(c, n) && float.IsPositiveInfinity(filter.Shortfall(c, n)),
                "invalid government list broadened the story " + json);
        }
        var forms = Parse("""{"governments":["ABSOLUTE_MONARCHY","constitutional_monarchy"]}""");
        Check(forms.Matches(c, n) && forms.Shortfall(c, n) == 0, "case-insensitive form");
        forms.Absorb(Parse("""{"governments":["constitutional_monarchy","federation"]}"""));
        foreach (var form in new[] { null, "", "unknown_form", "federation", "absolute_monarchy" })
        {
            n.Government = form;
            Check(!forms.Matches(c, n), "intersection with inherited government list " + form);
        }
        n.Government = "constitutional_monarchy";
        Check(forms.Matches(c, n) && EventCatalog.Find(Muster).Eligible(c, n), "monarchy in both lists");
        n.Government = "parliamentary_republic";
        Check(!EventCatalog.Find(Muster).Eligible(c, n), "no royal steward in a republic");
        c = World(Drawing);
        n = c.Player;
        var drawing = EventCatalog.Find(Drawing);
        Check(drawing.Eligible(c, n), "known steam power");
        n.Technologies.Clear();
        Check(!drawing.Eligible(c, n), "no drawing without steam power");

        c = World(Radio);
        n = c.Player;
        var ballot = Parse("""{"max_days_to_contested_election":180}""");
        var radio = EventCatalog.Find(Radio);
        void NoVote(string reason) => Check(!ballot.Matches(c, n) &&
            float.IsPositiveInfinity(ballot.Shortfall(c, n)) && !radio.Eligible(c, n), reason);
        Check(radio.Eligible(c, n), "competitive election");
        c.PoliticalRosters = null;
        Check(!radio.Eligible(c, n) && ballot.Matches(c, n), "careers are opt-in");
        c.PoliticalRosters = new();
        foreach (var days in new[] { 11, 12, 180, 181 })
        {
            n.NextElectionDay = c.ElapsedDays + days;
            Check(radio.Eligible(c, n) == (days is 12 or 180), "inclusive election window " + days);
        }
        n.NextElectionDay = -1;
        NoVote("no polling date");
        n.NextElectionDay = c.ElapsedDays + 30;
        var challenger = n.Parties.Parties[1];
        challenger.Status = PartyStatus.Banned;
        NoVote("banned challenger");
        challenger.Status = PartyStatus.Underground;
        NoVote("underground challenger");
        challenger.Status = PartyStatus.Legal;
        challenger.Role = PartyRole.Wing;
        NoVote("party wing");
        challenger.Role = PartyRole.Opposition;
        challenger.Id = n.Parties.Parties[0].Id;
        NoVote("duplicate party");
        challenger.Id = "challenger";
        n.Elections.Suspended = true;
        NoVote("suspended vote");
        n.Elections.Suspended = false;
        n.Elections.TransferOnDay = c.ElapsedDays + 1;
        NoVote("transfer of office");
        n.Elections.TransferOnDay = -1;
        c.Defines.PoliticsStrikesPlayers = false;
        NoVote("player opted out");
        c.Defines.PoliticsStrikesPlayers = true;
        c.Defines.ElectionsEnabled = false;
        NoVote("disabled elections");
        c.Defines.ElectionsEnabled = true;
        n.Government = null;
        NoVote("no government");
        n.Government = "one_party_state";
        NoVote("one-party government");
        n.Government = "presidential_republic";
        Check(radio.Eligible(c, n), "restored contest");
        n.Parties.Parties.RemoveAt(1);
        NoVote("sole candidate");
        n.Parties = null;
        NoVote("unseeded parties");
        n.Elections = null;
        NoVote("legacy country without election data");
        Console.WriteLine("PASS era choices: government, technology, careers and actual ballot conditions");
    }

    static void Answer(Campaign c, CampaignEventDefinition card, int index)
    {
        var n = c.Player;
        var pending = c.PendingEvents.Single();
        var option = card.Options[index];
        var effect = option.Effect;
        float Read(string key) => ScriptedValues.TryRead(c, n, key, out var value)
            ? value : throw new InvalidOperationException("unknown effect " + key);
        var changes = effect.Entries.Select(e =>
        {
            var key = e.Key == "income_share" ? "treasury" : e.Key;
            var delta = key == "treasury" ? IncomePenalties.WeeklyBase(c, n) * 52f * e.Value : e.Value;
            return (key, initial: Read(key), delta);
        }).ToArray();
        var command = new ResolveCampaignEventCommand { IssuerId = n.Id, EventId = pending.Id, OptionIndex = index };
        command.Apply(c);
        command.Apply(c);
        Check(c.PendingEvents.Count == 0, "answer not consumed " + card.Id);
        foreach (var (key, initial, delta) in changes)
            Check(Read(key) != initial && MathF.Abs(Read(key) - (initial + delta)) < 1e-5f, "wrong or repeated cost " + key);
        foreach (var grant in effect.Grants)
            Check(n.Modifiers.Any(m => m.Id == grant.Id && m.ExpiresDay == c.ElapsedDays + grant.Days), "grant expiry " + card.Id);
        foreach (var cut in effect.IncomePenalties)
            Check(n.IncomePenalties.Any(p => p.Share == cut.Share && p.UntilDay == c.ElapsedDays + cut.Days), "income expiry " + card.Id);

        var answer = c.Chronicle.Read(n.Id, n.Id, false).Single(e => e.Kind == "era_choice" && e.Subject == card.Title);
        Check(!answer.Public && answer.Place == option.Title &&
            !c.Chronicle.Read(1, n.Id, false).Any(e => e.Kind == "era_choice") &&
            !c.Chronicle.Read(n.Id, n.Id, true).Any(e => e.Kind == "era_choice"), "private history " + card.Id);
        foreach (var language in new[] { "english", "russian" })
        {
            Loc.Language = language;
            var text = NewsFeed.TextFor(c, answer);
            Check(text.Contains(Loc.Get(card.Title)) && text.Contains(Loc.Get(option.Title)),
                "translated history " + language + " " + card.Id);
        }
    }

    static void CheckBranches()
    {
        foreach (var id in new[] { Muster, Drawing, Radio })
        for (int path = 0; path < 3; path++)
        for (int ending = 0; ending < 2; ending++)
        {
            var c = World(id);
            var n = c.Player;
            var starter = EventCatalog.Find(id);
            var first = starter.Options[path];
            var chapter = EventCatalog.Find(first.Next);
            var known = n.Technologies.ToArray();
            Check(starter.Eligible(c, n) && EventSystem.RaiseEraChoice(c, n, starter) is not null,
                "starter blocked " + id);
            Check(c.PendingEvents.Single().ExpiresDay == c.ElapsedDays + starter.DecisionDays &&
                c.Chronicle.Entries.Count == 0, "an unanswered prompt made history");
            Answer(c, starter, path);
            var due = c.ElapsedDays + first.NextDays;
            Check(c.ScheduledEvents.Single() is { } item && item.EventId == chapter.Id && item.Day == due &&
                item.NationId == n.Id && EventSystem.RaiseEraChoice(c, n, starter) is null, "exactly one branch " + id);
            SetDay(c, due - 1);
            EventChains.RaiseDue(c);
            Check(c.PendingEvents.Count == 0 && !n.EventMemory.ContainsKey(chapter.Id), "spoiled chapter " + chapter.Id);
            SetDay(c, due);
            EventChains.RaiseDue(c);
            Check(c.PendingEvents.Single().EraEventId == chapter.Id && c.ScheduledEvents.Count == 0, "due chapter");
            Answer(c, chapter, ending);
            Check(c.Chronicle.Entries.Count == 2 && c.ScheduledEvents.Count == 0 &&
                n.Technologies.SequenceEqual(known) && c.Nations[1].EventMemory.Count == 0 &&
                c.Nations[1].Treasury == 20, "closed without free technology or foreign effects " + chapter.Id);
        }
        Console.WriteLine("PASS era choices: all 18 paths, costs applied once, private answers, exclusive deadlines");
    }

    static void CheckAutomaticAnswers()
    {
        foreach (var id in new[] { Muster, Drawing, Radio })
        for (int path = 0; path < 3; path++)
        {
            var c = World(id);
            var n = c.Nations[1];
            var root = EventCatalog.Find(id);
            n.CreditConfidence = path == 0 ? .4f : .8f;
            n.Literacy = path == 0 ? .2f : .6f;
            n.PublicDebt = path == 2 ? .7f * n.Gdp : 0f;
            n.WeeklyBalance = id == Radio && path == 1 ? -1 : 1;
            n.Stability = path == 2 ? .45f : .7f;
            if (id == Muster && path == 2)
                c.Wars.Add(new StrategicWar { Id = 1, AttackerId = 0, DefenderId = 1 });
            var rng = c.Random.State;
            Check(root.Eligible(c, n) && root.AutomaticChoice(c, n) == path, "AI priority " + id + " " + path);
            EventSystem.RaiseEraChoice(c, n, root);
            var queued = c.ScheduledEvents.Single();
            Check(c.PendingEvents.Count == 0 && queued.EventId == root.Options[path].Next &&
                c.Chronicle.Entries.Single().Place == root.Options[path].Title, "automatic choice " + id);
            var chapter = EventCatalog.Find(queued.EventId);
            var answer = chapter.Options[chapter.AutomaticChoice(c, n)];
            SetDay(c, queued.Day);
            EventChains.RaiseDue(c);
            Check(c.PendingEvents.Count == 0 && c.ScheduledEvents.Count == 0 &&
                c.Chronicle.Entries.Last().Place == answer.Title && c.Random.State == rng &&
                c.Chronicle.Read(c.Player.Id, n.Id, false).Length == 0, "private AI ending " + chapter.Id);
        }
        Console.WriteLine("PASS era choices: the AI can take each of the nine paths and answer its own follow-up");
    }

    static Campaign Reload(Campaign c)
    {
        using var buffer = new MemoryStream();
        SaveSystem.WriteBinary(buffer, SaveSystem.CampaignSave.Capture(c, ""), null, SaveContainer.BrotliCodec, 1);
        buffer.Position = 0;
        var restored = SaveSystem.ReadBinary(buffer).Restore();
        // The small synthetic map has no scenario manifest to reinstall its historical clock.
        Clock(restored, "confessional");
        return restored;
    }

    static void CheckReload()
    {
        var c = World(Muster);
        var root = EventCatalog.Find(Muster);
        var ordinary = EventCatalog.Find("era_confessional_grease");
        EventSystem.Resolve(c, EventSystem.RaiseEraChoice(c, c.Player, ordinary), 1);
        Check(c.Chronicle.Entries.Count == 0, "pre-existing era cards do not opt in");
        EventSystem.RaiseEraChoice(c, c.Player, root);
        c = Reload(c);
        Check(c.PendingEvents.Single().EraEventId == Muster, "saved prompt identity");
        Answer(c, root, 1);
        int due = c.ScheduledEvents.Single().Day;
        var cash = c.Player.Treasury;
        c = Reload(c);
        Check(c.Player.Treasury == cash && c.Chronicle.Entries.Count == 1 &&
            c.ScheduledEvents.Single().Day == due, "saved answer and deadline");
        // An older card with no era id must keep its desk, not acquire this story's record.
        EventSystem.RaiseDefinition(c, c.Player.Id, new CampaignEventDefinition
        {
            Id = "legacy_note", Title = "An older question",
            Options = new[] { new CampaignEventOption { Title = "Acknowledge" } }
        });
        SetDay(c, due);
        EventChains.RaiseDue(c);
        c = Reload(c);
        var older = c.PendingEvents.Single();
        Check(string.IsNullOrEmpty(older.EraEventId) && c.ScheduledEvents.Single().Day == due, "busy desk after reload");
        EventSystem.Resolve(c, older, 0);
        var changed = Reload(c);
        Clock(changed, "absolutism");
        EventChains.RaiseDue(changed);
        Check(changed.ScheduledEvents.Count == 0 && changed.PendingEvents.Count == 0 &&
            changed.Chronicle.Entries.Count == 1, "no retroactive answer after a change of era");
        SetDay(c, due + 1);
        EventChains.RaiseDue(c);
        var follow = EventCatalog.Find(root.Options[1].Next);
        Check(c.PendingEvents.Single().EraEventId == follow.Id, "first free day");
        Answer(c, follow, 0);
        c = Reload(c);
        Check(c.Chronicle.Entries.Count == 2 && c.PendingEvents.Count == 0 && c.ScheduledEvents.Count == 0,
            "exactly two saved answers");
        Console.WriteLine("PASS era choices: binary save, unrelated legacy prompt, delay, change of era and final reload");
    }

    static void CheckOpenings()
    {
        var modern = Campaign.CreateBootstrap(42);
        modern.ConfigureSinglePlayer(modern.NationByTag("POL").Id);
        modern.Defines.EventIntervalDays = 1;
        SetDay(modern, 1);
        EventSystem.Tick(modern);
        Check(modern.HistoricalEra is null && modern.Nations.All(n =>
            !n.EventMemory.ContainsKey(Muster) && !n.EventMemory.ContainsKey(Drawing) && !n.EventMemory.ContainsKey(Radio)),
            "no historical choices in the fixed 2024 bookmark");

        foreach (var (year, id) in new[] { ("1619", Muster), ("1854", Drawing), ("1986", Radio) })
        {
            var c = ScenarioLibrary.Create(ScenarioLibrary.Find(year), 42);
            var card = EventCatalog.Find(id);
            Check(c.HistoricalEra?.Id == card.Era && c.FeatureEnabled("events"), "actual bookmark " + year);
            if (id == Drawing)
            {
                using var rule = JsonDocument.Parse("""{"tags":["EIC"],"governments":["chartered_company"]}""");
                var errors = new List<string>();
                var filter = ScriptedTrigger.Parse(rule.RootElement, "company", errors);
                Check(errors.Count == 0 && filter.Matches(c, c.NationByTag("EIC")) &&
                    ScriptVocabulary.GovernmentName("chartered_company") == Loc.Get("company.form"),
                    "scenario-defined government and a pre-existing country tag " + string.Join(" / ", errors));
            }
            if (id == Radio)
            {
                for (int day = 0; day < 7; day++)
                {
                    SetDay(c, day);
                    PartyPolitics.Tick(c);
                }
                ElectoralPolitics.Tick(c);
            }
            SetDay(c, 60);
            var n = id switch
            {
                Muster => c.NationByTag("HAB"),
                Drawing => c.Nations.FirstOrDefault(x => !c.IsRetired(x) && card.Eligible(c, x)),
                _ => c.NationByTag("USA")
            };
            Check(n is not null, "eligible country in " + year);
            c.ConfigureSinglePlayer(n.Id);
            if (id == Radio)
            {
                PoliticalCareers.Begin(c, n);
                n.NextElectionDay = 200;
            }
            Check(card.Eligible(c, n), "actual country " + year + " " + n.Tag);
            // Suppress unrelated draws without changing the new card's chance or conditions.
            foreach (var other in EventCatalog.ForEra(card.Era))
                if (other.Weight > 0 && other.Id != id) n.EventMemory[other.Id] = -10000;
            for (int day = 60; day <= 180; day++)
            {
                SetDay(c, day);
                if (EventSystem.DealEraEvent(c, n, card.Era)) break;
            }
            Check(c.PendingEvents.Single(p => p.NationId == n.Id).EraEventId == id,
                "the actual draw must reach " + year);
            Console.WriteLine($"PASS era choices: {year} {n.Tag} drew {id} on day {c.ElapsedDays}");
        }
    }
}
