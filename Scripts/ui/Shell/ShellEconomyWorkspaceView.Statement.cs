using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

internal sealed partial class ShellEconomyWorkspaceView
{
    private ScrollContainer _leftScroll;
    private VBoxContainer _budgetPage, _productionCol;
    private bool _productionPage;
    private Label _weekCaption, _weeklyRevenue, _weeklyExpenses, _weeklyPlan;
    private Label _commodityOutput, _serviceOutput, _inputCost, _annualOutput, _outputGuide;
    private VBoxContainer _valueAddedRows;

    private void SelectPage(bool production, bool households = false)
    {
        if (_productionPage == production && _showHouseholds == households)
        {
            if (production) _leftScroll.ScrollVertical = 0;
            return;
        }
        CancelPreviews();
        _productionPage = production;
        _showHouseholds = production && households;
        if (_householdPanels is not null) _householdPanels.Visible = false;
        _budgetPage.Visible = !production;
        _productionCol.Visible = production;
        _leftScroll.ScrollVertical = 0;
        for (var i = 0; i < 2; i++)
        {
            var selected = i == (production ? 1 : 0);
            var normal = selected
                ? _ctx.NineSlice("tab_folder_9s", 10, 8, 5, 8, 5, "shell.body_bottom", "shell.brass_hi", 2)
                : _ctx.PressedWellStyle(padX: 8, padY: 5);
            _tabButtons[i].AddThemeStyleboxOverride("normal", normal);
            _tabButtons[i].AddThemeStyleboxOverride("hover", selected ? normal :
                _ctx.BorderedBox("shell.plate_hover", "shell.brass_hi", 1, 2, 10, 5, 10, 5));
            _tabButtons[i].AddThemeColorOverride("font_color", Ui.Colour(selected ? "shell.paper" : "shell.paper_faint"));
        }
        if (IsVisible) Refresh();
    }

    private VBoxContainer StatementPanel(Container parent)
    {
        var card = new PanelContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        card.AddThemeStyleboxOverride("panel", _ctx.BorderedBox("shell.well_bottom", "shell.engrave", 1, 3, 10, 7, 10, 7));
        parent.AddChild(card);
        var rows = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        rows.AddThemeConstantOverride("separation", 4);
        card.AddChild(rows);
        return rows;
    }

    private Label StatementLabel(VBoxContainer parent, string tone)
    {
        var text = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        text.AddThemeFontOverride("font", _ctx.Font("shell.sans", tabular: true));
        text.AddThemeFontSizeOverride("font_size", StatementSize(12));
        text.AddThemeColorOverride("font_color", Ui.Colour(tone));
        parent.AddChild(text);
        return text;
    }

    private Label StatementRow(VBoxContainer parent, string key, string name, bool total = false)
    {
        if (total)
            parent.AddChild(new ColorRect { CustomMinimumSize = new Vector2(0, 1), Color = Ui.Colour("shell.engrave") });
        var row = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        parent.AddChild(row);
        var label = new Label
        {
            Text = Loc.Get(key), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            AutowrapMode = TextServer.AutowrapMode.WordSmart, VerticalAlignment = VerticalAlignment.Center
        };
        label.AddThemeFontOverride("font", _ctx.Font(total ? "shell.serif_semibold" : "shell.sans"));
        label.AddThemeFontSizeOverride("font_size", StatementSize(total ? 14 : 12));
        label.AddThemeColorOverride("font_color", Ui.Colour(total ? "shell.paper" : "shell.paper_muted"));
        row.AddChild(label);
        var value = new Label { Name = name, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        value.AddThemeFontOverride("font", _ctx.Font("shell.sans", tabular: true));
        value.AddThemeFontSizeOverride("font_size", StatementSize(total ? 17 : 13));
        value.AddThemeColorOverride("font_color", Ui.Colour(total ? "shell.brass_hi" : "shell.paper"));
        row.AddChild(value);
        return value;
    }

    private void BuildWeeklyStatement(VBoxContainer parent)
    {
        var rows = StatementPanel(parent);
        _weekCaption = StatementLabel(rows, "shell.brass_hi");
        _weeklyRevenue = StatementRow(rows, "ui.eco.total_revenue", "ShellEconomyWeeklyRevenue");
        _weeklyExpenses = StatementRow(rows, "ui.eco.total_expenses", "ShellEconomyWeeklyExpenses");
        _balanceBigLabel = StatementRow(rows, "Balance", "ShellEconomyWeeklyBalance", total: true);
        _weeklyPlan = StatementLabel(rows, "shell.paper");
        _weeklyPlan.Name = "ShellEconomyWeeklyProjection";
        BuildIncomeLink(rows);
    }

    private void RefreshWeeklyStatement(Nation n, BudgetReading reading)
    {
        // A new campaign can have a seeded plan before the first actual closing.
        var initial = n.LedgerClosedDay < 0 ||
            (n.WeeklyBalance == 0f && n.WeeklyExpenses == 0f && n.WeeklyTaxIncome == 0f);
        var changed = initial && n.SettledPlanKnown && n.SettledRatesSignature != BudgetCore.RatesSignature(n);
        _weekCaption.Text = Loc.Get(changed ? "eco.cause.initial" : initial ? "eco.statement.plan" : "eco.statement.settled");
        _weeklyRevenue.Text = BudgetBreakdownAdapter.WeeklyMoney(reading.Revenue, full: true);
        _weeklyExpenses.Text = BudgetBreakdownAdapter.WeeklyMoney(reading.Expenses, full: true);
        _balanceBigLabel.Text = BudgetBreakdownAdapter.WeeklyMoney(reading.Balance, signed: true, full: true);
        _balanceBigLabel.AddThemeColorOverride("font_color", Ui.Colour(reading.Balance < 0f
            ? "shell.state.negative_text" : "shell.state.positive"));
        _meterRevenue = reading.Revenue;
        _meterExpenses = reading.Expenses;
        _balanceMeter.QueueRedraw();
        _weeklyPlan.Visible = reading.PlannedBalance != reading.Balance;
        if (_weeklyPlan.Visible)
            _weeklyPlan.Text = Loc.Format("eco.statement.change",
                BudgetBreakdownAdapter.WeeklyMoney(reading.PlannedBalance, signed: true),
                BudgetBreakdownAdapter.WeeklyMoney(reading.PlannedBalance - reading.Balance, signed: true));
    }

    private void BuildProductionSummary()
    {
        _outputPanels = new GridContainer { Columns = 2, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        _outputPanels.AddThemeConstantOverride("h_separation", 10);
        _outputPanels.AddThemeConstantOverride("v_separation", 8);
        _productionCol.AddChild(_outputPanels);
        _outputPanels.Resized += FitOutputPanels;
        var rows = StatementPanel(_outputPanels);
        StatementLabel(rows, "shell.brass_hi").Text = Loc.Get("eco.output.title");
        _valueAddedRows = new VBoxContainer();
        rows.AddChild(_valueAddedRows);
        _commodityOutput = StatementRow(_valueAddedRows, "eco.output.goods", "ShellEconomyCommodityValue");
        _serviceOutput = StatementRow(_valueAddedRows, "Services", "ShellEconomyServiceValue");
        _annualOutput = StatementRow(rows, "eco.output.annual", "ShellEconomyAnnualOutput", total: true);
        _inputCost = StatementRow(rows, "eco.output.inputs", "ShellEconomyInputCost");
        _outputGuide = StatementLabel(rows, "shell.paper_muted");
        BuildEconomyCause(rows);
    }

    private void RefreshProductionSummary(Campaign world, Nation n)
    {
        // Read the same weekly stamps as UpdateNationGdpFromProduction. Recomputing VA
        // here would both enumerate every region and potentially alter the simulation.
        var organic = world.Defines.OrganicValueAddedGdpEnabled;
        var goods = organic ? n.WeeklyCommodityValueAdded : n.GrossOutput;
        var services = organic ? n.WeeklyServicesValueAdded : 0f;
        var scale = n.OutputScale * 52f;
        var valid = scale > 0f && goods + services > 0f && float.IsFinite((goods + services) * scale);
        _valueAddedRows.Visible = organic && valid;
        _inputCost.GetParent<Control>().Visible = organic && valid;
        _annualOutput.Text = valid ? Fmt.Money((goods + services) * scale) : "—";
        if (organic && valid)
        {
            _commodityOutput.Text = Fmt.Money(goods * scale) + "  ·  " + Fmt.Percent(goods / (goods + services));
            _serviceOutput.Text = Fmt.Money(services * scale) + "  ·  " + Fmt.Percent(services / (goods + services));
            _inputCost.Text = Fmt.Money(n.WeeklyIntermediateBurn * scale);
        }
        _outputGuide.Text = Loc.Get(!valid ? "eco.output.pending" : organic ? "eco.output.guide" : "eco.output.gross");
    }
}
