// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // Recreate the text a legacy version issued using only a private, paused copy.
    // The historical count tests that reading keeps the original event, even after migration.
    private async Task VerifyRestoredClaim(DealOrForceGame game, Campaign world, int region)
    {
        if (!HasIsolatedDocuments) throw new InvalidOperationException("The claim probe needs a private copy.");
        var state = world.StateByMapIndex(region);
        var owner = world.NationByMapIndex(state.NationMapIndex);
        var language = Loc.Language;
        var stamp = CampaignFingerprint.Of(world);
        var rng = world.Random.State;
        Loc.Language = "english";
        var legacy = LegacyClaim(world, state, owner);
        world.PendingEvents.Insert(0, legacy);
        try
        {
            await SelectEventShell(game);
            await InspectClaim(game, owner, "english");
            await InspectClaim(game, owner, "russian");
            Check(world.PendingEvents.Contains(legacy) && legacy.Options[0].DeclareWarOn == owner.Id &&
                legacy.Options[0].WarGoalStateMapIndex == region, "viewing messages leaves the original decision pending");
        }
        finally
        {
            world.PendingEvents.Remove(legacy);
            Loc.Language = language;
        }
        Check(world.IsPaused && stamp == CampaignFingerprint.Of(world) && rng == world.Random.State,
            "reading the claim changes neither simulation nor random state");
    }

    private static PendingCampaignEvent LegacyClaim(Campaign world, ScenarioState state, Nation owner)
    {
        // A current loader may repair a stale name. Reversing the live display
        // string would test the repair, not the two fields stored by the old writer.
        const string recipe = "rising:salvation_front:IND:India";
        const string place = "Eastern Balochistan";
        if (state.Name != place || owner.Tag != "I03")
            throw new InvalidOperationException($"Unexpected restored opponent: {owner.Tag}, state {state.MapIndex}.");
        var old = new ScenarioState
        {
            Id = state.Id, Name = state.Name, MapIndex = state.MapIndex,
            ParentMapIndex = state.ParentMapIndex, NationMapIndex = state.NationMapIndex,
            Population = 2_755_490
        };
        var item = LostLands.Question(world.ElapsedDays, world.Player.Id, old, owner);
        var first = item.Options[0];
        item.Title = $"{place} is still ours";
        item.Description = $"{place} was ours, and {recipe} holds it - 2,755,490 people, on ground every map of ours " +
            "still draws inside the border. We are stronger than they are now. The cabinet wants to know what " +
            "this country means to do about it.";
        item.Options[0] = new CampaignEventOption
        {
            Title = first.Title, Effect = first.Effect, DeclareWarOn = owner.Id,
            WarGoalStateMapIndex = state.MapIndex,
            Consequence = $"War with {recipe}, declared over {place} as a reconquest."
        };
        return item;
    }

    private async Task InspectClaim(DealOrForceGame game, Nation owner, string language)
    {
        Loc.Language = language;
        game.Call("RefreshLocalisedText");
        game.Call("Refresh");
        await Wait(.55);
        var panel = (PanelContainer)game.FindChild("EventDialog", true, false);
        var story = (Label)panel.FindChild("EventStory", true, false);
        var take = (Button)panel.FindChild("EventChoice0", true, false);
        var actor = language == "english" ? "National Salvation Front of India" : Loc.Format("rising.salvation_front", Loc.Get("India"));
        GD.Print($"CLAIM_VIEW lang={language} target={owner.Tag} live={owner.DisplayName} actor={actor}");
        Check(story.IsVisibleInTree() && story.Text.Contains(actor), "claim names the historical opponent " + language);
        Check(take.IsVisibleInTree() && take.AccessibilityName.Contains(actor), "consequence names the opponent " + language);
        Check(!story.Text.Contains("rising:") && !take.TooltipText.Contains("rising:") &&
            !take.AccessibilityName.Contains("rising:"), "no internal identifiers " + language);
        Check(string.Concat(story.Text.Where(char.IsDigit)).Contains("2755490"), "historical population retained");
        await Capture("restored-claim-" + language);
    }
}
