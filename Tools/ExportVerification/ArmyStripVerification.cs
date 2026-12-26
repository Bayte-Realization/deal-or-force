using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    private async Task VerifyArmyStrip(DealOrForceGame game)
    {
        await ConfigureVerificationWindow();
        var world = game.VerificationWorld;
        world.ConfigureSinglePlayer(world.NationByTag("SRB").Id);
        game.VerificationPause();
        var player = world.Player;
        var units = world.Armies.Where(a => a.NationId == player.Id).ToArray();
        var group = world.ArmyGroups.FirstOrDefault(g => g.NationId == player.Id &&
            units.Any(a => a.ArmyGroupId == g.Id));
        Check(units.Length > 0 && group != null, "army strip uses a real player headquarters");
        if (group == null) return;
        var originalLanguage = Loc.Language;
        var commander = group.Commander;

        static string[] Captions(Control card) =>
            card.FindChildren("*", "Label", true, false).OfType<Label>().Select(l => l.Text).ToArray();

        try
        {
            var before = CampaignFingerprint.Of(world);
            Loc.Language = "english";
            var card = game.VerificationArmyStripCard(group.Id);
            Check(card is not null && card.IsVisibleInTree(), "player headquarters is visible");
            if (card is null) return;
            var expected = ArmyGroupNames.Display(group);
            Check(Captions(card).Contains(expected), "English opening group name is visible");
            var warm = game.VerificationArmyStripCard(group.Id);
            Check(ReferenceEquals(card, warm), "unchanged roster keeps the same controls");

            Loc.Language = "russian";
            card = game.VerificationArmyStripCard(group.Id);
            await Wait(.35);
            var russian = ArmyGroupNames.Display(group);
            Check(russian != expected && Captions(card).Contains(russian) &&
                !Captions(card).Any(t => t.StartsWith("Idle", StringComparison.Ordinal)),
                "same-size roster localises its heading and activity on a language switch");
            Check(CampaignFingerprint.Of(world) == before, "redrawing the army strip does not advance the world");
            await Capture("army-strip-russian");

            group.Commander = "QA Commander";
            var renamed = game.VerificationArmyStripCard(group.Id);
            Check(renamed != null && !ReferenceEquals(renamed, card) &&
                  Captions(renamed).Any(t => t.Contains(group.Commander, StringComparison.Ordinal)),
                "replacing a commander refreshes the card with the same roster");
            group.Commander = commander;

            game.Call("OpenScreen", "Military");
            await Wait(.3);
            var page = game.VerificationDossierLayout;
            var text = Captions(page.Item1);
            Check(page.Item1.IsVisibleInTree() && text.Contains(Loc.Get("Organisation")) &&
                  text.Contains(Loc.Get("Supply")), "the military page still presents readiness");
            await Capture("army-strip-military");
            game.Call("CloseSidePanel");
            Check(CampaignFingerprint.Of(world) == before, "opening the military page cannot submit an order");
        }
        finally
        {
            group.Commander = commander;
            Loc.Language = originalLanguage;
        }
    }
}

public partial class DealOrForceGame
{
    internal Control VerificationArmyStripCard(int id)
    {
        RefreshArmyBar();
        foreach (var row in _shownArmyCards)
            if (row.Summary.Id == id) return row.Card;
        return null;
    }
}
