// SPDX-License-Identifier: GPL-3.0-only
using DealOrForce.Platform;

namespace DealOrForce;

public partial class DealOrForceGame
{
    // Do not steal an ocean deselection, a placement click or an editor gesture.
    private bool IslandInspectionIdle() =>
        PlatformProfile.Current is { IsTouchPrimary: true } &&
        _hudLayer is { Visible: true } && !_observerMode && !_isLoading &&
        !IslandHasOverlay() && !IslandHasTool() && !IslandHasUnits();

    private bool IslandHasOverlay() =>
        OutsideIslandCampaign() || _provinceCardLayer is { Visible: true } ||
        _compactProvincePopover is { Visible: true } || _mapSelectionOpen ||
        IsSidePanelOpen() || EvaluateAnyShellModalOpen() || CameraKeyboardBlocked;

    private bool OutsideIslandCampaign() =>
        _menuLayer is { Visible: true } || _networkLayer is { Visible: true } || _pickerLayer is { Visible: true };

    private bool IslandHasTool() =>
        _countryMapPick is not null || _desktopArmyPointOrderArmed || _nuclearMapPickArmed ||
        _placingBuilding is not null || _placingRecruitmentTemplate is not null;

    private bool IslandHasUnits() =>
        _selectedArmy is not null || _selectedArmies.Count != 0 ||
        _selectedFleet is not null || _selectedFleets.Count != 0 || _supportSelected.Count != 0;

    // This callback has no editor, diplomacy, command or placement dispatch.
    // Reuse the normal inspection card, including its access restrictions.
    private void OpenIslandForInspection(GlobePick pick)
    {
        if (!IslandInspectionIdle()) return;
        if (pick.Nation is null || pick.ProvinceId <= 0) return;
        RememberMapPick(pick);
        ShowMapSelection(pick);
    }
}
