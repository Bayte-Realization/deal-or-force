// SPDX-License-Identifier: GPL-3.0-only
using System;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private Button _pickerCountries, _pickerMovementsFold, _pickerProfile;
    private Button _pickerPrevious, _pickerNext;
    private HBoxContainer _pickerPages;
    private int _pickerOffset;
    private enum PickerTab { Countries, Movements, Profile }
    private PickerTab _pickerList;
    private bool PickerShowsMovements => _pickerList == PickerTab.Movements;
    private float PickerTabHeight => Platform.PlatformProfile.Current?.IsTouchPrimary == true ? PickerTouchRowHeight : PickerRowHeight;

    private void BuildPickerTabs(VBoxContainer rows)
    {
        var tabs = new HBoxContainer { Name = "PickerTabs" };
        tabs.AddThemeConstantOverride("separation", 3);
        rows.AddChild(tabs);
        Button Tab(string key, string name, Action pressed)
        {
            var button = ActionButton(key, pressed, 0, PickerTabHeight);
            button.Name = name;
            button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            button.ClipText = true;
            button.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            tabs.AddChild(button);
            return button;
        }

        _pickerCountries = Tab("picker.all_countries", "PickerAllCountries", () => BrowsePicker(PickerTab.Countries));
        _pickerMovementsFold = Tab("picker.show_movements", "PickerMovementsFold", () => BrowsePicker(PickerTab.Movements));
        _pickerMovementsFold.TooltipText = Tr("Parties, fronts and governments in exile: a headquarters and supporters instead of provinces.");
        _pickerProfile = Tab("picker.show_profile", "PickerProfile", () => DisplayPickerTab(PickerTab.Profile));
    }

    private void BuildPickerSearch(VBoxContainer rows)
    {
        var search = new HBoxContainer();
        rows.AddChild(search);
        _pickerSearch = new LineEdit
        {
            Name = "PickerCountrySearch", SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, PickerTabHeight), ClearButtonEnabled = true
        };
        Placeholder(_pickerSearch, "Search countries or tags…");
        MenuChromeTheme.StyleLineEdit(_pickerSearch);
        _pickerSearch.TextChanged += _ => ShowPickerPage(0);
        search.AddChild(_pickerSearch);

        _pickerPages = new HBoxContainer { Name = "PickerPages" };
        search.AddChild(_pickerPages);
        _pickerPrevious = PickerPageButton(next: false);
        _pickerNext = PickerPageButton(next: true);
        _pickerResultsCount = Title("", 12, MenuChromeTheme.PaperDim);
        _pickerResultsCount.Name = "PickerRange";
        _pickerResultsCount.HorizontalAlignment = HorizontalAlignment.Center;
        _pickerResultsCount.AutowrapMode = TextServer.AutowrapMode.Off;
        MenuChromeTheme.StyleExistingLabel(_pickerResultsCount, 12, MenuChromeTheme.PaperDim, tabular: true);
        _pickerResultsCount.TooltipText = Ui.Tip(Tr("aaa.ui.picker_scroll_hint"));
        rows.AddChild(_pickerResultsCount);
    }

    private Button PickerPageButton(bool next)
    {
        void TurnPage() => ShowPickerPage(_pickerOffset + (next ? PickerPageSize() : -PickerPageSize()));
        var button = ActionButton(next ? "›" : "‹", TurnPage, PickerTabHeight, PickerTabHeight);
        button.Name = next ? "PickerNext" : "PickerPrevious";
        button.TooltipText = button.AccessibilityName = Tr(next ? "Next page" : "Previous page");
        MenuChromeTheme.StylePlateButton(button, false, 18);
        _pickerPages.AddChild(button);
        return button;
    }

    private void BrowsePicker(PickerTab list)
    {
        if (_pickerList == list)
        {
            DisplayPickerTab(_pickerList);
            return;
        }
        _pickerList = list;
        _pickerSearch.Text = "";
        ShowPickerPage(0);
    }

    private void ShowPickerPage(int offset)
    {
        _pickerOffset = Math.Max(0, offset);
        _pickerResultsScroll.ScrollVertical = 0;
        DisplayPickerTab(_pickerList);
        RebuildPickerResults();
    }

    private void DisplayPickerTab(PickerTab tab)
    {
        var profile = tab == PickerTab.Profile;
        _pickerResultsFrame.Visible = !profile;
        _pickerResultsCount.Visible = !profile && !_pickerEmpty.Visible;
        _pickerPages.Visible = !profile && !(_pickerPrevious.Disabled && _pickerNext.Disabled);
        _pickerDossierScroll.Visible = profile;
        MenuChromeTheme.StylePlateButton(_pickerCountries, tab == PickerTab.Countries, 12);
        MenuChromeTheme.StylePlateButton(_pickerMovementsFold, tab == PickerTab.Movements, 12);
        MenuChromeTheme.StylePlateButton(_pickerProfile, profile, 12);
    }

    private void RefreshPickerLanguage()
    {
        if (_isLoading || _applyingEverySetting) return;
        if (_pickerLayer is not { Visible: true } || _pickerNation is null) return;
        _pickerHeading.Text = Tr("SELECT A COUNTRY");
        _pickerSubheading.Text = _pickerHotseatMode
            ? Tr("Choose two or more countries · one shared world")
            : $"{_campaign.Date.Display()} · {Tr("Click the map or search")}";
        _pickerPrevious.TooltipText = _pickerPrevious.AccessibilityName = Tr("Previous page");
        _pickerNext.TooltipText = _pickerNext.AccessibilityName = Tr("Next page");
        _pickerResultsCount.TooltipText = Ui.Tip(Tr("aaa.ui.picker_scroll_hint"));
        _pickerMovementsFold.TooltipText = Tr("Parties, fronts and governments in exile: a headquarters and supporters instead of provinces.");
        SetPickerNation(_pickerNation, focus: false, showProfile: _pickerDossierScroll.Visible);
    }

    private ReadOnlySpan<Nation> SlicePickerPage(Nation[] matches)
    {
        var total = matches.Length;
        if (_pickerOffset >= total) _pickerOffset = 0;
        var shown = Math.Min(PickerPageSize(), total - _pickerOffset);
        _pickerPrevious.Disabled = _pickerOffset == 0;
        _pickerNext.Disabled = _pickerOffset + shown >= total;
        _pickerPages.Visible = _pickerResultsFrame.Visible && total > shown;
        _pickerResultsCount.Visible = _pickerResultsFrame.Visible && total > 0;
        var order = PickerShowsMovements || _pickerSearch.Text.Trim().Length != 0 ? "" : Tr("GDP") + "   ·   ";
        _pickerResultsCount.Text = $"{order}{_pickerOffset + 1}–{_pickerOffset + shown} / {total}";
        return matches.AsSpan(_pickerOffset, shown);
    }
}
