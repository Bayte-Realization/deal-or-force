using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Eras;

internal static class EraEventTests
{
    [TestSuite("--era-events-only", IncludeInDefaultRun = false,
        Description = "Era choices, clock vs calendar, automatic answers and saved event memory")]
    public static void Run()
    {
        try
        {
            EventCatalog.ResetCatalog();
            CheckCards();
            CheckModernOpening();
            CheckHistoricalOpening();
            CheckAgeBounds();
            CheckTradeGrant();
            CheckAnswers();
            CheckChapters();
            CheckPreviews();
        }
        finally
        {
            ScenarioHistory.UseBase();
            ModOverlayPolicy.SetScenarioLayer(null);
            ModOverlayPolicy.Reset();
            ScenarioContent.Clear();
            EventCatalog.ResetCatalog();
        }
    }

    static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException("Era events: " + message);
    }

    // Advance only the event scheduler. A clock transition must be independent of the calendar.
    static void Day(Campaign c, int day) =>
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, 24L * day);

    static void CheckCards()
    {
        var errors = new List<string>();
        var files = new[] { "62_era_choices", "63_early_life", "64_industry_and_war", "65_connected_world", "66_era_branches" };
        var cards = files.SelectMany(name => EventCatalog.Read(File.ReadAllText(
            GameDataLoader.FindDataFile("events", name + ".json")), errors)).ToArray();
        Check(errors.Count == 0, string.Join(" / ", errors));
        Check(LateModernEra.StageCount == 10 &&
              cards.Select(c => c.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() == cards.Length,
            "expected distinct ids across the ten stages");
        Check(cards.All(card => Enumerable.Range(0, LateModernEra.StageCount)
            .Any(i => LateModernEra.StageId(i) == card.Era)), "unknown era");
        var world = ExclaveSupplyTests.Rack();
        world.ScenarioMeta = new ScenarioMetadata { EraSet = EraSets.DefaultSetId, Era = LateModernEra.StageId(0) };
        world.ScenarioFlags = new HashSet<string> { ScenarioWorld.AuthoritativeProvinces };
        world.ObserverMode = true;
        world.Defines.EventIntervalDays = 3;
        bool hadQuietSlot = false;
        for (int i = 0; i < LateModernEra.StageCount; i++)
        {
            var era = LateModernEra.StageId(i);
            var deck = cards.Where(card => card.Era == era).ToArray();
            var starters = deck.Where(c => c.Weight > 0).ToArray();
            var chapters = deck.Where(c => c.Weight == 0).ToDictionary(c => c.Id);
            Check(starters.Length >= 15 && chapters.Count >= 7, $"{era} needs fifteen decisions and seven chapters");
            Check(starters.Any(c => c.Options.Count(o => o.Next.Length > 0) >= 2),
                $"expected a choice between distinct follow-ups in {era}");
            var links = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var card in deck)
            {
                Check(card.Id.StartsWith($"era_{era}_", StringComparison.Ordinal) &&
                      EventCatalog.All.Any(e => e.Id == card.Id && e.Era == era), $"catalog registration for {card.Id}");
                Check(!card.Historical && card.AiOption == 1 && card.AiWhen is { IsEmpty: false } &&
                      card.Options.Length >= 2 && card.Options.All(o => !o.Effect.IsEmpty) &&
                      Enumerable.Range(2, card.Options.Length - 2).All(i => card.AiAlternatives.Any(a => a.Option == i)),
                      $"choice data for {card.Id}");
                foreach (var option in card.Options.Where(o => o.Next.Length > 0))
                {
                    Check(chapters.ContainsKey(option.Next) && option.NextDays > 0,
                        $"broken link from {card.Id} to {option.Next}");
                    Check(links.Add(option.Next), $"multiple endings lead to the same chapter {option.Next}");
                }
            }
            var pending = new Queue<CampaignEventDefinition>(starters);
            var reached = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (pending.TryDequeue(out var parent))
                foreach (var option in parent.Options.Where(o => o.Next.Length > 0))
                    if (reached.Add(option.Next)) pending.Enqueue(chapters[option.Next]);
            Check(reached.SetEquals(chapters.Keys), $"unreachable chapter for {era}");
            Check(chapters.Values.Any(c => c.Options.Any(o => o.Next.Length > 0)),
                $"expected a third chapter in {era}");

            // The two countries occupy distinct slots in a three-day interval.
            // Keep the date fixed and change only the restored clock and elapsed time.
            world.HistoricalEra = LateModernEra.Restore(world, new EraClock(i, i == 0 ? -1 : 0, 0, 0, 0), freeProgression: true);
            int start = 300 * i + 1;
            int SeenDay(Nation n) => starters.Select(card => n.EventMemory.GetValueOrDefault(card.Id))
                .Where(d => d > 0).DefaultIfEmpty(0).Min();
            for (int day = start; day < start + 300; day++)
            {
                foreach (var n in world.Nations) n.Stability = 0.35f;
                Day(world, day);
                EventSystem.Tick(world);
                if (world.Nations.All(n => SeenDay(n) != 0)) break;
            }
            int a = SeenDay(world.Nations[0]), b = SeenDay(world.Nations[1]);
            hadQuietSlot |= a >= start + 3 || b >= start + 3;
            Check(a % 3 != b % 3 && a >= start && a < start + 300 && b >= start && b < start + 300 && world.PendingEvents.Count == 0,
                $"expected staggered automatic decisions at 0.35 stability in {era}");
        }
        Check(hadQuietSlot, "an eligible country can go a turn without an era card");
        Console.WriteLine($"PASS era events: {cards.Length} registered choices, staggered decisions at 0.35 stability across all ten stages");
    }

    static void CheckModernOpening()
    {
        var c = Campaign.CreateBootstrap(42);
        c.ConfigureSinglePlayer(c.NationByTag("KOR").Id);
        c.Defines.EventIntervalDays = 1;
        Day(c, 1);
        EventSystem.Tick(c);
        var eraIds = EventCatalog.All.Where(e => e.Era.Length != 0).Select(e => e.Id).ToHashSet();
        Check(c.HistoricalEra is null && c.Nations.All(n => !n.EventMemory.Keys.Any(eraIds.Contains)),
            "2024 must not draw a stage from the year or default ladder");
        Check(c.PendingEvents.Count == 1 && c.Player.EventMemory.Count > 0, "2024 retains its ordinary event draw");
        Console.WriteLine("PASS era events: 2024 keeps its ordinary deck without a historical clock");
    }

    static void CheckHistoricalOpening()
    {
        var c = ScenarioLibrary.Create(ScenarioLibrary.Find("1986"), 42);
        var player = c.NationByTag("USA");
        c.ConfigureSinglePlayer(player.Id);
        Check(c.HistoricalEra?.Id == "late_cold_war" && c.FeatureEnabled("events"), "1986 opening");
        c.Defines.EventIntervalDays = 0;
        Day(c, 1);
        EventSystem.Tick(c);
        Check(c.PendingEvents.Count == 0 && !c.Nations.Any(n => n.EventMemory.Keys.Any(id => id.StartsWith("era_"))),
            "zero interval disables era draws");

        c.Defines.EventIntervalDays = 1;
        c.Date = new GameDate(2200, 1, 1);
        var modern = EventCatalog.All.Single(e => e.Id == "gp_sovereign_ai_labor_shift");
        var future = EventCatalog.All.Single(e => e.Id == "ai_governance_referendum_2034");
        Check(modern.Available?.FromEra == "multipolar" && future.Available?.FromEra == "multipolar" &&
              !modern.Eligible(c, player) && !future.Eligible(c, player),
            "jumping ahead in years cannot unlock ambient or dated AI events in a cold-war world");
        PendingCampaignEvent NextChoice()
        {
            for (int turn = 0; turn < 100; turn++)
            {
                player.Stability = 0.35f;
                EventSystem.Tick(c);
                var item = c.PendingEvents.SingleOrDefault(e => e.NationId == player.Id);
                if (item is not null)
                {
                    if (Matches(item, c.HistoricalEra.Id, c.ElapsedDays)) return item;
                    Check(!EventCatalog.All.Any(e => e.Era.Length > 0 && e.Title == item.Title),
                        "wrong era reached the player's desk");
                    EventSystem.Resolve(c, item, 0);
                }
                Day(c, c.ElapsedDays + 1);
            }
            throw new InvalidOperationException("No eligible era choice in 100 slots");
        }
        var first = NextChoice();
        Check(c.HistoricalEra.Id == "late_cold_war" && Matches(first, "late_cold_war", c.ElapsedDays),
            "jumping to 2200 without advancing the clock still deals the opening era");
        Check(!EventSystem.DealEraEvent(c, player, "globalisation") && !Seen("globalisation"),
            "unanswered card blocks another era without consuming it");
        EventSystem.Resolve(c, first, 0);

        // Restore the next clock index at the same calendar date, like loading a free progression save.
        c.HistoricalEra = LateModernEra.Restore(c, new EraClock(1, 0, 0, 0, 0), freeProgression: true);
        Day(c, c.ElapsedDays + 1);
        var second = NextChoice();
        Check(c.Date.Year == 2200 && c.HistoricalEra.Id == "globalisation" && Matches(second, "globalisation", c.ElapsedDays) &&
              !Seen("multipolar"), "a clock transition changes the eligible cards without a date change");
        c.HistoricalEra = LateModernEra.Restore(c, new EraClock(2, 0, 0, 0, 0), freeProgression: true);
        Check(future.Eligible(c, player), "reaching the required stage unlocks the dated card's era gate");
        Console.WriteLine("PASS era events: real 1986 opening, pending guard, calendar jump and independent clock change");

        bool Seen(string era) => EventCatalog.All.Any(e => e.Era == era && player.EventMemory.ContainsKey(e.Id));
        bool Matches(PendingCampaignEvent item, string era, int day) =>
            EventCatalog.All.Any(e => e.Era == era && e.Title == item.Title &&
                player.EventMemory.TryGetValue(e.Id, out int seen) && seen == day);
    }

    static void CheckAgeBounds()
    {
        static ScriptedTrigger Bound(string json)
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var errors = new List<string>();
            var result = ScriptedTrigger.Parse(doc.RootElement, "duration", errors);
            Check(errors.Count == 0 && !result.IsEmpty, "read era duration bounds");
            return result;
        }
        var minimum = Bound("""{"min_days_in_era": 730}""");
        var maximum = Bound("""{"max-days-in-era": 730}""");
        var c = ExclaveSupplyTests.Rack();
        var nation = c.Nations[0];
        Check(!minimum.Matches(c, nation) && !maximum.Matches(c, nation) &&
            float.IsPositiveInfinity(maximum.Shortfall(c, nation)), "a missing clock cannot satisfy either bound");
        c.ScenarioMeta = new ScenarioMetadata { EraSet = EraSets.DefaultSetId, Era = LateModernEra.StageId(0) };
        c.ScenarioFlags = new HashSet<string> { ScenarioWorld.AuthoritativeProvinces };
        c.HistoricalEra = LateModernEra.Restore(c, new EraClock(0, -1, -1, 0, 0), freeProgression: true);
        c.Date = new GameDate(2200, 1, 1);
        foreach (int entered in new[] { 0, 840 })
        {
            if (entered > 0)
            {
                Day(c, entered);
                c.HistoricalEra = LateModernEra.Restore(c, new EraClock(1, entered, entered, 0, 0), freeProgression: true);
            }
            for (var day = 729; day <= 731; day++)
            {
                Day(c, entered + day);
                Check(minimum.Matches(c, nation) == (day >= 730) && maximum.Matches(c, nation) == (day <= 730),
                    $"inclusive duration on day {day} after {entered}");
            }
        }
        Console.WriteLine("PASS era events: days since bookmark or real transition, including no clock and both bounds");
    }

    static void CheckTradeGrant()
    {
        var c = ExclaveSupplyTests.Rack();
        c.ConfigureSinglePlayer(0);
        Day(c, 17);
        var definition = EventCatalog.Find("era_absolutism_relay");
        var pick = Array.FindIndex(definition.Options, o => o.Effect.Grants.Any(g => g.Id == "era_trade_flow"));
        Check(pick >= 0, "the post road improves actual trade");
        var grant = definition.Options[pick].Effect.Grants.Single();
        var pending = EventSystem.RaiseDefinition(c, c.Player.Id, definition);
        var map = c.ProvinceMap;
        var before = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(c, "road"), "road");
        Check(before.Success && pending is not null, "save the offered post road: " + before.Warning);
        c = before.Campaign;
        // Import restores the province arrays. The client supplies the topology
        // separately, and another export requires the attached map.
        c.AttachProvinceTopology(map);
        EventSystem.Resolve(c, c.PendingEvents.Single(), pick);
        var after = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(c, "road"), "road");
        Check(after.Success, "save an active trade grant: " + after.Warning);
        c = after.Campaign;
        int expiry = 17 + grant.Days;
        var active = c.Player.Modifiers.Single(m => m.Id == grant.Id);
        Check(grant.Days > 0 && active.ExpiresDay == expiry, "persist the exact expiry");
        Day(c, expiry - 1);
        ModifierSystem.Tick(c);
        NationalModifiers.Tick(c);
        var reach = NationalModifiers.Of(c.Player, "trade_reach");
        var output = NationalModifiers.Of(c.Player, "output");
        Day(c, expiry);
        ModifierSystem.Tick(c);
        NationalModifiers.Tick(c);
        Check(!ModifierSystem.Has(c.Player, grant.Id) &&
              Math.Abs(reach - NationalModifiers.Of(c.Player, "trade_reach") - .02f) < 1e-5f &&
              Math.Abs(output - NationalModifiers.Of(c.Player, "output") - .002f) < 1e-5f,
              "trade reach and output apply until the exclusive expiry");
        Console.WriteLine("PASS era events: the post road survives both saves and expires on time");
    }

    static void CheckPreviews()
    {
        var c = ExclaveSupplyTests.Rack();
        var n = c.Nations[0];
        n.Productivity = 1;
        n.CurrentResearch = "";
        var debit = ScriptedEffects.From(("productivity", -0.004f), ("research", 5f), ("army_experience", 1f));
        var previous = Loc.Language;
        try
        {
            foreach (var language in new[] { "english", "russian" })
            {
                Loc.Language = language;
                var summary = ScriptedEffects.InlineSummary(c, n, debit);
                var detail = string.Join(" ", ScriptedEffects.PreviewForNation(c, n, debit));
                var small = "−" + 0.004m.ToString(Loc.Culture);
                Check(summary.Contains(small) && detail.Contains(small) &&
                      detail.Contains(0.996m.ToString(Loc.Culture)) && !summary.Contains("-+"),
                      $"small loss in both previews ({language}): {summary} / {detail}");
                Check(!summary.Contains('_') && !detail.Contains('_') &&
                      ScriptedEffects.PreviewForNation(c, n, debit).Count == 2,
                      "experience label and no research credit for an idle lab");
                n.CurrentResearch = "trial";
                Check(ScriptedEffects.PreviewForNation(c, n, debit).Count == 3, "active research preview");
                n.CurrentResearch = "";
            }
        }
        finally { Loc.Language = previous; }
        Console.WriteLine("PASS era events: precise localized costs and target-aware benefits");
    }

    static void CheckChapters()
    {
        const string sample = """
        {
          "other_choice": {
            "era":"bench", "title":"Choice II", "description":"After the interval",
            "options":[{"title":"A","effects":{"treasury":1}},{"title":"B","effects":{"treasury":2}}]
          },
          "harbour": {
            "era":"coast", "title":"Ports", "description":"Two regions",
            "trigger":{"min_coastal_states":2,"max_coastal_states":2},
            "options":[{"title":"A","effects":{"treasury":1}},{"title":"B","effects":{"treasury":2}}]
          },
          "delayed": {
            "era":"confessional", "title":"Return", "description":"Report", "weight":0,
            "decision_days":7, "ai_option":1, "ai_when":{"min_stability":0.4},
            "ai_alternatives":[{"option":2,"when":{"min_stability":0.7}}],
            "options":[{"title":"A","effects":{"treasury":1}},{"title":"B","effects":{"treasury":2}},
                       {"title":"C","effects":{"treasury":3},"next":"delayed","next_days":1}]
          }
        }
        """;
        var errors = new List<string>();
        EventCatalog.Load(sample, errors);
        Check(errors.Count == 0, string.Join(" / ", errors));
        var chapter = EventCatalog.ForEra("confessional").Single(e => e.Id == "delayed");
        foreach (var bad in new[] { sample.Replace("\"option\":2", "\"option\":3"),
                                    sample.Replace("\"min_stability\":0.7", ""),
                                    sample.Replace("\"min_stability\":0.4", "") })
        {
            errors.Clear();
            Check(!EventCatalog.Read(bad, errors).Any(e => e.Id == "delayed") && errors.Count > 0,
                "invalid AI choices must not be silently registered");
        }

        var c = ExclaveSupplyTests.Rack();
        c.ConfigureSinglePlayer(0);
        var ports = EventCatalog.ForEra("coast").Single();
        Check(ports.Eligible(c, c.Player) && !ports.Eligible(c, c.Nations[1]), "count coastal states, not harbours");
        c.States[1].NationMapIndex = c.Nations[1].MapIndex;
        c.States[1].NationId = c.Nations[1].Tag;
        c.InvalidateStateIndex();
        Check(!ports.Eligible(c, c.Player) && ports.Eligible(c, c.Nations[1]), "use current coastal ownership");
        c.Player.EventMemory["bench_choice"] = 3;
        c.Player.Stability = 0.8f;
        c.Defines.EraEventSpacingDays = 540;
        Day(c, 542);
        Check(!EventSystem.DealEraEvent(c, c.Player, "bench"), "spontaneous draw inside spacing interval");
        Day(c, 543);
        Check(EventSystem.DealEraEvent(c, c.Player, "bench"), "another opportunity at the inclusive interval");
        EventChains.FollowUp(c, c.Player, chapter.Id, 2);
        EventChains.FollowUp(c, c.Player, chapter.Id, 2);
        var snapshotBytes = SaveSystem.ExportNetworkSnapshot(c, "chapters");
        var snapshot = SaveSystem.ImportNetworkSnapshot(snapshotBytes, "chapters");
        Check(snapshot.Success, "scheduled chapter: " + snapshot.Warning);
        c = snapshot.Campaign;
        Check(c.ScheduledEvents.Single().Day == 545 && c.ScheduledEvents[0].EventId == chapter.Id, "one saved deadline");
        Clock(c, 0);
        Day(c, 545);
        EventChains.RaiseDue(c);
        Check(c.ScheduledEvents.Count == 1 && c.PendingEvents.Single().Title != chapter.Title, "never overwrite a player prompt");
        EventSystem.Resolve(c, c.PendingEvents.Single(), 0);
        Day(c, 546);
        EventChains.RaiseDue(c);
        Check(c.PendingEvents.Single().ExpiresDay == 553 && c.Player.EventMemory["delayed"] == 546, "full window after delay");
        EventSystem.Resolve(c, c.PendingEvents.Single(), 2);
        Check(c.ScheduledEvents.Count == 0, "an answered chapter cannot schedule itself again");

        // A busy desk defers the eligibility check itself. The era can change in the meantime.
        var waiting = SaveSystem.ImportNetworkSnapshot(snapshotBytes, "chapters");
        Check(waiting.Success, "restore the blocked chapter: " + waiting.Warning);
        c = waiting.Campaign;
        Clock(c, 0);
        Day(c, 545);
        EventChains.RaiseDue(c);
        Clock(c, 1);
        Check(c.HistoricalEra.HasPassed("CONFESSIONAL") && !c.HistoricalEra.HasPassed(c.HistoricalEra.Id) &&
              !c.HistoricalEra.HasPassed(c.HistoricalEra.NextId) && !c.HistoricalEra.HasPassed("unknown_mod_era"),
            "only earlier stages on this clock have passed");
        EventSystem.Resolve(c, c.PendingEvents.Single(), 0);
        Day(c, 546);
        EventChains.RaiseDue(c);
        Check(c.PendingEvents.Count == 0 && c.ScheduledEvents.Count == 0 && !c.Player.EventMemory.ContainsKey(chapter.Id),
            "a free desk cannot reopen a chapter from the previous era");

        c.ScenarioMeta = new ScenarioMetadata { EraSet = LateModernEra.SetId, Era = "late_cold_war" };
        c.HistoricalEra = LateModernEra.Restore(c, new EraClock(1, 0, 0, 0, 0));
        Check(c.HistoricalEra.HasPassed("late_cold_war") && !c.HistoricalEra.HasPassed("industrial") &&
              !c.HistoricalEra.HasPassed("globalisation"), "the short ladder uses its own order");

        foreach (string mode in new[] { "observer", "AI", "cabinet", "next era" })
        {
            c = ExclaveSupplyTests.Rack();
            c.ConfigureSinglePlayer(0);
            Clock(c, 0);
            var n = mode == "AI" ? c.Nations[1] : c.Player;
            n.Treasury = 100;
            n.Stability = 0.8f;
            c.ObserverMode = mode == "observer";
            if (mode == "cabinet") Delegation.Set(n, Delegation.Cabinet, true);
            EventChains.FollowUp(c, n, chapter.Id, 7);
            Day(c, 6);
            EventChains.RaiseDue(c);
            Check(c.ScheduledEvents.Count == 1 && !n.EventMemory.ContainsKey(chapter.Id), "never issue early");
            if (mode == "next era") Clock(c, 1);
            Day(c, 7);
            EventChains.RaiseDue(c);
            Check(c.ScheduledEvents.Count == 0 && c.PendingEvents.Count == 0 &&
                n.Treasury == (mode == "next era" ? 100 : 103), "chapter eligibility and third-option priority: " + mode);
        }
        foreach (var legacy in new[] { false, true })
        foreach (var mode in new[] { "observer", "AI", "cabinet", "player" })
        {
            c = ExclaveSupplyTests.Rack();
            c.ConfigureSinglePlayer(0);
            Clock(c, 0);
            Day(c, 15);
            c.Player.Treasury = 100;
            c.Player.Stability = 0.3f;
            var pending = EventSystem.RaiseEraChoice(c, c.Player, chapter);
            if (legacy) pending.EraEventId = null;
            using var file = new MemoryStream();
            SaveSystem.WriteBinary(file, SaveSystem.CampaignSave.Capture(c, ""), null, SaveContainer.BrotliCodec, 1);
            file.Position = 0;
            c = SaveSystem.ReadBinary(file).Restore();
            c.Defines.EventIntervalDays = 0;
            var country = c.Nations[0];
            Check(c.PendingEvents.Single().EraEventId == (legacy ? null : chapter.Id), "open chapter identity");
            // The country crosses both AI thresholds while waiting for a decision.
            country.Stability = mode == "cabinet" ? 0.5f : 0.8f;
            if (mode == "observer") c.ObserverMode = true;
            if (mode == "AI") c.ConfigureSinglePlayer(1);
            if (mode == "cabinet") Delegation.Set(country, Delegation.Cabinet, true);
            Day(c, 16);
            EventSystem.Tick(c);
            Check(c.PendingEvents.Count == (mode == "player" ? 1 : 0) &&
                  country.Treasury == (mode == "player" ? 100 : mode == "cabinet" ? 102 : 103),
                $"open choice after load: {mode} legacy={legacy}");
        }

        c = ExclaveSupplyTests.Rack();
        c.ConfigureSinglePlayer(0);
        Clock(c, 0);
        Day(c, 18);
        var immediate = new CampaignEventDefinition
        {
            Id = "immediate", Title = "Earlier",
            Options = new[] { new CampaignEventOption { Title = "Now", Next = chapter.Id } }
        };
        var prompt = EventSystem.RaiseDefinition(c, c.Player.Id, immediate);
        var command = new ResolveCampaignEventCommand { IssuerId = c.Player.Id, EventId = prompt.Id };
        command.Apply(c);
        var following = c.PendingEvents.Single();
        Check(following.Title == chapter.Title && following.Id != prompt.Id, "new id for an immediate chapter");
        command.Apply(c);
        Check(c.PendingEvents.Single() == following, "a repeated command must not answer the next chapter");
        int nextId = prompt.Id;
        for (int i = 0; i < 4096; i++) nextId = EventSystem.AdvanceEventId(nextId);
        Check(nextId != prompt.Id, "long mod chains do not wrap to their first command after 4096 steps");

        Console.WriteLine("PASS era events: live coasts, spacing, chapter save, waiting, AI priority, delegation, takeover and rollover");

        static void Clock(Campaign world, int stage)
        {
            world.ScenarioMeta = new ScenarioMetadata { EraSet = EraSets.DefaultSetId, Era = LateModernEra.StageId(0) };
            world.ScenarioFlags = new HashSet<string> { ScenarioWorld.AuthoritativeProvinces };
            world.HistoricalEra = LateModernEra.Restore(world, new EraClock(stage, stage == 0 ? -1 : 0, 0, 0, 0), freeProgression: true);
        }
    }

    static void CheckAnswers()
    {
        // A single eligible card with distinct, exactly representable effects makes
        // both AI branches observable independently of the shipped narrative text.
        var errors = new List<string>();
        EventCatalog.Load("""
        { "bench_choice": {
            "title":"Choice", "description":"Two answers", "era":"bench", "decision_days":9,
            "trigger":{"min_stability":0.35}, "ai_option":1, "ai_when":{"min_stability":0.7},
            "options":[{"title":"A","effects":{"treasury":2}},{"title":"B","effects":{"treasury":7}}]
        } }
        """, errors);
        Check(errors.Count == 0, string.Join(" / ", errors));
        var c = ExclaveSupplyTests.Rack();
        c.ConfigureSinglePlayer(0);
        Day(c, 5);
        var player = c.Player;
        var ai = c.Nations[1];
        var random = c.Random.State;
        player.Treasury = 100f;
        player.Stability = 0.34f;
        Check(!EventSystem.DealEraEvent(c, player, "bench") && !player.EventMemory.ContainsKey("bench_choice"),
            "failed trigger must not consume the card");
        player.Stability = 0.8f;
        Check(!EventSystem.DealEraEvent(c, player, "bench_other") && EventSystem.DealEraEvent(c, player, "bench"),
            "exact stage match for an eligible country");
        var pending = c.PendingEvents.Single();
        Check(pending.CreatedDay == 5 && pending.ExpiresDay == 14 && player.Treasury == 100f,
            "a player gets time to choose without an immediate effect");
        ai.Stability = 0.5f;
        ai.Treasury = 100f;
        Check(EventSystem.DealEraEvent(c, ai, "bench") && ai.Treasury == 102f && c.PendingEvents.Single() == pending,
            "AI takes option zero below the threshold while another country has a pending choice");
        Check(c.Random.State == random, "dealing a card consumed world RNG");

        var saved = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(c, "era"), "era");
        Check(saved.Success, "pending snapshot: " + saved.Warning);
        var loaded = saved.Campaign;
        var waiting = loaded.PendingEvents.Single();
        Check(loaded.Player.EventMemory["bench_choice"] == 5 && loaded.Nations[1].EventMemory["bench_choice"] == 5 &&
              waiting.NationId == loaded.Player.Id && waiting.ExpiresDay == 14, "pending choice and both memories survive loading");
        EventSystem.Resolve(loaded, waiting, 1);
        Day(loaded, 5 + loaded.Defines.EventMemoryDays + 1);
        Check(loaded.Player.Treasury == 107f && loaded.PendingEvents.Count == 0 &&
              !EventSystem.DealEraEvent(loaded, loaded.Player, "bench") &&
              !EventSystem.DealEraEvent(loaded, loaded.Nations[1], "bench"), "a resolved card never repeats after loading");

        foreach (var mode in new[] { "AI", "observer", "cabinet" })
        {
            var world = ExclaveSupplyTests.Rack();
            world.ConfigureSinglePlayer(0);
            var n = mode == "AI" ? world.Nations[1] : world.Player;
            n.Stability = 0.8f;
            n.Treasury = 100f;
            world.ObserverMode = mode == "observer";
            if (mode == "cabinet") Delegation.Set(n, Delegation.Cabinet, true);
            Check(EventSystem.DealEraEvent(world, n, "bench") && n.Treasury == 107f && world.PendingEvents.Count == 0,
                mode + " resolves option one when ai_when is true");
        }
        Console.WriteLine("PASS era events: trigger, player, AI, observer, delegated cabinet and saved event memory");
    }
}
