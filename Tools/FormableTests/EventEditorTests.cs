using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using DealOrForce.Simulation;

/// <summary>
/// The event editor's ground: the catalogue of conditions and effects it picks from, conditions read out in
/// words, chains of events in the engine, and the file it edits. Until 2 December an event's consequences were
/// JSON by hand from a list in a code comment, conditions were shown to nobody, and an event could not lead
/// to another.
/// </summary>
static class EventEditorTests
{
    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("FAIL event editor: " + label);
        Console.WriteLine("PASS event editor: " + label);
    }

    [TestSuite("--event-editor-only", IncludeInDefaultRun = true,
        Description = "Condition and effect catalogue, conditions in words, event chains in the engine, and the event file document.")]
    public static void Run()
    {
        Catalogue();
        Words();
        Chains();
        FileDocument();
    }

    private static List<string> ParseEffect(string json)
    {
        var errors = new List<string>();
        using var document = JsonDocument.Parse(json);
        ScriptedEffects.Parse(document.RootElement, "test", errors);
        return errors;
    }

    private static List<string> ParseTrigger(string json)
    {
        var errors = new List<string>();
        using var document = JsonDocument.Parse(json);
        ScriptedTrigger.Parse(document.RootElement, "test", errors);
        return errors;
    }

    private static void Catalogue()
    {
        var effects = ScriptVocabulary.Effects;
        var conditions = ScriptVocabulary.Conditions;
        Check(effects.Count >= 50 && conditions.Count >= 70, $"the catalogue lists the engine's words ({effects.Count} effects, {conditions.Count} conditions)");
        var refused = new List<string>();
        foreach (var term in effects.Where(t => t.Kind == ScriptTermKind.Number))
            foreach (var op in term.AddOnly ? new[] { ScriptOperation.Add } : new[] { ScriptOperation.Add, ScriptOperation.Percent, ScriptOperation.Mult, ScriptOperation.Set })
            {
                var key = ScriptVocabulary.EffectKey(term.Key, op);
                if (ParseEffect($"{{\"{key}\": 0.01}}").Count > 0) refused.Add(key);
            }
        Check(refused.Count == 0, "every number effect the catalogue offers parses in each of its four forms: " + string.Join(", ", refused.Take(8)));
        var refusedConditions = conditions.Where(t => t.Kind == ScriptTermKind.Number)
            .SelectMany(t => new[] { ScriptVocabulary.ConditionKey(t.Key, true), ScriptVocabulary.ConditionKey(t.Key, false) })
            .Where(key => ParseTrigger($"{{\"{key}\": 1}}").Count > 0).ToList();
        Check(refusedConditions.Count == 0, "every number condition parses as at least and at most: " + string.Join(", ", refusedConditions.Take(8)));
        Check(ParseTrigger("{\"at_war\": true, \"is_movement\": false, \"tags\": [\"FRA\"], \"has_feature\": \"aviation\", \"missing_feature\": [\"nukes\"]}").Count == 0,
            "the listed conditions parse in the form the editor writes them");
        Check(ParseEffect("{\"unlock_feature\": [\"aviation\"], \"restrict_feature\": \"drones\", \"income_penalty\": {\"share\": 0.05, \"days\": 30}}").Count == 0,
            "and so do the listed effects");
        var missing = ScriptedEffects.Vocabulary.Select(v => v.Key)
            .Where(key => !key.Contains("GOOD", StringComparison.Ordinal) && !key.StartsWith("reputation.", StringComparison.Ordinal))
            .Where(key => ScriptVocabulary.Effect(key) is null).ToList();
        Check(missing.Count == 0, "no effect the parser takes is missing from the catalogue: " + string.Join(", ", missing));
        var unnamed = effects.Concat(conditions).Where(t => t.Label.Length == 0 || t.Label == t.Key).Select(t => t.Key).Distinct().ToList();
        Check(unnamed.Count <= 3, $"nearly every term has a name a person reads, not its key ({unnamed.Count}: {string.Join(", ", unnamed)})");
        Check(effects.All(t => Array.IndexOf(ScriptVocabulary.Groups, t.Group) >= 0) && conditions.All(t => Array.IndexOf(ScriptVocabulary.Groups, t.Group) >= 0),
            "every term sits in a group the picker shows");
        Check(ScriptVocabulary.TryReadEffectKey("stability_percent", out var read, out var operation) && read.Key == "stability" && operation == ScriptOperation.Percent &&
              ScriptVocabulary.TryReadConditionKey("max_inflation", out var condition, out var atLeast) && condition.Key == "inflation" && !atLeast,
            "a file's keys read back as term and operation");
        var stability = ScriptVocabulary.Effect("stability")!;
        Check(Math.Abs(ScriptVocabulary.ToShown(stability, ScriptOperation.Add, 0.03) - 3) < 1e-9 &&
              Math.Abs(ScriptVocabulary.FromShown(stability, ScriptOperation.Add, 3) - 0.03) < 1e-9 &&
              Math.Abs(ScriptVocabulary.ToShown(stability, ScriptOperation.Mult, 1.1) - 1.1) < 1e-9,
            "a share is typed as percent, a multiplier as it is");
    }

    private static void Words()
    {
        var lines = ScriptVocabulary.DescribeConditions(JsonNode.Parse(
            "{\"min_stability\": 0.4, \"at_war\": true, \"has_feature\": [\"aviation\"], \"tags\": [\"fra\"], \"max_treasury\": 50}")!.AsObject());
        Check(lines.Count == 5 && lines[0].Contains("40%") && lines[0].Contains("Stability") && lines[1] == "At war" &&
              lines[2].Contains("Aviation") && lines[3].Contains("FRA") && lines[4].Contains("$50"),
            "conditions read out in words: " + string.Join(" | ", lines));
        var effectLines = ScriptVocabulary.DescribeEffects(JsonNode.Parse("{\"stability\": 0.02}")!.AsObject(), out var errors);
        Check(errors.Count == 0 && effectLines.Count == 1 && effectLines[0].Contains("Stability"), "effects read the way the event window reads them: " + string.Join(" | ", effectLines));
        Check(ScriptVocabulary.CheckConditions(JsonNode.Parse("{\"min_stabilty\": 0.4}")!.AsObject()).Any(e => e.Contains("stability")),
            "a misspelt condition is caught with the word it should be");
        Check(ScriptVocabulary.FeatureName("long_range_forces").Length > 0 && ScriptVocabulary.Humanize("long_range_forces") == "Long range forces",
            "a mechanic has a name even before its translation");
    }

    private const string ChainFile = @"{
      ""chain_test_a"": { ""title"": ""A"", ""description"": ""a"", ""weight"": 0,
        ""options"": [ { ""title"": ""On"", ""effects"": { ""stability"": 0.01 }, ""next"": ""chain_test_b"" },
                       { ""title"": ""Stop"", ""effects"": {} } ] },
      ""chain_test_b"": { ""title"": ""B"", ""description"": ""b"", ""weight"": 0,
        ""options"": [ { ""title"": ""Later"", ""effects"": {}, ""next"": ""chain_test_c"", ""next_days"": 5 } ] },
      ""chain_test_c"": { ""title"": ""C"", ""description"": ""c"", ""weight"": 0, ""trigger"": { ""min_stability"": 0 },
        ""options"": [ { ""title"": ""End"", ""effects"": {} } ] },
      ""chain_test_missing"": { ""title"": ""M"", ""description"": ""m"", ""weight"": 0,
        ""options"": [ { ""title"": ""Nowhere"", ""effects"": {}, ""next"": ""chain_test_nowhere"" } ] }
    }";

    private static void Chains()
    {
        var errors = new List<string>();
        EventCatalog.Load(ChainFile, errors);
        try
        {
            Check(errors.Count == 0 && EventCatalog.All.First(d => d.Id == "chain_test_b").Options[0] is { Next: "chain_test_c", NextDays: 5 },
                "an answer names the next event and its days: " + string.Join("; ", errors));
            var world = Campaign.CreateBootstrap(20261203);
            var player = world.Nations.First(n => n.Tag == "FRA");
            world.ConfigureSinglePlayer(player.Id);
            world.IsPaused = false;
            world.Defines.HoursPerTick = 24;
            // No ordinary draw on the player's desk: the chain is what is tested.
            world.Defines.EventIntervalDays = 0;
            var clean = CampaignFingerprint.Of(world);
            var a = EventSystem.RaiseDefinition(world, player.Id, EventCatalog.All.First(d => d.Id == "chain_test_a"));
            Check(a is not null && world.PendingEvents.Count(p => p.NationId == player.Id) == 1, "an event is put in front of a country by name");
            Check(EventSystem.RaiseDefinition(world, player.Id, EventCatalog.All.First(d => d.Id == "chain_test_c")) is null,
                "but not over one already waiting there");
            EventSystem.Resolve(world, a, 0);
            var b = world.PendingEvents.FirstOrDefault(p => p.NationId == player.Id);
            Check(b is not null && b.Title == "B", "an answer with no days leads straight to the next event");
            var day = world.ElapsedDays;
            EventSystem.Resolve(world, b, 0);
            Check(world.PendingEvents.All(p => p.NationId != player.Id) && world.ScheduledEvents.Count == 1 &&
                  world.ScheduledEvents[0] is { EventId: "chain_test_c" } scheduled && scheduled.Day == day + 5,
                "an answer with days waits for them");
            Check(CampaignFingerprint.Of(world) != clean, "a chapter still to come is part of the world's fingerprint");

            // Saved with the world: a world with a province map, since a save needs one.
            var folder = Path.Combine(Path.GetTempPath(), "dof-chains-" + Guid.NewGuid().ToString("N"));
            var mapped = ExclaveSupplyTests.Rack();
            mapped.ScheduledEvents.Add(new ScheduledCampaignEvent { NationId = mapped.Nations[0].Id, EventId = "chain_test_c", Day = 42 });
            SaveSystem.Save(folder, "chains", mapped, "");
            var back = SaveSystem.Load(folder, "chains", "");
            Check(back.Success && back.Campaign.ScheduledEvents.Count == 1 && back.Campaign.ScheduledEvents[0] is { EventId: "chain_test_c", Day: 42 },
                "and it is saved with the world: " + back.Warning);

            for (var i = 0; i < 4; i++) world.TickDay();
            Check(world.PendingEvents.All(p => p.Title != "C"), "it does not come before its day");
            for (var i = 0; i < 3 && world.PendingEvents.All(p => p.Title != "C"); i++) world.TickDay();
            var c = world.PendingEvents.FirstOrDefault(p => p.NationId == player.Id && p.Title == "C");
            Check(c is not null && world.ScheduledEvents.Count == 0, $"and comes on it (day {world.ElapsedDays - day})");
            EventSystem.Resolve(world, c, 0);
            Check(CampaignFingerprint.Of(world) == CampaignFingerprint.Of(world) && world.ScheduledEvents.Count == 0, "the chain ends where its last answer leads nowhere");

            // A country nobody plays answers a chapter itself, the day after.
            var other = world.Nations.First(n => n.Tag == "DEU");
            var aiEvent = EventSystem.RaiseDefinition(world, other.Id, EventCatalog.All.First(d => d.Id == "chain_test_a"));
            EventSystem.Resolve(world, aiEvent, 0);
            Check(world.ScheduledEvents.Any(s => s.NationId == other.Id && s.EventId == "chain_test_b") && world.PendingEvents.All(p => p.NationId != other.Id),
                "a country nobody plays gets its next chapter the next day, not the same moment");
            world.TickDay();
            Check(world.PendingEvents.All(p => p.NationId != other.Id) && world.ScheduledEvents.Any(s => s.NationId == other.Id && s.EventId == "chain_test_c"),
                "and answers it itself, which carries its chain on");

            var missing = EventSystem.RaiseDefinition(world, player.Id, EventCatalog.All.First(d => d.Id == "chain_test_missing"));
            EventSystem.Resolve(world, missing, 0);
            Check(world.PendingEvents.All(p => p.NationId != player.Id), "an answer leading to an event no file has ends the chain without harm");
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
        finally
        {
            EventCatalog.Load(@"{ ""chain_test_a"": {""remove"": true}, ""chain_test_b"": {""remove"": true},
                ""chain_test_c"": {""remove"": true}, ""chain_test_missing"": {""remove"": true} }", new List<string>());
        }
        Check(EventCatalog.All.All(d => !d.Id.StartsWith("chain_test_", StringComparison.Ordinal)), "the test's events leave the catalogue");
    }

    private static void FileDocument()
    {
        var root = Path.Combine(Path.GetTempPath(), "dof-eventfile-" + Guid.NewGuid().ToString("N"));
        try
        {
            var document = EventFileDocument.Create("My Story!");
            Check(document.RelativePath == "events/my_story.json" && document.Dirty, "a new file is named from its title, and is unsaved");
            var first = document.AddEvent("The letter");
            var second = document.AddEvent("The reply");
            document.Change(file =>
            {
                var option = file[first]!["options"]![0]!.AsObject();
                option["next"] = second;
                option["next_days"] = 3;
                file[first]!["description"] = "A letter arrives.";
                file[second]!["description"] = "They answer.";
                file[first]!["custom_field_the_editor_does_not_show"] = "kept";
            });
            Check(document.EventIds.SequenceEqual(new[] { "the_letter", "the_reply" }) && document.Links().Single() is { From: "the_letter", To: "the_reply", Days: 3 },
                "events keep their order and an answer's arrow is read");
            document.RenameEvent(second, "reply");
            Check(document.Links().Single().To == "reply" && document.Event("reply") is not null && document.EventIds.SequenceEqual(new[] { "the_letter", "reply" }),
                "renaming an event moves the arrows that lead to it, and keeps its place");
            Check(document.Problems().Count == 0, "a sound file has nothing to say: " + string.Join("; ", document.Problems()));
            document.Change(file => file["reply"]!["options"]![0]!["next"] = "the_letter");
            Check(document.Problems().Count == 0, "a loop with days in it is a story, not a fault");
            document.Change(file => file["the_letter"]!["options"]![0]!["next_days"] = 0);
            document.Change(file => file["reply"]!["options"]![0]!["next"] = "the_letter");
            var loop = document.Problems();
            Check(loop.Any(p => p.Contains("same day", StringComparison.Ordinal)), "a loop that comes back the same day is named: " + string.Join("; ", loop));
            document.Change(file => file["reply"]!["options"]![0]!["next"] = "nowhere_event");
            Check(document.Problems().Any(p => p.Contains("nowhere_event", StringComparison.Ordinal)), "an arrow to an event no file has is named");
            document.Undo();
            Check(document.Links().Any(l => l.From == "reply" && l.To == "the_letter") && document.CanRedo, "undo takes a change back");
            document.Redo();
            document.Change(file => file["reply"]!["options"]![0]!.AsObject().Remove("next"));
            var path = document.Save(root);
            Check(File.Exists(path) && !document.Dirty && File.ReadAllText(path).Contains("custom_field_the_editor_does_not_show"),
                "saved into the mod, with the fields the editor does not show");
            var read = EventCatalog.Read(File.ReadAllText(path), new List<string>());
            Check(read.Count == 2 && read[0].Options[0] is { Next: "reply", NextDays: 0 }, "and the game reads the file it wrote");
            var again = EventFileDocument.Open(path, document.RelativePath, isTheModsOwn: true);
            Check(!again.Dirty && again.EventIds.Count == 2, "reopened, it is the file as saved");
            var copy = EventFileDocument.Open(path, document.RelativePath, isTheModsOwn: false);
            var refused = false;
            try { copy.Save(root); } catch (InvalidDataException) { refused = true; }
            Check(refused, "a copy of another file does not write over the mod's own file of that name");
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
