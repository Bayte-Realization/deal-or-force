// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private Label _peaceLandBudget;
    private Button _peaceAffordablePart;
    private bool _showAllSeparateOffers;

    private void BuildPeaceLandBudget(VBoxContainer rows)
    {
        _peaceLandBudget = Title("", 13, Ui.Colour("text.accent"));
        _peaceLandBudget.Name = "PeaceLandBudget";
        _peaceLandBudget.AddThemeFontOverride("font", PresentationFonts.Tabular());
        _peaceLandBudget.AddThemeConstantOverride("line_spacing", 0);
        _peaceLandBudget.Visible = false;
        rows.AddChild(_peaceLandBudget);
    }

    private void BuildPeaceVerdictRow(VBoxContainer rows)
    {
        var row = new HBoxContainer { Name = "PeaceVerdictRow" };
        row.AddThemeConstantOverride("separation", 8);
        rows.AddChild(row);
        _peaceVerdict.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        row.AddChild(_peaceVerdict);
        _peaceAffordablePart = ActionButton("peace.separate.choose_part", PickAffordablePeacePart, 0, 44);
        _peaceAffordablePart.Name = "ConferenceSelectAffordablePart";
        _peaceAffordablePart.Icon = null;
        _peaceAffordablePart.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        EnablePeaceRowWrapping(_peaceAffordablePart);
        _peaceAffordablePart.Visible = false;
        row.AddChild(_peaceAffordablePart);
    }

    private void HidePeaceLandBudget()
    {
        _peaceLandBudget.Visible = false;
        _peaceAffordablePart.Visible = false;
    }

    // Only the simulation sets the price and the limit. Displayed components are approximate.
    private void ShowPeaceLandBudget(SeparatePeace.SettlementQuote quote)
    {
        var remaining = quote.LandLimit - quote.LandPoints;
        var rest = Loc.Format(quote.OverLandLimit ? "peace.separate.land_over" : "peace.separate.land_left",
            Math.Abs(remaining));
        var headline = Loc.Format(quote.ShowingLandOffer ? "peace.separate.land_giving" : "peace.separate.land_taking",
            quote.LandPoints, quote.LandLimit, rest);
        var area = PeaceMapHasScale ? quote.LandKm2.ToString("#,0.##", Loc.InterfaceCulture) : "—";
        var people = quote.LandPeople.ToString("N0", Loc.InterfaceCulture);
        _peaceLandBudget.Text = headline + "\n" + Loc.Format("peace.separate.land_size", area, people);
        _peaceLandBudget.AddThemeColorOverride("font_color", Ui.Colour(quote.OverLandLimit ? "state.warning" : "text.accent"));
        _peaceLandBudget.Visible = true;
        _peaceAffordablePart.Visible = quote.OverLandLimit;
    }

    private bool PeaceMapHasScale => _campaign?.ProvinceMap is { Width: >= ProvinceTopology.WorldRasterWidth };

    private string PeaceLandExplanation(SeparatePeace.SettlementQuote quote)
    {
        const int areaUnit = 25_000, peopleUnit = 1_000_000;
        var culture = Loc.InterfaceCulture;
        string people = peopleUnit.ToString("N0", culture);
        if (!PeaceMapHasScale) return Loc.Format("peace.separate.land_no_scale", people);
        string rule = Loc.Format("peace.separate.land_rule", areaUnit.ToString("N0", culture), people);
        if (quote.LandPoints == 0) return rule;
        var split = Loc.Format("peace.separate.land_weights",
            (quote.LandKm2 / areaUnit).ToString("0.##", culture),
            (quote.LandPeople / (double)peopleUnit).ToString("0.##", culture));
        return split + "\n" + rule;
    }

    // An explicit edit only. The existing Propose action remains the sole way to submit the draft.
    private void PickAffordablePeacePart()
    {
        if (!_peaceAffordablePart.Visible || _peaceWar is not { Ended: false }) return;
        if (_peaceDemand is not { IsSeparate: true }) return;
        var candidate = SeparatePeace.AffordablePart(_campaign, _peaceWar, _peaceDemand);
        var signed = SeparatePeace.Round(_campaign, _peaceWar, candidate);
        var quote = SeparatePeace.Quote(_campaign, _peaceWar, signed, _peaceLedgerModel);
        if (quote.OverLandLimit || LostPeaceTransfer(signed))
        {
            _peaceAffordablePart.Visible = false;
            _peaceVerdict.Text = Tr("peace.separate.no_part");
            _peaceVerdict.AddThemeColorOverride("font_color", Ui.Colour("state.warning"));
            return;
        }
        _peaceDemand = candidate;
        RefreshPeaceConference();
    }

    private bool LostPeaceTransfer(PeaceDemand signed) =>
        LostSelection(_peaceDemand.Provinces, signed.Provinces) ||
        LostSelection(_peaceDemand.OfferProvinces, signed.OfferProvinces);

    private static bool LostSelection(HashSet<int> original, HashSet<int> selected) =>
        original.Count > 0 && selected.Count == 0;

    private void WrapSeparatePeaceRow(Button row)
    {
        if (PeaceIsSeparate) EnablePeaceRowWrapping(row);
    }

    private static void EnablePeaceRowWrapping(Button row)
    {
        row.ClipText = false;
        row.TextOverrunBehavior = TextServer.OverrunBehavior.NoTrimming;
        row.AutowrapMode = TextServer.AutowrapMode.WordSmart;
    }

    private string PeaceNegotiationWeight(float value, bool credit = false)
    {
        string sign = credit ? "+" : "";
        if (!PeaceIsSeparate) return sign + $"{value:0.0}";
        return Loc.Format("peace.separate.weight", sign + Fmt.Number(value, "0.0"));
    }

    private bool PeaceOfferMarked(int selected, int total) =>
        SeparatePeace.MemberProposes(_peaceDemand) ? selected > 0 : selected == total;

    private (bool Marked, int Count, float Credit, string Icon) DescribePeaceOffer(List<int> provinces)
    {
        var offered = _peaceDemand.OfferProvinces;
        int selected = provinces.Count(offered.Contains);
        bool marked = PeaceOfferMarked(selected, provinces.Count);
        bool fragment = marked && selected < provinces.Count;
        string icon = fragment ? $"▤ {selected}/{provinces.Count}" : marked ? "▣" : "◇";
        float credit = 0f;
        foreach (int p in provinces)
            if (!fragment || offered.Contains(p)) credit += _peaceLedgerModel.OfferProvinceCredit(p);
        return (marked, fragment ? selected : provinces.Count, credit, icon);
    }

    private void AddRemainingPeaceOffers(int count)
    {
        if (_showAllSeparateOffers || count <= 16) return;
        if (!SeparatePeace.MemberProposes(_peaceDemand)) return;
        var more = ActionButton(Loc.Format("peace.separate.show_all", count), () =>
        {
            _showAllSeparateOffers = true;
            RefreshPeaceOfferStates();
            FitNegotiationTypography(_peaceWorkspacePanel);
        }, 0, 44);
        more.Name = "PeaceShowAllOffers";
        more.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        EnablePeaceRowWrapping(more);
        _peaceOfferStateRows.AddChild(more);
    }
}
