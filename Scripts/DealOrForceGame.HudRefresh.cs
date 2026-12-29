using System;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private ulong _lastFastHudRefreshMsec;
    private int _classicFastStagger;
    private int _lastNamesDay = int.MinValue;
    private int _lastNamesMapRev = int.MinValue;
    private int _lastNamesOwnerRev = int.MinValue;
    private string _lastNamesLang = "";

    // This is on the frame fence. Query the current layers directly. They
    // are lazy and can be created or replaced as the player opens panels.
    private bool AnyLegacyModalOrScreenVisible() =>
        !IsNewShellActive || HasLegacyDiplomacy() || HasLegacyCabinet() || HasLegacyOrders();

    private bool HasLegacyDiplomacy() =>
        _eventLayer is { Visible: true } || _peaceOfferLayer is { Visible: true } ||
        _situationLayer is { Visible: true } || _warLedgerLayer is { Visible: true } ||
        _diplomacyLayer is { Visible: true } || _conflictsLayer is { Visible: true } ||
        (_dealInboxVisible && IsInstanceValid(_dealComposer));

    private bool HasLegacyCabinet() =>
        _ledgerLayer is { Visible: true } || _stateAffairsLayer is { Visible: true } ||
        _sovereignFinanceLayer is { Visible: true } || _policyLayer is { Visible: true } ||
        _tradeScreenLayer is { Visible: true } || _productionLayer is { Visible: true } ||
        _researchLayer is { Visible: true } || _countryCard is { Visible: true };

    private bool HasLegacyOrders() =>
        _doctrineLayer is { Visible: true } || _supportLayer is { Visible: true } ||
        _formationBar is { Visible: true } || _armyPanel is { Visible: true } ||
        _sidePanel is { Visible: true } || _fleetPanel is { Visible: true } ||
        _recruitmentLayer is { Visible: true };

    private void Refresh()
    {
        var world = _campaign;
        if (world is null) return;
        using var timing = FrameSeams.Hud("hud_refresh");
        _bgHudRefreshDue = false;
        if (_simRunner.Campaign is not null && !ReferenceEquals(_simRunner.Campaign, world))
            _simRunner.Stop();
        if (!ReferenceEquals(_simRunner.Campaign, world) || !_simRunner.IsActive ||
            world.AccessGate.IsHeldByCurrentThread)
        {
            RefreshLiveHud();
            return;
        }

        SyncPausedHudSnapshotIfStale();
        if (world.TryEnterRead(0, requestWindowOnMiss: false))
        {
            try { RefreshLiveHud(); }
            finally { world.ExitRead(); }
            return;
        }
        // Never block a gesture on the simulation worker. Only the snapshot
        // and clock are safe until the next successful read.
        if (IsNewShellActive)
        {
            TickNewShell(0.0, allowLiveReads: false);
            _shell?.DatePlate.RefreshClock();
        }
        _bgHudRefreshDue = true;
    }

    private void RefreshLiveHud()
    {
        using (FrameSeams.Hud("hud_observer")) SyncObserverCommandGate();
        var player = _campaign.Player;
        if (player is null)
        {
            // An unseated observer still needs the world clock and alerts.
            if (IsNewShellActive) RefreshNewShell();
            else RefreshAlertsOfNobody();
            return;
        }

        RefreshPendingDecisions(player);
        // Consume incoming papers before building the shell. Refreshing the
        // same inbox twice also rebuilt an open negotiation on the same frame.
        var useShell = IsNewShellActive;
        if (useShell)
        {
            using (FrameSeams.Hud("hud_inbox")) RefreshNegotiationNotifications(allowShellRefresh: false);
            using (FrameSeams.Hud("hud_shell")) RefreshNewShell();
        }

        var fastForward = !_campaign.IsPaused && _speed >= 7;
        var policy = SmoothTimePacer.MainThreadPolicy(ActiveSmoothTimeMode(), _speed, _isMobileRuntime);
        if (!HudIntervalReached(fastForward, policy))
        {
            if (!useShell) RefreshDatePlate(player);
            return;
        }

        RefreshMapNamesIfDue(fastForward, policy);
        using (FrameSeams.Hud("hud_audio")) RefreshStrategicAudio();
        if (useShell) RefreshShellAlerts();
        else RefreshClassicHud(player, fastForward);
        if (!fastForward || !_hudThrottle.ShouldThrottle(true, Time.GetTicksMsec()))
            RefreshOpenPanels();
    }

    private void RefreshPendingDecisions(Nation player)
    {
        using var timing = FrameSeams.Hud("hud_events");
        if (_eventLayer is not null || _campaign.PendingEvents.Count > 0)
        {
            EnsureScreen("events", BuildEventInterface);
            RefreshEventInterface();
        }
        if (_peaceOfferLayer is not null || PeaceOffers.AwaitingAnswer(_campaign, player.Id).Count > 0)
        {
            EnsureScreen("peace_offer", BuildPeaceOfferInterface);
            RefreshPeaceOfferInterface();
        }
    }

    private bool HudIntervalReached(bool fastForward, MainThreadFramePolicy policy)
    {
        if (!fastForward)
        {
            _lastFastHudRefreshMsec = 0;
            return true;
        }
        var now = Time.GetTicksMsec();
        var gap = _hudThrottle.ComputeMinGap(true, policy.FastHudRefreshGapMs);
        if (_lastFastHudRefreshMsec != 0 && now - _lastFastHudRefreshMsec < gap) return false;
        _lastFastHudRefreshMsec = now;
        return true;
    }

    private void RefreshMapNamesIfDue(bool fastForward, MainThreadFramePolicy policy)
    {
        var lang = Loc.Language;
        if (!policy.CountryNamesDue(_lastNamesDay, _campaign.ElapsedDays, fastForward) &&
            _lastNamesMapRev == _campaign.MapRevision && _lastNamesOwnerRev == _campaign.OwnershipRevision &&
            string.Equals(_lastNamesLang, lang, StringComparison.Ordinal)) return;

        _lastNamesDay = _campaign.ElapsedDays;
        _lastNamesMapRev = _campaign.MapRevision;
        _lastNamesOwnerRev = _campaign.OwnershipRevision;
        _lastNamesLang = lang;
        using (FrameSeams.Hud("hud_names")) _globe?.RefreshCountryNames();
    }

    private void RefreshShellAlerts()
    {
        using var timing = FrameSeams.Hud("hud_alerts");
        RefreshNuclearAlert();
        if (_situationLayer is { Visible: true }) RefreshSituationRoom();
    }

    private void RefreshClassicHud(Nation player, bool fastForward)
    {
        using (FrameSeams.Hud("hud_notices")) RefreshNegotiationNotifications(allowShellRefresh: false);
        using var timing = FrameSeams.Hud("hud_classic");
        RefreshWorldStrip();
        RefreshTopBar(player);
        if (!fastForward)
        {
            RefreshSituationRoom();
            RefreshSituationDesk();
            RefreshStrategicHud();
            return;
        }

        // Stagger the heavy classic panels across fast-forward frames.
        switch (_classicFastStagger++ & 3)
        {
            case 0: RefreshSituationRoom(); break;
            case 1: RefreshSituationDesk(); break;
            case 2: RefreshStrategicHud(); break;
            default: RefreshSituationRoom(); RefreshStrategicHud(); break;
        }
    }

    private static bool CanRefreshPanel(Control layer) =>
        layer is { Visible: true } && !InterfaceInteractionGuard.Busy(layer);

    private void RefreshOpenPanels()
    {
        using var timing = FrameSeams.Hud("hud_panels");
        if (!InterfaceInteractionGuard.PressIn(_battleDetailControls)) RefreshBattleDossier();
        if (CanRefreshPanel(_ledgerLayer)) RefreshLedger();
        RefreshRecruitment();
        RefreshCabinetPanels();
        RefreshMilitaryPanels();
        RefreshDevelopmentPanels();
        if (_armyPanel is not { Visible: true }) RefreshVisibleDossier();
        else if (!InterfaceInteractionGuard.PressIn(_armyPanel)) RefreshArmyPanel();
    }

    private void RefreshDevelopmentPanels()
    {
        if (CanRefreshPanel(_tradeScreenLayer)) RefreshTradeScreen();
        if (CanRefreshPanel(_productionLayer)) RefreshProductionScreen();
        if (CanRefreshPanel(_supportLayer)) RefreshSupportScreen();
        if (CanRefreshPanel(_researchLayer)) RefreshResearchScreen();
    }

    private void RefreshCabinetPanels()
    {
        if (CanRefreshPanel(_stateAffairsLayer)) RefreshStateAffairs();
        if (CanRefreshPanel(_sovereignFinanceLayer)) RefreshSovereignFinanceWorkspace();
        if (CanRefreshPanel(_warLedgerLayer)) RefreshWarLedger();
        if (CanRefreshPanel(_diplomacyLayer)) RefreshDiplomacyScreen(periodic: true);
        if (CanRefreshPanel(_policyLayer)) RefreshPolicyWorkspace();
    }

    private void RefreshMilitaryPanels()
    {
        if (CanRefreshPanel(_doctrineLayer)) RefreshDoctrineScreen();
        if (CanRefreshPanel(_conflictsLayer)) RefreshConflictsScreen();
    }

    private void RefreshVisibleDossier()
    {
        if (!CanRefreshPanel(_sidePanel) || _openScreen is not ("Wars" or "Military" or "Economy" or "Nation" or "Decisions" or "Laws")
            || !SideScreenDue()) return;
        var panel = _dossierScroll;
        var scroll = panel.ScrollVertical;
        RefreshSideScreenContents(_openScreen);
        var expected = _sideScreenBuiltKey;
        Callable.From(() =>
        {
            if (_sideScreenBuiltKey == expected && ReferenceEquals(panel, _dossierScroll) &&
                IsInstanceValid(panel) && panel.IsVisibleInTree())
                panel.ScrollVertical = scroll;
        }).CallDeferred();
    }
}
