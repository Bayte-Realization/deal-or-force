using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private Control _policyLayer;
    private PanelContainer _policyPanel;
    private VBoxContainer _policyList, _policyOptions, _policyPreview, _policyContext;
    private ScrollContainer _policyOptionsScroll, _policyPreviewScroll;
    private VBoxContainer _policyReformTerms;
    private HBoxContainer _policyReformActions;
    private PanelContainer _policyReformBar;
    private VBoxContainer _policyCategoryColumn;
    private HBoxContainer _policyFigureStrip;
    private int _policyPixelHeight, _policyPixelWidth;
    private LineEdit _policySearch;
    private Label _policySummary, _policyWorkspaceFeedback;
    private readonly Dictionary<string, Button> _policyTabs = new();
    private string _policyTab = "National", _policyCategory = "", _policySelected = "", _lawTarget = "";
    private int _lawRegion, _policyBuiltDay = -1;
    private Button _policyEnact;
    private readonly Dictionary<string, Button> _policyChoices = new();
    private readonly Dictionary<string, Button> _policyCategoryButtons = new();
    private readonly Dictionary<string, Label> _policyFigures = new();

    // The unfiltered national page compares two immutable law definitions. The
    // treasury, authority, cooldown, country name and adoption state live outside
    // that document, in the figures and the always refreshed reform bar.
    private sealed record NationalPolicyPage(IReadOnlyList<PoliticalPolicy> Categories,
        PoliticalPolicy Selected, PoliticalPolicy InForce, int Language, Func<string, string, string> Adapter,
        int EraIndex, int LawRulesCount);
    private NationalPolicyPage _nationalPolicyPage;
    private void InvalidateNationalPolicyPage() => _nationalPolicyPage = null;

    private bool PolicyIsAgenda => _policyTab == "Agendas";
    private string PolicyScope => _policyTab == "Regional" ? "region" : _policyTab == "Foreign" ? "foreign" : "nation";

    private void BuildPolicyWorkspace()
    {
        _policyLayer = FullLayer("PolicyWorkspace");
        _policyLayer.Visible = false;
        _hudLayer.AddChild(_policyLayer);
        var shade = new ColorRect { Color = Ui.Colour("surface.overlay"), MouseFilter = MouseFilterEnum.Stop };
        shade.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _policyLayer.AddChild(shade);
        _policyPanel = TexturedPanel(_policyLayer);
        _policyPanel.Name = "PolicyPanel";
        // Use the same authored surface and framing as full diplomacy, not a second skin.
        Ui.Place(_policyPanel, "modal.policies");
        var rows = InterfaceScale.CompactCanvas ? PanelRows(_policyPanel, 14, 8, 5) : PanelRows(_policyPanel, 22, 16, 9);
        // The head of the workspace, from the shared vocabulary: display title, a sentence of
        // purpose, the two shortcuts and the close, and a rule under the lot.
        var myCountry = ActionButton("My country", () => OpenScreen("Nation"), 0, 32,
            iconPath: "res://game/gfx/interface/icons/icon_nation.png");
        var toDoctrines = ActionButton("Doctrines tab", () => { ClosePolicyWorkspace(); OpenDoctrineScreen(); }, 0, 32,
            iconPath: "res://game/gfx/interface/icons/icon_laws.png");
        var toBudget = ActionButton("State Affairs", () => { ClosePolicyWorkspace(); OpenStateAffairs(); }, 0, 32,
            iconPath: "res://game/gfx/interface/icons/icon_state_affairs.png");
        var handbook = HandbookButton("domestic_crises");
        var close = ActionButton("×", ClosePolicyWorkspace, 38, 32);
        close.Name = "ClosePolicyWorkspace"; close.TooltipText = Ui.Tip(Tr("Close"));
        ScreenHeader(rows, "Laws and national agenda", InterfaceScale.CompactCanvas ? "" :
            "What the state is allowed to do, what it does now, and what changing it costs.",
            right: new Control[] { myCountry, toBudget, toDoctrines, handbook, close });
        var figures = new HBoxContainer { Name = "PolicyFigures" };
        _policyFigureStrip = figures;
        figures.AddThemeConstantOverride("separation", Ui.Gap(24)); rows.AddChild(figures);
        foreach (var caption in new[] { "Stability", "Treasury", "Enacted laws", "Political credit" })
        {
            var cell = NumberCell(caption, "—"); cell.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            figures.AddChild(cell); _policyFigures[caption] = (Label)cell.GetNode("FigureValue");
        }
        _policySummary = Title("", 13, Ui.Colour("text.body_soft"));
        _policySummary.Name = "PolicyCompactFigures";
        _policySummary.Visible = false; rows.AddChild(_policySummary);
        var tabs = new HBoxContainer(); tabs.AddThemeConstantOverride("separation", 6); rows.AddChild(tabs);
        foreach (var tab in CampaignUiCatalog.For("Laws").Tabs)
        {
            var id = tab.Id;
            var button = ActionButton(tab.Label, () => SelectPolicyTab(id), 0, 34,
                iconPath: "res://game/gfx/interface/icons/icon_" + (id == "Course" || id == "Agendas" ? "agenda" : "laws") + ".png");
            button.Name = "PolicyTab_" + id;
            button.SetMeta("atlas_tab_button", true);
            button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            button.AddThemeFontSizeOverride("font_size", Ui.Text((int)Ui.Metric("ui.font.button", 12)));
            button.ClipText = true; button.TooltipText = Ui.Tip(Tr(tab.Label));
            StyleButton(button, id == _policyTab);
            tabs.AddChild(button); _policyTabs[id] = button;
        }
        var body = new HBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        body.AddThemeConstantOverride("separation", Ui.Gap(12)); rows.AddChild(body);
        var list = new VBoxContainer { CustomMinimumSize = new Vector2(180, 0) }; body.AddChild(list);
        _policyCategoryColumn = list;
        _policyContext = new VBoxContainer { Name = "PolicyTarget" }; list.AddChild(_policyContext);
        _policySearch = Placeholder(new LineEdit { Name = "PolicySearch", ClearButtonEnabled = true }, "Find a law or category...");
        _policySearch.TextChanged += _ => RebuildPolicyList(); list.AddChild(_policySearch);
        _policyList = PolicyColumn(list, "PolicyCategories", false);
        var options = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsStretchRatio = 1.08f };
        body.AddChild(options);
        _policyOptions = PolicyColumn(options, "PolicyOptions", true);
        _policyOptionsScroll = (ScrollContainer)_policyOptions.GetParent();
        var preview = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsStretchRatio = 1.42f };
        body.AddChild(preview);
        _policyPreview = PolicyColumn(preview, "PolicyPreview", true);
        _policyPreviewScroll = (ScrollContainer)_policyPreview.GetParent();
        BuildPolicyReformBar(rows);
        _policyWorkspaceFeedback = Title("", 12, Ui.Colour("text.body_soft"));
        _policyWorkspaceFeedback.Name = "PolicyFeedback"; _policyWorkspaceFeedback.Visible = false; rows.AddChild(_policyWorkspaceFeedback);
        InterfaceScale.Changed += InvalidateNationalPolicyPage;
        InterfaceSkin.Changed += InvalidateNationalPolicyPage;
        SpriteCatalog.Changed += InvalidateNationalPolicyPage;
        _policyLayer.TreeExiting += () =>
        {
            InterfaceScale.Changed -= InvalidateNationalPolicyPage;
            InterfaceSkin.Changed -= InvalidateNationalPolicyPage;
            SpriteCatalog.Changed -= InvalidateNationalPolicyPage;
        };
    }

    private static VBoxContainer PolicyColumn(Control parent, string name, bool expand)
    {
        var frame = new PanelContainer { Name = name + "Frame", SizeFlagsVertical = SizeFlags.ExpandFill,
            SizeFlagsHorizontal = expand ? SizeFlags.ExpandFill : SizeFlags.Fill };
        frame.AddThemeStyleboxOverride("panel", AtlasSurfaceSkin.Section("surface.inset"));
        AtlasSurfaceSkin.Attach(frame, AtlasSurfaceSkin.Level.Inset, "surface.inset");
        parent.AddChild(frame);
        var scroll = new ScrollContainer { Name = name + "Scroll", SizeFlagsVertical = SizeFlags.ExpandFill,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true };
        frame.AddChild(scroll);
        var rows = new VBoxContainer { Name = name, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        rows.AddThemeConstantOverride("separation", 8); scroll.AddChild(rows); return rows;
    }

    private static void ClearPolicyRows(Control parent)
    {
        foreach (var child in parent.GetChildren())
        {
            // A canvas is not a row. The doctrine tree and its row of books are built once and
            // held across the page's rebuilds, because rebuilding a tree every day would lose the
            // zoom, the scroll and the card the player was reading (DoctrineTreeUI).
            if (child.HasMeta(KeepOnRefresh)) { parent.RemoveChild(child); continue; }
            parent.RemoveChild(child);
            child.QueueFree();
        }
    }

    // Build behind the opaque loading screen without opening a workspace, changing
    // focus or touching campaign commands. A cancelled pass leaves a normal cold open.
    private IEnumerable<int> PreparePolicyOpening()
    {
        if (!_isLoading || _campaign is not { IsPaused: true, Player: not null } ||
            _policyTab != "National" || _policyLayer is { Visible: true }) yield break;
        EnsureScreen("policy", BuildPolicyWorkspace);
        if (_policySearch.Text.Length != 0 || _policyCategory.Length != 0 || _policySelected.Length != 0 ||
            InspectedPolicyNation() is null) yield break;
        var savedDay = _policyBuiltDay;
        var savedCheck = _policyReformNextCheck;
        var savedConfirmation = _policyConfirmation;
        try
        {
            _policyLayer.Show();
            RebuildPolicyList(categoriesOnly: true);
            // If map loading ends between steps, the buttons are still reusable.
            if (_policyCategoryButtons.Count > 0)
                _nationalPolicyPage = new NationalPolicyPage(VisibleNationalCategories(InspectedPolicyNation()),
                    null, null, Loc.Revision, Loc.TextAdapter, CurrentPolicyEraIndex(), Availability.CountOf(Availability.Laws));
            yield return 0;
            ShowPolicyOptions();
            RefreshPolicyWorkspace(contentRebuilt: true);
            yield return 0;
        }
        finally
        {
            if (IsInstanceValid(_policyLayer)) _policyLayer.Hide();
            _policyCategory = _policySelected = "";
            _policyConfirmation = savedConfirmation;
            _policyReformNextCheck = savedCheck;
            _policyBuiltDay = savedDay;
        }
    }

    private int CurrentPolicyEraIndex() => _campaign is null ? -1 : Availability.WorldEra(_campaign, out _);

    private bool PolicyVisibleInEra(Nation nation, PoliticalPolicy p)
    {
        if (PolicyIsAgenda || _campaign is null || nation is null || p is null) return true;
        if (Availability.Allowed(_campaign, nation, Availability.Laws, p.Id)) return true;
        // Always keep an already-adopted law visible (e.g., from an older save or era transition).
        return PoliticalPolicies.Effective(nation, p, _lawTarget, _lawRegion)?.Id == p.Id;
    }

    private IReadOnlyList<PoliticalPolicy> VisibleNationalCategories(Nation nation)
    {
        if (_campaign is null || nation is null || Availability.CountOf(Availability.Laws) == 0)
            return PoliticalPolicyCatalog.NationalCategories;
        var list = new List<PoliticalPolicy>();
        foreach (var group in PoliticalPolicyCatalog.AllLaws.Where(p => p.Scope == "nation").GroupBy(p => p.Category))
        {
            var visibleCount = 0;
            var hasNonDefault = false;
            PoliticalPolicy first = null;
            foreach (var p in group)
            {
                if (!PolicyVisibleInEra(nation, p)) continue;
                first ??= p;
                visibleCount++;
                if (!p.Default) hasNonDefault = true;
            }
            if (first is not null && (visibleCount >= 2 || hasNonDefault))
                list.Add(first);
        }
        return list.Count > 0 ? list.ToArray() : PoliticalPolicyCatalog.NationalCategories;
    }

    private bool NationalCatalogMatches(NationalPolicyPage page) =>
        page.Language == Loc.Revision && ReferenceEquals(page.Adapter, Loc.TextAdapter) &&
        page.EraIndex == CurrentPolicyEraIndex() && page.LawRulesCount == Availability.CountOf(Availability.Laws) &&
        (Availability.CountOf(Availability.Laws) > 0 || ReferenceEquals(page.Categories, PoliticalPolicyCatalog.NationalCategories));

    private static bool NationalLawMatches(Nation nation, NationalPolicyPage page) =>
        page.Selected is not null && ReferenceEquals(page.InForce, PoliticalPolicies.Effective(nation, page.Selected));

    private bool ReopenNationalPolicyPage()
    {
        if (_policyTab != "National" || _policySearch.Text.Length != 0 || _nationalPolicyPage is not { } page ||
            InspectedPolicyNation() is not { } nation || !NationalCatalogMatches(page)) return false;
        // A new country may start under a different law. Preserve the categories,
        // but let the normal picker resolve the default against the actual nation.
        var sameLaw = NationalLawMatches(nation, page);
        if (_policySelected.Length == 0 && _policyCategory.Length == 0)
        {
            _policyCategory = page.Categories[0].Category;
            if (sameLaw) _policySelected = page.Selected.Id;
        }
        if (!sameLaw) { ShowPolicyOptions(); return true; }
        if (_policySelected != page.Selected.Id || _policyCategory != page.Selected.Category) return false;
        _policyConfirmation = "";
        RefreshPolicyReformBar(force: true);
        return true;
    }

    internal void OpenDomesticInfluenceLaw()
    {
        var world = _campaign;
        if (world == null || !world.AccessGate.TryEnterPriorityRead(60)) return;
        try
        {
            if (!SwayResponseView.Available(world, world.Player) || !ForeignSway.ApplySwayLaws(world, world.Player)) return;
            CloseDiplomacyScreen();
            OpenNationalPolicies(ForeignSway.InfluenceCategory);
        }
        finally { world.ExitRead(); }
    }

    // Choose the destination before building the list, including on a cached
    // re-open or when the previous visit left a different filter in the search.
    private void OpenNationalPolicies(string category)
    {
        EnsureScreen("policy", BuildPolicyWorkspace);
        _policyTab = "National";
        _policySearch.Text = _policySelected = _policyConfirmation = "";
        _policyCategory = category;
        _policyPreviewScroll.ScrollVertical = _policyOptionsScroll.ScrollVertical = 0;
        OpenScreen("Laws");
        if (_policyLayer.Visible && _policyCategoryButtons.TryGetValue(category, out var button))
            SwayResponseView.Reveal(button);
    }

    private void ShowPoliticalPolicies()
    {
        EnsureScreen("policy", BuildPolicyWorkspace);
        _sidePanel.Visible = false;
        SetArmyPanelVisible(false);
        _openScreen = "Laws";
        RaiseWorkspaceLayer(_policyLayer);
        _policyWorkspaceFeedback.Text = "";
        _policyWorkspaceFeedback.Visible = false;
        if (!ReopenNationalPolicyPage())
        {
            foreach (var (id, button) in _policyTabs) StyleButton(button, id == _policyTab);
            BuildPolicyTarget();
            RebuildPolicyList();
        }
        RefreshPolicyWorkspace(contentRebuilt: true);
        Ui.FocusInputIfDesktop(_policySearch); UpdateScreenButtons();
    }

    private void ClosePolicyWorkspace()
    {
        if (_policyLayer is null) return;
        _policyLayer.Visible = false;
        if (_openScreen == "Laws") _openScreen = "";
        UpdateScreenButtons();
    }

    private void SelectPolicyTab(string tab)
    {
        EnsureScreen("policy", BuildPolicyWorkspace);
        if (!_policyTabs.ContainsKey(tab)) return;
        // Compatibility entry retained for older GUI mods: one book of war, one owner.
        // Do not render laws underneath a tab labelled Doctrines.
        if (tab == "Doctrines") { ClosePolicyWorkspace(); OpenArmyDoctrinePage(); return; }
        _policyTab = tab; _policyCategory = ""; _policySelected = ""; _policySearch.Text = "";
        _policyWorkspaceFeedback.Visible = false;
        _policyReformBar.Visible = tab is not ("Course" or "Crises" or "Doctrines");
        foreach (var (id, button) in _policyTabs) StyleButton(button, id == tab);
        _policyOptionsScroll.ScrollVertical = 0;
        BuildPolicyTarget(); RebuildPolicyList(); RefreshPolicyWorkspace(contentRebuilt: true);
    }

    private Nation InspectedPolicyNation() =>
        ObserverUiRules.ResolveInspectedNation(_campaign, _selectedNation, preferLanded: true);

    private void BuildPolicyTarget()
    {
        ClearPolicyRows(_policyContext);
        var nation = InspectedPolicyNation();
        if (nation is null) return;
        if (PolicyScope == "region")
        {
            var states = _campaign.StatesOf(nation).OrderBy(s => s.DisplayName).ToArray();
            if (!states.Any(s => s.MapIndex == _lawRegion)) _lawRegion = states.FirstOrDefault()?.MapIndex ?? 0;
            _policyContext.AddChild(Title("Governed region", 12, Ui.Colour("text.caption")));
            var select = new OptionButton { Name = "PolicyRegion", SizeFlagsHorizontal = SizeFlags.ExpandFill, FitToLongestItem = false };
            foreach (var state in states) select.AddItem(state.DisplayName, state.MapIndex);
            if (states.Length > 0) select.Select(Array.FindIndex(states, s => s.MapIndex == _lawRegion));
            select.ItemSelected += i => { _lawRegion = select.GetItemId((int)i); ShowPolicyOptions(); };
            _policyContext.AddChild(select);
        }
        else if (PolicyScope == "foreign")
        {
            var targets = _campaign.Nations.Where(t => t.Id != nation.Id && !_campaign.Fallen.Contains(t.Id))
                .OrderBy(t => t.DisplayName).ToArray();
            if (!targets.Any(t => t.Tag == _lawTarget)) _lawTarget = targets.FirstOrDefault()?.Tag ?? "";
            _policyContext.AddChild(Title("Country or movement", 12, Ui.Colour("text.caption")));
            var select = new OptionButton { Name = "PolicyForeignTarget", SizeFlagsHorizontal = SizeFlags.ExpandFill, FitToLongestItem = false };
            foreach (var target in targets) select.AddItem(target.DisplayName + " · " + target.Tag);
            if (targets.Length > 0) select.Select(Array.FindIndex(targets, t => t.Tag == _lawTarget));
            select.ItemSelected += i => { _lawTarget = targets[(int)i].Tag; ShowPolicyOptions(); };
            _policyContext.AddChild(select);
        }
    }

    private IEnumerable<PoliticalPolicy> WorkspacePolicies()
    {
        if (PolicyIsAgenda) return PoliticalPolicyCatalog.AllAgendas;
        var nation = InspectedPolicyNation();
        return PoliticalPolicyCatalog.AllLaws.Where(p => p.Scope == PolicyScope && PolicyVisibleInEra(nation, p));
    }

    private void SelectPolicyCategory(string category)
    {
        if (_policyCategory != category)
        {
            if (_policyCategoryButtons.TryGetValue(_policyCategory, out var previous)) StyleButton(previous, false);
            StyleButton(_policyCategoryButtons[category], true);
        }
        _policyCategory = category;
        _policySelected = "";
        _policyOptionsScroll.ScrollVertical = 0;
        ShowPolicyOptions();
    }

    private void RebuildPolicyList(bool categoriesOnly = false)
    {
        if (_policyLayer is not { Visible: true } || InspectedPolicyNation() is null) return;
        InvalidateNationalPolicyPage();
        _policyCategoryButtons.Clear();
        ClearPolicyRows(_policyList);
        if (_policyTab == "Crises")
        {
            _policySearch.PlaceholderText = Tr("Find a governed region...");
            ShowDomesticCrisisWorkspace(); FitPolicyTypography(); return;
        }
        _policySearch.PlaceholderText = Tr("Find a law or category...");
        if (_policyTab == "Course")
        {
            _policyList.AddChild(Title("ACCUMULATED EXPERIENCE", 13, Ui.Colour("text.caption")));
            _policyList.AddChild(Title("National convictions evolve over time. They cannot be selected like a law.", 13, Ui.Colour("text.body_soft")));
            ShowPolicyOptions(); return;
        }
        var query = _policySearch.Text.Trim();
        var nation = InspectedPolicyNation();
        var categories = _policyTab == "National" && query.Length == 0
            ? VisibleNationalCategories(nation)
            : WorkspacePolicies().GroupBy(p => p.Category).Where(g => query.Length == 0 ||
                Tr(g.Key).Contains(query, StringComparison.OrdinalIgnoreCase) ||
                g.Any(p => Tr(p.Name).Contains(query, StringComparison.OrdinalIgnoreCase) || p.Id.Contains(query, StringComparison.OrdinalIgnoreCase)))
                .Select(g => g.First()).ToArray();
        if (!categories.Any(p => p.Category == _policyCategory)) { _policyCategory = categories.FirstOrDefault()?.Category ?? ""; _policySelected = ""; }
        foreach (var category in categories)
        {
            var key = category.Category;
            var button = ActionButton(key, () => SelectPolicyCategory(key), 0, 38,
                key == _policyCategory, "res://game/gfx/interface/icons/icon_" + category.Icon + ".png");
            _policyCategoryButtons[key] = button;
            button.Name = "PolicyCategory_" + category.Id; button.Alignment = HorizontalAlignment.Left;
            button.ClipText = false;
            button.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            button.TooltipText = Ui.Tip(Tr(key));
            _policyList.AddChild(button);
        }
        if (categories.Count == 0) _policyList.AddChild(Title("No matching policies", 13, Ui.Colour("text.caption")));
        if (!categoriesOnly) ShowPolicyOptions();
    }

    private void RefreshPolicyWorkspace(bool contentRebuilt = false)
    {
        if (_policyLayer is not { Visible: true }) return;
        if (InspectedPolicyNation() is not { } n) { ClosePolicyWorkspace(); return; }
        // Political credit belongs where political action is taken, and the Laws workspace is
        // where it is taken: a law, an agenda, a course in war all come out of this number.
        var credit = _campaign.Defines.PoliticalPointsPerWeek +
            _campaign.Defines.PoliticalPointsStabilityWeight * n.Stability;
        _policyFigures["Stability"].Text = Fmt.Percent(n.Stability);
        _policyFigures["Treasury"].Text = Fmt.Money(n.Treasury);
        _policyFigures["Enacted laws"].Text = n.Laws.Count.ToString();
        _policyFigures["Political credit"].Text = Fmt.Number(n.PoliticalPoints);
        _policyFigures["Political credit"].TooltipText = Ui.Tip(Loc.Format("{0}/week", Fmt.Number(credit)));
        RefreshPolicyFigures();
        // Affordability can change while paused through other commands. Keep the persistent
        // action live without destroying focused controls or the comparison being read.
        RefreshPolicyReformBar();
        if (_policyPixelHeight != GetWindow().Size.Y || _policyPixelWidth != GetWindow().Size.X) FitPolicyTypography();
        // A change of day affects the figures and the reform terms but does not
        // change the comparison unless a different law took effect.
        if (!contentRebuilt && _policyTab == "National" && _nationalPolicyPage is { } page)
        {
            if (!NationalCatalogMatches(page)) RebuildPolicyList();
            else if (!NationalLawMatches(n, page)) ShowPolicyOptions();
            _policyBuiltDay = _campaign.ElapsedDays;
            return;
        }
        // Do not tear down focused controls on every simulation frame.
        if (_policyBuiltDay == _campaign.ElapsedDays) return;
        _policyBuiltDay = _campaign.ElapsedDays;
        // Opening a tab or adopting a law already built today's rows, preview and typography.
        if (contentRebuilt) return;
        if (_policyTab == "Crises") { ShowDomesticCrisisWorkspace(); FitPolicyTypography(); return; }
        if (_policyTab == "Course")
        {
            var scroll = _policyOptionsScroll.ScrollVertical;
            ClearPolicyRows(_policyOptions);
            ShowNationalCourse(n, _policyOptions);
            _policyOptionsScroll.ScrollVertical = scroll;
        }
        // Doctrines are the army's book now: they are read on the Army panel's own tab
        // (DoctrineTreeUI, ArmyPanelUI), and paid for in the experience the army earns.
        RefreshPolicyPreview();
    }
}
