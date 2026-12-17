using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// The peace table when it writes a separate peace (SeparatePeace.SignWritten): one country leaves the
/// war, with whatever it gives or takes, and everybody else fights on. The page is the conference's own -
/// the brush, the regions, the terms - read against the pair's figures instead of the war score: how
/// willing the other party is before the terms, what the terms cost it, and the balance between.
/// </summary>
public partial class DealOrForceGame
{
    /// <summary>The ledger for the treaty being written: the whole war's, or the separate peace's.</summary>
    private PeaceLedger NewPeaceLedger() => PeaceIsSeparate
        ? SeparatePeace.Ledger(_campaign, _peaceWar, _peaceDemand)
        : new PeaceLedger(_campaign, _peaceWar, _peaceDemand.ProposerId, _peaceDemand.BeneficiaryId);

    /// <summary>
    /// The map colours whose occupation counts as "held" at this table, the same set the separate ledger
    /// prices as held (SeparatePeace.Ledger): the leaving country and its own dependencies when the player
    /// is the one leaving - the allies it leaves behind keep what they stand on - and the whole other side
    /// when the player lets a country go.
    /// </summary>
    private HashSet<ushort> PeaceSideMapIndices()
    {
        var side = new HashSet<ushort>();
        if (_peaceWar is null || _campaign?.Player is null || !PeaceIsSeparate) return side;
        var holders = _peaceSeparateMember == _campaign.Player.Id
            ? SeparatePeace.Bloc(_campaign, _peaceWar, _peaceSeparateMember)
            : _peaceWar.EnemiesOf(_peaceSeparateMember).ToList();
        foreach (var id in holders)
            if (_campaign.NationById(id) is { MapIndex: > 0 } nation) side.Add((ushort)nation.MapIndex);
        return side;
    }

    /// <summary>
    /// The leave-on-the-old-lines figures, which no brush stroke changes: worked out again when the day, the
    /// table, a pending offer or the war's membership changes (opening the table clears it).
    /// </summary>
    private (int Day, int War, int Member, int Pending, int Left, string Block, float Acceptance) _separateExitCache =
        (int.MinValue, -1, -1, -1, -1, "", 0f);

    private void ForgetSeparateExitFigures() => _separateExitCache = (int.MinValue, -1, -1, -1, -1, "", 0f);

    /// <summary>Put a translatable caption on a label or button so the language sweep keeps it.</summary>
    private static void Recaption(Control node, string source, bool upper = false)
    {
        if (node is null || !IsInstanceValid(node)) return;
        var text = upper ? Tr(source).ToUpperInvariant() : Tr(source);
        switch (node)
        {
            case Button button: button.Text = text; break;
            case Label label: label.Text = text; break;
            default: return;
        }
        node.SetMeta(LocSourceMeta, source);
        node.SetMeta(LocAppliedMeta, text);
        if (upper) node.SetMeta(LocUpperMeta, true);
    }

    /// <summary>
    /// Which terms the table offers. A country leaving cannot dictate to the side that fights on -
    /// no released regions, no subject arrangement, no disarmament, no humbling of it - and a separate
    /// peace leaves the war's claims to those still fighting. Changing sides exists only here.
    /// </summary>
    private void RefreshPeaceTermVisibility()
    {
        var separate = PeaceIsSeparate;
        var leaving = separate && _peaceSeparateMember == _peaceDemand?.ProposerId;
        // Taking the enemy leader's ground whole is refused in a separate peace, so the country leaving has
        // no annex button; letting a country go, it takes that country and its dependencies.
        if (_peaceLayer?.FindChild("ConferenceAnnex", true, false) is Button annex) annex.Visible = !leaving;
        foreach (var (key, button) in _peaceTermButtons)
        {
            if (!IsInstanceValid(button)) continue;
            button.Visible = key switch
            {
                "switch_sides" => separate,
                "offer_drop_claims" => !separate,
                "release" or "demilitarise" or "humiliate" => !leaving,
                _ => !(leaving && key.StartsWith("subject:", StringComparison.Ordinal))
            };
        }
        if (_peaceTermButtons.TryGetValue("switch_sides", out var turn) && IsInstanceValid(turn))
        {
            Recaption(turn, leaving ? "Change sides" : "They join our side");
            StyleButton(turn, _peaceDemand?.SwitchSides == true);
        }
    }

    /// <summary>Re-price a separate peace, redraw its figures and paint each receiver's share on the map.</summary>
    private void RefreshSeparatePeaceTable()
    {
        var player = _campaign.Player;
        var war = _peaceWar;
        var leaving = _peaceSeparateMember == player.Id;
        var member = _campaign.NationById(_peaceSeparateMember);
        var enemyLeader = _campaign.NationById(war.EnemyLeaderOf(_peaceSeparateMember));
        var counterparty = SeparatePeace.Counterparty(_campaign, war, _peaceDemand);
        _peaceTitle.Text = leaving
            ? Simulation.Loc.Format("Separate peace with {0}", enemyLeader?.DisplayName ?? "?")
            : Simulation.Loc.Format("Separate peace: {0}", member?.DisplayName ?? "?");

        // Leaving on the old lines, or letting them go on the old lines: the empty treaty. Its figures do not
        // depend on the brush, so they are worked out once a day rather than on every stroke.
        if (_separateExitCache.Day != _campaign.ElapsedDays || _separateExitCache.War != war.Id || _separateExitCache.Member != _peaceSeparateMember ||
            _separateExitCache.Pending != war.PendingOfferFromId || _separateExitCache.Left != war.SeparatePeaces.Count + war.BelligerentCount * 1000)
        {
            var exit = new PeaceDemand { WarId = war.Id, ProposerId = player.Id, SeparateMemberId = _peaceSeparateMember };
            var exitBlock = PeaceConference.BlockReason(_campaign, war, exit);
            if (exitBlock.Length == 0)
                exitBlock = PeaceOffers.DeliveryBlockReason(_campaign, war, player, SeparatePeace.Counterparty(_campaign, war, exit), exit);
            var exitAcceptance = exitBlock.Length > 0 ? 0f
                : Math.Clamp(50f + SeparatePeace.Balance(_campaign, war, SeparatePeace.Round(_campaign, war, exit)), 0f, 100f);
            _separateExitCache = (_campaign.ElapsedDays, war.Id, _peaceSeparateMember, war.PendingOfferFromId,
                war.SeparatePeaces.Count + war.BelligerentCount * 1000, exitBlock, exitAcceptance);
        }
        Recaption(_conferenceWhitePeaceButton, leaving ? "Leave on the old lines" : "Let them go on the old lines");
        _conferenceWhitePeaceButton.Disabled = _separateExitCache.Block.Length > 0;
        _conferenceWhitePeaceButton.TooltipText = Ui.Tip(_separateExitCache.Block.Length > 0
            ? _separateExitCache.Block
            : Tr("Every occupation between you and them goes back, and a four-year truce.") + "\n" +
              Simulation.Loc.Format("Acceptance {0}%.", _separateExitCache.Acceptance.ToString("0")));

        // One ledger for the table (built when it opened or the recipient changed), not one per figure, and
        // the treaty rounded once: the check below hands back the border it priced.
        var block = SeparatePeace.BlockReason(_campaign, war, _peaceDemand, out var checkedBorder, out var protectedLastRegion);
        var signed = checkedBorder ?? PeaceConference.Round(_campaign, war, _peaceDemand, out protectedLastRegion);
        var allowance = SeparatePeace.Allowance(_campaign, war, signed);
        var cost = _peaceLedgerModel.Cost(signed);
        var offerCredit = _peaceLedgerModel.OfferCredit(signed);
        var balance = SeparatePeace.Balance(_campaign, war, signed, _peaceLedgerModel);
        Recaption(_peaceLeverageCaption, "Their willingness", upper: true);
        Recaption(_peaceDemandCaption, "Terms", upper: true);
        _peaceBudget.AddThemeFontOverride("font", PresentationFonts.Tabular());
        _peaceLeverageValue.AddThemeFontOverride("font", PresentationFonts.Tabular());
        _peaceDemandValue.AddThemeFontOverride("font", PresentationFonts.Tabular());
        _peaceBudget.Text = Simulation.Loc.Format("Their willingness {0:0.0} · the terms cost them {1:0.0} · balance {2:0.0}",
            allowance, cost, balance);
        _peaceBudget.AddThemeColorOverride("font_color", balance < 0f ? Ui.Colour("state.negative") : Ui.Colour("state.positive"));
        _peaceLeverageValue.Text = allowance.ToString("0.0");
        _peaceDemandValue.Text = cost.ToString("0.0");
        _peaceDemandValue.AddThemeColorOverride("font_color", Ui.Colour(balance < 0f ? "state.negative" : "text.bright"));
        if (IsInstanceValid(_peaceOfferSummary))
        {
            _peaceOfferSummary.Text = Simulation.Loc.Format("peace.bilateral.ui.offer_credit_fmt", offerCredit);
            _peaceOfferSummary.AddThemeColorOverride("font_color", Ui.Colour(offerCredit > 0.01f ? "state.positive" : "text.muted"));
        }

        // Who receives what, read off the same rule the signature follows (SeparatePeace.Receivers).
        var receivers = SeparatePeace.Receivers(_campaign, war, signed);
        var lines = new List<string>();
        if (PeaceAnnexation.LimitedFrontier(_campaign, war))
            lines.Add(Tr(protectedLastRegion ? "peace.frontier.kept" : "peace.frontier.rule"));
        var added = signed.Provinces.Count(province => !_peaceDemand.Provinces.Contains(province));
        var removed = _peaceDemand.Provinces.Count(province => !signed.Provinces.Contains(province));
        if (_peaceDemand.Provinces.Count > 0)
            lines.Add(added + removed > 0
                ? Simulation.Loc.Format("Treaty border: {0} provinces · {1} added, {2} released by region rounding.", signed.Provinces.Count, added, removed)
                : Simulation.Loc.Format("Treaty border: {0} provinces, as drawn.", signed.Provinces.Count));
        foreach (var group in receivers.GroupBy(pair => pair.Value).OrderBy(group => group.Key))
            lines.Add(Simulation.Loc.Format("{0} receives {1} provinces.", _campaign.NationById(group.Key)?.DisplayName ?? "?", group.Count()));
        if (signed.ReleaseRegions) lines.Add(Tr("Selected regions become independent, not your territory. Homeland claims are retained after a compelled release."));
        if (SeparatePeace.IsLeader(war, _peaceSeparateMember) && SeparatePeace.Successor(_campaign, war, _peaceSeparateMember) is var next && next >= 0)
            lines.Add(Simulation.Loc.Format("{0} leads the war on.", _campaign.NationById(next)?.DisplayName ?? "?"));
        lines.Add(PeaceConference.TruceLine(_peaceDemand));
        _peaceBorderNote.AddThemeColorOverride("font_color", Ui.Colour(protectedLastRegion ? "text.accent" : "text.faint"));
        _peaceBorderNote.Text = string.Join("\n", lines.Where(line => line.Length > 0));

        if (block.Length == 0) block = PeaceOffers.DeliveryBlockReason(_campaign, war, player, counterparty, _peaceDemand);
        _peaceVerdict.Text = block.Length == 0
            ? counterparty is { IsHuman: true } ? Tr("These terms can be offered; a human player must confirm.")
                : Simulation.Loc.Format("{0} will sign this.", counterparty?.DisplayName ?? Tr("Unknown"))
            : block;
        _peaceVerdict.AddThemeColorOverride("font_color", block.Length == 0 ? Ui.Colour("state.positive") : Ui.Colour("state.warning"));
        _conferenceProposeButton.Disabled = block.Length > 0;
        _conferenceProposeButton.TooltipText = Ui.Tip(block.Length == 0 ? Tr("Put the settlement to them.") : block);

        foreach (var (key, button) in _peaceTermButtons)
            StyleButton(button, key switch
            {
                "reparations" => _peaceDemand.Reparations,
                "trade" => _peaceDemand.TradeConcessions,
                "demilitarise" => _peaceDemand.Demilitarise,
                "humiliate" => _peaceDemand.Humiliate,
                "truce" => _peaceDemand.LongTruce,
                "release" => _peaceDemand.ReleaseRegions,
                "switch_sides" => _peaceDemand.SwitchSides,
                "offer_reparations" => _peaceDemand.OfferReparations,
                "offer_trade" => _peaceDemand.OfferTradeConcessions,
                "offer_demilitarise" => _peaceDemand.OfferDemilitarise,
                "offer_drop_claims" => _peaceDemand.OfferDropClaims,
                "offer_truce" => _peaceDemand.OfferLongTruce,
                _ => key.StartsWith("subject:", StringComparison.Ordinal) &&
                     string.Equals(_peaceDemand.Subjugate, key["subject:".Length..], StringComparison.OrdinalIgnoreCase)
            });

        RefreshPeaceLedgerRows(signed);
        RefreshPeaceOfferStates();
        FitNegotiationTypography(_peaceWorkspacePanel);
        // Each receiver's share in its own colour: an ally keeping what it stands on is not the player.
        if (receivers.Count == 0) _globe.ClearPeacePreview();
        else
        {
            var owners = new Dictionary<int, int>();
            foreach (var (province, receiverId) in receivers)
                if (_campaign.NationById(receiverId) is { } receiver) owners[province] = receiver.MapIndex;
            _globe.SetPeacePreview(owners);
        }
    }
}
