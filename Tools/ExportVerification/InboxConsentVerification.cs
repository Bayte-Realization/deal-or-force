// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    private async Task VerifyInboxConsent(DealOrForceGame game)
    {
        if (!System.IO.Path.IsPathFullyQualified(OS.GetEnvironment("DOF_VERIFICATION_DOCUMENTS")) ||
            DisplayServer.GetName() == "headless")
            throw new InvalidOperationException("The inbox probe needs a fresh isolated rendered 2024 campaign.");
        await ConfigureVerificationWindow();
        game.VerificationPause();
        game.VerificationOrderObserver(false);
        CloseTourScreens(game);
        game.ApplySettingChoice("ui_shell", "new");
        await Wait(.4);
        await VerifySignatureAfterDay(game);
        using var guard = new InboxSubmissionGuard(game.VerificationWorld);
        await VerifyRevisedOffer(game);
        await VerifyRequestConsent(game);
        await VerifyGrantConsent(game, guard);
        await VerifyShipmentConsent(game);
        await VerifyDemandConsent(game);
        await VerifySeatConsent(game);
        Check(guard.Blocked.Count == 0, $"no unexpected or repeated orders, blocked={guard.Blocked.Count}");
        GD.Print("INBOX_CONSENT complete");
    }

    private sealed class InboxSubmissionGuard : IDisposable
    {
        private readonly CampaignCommandQueue _queue;
        internal readonly List<ICampaignCommand> Blocked = new();
        internal Func<ICampaignCommand, bool> Permit;
        internal ICampaignCommand Forwarded;

        internal InboxSubmissionGuard(Campaign world)
        {
            _queue = world.Commands;
            if (_queue.SubmitInterceptor != null)
                throw new InvalidOperationException("Use an isolated campaign with no active transport.");
            _queue.SubmitInterceptor = Intercept;
        }

        private bool Intercept(ICampaignCommand command)
        {
            if (Permit?.Invoke(command) == true)
            {
                Permit = null;
                Forwarded = command;
                return false;
            }
            GD.Print($"INBOX_CONSENT blocked={command.GetType().Name}");
            Blocked.Add(command);
            return true;
        }

        public void Dispose()
        {
            if (_queue.SubmitInterceptor == Intercept) _queue.SubmitInterceptor = null;
        }
    }

    private static Button InboxTarget(DealOrForceGame game, string id) =>
        game.FindChildren(id, "Button", true, false).OfType<Button>().Single(b => b.IsVisibleInTree());

    private async Task PressInbox(DealOrForceGame game, string id)
    {
        var touch = Platform.PlatformProfile.Current?.IsTouchPrimary == true;
        await PressRosterTarget(InboxTarget(game, id), id, touch);
        await Wait(.2);
        Check(game.VerificationMailTreeLive(), "mail controls stay attached after " + id);
    }

    private async Task UpdateInbox(DealOrForceGame game, Action<Campaign> edit, bool force = false)
    {
        game.CommitImmediateCampaignWrite(edit, refreshHud: false);
        game.VerificationInboxRepaint(force);
        await Wait(.25);
    }

    private static DealOffer FileInboxOffer(Campaign world, string from, bool credit)
    {
        var sender = world.NationByTag(from);
        sender.Treasury = 100;
        var offer = new DealOffer
        {
            Id = world.NextDealOfferId++, FromId = sender.Id, ToId = world.Player.Id,
            CreatedDay = world.ElapsedDays, ExpiresDay = world.ElapsedDays + 21,
            State = DealOfferState.Pending, From = new Ultimatum.Side { Cash = credit ? 40 : 2, SovereignCredit = credit }
        };
        world.DealOffers.Add(offer);
        world.DealInboxRevision++;
        return offer;
    }

    private static bool SignatureShown(DealOrForceGame game) =>
        InboxTarget(game, "AcceptDiplomaticOffer").Text == Loc.Get("CONFIRM SIGNATURE");

    private void OpenInboxDuringWrite(DealOrForceGame game, Campaign world, int offerId)
    {
        DuringFrameWrite(world, () =>
        {
            game.OpenDealInbox();
            Check(DispatchShown(game, "CloseDiplomaticInbox") &&
                !DispatchShown(game, "DiplomaticOffer_" + offerId),
                "inbox opens while busy without reading the unfinished offers");
        });
    }

    private async Task VerifySignatureAfterDay(DealOrForceGame game)
    {
        var world = game.VerificationWorld;
        var actor = world.NationByTag("POL");
        var sender = world.NationByTag("DEU");
        DealOffer paper = null;
        game.CommitImmediateCampaignWrite(c =>
        {
            c.FinishStep();
            c.ConfigureSinglePlayer(actor.Id);
            c.IsPaused = true;
            actor.Treasury = 100;
            paper = FileInboxOffer(c, sender.Tag, false);
            game.InvalidateInboxCountCache();
        }, refreshHud: false);
        OpenInboxDuringWrite(game, world, paper.Id);
        await Wait(.4);
        await PressInbox(game, "DiplomaticOffer_" + paper.Id);
        await PressInbox(game, "AcceptDiplomaticOffer");
        Check(SignatureShown(game) && paper.Pending, "first press reviews a pending offer");
        var day = world.ElapsedDays;
        await UpdateInbox(game, c =>
        {
            try { c.IsPaused = false; c.TickDay(); c.FinishStep(); }
            finally { c.IsPaused = true; }
            sender.Treasury = 120;
            actor.Treasury = 110;
            c.MarkMapChanged();
        });
        Check(world.ElapsedDays > day && paper.Pending, $"one genuine day crossed, before={day} after={world.ElapsedDays}");
        Check(SignatureShown(game), "the same affordable two-unit offer survives a day, revised map and both balances");
        using var orders = new InboxSubmissionGuard(world);
        orders.Permit = command => command is RespondDealCommand { Reply: DealReply.Accept } reply &&
            reply.IssuerId == actor.Id && reply.OfferId == paper.Id;
        await PressInbox(game, "AcceptDiplomaticOffer");
        Check(orders.Forwarded != null && orders.Blocked.Count == 0, "one answer to the exact offer");
        Check(paper.State == DealOfferState.Accepted && actor.Treasury == 112 && sender.Treasury == 118,
            "the second press settles exactly two once");
    }

    private async Task VerifyRevisedOffer(DealOrForceGame game)
    {
        DealOffer paper = null;
        await UpdateInbox(game, c =>
        {
            c.Player.PublicDebt = 500;
            paper = FileInboxOffer(c, "FRA", true);
        });
        await PressInbox(game, "DiplomaticOffer_" + paper.Id);
        await PressInbox(game, "AcceptDiplomaticOffer");
        Check(SignatureShown(game), "mixed credit starts armed after one review");
        await UpdateInbox(game, c => c.NationById(paper.FromId).Treasury += 4);
        Check(!SignatureShown(game), "different post-payment credit cancels confirmation");
        await PressInbox(game, "AcceptDiplomaticOffer");
        await ChangeHeldOffer(game, () => paper.From.Cash = MathF.BitIncrement(paper.From.Cash));
        Check(!SignatureShown(game) && paper.Pending, "a sub-display edit before release cannot sign or auto-arm the replacement");
        await PressInbox(game, "AcceptDiplomaticOffer");
        await UpdateInbox(game, c =>
        {
            int index = c.DealOffers.IndexOf(paper);
            paper = DealNegotiations.Copy(paper);
            c.DealOffers[index] = paper;
        }, force: true);
        Check(!SignatureShown(game), "a replacement object with the same ID requires review");
        await PressInbox(game, "AcceptDiplomaticOffer");
        await UpdateInbox(game, c => paper.ExpiresDay = c.ElapsedDays, force: true);
        var button = game.FindChild("AcceptDiplomaticOffer", true, false) as Button;
        Check(button == null || !button.IsVisibleInTree() || button.Disabled, "today's expiry is exclusive");
    }

    // Change the underlying paper without invalidating the old visual key.
    // The release must be validated against what the original button displayed.
    private async Task ChangeHeldOffer(DealOrForceGame game, Action edit)
    {
        var button = InboxTarget(game, "AcceptDiplomaticOffer");
        var root = GetTree().Root;
        var point = button.GetGlobalTransformWithCanvas() * (button.Size * .5f);
        root.PushInput(new InputEventMouseMotion { Position = point }, true);
        if (root.GuiGetHoveredControl() != button) throw new InvalidOperationException("Blocked mission paper.");
        var windowPoint = root.GetFinalTransform() * point;
        int downs = 0;
        button.ButtonDown += () => downs++;
        try
        {
            InboxEdge(windowPoint, true);
            if (downs != 1) throw new InvalidOperationException("One real button down is required before editing terms.");
            game.CommitImmediateCampaignWrite(_ => edit(), refreshHud: false);
        }
        finally { InboxEdge(windowPoint, false); }
        await Wait(.25);
    }

    private static void InboxEdge(Vector2 point, bool down)
    {
        InputEvent input = Platform.PlatformProfile.Current?.IsTouchPrimary == true
            ? new InputEventScreenTouch { Index = 0, Position = point, Pressed = down }
            : new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = down,
                Position = point, GlobalPosition = point, ButtonMask = down ? MouseButtonMask.Left : 0 };
        Input.ParseInputEvent(input);
        Input.FlushBufferedEvents();
    }
}

public partial class DealOrForceGame
{
    internal void VerificationInboxRepaint(bool force)
    {
        InvalidateInboxCountCache();
        NavigateWorkspace(_dealComposer, () => RefreshDealInbox(force));
    }
}
