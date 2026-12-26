using System;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

internal sealed partial class ShellEconomyWorkspaceView
{
    private bool _showHouseholds;
    private GridContainer _householdPanels;
    private Button _householdMarket;
    private (int NationId, Commodity Good)? _householdTarget;
    private Label _householdNation, _perPerson, _living, _needsMet, _reviewBasis, _shortage;
    private readonly Label[] _needSupply = new Label[3];

    private void BuildHouseholdReport(HouseholdReading data)
    {
        var panels = new GridContainer
        {
            Name = "ShellHouseholdReport", Columns = 2, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        _householdPanels = panels;
        panels.AddThemeConstantOverride("h_separation", 10);
        panels.AddThemeConstantOverride("v_separation", 8);
        _productionCol.AddChild(panels);
        _productionCol.MoveChild(panels, 0);
        panels.Resized += () =>
        {
            int columns = panels.Size.X >= Math.Max(620, StatementSize(12) * 44) ? 2 : 1;
            if (panels.Columns != columns) panels.Columns = columns;
        };

        var residents = StatementPanel(panels);
        _householdNation = StatementLabel(residents, "shell.brass_hi");
        _householdNation.Name = "ShellHouseholdNation";
        _perPerson = StatementRow(residents, "GDP per head", "ShellHouseholdPerHead");
        _living = StatementRow(residents, "Standard of living", "ShellHouseholdLiving");
        _needsMet = StatementRow(residents, "eco.hh.coverage", "ShellHouseholdCoverage", total: true);
        _reviewBasis = StatementLabel(residents, "shell.paper_muted");
        _reviewBasis.Name = "ShellHouseholdReview";
        StatementLabel(residents, "shell.paper").Text = Loc.Get("eco.hh.per_head");

        var market = StatementPanel(panels);
        StatementLabel(market, "shell.brass_hi").Text = Loc.Get("eco.hh.market");
        var grid = new GridContainer { Columns = 3, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        grid.AddThemeConstantOverride("h_separation", 12);
        grid.AddThemeConstantOverride("v_separation", 3);
        market.AddChild(grid);
        Label Cell(string text, bool first = false)
        {
            var label = new Label
            {
                Text = text, VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = first ? HorizontalAlignment.Left : HorizontalAlignment.Right,
                SizeFlagsHorizontal = first ? Control.SizeFlags.ExpandFill : Control.SizeFlags.Fill,
                AutowrapMode = first ? TextServer.AutowrapMode.WordSmart : TextServer.AutowrapMode.Off
            };
            label.AddThemeFontOverride("font", _ctx.Font("shell.sans", tabular: !first));
            label.AddThemeFontSizeOverride("font_size", StatementSize(12));
            label.AddThemeColorOverride("font_color", Ui.Colour("shell.paper_muted"));
            grid.AddChild(label);
            return label;
        }
        Cell(Loc.Get("eco.hh.good"), true);
        Cell(Loc.Get("eco.hh.weight"));
        Cell(Loc.Get("eco.hh.met"));
        void Need(int index, HouseholdNeed need)
        {
            Cell(Loc.Get(CommodityCatalog.Get(need.Good).Name), true);
            Cell(Fmt.Percent(need.Weight));
            _needSupply[index] = Cell("—");
            _needSupply[index].Name = "ShellHouseholdSupply_" + need.Good;
        }
        Need(0, data.Food);
        Need(1, data.Energy);
        Need(2, data.Medicine);
        _shortage = StatementLabel(market, "shell.paper");
        _shortage.Name = "ShellHouseholdShortage";
        _householdMarket = CreateFooterButton(Loc.Get("eco.hh.trade"), false, OpenHouseholdMarket);
        _householdMarket.Name = "ShellHouseholdMarket";
        _householdMarket.CustomMinimumSize = new Vector2(0, _ctx.IsTouchMode?.Invoke() == true ? 44 : 34);
        _householdMarket.ClipText = false;
        _householdMarket.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _householdMarket.TextOverrunBehavior = TextServer.OverrunBehavior.NoTrimming;
        _householdMarket.FocusMode = Control.FocusModeEnum.All;
        _householdMarket.AddThemeFontSizeOverride("font_size", StatementSize(14));
        market.AddChild(_householdMarket);
    }

    private void OpenHouseholdMarket()
    {
        var target = _householdTarget;
        Close();
        _ctx.OpenScreen?.Invoke("Trade");
        if (target is { } item) _ctx.RevealHouseholdShortage?.Invoke(item.NationId, item.Good);
    }

    private void RefreshHouseholdReport(Campaign world, Nation nation, HouseholdReading data)
    {
        if (_householdPanels is null) BuildHouseholdReport(data);
        _householdPanels.Visible = true;
        _householdMarket.Visible = MechanicFeatures.ScreenEnabled(world, "Trade") && _ctx.OpenScreen is not null;
        _householdNation.Text = Loc.Format("eco.hh.title", nation.DisplayName);
        _perPerson.Text = ShellCornerTelemetry.FormatGdpPerCapita(nation.Gdp, nation.Population);
        _living.Text = Fmt.Percent(nation.StandardOfLiving);
        _needsMet.Text = data.Coverage is float coverage ? Fmt.Percent(coverage) : "—";
        _reviewBasis.Text = !data.Enabled ? Loc.Get("eco.hh.disabled")
            : data.Residents == 0 ? Loc.Get("eco.hh.empty")
            : !data.Coverage.HasValue ? Loc.Get("eco.hh.pending")
            : data.ReviewedResidents == data.Residents
                ? Loc.Format("eco.hh.review_all", Fmt.PeopleExact(data.ReviewedResidents))
                : Loc.Format("eco.hh.review", Fmt.PeopleExact(data.ReviewedResidents), Fmt.PeopleExact(data.Residents));
        void RefreshSupply(int index, HouseholdNeed need)
        {
            _needSupply[index].Text = need.Satisfied is float value ? Fmt.Percent(value) : "—";
            _needSupply[index].AddThemeColorOverride("font_color",
                Ui.Colour(need.Shortage ? "shell.state.warning" : "shell.paper"));
        }
        RefreshSupply(0, data.Food);
        RefreshSupply(1, data.Energy);
        RefreshSupply(2, data.Medicine);
        _shortage.Visible = data.Enabled;
        _householdTarget = null;
        if (data.MainShortage is Commodity good)
        {
            string name = Loc.Get(CommodityCatalog.Get(good).Name);
            _shortage.Text = Loc.Format("eco.hh.shortage", name);
            if (_ctx.RevealHouseholdShortage is not null) _householdTarget = (nation.Id, good);
            _householdMarket.Text = _householdTarget.HasValue ? Loc.Format("eco.hh.trade_good", name) : Loc.Get("eco.hh.trade");
        }
        else
        {
            _shortage.Text = Loc.Get(data.HasMarket ? "eco.hh.ok" : "eco.hh.no_market");
            _householdMarket.Text = Loc.Get("eco.hh.trade");
        }
        _householdMarket.AccessibilityName = _householdMarket.Text;
    }
}
