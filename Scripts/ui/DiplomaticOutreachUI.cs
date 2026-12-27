using DealOrForce.Simulation;
using DealOrForce.Simulation.Shell;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private void RefreshOutreachButton(Button button, Nation target)
    {
        if (button is null || target is null) return;
        var issuer = _campaign.Player.Id;
        var active = DiplomaticOutreach.Of(CampaignDiplomacy.Peek(_campaign,issuer,target.Id),issuer) is not null;
        var refusal = DiplomaticOutreach.Refusal(_campaign,issuer,target.Id,!active);
        button.Text = Tr(active ? "Recall diplomatic mission" : "Improve relations");
        button.Disabled = refusal.Length != 0;
        button.TooltipText = Ui.Tip(DiplomaticOutreach.Description(_campaign,issuer,target.Id) +
            (refusal.Length == 0 ? "" : "\n\n"+refusal));
    }

    private string SendOrRecallDiplomaticMission(Nation target)
    {
        var issuer = _campaign.Player.Id;
        var command = new ImproveRelationsCommand { IssuerId = issuer, TargetId = target.Id,
            Active = DiplomaticOutreach.Of(CampaignDiplomacy.Peek(_campaign,issuer,target.Id),issuer) is null };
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
