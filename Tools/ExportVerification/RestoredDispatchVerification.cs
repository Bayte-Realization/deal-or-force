// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // Use a real archived public resolution, never synthesize an outcome for the saved world.
    private async Task VerifyStoredDispatch(DealOrForceGame game, Campaign world)
    {
        if (!HasIsolatedDocuments) throw new InvalidOperationException("The dispatch probe needs a private copy.");
        using var shell = new UiShellScope(SettingsCatalog.Chosen("ui_shell"));
        game.ApplySettingChoice("ui_shell", "new");
        game.VerificationDispatchFold(false);
        var original = Loc.Language;
        try
        {
            Loc.Language = "english";
            // Let the shell bind the restored reader before we replay a historical card.
            game.Call("RefreshLocalisedText");
            await Wait(.6);
            var row = NewsFeed.Lines(world).FirstOrDefault(n => n.Kind.StartsWith("world_situation_resolved_", StringComparison.Ordinal));
            Check(row != null, "restored a public situation resolution");
            if (row == null) return;
            var count = world.Chronicle.Entries.Count;
            var stamp = CampaignFingerprint.Of(world);
            var card = game.VerificationDispatchClipping(row);
            await Wait(.4);
            await CheckClippingLanguages(game, row, card);
            Check(world.IsPaused && count == world.Chronicle.Entries.Count && stamp == CampaignFingerprint.Of(world),
                "reading the old dispatch leaves the campaign unchanged");
            game.VerificationDismissClipping(card);
        }
        finally { Loc.Language = original; }
    }

    private async Task CheckClippingLanguages(DealOrForceGame game, NewsFeed.Line row, PanelContainer card)
    {
        var previous = "";
        foreach (var language in new[] { "english", "russian", "english" })
        {
            Loc.Language = language;
            game.Call("RefreshLocalisedText");
            await Wait(.4);
            Check(await CountryLabelsReady(game), "country labels ready for stored dispatch " + language);
            var errors = game.VerificationGlobe.VerificationCaptionErrors(game.VerificationWorld, checkRendered: true);
            Check(errors.Length == 0, "country labels follow the paused dispatch " + language);
            var text = DispatchText.Present(game.VerificationWorld, row);
            Check(ReadableDispatch(text) && text != previous, "readable stored dispatch " + language);
            GD.Print($"DISPATCH_CARD lang={language} visible={card.Visible} onScreen={card.IsVisibleInTree()} content={card.AccessibilityName.Contains(text)}");
            Check(card.IsVisibleInTree() && card.AccessibilityName.Contains(text), "paused clipping follows language " + language);
            if (previous.Length == 0 || language != "english") await Capture("dispatch-save-" + language);
            previous = text;
        }
    }

    private static bool ReadableDispatch(string text) => !string.IsNullOrEmpty(text) &&
        !text.Contains("chronicle.") && !text.Contains("world_situation.") && !text.Contains('{');
}
