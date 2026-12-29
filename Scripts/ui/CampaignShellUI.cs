using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    // A long simulation step must neither stall a touch nor drop it. Keep only the
    // latest navigation request. Country, page and action bindings change together
    // under one read. Commands and their side effects never enter this queue.
    private Action _pendingWorkspaceNavigation;
    private Campaign _pendingWorkspaceWorld;
    private Control _pendingWorkspaceLayer;

    private void NavigateWorkspace(Control layer, Action navigate)
    {
        CancelWorkspaceNavigation();
        if (_campaign is null || layer is not { Visible: true }) return;
        if (TryNavigateWorkspace(_campaign, navigate)) return;
        _pendingWorkspaceLayer = layer;
        _pendingWorkspaceWorld = _campaign;
        _pendingWorkspaceNavigation = navigate;
        GetTree().ProcessFrame += RetryWorkspaceNavigation;
    }

    private void CancelWorkspaceNavigation(Control layer = null)
    {
        if (layer is not null && layer != _pendingWorkspaceLayer) return;
        if (_pendingWorkspaceNavigation is null) return;
        if (IsInsideTree()) GetTree().ProcessFrame -= RetryWorkspaceNavigation;
        _pendingWorkspaceNavigation = null;
        _pendingWorkspaceWorld = null;
        _pendingWorkspaceLayer = null;
    }

    private void RetryWorkspaceNavigation()
    {
        if (_pendingWorkspaceWorld is null || _pendingWorkspaceWorld != _campaign ||
            _pendingWorkspaceLayer is not { Visible: true })
        {
            CancelWorkspaceNavigation();
            return;
        }
        TryNavigateWorkspace(_pendingWorkspaceWorld, _pendingWorkspaceNavigation);
    }

    private bool TryNavigateWorkspace(Campaign world, Action navigate)
    {
        if (!world.TryEnterRead(1, true)) return false;
        try
        {
            CancelWorkspaceNavigation();
            navigate();
            return true;
        }
        finally { world.ExitRead(); }
    }

    private HBoxContainer _dossierTabs;
    private ScrollContainer _dossierScroll;
    private string _dossierScreen = "";
    private string _dossierTab = "Overview";
    private string _detailGroup = "";
    private readonly Dictionary<string, Button> _dossierTabButtons = new();

    // Shared, restrained surfaces. Unlike the old ornamental nine-slices their visible
    // boundary and their layout boundary are the same rectangle, even on a small display.
    private static StyleBoxFlat ShellPanelStyle()
    {
        var style = new StyleBoxFlat
        {
            BgColor = Ui.Colour("shell.background"), BorderColor = Ui.Colour("shell.border"),
            ShadowColor = new Color(0, 0, 0, 0.24f),
            ShadowSize = 4, ShadowOffset = new Vector2(0, 2)
        };
        style.SetBorderWidthAll(1);
        style.SetContentMarginAll(1);
        style.SetCornerRadiusAll(4);
        return style;
    }

    /// <summary>Edge-only border for artwork-painted windows outside the campaign HUD.</summary>
    private static StyleBoxFlat ShellEdgeStyle()
    {
        var style = new StyleBoxFlat
        {
            DrawCenter = false,
            BorderColor = Ui.Colour("shell.border"),
            ShadowColor = new Color(0, 0, 0, 0.18f), ShadowSize = 3, ShadowOffset = new Vector2(0, 2)
        };
        style.SetBorderWidthAll(1);
        style.SetCornerRadiusAll(4);
        return style;
    }

    private static StyleBoxFlat ShellRowStyle(bool alternate, bool readOnly = false)
    {
        var accented = alternate && !readOnly;
        var style = new StyleBoxFlat
        {
            BgColor = Ui.Colour(alternate ? "shell.row_alternate" : "shell.row"),
            BorderColor = Ui.Colour(accented ? "button.primary_border" : "surface.line_faint", accented ? 0.72f : 0.45f),
            ContentMarginLeft = InterfaceSkin.Metric("shell.row_padding", 9),
            ContentMarginRight = InterfaceSkin.Metric("shell.row_padding", 9),
            ContentMarginTop = 4, ContentMarginBottom = 4
        };
        style.BorderWidthBottom = 1;
        if (accented) style.BorderWidthLeft = 1;
        style.SetCornerRadiusAll(3);
        return style;
    }

    /// <summary>
    /// Which campaign screen is up, and how to put it away - answered in one place.
    ///
    /// This used to be three parallel lists that had to agree by hand: a switch answering
    /// "is it open", a chain of "else if" answering "how do I close it", and a third naming the
    /// workspaces Escape may close. A screen added to one and not the others is exactly how a
    /// window stopped answering the key that closes it, so the three are now one table.
    /// </summary>
    private (bool Open, System.Action Close) CampaignScreen(string screen) => screen switch
    {
        "Situation"     => (_situationLayer?.Visible == true, CloseSituationRoom),
        "State Affairs" => (_stateAffairsLayer?.Visible == true, CloseStateAffairs),
        "Ledger"        => (_ledgerLayer?.Visible == true, () => _ledgerLayer.Visible = false),
        "Wars"          => (_warLedgerLayer?.Visible == true, () => _warLedgerLayer.Visible = false),
        "Diplomacy"     => (_diplomacyLayer?.Visible == true, CloseDiplomacyScreen),
        "Laws"          => (_policyLayer?.Visible == true, ClosePolicyWorkspace),
        "Doctrines"     => (_doctrineLayer?.Visible == true, CloseDoctrineScreen),
        "Trade"         => (_tradeScreenLayer?.Visible == true, CloseTradeScreen),
        "Production"    => (_productionLayer?.Visible == true, CloseProductionScreen),
        "Support"       => (_supportLayer?.Visible == true, CloseSupportScreen),
        "Research"      => (_researchLayer?.Visible == true, CloseResearchScreen),
        "Conflicts"     => (_conflictsLayer?.Visible == true, CloseConflictsScreen),
        "Mods"          => (_modPanelsLayer?.Visible == true, CloseModPanels),
        // An Economy that is only the sovereign-finance window; when that is closed, Economy is
        // an ordinary side panel (or the full-screen Economy workspace in the new shell).
        "Economy" when _sovereignFinanceLayer?.Visible == true => (true, CloseSovereignFinance),
        "Economy" when IsNewShellActive && IsNewShellEconomyOpen => (true, CloseNewShellEconomyWorkspace),
        "Nation" when IsNewShellActive && IsNewShellNationOpen => (true, () => CloseNewShellWorkPanel(unpinnedOnly: false)),
        // Everything without a layer of its own - the country card, the region dossier - shares
        // the one side panel.
        _ => (_sidePanel?.Visible == true && _openScreen == screen, CloseSidePanel),
    };

    private void ToggleCampaignScreen(string screen)
    {
        var (open, close) = CampaignScreen(screen);
        if (!open)
        {
            if (screen == "Nation")
                _selectedNation = ObserverUiRules.ResolveInspectedNation(_campaign, _selectedNation, preferLanded: true);
            OpenScreen(screen);
            return;
        }
        close();
        UpdateScreenButtons();
    }

    /// <summary>
    /// The workspaces that cover the navigation which opened them, in the order they are drawn
    /// over each other. A full-screen layer swallows the clicks meant for that navigation, so
    /// without a way out a player is shut inside the window they came to look at - and every
    /// other panel in the game (the province card, the diplomacy menu, the situation room, the
    /// media library) already answers Escape. These did not. The situation room and the province
    /// card answer it themselves and are deliberately not listed here.
    /// </summary>
    private static readonly string[] WorkspaceScreens =
    {
        "State Affairs", "Economy", "Ledger", "Wars", "Diplomacy", "Laws", "Doctrines",
        "Trade", "Production", "Support", "Research", "Conflicts",
    };

    /// <summary>Close whatever workspace is up. True if there was one to close.</summary>
    internal bool CloseVisibleCampaignScreen()
    {
        foreach (var screen in WorkspaceScreens)
            if (CampaignScreen(screen).Open)
            {
                ToggleCampaignScreen(screen);
                return true;
            }
        return false;
    }

    // Workspaces are lazy and can close through a back button, Escape, a screen
    // switch or a hidden parent. Recheck the set on visibility changes only.
    private readonly HashSet<Control> _tooltipWorkspaces = new();

    private void RefreshWorkspaceMapCover()
    {
        if (IsInstanceValid(_globe))
            _globe.SetWorkspaceCover(_tooltipWorkspaces.Any(layer => IsInstanceValid(layer) && layer.IsVisibleInTree()));
    }

    /// <summary>Raises one workspace layer while closing the other full workspaces.</summary>
    private void RaiseWorkspaceLayer(Control layer)
    {
        foreach (var other in new[]
        {
            _ledgerLayer, _warLedgerLayer, _stateAffairsLayer, _diplomacyLayer, _policyLayer,
              _doctrineLayer, _tradeScreenLayer, _productionLayer, _researchLayer, _conflictsLayer, _recruitmentLayer,
              _modPanelsLayer
        })
        {
            if (other is { Visible: true } && other != layer) other.Hide();
        }
        if (layer != _supportLayer && _supportLayer is { Visible: true }) CloseSupportScreen();
        if (layer is null) return;
        // Support is a dock with a live map. Recruitment already tracks its
        // own visibility, including hiding the workbench to place an order.
        if (layer != _supportLayer && layer != _recruitmentLayer && _tooltipWorkspaces.Add(layer))
        {
            layer.VisibilityChanged += RefreshWorkspaceMapCover;
            if (layer.IsVisibleInTree()) RefreshWorkspaceMapCover();
        }
        layer.Visible = true;
        if (IsNewShellActive) OnNewShellWorkspaceRaised(layer);
        else
        {
            layer.MoveToFront();
            _hudNavigationPanel?.MoveToFront();
        }
        FitWorkspaceNavigationInset(layer);
        if (_handbookLayer is { Visible: true }) _handbookLayer.MoveToFront();
    }

    private void FitWorkspaceNavigationInset(Control layer)
    {
        if (IsNewShellActive) { FitNewShellWorkspaceLayer(layer); return; }
        if (layer is not { Visible: true } || _hudNavigationPanel is null) return;
        var local = layer.GetGlobalTransformWithCanvas().AffineInverse();
        var railEnd = local * (_hudNavigationPanel.GetGlobalTransformWithCanvas() * _hudNavigationPanel.Size);
        foreach (var child in layer.GetChildren())
        {
            if (child is Control shade && shade.HasMeta("rail_shade"))
            {
                shade.OffsetLeft = MathF.Max(0, railEnd.X);
                continue;
            }
            if (child is not PanelContainer panel || !panel.HasMeta("skin_layout")) continue;
            var key = panel.GetMeta("skin_layout").AsString();
            if (!key.StartsWith("modal.", StringComparison.Ordinal) && key != "hud.support_panel") continue;
            PlaceClassicWorkspace(panel, key, layer, railEnd.X, local);
        }
    }

    private void PlaceClassicWorkspace(PanelContainer panel, string key, Control layer, float railRight, Transform2D local)
    {
        // Classic uses relative anchors again after a switch from the new shell.
        if (key is "hud.support_panel" or "modal.trade") WindowFit.Release(panel);
        Ui.Place(panel, key);
        var gutter = LedgerGutter(panel, key, layer);
        var shift = MathF.Max(0, railRight + gutter - panel.Position.X);
        panel.OffsetLeft += shift;
        if (key == "modal.trade") ContainClassicTrade(panel, layer.Size, gutter);
        if (key != "hud.support_panel") return;

        panel.OffsetRight += shift;
        var headerEnd = local * (_hudTopPanel.GetGlobalTransformWithCanvas() * _hudTopPanel.Size);
        panel.OffsetTop += MathF.Max(0, headerEnd.Y + 8 - panel.Position.Y);
        if (!IsTouchPrimaryUi || _mapControlsPanel is not { Visible: true }) return;
        var bar = local * (_mapControlsPanel.GetGlobalTransformWithCanvas() * Vector2.Zero);
        if (bar.X < panel.Position.X + panel.Size.X && bar.Y > panel.Position.Y + 200)
            panel.OffsetBottom = MathF.Min(panel.OffsetBottom, bar.Y - 6 - layer.Size.Y * panel.AnchorBottom);
    }

    private float LedgerGutter(PanelContainer panel, string key, Control layer)
    {
        if (key is not ("modal.diplomacy" or "modal.trade")) return 12f;
        var gutter = 12f / Ui.PixelScale(layer);
        if (IsTouchPrimaryUi) panel.OffsetBottom = (1f - panel.AnchorBottom) * layer.Size.Y - gutter;
        return gutter;
    }

    private static void ContainClassicTrade(PanelContainer panel, Vector2 room, float gutter)
    {
        // A translated rail can be wider than its skin. Fit to the remaining rectangle, even
        // when the table's minimum size has already forced the right edge out of the viewport.
        var start = panel.Position;
        var right = room.X < 1200 ? room.X - gutter : panel.AnchorRight * room.X + panel.OffsetRight;
        var bottom = panel.AnchorBottom * room.Y + panel.OffsetBottom;
        panel.SetAnchorsPreset(LayoutPreset.TopLeft);
        panel.OffsetLeft = start.X;
        panel.OffsetTop = start.Y;
        panel.OffsetRight = MathF.Min(right, room.X - gutter);
        panel.OffsetBottom = MathF.Min(bottom, room.Y - gutter);
        WindowFit.Contain(panel);
    }

    private void LayoutCampaignShell()
    {
        if (_hudLayer is null || !float.IsFinite(Size.X) || !float.IsFinite(Size.Y) || Size.X <= 0f || Size.Y <= 0f) return;
        LayoutHudReadability();
        if (IsNewShellActive) LayoutNewShell();
        LayoutCampaignAlerts();
        LayoutTeletype();
        LayoutCampaignNavigation();
        LayoutMapControls();
        LayoutMapSelectionCards();
        LayoutPickerActions();
        foreach (var layer in new[] { _ledgerLayer, _warLedgerLayer, _stateAffairsLayer, _supportLayer,
                     _diplomacyLayer, _policyLayer, _doctrineLayer, _tradeScreenLayer,
                     _productionLayer, _researchLayer, _conflictsLayer, _recruitmentLayer, _modPanelsLayer })
            FitWorkspaceNavigationInset(layer);
        // Baseline rectangles remain moddable in game/gui. Only the short outliner is
        // clamped to available height; it must not cover the map toolbar at 720p. In the alert
        // list's column it docks under the list (step 4), wherever the list ends today.
        if (_outliner is not null)
        {
            Ui.Place(_outliner, "hud.outliner");
            _outliner.OffsetTop += _hudHeaderExtra;
            _outliner.AnchorBottom = 0;
            FitOutliner();
        }
    }

    /// <summary>
    /// The situation report as tall as what it has to report, and no taller than the room
    /// there is. At a fixed height it hung a tall empty frame down the side of the map on every
    /// quiet day - three lines of news and four hundred pixels of nothing over the Gulf.
    /// </summary>
    private void FitOutliner()
    {
        if (_outliner is null || IsNewShellActive) return;
        var gap = Mathf.Clamp(Ui.Metric("hud.dock_gap", 8), 4, 24);
        var foot = ReportFoot(_outliner.GetRect(), gap);
        var minimum = Math.Max(InterfaceSkin.Metric("shell.outliner_collapsed", 48), _outliner.GetCombinedMinimumSize().Y);
        // Keep the header and a short scroll window. If either column grows,
        // excess alerts still open in the existing full list.
        var row = Math.Max(IsTouchPrimaryUi ? 44f : 32f, _situationRailButton?.GetCombinedMinimumSize().Y ?? 0f);
        FitAlertPage(foot, minimum + (_outlinerCollapsed ? 0f : row * 2f + gap));
        DockUnderAlertList(_outliner);
        SyncReportLinks();
        FitSituationDesk();

        var room = Mathf.Max(minimum, Mathf.Min(foot - _outliner.Position.Y,
            InterfaceSkin.Metric("shell.outliner_height", 600)));
        var wanted = room;
        if (_outlinerScroll is { } scroll && scroll.GetChildCount() > 0 && scroll.GetChild(0) is Control body)
            wanted = _outliner.GetCombinedMinimumSize().Y + body.GetCombinedMinimumSize().Y + 6f;
        _outliner.OffsetBottom = _outliner.Position.Y + (_outlinerCollapsed ? minimum : Mathf.Clamp(wanted, minimum, room));
    }

    // All three panels are siblings in HUD coordinates. A wrapped toolbar may
    // be two or three rows tall. A skin may move it to a different column.
    private float ReportFoot(Rect2 report, float gap)
    {
        var foot = Size.Y - gap;
        if (_mapControlsPanel is { Visible: true } bar) Limit(bar.GetRect());
        if (_regionCard is { Visible: true } card) Limit(card.GetRect());
        return foot;

        void Limit(Rect2 bounds)
        {
            if (bounds.HasArea() && report.End.X > bounds.Position.X && report.Position.X < bounds.End.X)
                foot = Mathf.Min(foot, bounds.Position.Y - gap);
        }
    }

    private bool _reportFitQueued;

    private void QueueReportFit()
    {
        if (_reportFitQueued || _outliner is null || IsNewShellActive) return;
        _reportFitQueued = true;
        Callable.From(() => { _reportFitQueued = false; FitOutliner(); }).CallDeferred();
    }

    private void PrepareDossierTabs(string screen)
    {
        // The way back to an army's orders belongs to the region it was asked about.
        if (screen != "Region") ForgetDossierReturn();
        if (_dossierTabs is null || _dossierScreen == screen) return;
        _dossierScreen = screen;
        FitDossierHeader(screen);
        var tabs = CampaignUiCatalog.For(screen).Tabs;
        _dossierTab = tabs.FirstOrDefault()?.Id ?? (screen == "Economy" ? "Budget" : "Overview");
        _dossierScroll.ScrollVertical = 0;
        foreach (var child in _dossierTabs.GetChildren())
        {
            _dossierTabs.RemoveChild(child);
            child.QueueFree();
        }
        _dossierTabButtons.Clear();
        _dossierTabs.Visible = tabs.Length > 0;
        foreach (var tab in tabs)
        {
            var captured = tab.Id;
            var button = ActionButton(tab.Label, () =>
            {
                if (screen == "Region")
                {
                    _dossierTab = captured;
                    _dossierScroll.ScrollVertical = 0;
                    if (captured == "Population") ShowRegionPopulation();
                    else if (captured == "Province") ShowProvinceOverview();
                    else ShowRegionOverview();
                    ApplyDossierTab();
                }
                else SelectDossierTab(captured);
            }, 0, ArmyTouch ? 44 : InterfaceSkin.Metric("shell.tab_height", 34));
            button.SetMeta("atlas_tab_button", true);
            button.ClipText = true;
            button.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            // Three or more tabs share a narrow side dossier; use compact button type so labels fit cleanly.
            if (screen == "Laws" || tabs.Length >= 3)
                button.AddThemeFontSizeOverride("font_size", Ui.Text((int)Ui.Metric("ui.font.button", 12)));
            button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            StyleButton(button, false);
            Tip(button, tab.Label);
            _dossierTabButtons.Add(tab.Id, button);
            _dossierTabs.AddChild(button);
            if (screen == "Decisions" && tab.Id == "Formables" && tab.Label == "Formable nations")
                FitFormationTab(button, tab.Label);
        }
    }

    private void FitDossierHeader(string screen)
    {
        if (!ArmyTouch || _sideTitle?.GetParent() is not HBoxContainer header ||
            header.GetParent() is not VBoxContainer contents) return;
        // The first tab is already the title of the decisions page. On a short
        // screen its tabs can share the heading with help and close.
        bool inline = screen == "Decisions";
        if ((_dossierTabs.GetParent() == header) == inline) return;
        var host = inline ? (BoxContainer)header : contents;
        _sideTitle.Visible = !inline;
        _dossierTabs.Reparent(host, false);
        host.MoveChild(_dossierTabs, 1);
        _dossierTabs.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _dossierTabs.SizeFlagsVertical = inline ? SizeFlags.ShrinkCenter : SizeFlags.Fill;
    }

    private static void FitFormationTab(Button button, string source)
    {
        void Fit()
        {
            if (!IsInstanceValid(button) || !button.IsInsideTree() || button.Size.X <= 1f) return;
            var font = button.GetThemeFont("font");
            var size = button.GetThemeFontSize("font_size");
            var room = button.Size.X - button.GetThemeStylebox("normal").GetMinimumSize().X;
            var full = Tr(source);
            var compact = Loc.IsTranslated("hud.tab.formable_short") ? Tr("hud.tab.formable_short") : full;
            var width = font.GetStringSize(full, fontSize: size).X;
            var caption = width > room && font.GetStringSize(compact, fontSize: size).X < width ? compact : full;
            if (button.Text != caption) button.Text = caption;
            button.AccessibilityName = full;
            button.SetMeta(LocAppliedMeta, caption);
        }
        void Translate() => Callable.From(Fit).CallDeferred();
        button.Resized += Fit;
        WhileInTree(button, () => Loc.LanguageChanged += Translate, () => Loc.LanguageChanged -= Translate);
        Fit();
    }

    private void SelectDossierTab(string tab)
    {
        _dossierTab = tab;
        _dossierScroll.ScrollVertical = 0;
        if (_dossierScreen == "Economy") ShowEconomyScreen();
        if (_dossierScreen == "Decisions") ShowDecisionsScreen();
        if (_dossierScreen == "Laws") SelectPolicyTab(tab);
        ApplyDossierTab();
    }

    private void OpenEconomyTab(string tab)
    {
        if (TryOpenNewShellEconomyTab(tab)) return;
        OpenScreen("Economy"); SelectDossierTab(tab);
    }

    private void ApplyDossierTab()
    {
        RefreshSideLinks(_dossierScreen);
        foreach (var (tab, button) in _dossierTabButtons) StyleButton(button, tab == _dossierTab);
        if (_sideDetail is null) return;
        _sideDetail.Visible = _dossierScreen != "Economy" || _dossierTab is "Budget" or "Finance";
        if (_economyControls is not null)
            _economyControls.Visible = _dossierScreen == "Economy" && _dossierTab is not ("Budget" or "Finance");
        if (_economyDesk is not null)
            _economyDesk.Visible = _dossierScreen == "Economy";
        if (_economyBuildRows is not null) _economyBuildRows.Visible = _dossierTab == "Construction";
        if (_economyMarketRows is not null) _economyMarketRows.Visible = _dossierTab == "Market";
        foreach (var child in _sideDetail.GetChildren())
        {
            if (child is not Control control) continue;
            var group = child.HasMeta("dossier_group") ? child.GetMeta("dossier_group").AsString() : "";
            var groups = CampaignUiCatalog.For(_dossierScreen).Tabs.FirstOrDefault(t => t.Id == _dossierTab)?.Groups;
            control.Visible = _dossierScreen != "Nation" || groups is null || groups.Length == 0 || groups.Contains(group);
            if (child.HasMeta("dossier_field") && CampaignUiCatalog.DetailHidden(_dossierScreen, child.GetMeta("dossier_field").AsString()))
                control.Visible = false;
        }
        var order = CampaignUiCatalog.DetailOrder(_dossierScreen);
        var position = 0;
        foreach (var field in order)
            foreach (var node in _sideDetail.GetChildren().Where(n => n.HasMeta("dossier_field") && n.GetMeta("dossier_field").AsString() == field))
                _sideDetail.MoveChild(node, position++);
    }
}
