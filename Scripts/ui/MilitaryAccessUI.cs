using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private sealed record AccessControls(VBoxContainer Box, Button Ask, Button Grant, Label Status, Func<Nation> Target);
    private readonly List<AccessControls> _militaryAccessControls = new();

    private void AddMilitaryAccessControls(VBoxContainer parent, Func<Nation> target, string prefix)
    {
        var box = new VBoxContainer { Name = prefix + "MilitaryPassage" };
        parent.AddChild(box);
        var ask = ActionButton("Request military access", () =>
        {
            var nation = target();
            var player = _campaign?.Player;
            if (player is null || nation is null) return;
            SendMilitaryAccess(nation, MilitaryAccess.Granted(_campaign, player.Id, nation.Id)
                ? MilitaryAccessAction.Renounce : MilitaryAccessAction.Request);
        }, 0, IsTouchPrimaryUi ? DealAnswerTouch : 32);
        ask.Name = prefix + "RequestMilitaryAccess"; box.AddChild(ask);
        var grant = ActionButton("Grant military access", () =>
        {
            var nation = target();
            var player = _campaign?.Player;
            if (player is null || nation is null) return;
            SendMilitaryAccess(nation, MilitaryAccess.Granted(_campaign, nation.Id, player.Id)
                ? MilitaryAccessAction.Revoke : MilitaryAccessAction.Grant);
        }, 0, IsTouchPrimaryUi ? DealAnswerTouch : 32);
        grant.Name = prefix + "GrantMilitaryAccess"; box.AddChild(grant);
        var status = new Label { Name = prefix + "MilitaryAccessStatus", AutowrapMode = TextServer.AutowrapMode.WordSmart };
        status.AddThemeFontSizeOverride("font_size", Ui.Text(11)); box.AddChild(status);
        _militaryAccessControls.Add(new(box, ask, grant, status, target));
        RefreshMilitaryAccessControls();
    }

    private readonly record struct AccessButton(string Text, string Hint, bool Disabled, string Forecast = "")
    {
        public string StatusLine => Forecast.Length == 0 ? "" : "\n" + Forecast;

        public void Show(Button button)
        {
            button.Text = Text;
            button.TooltipText = Ui.Tip(Hint);
            button.Disabled = Disabled;
        }
    }

    private void RefreshMilitaryAccessControls()
    {
        _militaryAccessControls.RemoveAll(row => !IsInstanceValid(row.Box));
        var player = _campaign?.Player;
        bool enabled = MilitaryAccess.OrdersEnabled(_campaign);
        // Several panels may show one target. Share only this refresh, since
        // a paused campaign can still receive a new command.
        Nation previous = null;
        AccessButton ask = default, grant = default;
        string status = "";
        foreach (var row in _militaryAccessControls)
        {
            var target = row.Target();
            row.Box.Visible = !_observerMode && player is { IsHuman: true } && target is not null && target != player;
            if (!row.Box.Visible) continue;
            if (previous != target)
            {
                previous = target;
                ask = RequestButton(player, target, enabled);
                grant = GrantButton(player, target, enabled);
                status = Loc.Format("Your access: {0} · Their access: {1}",
                    PassageStatus(player, target), PassageStatus(target, player)) + ask.StatusLine + grant.StatusLine;
            }
            ask.Show(row.Ask);
            grant.Show(row.Grant);
            row.Status.Text = status;
        }
    }

    private string PassageStatus(Nation guest, Nation host) =>
        Tr(MilitaryAccess.CanEnter(_campaign, guest.Id, (ushort)host.MapIndex) ? "Passage allowed" : "Passage unavailable");

    private AccessButton RequestButton(Nation player, Nation target, bool enabled)
    {
        bool ours = MilitaryAccess.Granted(_campaign, player.Id, target.Id);
        var text = Tr(ours ? "Renounce military access" : "Request military access");
        if (!enabled)
        {
            var reason = Tr("access.orders.off");
            return new(text, reason, true, reason);
        }
        if (ours)
        {
            var notice = MilitaryAccess.PreviewRenunciation(_campaign, player.Id, target.Id).Describe();
            return new(text, notice, false, notice);
        }
        var refusal = MilitaryAccess.Refusal(_campaign, player, target);
        if (refusal.Length > 0) return new(text, Tr(refusal), true);
        return new(text, Tr("Military access permits transit, not occupation or an alliance. A human government must explicitly approve a request."), false);
    }

    private AccessButton GrantButton(Nation player, Nation target, bool enabled)
    {
        bool theirs = MilitaryAccess.Granted(_campaign, target.Id, player.Id);
        var text = Tr(theirs ? "Revoke military access" : "Grant military access");
        if (!enabled) return new(text, Tr("access.orders.off"), true);
        if (theirs)
        {
            // A host sees the right it withdraws, never a count of the other country's forces.
            var notice = Tr(MilitaryAccess.KeepsPassage(_campaign, target.Id, player.Id)
                ? "access.revoke.kept" : "access.revoke.ends");
            return new(text, notice, false, notice);
        }
        bool disabled = MilitaryAccess.Hostile(_campaign, player.Id, target.Id) ||
            CannotNegotiateAccess(player) || CannotNegotiateAccess(target);
        return new(text, Tr("Let their troops cross your land. Revocation sends unauthorised visitors home safely; it does not destroy them."), disabled);
    }

    private static bool CannotNegotiateAccess(Nation nation) =>
        nation.Movement is not null || nation.Population <= 0;

    private void SendMilitaryAccess(Nation target, MilitaryAccessAction action)
    {
        if (_campaign?.Player is null || target is null || _observerMode) return;
        var command = new MilitaryAccessCommand { IssuerId = _campaign.Player.Id, TargetId = target.Id, Action = action };
        CommitImmediateCampaignCommand(command, refreshHud: false);
        var feedback = Tr(command.Result);
        if (IsInstanceValid(_diplomacyFeedback)) _diplomacyFeedback.Text = feedback;
        if (IsInstanceValid(_countryActionFeedback)) _countryActionFeedback.Text = feedback;
        if (IsInstanceValid(_mapDiplomacyFeedback)) _mapDiplomacyFeedback.Text = feedback;
        RefreshMilitaryAccessControls(); RefreshDiplomaticActionViews();
    }

    private void ShowAccessRequest(PlayerLetter item, Nation guest)
    {
        RequestLine(Loc.Format("{0} requests military access.", guest.DisplayName));
        RequestLine(Tr("mail.access.terms"));
        RequestChoices(item, Tr("Grant military access"), Tr("Decline"));
    }
}
