using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// State Affairs: everything the player can actually change about their own country.
///
/// All of this used to live in the ledger, behind its tabs, which put most of the running
/// of a country inside a screen whose name promises statistics. A player looking for the
/// tax rate had no reason to open a page of charts, and a player reading the charts kept
/// finding sliders that changed the world underneath them.
///
/// So they are apart now, and the split is along a line that means something: the ledger
/// reports, State Affairs governs. Nothing here is read-only, and nothing here is about
/// another country - the ledger will happily show you Brazil, and no screen in this game
/// will let you set the Brazilian tax rate.
/// </summary>
public partial class DealOrForceGame
{
    private Control _stateAffairsLayer = null!;
    private Label _stateAffairsTitle = null!;
    private Label _stateAffairsSummary = null!;
    private bool _updatingStateAffairs;
    private int _stateAffairsRefreshVersion;

    private Label _stateFiscalFeedback = null!;
    private HBoxContainer _stateBudgetControls = null!;
    private HBoxContainer _stateCabinetControls = null!;
    private Label _stateBudgetLine = null!;
    private OptionButton _stateBuildingPicker = null!;
    private OptionButton _stateRegionPicker = null!;
    private Label _stateConstructionQueue = null!;
    private VBoxContainer _stateConstructionRows = null!;
    private int _stateRegionListNationId = -1;
    private Label _stateGovernanceFeedback = null!;
    private readonly Dictionary<GovernmentFocus, Button> _stateFocusButtons = new();

    /// <summary>
    /// A slider for every budget line the data declares, and nothing built by hand.
    ///
    /// Four of them used to have controls of their own in two other sections, which made
    /// income tax look like a different kind of thing from the five taxes beside it. They
    /// are twelve rows of one file and they are twelve rows of one screen. A line a mod
    /// adds gets its slider here for free, which is the whole point of the budget being
    /// a file.
    /// </summary>
    private readonly Dictionary<string, HSlider> _policySliders = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Label> _policyReadings = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Label> _policyCaptions = new(StringComparer.OrdinalIgnoreCase);
    private Label _spendingGuide;
    private TreasuryHoldView _stateTreasuryHold;
    private (string Era, int Revision) _institutionLabels;
    private const string ModernSpendingGuide = "Everything the state buys. Soldiers, transfers and health are felt this year; roads and " +
        "laboratories are felt in ten. Hover any row to see what it costs and what it buys.";
    private VBoxContainer _policyRevenueControls = null!;
    private VBoxContainer _policyExpenseControls = null!;
    private Label _policyFeedback = null!;
    private Label _policyCollection = null!;

    private void BuildStateAffairsInterface()
    {
        _stateAffairsLayer = FullLayer("StateAffairs");
        _stateAffairsLayer.Visible = false;
        _hudLayer.AddChild(_stateAffairsLayer);

        var shade = new ColorRect
        {
            Color = Ui.Colour("surface.overlay"),
            MouseFilter = MouseFilterEnum.Stop
        };
        shade.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _stateAffairsLayer.AddChild(shade);

        var panel = TexturedPanel(_stateAffairsLayer); panel.Name = "StateAffairsPanel";
        _stateAffairsMainPanel = panel;
        _stateAffairsLayer.Hidden += HidePoliticalCareers;
        Ui.Place(panel, "modal.ledger");

        var rows = ScrollablePanelRows(panel, 22, 16, 10);
        var toLedger = ActionButton("Open the ledger", () =>
        {
            CloseStateAffairs();
            OpenLedger();
        }, 148, 32);
        toLedger.TooltipText = Ui.Tip(Tr("The figures behind these decisions: charts, history and rankings, for any country."));
        var debt = ActionButton("Public debt", OpenSovereignFinance, 0, 32);
        debt.Name = "BudgetOpenSovereignFinance";
        debt.TooltipText = Ui.Tip(Tr("Cash, borrowing, overdue bills and restructuring in one financial workspace."));
        var toLaws = ActionButton("Laws", () =>
        {
            CloseStateAffairs();
            OpenScreen("Laws");
        }, 0, 32, iconPath: "res://game/gfx/interface/icons/icon_laws.png");
        _stateStaffHeaderButton = ActionButton(Loc.Get("shell.tab_staff"), () =>
        {
            _stateStaffExpanded = !_stateStaffExpanded;
            _stateStaffRows.Visible = _stateStaffExpanded;
            ApplyLedgerButtonState(_stateStaffHeaderButton, _stateStaffExpanded);
            if (_stateStaffExpanded && ObserverUiRules.ResolveInspectedNation(_campaign, _selectedNation, preferLanded: true) is { } nation)
                RefreshStateAffairsStaff(nation);
        }, 0, 32, iconPath: "res://game/gfx/interface/icons/icon_government.png");
        _stateStaffHeaderButton.Name = "StateAffairsOpenStaff";
        var head = ScreenHeader(rows, "State affairs",
            "What the country raised, what it spent, and every lever that decides both.",
            false, _stateStaffHeaderButton, toLedger, debt, toLaws, HandbookButton("budget"), ActionButton("×", CloseStateAffairs, 38, 32));
        _stateAffairsTitle = HeaderTitle(head);

        _stateAffairsSummary = Title("", 13, Ui.Colour("text.body_soft"));
        _stateAffairsSummary.CustomMinimumSize = new Vector2(0, 52);
        rows.AddChild(_stateAffairsSummary);
        BuildStateDetails(rows);

        StateSection(rows, "THE STAFF",
            "shell.staff_subtitle");
        _stateStaffRows = new VBoxContainer { Name = "StateAffairsStaffSection", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _stateStaffMask = -1;
        _stateStaffRows.AddThemeConstantOverride("separation", 6);
        rows.AddChild(_stateStaffRows);

        StateSection(rows, "THE WEEK'S BUDGET",
            "What the country raised, what it spent, and every lever that decides both.");

        // Who is running it. Above the levers rather than below them, because it is the
        // question of whether a player is going to touch the levers at all. The words are the
        // staff panel's own entry: one switch, one description, wherever it is shown.
        var treasury = StaffPortfolio(Delegation.Budget);
        _budgetDelegated = new CheckButton { Name = "BudgetMinistry", Text = Tr(treasury.Off) };
        _budgetDelegated.Toggled += OnBudgetDelegationToggled;
        AddStaffSwitch(rows, _budgetDelegated, "Ministry", Delegation.Budget, treasury.Tooltip, StaffCampaignSource);
        // And what it did with them, beside the levers it moved.
        _treasuryReport = Title("", 12, Ui.Colour("text.accent_dim"));
        _treasuryReport.Name = "TreasuryReport";
        _treasuryReport.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _treasuryReport.Visible = false;
        rows.AddChild(_treasuryReport);

        BuildStateControls(rows);
    }

    private CheckButton _budgetDelegated;
    private Label _treasuryReport;
    private Button _stateStaffHeaderButton = null!;
    private VBoxContainer _stateStaffRows = null!;
    private bool _stateStaffExpanded = true;
    private int _stateStaffMask = -1;
    private string _stateStaffLang = "";

    private void RefreshStateAffairsStaff(Nation nation)
    {
        if (_stateStaffRows is null || nation is null) return;
        var readOnly = ObserverUiRules.IsObserving(_campaign, _observerMode) || _campaign?.Player != nation ||
            !Delegation.MayChange(_campaign);
        var mask = readOnly ? 1 << 20 : 0;
        var active = 0;
        for (var i = 0; i < StaffPortfolios.Length; i++)
        {
            if (Delegation.Holds(nation, StaffPortfolios[i].Portfolio))
            {
                mask |= 1 << i;
                active++;
            }
        }
        if (IsInstanceValid(_stateStaffHeaderButton))
        {
            _stateStaffHeaderButton.Text = Loc.Format("shell.staff_active_fmt", active, StaffPortfolios.Length);
        }
        var lang = HistoricalFinance.UsesMint(_campaign) ? Loc.Language + "/mint" : Loc.Language;
        if (_stateStaffMask == mask && _stateStaffLang == lang) return;
        ApplyLedgerButtonState(_stateStaffHeaderButton, _stateStaffExpanded);
        _stateStaffRows.Visible = _stateStaffExpanded;
        if (!_stateStaffExpanded) return;
        _stateStaffMask = mask;
        _stateStaffLang = lang;

        ClearRuntimeChildren(_stateStaffRows);

        var allHeld = active == StaffPortfolios.Length;
        var notice = StaffNotice(_campaign, allHeld);
        if (notice.Length > 0) _stateStaffRows.AddChild(Title(notice, 12, Ui.Colour("state.warning")));
        var master = ActionButton(
            allHeld ? "Take everything back" : "Hand everything to the staff",
            () => SetAllStaffDelegations(!allHeld),
            0, StaffHeight);
        master.Name = "StateStaffToggleAll";
        master.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        master.Disabled = readOnly;
        master.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        master.TooltipText = Ui.Tip(Tr("Every portfolio below at once. Each can still be taken back on its own."));
        _stateStaffRows.AddChild(master);

        var grid = new GridContainer { Columns = 2, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        grid.AddThemeConstantOverride("h_separation", 10);
        grid.AddThemeConstantOverride("v_separation", 4);
        _stateStaffRows.AddChild(grid);
        foreach (var (portfolio, on, off, tooltip) in StaffPortfolios)
        {
            var held = Delegation.Holds(nation, portfolio);
            var toggle = new CheckButton
            {
                Name = "StateStaff_" + portfolio,
                Disabled = readOnly,
                Text = Tr(held ? on : off),
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                AutowrapMode = TextServer.AutowrapMode.WordSmart
            };
            toggle.SetPressedNoSignal(held);
            var captured = portfolio;
            toggle.Toggled += delegated => DelegatePortfolio(captured, delegated);
            AddStaffSwitch(grid, toggle, "StateStaff", portfolio, tooltip, StaffCampaignSource);
        }
    }

    private void OnBudgetDelegationToggled(bool delegated)
    {
        if (ObserverUiRules.IsObserving(_campaign, _observerMode)) return;
        DelegatePortfolio(Delegation.Budget, delegated);
    }

    /// <summary>A heading and a sentence saying what the controls under it are for.</summary>
    private Label StateSection(VBoxContainer rows, string heading, string explanation)
    {
        SectionRule(rows, heading);
        var note = Title(explanation, 11, Ui.Colour("text.caption"));
        note.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        rows.AddChild(note);
        FoldOnShortCanvas(note);
        return note;
    }

    private void OpenStateAffairs()
    {
        // Keep the controls between visits, but never carry over the open detail pane.
        EnsureScreen("state_affairs", BuildStateAffairsInterface);
        if (!_stateAffairsLayer.Visible) CollapseStateDetails();
        MarkFirstStep("budget");
        _openScreen = "State Affairs";
        _sidePanel.Visible = false;
        // Raising the new shell can synchronously refresh the workspace. Keep an
        // explicit fallback for shells which only change its visibility.
        var beforeRaise = _stateAffairsRefreshVersion;
        RaiseWorkspaceLayer(_stateAffairsLayer);
        UpdateScreenButtons();
        if (_stateAffairsRefreshVersion == beforeRaise) RefreshStateAffairs();
    }

    private void CloseStateAffairs()
    {
        if (_stateAffairsLayer is null) return;
        _stateAffairsLayer.Visible = false;
        CollapseStateDetails();
        if (_openScreen == "State Affairs") _openScreen = "";
        UpdateScreenButtons();
    }

    /// <summary>
    /// One line of the construction picker, in the player's language.
    ///
    /// Written by a method rather than inline because a dropdown's items are the one part of
    /// this interface the language refresh cannot reach: every Label carries the key it was
    /// built from and is re-translated when the language changes, and an OptionButton item
    /// carries nothing. The list is rewritten on every refresh instead, which is cheap - the
    /// picker has seventeen rows - and is the only thing that keeps "Agricultural complex"
    /// from sitting in the middle of a Russian screen.
    /// </summary>
    private string BuildingPickerItem(BuildingKind kind, Nation nation, ScenarioState state)
    {
        var definition = BuildingCatalog.Get(kind);
        return Simulation.Loc.Format("{0} · {1}",
            Simulation.Loc.Get(definition.Name), Fmt.Money(ConstructionCost.Of(_campaign, nation, state, kind)));
    }

    /// <summary>Put the picker back into the player's language, keeping what was chosen.</summary>
    private void RefreshBuildingPicker() => UpdateBuildingPrices(
        _stateAffairsLayer is { Visible: true }
            ? ObserverUiRules.ResolveInspectedNation(_campaign, _selectedNation, preferLanded: true) : null);

    private void UpdateBuildingPrices(Nation nation)
    {
        if (_stateBuildingPicker is null || nation is null) return;
        var state = _stateRegionPicker is { Selected: >= 0 }
            ? _campaign.StateByMapIndex((int)_stateRegionPicker.GetItemMetadata(_stateRegionPicker.Selected)) : null;
        for (var index = 0; index < _stateBuildingPicker.ItemCount; index++)
        {
            var kind = (BuildingKind)(int)_stateBuildingPicker.GetItemMetadata(index);
            var wanted = BuildingPickerItem(kind, nation, state);
            if (kind == BuildingKind.Shipyard)
            {
                var yard = BuildingEraPresentation.ShipyardPreview(_campaign, state, kind);
                if (yard.Output.Length > 0) wanted += " · " + yard.Output;
                var text = Simulation.Loc.Get(BuildingCatalog.Get(kind).Description);
                _stateBuildingPicker.SetItemTooltip(index, yard.Detail.Length > 0 ? text + "\n" + yard.Detail : text);
            }
            if (_stateBuildingPicker.GetItemText(index) != wanted)
                _stateBuildingPicker.SetItemText(index, wanted);
        }
    }

    private void RefreshStateAffairs()
    {
        if (_stateAffairsLayer is not { Visible: true } || _updatingStateAffairs) return;
        _stateAffairsRefreshVersion++;
        _updatingStateAffairs = true;
        try { RefreshStateAffairsContent(); }
        finally { _updatingStateAffairs = false; }
    }

    private void RefreshStateAffairsContent()
    {
        if (_careersPanel is { Visible: true })
        {
            RefreshPoliticalCareers();
            return;
        }
        var observing = ObserverUiRules.IsObserving(_campaign, _observerMode);
        if (_budgetDelegated is not null)
        {
            _budgetDelegated.Disabled = observing || _campaign?.Player is null || !Delegation.MayChange(_campaign);
            if (_campaign?.Player is { } governing)
            {
                var held = Delegation.Holds(governing, Delegation.Budget);
                var treasury = StaffPortfolio(Delegation.Budget);
                _budgetDelegated.SetPressedNoSignal(held);
                _budgetDelegated.Text = StaffSwitchCaption(_campaign, held, treasury);
                if (_treasuryReport is not null)
                {
                    _treasuryReport.Text = MinistryReports.Treasury(governing, _campaign, showHolds: !observing);
                    _treasuryReport.Visible = _treasuryReport.Text.Length > 0;
                }
            }
        }

        var nation = ObserverUiRules.ResolveInspectedNation(_campaign, _selectedNation, preferLanded: true);
        if (nation is null) { CloseStateAffairs(); return; }
        RefreshStateAffairsStaff(nation);

        _stateAffairsTitle.Text = Simulation.Loc.Format("State affairs · {0}", nation.DisplayName);
        var summary =
            Simulation.Loc.Format("Treasury {0} · public debt {1} · balance {2} a week · stability {3:P0} · standard of living {4:P0}",
                Fmt.Money(nation.Treasury), Fmt.Money(SovereignFinance.Outstanding(nation)), Fmt.MoneyDelta(nation.WeeklyBalance), nation.Stability, nation.StandardOfLiving);
        var (bAnnual, dAnnual, _, vitalStatus) = HouseholdEconomy.NationalVitalSummary(_campaign, nation);
        summary += "\n" + Simulation.Loc.Format(
            "Demography: {0} · Pop {1} · Births {2:P1} · Deaths {3:P1} · Migration {4}",
            Simulation.Loc.Get(vitalStatus),
            Fmt.PeopleExact(nation.Population),
            bAnnual,
            dAnnual,
            (nation.ReviewNetMigration >= 0 ? "+" : "−") + Fmt.PeopleExact(Math.Abs(nation.ReviewNetMigration)));
        _stateAffairsSummary.TooltipText = Ui.Tip(DemographicCycle.Explain(_campaign, nation, vitalStatus));
        var spirits = DescribeModifiers(nation);
        _stateAffairsSummary.Text = string.IsNullOrEmpty(spirits) ? summary : summary + "\n" + spirits;

        _stateBudgetControls.Visible = true;
        _stateCabinetControls.Visible = true;

        RefreshCentralBank(nation);
        RefreshPolicyRates(nation);
        RefreshStateDetails(nation);
        RefreshIdentity(nation);
        RefreshAddress(nation);

        RefreshStateBudget(nation);
        foreach (var (focus, button) in _stateFocusButtons)
            ApplyLedgerButtonState(button, focus == nation.GovernmentFocus);
        _stateGovernanceFeedback.Text = Simulation.Loc.Format("{0} · welfare {1:P1} · education {2:P1}", GovernmentFocusRules.Name(nation.GovernmentFocus), nation.WelfareSpending, nation.EducationSpending);
    }

    /// <summary>
    /// The economy screen: what the state takes, what it spends, and what it is building.
    ///
    /// It held one slider and a wrapped sentence before. The construction half is the part
    /// the game was already promising - the strategic outliner says "open Economy to queue
    /// a project" and there was nothing on the screen to queue one with.
    /// </summary>
    private void BuildStateBudget(VBoxContainer rows)
    {
        // What the week actually came to. One line, and the first thing on the screen,
        // because it is the answer to the question anybody opens a budget to ask.
        _stateBudgetLine = RowLabel("", 13, Ui.Colour("text.body_soft"));
        _stateBudgetLine.TooltipText = Ui.Tip(Tr("The treasury is what the country has; the balance is what " +
            "this week added to it or took out of it. Both settle once an economic week, so a slider " +
            "moved now shows up here at the next one."));
        rows.AddChild(_stateBudgetLine);
        _stateFiscalFeedback = RowLabel("", 11, Ui.Colour("text.accent_dim"));
        rows.AddChild(_stateFiscalFeedback);
    }

    /// <summary>
    /// The building queue, which is a queue rather than a policy and so goes at the end with
    /// the other things a player sets up once and leaves running.
    /// </summary>
    private void BuildConstructionControls(VBoxContainer rows)
    {
        _stateBudgetControls = new HBoxContainer { Visible = false };
        _stateBudgetControls.AddThemeConstantOverride("separation", 22);
        rows.AddChild(_stateBudgetControls);

        var construction = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        construction.AddThemeConstantOverride("separation", 4);
        _stateBudgetControls.AddChild(construction);

        var order = new HBoxContainer();
        order.AddThemeConstantOverride("separation", 7);
        construction.AddChild(order);

        _stateBuildingPicker = new OptionButton { CustomMinimumSize = new Vector2(230, 30) };
        foreach (var kind in BuildingCatalog.All)
        {
            var definition = BuildingCatalog.Get(kind);
            // Prices are resolved by the first refresh, after the inspected nation is known.
            _stateBuildingPicker.AddItem(Simulation.Loc.Get(definition.Name));
            _stateBuildingPicker.SetItemMetadata(_stateBuildingPicker.ItemCount - 1, (int)kind);
            _stateBuildingPicker.SetItemTooltip(_stateBuildingPicker.ItemCount - 1,
                Waterfront.NeedsWater(kind)
                    ? Simulation.Loc.Get(definition.Description) + "\n\n" +
                      Tr("Needs a coast, a lake or a navigable river. On inland water it is worth less.")
                    : Simulation.Loc.Get(definition.Description));
        }
        order.AddChild(_stateBuildingPicker);

        _stateRegionPicker = new OptionButton { CustomMinimumSize = new Vector2(180, 30) };
        _stateRegionPicker.ItemSelected += _ => RefreshBuildingPicker();
        order.AddChild(_stateRegionPicker);

        order.AddChild(ActionButton("Queue", OnStateQueueConstruction, 88, 30));

        _stateConstructionQueue = Title("", 11, Ui.Colour("text.body_soft"));
        _stateConstructionQueue.CustomMinimumSize = new Vector2(0, 18);
        _stateConstructionQueue.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        construction.AddChild(_stateConstructionQueue);

        // One row per site, each with a way out of it. The queue used to be a single line
        // of text listing four of twelve projects, which told a player what was running and
        // gave them nothing to do about it - and with twelve slots and no way to clear one,
        // a wrong order was permanent.
        _stateConstructionRows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _stateConstructionRows.AddThemeConstantOverride("separation", 2);
        construction.AddChild(_stateConstructionRows);
    }
    private void BuildStateControls(VBoxContainer rows)
    {
        // The order is the order somebody works in.
        BuildStateBudget(rows);
        BuildPolicyRates(rows);
        BuildIdentityControls(rows);
        BuildAddressControls(rows);

        // Trade moved to its own screen: policy, instructions, the market and the partners
        // belong together, and a country's dealings with the world are not a sub-paragraph
        // of its dealings with itself. The controls live in TradeScreenUI now.

        StateSection(rows, "THE CABINET",
            "What the government is for this year. One priority at a time, each with a weekly cost and a " +
            "systemic effect - and every other government in the world is choosing from the same list.");
        _stateCabinetControls = new HBoxContainer
        {
            Visible = false,
            CustomMinimumSize = new Vector2(0, 38),
            SizeFlagsVertical = SizeFlags.ShrinkCenter
        };
        _stateCabinetControls.AddThemeConstantOverride("separation", 7);
        rows.AddChild(_stateCabinetControls);
        var cabinetCaption = Title("CABINET", 12, Ui.Colour("text.caption"));
        cabinetCaption.CustomMinimumSize = new Vector2(78, 0);
        cabinetCaption.VerticalAlignment = VerticalAlignment.Center;
        _stateCabinetControls.AddChild(cabinetCaption);
        foreach (var focus in Simulation.GovernmentFocusCatalog.All)
            AddGovernmentFocusButton(GovernmentFocusRules.ShortName(focus), focus);
        _stateGovernanceFeedback = Title("", 11, Ui.Colour("text.accent_dim"));
        _stateGovernanceFeedback.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _stateCabinetControls.AddChild(_stateGovernanceFeedback);

        StateSection(rows, "CONSTRUCTION",
            "Sites the country has open. A project draws on the treasury, on materials and on " +
            "construction capacity for as long as it runs, and twelve may run at once.");
        BuildConstructionControls(rows);
    }

    /// <summary>
    /// Everything else a government raises and spends, straight out of `common/budget`.
    ///
    /// Nothing here names a tax. The screen asks the catalogue what lines exist, skips the
    /// four that already have controls of their own further up, and builds a slider for
    /// each of the rest - which means a mod that adds a wealth tax gets a wealth tax slider,
    /// with its own name, its own limits and its own explanation, without touching this
    /// file. That is the difference between a game with a budget in it and a game whose
    /// budget is data.
    /// </summary>
    private void BuildPolicyRates(VBoxContainer rows)
    {
        // First, because it is the one lever on this screen that is not a tax and not a
        // budget - and because the rate it shows is what everything below is borrowed at.
        BuildCentralBank(rows);

        var zeroRow = new HFlowContainer { Name = "ZeroBudgetRow" };
        zeroRow.AddThemeConstantOverride("h_separation", 8);
        zeroRow.AddThemeConstantOverride("v_separation", 4);
        rows.AddChild(zeroRow);
        var zeroTaxBtn = ActionButton("Balance to zero (taxes)", () => ExecuteZeroBudgetAction(adjustTaxes: true), 210, 30);
        zeroTaxBtn.Name = "BalanceToZeroTaxes";
        Tip(zeroTaxBtn, "Adjust tax rates smoothly to bring the weekly budget as close to zero as possible (Ctrl+Z undoes).");
        zeroRow.AddChild(zeroTaxBtn);
        var zeroSpendBtn = ActionButton("Balance to zero (spending)", () => ExecuteZeroBudgetAction(adjustTaxes: false), 230, 30);
        zeroSpendBtn.Name = "BalanceToZeroSpending";
        Tip(zeroSpendBtn, "Adjust spending lines smoothly to bring the weekly budget as close to zero as possible (Ctrl+Z undoes).");
        zeroRow.AddChild(zeroSpendBtn);

        StateSection(rows, "REVENUE",
            "Everything the state levies. Each one raises money and costs something else - investment, " +
            "living standards, or the patience of the people paying - and all of them are charged " +
            "against the same week's output, so stacking them collects less than the sum. Hover any " +
            "row to see what it is worth and what it is doing.");
        _policyRevenueControls = new VBoxContainer { Visible = false };
        _policyRevenueControls.AddThemeConstantOverride("separation", 3);
        rows.AddChild(_policyRevenueControls);
        _policyCollection = RowLabel("", 11, Ui.Colour("state.negative"));
        _policyCollection.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _policyCollection.Visible = false;
        rows.AddChild(_policyCollection);

        _spendingGuide = StateSection(rows, "SPENDING", ModernSpendingGuide);
        _institutionLabels = default;
        _policyExpenseControls = new VBoxContainer { Visible = false };
        _policyExpenseControls.AddThemeConstantOverride("separation", 3);
        rows.AddChild(_policyExpenseControls);

        _policyFeedback = RowLabel("", 11, Ui.Colour("text.accent_dim"));
        rows.AddChild(_policyFeedback);

        float revenueMax = 0, expenseMax = 0;
        foreach (var line in Simulation.BudgetCore.FiscalLines)
        {
            if (line.Side == BudgetSide.Revenue) revenueMax = MathF.Max(revenueMax, line.Maximum);
            else expenseMax = MathF.Max(expenseMax, line.Maximum);
        }
        foreach (var line in Simulation.BudgetCore.FiscalLines)
            AddPolicySlider(line, line.Side == BudgetSide.Revenue ? revenueMax : expenseMax);
        _stateTreasuryHold = new TreasuryHoldView(_policyExpenseControls, null,
            () => ObserverUiRules.CanIssuePlayerOrders(_campaign, _observerMode) ? _campaign : null, RefreshStateAffairs);
    }

    private void AddPolicySlider(Simulation.BudgetLine line, float sideMax)
    {
        var parent = line.Side == Simulation.BudgetSide.Revenue
            ? _policyRevenueControls
            : _policyExpenseControls;

        var slider = new HSlider
        {
            MinValue = 0f,
            MaxValue = MathF.Max(line.Maximum, sideMax > 0.01f ? sideMax : line.Maximum),
            Step = 0.005,
            CustomMinimumSize = new Vector2(210, 26),
            // The wheel scrolls the screen. Seventeen sliders sit inside a scrolling panel,
            // and a wheel that changed the rate under the pointer meant a player reading
            // their way down the budget raised their own taxes on the way past.
            Scrollable = false
        };
        slider.Draw += () =>
        {
            var max = (float)slider.MaxValue;
            if (line.Maximum >= max - 0.001f || slider.Size.X < 12f) return;
            var x = (line.Maximum - (float)slider.MinValue) / MathF.Max(0.001f, max - (float)slider.MinValue) * slider.Size.X;
            slider.DrawLine(new Vector2(x, 3f), new Vector2(x, slider.Size.Y - 3f), Ui.Colour("shell.brass_hi", 0.7f), 1.5f);
        };
        var id = line.Id;
        slider.ValueChanged += value => OnPolicyRateChanged(id, value);
        var row = SliderRow(line.NameFor(_campaign), slider, out var reading);
        _policyCaptions[id] = row.GetChild<Label>(0);
        parent.AddChild(row);
        _policySliders[id] = slider;
        _policyReadings[id] = reading;
    }

    private void OnPolicyRateChanged(string lineId, double value)
    {
        if (_updatingStateAffairs || ObserverUiRules.IsObserving(_campaign, _observerMode) || _campaign?.Player is null) return;
        var line = Simulation.BudgetCore.Find(lineId);
        var clamped = line is null ? (float)value : Math.Clamp((float)value, line.Minimum, line.Maximum);
        if (line is not null && MathF.Abs(clamped - (float)value) > 0.0001f && _policySliders.TryGetValue(lineId, out var slider))
        {
            _updatingStateAffairs = true;
            slider.SetValueNoSignal(clamped);
            _updatingStateAffairs = false;
        }
        _campaign.Commands.Enqueue(new Simulation.SetPolicyRateCommand
        {
            IssuerId = _campaign.Player.Id,
            LineId = lineId,
            Value = clamped
        });
        _campaign.Commands.ApplyAll(_campaign);
        _policyFeedback.Text = Simulation.Loc.Format("{0} set to {1}. The budget updates on the next economic week.",
            Tr(line?.NameFor(_campaign) ?? lineId), TreasuryHoldView.Rate(clamped));
        RefreshStateAffairs();
    }

    /// <summary>
    /// Put the sliders where the country actually has them, and say what each is worth this
    /// week beside it - a rate with no money against it is a number a player cannot price.
    /// </summary>
    private void RefreshPolicyRates(Nation nation)
    {
        if (_policyRevenueControls is null) return;
        _policyRevenueControls.Visible = true;
        _policyExpenseControls.Visible = true;
        var current = (_campaign?.HistoricalEra?.Id, Loc.Revision);
        if (_institutionLabels != current)
        {
            _institutionLabels = current;
            _budgetDelegated.TooltipText = Ui.Tip(StaffHelp(Delegation.Budget,
                StaffPortfolio(Delegation.Budget).Tooltip, _campaign));
            SetInstitutionCaption(_spendingGuide, HistoricalFinance.UsesEarlyBudget(_campaign)
                ? "levy.spending" : ModernSpendingGuide, upper: false);
            foreach (var line in BudgetCore.FiscalLines)
                if (_policyCaptions.TryGetValue(line.Id, out var label))
                    SetInstitutionCaption(label, line.NameFor(_campaign));
            _policyFeedback.Text = "";
        }

        var observing = ObserverUiRules.IsObserving(_campaign, _observerMode);
        var atWar = _campaign is not null &&
                    _campaign.Wars.Any(war => !war.Ended && war.Involves(nation.Id));
        var weeklyOutput = nation.Gdp / 52f;

        foreach (var line in Simulation.BudgetCore.FiscalLines)
        {
            if (!_policySliders.TryGetValue(line.Id, out var slider)) continue;
            var rate = Simulation.BudgetCore.RateOf(nation, line);
            // A scenario or a scripted effect may set a rate past what the slider offers,
            // and a slider that silently shows its maximum instead is a control lying about
            // the country it is attached to. It grows to fit rather than crop.
            if (rate > slider.MaxValue) slider.MaxValue = rate;
            slider.SetValueNoSignal(rate);
            slider.Editable = !observing;
            if (!_policyReadings.TryGetValue(line.Id, out var reading)) continue;
            var amount = Simulation.BudgetCore.Amount(nation, line, weeklyOutput, atWar);
            reading.Text = TreasuryHoldView.Rate(rate) + " · " + Fmt.Money(amount);
            // Written fresh every refresh rather than once at build time: the whole value of
            // it is that it quotes the country as it is now, and the country changes.
            var explanation = PolicyTooltip(nation, line, weeklyOutput, atWar, rate, amount);
            slider.TooltipText = explanation;
            reading.TooltipText = explanation;
        }

        // What the levies ask for against what arrives. Silent while everything is being
        // collected, because a line reading "100%" every week is a line nobody sees by the
        // time it matters - and the moment it matters is the moment a player has stacked
        // taxes and is wondering why the treasury did not move.
        _stateTreasuryHold?.Refresh(_campaign, nation, atWar);
        var compliance = Simulation.BudgetCore.ComplianceAt(nation, weeklyOutput, atWar);
        _policyCollection.Visible = compliance < 0.999f;
        if (_policyCollection.Visible)
            _policyCollection.Text = Simulation.Loc.Format(
                "Every levy is charged against the same week's output: {0:P0} of what is asked for is " +
                "actually collected. A further tax on top of these raises less than the first one did.",
                compliance);
    }
    private void AddGovernmentFocusButton(string caption, GovernmentFocus focus)
    {
        var button = ActionButton(caption, () => SetStateGovernmentFocus(focus), 94, 30,
            focus == GovernmentFocus.Balanced);
        button.TooltipText = Ui.Tip(GovernmentFocusRules.Description(focus));
        _stateCabinetControls.AddChild(button);
        _stateFocusButtons[focus] = button;
    }
    /// <summary>
    /// Order a building, and say why when it cannot be ordered.
    ///
    /// The command refuses silently on both of its conditions, which is right for the AI
    /// giving it eight times a day and wrong for a button: a control that does nothing and
    /// says nothing reads as broken. So the two refusals are spoken here.
    /// </summary>
    private void OnStateQueueConstruction()
    {
        var nation = _campaign?.Player;
        if (nation is null) return;
        if (_stateBuildingPicker.Selected < 0 || _stateRegionPicker.Selected < 0)
        {
            _stateFiscalFeedback.Text = Tr("Choose what to build and where.");
            return;
        }

        var kind = (BuildingKind)(int)_stateBuildingPicker.GetItemMetadata(_stateBuildingPicker.Selected);
        var stateMapIndex = (int)_stateRegionPicker.GetItemMetadata(_stateRegionPicker.Selected);
        var definition = BuildingCatalog.Get(kind);

        var running = _campaign.Construction.Count(project => project.NationId == nation.Id);
        var slots = ConstructionCost.Limit(_campaign, nation, _campaign.Defines.MaxConstructionProjects);
        if (running >= slots)
        {
            _stateFiscalFeedback.Text = Simulation.Loc.Format(
                "All {0} sites are already under way. Something has to finish - or be called off - before anything else starts.",
                slots);
            return;
        }
        var state = _campaign.StateByMapIndex(stateMapIndex);
        var refusal = ConstructionAdmission.Refusal(_campaign, nation, state, kind);
        if (refusal.Length > 0)
        {
            _stateFiscalFeedback.Text = refusal;
            return;
        }

        var acceptedPrice = ConstructionCost.Of(_campaign, nation, state, kind);
        CommitImmediateCampaignCommand(new QueueConstructionCommand
        {
            IssuerId = nation.Id, StateMapIndex = stateMapIndex, Building = kind
        }, refreshHud: true, wakeGlobe: true);
        _stateFiscalFeedback.Text = Waterfront.OfRegion(_campaign, stateMapIndex) == WaterAccess.Inland &&
            Waterfront.NeedsWater(kind)
            ? Simulation.Loc.Format("{0} begun in {1} · {2} over {3} days. Inland water: it will be worth {4} of a coastal one.",
                Simulation.Loc.Get(definition.Name), _stateRegionPicker.GetItemText(_stateRegionPicker.Selected),
                Fmt.Money(acceptedPrice), ConstructionCost.ExpectedDays(_campaign, nation, kind),
                Fmt.Percent(Waterfront.Yield(_campaign, WaterAccess.Inland)))
            : Simulation.Loc.Format("{0} begun in {1} · {2} over {3} days.",
                Simulation.Loc.Get(definition.Name), _stateRegionPicker.GetItemText(_stateRegionPicker.Selected),
                Fmt.Money(acceptedPrice), ConstructionCost.ExpectedDays(_campaign, nation, kind));
        RefreshStateAffairs();
    }
    /// <summary>
    /// The live half of the economy screen: what the sliders are worth, what the week
    /// costs, where the money can go and what is already being built.
    ///
    /// The readings come off the sliders rather than off the country, so dragging one
    /// answers immediately - the country itself only changes on the next economic week,
    /// and a control that shows last week's number while you move it is a control nobody
    /// trusts. The figures themselves are the simulation's own, not a second copy.
    /// </summary>
    private void RefreshStateBudget(Nation nation)
    {
        // The budget is settled once an economic week, so on day zero there is no week to
        // report. Printing its zeroes as "balance +$0, outgoings $0" is a country with no
        // expenses, which is a stranger claim than saying nothing has happened yet.
        var balance = nation.WeeklyBalance;
        if (nation.WeeklyExpenses <= 0f)
        {
            _stateBudgetLine.Text = Simulation.Loc.Format("Treasury {0}  ·  no economic week has closed yet", Fmt.Money(nation.Treasury));
            _stateBudgetLine.AddThemeColorOverride("font_color", Ui.Colour("text.body_soft"));
        }
        else
        {
            _stateBudgetLine.Text = Simulation.Loc.Format(
                "Treasury {0}  ·  balance {1}{2} a week  ·  income {3}  ·  outgoings {4}",
                Fmt.Money(nation.Treasury), balance < 0f ? "−" : "+", Fmt.Money(MathF.Abs(balance)),
                Fmt.Money(nation.WeeklyTaxIncome + nation.WeeklyTariffIncome),
                Fmt.Money(nation.WeeklyExpenses));
            _stateBudgetLine.AddThemeColorOverride("font_color",
                balance < 0f ? Ui.Colour("state.negative") : Ui.Colour("state.positive"));
        }

        // The list of places only changes when the country does, and rebuilding a dropdown
        // under the player's cursor would throw away what they had picked.
        if (_stateRegionListNationId != nation.Id)
        {
            _stateRegionListNationId = nation.Id;
            _stateRegionPicker.Clear();
            foreach (var state in _campaign.StatesOf(nation).OrderBy(state => state.DisplayName, StringComparer.CurrentCulture))
            {
                _stateRegionPicker.AddItem(state.DisplayName);
                _stateRegionPicker.SetItemMetadata(_stateRegionPicker.ItemCount - 1, state.MapIndex);
            }
            if (_stateRegionPicker.ItemCount > 0) _stateRegionPicker.Selected = 0;
        }
        UpdateBuildingPrices(nation);

        var projects = _campaign.Construction.Where(project => project.NationId == nation.Id).ToList();
        ClearRuntimeChildren(_stateConstructionRows);
        if (projects.Count == 0)
        {
            _stateConstructionQueue.Text = Simulation.Loc.Format(
                "Nothing under construction. {0} sites may run at once.",
                ConstructionCost.Limit(_campaign, nation, _campaign.Defines.MaxConstructionProjects));
            return;
        }
        // Open is not the same as worked: a country's economy works only so many sites at once
        // (ConstructionCost.WorkingSites) and the rest wait, oldest first.
        _stateConstructionQueue.Text = Simulation.Loc.Format("{0} of {1} sites open · {2} worked at a time",
            projects.Count, ConstructionCost.Limit(_campaign, nation, _campaign.Defines.MaxConstructionProjects),
            ConstructionCost.WorkingSites(_campaign, nation)) + "\n" + ConstructionQueue.Summary(_campaign, nation);
        // In the order the sites work, each with what it did today and when it should start and end
        // (ConstructionQueue): sorted by progress, a queue frozen for money read as a list of percentages.
        foreach (var estimate in ConstructionQueue.Schedule(_campaign, nation))
        {
            var project = estimate.Project;
            var place = _campaign.States.FirstOrDefault(state => state.MapIndex == project.StateMapIndex);
            var row = new HBoxContainer();
            row.AddThemeConstantOverride("separation", 6);
            _stateConstructionRows.AddChild(row);
            var lines = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            lines.AddThemeConstantOverride("separation", 0);
            row.AddChild(lines);
            var text = Title(Simulation.Loc.Format("{0} in {1} {2:P0}",
                Simulation.Loc.Get(BuildingCatalog.Get(project.Building).Name),
                place?.Name ?? "?", project.Progress), 12, Ui.Colour("text.body_soft"));
            text.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            lines.AddChild(text);
            var status = Title(ConstructionQueue.Describe(_campaign, project) + " · " + ConstructionQueue.When(estimate), 11,
                Ui.Colour(project.Waiting == ConstructionQueue.Treasury || !estimate.Funded ? "state.negative" : "text.caption"));
            status.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            lines.AddChild(status);
            var captured = project.Id;
            var drop = ActionButton("×", () => CancelConstruction(captured), 30, 24);
            drop.Disabled = ObserverUiRules.IsObserving(_campaign, _observerMode);
            drop.TooltipText = Ui.Tip(Tr("Call this site off. What has already been spent stays spent; the rest is never taken."));
            row.AddChild(drop);
        }
    }
    private void SetStateTradePolicy(TradePolicy policy)
    {
        if (ObserverUiRules.IsObserving(_campaign, _observerMode) || _campaign?.Player is null) return;
        _campaign.Commands.Enqueue(new SetTradePolicyCommand { IssuerId = _campaign.Player.Id, Policy = policy });
        _campaign.Commands.ApplyAll(_campaign);
        // The feedback is the trade screen's own, because that is where the buttons are.
        if (_tradePolicyFeedback is not null)
            _tradePolicyFeedback.Text = Simulation.Loc.Format("{0} selected · effective at the next market clearing.", TradePolicyRules.Name(policy));
        RefreshTradeScreen();
    }
    private void SetStateGovernmentFocus(GovernmentFocus focus)
    {
        if (ObserverUiRules.IsObserving(_campaign, _observerMode) || _campaign?.Player is null) return;
        _campaign.Commands.Enqueue(new SetGovernmentFocusCommand { IssuerId = _campaign.Player.Id, Focus = focus });
        _campaign.Commands.ApplyAll(_campaign);
        _stateGovernanceFeedback.Text = Simulation.Loc.Format("{0} adopted.", GovernmentFocusRules.Name(focus));
        RefreshStateAffairs();
    }}
