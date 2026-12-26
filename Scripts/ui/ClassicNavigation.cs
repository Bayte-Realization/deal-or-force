using System;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    // Close callbacks and the destination both request a rail refresh. Flush
    // only after the outer navigation has committed its final visible layers.
    private int _screenChangeDepth;
    private bool _refreshRailOnReturn;

    private void OpenScreen(string screen)
    {
        using var step = new FrameSeams.Step("navigation", FrameSeams.WatchedMenu(screen));
        _screenChangeDepth++;
        try { OpenScreenCore(screen); }
        finally
        {
            if (--_screenChangeDepth == 0 && _refreshRailOnReturn)
            {
                _refreshRailOnReturn = false;
                UpdateScreenButtons();
            }
        }
    }

    private void OpenScreenCore(string screen)
    {
        CancelConstructionPlacement();
        CancelRecruitmentPlacement();
        if (screen == "Situation") { OpenSituationRoom(); return; }
        if (screen == "Mods") { OpenModPanels(); return; }
        LeaveTopLevelOverlays();
        if (!MechanicFeatures.ScreenEnabled(_campaign, screen)) return;

        RecordHistoryScreen(screen);
        _sideScreenBuiltKey = DossierKeyFor(screen);
        if (screen == "Diplomacy") MarkFirstStep("diplomacy");
        if (screen == "Conflicts") { OpenConflictsScreen(); return; }
        if (screen == "State Affairs") MarkFirstStep("budget");
        LeavePlanningOverlays(screen);
        if (screen == "Research") { OpenResearchScreen(); return; }
        if (screen == "Doctrines") { OpenDoctrineScreen(); return; }

        if (_stateAffairsLayer is not null) _stateAffairsLayer.Visible = false;
        if (_fleetPanel is not null) _fleetPanel.Visible = false;
        PrepareDossierTabs(screen);
        if (OpenWorkspace(screen) || TryOpenNewShellScreen(screen)) return;
        LeaveWorkspaces();
        RefreshSideScreenContents(screen);
    }

    private void LeaveTopLevelOverlays()
    {
        if (_modPanelsLayer is not null) _modPanelsLayer.Visible = false;
        if (_situationLayer is not null) _situationLayer.Visible = false;
        _situationReturn = "";
        if (_sovereignFinanceLayer is not null) _sovereignFinanceLayer.Visible = false;
    }

    private void LeavePlanningOverlays(string destination)
    {
        if (_conflictsLayer is not null) _conflictsLayer.Visible = false;
        if (destination != "Laws") if (_policyLayer is not null) _policyLayer.Visible = false;
        if (destination != "Support" && _supportLayer is { Visible: true }) CloseSupportScreen();
        if (_resourceAtlasPanel is not null) _resourceAtlasPanel.Visible = false;
        if (_researchLayer is not null) _researchLayer.Visible = false;
        if (_doctrineLayer is not null) _doctrineLayer.Visible = false;
    }

    private bool OpenWorkspace(string screen)
    {
        switch (screen)
        {
            case "Ledger": OpenLedger(); return true;
            case "State Affairs": OpenStateAffairs(); return true;
            case "Diplomacy": OpenDiplomacyScreen(); return true;
            case "Wars":
            case "War": OpenWarLedger(); break;
            case "Trade": OpenTradeScreen(); break;
            case "Production": OpenProductionScreen(); break;
            case "Support": OpenSupportScreen(); break;
            default: return false;
        }
        UpdateScreenButtons();
        return true;
    }

    private void LeaveWorkspaces()
    {
        if (IsNewShellActive)
        {
            if (IsNewShellEconomyOpen) CloseNewShellEconomyWorkspace();
            if (_shell?.WorkPanel.IsVisible == true) CloseNewShellWorkPanel(unpinnedOnly: false);
        }
        if (_ledgerLayer is not null) _ledgerLayer.Visible = false;
        if (_warLedgerLayer is not null) _warLedgerLayer.Visible = false;
        if (_diplomacyLayer is not null) _diplomacyLayer.Visible = false;
        if (_tradeScreenLayer is not null) _tradeScreenLayer.Visible = false;
        if (_productionLayer is not null) _productionLayer.Visible = false;
        if (_supportLayer is not null) _supportLayer.Visible = false;
    }

    private readonly record struct DossierKey(string Screen, string Tab, int? Player, int Period);
    private DossierKey _sideScreenBuiltKey;

    private DossierKey DossierKeyFor(string screen) =>
        new(screen, _dossierTab, _campaign?.Player?.Id, (_campaign?.ElapsedDays ?? 0) / SideScreenInterval(screen));

    // Expensive formable cards update monthly, opportunities weekly, other pages daily.
    private int SideScreenInterval(string screen) => screen != "Decisions" ? 1 :
        _dossierTab == "Formables" ? 30 : _dossierTab == "Opportunities" ? 7 : 1;

    private bool SideScreenDue()
    {
        if (InterfaceInteractionGuard.Busy(_sidePanel)) return false;
        var focus = GetViewport().GuiGetFocusOwner();
        if (focus is LineEdit or TextEdit or SpinBox && _sidePanel.IsAncestorOf(focus)) return false;
        return DossierKeyFor(_openScreen) != _sideScreenBuiltKey;
    }

    private void RefreshSideScreenContents(string screen)
    {
        PrepareSidePanel(screen);
        switch (screen)
        {
            case "Nation": ShowNationDossier(_selectedNation ?? _campaign.Player); break;
            case "Economy": ShowEconomyScreen(); break;
            case "Laws": ShowPoliticalPolicies(); break;
            case "Military": ShowMilitaryDossier(_campaign.Player); break;
            case "Diplomacy": ShowCountryInteraction(_selectedNation ?? _campaign.Player, "Diplomatic overview"); break;
            case "Decisions": ShowDecisionsScreen(); break;
        }
        ApplyDossierTab();
    }

    private void PrepareSidePanel(string screen)
    {
        if (_selectedUnclaimed is not null) ClearRegionSelection();
        _sideScreenBuiltKey = DossierKeyFor(screen);
        _openScreen = screen;
        _sidePanel.Visible = true;
        SetArmyPanelVisible(false);
        _countryActions.Visible = false;
        HideRegionInteractionControls();
        _economyControls.Visible = screen == "Economy";
        _decisionControls.Visible = screen == "Decisions";
        _battleDetailControls.Visible = false;
        _militarySpending.Visible = screen == "Military";
        _militarySpendingReadout.Visible = screen == "Military";
        if (TouchDossierOpen()) LayoutCampaignDossier();
        UpdateScreenButtons();

        var player = _campaign.Player;
        var nation = _selectedNation ?? player;
        _sideTitle.Text = Tr(screen);
        _sideBody.Text = "";
        ShowSideFlag(screen is "Economy" or "Military" ? player.Tag : screen is "Nation" or "Diplomacy" ? nation.Tag : "");
        ClearDetail();
        RefreshSideLinks(screen);
    }
}
