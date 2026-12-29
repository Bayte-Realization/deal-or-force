// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // PrivateLateCopy has already confined the input and autosaves to the
    // verification process's temporary profile. Never press through a network seat.
    private async Task VerifyRunningDiplomacy(DealOrForceGame game, Campaign world)
    {
        if (world.Player is not { } player || world.ObserverMode)
            throw new InvalidOperationException("Use a rendered local campaign with a player.");
        if (world.Commands.SubmitInterceptor != null || DisplayServer.GetName() == "headless")
            throw new InvalidOperationException("Live gestures require a local rendered game.");
        var start = world.ElapsedHours;
        var (partner, sender) = FindEligiblePartners(world, player);
        game.ApplySettingChoice("ui_shell", "new");
        await Wait(.4);
        game.GetViewport().NotifyMouseExited();
        game.GetViewport().NotifyMouseEntered();
        game.VerificationOpenDiplomacy(partner.Tag);
        await Wait(.4);
        game.VerificationLateSpeed(8);
        try
        {
            // Spend the player's actual opening credit before the first weekly
            // payroll. A later shortage is a legitimate refusal, not lost input.
            await ClickRunningMission(game, world, player, partner);
            await ClickRunningCountries(game);
            await ClickRunningOffer(game, world, sender);
            await ClickRunningInbox(game, world, player, sender);
            Check(world.ElapsedHours > start && !world.IsPaused, "live diplomacy advances the campaign at top speed");
            GD.Print($"LIVE_CLOCK complete from={start} to={world.ElapsedHours} player={player.Id}");
        }
        finally
        {
            game.VerificationPause();
            game.VerificationCloseDealInbox();
        }
    }

    private static (Nation Mission, Nation Gift) FindEligiblePartners(Campaign world, Nation player)
    {
        var partner = world.Nations.First(n => n.Id != player.Id &&
            DiplomaticOutreach.Refusal(world, player.Id, n.Id).Length == 0 &&
            Ultimatum.CanNegotiateDeal(world, player, n, out _));
        var sender = world.Nations.First(n => n.Id != player.Id && n.Id != partner.Id && n.Treasury > 1f &&
            Ultimatum.CanNegotiateDeal(world, n, player, out _));
        return (partner, sender);
    }

    // On a busy world partner selection may have yielded its read. Wait for
    // presentation, without issuing any navigation or command a second time.
    private async Task ShowRunningActions(DealOrForceGame game, Nation partner)
    {
        game.PressTestReplacePartner(partner);
        for (int i = 0; i < 36 && game.PressTestPartner != partner.Id; i++) await Wait(.05);
        if (game.PressTestPartner != partner.Id) throw new InvalidOperationException("Deferred country navigation did not finish.");
        var button = game.PressTestMissionButton();
        await Wait(.2);
        GD.Print($"LIVE_CLOCK actions target={partner.Id} visible={button.IsVisibleInTree()} enabled={!button.Disabled}");
    }

    private async Task ClickRunningCountries(DealOrForceGame game)
    {
        for (int i = 0; i < 4; i++)
        {
            game.PressTestList();
            await Wait(.25);
            var (row, _) = game.PressTestRankPair();
            var id = row.Nation.Id;
            await ClickRunning(game, row.Select, $"rank-{i}");
            Check(game.PressTestPartner == id, $"live row {i} selected displayed nation {id}");
        }
    }

    private async Task ClickRunningMission(DealOrForceGame game, Campaign world, Nation player, Nation partner)
    {
        await ShowRunningActions(game, partner);
        var button = LiveButton(game, "DiplomaticMissionOrder");
        using var submissions = new MissionSubmissions(world, partner);
        await ClickRunning(game, button, "mission");
        Check(submissions.Attempts == 1 && submissions.Forwarded is { Changed: true } &&
            game.PressTestPartner == partner.Id, $"one valid mission from {player.Id} to {partner.Id}");
    }

    private async Task ClickRunningOffer(DealOrForceGame game, Campaign world, Nation target)
    {
        await ShowRunningActions(game, target);
        await ClickRunning(game, LiveButton(game, "ProposeDealWide"), "compose");
        for (int i = 0; i < 36 && !DispatchShown(game, "SendComposedDeal"); ++i) await Wait(.05);
        if (!DispatchShown(game, "SendComposedDeal")) throw new InvalidOperationException("The deal form did not open.");
        game.PressTestGift();
        await Wait(.25);
        await ClickRunning(game, LiveButton(game, "SendComposedDeal"), "review");
        var day = world.ElapsedDays;
        await WaitForDiplomaticDay(world, day);
        await ClickRunning(game, LiveButton(game, "SendComposedDeal"), "sign");
        Check(game.PressTestDelivered, "reviewed cash gift survives a new day and is sent only once");
        await ClickRunning(game, LiveButton(game, "CloseDealComposer"), "close");
    }

    private async Task ClickRunningInbox(DealOrForceGame game, Campaign world, Nation player, Nation sender)
    {
        var offer = new DealOffer
        {
            FromId = sender.Id, ToId = player.Id, State = DealOfferState.Pending,
            From = new Ultimatum.Side { Cash = .01f }
        };
        game.CommitImmediateCampaignWrite(c =>
        {
            offer.Id = c.NextDealOfferId++;
            offer.CreatedDay = c.ElapsedDays;
            offer.ExpiresDay = c.ElapsedDays + 90;
            c.DealOffers.Add(offer);
            c.DealInboxRevision++;
        });
        game.InvalidateInboxCountCache();
        await Wait(.25);
        await ClickRunning(game, LiveButton(game, "DiplomacyInbox"), "open-inbox");
        await ClickRunning(game, LiveButton(game, "DiplomaticOffer_" + offer.Id), "select-letter");
        await ClickRunning(game, LiveButton(game, "AcceptDiplomaticOffer"), "review-letter");
        Check(offer.Pending, "reviewing the live offer leaves it unanswered");
        await WaitForDiplomaticDay(world, world.ElapsedDays);
        await ClickRunning(game, LiveButton(game, "AcceptDiplomaticOffer"), "accept-letter");
        Check(offer.State == DealOfferState.Accepted, "accept the reviewed letter after the clock advances");
    }

    private async Task WaitForDiplomaticDay(Campaign world, int day)
    {
        for (int i = 0; i < 48 && world.ElapsedDays == day; ++i) await Wait(.1);
        Check(world.ElapsedDays > day, "a full date boundary fell between review and confirmation");
        await Wait(.22);
    }

    private static Button LiveButton(DealOrForceGame game, string name) =>
        game.FindChildren(name, "Button", true, false).OfType<Button>().Single(b => b.IsVisibleInTree());

    private async Task ClickRunning(DealOrForceGame game, Button button, string name)
    {
        var world = game.VerificationWorld;
        var start = world.ElapsedHours;
        var result = await HoldDiplomacyButton(game, button, name);
        GD.Print($"LIVE_CLOCK {name} from={start} to={world.ElapsedHours} paused={world.IsPaused} presses={result.Presses}");
        Check(result.Presses == 1 && result.ReadyAtRelease && !result.RemovedBeforeRelease, name + " accepts one gesture");
    }
}

public partial class DealOrForceGame
{
    internal void PressTestList()
    {
        if (SingleDiplomacyPane) SelectDiplomacyMobilePane(DiplomacyMobilePane.List);
    }

    internal void PressTestGift() => _dealGiveCash.Value = .25;
    internal bool PressTestDelivered => _dealCompleted;
}
