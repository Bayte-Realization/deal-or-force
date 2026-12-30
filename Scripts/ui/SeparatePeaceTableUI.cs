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
    /// table, language, a pending offer or the war's membership changes (opening the table clears it).
    /// </summary>
    private ((int Day, int War, int Member, int Pending, int Left, int Fighters, string Language) Key,
        string Block, float Acceptance) _separateExitCache;

    private void ForgetSeparateExitFigures() => _separateExitCache = default;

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
        _conferenceWhitePeaceButton.AutowrapMode = separate ? TextServer.AutowrapMode.WordSmart : TextServer.AutowrapMode.Off;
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

    private static string PeacePoints(float value) => Fmt.Number(value, "0.#");

    private static string SeparateBalance(SeparatePeace.SettlementQuote quote)
    {
        var expression = PeacePoints(quote.Allowance);
        if (quote.Offer != 0f) expression += " + " + PeacePoints(quote.Offer);
        expression += " − " + PeacePoints(quote.EffectiveDemand);
        return Loc.Format("peace.separate.balance", expression, PeacePoints(quote.Balance));
    }

    private static string SeparatePriceNote(SeparatePeace.SettlementQuote quote)
    {
        var basis = quote.TotalOccupationRule ? "peace.separate.overrun"
            : quote.MemberProposes ? "peace.separate.leader" : "peace.separate.member";
        var lines = new List<string> { Loc.Format(basis, PeacePoints(quote.Allowance)) };
        if (quote.Occupied > 0f)
            lines.Add(Loc.Format("peace.separate.occupied", PeacePoints(quote.Occupied),
                SeparatePeace.OccupiedPriceDivisor, PeacePoints(quote.CountedOccupied), PeacePoints(SeparatePeace.OccupiedPriceCap)));

        var rest = SeparateOtherPrices(quote);
        if (rest.Length > 0) lines.Add(rest);
        return string.Join("\n", lines);
    }

    private static string SeparateOtherPrices(SeparatePeace.SettlementQuote quote)
    {
        var rest = new List<string>();
        void Add(string key, float amount)
        {
            // The held and total ledgers can accumulate the same provinces in a different order.
            if (MathF.Abs(amount) >= .05f) rest.Add(Loc.Format(key, PeacePoints(amount)));
        }
        Add(quote.Occupied > 0f ? "peace.separate.other" : "peace.separate.land", quote.OtherLand);
        Add("peace.separate.clauses", quote.DiplomaticTerms);
        Add("peace.separate.offer", quote.Offer);
        return string.Join(" · ", rest);
    }

    private void ShowSeparatePrice(SeparatePeace.SettlementQuote quote, bool blocked)
    {
        Recaption(_peaceLeverageCaption, "peace.separate.base", upper: true);
        Recaption(_peaceDemandCaption, "peace.separate.cost", upper: true);
        _peaceLeverageValue.AddThemeFontOverride("font", PresentationFonts.Tabular());
        _peaceDemandValue.AddThemeFontOverride("font", PresentationFonts.Tabular());
        _peaceLeverageValue.Text = PeacePoints(quote.Allowance);
        _peaceDemandValue.Text = PeacePoints(quote.EffectiveDemand);
        _peaceDemandValue.AddThemeColorOverride("font_color", Ui.Colour("text.bright"));

        // The large figures disappear in compact layout. Keep the arithmetic beside the verdict
        // and the explanation above both scrolling pages, without taking space from the buttons.
        ShowPeaceLandBudget(quote);
        _peaceOutcomeNote.Text = PeaceLandExplanation(quote) + "\n" + SeparatePriceNote(quote);
        _peaceOutcomeNote.Visible = true;
        _peaceBudget.AddThemeFontOverride("font", PresentationFonts.Tabular());
        _peaceBudget.Text = SeparateBalance(quote);
        _peaceBudget.AddThemeColorOverride("font_color", Ui.Colour(blocked ? "text.body_soft" : "text.accent"));
        if (!IsInstanceValid(_peaceOfferSummary)) return;
        _peaceOfferSummary.Text = Loc.Format("peace.bilateral.ui.offer_credit_fmt", quote.Offer);
        _peaceOfferSummary.AddThemeColorOverride("font_color", Ui.Colour(blocked || quote.Offer <= .01f ? "text.muted" : "text.accent"));
    }

    private string SeparateExitTip(Nation counterparty)
    {
        if (_separateExitCache.Block.Length > 0) return _separateExitCache.Block;
        var answer = SeparatePeace.Played(_campaign, counterparty)
            ? Tr("These terms can be offered; a human player must confirm.")
            : Loc.Format("Acceptance {0}%.", PeacePoints(_separateExitCache.Acceptance));
        return Tr("Every occupation between you and them goes back, and a four-year truce.") + "\n" + answer;
    }

    private void RefreshSeparateExit(StrategicWar war, Nation player, Nation counterparty)
    {
        var leaving = _peaceSeparateMember == player.Id;
        _peaceTitle.Text = Loc.Format(leaving ? "Separate peace with {0}" : "Separate peace: {0}",
            counterparty?.DisplayName ?? "?");

        // Leaving on the old lines, or letting them go on the old lines: the empty treaty. Its figures do not
        // depend on the brush, so they are worked out once a day rather than on every stroke.
        var key = (_campaign.ElapsedDays, war.Id, _peaceSeparateMember, war.PendingOfferFromId,
            war.SeparatePeaces.Count, war.BelligerentCount, Loc.Language);
        if (_separateExitCache.Key != key)
        {
            var exit = new PeaceDemand { WarId = war.Id, ProposerId = player.Id, SeparateMemberId = _peaceSeparateMember };
            var exitBlock = PeaceConference.BlockReason(_campaign, war, exit);
            if (exitBlock.Length == 0)
                exitBlock = PeaceOffers.DeliveryBlockReason(_campaign, war, player, SeparatePeace.Counterparty(_campaign, war, exit), exit);
            var exitAcceptance = exitBlock.Length > 0 ? 0f
                : Math.Clamp(50f + SeparatePeace.Balance(_campaign, war, SeparatePeace.Round(_campaign, war, exit)), 0f, 100f);
            _separateExitCache = (key, exitBlock, exitAcceptance);
        }
        Recaption(_conferenceWhitePeaceButton, leaving ? "Leave on the old lines" : "Let them go on the old lines");
        _conferenceWhitePeaceButton.Disabled = _separateExitCache.Block.Length > 0;
        _conferenceWhitePeaceButton.TooltipText = Ui.Tip(SeparateExitTip(counterparty));
    }

    private void ShowSeparateVerdict(string block, Nation counterparty)
    {
        var blocked = block.Length > 0;
        _peaceVerdict.Text = blocked ? block
            : SeparatePeace.Played(_campaign, counterparty) ? Tr("These terms can be offered; a human player must confirm.")
            : Loc.Format("{0} will sign this.", counterparty?.DisplayName ?? Tr("Unknown"));
        _peaceVerdict.AddThemeColorOverride("font_color", Ui.Colour(blocked ? "state.warning" : "state.positive"));
        _conferenceProposeButton.Disabled = blocked;
        _conferenceProposeButton.TooltipText = Ui.Tip(blocked ? block : Tr("Put the settlement to them."));
    }

    /// <summary>Re-price a separate peace, redraw its figures and paint each receiver's share on the map.</summary>
    private void RefreshSeparatePeaceTable()
    {
        var player = _campaign.Player;
        var war = _peaceWar;
        var counterparty = SeparatePeace.Counterparty(_campaign, war, _peaceDemand);
        RefreshSeparateExit(war, player, counterparty);

        // One ledger for the table (built when it opened or the recipient changed), not one per figure, and
        // the treaty rounded once: the check below hands back the border it priced.
        var block = SeparatePeace.BlockReason(_campaign, war, _peaceDemand, out var checkedBorder, out var protectedLastRegion);
        if (block.Length == 0) block = PeaceOffers.DeliveryBlockReason(_campaign, war, player, counterparty, _peaceDemand);
        var signed = checkedBorder ?? PeaceConference.Round(_campaign, war, _peaceDemand, out protectedLastRegion);
        var quote = SeparatePeace.Quote(_campaign, war, signed, _peaceLedgerModel);
        ShowSeparatePrice(quote, block.Length > 0);

        // Who receives what, read off the same rule the signature follows (SeparatePeace.Receivers).
        var receivers = SeparatePeace.Receivers(_campaign, war, signed);
        var lines = new List<string>();
        if (PeaceAnnexation.LimitedFrontier(_campaign, war))
            lines.Add(Tr(protectedLastRegion ? "peace.frontier.kept" : "peace.frontier.rule"));
        var added = signed.Provinces.Count(province => !_peaceDemand.Provinces.Contains(province));
        var removed = _peaceDemand.Provinces.Count(province => !signed.Provinces.Contains(province));
        if (_peaceDemand.Provinces.Count > 0)
            lines.Add(PeaceProvinceText.Border(signed.Provinces.Count, added, removed));
        foreach (var group in receivers.GroupBy(pair => pair.Value).OrderBy(group => group.Key))
            lines.Add(PeaceProvinceText.Receives(_campaign.NationById(group.Key)?.DisplayName ?? "?", group.Count()));
        if (signed.ReleaseRegions) lines.Add(Tr("Selected regions become independent, not your territory. Homeland claims are retained after a compelled release."));
        if (SeparatePeace.IsLeader(war, _peaceSeparateMember) && SeparatePeace.Successor(_campaign, war, _peaceSeparateMember) is var next && next >= 0)
            lines.Add(Simulation.Loc.Format("{0} leads the war on.", _campaign.NationById(next)?.DisplayName ?? "?"));
        lines.Add(PeaceConference.TruceLine(_peaceDemand));
        _peaceBorderNote.AddThemeColorOverride("font_color", Ui.Colour(protectedLastRegion ? "text.accent" : "text.faint"));
        _peaceBorderNote.Text = string.Join("\n", lines.Where(line => line.Length > 0));

        ShowSeparateVerdict(block, counterparty);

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
