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
    private int _policyPixelHeight, _policyPixelWidth;
    private LineEdit _policySearch;
    private Label _policySummary, _policyWorkspaceFeedback;
    private readonly Dictionary<string, Button> _policyTabs = new();
    private string _policyTab = "National", _policyCategory = "", _policySelected = "", _lawTarget = "";
    private int _lawRegion, _policyBuiltDay = -1;
    private Button _policyEnact;
    private readonly Dictionary<string, (Button Button, Label Status)> _policyChoices = new();
    private readonly Dictionary<string, Label> _policyFigures = new();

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
        var rows = PanelRows(_policyPanel, 22, 16, 9);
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
        ScreenHeader(rows, "Laws and national agenda",
            "What the state is allowed to do, what it does now, and what changing it costs.",
            right: new Control[] { myCountry, toBudget, toDoctrines, handbook, close });
        var figures = new HBoxContainer { Name = "PolicyFigures" };
        figures.AddThemeConstantOverride("separation", Ui.Gap(24)); rows.AddChild(figures);
        foreach (var caption in new[] { "Stability", "Treasury", "Enacted laws", "Political credit" })
        {
            var cell = NumberCell(caption, "—"); cell.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            figures.AddChild(cell); _policyFigures[caption] = (Label)cell.GetNode("FigureValue");
        }
        _policySummary = Title("", 12, Ui.Colour("text.caption"));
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
        var options = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsStretchRatio = .85f };
        body.AddChild(options);
        _policyOptions = PolicyColumn(options, "PolicyOptions", true);
        _policyOptionsScroll = (ScrollContainer)_policyOptions.GetParent();
        var preview = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsStretchRatio = 1.65f };
        body.AddChild(preview);
        _policyPreview = PolicyColumn(preview, "PolicyPreview", true);
        _policyPreviewScroll = (ScrollContainer)_policyPreview.GetParent();
        BuildPolicyReformBar(rows);
        _policyWorkspaceFeedback = Title("", 12, Ui.Colour("text.body_soft"));
        _policyWorkspaceFeedback.Name = "PolicyFeedback"; _policyWorkspaceFeedback.Visible = false; rows.AddChild(_policyWorkspaceFeedback);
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

    private void ShowPoliticalPolicies()
    {
        EnsureScreen("policy", BuildPolicyWorkspace);
        _sidePanel.Visible = false;
        SetArmyPanelVisible(false);
        _openScreen = "Laws";
        RaiseWorkspaceLayer(_policyLayer);
        _policyWorkspaceFeedback.Text = "";
        _policyWorkspaceFeedback.Visible = false;
        foreach (var (id, button) in _policyTabs) StyleButton(button, id == _policyTab);
        BuildPolicyTarget(); RebuildPolicyList(); _policyBuiltDay = -1; RefreshPolicyWorkspace();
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
        _policyWorkspaceFeedback.Visible = false; _policyBuiltDay = -1;
        _policyReformBar.Visible = tab is not ("Course" or "Crises" or "Doctrines");
        foreach (var (id, button) in _policyTabs) StyleButton(button, id == tab);
        _policyOptionsScroll.ScrollVertical = 0;
        BuildPolicyTarget(); RebuildPolicyList(); RefreshPolicyWorkspace();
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

    private IEnumerable<PoliticalPolicy> WorkspacePolicies() => PolicyIsAgenda ? PoliticalPolicyCatalog.AllAgendas :
        PoliticalPolicyCatalog.AllLaws.Where(p => p.Scope == PolicyScope);

    private void RebuildPolicyList()
    {
        if (_policyLayer is not { Visible: true } || InspectedPolicyNation() is null) return;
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
        var groups = WorkspacePolicies().GroupBy(p => p.Category).Where(g => query.Length == 0 ||
            Tr(g.Key).Contains(query, StringComparison.OrdinalIgnoreCase) ||
            g.Any(p => Tr(p.Name).Contains(query, StringComparison.OrdinalIgnoreCase) || p.Id.Contains(query, StringComparison.OrdinalIgnoreCase))).ToArray();
        if (!groups.Any(g => g.Key == _policyCategory)) { _policyCategory = groups.FirstOrDefault()?.Key ?? ""; _policySelected = ""; }
        foreach (var group in groups)
        {
            var key = group.Key;
            var button = ActionButton(key, () => { _policyCategory = key; _policySelected = ""; _policyOptionsScroll.ScrollVertical = 0; RebuildPolicyList(); }, 0, 38,
                key == _policyCategory, "res://game/gfx/interface/icons/icon_" + group.First().Icon + ".png");
            button.Name = "PolicyCategory_" + group.First().Id; button.Alignment = HorizontalAlignment.Left;
            button.ClipText = true; button.TooltipText = Ui.Tip(Tr(key)); _policyList.AddChild(button);
        }
        if (groups.Length == 0) _policyList.AddChild(Title("No matching policies", 13, Ui.Colour("text.caption")));
        ShowPolicyOptions();
    }

    private void RefreshPolicyWorkspace()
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
        // Affordability can change while paused through other commands. Keep the persistent
        // action live without destroying focused controls or the comparison being read.
        RefreshPolicyReformBar();
        if (_policyPixelHeight != GetWindow().Size.Y || _policyPixelWidth != GetWindow().Size.X) FitPolicyTypography();
        // Do not tear down focused controls on every simulation frame.
        if (_policyBuiltDay == _campaign.ElapsedDays) return;
        _policyBuiltDay = _campaign.ElapsedDays;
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
