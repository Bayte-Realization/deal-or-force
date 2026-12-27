// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    internal void OpenDomesticMovement(int nationId)
    {
        var group = _campaign?.NationById(nationId);
        if (group?.Movement is not { Dissolved: false }) return;
        CloseDiplomacyScreen();
        ShowMovement(group);
        RestoreMovementViewport(nationId, fromTop: true);
    }

    /// <summary>What the player's own country can do about a movement it is looking at.</summary>
    private void BuildDealings(Nation movement)
    {
        if (ObserverUiRules.IsObserving(_campaign, _observerMode))
        {
            DescribeObservedMovement(movement);
            return;
        }
        var player = _campaign.Player;
        if (player is null || player.Movement is not null || _campaign.StatesOf(player).Length == 0)
        {
            _movementRows.AddChild(Title("Play as this movement to give it orders.", 12, Ui.Colour("text.muted")));
            return;
        }
        DescribeMovementDealings(player, movement);
        var standing = MovementDealings.StrongestLocal(_campaign, player, movement);
        if (standing.Region != null)
        {
            var following = MovementNotice("province", DomesticInfluenceView.LocalDetails(standing), "text.accent");
            following.Name = "MovementLocalFollowing";
            _movementRows.AddChild(following);
        }
        PopulateDealings(player, movement, standing);
    }

    private void DescribeObservedMovement(Nation movement)
    {
        _movementRows.AddChild(MovementHeading("obs.ui.movements.observer_heading"));
        var host = Movements.HostOf(_campaign, movement);
        _movementRows.AddChild(MovementNotice("movement_legitimacy",
            Simulation.Loc.Get("obs.ui.movements.readonly_note"), "state.info"));
        var movState = movement.Movement;
        var sponsors = movState.SponsoredBy
            .Select(p => (Sponsor: _campaign.NationById(p.Key), Amount: p.Value))
            .Where(x => x.Sponsor is not null && x.Amount > 0f)
            .OrderByDescending(x => x.Amount)
            .Select(x => $"{x.Sponsor.DisplayName} ({Fmt.Money(x.Amount)}/yr)")
            .ToArray();
        var hostLine = host is not null
            ? Simulation.Loc.Format("obs.ui.movements.host_fmt", host.DisplayName)
            : Simulation.Loc.Get("obs.ui.movements.no_host");
        _movementRows.AddChild(Title(hostLine, 12, Ui.Colour("text.body_soft")));
        if (sponsors.Length > 0)
            _movementRows.AddChild(Title(
                Simulation.Loc.Format("obs.ui.movements.sponsors_fmt", string.Join(", ", sponsors)),
                12, Ui.Colour("text.body_soft")));
    }

    private void DescribeMovementDealings(Nation player, Nation movement)
    {
        var state = movement.Movement;
        _movementRows.AddChild(MovementHeading(Simulation.Loc.Format("{0} AND IT", player.DisplayName.ToUpperInvariant())));
        var theirs = CampaignDiplomacy.Peek(_campaign, movement.Id, player.Id)?.Opinion ?? 0f;
        var where = new List<string>();
        if (state.RecognisedBy.Contains(player.Id)) where.Add(Tr("you recognise it"));
        if (state.SponsoredBy.ContainsKey(player.Id)) where.Add(Tr("you fund it"));
        if (!EstateCouncil.BeforeMassPolitics(_campaign) && state.DesignatedBy.Contains(player.Id)) where.Add(Tr("you list it as terrorist"));
        if (state.InvitedBy.Contains(player.Id)) where.Add(Tr("you have offered it a home"));
        if (Movements.HostOf(_campaign, movement) == player) where.Add(Tr("its headquarters is in your country"));
        if (MovementDealings.HoldsItsClaim(_campaign, player, movement)) where.Add(Tr("it claims your ground"));
        _movementRows.AddChild(MovementNotice("diplomacy", Simulation.Loc.Format("It thinks {0} of you{1}.",
            theirs.ToString("+0;-0;0"), where.Count == 0 ? "" : " · " + string.Join(" · ", where)), "text.body"));
    }

    private void PopulateDealings(Nation player, Nation movement, MovementDealings.DomesticFollowing standing)
    {
        var grid = new GridContainer { Columns = 2, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        grid.AddThemeConstantOverride("h_separation", 6);
        grid.AddThemeConstantOverride("v_separation", 6);
        _movementRows.AddChild(grid);
        foreach (var kind in MovementDealings.For(_campaign, player, movement))
        {
            var refusal = MovementDealings.Refusal(_campaign, player, movement, kind.Id);
            var cost = MovementDealings.Cost(_campaign, kind.Id);
            var price = kind.Id == "sponsor"
                ? Simulation.Loc.Format("{0} a year", Fmt.Money(_campaign.Defines.MovementSponsorPerYear))
                : cost > 0f ? Fmt.Money(cost) : Tr("no cost");
            bool confirm = kind.Id == "crack_down";
            var button = MovementButton(kind.Icon, Tr(kind.Name), price,
                Tr(kind.Help) + (refusal.Length > 0 ? "\n\n" + refusal : ""), refusal.Length > 0,
                kind.Id is "designate" or "crack_down", confirm ? null : () => ApplyDealing(player, movement, kind.Id));
            button.Name = "MovementDealing_" + kind.Id;
            grid.AddChild(button);
            if (!confirm) continue;
            if (refusal.Length > 0)
            {
                if (standing.Region != null)
                    _movementRows.AddChild(MovementNotice("unrest", Tr(kind.Name) + " · " + refusal, "text.muted"));
            }
            else OfferResponse(grid, button, player, movement, standing);
        }
    }

    private void ApplyDealing(Nation player, Nation movement, string id)
    {
        if (_campaign?.Player != player || _campaign.NationById(movement.Id) != movement ||
            ObserverUiRules.IsObserving(_campaign, _observerMode)) return;
        CommitImmediateCampaignCommand(new MovementDealingCommand
            { IssuerId = player.Id, MovementId = movement.Id, Action = id });
    }

    private void OfferResponse(GridContainer grid, Button trigger, Nation player, Nation movement,
        MovementDealings.DomesticFollowing local)
    {
        var d = _campaign.Defines;
        var terms = Loc.Format("sway.response.consequences",
            Fmt.Money(MovementDealings.Cost(_campaign, "crack_down")), Fmt.Percent(player.Stability),
            Fmt.Percent(MovementDealings.StabilityAfterResponse(_campaign, player)),
            Fmt.Number(MovementDealings.RadicalismStep * 100, "0.##"), d.MovementCrackdownDays);
        if (local.Region != null)
            terms = Loc.Format("sway.response.forecast", local.Region.DisplayName, Fmt.Percent(local.Audience),
                Fmt.Percent(local.Audience * d.MovementCrackdownSupportKept)) + "\n" + terms;
        var sheet = new VBoxContainer { Visible = false, Name = "MovementResponseQuote" };
        _movementRows.AddChild(sheet);
        sheet.AddChild(MovementNotice("unrest", terms, "state.warning"));
        var actions = SwayResponseView.Pair(sheet);
        var cancel = SwayResponseView.ButtonFor("MovementResponseCancel", Loc.Get("sway.response.cancel"), "");
        var apply = SwayResponseView.ButtonFor("MovementResponseConfirm", Tr("Crack down"), terms, true);
        actions.AddChild(cancel);
        actions.AddChild(apply);
        trigger.Pressed += () => { grid.Visible = false; sheet.Visible = true; SwayResponseView.Reveal(sheet); };
        cancel.Pressed += () => { sheet.Visible = false; grid.Visible = true; SwayResponseView.Reveal(trigger); };
        apply.Pressed += () =>
        {
            ApplyDealing(player, movement, "crack_down");
            _movementBuiltFrom = "";
            RefreshMovementPanel();
        };
    }
}
