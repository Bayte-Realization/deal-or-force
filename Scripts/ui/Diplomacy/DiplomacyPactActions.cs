// SPDX-License-Identifier: GPL-3.0-only
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

// A press belongs to the displayed action and its offer or treaty generation.
internal enum PactAction { Propose, Accept, Break, Guarantee, Grant, Withdraw }
internal readonly record struct PactIntent(int Issuer, int Target, PactAction Action, int Day);

public partial class DealOrForceGame
{
    private PactIntent _wideAlliance, _wideGuarantee, _countryAlliance, _countryGuarantee;

    private (PactIntent, PactIntent) BindPacts(Button alliance, Button guarantee, Nation target, DiplomaticRelation relation)
    {
        var player = _campaign.Player;
        return (PaintAlliance(alliance, player, target, relation), PaintGuarantee(guarantee, player, target, relation));
    }

    internal static PactIntent AllianceIntent(Campaign c, Nation player, Nation target, DiplomaticRelation rel)
    {
        if (rel.Stance == DiplomaticStance.Allied)
            return new(player.Id, target.Id, PactAction.Break, rel.AllianceSinceDay);
        return AllianceSystem.HasOffer(c, rel, target.Id)
            ? new(player.Id, target.Id, PactAction.Accept, rel.AllianceOfferedDay)
            : new(player.Id, target.Id, PactAction.Propose, -1);
    }

    internal static PactIntent GuaranteeIntent(Campaign c, Nation player, Nation target, DiplomaticRelation rel)
    {
        if (rel.GuaranteedBy(player.Id)) return new(player.Id, target.Id, PactAction.Withdraw, -1);
        return rel.GuaranteeRequestedBy == target.Id && Guarantee.Pending(c, rel)
            ? new(player.Id, target.Id, PactAction.Grant, rel.GuaranteeRequestedDay)
            : new(player.Id, target.Id, PactAction.Guarantee, -1);
    }

    private static string AllianceCaption(PactAction action) => action switch
    {
        PactAction.Break => "Break alliance",
        PactAction.Accept => "Accept alliance",
        _ => "Propose alliance"
    };

    private string AllianceHint(Nation target, PactAction action) => action switch
    {
        PactAction.Break => Ui.Tip(Tr("Walk out. They remember it, and so does everybody watching.")),
        PactAction.Accept => Ui.Tip(Tr("They asked. Accepting binds you to their wars and them to yours.")),
        _ => AllianceProposalTooltip(target)
    };

    private PactIntent PaintAlliance(Button button, Nation player, Nation target, DiplomaticRelation rel)
    {
        var intent = AllianceIntent(_campaign, player, target, rel);
        var proposing = intent.Action == PactAction.Propose;
        button.Text = Tr(AllianceCaption(intent.Action));
        button.Disabled = proposing && !AllianceSystem.CanPropose(_campaign, player, target, out _, preview: true);
        button.TooltipText = AllianceHint(target, intent.Action);
        return intent;
    }

    private static (string, string) GuaranteeCopy(PactAction action) => action switch
    {
        PactAction.Withdraw => ("Withdraw guarantee", "Take back the promise. They will notice."),
        PactAction.Grant => ("Grant guarantee", "They have asked you to stand behind them. Answering here is a yes."),
        _ => ("Guarantee", "Promise to fight for them if they are attacked. It costs nothing until it costs everything.")
    };

    private PactIntent PaintGuarantee(Button button, Nation player, Nation target, DiplomaticRelation rel)
    {
        var intent = GuaranteeIntent(_campaign, player, target, rel);
        var (caption, hint) = GuaranteeCopy(intent.Action);
        button.Text = Tr(caption);
        button.Disabled = rel.Stance == DiplomaticStance.AtWar;
        button.TooltipText = Ui.Tip(Tr(hint));
        return intent;
    }

    private void ApplyPact(PactIntent intent, Nation target, Label feedback)
    {
        var message = ActOnPact(intent, target);
        if (IsInstanceValid(feedback) && message.Length > 0) feedback.Text = message;
    }

    private string ActOnPact(PactIntent intent, Nation target)
    {
        if (!ObserverUiRules.CanIssuePlayerOrders(_campaign, _observerMode)) return Tr("obs.ui.action.readonly");
        if (_campaign.Player?.Id != intent.Issuer || target?.Id != intent.Target) return Tr("regional.case.stale");
        if (intent.Action == PactAction.Propose)
        {
            OpenAllianceProposalReview(target);
            return "";
        }
        var result = CommitImmediateCampaignWrite(c => ExecutePact(c, intent), refreshHud: false);
        return Loc.Format(result, target.DisplayName);
    }

    private static bool MayApplyPact(Campaign c, PactIntent intent) => !c.ObserverMode && c.Player?.Id == intent.Issuer;

    private string ExecutePact(Campaign c, PactIntent intent)
    {
        c.FinishStep();
        var player = c.Player;
        var target = c.NationById(intent.Target);
        if (!MayApplyPact(c, intent) || target is null) return "regional.case.stale";
        if (LatestIntent(c, player, target, intent.Action) != intent) return "regional.case.stale";
        c.Commands.Enqueue(PactOrder(intent));
        c.Commands.ApplyAll(c);
        if (IsNetworkClient) return "Answer sent to the host. Awaiting confirmation.";
        return PactReceipt(intent.Action, CampaignDiplomacy.ReadOrNeutral(c, player.Id, target.Id), player.Id);
    }

    private static PactIntent LatestIntent(Campaign c, Nation player, Nation target, PactAction action)
    {
        var relation = CampaignDiplomacy.ReadOrNeutral(c, player.Id, target.Id);
        if (action is PactAction.Accept or PactAction.Break)
            return AllianceIntent(c, player, target, relation);
        return GuaranteeIntent(c, player, target, relation);
    }

    private static ICampaignCommand PactOrder(PactIntent intent) => intent.Action switch
    {
        PactAction.Break => new BreakAllianceCommand { IssuerId = intent.Issuer, TargetId = intent.Target },
        PactAction.Accept => new AnswerAllianceCommand { IssuerId = intent.Issuer, TargetId = intent.Target, OfferedDay = intent.Day, Accept = true },
        PactAction.Propose => throw new System.InvalidOperationException("Proposals require a separate review."),
        _ => new GuaranteeCommand { IssuerId = intent.Issuer, TargetId = intent.Target, Guarantee = intent.Action != PactAction.Withdraw }
    };

    private static string PactReceipt(PactAction action, DiplomaticRelation rel, int issuer) => action switch
    {
        PactAction.Break when rel.Stance != DiplomaticStance.Allied => "Left the alliance with {0}.",
        PactAction.Accept when rel.Stance == DiplomaticStance.Allied => "Allied with {0}.",
        PactAction.Withdraw when !rel.GuaranteedBy(issuer) => "You no longer guarantee {0}.",
        PactAction.Guarantee or PactAction.Grant when rel.GuaranteedBy(issuer) => "You guarantee {0}.",
        _ => "regional.case.stale"
    };
}
