using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    public override void _UnhandledInput(InputEvent inputEvent)
    {
        if (BlocksMapDispatch(inputEvent))
        {
            GetViewport().SetInputAsHandled();
            return;
        }
        // Escape while the workshop is up is answered in `_Input`, which runs first - see
        // there. Nothing else in the campaign hears a key while that window covers it.
        if (IsInstanceValid(_authorCanvas)) return;
        if (_isLoading || !_startupComplete) return;
        if (inputEvent is InputEventKey && GetViewport().GuiGetFocusOwner() is LineEdit or TextEdit) return;
        if (_developerConsoleLayer is { Visible: true }) return;
        if (_sovereignFinanceLayer is { Visible: true }) return;
        // A workspace covers the navigation that opened it, so Escape is the way back out of
        // it - the same answer the province card and the diplomacy menu already give.
        if (inputEvent is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape } &&
            CloseVisibleCampaignScreen())
        {
            GetViewport().SetInputAsHandled();
            return;
        }
        HandleProjectionHotkey(inputEvent);
        if (GetViewport().IsInputHandled()) return;
        if (inputEvent is InputEventKey { Pressed: true, Echo: false } key && TryMapKey(key))
        {
            GetViewport().SetInputAsHandled();
            return;
        }
        if (inputEvent.IsActionPressed("ui_cancel")) BackFromMap();
    }

    private bool BlocksMapDispatch(InputEvent inputEvent) =>
        IsInstanceValid(_campaignFaultCanvas) ||
        IsInstanceValid(_nuclearStrikeComposer) || IsInstanceValid(_warDeclaration) ||
        _mediaLibraryLayer is { Visible: true } || _mapModeDrawerLayer is { Visible: true } ||
        IsInstanceValid(_dealComposer) ||
        (_situationLayer is { Visible: true } && !inputEvent.IsActionPressed("ui_cancel")) ||
        IsInstanceValid(_ultimatumComposer);

    private bool TryMapKey(InputEventKey key)
    {
        if (TrySplitMapSelection(key)) return true;
        // The global brake (Ctrl+Alt+H) takes precedence over an individual halt.
        if (key.Keycode != Key.Escape && HandleControlsShortcut(key)) return true;
        if (_hudLayer is not { Visible: true }) return false;
        if (_selectedArmies.Count == 0) return TryRegionIconsKey(key);
        if (!CanIssueArmyHotkey()) return false;
        return TryArmyHotkey(key);
    }

    private bool TrySplitMapSelection(InputEventKey key)
    {
        if (_hudLayer is not { Visible: true } || _selectedArmies.Count != 0 ||
            !Input.IsKeyPressed(Key.Ctrl) || Letter(key) != Key.X) return false;
        if (_selectedFleet is null || _fleetPanel is not { Visible: true }) return SplitSupportSelection();
        SplitSelectedFleet();
        return true;
    }

    private bool TryRegionIconsKey(InputEventKey key)
    {
        if (Letter(key) != Key.B || key.CtrlPressed || key.AltPressed || key.ShiftPressed || key.MetaPressed)
            return false;
        ToggleMapRegionIconsSetting();
        ApplySetting("map_region_icons");
        RefreshMapVisualToggles();
        return true;
    }

    private bool CanIssueArmyHotkey() =>
        _rosterChoiceSource is null && !ObserverUiRules.IsObserving(_campaign, _observerMode) &&
        !IsSystemModalBlockingCampaignInput() && !EvaluateAnyShellModalOpen() &&
        _campaign?.Player is { IsHuman: true };

    private void HaltOrDetach(InputEventKey key)
    {
        LeaveArmyOrderMode();
        if (Input.IsKeyPressed(Key.Ctrl)) DetachSelectedDivisions();
        else if (Input.IsKeyPressed(Key.Shift)) ReturnSelectedDivisionsToPlan();
        else if (key.AltPressed || Input.IsKeyPressed(Key.Alt)) CancelSelectedQueuedOrders();
        else HaltSelectedDivisions();
    }

    private bool TryArmyHotkey(InputEventKey key)
    {
        switch (Letter(key))
        {
            case Key.H:
                HaltOrDetach(key);
                return true;
            case Key.B when Input.IsKeyPressed(Key.Ctrl):
                if (!_redeploymentArmed) LeaveArmyOrderMode();
                ToggleStrategicRedeployment();
                return true;
            case Key.Delete:
                DisbandSelectedDivisions();
                return true;
            case Key.X when Input.IsKeyPressed(Key.Ctrl):
                SplitSelectionInHalf();
                return true;
            case Key.G when Input.IsKeyPressed(Key.Ctrl):
                ToggleDrawing(Simulation.FrontLineKind.AreaDefence);
                return true;
            case Key.F when Input.IsKeyPressed(Key.Ctrl):
                CyclePlanCohesion();
                return true;
            default:
                return false;
        }
    }

    private void BackFromMap()
    {
        if (!IsEscapeBlockedBySystemModal() && !EvaluateAnyShellModalOpen() &&
            BackFromArmyOrderMode())
        { GetViewport().SetInputAsHandled(); return; }
        if (_handoverLayer is { Visible: true }) return;

        // A single Back closes one layer, leaving its opener in place.
        if (!CloseTopDialog() && !CloseTopWorkspace() && !CloseMapPopup())
            BackFromMapSelection();
        GetViewport().SetInputAsHandled();
    }

    private bool CloseTopDialog()
    {
        if (_mechanicsLayer is { Visible: true })
            HideWorldMechanics();
        else if (_settingsLayer is { Visible: true })
            HideSettings();
        else if (_saveLoadLayer is { Visible: true })
            HideSaveLoadInterface();
        else if (_networkLayer is { Visible: true })
            CloseNetworkMultiplayer();
        else if (_handbookLayer is { Visible: true })
            CloseHandbook();
        else if (_peaceLayer is { Visible: true })
            ClosePeaceConference();
        else if (_defconLayer is { Visible: true })
            CloseDefconOverview();
        else if (_pauseMenuLayer is { Visible: true })
            HidePauseMenu();
        else return false;
        return true;
    }

    private bool CloseTopWorkspace()
    {
        if (_stateAffairsLayer is { Visible: true })
            CloseStateAffairs();
        else if (_sovereignFinanceLayer is { Visible: true })
            CloseSovereignFinance();
        else if (_ledgerLayer is { Visible: true })
            CloseLedger();
        else if (_warLedgerLayer is { Visible: true })
            CloseWarLedger();
        else if (_diplomacyLayer is { Visible: true })
            CloseDiplomacyScreen();
        else if (_conflictsLayer is { Visible: true })
            CloseConflictsScreen();
        else if (_policyLayer is { Visible: true })
            ClosePolicyWorkspace();
        else if (_tradeScreenLayer is { Visible: true })
            CloseTradeScreen();
        else if (_productionLayer is { Visible: true })
            CloseProductionScreen();
        else return false;
        return true;
    }

    private bool CloseMapPopup()
    {
        if (_splitMovePopup is { IsPopupOpen: true })
            _splitMovePopup.ClosePopup();
        else if (_quickRecruitLayer is { Visible: true })
            CloseQuickRecruitPopup();
        else if (_provinceCardLayer is not null && IsInstanceValid(_provinceCardLayer) && _provinceCardLayer.Visible)
            CloseProvinceCard();
        else if (_compactProvincePopover is { Visible: true })
            CloseCompactProvincePopover();
        else if (_fleetPanel is { Visible: true })
            CloseFleetPanel();
        else return false;
        return true;
    }

    private void BackFromMapSelection()
    {
        if (_armyPanel is { Visible: true })
        {
            // Divisions and formations are one selection on the map, and Escape lets go of both.
            ClearArmySelectionAndClose();
            if (_supportSelected.Count > 0) ClearSupportMapSelection();
        }
        else if (_supportSelected.Count > 0)
            ClearSupportMapSelection();
        else if (_resourceAtlasPanel is { Visible: true })
            _globe.SetMapMode(StrategicMapMode.Political);
        else if (_movementPanel is { Visible: true })
            CloseMovementPanel();
        else if (_sidePanel.Visible && _dossierReturnArmyIds is not null)
            ReturnToArmyOrders();
        else if (_sidePanel.Visible)
            CloseSidePanel();
        else if (MapSelectionShowing || _regionCard is { Visible: true })
            CloseMapSelection();
        else if (_pickerLayer is { Visible: true })
            ShowMainMenu();
        else if (_hudLayer.Visible)
            ShowPauseMenu();
    }
}
