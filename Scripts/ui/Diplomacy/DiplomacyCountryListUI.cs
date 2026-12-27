// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private readonly record struct CountryListScope(Campaign World, int Viewer, int Anchor,
        DiplomacyFilter Filter, string Query, string Language);

    private CountryListScope _countryScope;
    private (CountryListScope Scope, int Day, long Revision) _diplomacyListSignature;
    private (Campaign World, int Day, long Revision, string Language) _identityCache;
    private readonly Dictionary<(int NationId, string Culture, string Religion), string> _diplomacyIdentityBriefCache = new();
    private readonly List<DiplomacyRow> _diplomacyRows = new();
    private ScrollContainer _countryScroll = null!;
    private Control _countryHead = null!, _countryTail = null!;
    private Nation[] _countries = Array.Empty<Nation>();
    private readonly CountryListViewport _countryWindow = new();
    private bool _countryLayoutPending, _diplomacyRelayoutQueued;
    private int _countryFirst, _countryCount;

    private void RebuildDiplomacyList(bool force = false)
    {
        if (_diplomacyLayer is null || !_diplomacyLayer.Visible || _campaign is null) return;
        if (!_campaign.TryEnterRead(50, true)) return;
        try
        {
            RebuildDiplomacyListLocked(force);
        }
        finally
        {
            _campaign.ExitRead();
        }
    }

    private void RebuildDiplomacyListLocked(bool force = false)
    {
        if (_diplomacyLayer is null || !_diplomacyLayer.Visible || _campaign is null) return;
        var player = _campaign.Player;
        string query = _diplomacySearch.Text?.Trim() ?? "";
        int anchor = player is null && _diplomacyFilter == DiplomacyFilter.Neighbours ? _diplomacySelectedId : -1;
        var scope = new CountryListScope(_campaign, player?.Id ?? -1, anchor, _diplomacyFilter, query, Loc.Language);
        var signature = (scope, _campaign.ElapsedDays, _campaign.MapRevision);
        if (!force && signature == _diplomacyListSignature) return;

        if (_countryScope != scope)
        {
            _countryScope = scope;
            _countryScroll.ScrollVertical = 0;
            _countryWindow.Reset();
        }
        _countries = FilterCountries(player, query);
        _diplomacyListSignature = signature;
        var added = DisplayCountryWindow(refresh: true);
        _diplomacyMarkedId = _diplomacySelectedId;
        _diplomacySummary.Text = Simulation.Loc.Format("Countries shown: {0:N0}", (float)_countries.Length) +
                                 (query.Length > 0 ? " · " + Tr("found by name") : "");
        _diplomacyCountryEmpty.Visible = _countries.Length == 0;
        FitNegotiationTypography(_diplomacyLayer, full: added);
        if (added) QueueDiplomacyRelayout();
    }

    private Nation[] FilterCountries(Nation player, string query)
    {
        HashSet<int> neighbours = null;
        if (_diplomacyFilter == DiplomacyFilter.Neighbours)
        {
            var anchor = player ?? _campaign.NationById(_diplomacySelectedId) ?? ObserverUiRules.DefaultObservedNation(_campaign);
            if (anchor is not null) neighbours = CampaignDiplomacy.Neighbours(_campaign, anchor.MapIndex).ToHashSet();
        }
        var matches = _campaign.Nations.Where(n =>
            DiplomacyListController.ShouldShowNation(_campaign, player, n, _diplomacyFilter, neighbours));
        if (query.Length > 0) matches = matches.Where(n => MatchesDiplomaticSearch(n, query));
        if (_diplomacyFilter == DiplomacyFilter.Influence)
            return matches.OrderByDescending(n => DiplomacyDossierHelpers.InfluenceSortScore(_campaign, player, n))
                .ThenByDescending(n => n.Gdp).ToArray();
        return matches.OrderByDescending(n => n.Gdp).ToArray();
    }

    private bool MatchesDiplomaticSearch(Nation nation, string query)
    {
        bool Contains(string value) => value?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;
        return Contains(nation.Name) || Contains(nation.DisplayName) || Contains(nation.Tag) ||
               Contains(Simulation.StateIdentity.Caption(_campaign, nation, true)) ||
               Contains(Simulation.StateIdentity.Caption(_campaign, nation, false));
    }

    // Names may still have zero width during the first layout pass.
    private void QueueDiplomacyRelayout()
    {
        if (_diplomacyRelayoutQueued) return;
        _diplomacyRelayoutQueued = true;
        GetTree().ProcessFrame += RelayoutDiplomacyList;
    }

    private void RelayoutDiplomacyList()
    {
        GetTree().ProcessFrame -= RelayoutDiplomacyList;
        _diplomacyRelayoutQueued = false;
        if (_diplomacyLayer is not { Visible: true } || _diplomacyListRows is null) return;
        _diplomacySettledOnce = true;
        FitNegotiationTypography(_diplomacyLayer, full: true);
        _diplomacyListRows.QueueSort();
    }

    internal string VerificationDiplomacyRowProblems() => DiplomacyListController.VerificationProblems(_diplomacyRows);

    /// <summary>
    /// Keep a small pool ready when prebuilding on desktop.
    /// </summary>
    // Bound the tree to the viewport plus a small keyboard/touch overscan.
    // Measured heights include wrapped names and identity lines in the current locale.
    private void WarmDiplomacyRows()
    {
        if (_diplomacyListRows is null || _campaign is null) return;
        while (_diplomacyRows.Count < Math.Min(12, _campaign.Nations.Count))
            _diplomacyRows.Add(BuildDiplomacyRow());
    }

    private void QueueCountryWindow()
    {
        if (_countryLayoutPending || _diplomacyLayer is not { Visible: true }) return;
        _countryLayoutPending = true;
        GetTree().ProcessFrame += UpdateCountryWindow;
    }

    private void UpdateCountryWindow()
    {
        GetTree().ProcessFrame -= UpdateCountryWindow;
        _countryLayoutPending = false;
        if (_diplomacyLayer is not { Visible: true } || _campaign is null) return;
        if (!_campaign.TryEnterRead(0, true))
        {
            QueueCountryWindow();
            return;
        }
        try
        {
            if (DisplayCountryWindow(refresh: false)) QueueDiplomacyRelayout();
        }
        finally { _campaign.ExitRead(); }
    }

    private bool DisplayCountryWindow(bool refresh)
    {
        if (!refresh)
            for (int i = 0; i < _countryCount; i++) _countryWindow.Measure(_diplomacyRows[i]);
        var (first, count, head, tail) = _countryWindow.Locate(_countries, _countryScroll, IsTouchPrimaryUi, refresh);
        if (!refresh && first == _countryFirst && count == _countryCount) return false;
        var added = count > _diplomacyRows.Count;
        while (_diplomacyRows.Count < count) _diplomacyRows.Add(BuildDiplomacyRow());
        RotateCountryRows(first, count);
        _countryFirst = first;
        _countryCount = count;
        _countryHead.CustomMinimumSize = new Vector2(0, head);
        _countryTail.CustomMinimumSize = new Vector2(0, tail);
        _countryHead.Visible = first > 0;
        _countryTail.Visible = first + count < _countries.Length;
        for (var i = 0; i < _diplomacyRows.Count; i++)
        {
            var row = _diplomacyRows[i];
            row.Select.Visible = i < count;
            if (i >= count) { row.Nation = null; continue; }
            var nation = _countries[first + i];
            if (refresh || row.Nation != nation) RepaintDiplomacyRow(row, nation);
        }
        return added;
    }

    // Retain focused buttons and active presses for countries that remain visible.
    private void RotateCountryRows(int first, int count)
    {
        int shift = first - _countryFirst;
        if (count != _countryCount || Math.Abs(shift) >= count) return;
        int from = shift > 0 ? 0 : count - 1;
        int to = count - 1 - from;
        for (int i = 0; i < Math.Abs(shift); i++)
        {
            var row = _diplomacyRows[from];
            _diplomacyRows.RemoveAt(from);
            _diplomacyRows.Insert(to, row);
            _diplomacyListRows.MoveChild(row.Select, to + 1);
        }
    }

    private DiplomacyRow BuildDiplomacyRow()
    {
        var row = new DiplomacyRow();
        // A Button is not a container: a child laid out inside it goes by its anchors, and
        // a child with no anchors goes nowhere - it sits at the top-left corner at its own
        // minimum size, so the row reads as a one-pixel smear. Anchor the inner box to the
        // full rectangle, inset by the row style's own padding, and give the button the
        // height the row needs, which a plain Button does not take from its children.
        row.Select = new Button { SizeFlagsHorizontal = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(0, 44) };
        row.Select.AddThemeStyleboxOverride("normal", AtlasSurfaceSkin.NavTile(false, 0));
        row.Select.AddThemeStyleboxOverride("hover", AtlasSurfaceSkin.NavTile(false, 1));
        row.Select.AddThemeStyleboxOverride("pressed", AtlasSurfaceSkin.NavTile(false, 2));
        row.Select.AddThemeStyleboxOverride("focus", AtlasSurfaceSkin.NavTile(false, 0));
        ButtonFocusPresentation.Style(row.Select, false);

        var inner = new HBoxContainer();
        inner.AddThemeConstantOverride("separation", 8);
        inner.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        inner.OffsetLeft = 9;
        inner.OffsetRight = -9;
        inner.OffsetTop = 3;
        inner.OffsetBottom = -3;
        row.Select.AddChild(inner);

        row.Flag = FlagBadge("", 18);
        row.Flag.SetMeta(DiplomaticBrief.Marker, true);
        row.Select.SetMeta(DiplomaticBrief.Marker, true);
        // A fixed slot, so the names line up down the list whatever each flag's proportions.
        // Its height is fixed too: a row's height must not depend on whether the flag's texture has loaded yet.
        var flagSlot = new CenterContainer { CustomMinimumSize = new Vector2(40, 24), MouseFilter = MouseFilterEnum.Ignore };
        flagSlot.AddChild(row.Flag);
        inner.AddChild(flagSlot);
        // A phone shows the list across the whole workspace. Line up country,
        // identity and relations in columns, keeping desktop's narrow vertical card.
        BuildCountryIdentity(row, inner);
        DiplomacyListController.TrackRowLayout(row);

        row.Select.Pressed += () => SelectDiplomacyNation(row.Nation);
        row.Select.Name = "DiplomacyRow" + _diplomacyRows.Count;
        row.Select.Visible = false;
        _diplomacyListRows.AddChild(row.Select);
        _diplomacyListRows.MoveChild(_countryTail, -1);
        return row;
    }

    private void BuildCountryIdentity(DiplomacyRow row, HBoxContainer inner)
    {
        var touch = IsTouchPrimaryUi;
        BoxContainer text = touch ? new HBoxContainer() : new VBoxContainer();
        text.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        text.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        text.AddThemeConstantOverride("separation", touch ? 10 : 0);
        inner.AddChild(text);
        row.Name = Title("", 13, Ui.Colour("text.body"));
        row.Name.Name = "DiplomacyCountryName";
        Fixed(row.Name, 0);
        row.Name.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        row.Name.MaxLinesVisible = touch ? -1 : 3;
        row.Name.VerticalAlignment = VerticalAlignment.Center;
        row.Name.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        text.AddChild(row.Name);
        row.Identity = Title("", 10, Ui.Colour("text.muted"));
        row.Identity.Name = "DiplomacyCountryIdentity";
        // Not clipped: this line wraps, and a clipped label keeps a one-line minimum however
        // many lines it draws, so the row never learns that Russian needs three of them.
        row.Identity.ClipText = false;
        // Both demographics are useful when choosing a diplomatic partner. Ellipsising
        // this line hid the culture almost everywhere, especially in Russian at 720p.
        // Wrap in the existing column instead of widening the whole window over the map.
        row.Identity.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        // Keep both demographics visible even for long localized or modded names.
        // FitDiplomacyName ignores the temporary zero-width layout while rebinding.
        row.Identity.MaxLinesVisible = -1;
        text.AddChild(row.Identity);
        BuildCountryStanding(row, text);
        if (touch)
        {
            row.Identity.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            row.Identity.SizeFlagsStretchRatio = 1.65f;
            row.Identity.VerticalAlignment = VerticalAlignment.Center;
            // Taps and drags everywhere in the card belong to the same Button.
            inner.MouseFilter = MouseFilterEnum.Ignore;
            foreach (var visual in inner.FindChildren("*", "Control", true, false).OfType<Control>())
                visual.MouseFilter = MouseFilterEnum.Ignore;
        }
    }

    private void BuildCountryStanding(DiplomacyRow row, BoxContainer text)
    {
        row.Stance = Title("", 11, Ui.Colour("text.caption"));
        row.Stance.Name = "DiplomacyCountryStance";
        row.Stance.MaxLinesVisible = 3;
        row.Stance.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        row.Stance.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        row.Stance.VerticalAlignment = VerticalAlignment.Center;
        var relationship = new HBoxContainer();
        relationship.AddThemeConstantOverride("separation", 6);
        text.AddChild(relationship);
        relationship.AddChild(row.Stance);
        row.InfluenceBadge = Title("", 10, Ui.Colour("state.info"));
        row.InfluenceBadge.Name = "DiplomacyCountryInfluenceBadge";
        relationship.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        row.InfluenceBadge.ClipText = !IsTouchPrimaryUi;
        row.InfluenceBadge.VerticalAlignment = VerticalAlignment.Center;
        row.InfluenceBadge.AutowrapMode = TextServer.AutowrapMode.Off;
        row.InfluenceBadge.Visible = false;
        relationship.AddChild(row.InfluenceBadge);
        row.Opinion = Title("", 13, Ui.Colour("text.bright"));
        row.Opinion.Name = "DiplomacyCountryOpinion";
        Fixed(row.Opinion, 44);
        row.Opinion.HorizontalAlignment = HorizontalAlignment.Right;
        row.Opinion.VerticalAlignment = VerticalAlignment.Center;
        relationship.AddChild(row.Opinion);
    }

    private string CachedDiplomacyIdentityBrief(Nation nation)
    {
        if (_campaign is null || nation is null) return "";
        var stamp = (_campaign, _campaign.ElapsedDays, _campaign.MapRevision, Loc.Language);
        if (_identityCache != stamp)
        {
            _diplomacyIdentityBriefCache.Clear();
            _identityCache = stamp;
        }
        var key = (nation.Id, nation.DeclaredCulture ?? "", nation.DeclaredReligion ?? "");
        if (_diplomacyIdentityBriefCache.TryGetValue(key, out var cached)) return cached;
        var brief = Simulation.StateIdentity.Brief(_campaign, nation);
        _diplomacyIdentityBriefCache[key] = brief;
        return brief;
    }

    private void RepaintDiplomacyRow(DiplomacyRow row, Nation nation)
    {
        row.Nation = nation;
        SetFlag(row.Flag, nation.Tag, 18);
        // Who the state says it is, on every row: the two names a diplomat scans for, with
        // the exact share each stands on. The same line answers the map tooltip and the
        // country dossier, so the number cannot disagree between screens.
        var identity = CachedDiplomacyIdentityBrief(nation);
        row.Identity.Text = identity;
        row.Identity.TooltipText = Ui.Tip(identity);
        row.Select.TooltipText = DiplomaticBrief.For(_campaign, _campaign.Player, nation);
        row.Flag.TooltipText = row.Select.TooltipText;
        row.Name.Text = nation.DisplayName;
        PaintCountryStanding(row, nation, identity);
        FitDiplomacyName(row);
        StyleDiplomacyCountrySelection(row);
    }

    private void PaintCountryStanding(DiplomacyRow row, Nation nation, string identity)
    {
        var player = _campaign.Player;
        var relation = player is null ? null : CampaignDiplomacy.Peek(_campaign, player.Id, nation.Id);
        var opinion = relation?.Opinion ?? 0;
        row.Opinion.Text = opinion == 0 ? "·" : opinion.ToString("+0;-0;0");
        row.Opinion.AddThemeColorOverride("font_color",
            opinion > 20 ? Ui.Colour("state.positive") :
            opinion < -20 ? Ui.Colour("state.negative") : Ui.Colour("text.caption"));
        var truceRem = relation is not null && relation.TruceUntil > _campaign.ElapsedDays
            ? relation.TruceUntil - _campaign.ElapsedDays
            : 0;
        row.Stance.Text = relation is null ? ""
            : relation.Stance == DiplomaticStance.Truce && truceRem > 0
                ? Simulation.Loc.Format("shell.dip.badge_truce_fmt", truceRem)
                : Tr(DiplomaticVocabulary.StanceName(relation.Stance));
        row.Stance.TooltipText = truceRem > 0
            ? Ui.Tip(Simulation.Loc.Format("dyn.ui.truce_tip_fmt", truceRem, relation!.TruceUntil))
            : "";
        var (swayTxt, swayTok, swayTip) = DiplomacyDossierHelpers.BuildRowInfluenceBadge(_campaign, player, nation);
        row.InfluenceBadge.Visible = swayTxt.Length > 0;
        if (row.InfluenceBadge.Visible)
        {
            row.InfluenceBadge.Text = swayTxt;
            row.InfluenceBadge.AddThemeColorOverride("font_color", Ui.Colour(swayTok));
            row.InfluenceBadge.TooltipText = Ui.Tip(swayTip);
        }
        var hasRelation = row.Stance.Text.Length > 0 || opinion != 0 || swayTxt.Length > 0;
        ((Control)row.Stance.GetParent()).Visible = hasRelation || IsTouchPrimaryUi;
        if (IsTouchPrimaryUi)
        {
            if (!hasRelation) row.Opinion.Text = "";
            row.Select.AccessibilityName = $"{nation.DisplayName} · {nation.Tag} · {identity} {row.Stance.Text} {swayTxt} {row.Opinion.Text}";
        }
    }

    private static float ReserveWrappedLabelLines(Label label) => DiplomacyListController.ReserveWrappedLabelLines(label);
    private static void FitDiplomacyName(DiplomacyRow row) => DiplomacyListController.FitDiplomacyName(row);
}
