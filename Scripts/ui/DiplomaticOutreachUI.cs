using DealOrForce.Simulation;
using DealOrForce.Simulation.Shell;
using Godot;

namespace DealOrForce;

// Send the order that was shown. If a mission ended while the finger was
// down the command's normal checks refuse the recall instead of charging anew.
internal readonly record struct MissionChoice(int IssuerId, int TargetId, bool Send);

public partial class DealOrForceGame
{
    private MissionChoice _diplomacyMission, _countryMission;

    private Label _wideOutreachReason, _countryOutreachReason;

    internal static Label OutreachReason(VBoxContainer rows, string reason = "")
    {
        var note = WrappedUltimatumText("", 12);
        note.Text = reason;
        note.Name = "DiplomaticMissionReason";
        note.MouseFilter = Control.MouseFilterEnum.Ignore;
        note.LabelSettings.FontColor = Ui.Colour("state.warning");
        note.Visible = reason.Length > 0;
        rows.AddChild(note);
        return note;
    }

    private MissionChoice RefreshOutreachButton(Button button, Nation target, Label reason)
    {
        if (button is null || target is null) return default;
        var issuer = _campaign.Player.Id;
        var active = DiplomaticOutreach.Of(CampaignDiplomacy.Peek(_campaign,issuer,target.Id),issuer) is not null;
        var refusal = DiplomaticOutreach.Refusal(_campaign,issuer,target.Id,!active);
        button.Text = Tr(active ? "Recall diplomatic mission" : "Improve relations");
        button.Disabled = refusal.Length != 0;
        reason.Text = refusal;
        reason.Visible = button.Disabled;
        button.TooltipText = Ui.Tip(DiplomaticOutreach.Description(_campaign,issuer,target.Id) +
            (refusal.Length == 0 ? "" : "\n\n"+refusal));
        return new(issuer, target.Id, !active);
    }

    private string SendOrRecallDiplomaticMission(MissionChoice choice)
    {
        if (_campaign?.Player?.Id != choice.IssuerId || ObserverUiRules.IsObserving(_campaign, _observerMode))
            return Tr("obs.ui.action.readonly");
        var command = new ImproveRelationsCommand { IssuerId = choice.IssuerId, TargetId = choice.TargetId, Active = choice.Send };
        CommitImmediateCampaignCommand(command);
        return command.Changed ? Tr(command.Active ? "Diplomatic mission dispatched. Goodwill grows gradually, not immediately."
            : "Diplomatic mission recalled. No further weekly payments.") : command.Refusal;
    }

    private bool AddDiplomaticWatch(Nation player)
    {
        var rows = DiplomaticWatch.Rows(_campaign, player, out var credit);
        if (rows.Count == 0 && credit == null) return false;
        if (rows.Count > 0) AddOutlinerHeader("DIPLOMACY");
        foreach (var row in rows)
        {
            var button = AddOutlinerButton("", () =>
            {
                if (_campaign.NationById(row.TargetId) is { } partner) OpenDiplomacyScreenFor(partner);
            }, row.Hint);
            WatchLine.Fill(button, row, true, PresentationFonts.For("shell.sans"));
        }
        if (credit == null) return true;
        AddOutlinerHeader("credit.outliner");
        foreach (var row in credit)
        {
            var button = AddOutlinerButton("", () =>
            {
                if (row.RouteKind == "ContractFund") OpenLoanFund(row.TargetId);
                else OpenLoanAccount(row.TargetId);
            }, row.Hint);
            WatchLine.Fill(button, row, true, PresentationFonts.For("shell.sans"));
        }
        return true;
    }
}
