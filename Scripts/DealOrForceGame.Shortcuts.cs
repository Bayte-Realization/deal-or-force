using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private void RouteCampaignKey(InputEventKey key)
    {
        // Escape on a focused button belongs to the top panel. A text editor
        // releases focus separately and consumes the first Escape.
        if (key.Keycode == Key.Escape &&
            GetViewport().GuiGetFocusOwner() is Control focused && focused is not (LineEdit or TextEdit))
            focused.ReleaseFocus();

        if (RouteNavigationKey(key)) return;
        if (RoutePopoverKey(key)) return;
        if (RouteTextEntryKey(key)) return;
        if (RouteConsoleKey(key)) return;
        if (RouteResearchOrSupportKey(key)) return;
        if (TryViewCommand(key) || TryFreeCameraCommand(key) || TryCampaignCommand(key))
        {
            GetViewport().SetInputAsHandled();
            return;
        }
        RouteClockAndShellKey(key);
    }

    private bool RouteNavigationKey(InputEventKey key)
    {
        if (HandleDiplomacySearchShortcut(key) || HandleRecruitmentWorkbenchShortcut(key))
        {
            GetViewport().SetInputAsHandled();
            return true;
        }

        if (_navigatorLayer is { Visible: true })
        {
            switch (key.Keycode)
            {
                case Key.Escape: CloseNavigator(); break;
                case Key.Down: MoveNavigator(1); break;
                case Key.Up: MoveNavigator(-1); break;
                default: return true; // Leave typing to the search field.
            }
            GetViewport().SetInputAsHandled();
            return true;
        }

        if ((key.CtrlPressed || key.MetaPressed) && Letter(key) is Key.K or Key.P)
        {
            ToggleNavigator();
            GetViewport().SetInputAsHandled();
            return true;
        }
        return false;
    }

    private bool RoutePopoverKey(InputEventKey key)
    {
        if (key.Keycode != Key.Escape || !CloseTransientPopover())
        {
            if (!FinanceOwnsInput()) return false;
            if (key.Keycode == Key.Escape) CloseSovereignFinance();
            else if (key.Keycode is not (Key.Space or Key.F2 or Key.F3 or Key.F7 or Key.F10)) return false;
        }
        GetViewport().SetInputAsHandled();
        return true;
    }

    private bool CloseTransientPopover()
    {
        if (CloseClassicDispatchArchive()) return true;
        if (IsNewShellActive && HasOpenShellTransientPopover && !IsEscapeBlockedBySystemModal() &&
            _subjectsModalLayer is not { Visible: true } && _recruitmentLayer is not { Visible: true })
        {
            HandleNewShellEscape();
            return true;
        }
        if (!MovementPanelOwnsEscape()) return false;
        CloseMovementPanel();
        return true;
    }

    private bool FinanceOwnsInput() =>
        _sovereignFinanceLayer is { Visible: true } && _handbookLayer is not { Visible: true } &&
        _developerConsoleLayer is not { Visible: true } && _pauseMenuLayer is not { Visible: true } &&
        _settingsLayer is not { Visible: true } && _saveLoadLayer is not { Visible: true };

    private bool RouteTextEntryKey(InputEventKey key)
    {
        // Reload remains available while typing in the console or searching for a country.
        if (key.CtrlPressed && key.ShiftPressed && Letter(key) == Key.R)
        {
            ReloadThroughConsole();
            GetViewport().SetInputAsHandled();
            return true;
        }
        var focus = GetViewport().GuiGetFocusOwner();
        if (focus is not (LineEdit or TextEdit)) return false;
        if (key.Keycode == Key.Escape)
        {
            focus.ReleaseFocus();
            GetViewport().SetInputAsHandled();
        }
        return true;
    }

    private void ReloadThroughConsole()
    {
        EnsureScreen("console", BuildDeveloperConsole);
        if (_developerConsoleLayer is null) return;
        if (!_developerConsoleLayer.Visible) ToggleDeveloperConsole();
        ExecuteDeveloperCommand("reload");
    }

    private bool RouteConsoleKey(InputEventKey key)
    {
        if (key.Unicode is 96 or 126 || key.Keycode == Key.Quoteleft || key.PhysicalKeycode == Key.Quoteleft)
        {
            EnsureScreen("console", BuildDeveloperConsole);
            ToggleDeveloperConsole();
            GetViewport().SetInputAsHandled();
            return true;
        }
        if (key.Keycode == Key.Escape && !IsEscapeBlockedBySystemModal() && _recruitmentLayer is { Visible: true })
        { _recruitmentLayer.Hide(); GetViewport().SetInputAsHandled(); return true; }
        if (_developerConsoleLayer is { Visible: true })
        {
            if (key.Keycode == Key.Escape)
            {
                CloseDeveloperConsole();
                GetViewport().SetInputAsHandled();
            }
            return true;
        }
        return false;
    }

    private bool RouteResearchOrSupportKey(InputEventKey key)
    {
        if (key.Keycode != Key.Escape || IsEscapeBlockedBySystemModal()) return false;
        if (_researchLayer is { Visible: true }) CloseResearchScreen();
        else if (_doctrineLayer is { Visible: true }) CloseDoctrineScreen();
        else if (_supportLayer is { Visible: true })
        {
            if (_supportTargetArmed) CancelSupportRebase();
            else if (_supportSelected.Count > 0) ClearSupportMapSelection();
            else CloseSupportScreen();
        }
        else return false;
        GetViewport().SetInputAsHandled();
        return true;
    }

    private bool TryViewCommand(InputEventKey key)
    {
        switch (key.Keycode)
        {
            case Key.F10: ToggleFreeCamera(); break;
            case Key.F7: ToggleObserverMode(); break;
            case Key.F4 when _observerMode: WatchWorld(); break;
            case Key.F9 when key.CtrlPressed:
            case Key.Escape when _interfaceHidden: ToggleInterfaceHidden(); break;
            default: return false;
        }
        return true;
    }

    private bool TryFreeCameraCommand(InputEventKey key)
    {
        if (_globe is not { FreeCamera: true }) return false;
        switch (Letter(key))
        {
            case Key.G:
                _globe.SetFreeOrbit(!_globe.FreeOrbiting);
                break;
            case Key.T:
                _globe.SetFreeOrbit(true);
                _globe.SetFreeAutoOrbit(_globe.FreeAutoOrbit > 0.0001f ? 0f : 0.09f);
                break;
            case Key.C:
                _globe.SetFreeSmoothing(!_globe.FreeSmoothing);
                break;
            case Key.H:
                _freeCameraReadoutVisible = !_freeCameraReadoutVisible;
                break;
            default:
                return false;
        }
        RefreshFreeCameraReadout();
        return true;
    }

    private bool TryCampaignCommand(InputEventKey key)
    {
        if (key.Keycode == Key.F3) ToggleMapSmoothing();
        else if (key.Keycode == Key.Escape) return ExitCameraOrOrders();
        else if (key.Keycode == Key.F5) QuickSave();
        else if (key.Keycode == Key.F9) QuickLoad();
        else if (CanToggleDirector(key)) ToggleDirectorCamera();
        else return TryHudCommand(key);
        return true;
    }

    private bool ExitCameraOrOrders()
    {
        if (_globe is { FreeCamera: true })
        {
            ToggleFreeCamera();
            return true;
        }
        return OrdersVisible && !IsEscapeBlockedBySystemModal() && !EvaluateAnyShellModalOpen() &&
            BackFromArmyOrderMode();
    }

    private bool CanToggleDirector(InputEventKey key) =>
        Letter(key) == Key.F && DirectorWatching && _hudLayer is { Visible: true } &&
        _globe is not { FreeCamera: true } && !key.ShiftPressed && !CommandModifier(key) &&
        !IsAnyShellModalOpen();

    private bool CampaignHudActive => _campaign is not null && _hudLayer is { Visible: true };

    private static bool CommandModifier(InputEventKey key) => key.CtrlPressed || key.AltPressed || key.MetaPressed;

    private bool TryHudCommand(InputEventKey key)
    {
        if (!CampaignHudActive) return false;
        if (key.Keycode == Key.F1) ToggleHandbook();
        else if (key.Keycode == Key.Home) FocusOwnCapital();
        else if (key.Keycode == Key.F6) ToggleShowcasePan();
        else if (key.Keycode == Key.F12) ToggleNightLights();
        else return false;
        return true;
    }

    private bool CloseOrderOrShell()
    {
        if (!IsEscapeBlockedBySystemModal() && !EvaluateAnyShellModalOpen() &&
            CancelArmyPointOrder(includeToolbar: true)) return true;
        if (!IsNewShellActive || !CampaignHudActive || !_newShellBuilt || _shell is null) return false;
        HandleNewShellEscape();
        return true;
    }

    private bool TryShellOrSpeed(InputEventKey key)
    {
        if (!CampaignHudActive || CommandModifier(key)) return false;
        if (IsNewShellActive && HandleNewShellHotkey(key)) return true;
        var step = SpeedKey(key);
        if (step is >= 1 and <= 8) { SetSpeed(step, resume: false); return true; }
        if (step == 0) return false;
        SetSpeed(_speed + (step > 0 ? 1 : -1), resume: false);
        return true;
    }

    // Digits and +/- choose the pace without resuming. Space belongs to the clock
    // and is consumed outside a campaign too, to avoid activating a focused button.
    private void RouteClockAndShellKey(InputEventKey key)
    {
        var modalBlocking = IsSystemModalBlockingCampaignInput();
        if (key.Keycode == Key.Escape && CloseOrderOrShell())
        {
            GetViewport().SetInputAsHandled();
            return;
        }
        if (modalBlocking) return;
        if (!TryShellOrSpeed(key))
        {
            if (key.Keycode != Key.Space && key.PhysicalKeycode != Key.Space) return;
            if (CampaignHudActive) TogglePause();
        }
        GetViewport().SetInputAsHandled();
    }
}
