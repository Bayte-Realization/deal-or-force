// SPDX-License-Identifier: GPL-3.0-only
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private bool _desktopArmyPointOrderArmed;
    private static bool ArmyPointOrderUsesTouch => Platform.PlatformProfile.Current?.IsTouchPrimary == true ||
        Platform.GodotPlatformBridge.EmulatedPhone;

    private bool CanSetArmyPointTarget() =>
        _armyStripMode == ArmyStripMode.Direct && !StripDrawing && CanOrderFromStrip();

    private void ToggleArmyPointOrder() => StartSpecialTarget(PointIntent.Normal);

    private void StartSpecialTarget(PointIntent intent)
    {
        if (CancelArmyPointOrder(includeToolbar: true) || !CanSetArmyPointTarget()) return;
        CollapseTouchRoster();
        EndDrawing();
        _redeploymentArmed = false;
        // The touch adapter publishes its mode synchronously. A read-only
        // preview must already have the right caption before that happens.
        _pointIntent = intent;
        if (ArmyPointOrderUsesTouch && _globe.TouchAdapter is { } touch)
        {
            _stripTouchTarget = true;
            touch.SetTapMode(Platform.TouchTapMode.Order, singleArmyOrder: true);
        }
        else
        {
            _globe.CancelArmyTargetPointer();
            _desktopArmyPointOrderArmed = true;
        }
        RefreshArmyTapOrder();
    }

    private bool CancelArmyPointOrder(bool includeToolbar = false)
    {
        _pointIntent = PointIntent.Normal;
        if (_desktopArmyPointOrderArmed)
        {
            _desktopArmyPointOrderArmed = false;
            _globe?.CancelArmyTargetPointer();
            RefreshArmyTapOrder();
            return true;
        }
        var touch = _globe?.TouchAdapter;
        var wasArmed = _stripTouchTarget;
        _stripTouchTarget = false;
        if (wasArmed) RefreshArmyTapOrder();
        if (touch is null || (!touch.IsSingleArmyOrder &&
            !(includeToolbar && touch.ActiveMode == Platform.TouchTapMode.Order))) return wasArmed;
        touch.Cancel();
        touch.SetTapMode(Platform.TouchTapMode.Select);
        return true;
    }

    private void OnDesktopArmyPointTarget(GlobePick pick)
    {
        if (!_desktopArmyPointOrderArmed) return;
        if (!CanSetArmyPointTarget()) { CancelArmyPointOrder(); return; }
        OnProvinceCommanded(pick);
    }
}
