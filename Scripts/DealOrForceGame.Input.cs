using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    // A true route stops campaign dispatch. The owner marks the event handled only
    // when it actually consumes it. Search and editor fields still need GUI input.
    public override void _Input(InputEvent inputEvent)
    {
        if (_menuWorkshopExit is not null)
        {
            if (IsInstanceValid(_authorCanvas)) HandleWorkshopKeys(inputEvent);
            return;
        }
        ObserveCampaignInput(inputEvent);
        if (CancelDeferredMapGesture(inputEvent)) return;
        ButtonFocusPresentation.Observe(GetViewport(), inputEvent);
        if (RouteStartupInput(inputEvent)) return;
        if (RouteForegroundInput(inputEvent)) return;
        if (RouteWorkspaceInput(inputEvent)) return;
        if (RoutePopupInput(inputEvent)) return;
        if (inputEvent is InputEventKey { Pressed: true, Echo: false } key)
            RouteCampaignKey(key);
    }

    private void ObserveCampaignInput(InputEvent inputEvent)
    {
        NoteFrameInput();
        if (_recoveryStart != 0 && _recoveryPointer == 0 && inputEvent is InputEventMouseButton { Pressed: true })
            _recoveryPointer = System.Diagnostics.Stopwatch.GetTimestamp();
        if (!_pauseMenuPrepared && inputEvent is InputEventScreenTouch contact && PauseTouch)
        {
            var bit = 1u << contact.Index;
            if (contact.Pressed && !contact.Canceled) _pauseContacts |= bit;
            else _pauseContacts &= ~bit;
        }
    }

    private bool CancelDeferredMapGesture(InputEvent inputEvent)
    {
        if (inputEvent is not (InputEventScreenTouch { Pressed: true } or
            InputEventMouseButton { Pressed: true, Device: not -1 } or
            InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape })) return false;
        if (_globe?.CancelPendingMapInput(inputEvent) != true) return false;
        GetViewport().SetInputAsHandled();
        return true;
    }

    private bool RouteStartupInput(InputEvent inputEvent)
    {
        // Loading can yield before any covered panel exists. Gate BEFORE dispatching
        // to helpers or authoring dialogs, not half way through the input chain.
        if (_isLoading || !_startupComplete)
        {
            if (inputEvent is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape } && IsInstanceValid(_loadingScreen))
                _loadingScreen.RequestCancel();
            if (inputEvent is InputEventKey loadingKey &&
                !(IsInstanceValid(_loadingScreen) && _loadingScreen.CanDismiss &&
                    loadingKey.Keycode is Key.Enter or Key.Space or Key.Tab or Key.Up or Key.Down))
                GetViewport().SetInputAsHandled();
            return true;
        }
        if (IsInstanceValid(_campaignFaultCanvas))
        {
            if (inputEvent is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape })
            {
                DismissCampaignFault();
                GetViewport().SetInputAsHandled();
            }
            return true;
        }
        return false;
    }

    private bool RouteForegroundInput(InputEvent inputEvent)
    {
        if (IsInstanceValid(_nuclearStrikeComposer))
        { HandleDecisionInput(_nuclearStrikeComposer, inputEvent, CloseNuclearStrikeReview, war: true); return true; }
        if (_mediaLibraryLayer is { Visible: true }) { HandleMediaLibraryInput(inputEvent); return true; }
        if (IsMapFilmOpen) { HandleMapFilmInput(inputEvent); return true; }
        if (_countryRankingsLayer is { Visible: true }) { HandleCountryRankingsInput(inputEvent); return true; }
        if (_releaseModalLayer is { Visible: true })
        {
            if (inputEvent is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape })
            { CloseReleaseCountryModal(); GetViewport().SetInputAsHandled(); }
            return true;
        }
        if (IsInstanceValid(_warDeclaration))
        {
            HandleDecisionInput(_warDeclaration, inputEvent, CloseWarDeclaration, war: true);
            return true;
        }
        if (IsInstanceValid(_allianceProposalReview))
        {
            HandleDecisionInput(_allianceProposalReview, inputEvent, CloseAllianceProposalReview, war: true);
            return true;
        }
        return false;
    }

    private bool RouteWorkspaceInput(InputEvent inputEvent)
    {
        // The big trees are read before the map is: a wheel over a graph is a wheel about the
        // graph, and must not also march the camera or scroll the page behind it.
        if (HandleTreeViewportInput(inputEvent)) return true;
        if (IsInstanceValid(_regionGroupBuild) && inputEvent is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape })
        { CloseRegionGroupBuild(); GetViewport().SetInputAsHandled(); return true; }
        if (HandleMapControlsInput(inputEvent)) return true;
        if (HandleSituationEscape(inputEvent)) return true;
        if (IsInstanceValid(_dealComposer))
        {
            HandleDecisionInput(_dealComposer, inputEvent, CloseDealComposer);
            return true;
        }
        if (IsInstanceValid(_ultimatumComposer))
        {
            HandleDecisionInput(_ultimatumComposer, inputEvent, CloseUltimatumComposer);
            return true;
        }
        if (HandleConstructionPlacementInput(inputEvent)) return true;
        if (HandleRecruitmentPlacementInput(inputEvent)) return true;
        if (IsInstanceValid(_authorCanvas))
        {
            // The World mechanics window opened over the workshop is the top one: Escape closes it, not the workshop.
            if (_mechanicsLayer is { Visible: true })
            {
                if (inputEvent is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape })
                {
                    GetViewport().SetInputAsHandled();
                    HideWorldMechanics();
                }
                return true;
            }
            HandleWorkshopKeys(inputEvent);
            return true;
        }
        return false;
    }

    private bool RoutePopupInput(InputEvent inputEvent)
    {
        if (inputEvent is InputEventMouseButton historyClick && HandleMouseHistoryButton(historyClick))
        {
            GetViewport().SetInputAsHandled();
            return true;
        }
        if (inputEvent is InputEventKey { Pressed: true, Echo: false } qaPopupKey &&
            ((_splitMovePopup is { IsPopupOpen: true } && _splitMovePopup.HandleKey(qaPopupKey)) ||
             HandleFocusedQuickAmountKey(qaPopupKey)))
        {
            GetViewport().SetInputAsHandled();
            return true;
        }
        return false;
    }
}
