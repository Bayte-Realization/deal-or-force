// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace DealOrForce.Simulation;

/// <summary>Validate the actual envelope at execution, including the host of a network game.
/// A renewed request by the same sender must never inherit an earlier signature.</summary>
internal sealed class ReplyToLetterCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public PlayerLetter Letter { get; init; }
    public bool Accept { get; init; }
    public ulong? ReviewedCall { get; init; }
    [JsonIgnore] public string Outcome { get; private set; } = "mail.changed";

    public void Apply(Campaign c)
    {
        Outcome = "mail.changed";
        if (!MechanicFeatures.Allows(c, this)) return;
        var pending = new List<PlayerLetter>();
        PlayerCorrespondence.Read(c, IssuerId, pending);
        if (!pending.Contains(Letter) || Response(c) is not { } command) return;
        if (command is OrganizationCommand org && InternationalOrganizations.Refusal(c, org) is { Length: > 0 } refusal)
        {
            Outcome = refusal;
            return;
        }
        command.Apply(c);
        PlayerCorrespondence.Read(c, IssuerId, pending);
        Outcome = Receipt(command, !pending.Contains(Letter));
    }

    private string Receipt(ICampaignCommand command, bool applied)
    {
        var reason = Reason(command);
        if (!string.IsNullOrEmpty(reason)) return reason;
        if (!applied) return "mail.changed";
        if (Letter.Kind == LetterKind.LeaseNotice)
            return Accept ? "lease.mail.returned" : "lease.mail.stayed";
        return Accept ? "mail.accepted" : "mail.declined";
    }

    private ICampaignCommand Response(Campaign c) => Letter.Kind switch
    {
        LetterKind.Agreement => new AnswerAgreementCommand { IssuerId = IssuerId, TargetId = Letter.From, Accept = Accept },
        LetterKind.Guarantee => new AnswerGuaranteeRequestCommand { IssuerId = IssuerId,
            TargetId = Letter.From, RequestedDay = Letter.Issued, Accept = Accept },
        LetterKind.Alliance => new AnswerAllianceCommand { IssuerId = IssuerId,
            TargetId = Letter.From, OfferedDay = Letter.Issued, Accept = Accept },
        LetterKind.Rival => new AnswerAllyRivalCommand { IssuerId = IssuerId, TargetId = Letter.From, Accept = Accept },
        LetterKind.DiplomaticAct => new DiplomaticActCommand { IssuerId = IssuerId, TargetId = Letter.From,
            Step = Accept ? DiplomaticActStep.Accept : DiplomaticActStep.Decline },
        LetterKind.Access => new MilitaryAccessCommand { IssuerId = IssuerId, TargetId = Letter.From,
            Action = Accept ? MilitaryAccessAction.Grant : MilitaryAccessAction.Decline },
        LetterKind.Lease or LetterKind.LeaseNotice or LetterKind.TroopEntry => LandReply(c),
        LetterKind.Invitation or LetterKind.Vote => OrganizationReply(IssuerId, Letter, Accept),
        LetterKind.Intervention when ReviewedCall.HasValue => new RespondWarInterventionCommand
        {
            IssuerId = IssuerId, RequestId = Letter.Id, ReviewedCall = ReviewedCall,
            Reply = Accept ? WarInterventionReply.Accept : WarInterventionReply.Decline
        },
        _ => null
    };

    private LandArrangementCommand LandReply(Campaign c) => Letter.Kind switch
    {
        LetterKind.Lease => new() { IssuerId = IssuerId, OfferId = Letter.Id, Action = Accept ? "accept_offer" : "refuse_offer" },
        LetterKind.LeaseNotice => LeaseNotices.Reply(c, IssuerId, Letter, Accept),
        LetterKind.TroopEntry => new() { IssuerId = IssuerId, EntryLetter = Letter, Action = Accept ? "permit_entry" : "deny_entry" },
        _ => null
    };

    internal static OrganizationCommand OrganizationReply(int seat, PlayerLetter item, bool yes) =>
        new() { IssuerId = seat, OrganizationId = item.Id, MotionId = item.Issued, Yes = yes,
            Action = item.Kind == LetterKind.Vote ? "vote" : yes ? "join" : "decline" };

    private static string Reason(ICampaignCommand command) => command switch
    {
        AnswerAgreementCommand a => a.Reason,
        AnswerAllyRivalCommand a => a.Result,
        DiplomaticActCommand a => a.Result,
        MilitaryAccessCommand a => a.Result,
        LandArrangementCommand a => a.Result,
        OrganizationCommand { Changed: true } => "Organization decision recorded.",
        RespondWarInterventionCommand a => a.Outcome.Reason,
        _ => ""
    };
}
