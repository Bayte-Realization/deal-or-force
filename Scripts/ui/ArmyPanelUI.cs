using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// Selected-army command drawer: header with split &amp; combine-HQ shortcuts, inlaid 4-metric
/// stack readiness summary (Strength, Organisation, Supply, Entrenchment/Planning), framed
/// template composition badges, scrollable division roster (in <see cref="ArmyRosterUI"/>) with
/// 16px scrollbar clearance, and tabbed Orders / Stance / Organise / Doctrines controls.
/// </summary>
public partial class DealOrForceGame
{
    private PanelContainer _armyPanel = null!;
    private Control _armyCommandFlag;
    private readonly Label[] _armyGaugeCaptions = new Label[4];
    private static readonly string[] ArmyGaugeKeys = {
        "shell.ws.army.kpi_str", "shell.ws.army.kpi_org", "shell.ws.army.kpi_sup", "shell.ws.army.kpi_plan"
    };
    private Label _armyPanelTitle = null!;
    private Label _armyPanelSubtitle = null!;
    private Label _armyPanelCount = null!;
    private Button _armyMergeHqButton = null!;
    private HBoxContainer _armyReadinessStrip = null!;
    private readonly Label[] _armyKpiValues = new Label[4];
    private readonly ColorRect[] _armyKpiFills = new ColorRect[4];
    private VBoxContainer _armyRoster = null!;
    private Label _armyRosterHint = null!;
    private Button _armyTapOrder;
    private readonly Dictionary<int, Button> _armyRosterRows = new();
    private readonly Dictionary<ArmyOrder, Button> _armyOrderButtons = new();
    private readonly Dictionary<ArmyStance, Button> _armyStanceButtons = new();
    private readonly List<Button> _armyCaptionIconButtons = new();
    private int _lastRosterClickId = -1;
    private ulong _lastRosterClickMsec;
    private Button _withdrawSelectedButton;
    private Button _returnHomeButton;
    private VBoxContainer _armyAssaultReadiness;
    private Label _armyAssaultReadinessText, _armyAssaultHeading;
    private Button _armyDisbandButton;
    private Button _armyNuclearStrikeButton;
    private ulong _disbandArmedUntil;

    private void DisbandSelectedDivisions()
    {
        var mine = SelectedPlayerDivisions();
        if (mine.Length == 0) return;
        var now = Time.GetTicksMsec();
        if (now > _disbandArmedUntil)
        {
            _disbandArmedUntil = now + 4000;
            var men = mine.Sum(army => (long)(army.Personnel * army.Strength));
            SetArmyFeedback(Simulation.Loc.Format(IsTouchPrimaryUi
                ? "mobile.plan.disband_confirm_fmt"
                : "Disband {0:N0} division(s), {1:N0} men? Press Disband (or Delete) again to confirm.", mine.Length, men));
            if (IsInstanceValid(_armyDisbandButton)) _armyDisbandButton.Text = Tr("Confirm");
            return;
        }
        _disbandArmedUntil = 0;
        if (IsInstanceValid(_armyDisbandButton)) _armyDisbandButton.Text = Tr("Disband");
        var order = new Simulation.DisbandArmiesCommand { IssuerId = _campaign.Player.Id, ArmyIds = mine.Select(army => army.Id).ToArray() };
        _campaign.Commands.Enqueue(order);
        _campaign.Commands.ApplyAll(_campaign);
        var feedback = Simulation.Loc.Format("{0:N0} division(s) sent home.", order.StoodDown) +
                       (order.Refusal.Length > 0 ? " " + order.Refusal : "");
        PruneArmySelection(observing: false);
        if (_selectedArmies.Count == 0) ClearArmySelectionAndClose();
        else ShowSelectedArmies();
        SetArmyFeedback(feedback);
    }

    private void BuildArmyPanel()
    {
        _armyCaptionIconButtons.Clear();
        _armyPanel = TexturedPanel(_hudLayer, PanelSurface.Command);
        _armyPanel.Name = "ArmyWorkspace";
        _armyPanel.ClipContents = true;
        Ui.Place(_armyPanel, "hud.army_panel");
        _armyPanel.Visible = false;

        var shell = PanelRows(_armyPanel, ArmyTouch ? 9 : 12, ArmyTouch ? 2 : 4, ArmyTouch ? 2 : 3);
        shell.ClipContents = true;
        BuildArmyBanner(shell);
        BuildArmyReadinessStrip(shell);
        BuildArmySections(shell);
        BuildRosterFrame(shell);
        BuildArmyDeck(shell);
        _armyPanel.TreeExiting += ResetRosterChoice;
        _armyPanel.VisibilityChanged += () => { if (!_armyPanel.IsVisibleInTree()) ResetRosterChoice(); };
    }

    private void BuildArmyBanner(VBoxContainer shell)
    {
        var header = new HBoxContainer { ClipContents = true };
        header.AddThemeConstantOverride("separation", 4);
        // The flag belongs to the selected formation, including when observing.
        var plate = _armyBanner = new PanelContainer { Name = "ArmyCommandBanner", ClipContents = true };
        var border = new StyleBoxFlat
        {
            BgColor = Ui.Colour("surface.inset").Lerp(Ui.Colour("state.info"), 0.095f),
            BorderColor = Ui.Colour("text.accent"), BorderWidthLeft = 3,
            ContentMarginLeft = 7, ContentMarginRight = 4, ContentMarginTop = 2, ContentMarginBottom = 2
        };
        plate.AddThemeStyleboxOverride("panel", border);
        shell.AddChild(plate);
        plate.AddChild(header);
        _armyCommandFlag = FlagFrame(null, 22);
        _armyCommandFlag.Visible = false;
        header.AddChild(_armyCommandFlag);

        var heading = new VBoxContainer { ClipContents = true, SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ShrinkCenter };
        heading.AddThemeConstantOverride("separation", 0);
        header.AddChild(heading);
        _armyPanelTitle = Title("Army", ArmyTouch ? 16 : 17, Ui.Colour("text.accent"));
        _armyPanelTitle.Name = "ArmySelectionTitle";
        _armyPanelTitle.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _armyPanelTitle.VerticalAlignment = VerticalAlignment.Center;
        _armyPanelTitle.AutowrapMode = TextServer.AutowrapMode.Off;
        _armyPanelTitle.ClipText = true;
        _armyPanelTitle.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        heading.AddChild(_armyPanelTitle);
        _armyPanelCount = Title("", ArmyTouch ? 13 : 12, Ui.Colour("text.body_soft"));
        _armyPanelCount.Name = "ArmySelectionCount";
        _armyPanelCount.AddThemeFontOverride("font", PresentationFonts.Tabular());
        _armyPanelCount.AutowrapMode = TextServer.AutowrapMode.Off;
        _armyPanelCount.ClipText = true;
        _armyPanelCount.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        heading.AddChild(_armyPanelCount);

        var side = ArmyTouch ? 44 : 34;
        _armyMergeHqButton = ActionButton("shell.ws.army.merge_hq_btn", CreateGroupFromSelection, 46, side);
        _armyMergeHqButton.AddThemeFontSizeOverride("font_size", Ui.ChromeText(13));
        _armyMergeHqButton.Name = "ArmyQuickMergeHq";
        _armyMergeHqButton.TooltipText = Ui.Tip(Tr("shell.ws.army.merge_hq_tip"));
        header.AddChild(_armyMergeHqButton);

        var halve = _armyHalf = ActionButton("½", SplitSelectionInHalf, side, side);
        halve.Name = "ArmyHalveSelection";
        halve.TooltipText = Ui.Tip(Tr("Split in half (Ctrl+X): of several formations half stay selected for the next order and the rest stay where they stand; one formation of two or more divisions is cut in two."));
        header.AddChild(halve);
        var help = HandbookButton("orders");
        help.CustomMinimumSize = new Vector2(side, side);
        header.AddChild(help);
        var armyClose = ActionButton("×", ClearArmySelectionAndClose, side, side);
        armyClose.CustomMinimumSize = new Vector2(side, side);
        armyClose.Name = "CloseArmyPanel";
        armyClose.AddThemeFontSizeOverride("font_size", Ui.Text(ArmyTouch ? 20 : 16));
        armyClose.TooltipText = Ui.Tip(Tr("Close"));
        header.AddChild(armyClose);

        _armyMergeHqButton.AccessibilityName = Tr("New HQ");
        halve.AccessibilityName = Tr("army.workspace.split");
        armyClose.AccessibilityName = Tr("Close");
    }

    private void BuildRosterFrame(VBoxContainer shell)
    {
        var rosterFrame = _armyRosterFrame = new PanelContainer
        {
            Name = "ArmyRosterFrame", ClipContents = true,
            SizeFlagsVertical = SizeFlags.ExpandFill, SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        rosterFrame.SetMeta("atlas_section_ground", "surface.inset");
        rosterFrame.AddThemeStyleboxOverride("panel", AtlasSurfaceSkin.Section("surface.inset"));
        AtlasSurfaceSkin.Attach(rosterFrame, AtlasSurfaceSkin.Level.Inset, "surface.inset");
        rosterFrame.AddThemeStyleboxOverride("panel", Ui.ChromeBox("surface.inset", 1f, "surface.line", padX: 5, padY: ArmyTouch ? 1 : 2));
        shell.AddChild(rosterFrame);
        var rows = new VBoxContainer { ClipContents = true };
        rows.AddThemeConstantOverride("separation", 1);
        rosterFrame.AddChild(rows);
        BuildRosterHead(rows);

        var scroll = new ScrollContainer
        {
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            VerticalScrollMode = ScrollContainer.ScrollMode.Auto,
            ClipContents = true,
            FollowFocus = true,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        scroll.Name = "ArmyRosterScroll";
        rows.AddChild(scroll);

        var rosterMargin = new MarginContainer { ClipContents = true, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        rosterMargin.AddThemeConstantOverride("margin_right", 16);
        scroll.AddChild(rosterMargin);

        _armyRoster = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, ClipContents = true };
        _armyRoster.AddThemeConstantOverride("separation", RosterGap);
        rosterMargin.AddChild(_armyRoster);
        _rosterScroll = scroll;
        _rosterMargin = rosterMargin;
        scroll.GetVScrollBar().ValueChanged += _ => { QueueRosterScroll(); UpdateRosterPages(); };
        scroll.GetVScrollBar().Changed += UpdateRosterPages;
        scroll.Resized += QueueRosterScroll;

    }

    private void BuildRosterChooser(VBoxContainer page)
    {
        var isTouch = ArmyTouch;
        _armyRosterChooser = new HBoxContainer { Name = "ArmyRosterChooser", Visible = false };
        _armyRosterChooser.AddThemeConstantOverride("separation", 4);
        _rosterPrevious = RosterPageButton(false);
        _armyChooseCount = Fixed(Title("", 13, Ui.Colour("text.accent")), 75);
        _armyChooseCount.Name = "ArmyChoiceCount";
        _armyChooseCount.Visible = false;
        _armyRosterChooser.AddChild(_armyChooseCount);
        Button ChooseAction(string name, string key, System.Action action, bool primary = false)
        {
            var button = ActionButton(key, action, 0, isTouch ? 44 : 30, primary);
            button.Name = name;
            FitRosterAction(button);
            button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            button.ClipText = true;
            button.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            _armyRosterChooser.AddChild(button);
            return button;
        }
        _armyChoose = ChooseAction("ArmyChooseSeveral", "army.roster.choose", BeginRosterChoice);
        _armyChoose.CustomMinimumSize = new Vector2(isTouch ? 0 : 168, isTouch ? 44 : 32);
        _armyChooseTypes = ChooseAction("ArmyChooseTypes", "army.workspace.types", ToggleRosterTypes);
        _armyChooseTypes.SizeFlagsHorizontal = SizeFlags.Fill;
        _armyChooseTypes.CustomMinimumSize = new Vector2(108, ArmyCommandHeight);
        _armyChooseTypes.AddThemeFontSizeOverride("font_size", Ui.ChromeText(13));
        _armyChooseApply = ChooseAction("ArmyChooseApply", "army.roster.apply", ApplyRosterChoice, true);
        _armyChooseApply.AddThemeFontSizeOverride("font_size", Ui.ChromeText(14));
        _armyChooseCancel = ChooseAction("ArmyChooseCancel", "Cancel", CancelRosterChoice);
        _rosterNext = RosterPageButton(true);
        page.AddChild(_armyRosterChooser);
    }

    private void BuildArmyDeck(VBoxContainer shell)
    {
        var commandTabs = new TabContainer
        {
            Name = "ArmyCommandTabs",
            SizeFlagsVertical = SizeFlags.ExpandFill,
            TabsVisible = false,
            ClipTabs = true,
            ClipContents = true
        };
        commandTabs.AddThemeFontSizeOverride("font_size", Ui.Text((int)Ui.Metric("ui.font.button", 12)));
        commandTabs.AddThemeStyleboxOverride("panel", new StyleBoxEmpty());
        shell.AddChild(commandTabs);

        var plansPage = CommandPage(commandTabs, "ORDERS");
        var doctrinePage = CommandPage(commandTabs, "STANCE");
        var organisationPage = CommandPage(commandTabs, "ORGANISE");
        var warBookPage = CommandPage(commandTabs, "DOCTRINES");
        _armyCommandTabs = commandTabs;
        _armyDoctrineTab = commandTabs.GetTabIdxFromControl((Control)warBookPage.GetParent().GetParent());
        _armyDoctrineRows = new VBoxContainer { Name = "DoctrineRows", ClipContents = true };
        _armyDoctrineRows.AddThemeConstantOverride("separation", 8);
        warBookPage.AddChild(_armyDoctrineRows);
        commandTabs.TabChanged += OnArmyPageChanged;
        _armyOrders = commandTabs;
        BuildRosterChooser(plansPage);
        BuildArmyQuickActions(plansPage);
        BuildArmyOrderDetails(plansPage);
        BuildArmyTypes(plansPage);
        BuildArmyStances(doctrinePage);
        BuildArmyOrganisation(organisationPage);
    }

    private void BuildArmyOrderDetails(VBoxContainer plansPage)
    {
        _armyOrderDetails = new VBoxContainer { Name = "ArmyOrderDetails" };
        _armyOrderDetails.AddThemeConstantOverride("separation", 5);
        plansPage.AddChild(_armyOrderDetails);
        _armyPanelSubtitle = Title("", ArmyTouch ? 14 : 13, Ui.Colour("text.body_soft"));
        _armyPanelSubtitle.Name = "ArmySelectionDetails";
        _armyPanelSubtitle.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _armyOrderDetails.AddChild(_armyPanelSubtitle);
        _armyRosterHint = Title("", 12, Ui.Colour("text.muted"));
        _armyRosterHint.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _armyRosterHint.MouseFilter = MouseFilterEnum.Pass;
        _armyOrderDetails.AddChild(_armyRosterHint);
        _armyNuclearStrikeButton = ActionButton("ui.nuc.btn.tactical", OpenTacticalNuclearFromArmyPanel, 0, ArmyTouch ? 44 : 36);
        _armyNuclearStrikeButton.Name = "ArmyTacticalNuclearStrike";
        _armyNuclearStrikeButton.Visible = false;
        Tip(_armyNuclearStrikeButton, "ui.nuc.btn.tactical_tip");
        _armyOrderDetails.AddChild(_armyNuclearStrikeButton);

        _armyAssaultReadiness = new VBoxContainer { Name = "AssaultReadiness", Visible = false, ClipContents = true };
        _armyAssaultReadiness.AddThemeConstantOverride("separation", 2);
        _armyOrderDetails.AddChild(_armyAssaultReadiness);
        _armyOrderDetails.MoveChild(_armyAssaultReadiness, 0);
        _armyAssaultHeading = Title("AUTOMATIC ASSAULT", 11, Ui.Colour("text.caption"));
        _armyAssaultReadiness.AddChild(_armyAssaultHeading);
        _armyAssaultReadinessText = Title("", 12, Ui.Colour("text.body_soft"));
        _armyAssaultReadinessText.Name = "AssaultReadinessText";
        _armyAssaultReadinessText.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _armyAssaultReadinessText.MouseFilter = MouseFilterEnum.Stop;
        _armyAssaultReadiness.AddChild(_armyAssaultReadinessText);

    }

    private void BuildArmyQuickActions(VBoxContainer plansPage)
    {
        var isTouch = ArmyTouch;
        int height = isTouch ? 44 : 36;
        var plans = _armyQuickActions = new HBoxContainer { Name = "ArmyQuickActions", ClipContents = true };
        plans.AddThemeConstantOverride("separation", 4);
        plansPage.AddChild(plans);
        var leaveBattle = ArmyIconButton("Leave battle", WithdrawSelectedDivisions, 110, height, false, "army_withdraw");
        _withdrawSelectedButton = leaveBattle;
        leaveBattle.Name = "WithdrawSelectedDivisions";
        leaveBattle.TooltipText = Ui.Tip(Tr("Leave battle with the selected divisions. Other participants keep fighting. Losses are not undone."));
        leaveBattle.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        plans.AddChild(leaveBattle);
        var returnHome = ArmyIconButton("Return home", ReturnSelectedToHomeland, 118, height, false, "army_withdraw");
        _returnHomeButton = returnHome;
        returnHome.Name = "ReturnSelectedToHomeland";
        returnHome.AddThemeColorOverride("font_disabled_color", Ui.Colour("shell.paper_faint"));
        returnHome.TooltipText = Ui.Tip(Tr("army.return_home.tip"));
        var returnRow = new HBoxContainer();
        returnRow.AddThemeConstantOverride("separation", 2);
        returnRow.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        returnHome.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        plans.AddChild(returnRow);
        returnRow.AddChild(returnHome);
        _returnWhy = BlockedActionHelp.Why("ArmyReturnWhy", Tr("Return home"), isTouch ? 44 : 36, ExplainReturnHome);
        _returnWhy.Visible = false;
        returnRow.AddChild(_returnWhy);
    }

    private void BuildArmyStances(VBoxContainer doctrinePage)
    {
        _armyPostureCaption = Title("POSTURE", (int)Ui.Metric("ui.font.micro", 10), Ui.Colour("text.caption"), upper: true);
        doctrinePage.AddChild(_armyPostureCaption);
        var posture = new GridContainer { Columns = 2, ClipContents = true };
        posture.AddThemeConstantOverride("h_separation", 4);
        posture.AddThemeConstantOverride("v_separation", 4);
        doctrinePage.AddChild(posture);
        AddStanceButton(posture, "Cautious", ArmyStance.Cautious, "Slower and more careful: better recovery, entrenchment and defence, fewer casualties.");
        AddStanceButton(posture, "Balanced", ArmyStance.Balanced, "No modifier either way. The right choice when supply or local superiority is uncertain.");
        AddStanceButton(posture, "Aggressive", ArmyStance.Aggressive, "Faster and harder-hitting, at the cost of recovery, defence and heavier casualties.");
        AddStanceButton(posture, "Last stand", ArmyStance.LastStand, "Hold this ground at any price: the strongest defence and the fastest digging, and the heaviest casualties of any posture.");
        AddStanceButton(posture, "Force attack", ArmyStance.ForceAttack, "Attack now rather than when ready: the heaviest attack, the worst defence, and the heaviest casualties.");

        doctrinePage.AddChild(Title("REINFORCEMENT PRIORITY", (int)Ui.Metric("ui.font.micro", 10), Ui.Colour("text.caption"), upper: true));
        var priority = new HFlowContainer { ClipContents = true };
        priority.AddThemeConstantOverride("h_separation", 4); priority.AddThemeConstantOverride("v_separation", 4);
        doctrinePage.AddChild(priority);
        AddReinforcementPriorityButton(priority, "Low", ReinforcementPriority.Low, "0.45 weight. For quiet sectors and formations that are training rather than fighting.");
        AddReinforcementPriorityButton(priority, "Normal", ReinforcementPriority.Normal, "Standard weight. The sustainable allocation.", true);
        AddReinforcementPriorityButton(priority, "High", ReinforcementPriority.High, "1.90 weight. These recover first, and starve the lower priorities when reserves are short.");
    }

    private void BuildArmyOrganisation(VBoxContainer organisationPage)
    {
        _armyHqCaption = Title("HEADQUARTERS", (int)Ui.Metric("ui.font.micro", 10), Ui.Colour("text.caption"), upper: true);
        organisationPage.AddChild(_armyHqCaption);
        var grouping = new GridContainer { Columns = 2, SizeFlagsHorizontal = SizeFlags.ExpandFill, ClipContents = true };
        grouping.AddThemeConstantOverride("h_separation", 4);
        grouping.AddThemeConstantOverride("v_separation", 4);
        organisationPage.AddChild(grouping);
        var newGroup = ActionButton("New HQ", CreateGroupFromSelection, 96, ArmyCommandHeight, true, Icon("hq_new"));
        newGroup.Name = "ArmyHQNewGroup";
        newGroup.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        newGroup.TooltipText = Ui.Tip(Tr("Raise a new army headquarters and attach every selected division to it."));
        grouping.AddChild(newGroup);
        var nextGroup = ActionButton("Next HQ", AssignSelectionToNextGroup, 96, ArmyCommandHeight, false, Icon("hq_next"));
        nextGroup.Name = "ArmyHQNextGroup";
        nextGroup.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        nextGroup.TooltipText = Ui.Tip(Tr("Move the selection to the next existing army headquarters."));
        grouping.AddChild(nextGroup);
        var ungroup = ActionButton("Detach", () => AssignSelectionToGroup(-1), 90, ArmyCommandHeight, false, Icon("hq_detach"));
        ungroup.Name = "ArmyHQUngroup";
        ungroup.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        ungroup.TooltipText = Ui.Tip(Tr("Remove the selection from its army while leaving it on the map."));
        grouping.AddChild(ungroup);
        var selectHq = ActionButton("Whole HQ", SelectCurrentArmyGroup, 104, ArmyCommandHeight, false, Icon("hq_whole"));
        selectHq.Name = "ArmyHQSelectHq";
        selectHq.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        selectHq.TooltipText = Ui.Tip(Tr("Select every division attached to the lead division's army headquarters."));
        grouping.AddChild(selectHq);

        var selection = new GridContainer { Columns = 2, ClipContents = true };
        selection.AddThemeConstantOverride("h_separation", 4);
        selection.AddThemeConstantOverride("v_separation", 4);
        organisationPage.AddChild(selection);
        var everything = ActionButton("Every division", SelectAllPlayerArmies, 120, ArmyCommandHeight, false, Icon("select_all"));
        everything.Name = "ArmyHQEverything";
        everything.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        everything.TooltipText = Ui.Tip(Tr("Take every field division your country has into the roster."));
        selection.AddChild(everything);
        var dropLead = ActionButton("Drop lead", RemoveLeadFromSelection, 100, ArmyCommandHeight, false, Icon("drop_lead"));
        dropLead.Name = "ArmyHQDropLead";
        dropLead.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        dropLead.TooltipText = Ui.Tip(Tr("Remove the lead division from the selection without moving or disbanding it."));
        selection.AddChild(dropLead);
        var disband = ActionButton("Disband", () => DisbandSelectedDivisions(), 92, ArmyCommandHeight);
        disband.Name = "ArmyHQDisband";
        disband.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        disband.TooltipText = Ui.Tip(Tr("Disband (Delete)\nSend the selected divisions home: their men go back to the manpower reserve. Not in battle or aboard a ship. Press twice to confirm."));
        selection.AddChild(disband);
        _armyDisbandButton = disband;
        var region = ActionButton("Region info", ShowSelectedArmyRegion, 98, ArmyCommandHeight, false, Icon("region"));
        region.Name = "ArmyHQRegion";
        region.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        region.TooltipText = Ui.Tip(Tr("Open the region dossier for the lead division's position. ← Orders in its header, or Escape, brings the orders back."));
        selection.AddChild(region);

        _armyCommandFeedback = Title(
            Platform.PlatformProfile.Current.IsTouchPrimary
                ? "mobile.override.army_orders"
                : "Right-click to march or attack · Shift+right-click queues a waypoint",
            11, Ui.Colour("text.body_soft"));
        _armyCommandFeedback.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        organisationPage.AddChild(_armyCommandFeedback);

    }

    private void BuildArmyReadinessStrip(VBoxContainer parent)
    {
        _armyReadinessStrip = new HBoxContainer { Name = "ArmyStackReadinessStrip", ClipContents = true, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _armyReadinessStrip.AddThemeConstantOverride("separation", 5);
        parent.AddChild(_armyReadinessStrip);

        var tones = new[] { "combat.strength", "combat.organisation", "combat.supply", "state.info" };
        for (var i = 0; i < ArmyGaugeKeys.Length; i++)
        {
            var card = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, ClipContents = true };
            var sb = new StyleBoxFlat
            {
                BgColor = Ui.Colour("surface.inset").Lerp(Ui.Colour(tones[i]), 0.065f),
                BorderColor = Ui.Colour("surface.line"), BorderWidthTop = 1,
                ContentMarginLeft = 4, ContentMarginRight = 4, ContentMarginTop = 2, ContentMarginBottom = 2
            };
            card.AddThemeStyleboxOverride("panel", sb);
            _armyReadinessStrip.AddChild(card);
            var col = new VBoxContainer { ClipContents = true };
            col.AddThemeConstantOverride("separation", 1);
            card.AddChild(col);
            var stat = new HBoxContainer { ClipContents = true };
            stat.AddThemeConstantOverride("separation", 2);
            col.AddChild(stat);
            var cap = Title(Tr(ArmyGaugeKeys[i]), 11, Ui.Colour("text.caption"));
            cap.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            cap.AutowrapMode = TextServer.AutowrapMode.Off;
            cap.ClipText = true;
            cap.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            _armyGaugeCaptions[i] = cap;
            stat.AddChild(cap);

            var val = Title("—", 14, Ui.Colour("text.bright"));
            val.AddThemeFontOverride("font", PresentationFonts.Tabular());
            val.AutowrapMode = TextServer.AutowrapMode.Off;
            stat.AddChild(val);
            _armyKpiValues[i] = val;

            var bar = new ColorRect
            {
                Color = Ui.Colour("surface.base"), CustomMinimumSize = new Vector2(0, 3),
                SizeFlagsHorizontal = SizeFlags.ExpandFill
            };
            var fill = new ColorRect { Color = Ui.Colour(tones[i]), AnchorRight = 0.5f, AnchorBottom = 1f };
            bar.AddChild(fill);
            col.AddChild(bar);
            _armyKpiFills[i] = fill;
        }
    }

    private static VBoxContainer CommandPage(TabContainer tabs, string name)
    {
        var scroll = new ScrollContainer
        {
            Name = name, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            VerticalScrollMode = ScrollContainer.ScrollMode.Auto,
            SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill,
            FollowFocus = true, ClipContents = true
        };
        var margin = new MarginContainer { ClipContents = true, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        margin.AddThemeConstantOverride("margin_right", 16);
        scroll.AddChild(margin);

        var page = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, ClipContents = true };
        page.AddThemeConstantOverride("separation", 4);
        margin.AddChild(page);
        tabs.AddChild(scroll);
        scroll.SetMeta("loc_tab", name);
        tabs.SetTabTitle(tabs.GetTabIdxFromControl(scroll), Tr(name));
        return page;
    }

    private static string Icon(string name) =>
        Simulation.SpriteCatalog.TextureOf($"icon_{name}", $"res://game/gfx/interface/icons/icon_{name}.png");

    private Button ArmyIconButton(string caption, System.Action action, float width, float height, bool primary, string icon)
    {
        var button = ActionButton(caption, action, width, height, primary, Icon(icon));
        if (icon != "stability")
        {
            button.SetMeta("army_monochrome_icon", true);
            button.SetMeta("army_icon_sprite", "icon_" + icon);
            StyleButton(button, primary);
        }
        button.SetMeta("army_icon_min_width", width);
        _armyCaptionIconButtons.Add(button);
        ReserveArmyIconSpace(button);
        return button;
    }

    private static void ReserveArmyIconSpace(Button button)
    {
        var textWidth = button.GetThemeFont("font").GetStringSize(button.Text, fontSize: button.GetThemeFontSize("font_size")).X;
        var padding = button.GetThemeStylebox("normal").GetMinimumSize().X;
        var iconWidth = button.Icon is null ? 0 : button.GetThemeConstant("icon_max_width") + button.GetThemeConstant("h_separation");
        var minimum = button.GetMeta("army_icon_min_width").AsSingle();
        button.CustomMinimumSize = new Vector2(Mathf.Max(minimum, textWidth + padding + iconWidth + 2), button.CustomMinimumSize.Y);
    }

    private void AddOrderButton(Container parent, string icon, ArmyOrder order, string name, string help)
    {
        var button = ActionButton(Tr(name), () =>
        {
            if (_armyStripMode != ArmyStripMode.Automatic || !CanOrderFromStrip()) return;
            LeaveArmyOrderMode();
            IssueArmyOrder(order);
        }, 0, ArmyPointOrderUsesTouch ? 44 : 33, false, Icon(icon));
        button.Name = "ArmyAuto" + order;
        button.FocusMode = FocusModeEnum.All;
        button.ClipText = true;
        button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        ArmyCommandTip(button, name, help);
        _armyOrderButtons[order] = button;
        parent.AddChild(button);
    }

    private void AddStanceButton(Container parent, string caption, ArmyStance stance, string help)
    {
        var icon = stance switch
        {
            ArmyStance.Cautious => "stance_cautious",
            ArmyStance.Aggressive => "stance_aggressive",
            ArmyStance.LastStand => "stance_cautious",
            ArmyStance.ForceAttack => "stance_aggressive",
            _ => "stability"
        };
        var button = ArmyIconButton(caption, () => IssueArmyStance(stance), 96, ArmyCommandHeight, false, icon);
        button.AddThemeFontSizeOverride("font_size", Ui.ChromeText(14));
        button.AddThemeConstantOverride("icon_max_width", 20);
        button.Name = "ArmyStance" + stance;
        button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        Tip(button, help);
        _armyStanceButtons[stance] = button;
        parent.AddChild(button);
    }

    private static void ArmyCommandTip(Button button, string heading, string help)
    {
        Tip(button, help);
        button.SetMeta("loc_tip_heading", heading);
        button.TooltipText = Ui.Tip(Tr(heading) + "\n" + Tr(help));
        button.SetMeta(LocTipAppliedMeta, button.TooltipText);
    }


    private void RefreshArmyTapOrder()
    {
        if (!IsInstanceValid(_armyTapOrder)) return;
        var armed = StripPointArmed || _globe.TouchAdapter?.ActiveMode == Platform.TouchTapMode.Order;
        _stripMoreButton.Visible = _armyStripMode == ArmyStripMode.Direct && !armed;
        _armyTapOrder.Text = Tr(armed ? "army.strip.cancel" : "army.strip.move");
        _armyTapOrder.AccessibilityName = _armyTapOrder.Text;
        StyleButton(_armyTapOrder, !armed);
        if (_armyStripMode == ArmyStripMode.Direct && _drawFeedback is not null)
        {
            _drawFeedback.Text = armed ? Tr(_pointIntent switch
            {
                PointIntent.Support => "army.strip.support",
                PointIntent.Redeploy => "army.strip.rail",
                _ => "army.strip.move_hint"
            }) : _activePlans + _preparedPlans > 0 && _stripRecipients.Count > 0
                ? PlanExecutionStatus() : Tr("army.strip.orders");
            _drawFeedback.TooltipText = _drawFeedback.Text;
        }
    }

    private void SetArmyPanelVisible(bool visible)
    {
        if (visible && _resourceAtlasPanel is not null) _resourceAtlasPanel.Visible = false;
        if (!visible)
        {
            RestoreOrderChrome();
            _armyRosterCollapsed = false;
            _stripRecipients.Clear();
            LeaveArmyOrderMode();
        }
        if (_armyPanel is null) return;
        _armyPanel.Visible = visible;
        if (!visible)
        {
            _armyRosterRows.Clear();
            _rosterOrder = Array.Empty<Army>();
            _rosterInput = Array.Empty<(Army, string)>();
            RefreshPlanningBar();
        }
    }

    // A vanished division can still have the player's nation and its old ID.
    // Compare object identity under the caller's campaign read. Intersect the
    // requested references in one pass, without indexing or copying the world.
    private void PruneArmySelection(bool observing)
    {
        if (_selectedArmies.Count == 0 && _selectedArmy is null) return;
        HashSet<Army> present = null;
        if (_selectedArmies.Count > 1)
        {
            present = new HashSet<Army>(_selectedArmies, ReferenceEqualityComparer.Instance);
            if (_selectedArmy is not null) present.Add(_selectedArmy);
            present.IntersectWith(_campaign.Armies);
        }
        bool IsLive(Army army) => army is not null &&
            (observing || ArmyInteraction.CanSelect(_campaign, army)) &&
            (present?.Contains(army) ?? _campaign.Armies.Contains(army));

        var removed = _selectedArmies.RemoveAll(army => !IsLive(army));
        var leadGone = _selectedArmy is not null && !IsLive(_selectedArmy);
        if (leadGone) _selectedArmy = _selectedArmies.FirstOrDefault();
        if (removed > 0 || leadGone) _globe.SelectArmies(_selectedArmies.Select(army => army.Id));
    }

    private void RefreshArmyPanel()
    {
        if (_armyPanel is null || _campaign is null) return;
        var timing = ArmyPickSample.Current;
        if (timing is not null) timing.PanelStart = Time.GetTicksUsec();
        var player = _campaign.Player;
        bool observing = ObserverUiRules.IsObserving(_campaign, _observerMode);
        PruneArmySelection(observing);
        var divisions = _selectedArmies.Count > 0 ? _selectedArmies : new List<Army>();
        if (divisions.Count == 0 && _selectedArmy is not null) divisions.Add(_selectedArmy);
        bool book = _armyCommandTabs.CurrentTab == _armyDoctrineTab;
        if (_rosterChoiceSource is not null && (book || observing || !RosterChoiceCurrent())) ResetRosterChoice();
        if (!CanShowArmySelection(divisions, book, player)) return;
        SetArmyPanelVisible(true);
        var owner = divisions.Count == 0 ? null : _campaign.NationById(divisions[0].NationId);
        bool mine = !observing && player is not null && owner == player;
        if (book) RefreshArmyDoctrineBook(player ?? owner ?? ObserverUiRules.DefaultObservedNation(_campaign));
        UpdateRosterChoice(mine, divisions.Count);
        if (divisions.Count == 0)
        {
            ArrangeArmyWorkspace(0);
            _armyCommandFlag.Visible = false;
            _armyPanelTitle.Text = Tr("DOCTRINES");
            _armyPanelCount.Text = player?.DisplayName ?? "";
            return;
        }
        RefreshArmyBanner(divisions, owner, mine);
        if (timing is not null) timing.Header = Time.GetTicksUsec();
        RefreshArmyReadinessStrip(divisions);
        if (timing is not null) timing.Readiness = Time.GetTicksUsec();
        ArrangeArmyWorkspace(divisions.Count);
        if (_armyTypes.IsVisibleInTree()) RefreshComposition(divisions, mine);
        if (timing is not null) timing.Composition = Time.GetTicksUsec();
        // Keep the roster mounted and current on every tab. Hiding just the scroll
        // inside its expanding frame used to leave a large black panel on Doctrines.
        RefreshRoster(divisions, mine);
        if (timing is not null) timing.Roster = Time.GetTicksUsec();
        if (_armyOrderDetails.IsVisibleInTree())
        {
            RefreshAssaultReadiness(divisions);
            RefreshDivisionBrief(mine);
        }
        if (timing is not null) timing.Assault = Time.GetTicksUsec();
        RefreshArmyActions(divisions, player, mine, timing);
    }

    private bool CanShowArmySelection(List<Army> divisions, bool book, Nation player)
    {
        if (divisions.Count == 0 && (!book || player is null))
        {
            SetArmyPanelVisible(false);
            return false;
        }
        bool matches = StripSelectionMatches();
        if (!matches)
        {
            _armyRosterCollapsed = false;
            LeaveArmyOrderMode();
        }
        if (book) _armyRosterCollapsed = false;
        if (!_armyRosterCollapsed && !InterfaceInteractionGuard.Busy(_armyPanel)) return true;
        if (_armyRosterCollapsed && _armyStripMode == ArmyStripMode.More)
            RefreshReturnHome(divisions, matches);
        RefreshPlanningBar();
        return false;
    }

    private void RefreshArmyDoctrineBook(Nation nation)
    {
        if (nation is null || _armyDoctrineRows is null) return;
        var state = DoctrinePresentation(nation);
        if (_armyDoctrineDay == _campaign.ElapsedDays && _armyDoctrineState == state) return;
        _armyDoctrineDay = _campaign.ElapsedDays;
        _armyDoctrineState = state;
        ClearPolicyRows(_armyDoctrineRows);
        ShowDoctrineWorkspace(nation, _armyDoctrineRows);
    }

    private void RefreshArmyBanner(List<Army> divisions, Nation owner, bool mine)
    {
        var canMergeHq = mine && divisions.Count >= 2;
        _armyHalf.Disabled = !mine;
        _armyMergeHqButton.Disabled = !canMergeHq;
        _armyMergeHqButton.TooltipText = Ui.Tip(Tr(canMergeHq ? "shell.ws.army.merge_hq_tip" : "shell.ws.army.merge_hq_refusal"));

        foreach (var button in _armyCaptionIconButtons) ReserveArmyIconSpace(button);

        var lead = divisions[0];
        var group = _campaign.ArmyGroups.FirstOrDefault(candidate => candidate.Id == lead.ArmyGroupId);
        long strength = 0;
        var headquarters = new HashSet<int>();
        foreach (var unit in divisions)
        {
            strength += unit.Personnel;
            if (unit.ArmyGroupId >= 0) headquarters.Add(unit.ArmyGroupId);
        }
        bool oneGroup = group is not null && divisions.All(unit => unit.ArmyGroupId == group.Id);
        _armyCommandFlag.Visible = owner is not null;
        if (owner is not null)
        {
            SetFlag(_armyCommandFlag, owner.Tag, 22);
            _armyCommandFlag.TooltipText = owner.DisplayName;
        }
        _armyPanelTitle.Text = divisions.Count == 1 ? RosterDisplayName(lead) : oneGroup
            ? ArmyGroupNames.Display(group) : owner?.DisplayName ?? Tr("Army");
        _armyPanelTitle.TooltipText = _armyPanelTitle.Text;
        _armyPanelTitle.MouseFilter = MouseFilterEnum.Pass;
        _armyPanelSubtitle.Text = divisions.Count == 1
            ? OneLineSummary(divisions[0])
            : Simulation.Loc.Format("{0} · {1:N0} men · {2:N0} headquarters",
                oneGroup ? CommanderCaption(group) : _armyPanelTitle.Text, strength.ToString("N0", Loc.InterfaceCulture),
                headquarters.Count.ToString("N0", Loc.InterfaceCulture));
        if (SeaLiftCaption(divisions[0]) is { Length: > 0 } crossing) _armyPanelSubtitle.Text = crossing + " · " + _armyPanelSubtitle.Text;
        if (Simulation.StrandedGarrisons.SelectionLine(_campaign, divisions) is { Length: > 0 } pocket) _armyPanelSubtitle.Text = pocket + " · " + _armyPanelSubtitle.Text;
        _armyPanelSubtitle.TooltipText = Ui.Tip(_armyPanelSubtitle.Text + "\n" + CommanderCaption(group) + (group is null ? "" :
            "\n" + Tr(Simulation.Generals.Trait(group.CommanderTrait).Description) + "\n" + Tr("Every commander, and relieving one: Military → Generals.")));
        _armyPanelCount.Text = Loc.Format("army.workspace.count", divisions.Count.ToString("N0", Loc.InterfaceCulture), Fmt.People(strength));
        _armyPanelCount.AccessibilityName = _armyPanelCount.Text;
        _armyRosterHint.Text = Tr("army.roster.hint");
        _armyRosterHint.TooltipText = Tr("Click a division to command it alone · Ctrl+click to add or remove · double-click to take every division of the same template");
    }

    private void RefreshArmyActions(List<Army> divisions, Nation player, bool mine, ArmyPickSample timing)
    {
        if (IsInstanceValid(_armyNuclearStrikeButton))
            _armyNuclearStrikeButton.Visible = mine &&
                                               NuclearPosture.Active(_campaign) && NuclearPosture.IsHolder(_campaign, player);
        if (timing is not null) timing.Hints = Time.GetTicksUsec();
        foreach (var (order, button) in _armyOrderButtons) { button.Disabled = !mine; StyleButton(button, mine && divisions.All(army => army.OrderKind == order)); }
        if (timing is not null) timing.Orders = Time.GetTicksUsec();
        foreach (var (stance, button) in _armyStanceButtons) { button.Disabled = !mine; StyleButton(button, mine && divisions.All(army => army.Stance == stance)); }
        if (timing is not null) timing.Stances = Time.GetTicksUsec();
        ApplyArmyPriorityButtonStates();
        if (timing is not null) timing.Priorities = Time.GetTicksUsec();
        foreach (var button in _armyPriorityButtons.Values) button.Disabled = !mine;
        RefreshPlanningBar();
        if (timing is not null) timing.PanelEnd = Time.GetTicksUsec();
    }

    private void OpenTacticalNuclearFromArmyPanel()
    {
        if (_campaign?.Player is not { } player) return;
        var lead = _selectedArmy ?? _selectedArmies.FirstOrDefault();
        if (lead is null)
        {
            OpenNuclearStrikeReview(false);
            return;
        }

        var owner = _campaign.NationById(lead.NationId);
        if (owner is not null && owner.Id != player.Id)
        {
            var region = NuclearTargetingHelper.ResolveProvinceRegion(_campaign, lead.ProvinceId);
            OpenNuclearStrikeReview(false, owner, region, lead);
            return;
        }

        // Player army selected: find any war opponent army in the same battle/province or closest active target.
        var enemyArmy = _campaign.Armies.FirstOrDefault(a =>
            a.NationId != player.Id && a.ProvinceId == lead.ProvinceId &&
            NuclearTargetingHelper.IsAtWarWith(_campaign, player.Id, a.NationId));
        var enemyNation = enemyArmy is not null
            ? _campaign.NationById(enemyArmy.NationId)
            : NuclearPosture.Targets(_campaign, player).FirstOrDefault();
        var enemyRegion = enemyArmy is not null
            ? NuclearTargetingHelper.ResolveProvinceRegion(_campaign, enemyArmy.ProvinceId)
            : null;
        OpenNuclearStrikeReview(false, enemyNation, enemyRegion, enemyArmy);
    }
}
