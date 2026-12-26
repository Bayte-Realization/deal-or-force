using System;
using System.Linq;
using Godot;
using DealOrForce.Simulation;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private void ConfirmLastDefenderWithdrawal(int[] ids, float share, Action withdraw)
    {
        if (ObserverUiRules.IsObserving(_campaign, _observerMode) || _campaign?.Player is not { IsHuman: true } player) return;
        var issuer = player.Id;
        var campaign = _campaign;
        var yieldsPosition = share >= 1f && _campaign.Battles.Any(battle => !battle.Ended &&
            // An encircled unit cannot leave. Give the usual refusal instead of
            // asking the player to confirm a surrender that cannot happen.
            battle.Defenders.Any(id => ids.Contains(id) &&
                BattleWithdrawalPreview.Read(campaign, issuer, id, share).Available) &&
            !_campaign.Armies.Any(army => army.Divisions >= .1f && army.ProvinceId == battle.ProvinceId &&
                WarCoalition.SameSide(_campaign.Wars.Find(war => war.Id == battle.WarId && !war.Ended),
                    army.NationId, battle.DefenderId) && !ids.Contains(army.Id)));
        if (!yieldsPosition) { withdraw(); return; }
        if (GetChildren().OfType<ConfirmationDialog>().Any(dialog => dialog.Visible)) return;
        var confirm = new ConfirmationDialog { Name = "ConfirmLastDefenderWithdrawal",
            Title = Tr("Withdraw the last defenders?"),
            DialogText = Tr("This leaves the province without our defenders and may give it to the enemy. Ordinary map orders are queued until combat ends; they do not retreat."),
            Exclusive = true };
        var theme = ScenarioEditorTheme.Create();
        theme.SetStylebox("panel", "AcceptDialog", ScenarioEditorTheme.Surface("shell.background", "shell.border", 16));
        confirm.Theme = theme;
        confirm.GetLabel().AutowrapMode = TextServer.AutowrapMode.WordSmart;
        confirm.GetLabel().CustomMinimumSize = new Vector2(480, 90);
        confirm.GetOkButton().Text = Tr("Retreat");
        confirm.GetCancelButton().Text = Tr("Cancel");
        AddChild(confirm);
        confirm.Confirmed += () =>
        {
            confirm.QueueFree();
            // The user may have changed seats or loaded a different campaign while a
            // dialog was open. Do not issue an order for a newly selected country's units.
            if (ReferenceEquals(_campaign, campaign) && _campaign?.Player is { IsHuman: true } current &&
                current.Id == issuer && !ObserverUiRules.IsObserving(_campaign, _observerMode)) withdraw();
        };
        confirm.Canceled += () => confirm.QueueFree();
        confirm.PopupCentered(new Vector2I(540, 190));
    }
}
