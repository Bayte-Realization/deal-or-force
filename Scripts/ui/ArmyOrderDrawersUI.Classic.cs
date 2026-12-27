// SPDX-License-Identifier: GPL-3.0-only
using System;
using DealOrForce.Simulation.Shell;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private bool _classicOrdersActive, _classicAlertRowsReady;
    private OrdersDrawer? _classicOrderPage;
    private bool ClassicReportsCovered => _classicOrdersActive && _ordersDrawer != OrdersDrawer.Reports;

    // The classic HUD has independent anchors for its map toolbar, outliner
    // and army ribbon. On a phone they cannot share the same lower corner.
    // Use the ordinary order tabs and retain the clock, inbox and economy.
    private void PlaceClassicTouchOrders()
    {
        if (!_classicOrdersActive || _classicOrderPage != _ordersDrawer)
        {
            _classicOrdersActive = true;
            _classicOrderPage = _ordersDrawer;
            SetClassicOrderPage(_ordersDrawer);
        }

        const float gap = 8;
        var viewport = _hudLayer.Size;
        float top = gap + Math.Max(EndY(_hudTopPanel), EndY(_hudDatePlate));
        float bottom = viewport.Y - gap;
        float left = gap, right = viewport.X - gap;
        if (_armyPanel is { Visible: true })
        {
            float width = Math.Clamp(viewport.X * .36f, 398, 490);
            ShellContext.PlaceRect(_armyPanel, new ShellRect(left, top, width, Math.Max(240, bottom - top)));
            left = _armyPanel.GetRect().End.X + gap;
        }
        if (_hudNavigationPanel is { Visible: true }) left = Math.Max(left, _hudNavigationPanel.GetRect().End.X + gap);
        if (_mapControlsPanel is { Visible: true }) bottom = Math.Min(bottom, _mapControlsPanel.Position.Y - gap);
        if (_armyBar is { Visible: true }) bottom = Math.Min(bottom, _armyBar.Position.Y - gap);
        if (_ordersDrawer == OrdersDrawer.Reports)
        {
            right = RightEdge(_alertListPanel, right);
            right = RightEdge(_outliner, right);
            if (_deskPanel is { Visible: true })
            {
                if (_deskOnLeft) left = Math.Max(left, _deskPanel.GetRect().End.X + gap);
                else right = RightEdge(_deskPanel, right);
            }
        }
        float room = Math.Max(300, right - left);
        float tabs = Math.Min(650, room);
        ShowOrderTabs(new ShellRect(left + (room - tabs) * .5f, top, tabs, 60));
        if (!OrdersVisible) return;
        float widthNeeded = Math.Min(740, room);
        float height = MeasurePlanningBarDesiredSize().Height;
        ShellContext.PlaceRect(_planningBar, new ShellRect(left + (room - widthNeeded) * .5f,
            bottom - height, widthNeeded, height));
        FitOrderStrip();

        static float EndY(Control panel) => panel is { Visible: true } ? panel.GetRect().End.Y : 0;
        static float RightEdge(Control panel, float edge) =>
            panel is { Visible: true } ? Math.Min(edge, panel.Position.X - 8) : edge;
    }

    private void SetClassicOrderPage(OrdersDrawer? page)
    {
        if (_hudNavigationPanel is not null) _hudNavigationPanel.Visible = page is null or OrdersDrawer.Navigation;
        if (_mapControlsPanel is not null) _mapControlsPanel.Visible = page is null or OrdersDrawer.Layers;
        if (page is not (null or OrdersDrawer.Layers)) CloseMapLayerDrawer();
        if (_armyBar is not null)
        {
            _armyBar.Visible = (page is null or OrdersDrawer.Armies) && _armyStripRoster.Count != 0;
            if (_armyBar.Visible) RepositionArmyBar();
        }
        if (_alertListPanel is not null) _alertListPanel.Visible = !ClassicReportsCovered && _classicAlertRowsReady;
        if (ClassicReportsCovered && _campaignAlertPopup is { Visible: true }) _campaignAlertPopup.Hide();
        if (_headlineStack is not null && _classicOrdersActive) _headlineStack.Visible = false;
        if (_deskPanel is not null) PlaceDeskInDock();
        else if (_outliner is not null) _outliner.Visible = !ClassicReportsCovered;
        _situationCheckedAt = 0;
    }

    private void RestoreClassicOrderChrome()
    {
        if (!_classicOrdersActive) return;
        _classicOrdersActive = false;
        _classicOrderPage = null;
        if (IsNewShellActive) return;
        SetClassicOrderPage(null);
        ShiftHudDock(_armyPanel);
    }
}
