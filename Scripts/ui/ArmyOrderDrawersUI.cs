// SPDX-License-Identifier: GPL-3.0-only
using System;
using Godot;
using DealOrForce.Simulation.Shell;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private enum OrdersDrawer { None, Navigation, Reports, Layers, Armies }
    private OrdersDrawer _ordersDrawer;
    private PanelContainer _orderTabs;
    private Button[] _orderTabsButtons;
    private OrdersDrawer? _paintedDrawer;
    private string _paintedLanguage;
    private bool UseOrdersDrawers => _orderTabs is not null && (!IsNewShellActive ||
        _shell?.Context.NavigationRoot is { } navigation && navigation != _newShellRoot);

    private void BuildOrdersDrawerTabs()
    {
        if (!ArmyPointOrderUsesTouch) return;
        _orderTabs = new PanelContainer { Name = "OrdersDrawerTabs", Visible = false, MouseFilter = MouseFilterEnum.Stop };
        _orderTabs.AddThemeStyleboxOverride("panel", _planningBar.GetThemeStylebox("panel"));
        _hudLayer.AddChild(_orderTabs);
        var row = OrderGrid(_orderTabs, "OrdersDrawerRow", 5);
        _orderTabsButtons = new Button[5];
        foreach (OrdersDrawer page in Enum.GetValues<OrdersDrawer>())
        {
            if (page == OrdersDrawer.None) continue;
            _orderTabsButtons[(int)page] = StripButton(row, "ArmyOpen" + page,
                "army.strip." + page.ToString().ToLowerInvariant(), () => ToggleOrdersDrawer(page), 52);
        }
        _orderTabsButtons[0] = StripButton(row, "ArmyEndSelection", "army.strip.close", () =>
        {
            if (CanOrderFromStrip()) ClearArmySelectionAndClose();
        }, 52);
    }

    private void ToggleOrdersDrawer(OrdersDrawer page)
    {
        if (!UseOrdersDrawers || !CanOrderFromStrip() || StripDrawing) return;
        bool close = _ordersDrawer == page;
        CancelArmyPointOrder(includeToolbar: true);
        LeaveArmyOrderMode();
        CollapseTouchRoster();
        _ordersDrawer = close ? OrdersDrawer.None : page;
        RefreshPlanningBar();
    }

    private void CollapseTouchRoster()
    {
        if (!UseOrdersDrawers) return;
        _armyRosterCollapsed = true;
        _armyPanel.Visible = false;
        _ordersDrawer = OrdersDrawer.None;
        QueueOrderDock();
    }

    private void RestoreOrderChrome()
    {
        _ordersDrawer = OrdersDrawer.None;
        if (_orderTabs is not null) _orderTabs.Visible = false;
        RestoreClassicOrderChrome();
        if (_shell?.Context is not { } ctx || ctx.NavigationRoot is null || ctx.NavigationRoot == ctx.Root) return;
        ctx.NavigationRoot.Visible = ctx.ReportsRoot.Visible = ctx.LayersRoot.Visible = ctx.ArmiesRoot.Visible = true;
    }

    private ShellLayoutProfile _touchOrderProfile;

    private ShellRect PlaceTouchOrders(ShellLayoutProfile profile, ref ShellRect side, ShellRect strip, float height, bool hasSide)
    {
        _touchOrderProfile = profile;
        var ctx = _shell.Context;
        if (_ordersDrawer != OrdersDrawer.Layers && _shell.MapBar.IsPopoverOpen)
            _shell.MapBar.ClosePopover();
        ctx.NavigationRoot.Visible = _ordersDrawer == OrdersDrawer.Navigation;
        ctx.ReportsRoot.Visible = _ordersDrawer == OrdersDrawer.Reports;
        ctx.LayersRoot.Visible = _ordersDrawer == OrdersDrawer.Layers;
        ctx.ArmiesRoot.Visible = _ordersDrawer == OrdersDrawer.Armies;
        var placement = ShellPlanningDock.TouchOrders(profile, side, strip, hasSide,
            ctx.NavigationRoot.Visible, ctx.ReportsRoot.Visible, ctx.LayersRoot.Visible, ctx.ArmiesRoot.Visible,
            height, _stripHeader.GetCombinedMinimumSize().X + _planningBar.GetThemeStylebox("panel").GetMinimumSize().X);
        side = placement.Side;
        ShowOrderTabs(placement.Tabs);
        return placement.Orders;
    }

    private void ShowOrderTabs(ShellRect area)
    {
        _orderTabs.Visible = OrdersVisible && !StripDrawing;
        if (_orderTabs.Visible) ShellContext.PlaceRect(_orderTabs, area);
        if (_paintedDrawer != _ordersDrawer || _paintedLanguage != Simulation.Loc.Language)
        {
            _paintedDrawer = _ordersDrawer;
            _paintedLanguage = Simulation.Loc.Language;
            for (int i = 0; i < _orderTabsButtons.Length; i++)
            {
                var tab = _orderTabsButtons[i];
                var key = i == 0 ? "close" : ((OrdersDrawer)i).ToString().ToLowerInvariant();
                tab.Text = Tr("army.strip." + key);
                tab.AccessibilityName = tab.Text;
                StyleButton(tab, i != 0 && i == (int)_ordersDrawer);
            }
        }

    }
}
