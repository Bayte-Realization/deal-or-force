using DealOrForce.Simulation;
using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce;

// Phones have room for a roster or a set of orders beside the live map.
// Keep one selection and reuse the same command controls on their own pages.
public partial class DealOrForceGame
{
    private bool _phoneSupportOrders;
    private Button _phoneSupportRosterTab, _phoneSupportOrdersTab;
    private HBoxContainer _phoneSupportRoster;
    private ScrollContainer _phoneSupportDetails;
    private Label _phoneSupportHeading, _phoneSupportStatus;

    private void BuildPhoneSupport(VBoxContainer rows, Control roster, Control filters, Control guidance)
    {
        _phoneSupportRoster = new HBoxContainer
        {
            Name = "SupportListPage", SizeFlagsVertical = SizeFlags.ExpandFill,
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        rows.AddChild(_phoneSupportRoster);
        rows.MoveChild(_phoneSupportRoster, roster.GetIndex());
        filters.Reparent(_phoneSupportRoster, false);
        roster.Reparent(_phoneSupportRoster, false);
        _supportScroll.Name = "SupportRosterScroll";
        var header = new HBoxContainer { Name = "SupportPages" };
        header.AddThemeConstantOverride("separation", 4);
        rows.AddChild(header);
        rows.MoveChild(header, 0);
        _phoneSupportRosterTab = ActionButton("", () => SetPhoneSupportPage(false, false), 0, 44);
        _phoneSupportRosterTab.Name = "SupportList";
        _phoneSupportOrdersTab = ActionButton("", () => SetPhoneSupportPage(true, false), 0, 44);
        _phoneSupportOrdersTab.Name = "SupportOrders";
        _supportRaiseToggle.Name = "SupportRecruitment";
        _supportCoverage.Name = "SupportCoverage";
        header.AddChild(_phoneSupportRosterTab);
        header.AddChild(_phoneSupportOrdersTab);
        _supportRaiseToggle.Reparent(header, false);
        _supportCoverage.Reparent(header, false);
        foreach (var button in new[] { _phoneSupportRosterTab, _phoneSupportOrdersTab, _supportRaiseToggle, _supportCoverage })
        {
            button.ToggleMode = true;
            button.Alignment = HorizontalAlignment.Center;
            button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            button.SetMeta("atlas_tab_button", true);
            StyleButton(button, false);
            FitPhoneSupportTarget(button);
        }
        var help = HandbookButton("long_range");
        var close = ActionButton("×", CloseSupportScreen, 44, 44);
        close.Name = "SupportClose";
        help.CustomMinimumSize = close.CustomMinimumSize = new Vector2(44, 44);
        header.AddChild(help);
        header.AddChild(close);
        foreach (var (id, button) in _supportFilterButtons)
        {
            button.Name = "SupportFilter_" + id;
            button.SizeFlagsVertical = SizeFlags.ExpandFill;
            FitPhoneSupportTarget(button, 134);
        }
        _phoneSupportDetails = new ScrollContainer
        {
            Name = "SupportOrdersScroll", HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            SizeFlagsVertical = SizeFlags.ExpandFill, SizeFlagsHorizontal = SizeFlags.ExpandFill,
            FollowFocus = true, Visible = false
        };
        rows.AddChild(_phoneSupportDetails);
        rows.MoveChild(_phoneSupportDetails, _phoneSupportRoster.GetIndex() + 1);
        var details = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        details.AddThemeConstantOverride("separation", 7);
        _phoneSupportDetails.AddChild(details);
        _phoneSupportHeading = Title("", 16, Ui.Colour("text.accent"));
        _phoneSupportHeading.Name = "SupportSelectedName";
        _phoneSupportStatus = Title("", 14, Ui.Colour("text.body_soft"));
        details.AddChild(_phoneSupportHeading);
        details.AddChild(_phoneSupportStatus);
        _supportRebaseBanner.Reparent(details, false);
        _supportSelectionBar.Reparent(details, false);
        _supportSummary.Reparent(details, false);
        guidance.Reparent(details, false);
        _supportSummary.AddThemeFontSizeOverride("font_size", Ui.Text(14));
        foreach (var button in _supportSelectionBar.FindChildren("*", "Button", true, false).OfType<Button>())
            FitPhoneSupportTarget(button, button.CustomMinimumSize.X);
        _supportRaiseScroll.Name = "SupportRecruitmentScroll";
        _supportRaiseScroll.CustomMinimumSize = new Vector2(0, 110);
        _supportRaiseScroll.SizeFlagsVertical = SizeFlags.ExpandFill;
        _supportRaiseScroll.FollowFocus = true;
        _supportRegionPicker.CustomMinimumSize = new Vector2(180, 44);
        _supportTypeGrid.Columns = 2;
        _supportRaiseButton.Name = "SupportRaise";
        FitPhoneSupportTarget(_supportRaiseButton, 154);
        _supportCostReadout.AddThemeFontSizeOverride("font_size", Ui.Text(14));
        _supportTypeDetail.AddThemeFontSizeOverride("font_size", Ui.Text(14));
    }

    private static void FitPhoneSupportTarget(Button button, float width = 0)
    {
        button.CustomMinimumSize = new Vector2(width, 44);
        button.AddThemeFontSizeOverride("font_size", Ui.Text(14));
        button.ClipText = false;
        button.AutowrapMode = TextServer.AutowrapMode.WordSmart;
    }

    private void SetPhoneSupportPage(bool orders, bool raising)
    {
        _phoneSupportOrders = orders;
        _supportRaiseOpen = raising;
        if (!orders)
        {
            _supportTargetArmed = false;
            _globe.SupportRebaseArmed = false;
        }
        if (orders) _phoneSupportDetails.ScrollVertical = 0;
        if (raising) _supportRaiseScroll.ScrollVertical = 0;
        _supportFeedback.Text = "";
        RefreshSupportScreen();
    }

    private void ShowPhoneSupportSelection()
    {
        _supportRaiseOpen = false;
        _phoneSupportOrders = _supportSelected.Count > 0;
        if (_phoneSupportOrders) _phoneSupportDetails.ScrollVertical = 0;
    }

    private void RefreshPhoneSupport(List<SupportFormation> owned)
    {
        var roster = !_phoneSupportOrders && !_supportRaiseOpen;
        _phoneSupportRoster.Visible = roster;
        _phoneSupportDetails.Visible = _phoneSupportOrders;
        _supportRaiseBody.Visible = _supportRaiseScroll.Visible = _supportRaiseOpen;
        _phoneSupportRosterTab.Text = roster ? Loc.Format("support.phone.forces", owned.Count) : Tr("agenda.touch.back");
        _phoneSupportRosterTab.AccessibilityName = roster ? Tr("Long-range forces") : Tr("agenda.touch.back");
        _phoneSupportOrdersTab.Text = _supportSelected.Count == 0 ? Tr("support.phone.summary") :
            Loc.Format("support.phone.orders", _supportSelected.Count);
        _supportRaiseToggle.Text = Tr("support.phone.recruit");
        _supportCoverage.Text = Tr("All ranges");
        _phoneSupportRosterTab.SetPressedNoSignal(roster);
        _phoneSupportOrdersTab.SetPressedNoSignal(_phoneSupportOrders);
        _supportRaiseToggle.SetPressedNoSignal(_supportRaiseOpen);
        if (!_phoneSupportOrders) return;
        var lead = owned.FirstOrDefault(f => _supportSelected.Contains(f.Id));
        if (lead is null)
        {
            _phoneSupportHeading.Text = Tr("Long-range forces");
            _phoneSupportStatus.Text = Tr("support.phone.guide");
        }
        else if (_supportSelected.Count == 1 && SupportTypeCatalog.TryGet(lead.TypeId, out var type))
        {
            int number = owned.Count(f => f.TypeId == lead.TypeId && f.Id <= lead.Id);
            _phoneSupportHeading.Text = $"{Loc.Get(type.Name)} {ToRomanOrNumber(number)} · {SupportPlaceName(LongRangeMovement.At(lead))}";
            _phoneSupportStatus.Text = Loc.Format("{0:P0} · {1:0} km", lead.Strength, type.RangeKm) +
                " · " + Tr(SupportMissionShort(lead.Mission));
            if (lead.CutOff || lead.Route.Count != 0 || lead.DeployDaysLeft > 0 || SupportCore.Displaced(_campaign, lead))
                _phoneSupportStatus.Text += " · " + SupportPositionStatus(lead);
        }
        else
        {
            _phoneSupportHeading.Text = Tr("Long-range forces");
            _phoneSupportStatus.Text = Tr("Given to every selected formation that can fly it.");
        }
    }
}
