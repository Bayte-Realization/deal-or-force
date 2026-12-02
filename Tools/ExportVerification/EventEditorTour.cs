using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    internal void VerificationOpenEventEditor() => OpenEventEditor();
    internal EventFileDocument VerificationEventDocument => _eventDocument;
}

public partial class ExportVerification
{
    /// <summary>
    /// DOF_TOUR_EDITOR=events: the event editor with a chain of two events built in it, the picker of effects, and
    /// the first event tried in the running game, answered, and its next chapter waiting for its day.
    /// </summary>
    private async Task TourEventEditor(DealOrForceGame game)
    {
        game.VerificationOpenEventEditor();
        await Wait(1.5);
        var document = game.VerificationEventDocument;
        Check(document is not null, "the event editor opens with a file");
        if (document is null) return;
        var letter = document.AddEvent("A letter from abroad");
        var reply = document.AddEvent("The reply");
        document.Change(file =>
        {
            foreach (var key in file.Select(pair => pair.Key).Where(key => key != letter && key != reply).ToList()) file.Remove(key);
            file[letter] = JsonNode.Parse(@"{
                ""title"": ""A letter from abroad"",
                ""description"": ""A neighbour's foreign minister writes privately: a treaty, if we can agree on the price."",
                ""picture"": ""diplomacy"",
                ""trigger"": { ""min_stability"": 0.3, ""at_war"": false },
                ""options"": [
                  { ""title"": ""Open talks"", ""consequence"": ""Their answer comes in three days."",
                    ""effects"": { ""prestige"": 5, ""treasury_percent"": -0.01 }, ""next"": """ + reply + @""", ""next_days"": 3 },
                  { ""title"": ""Ignore it"", ""effects"": { ""stability"": -0.01 } } ] }");
            file[reply] = JsonNode.Parse(@"{
                ""title"": ""The reply"", ""description"": ""They accept."", ""picture"": ""ceasefire"", ""weight"": 0,
                ""options"": [ { ""title"": ""Sign"", ""effects"": { ""stability"": 0.02, ""unlock_feature"": [""aviation""] } } ] }");
        });
        Check(document.Problems().Count == 0 && document.Links().Count == 1, "a chain of two events is built in the editor: " + string.Join("; ", document.Problems()));
        game.VerificationOpenEventEditor();
        await Wait(1.5);
        await Capture("event-editor");

        var add = game.FindChild("AnswerEffects1", true, false)?.FindChild("AddEffect", true, false) as Button;
        Check(add is not null, "each answer has its own effect builder");
        add?.EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(1.0);
        var picker = game.FindChild("ScriptTermPicker", true, false) as AcceptDialog;
        Check(picker is not null && (picker.FindChild("TermList", true, false) as ItemList)?.ItemCount > 50,
            "the effect picker lists the whole catalogue, grouped");
        if (picker?.FindChild("TermList", true, false) is ItemList terms)
        {
            for (var i = 0; i < terms.ItemCount; i++)
                if (terms.IsItemSelectable(i)) { terms.Select(i); terms.EmitSignal(ItemList.SignalName.ItemSelected, i); break; }
        }
        await Wait(.5);
        await Capture("event-editor-picker");
        picker?.QueueFree();
        await Wait(.3);

        // The tour watches as an observer; an event is tried on a country somebody plays.
        var world = game.VerificationWorld;
        if (world.Player is null || world.ObserverMode)
        {
            world.ObserverMode = false;
            world.ConfigureSinglePlayer(world.Nations.First(n => n.Tag == "FRA").Id);
        }
        world.IsPaused = true;
        world.PendingEvents.RemoveAll(item => item.NationId == world.Player.Id);
        var tryIt = game.FindChild("TryEventInGame", true, false) as Button;
        Check(tryIt is not null, "the editor has its try-it-in-the-game button");
        tryIt?.EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(2.0);
        var raised = world.PendingEvents.FirstOrDefault(item => item.NationId == world.Player.Id);
        Check(raised is not null && raised.Title == "A letter from abroad", "the event is put in front of the player's country");
        await Capture("event-editor-tried");
        if (raised is null) return;
        var day = world.ElapsedDays;
        EventSystem.Resolve(world, raised, 0);
        Check(world.ScheduledEvents.Any(item => item.NationId == world.Player.Id && item.EventId == reply && item.Day == day + 3),
            "answering it puts the reply three days ahead, as the chain says");
        GD.Print($"TOUR_EVENT_EDITOR chain={document.Links().Count} scheduled={world.ScheduledEvents.Count}");
    }
}
