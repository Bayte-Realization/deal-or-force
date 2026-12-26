using System;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

internal sealed partial class ShellEconomyWorkspaceView
{
    private Button _incomeLink;
    private Label _rateHeading, _rateImpact, _rateReport;
    private WeakReference<Nation> _decisionOwner;
    private (BudgetRateReading Before, float Requested)? _pendingDecision;
    private BudgetRateEffect? _rateEffect;
    private GridContainer _outputPanels;
    private Label _annualGdp, _weeklyBase, _quotedIncome, _incomeDelta, _labour, _debtCost;
    private Label _regionalSource, _sitesNote;
    private VBoxContainer _regionalPanel;
    private readonly RegionRow[] _regionRows = new RegionRow[3];

    private sealed class RegionRow
    {
        public int MapIndex;
        public Button Open;
        public Label Factories, Sites, Gdp;
    }

    private int StatementSize(int px) => _ctx.IsTouchMode?.Invoke() == true ? Math.Max(14, Ui.Text(px)) : Ui.Text(px);

    private void BuildIncomeLink(VBoxContainer parent)
    {
        _incomeLink = CreateFooterButton(Loc.Get("eco.cause.open"), false, () => SelectPage(!_productionPage));
        _incomeLink.Name = "ShellEconomyIncomeLink";
        _incomeLink.CustomMinimumSize = new Vector2(0, _ctx.IsTouchMode?.Invoke() == true ? 46 : 34);
        _incomeLink.ClipText = false;
        _incomeLink.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _incomeLink.TextOverrunBehavior = TextServer.OverrunBehavior.NoTrimming;
        _incomeLink.AddThemeFontSizeOverride("font_size", StatementSize(14));
        parent.AddChild(_incomeLink);
        _rateHeading = StatementLabel(parent, "shell.brass_hi");
        _rateHeading.Name = "ShellEconomyChangedRate";
        _rateImpact = StatementLabel(parent, "shell.paper");
        _rateImpact.Name = "ShellEconomyRateImpact";
        _rateReport = StatementLabel(parent, "shell.paper_muted");
        _rateReport.Name = "ShellEconomyRateReport";
    }

    private BudgetRateReading? ReadRateBeforeCommand(Campaign world, Nation nation, BudgetLine line)
    {
        if (!world.AccessGate.TryEnterPriorityRead()) return null;
        try
        {
            return BudgetRateReading.Of(world, nation, line, _atWar, BudgetReading.Of(nation, nation.Gdp / 52f, _atWar));
        }
        finally { world.ExitRead(); }
    }

    private void BeginRateComparison(Nation nation, BudgetRateReading? before, float requested)
    {
        _decisionOwner = new WeakReference<Nation>(nation);
        _pendingDecision = before.HasValue ? (before.Value, requested) : null;
        _rateEffect = null;
        _rightScroll.ScrollVertical = 0;
    }

    // Keep a receipt only for the last accepted change in this session. A
    // declined or delegated order must never be shown as money already earned.
    private void RefreshRateComparison(Campaign world, Nation nation, BudgetReading budget, bool observer)
    {
        _incomeLink.Text = Loc.Get(_productionPage ? "eco.cause.back" : "eco.cause.open");
        if (observer || _decisionOwner is null || !_decisionOwner.TryGetTarget(out var owner) || owner != nation)
        {
            _rateEffect = null;
            _pendingDecision = null;
        }
        if (_pendingDecision is { } pending)
        {
            _pendingDecision = null;
            if (BudgetCore.Find(pending.Before.LineId) is { } line)
            {
                var now = BudgetRateReading.Of(world, nation, line, _atWar, budget);
                if (MathF.Abs(now.Rate - pending.Requested) <= .00001f && pending.Before.CanCompare(now))
                    _rateEffect = new BudgetRateEffect(pending.Before, now);
            }
        }
        if (_rateEffect is not { } effect || BudgetCore.Find(effect.After.LineId) is not { } changed ||
            BudgetCore.RateOf(nation, changed) != effect.After.Rate || world.ElapsedDays < effect.After.Day)
        {
            _rateEffect = null;
            _rateHeading.Visible = _rateImpact.Visible = _rateReport.Visible = false;
            return;
        }
        _rateHeading.Visible = _rateImpact.Visible = _rateReport.Visible = true;
        _rateHeading.Text = Loc.Format("eco.cause.rate", Loc.Get(changed.NameFor(world)),
            Fmt.Percent(effect.Before.Rate), Fmt.Percent(effect.After.Rate));
        _rateImpact.Text = Loc.Format("eco.cause.quote",
            BudgetBreakdownAdapter.WeeklyMoney(effect.RevenueChange, signed: true),
            BudgetBreakdownAdapter.WeeklyMoney(effect.BalanceChange, signed: true));
        _rateReport.Text = effect.HasReport(nation)
            ? Loc.Format("eco.cause.report", BudgetBreakdownAdapter.WeeklyMoney(budget.Revenue),
                BudgetBreakdownAdapter.WeeklyMoney(budget.Revenue - effect.After.Revenue, signed: true))
            : Loc.Format("eco.cause.waiting", BudgetBreakdownAdapter.WeeklyMoney(effect.After.Revenue));
    }

    private void FitOutputPanels()
    {
        if (_outputPanels is null) return;
        var columns = _outputPanels.Size.X >= Math.Max(620, StatementSize(12) * 44) ? 2 : 1;
        if (_outputPanels.Columns != columns) _outputPanels.Columns = columns;
    }

    private void BuildEconomyCause(VBoxContainer production)
    {
        _labour = StatementLabel(production, "shell.paper");
        var income = StatementPanel(_outputPanels);
        StatementLabel(income, "shell.brass_hi").Text = Loc.Get("eco.cause.title");
        _annualGdp = StatementRow(income, "eco.cause.gdp", "ShellEconomyCurrentGdp");
        _weeklyBase = StatementRow(income, "eco.cause.base", "ShellEconomyWeeklyBase");
        _quotedIncome = StatementRow(income, "eco.cause.income", "ShellEconomyIncomeEstimate", total: true);
        _incomeDelta = StatementRow(income, "eco.cause.higher", "ShellEconomyIncomeDelta");
        StatementLabel(income, "shell.paper_muted").Text = Loc.Get("eco.cause.assumption");
        _debtCost = StatementLabel(income, "shell.paper");
        _debtCost.Name = "ShellEconomyInterestCost";

        _regionalPanel = StatementPanel(_productionCol);
        var grid = new GridContainer { Columns = 4, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        grid.AddThemeConstantOverride("h_separation", 10);
        grid.AddThemeConstantOverride("v_separation", 4);
        _regionalPanel.AddChild(grid);
        Label CreateRegionLabel(string nodeName, bool heading = false)
        {
            var label = new Label
            {
                Name = nodeName, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right,
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                AutowrapMode = heading ? TextServer.AutowrapMode.WordSmart : TextServer.AutowrapMode.Off
            };
            label.AddThemeFontOverride("font", _ctx.Font("shell.sans", tabular: !heading));
            label.AddThemeFontSizeOverride("font_size", StatementSize(12));
            label.AddThemeColorOverride("font_color", Ui.Colour(heading ? "shell.brass_hi" : "shell.paper"));
            grid.AddChild(label);
            return label;
        }
        var heading = CreateRegionLabel("RegionHeader", true);
        heading.HorizontalAlignment = HorizontalAlignment.Left;
        heading.Text = Loc.Get("eco.cause.regions");
        CreateRegionLabel("FactoriesHeader", true).Text = Loc.Get("eco.cause.factories");
        CreateRegionLabel("SitesHeader", true).Text = Loc.Get("eco.cause.sites");
        CreateRegionLabel("EstimateHeader", true).Text = Loc.Get("eco.cause.estimate");
        for (var i = 0; i < _regionRows.Length; i++)
        {
            var row = _regionRows[i] = new RegionRow();
            row.Open = CreateFooterButton("", false, () => OpenRegionalConstruction(row.MapIndex));
            row.Open.Name = "ShellEconomyRegion_" + i;
            row.Open.ClipText = false;
            row.Open.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            row.Open.TextOverrunBehavior = TextServer.OverrunBehavior.NoTrimming;
            row.Open.CustomMinimumSize = new Vector2(144, _ctx.IsTouchMode?.Invoke() == true ? 46 : 32);
            row.Open.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            row.Open.AddThemeFontSizeOverride("font_size", StatementSize(13));
            grid.AddChild(row.Open);
            row.Factories = CreateRegionLabel("ShellEconomyFactories_" + i);
            row.Sites = CreateRegionLabel("ShellEconomySites_" + i);
            row.Gdp = CreateRegionLabel("ShellEconomyRegionGdp_" + i);
        }
        _regionalSource = StatementLabel(_regionalPanel, "shell.paper_muted");
        _sitesNote = StatementLabel(_productionCol, "shell.paper");
        _sitesNote.Name = "ShellEconomySiteCost";
        var build = CreateFooterButton(Loc.Get("shell.tab_build"), false, () => { Close(); _ctx.OpenConstruction?.Invoke(); });
        if (_ctx.IsTouchMode?.Invoke() == true) build.CustomMinimumSize = new Vector2(0, 46);
        _productionCol.AddChild(build);
    }

    private void RefreshEconomyCause(Campaign world, Nation n, BudgetReading budget, SovereignBalanceSheet sheet)
    {
        var data = EconomyCauseReading.Read(world, n, _atWar, budget, sheet, _ctx.GetSelectedState?.Invoke());
        _annualGdp.Text = Fmt.Money(data.Gdp);
        _weeklyBase.Text = Fmt.Money(data.WeeklyBase);
        _quotedIncome.Text = BudgetBreakdownAdapter.WeeklyMoney(data.PlannedRevenue);
        _incomeDelta.Text = BudgetBreakdownAdapter.WeeklyMoney(data.RevenueChange, signed: true);
        _labour.Text = Loc.Format("eco.cause.work", Fmt.People(data.Population), Fmt.Number(data.Productivity));
        _debtCost.Text = Loc.Format("eco.cause.debt", Fmt.Money(data.Debt), BudgetBreakdownAdapter.WeeklyMoney(data.DebtInterest));
        _regionalPanel.GetParent<Control>().Visible = data.Regions.Length > 0;
        var observing = ObserverUiRules.IsObserving(world, _ctx.IsObserverMode?.Invoke() ?? false);
        for (var i = 0; i < _regionRows.Length; i++)
        {
            var row = _regionRows[i];
            row.Open.Visible = row.Gdp.Visible = row.Factories.Visible = row.Sites.Visible = i < data.Regions.Length;
            if (i >= data.Regions.Length) continue;
            var source = data.Regions[i];
            row.MapIndex = source.MapIndex;
            row.Open.Text = source.Name + (observing ? "" : " ›");
            row.Open.Disabled = observing;
            row.Open.AccessibilityName = observing ? source.Name : Loc.Format("eco.cause.build_here", source.Name);
            row.Gdp.Text = Fmt.Money(source.EstimatedGdp);
            row.Factories.Text = source.CivilianFactories.ToString("N0", Loc.Culture);
            row.Sites.Text = source.Sites.ToString("N0", Loc.Culture);
        }
        _regionalSource.Text = Loc.Get(data.PopulationWeights ? "eco.cause.by_people" : "eco.cause.by_output");
        _sitesNote.Text = data.SiteCount > 0
            ? Loc.Format("eco.cause.queue", data.SiteCount, BudgetBreakdownAdapter.WeeklyMoney(data.ConstructionDue))
            : Loc.Get("eco.cause.no_sites");
    }

    private void OpenRegionalConstruction(int mapIndex)
    {
        if (_ctx.World is not { } world || !world.AccessGate.TryEnterPriorityRead()) return;
        ScenarioState state;
        try
        {
            state = world.StateByMapIndex(mapIndex);
            if (state is null || world.Player?.MapIndex != state.NationMapIndex ||
                ObserverUiRules.IsObserving(world, _ctx.IsObserverMode?.Invoke() ?? false)) return;
        }
        finally { world.ExitRead(); }
        Close();
        _ctx.FocusState?.Invoke(state);
        _ctx.OpenConstruction?.Invoke();
    }
}
