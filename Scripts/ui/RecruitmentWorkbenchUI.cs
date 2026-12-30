using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private readonly Dictionary<string, VBoxContainer> _recruitmentPages = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Button> _recruitmentPageButtons = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Button> _recruitmentCardButtons = new(StringComparer.Ordinal);
    private LineEdit _recruitmentTemplateSearch;
    private Label _recruitmentNoTemplates, _recruitmentOrderTitle, _recruitmentOrderPrice, _recruitmentOrderStatus;
    private string _recruitmentPage;
    private Label _recruitmentGuide;
    private const string FormationGuide = "Choose a formation, review the bill, then place training on the map.";
    private Vector2 _recruitmentCardSize;
    private bool _recruitmentFitDirty = true;
    private (float Scale, float Preference, float Heading, float Caption, float Text, float Height, string Language) _recruitmentFit;

    private void BuildRecruitmentWorkbench()
    {
        _recruitmentLayer = FullLayer("Recruitment");
        _recruitmentLayer.Hide();
        _hudLayer.AddChild(_recruitmentLayer);
        // Closing, switching workspaces and placing recruitment on the map
        // all hide this layer. Map hints must return on every one of those paths.
        _recruitmentLayer.VisibilityChanged += () =>
        {
            if (IsInstanceValid(_globe)) _globe.SetRecruitmentCover(_recruitmentLayer.IsVisibleInTree());
        };
        var shade = new ColorRect { Color = Ui.Colour("surface.overlay"), MouseFilter = MouseFilterEnum.Stop };
        _recruitmentLayer.AddChild(shade); shade.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var panel = TexturedPanel(_recruitmentLayer); panel.Name = "RecruitmentWorkbench";
        Ui.Place(panel, "modal.ledger");
        var rows = PanelRows(panel, 24, 18, 10);
        var production = ActionButton("Production & Lines", () => { _recruitmentLayer.Hide(); OpenScreen("Production"); }, 0, 32);
        var doctrines = ActionButton("Doctrines", () => { _recruitmentLayer.Hide(); OpenDoctrineScreen(); }, 0, 32);
        var header = ScreenHeader(rows, "Recruitment & mobilisation", FormationGuide, false,
            production, doctrines, ActionButton("×", () => _recruitmentLayer.Hide(), 36, 32));
        _recruitmentGuide = header.FindChild("ScreenHeaderSubtitle", true, false) as Label;

        _recruitmentModeButtonsHost = new HFlowContainer();
        Tip(_recruitmentModeButtonsHost, "Posture applies to new army and naval orders, not to existing training batches or contractor contracts.");
        _recruitmentModeButtonsHost.AddThemeConstantOverride("h_separation", 8);
        _recruitmentModeButtonsHost.AddThemeConstantOverride("v_separation", 4);
        rows.AddChild(_recruitmentModeButtonsHost);
        foreach (var (mode, caption, tip) in new[]
        {
            (MobilisationMode.Standard, "Standard training", "Full peacetime curriculum. Standard batch limit (up to 6 per order), no stability or regional unrest penalty."),
            (MobilisationMode.RapidCallUp, "Rapid call-up", "Accelerated wartime call-up: 2.5× faster deployment and dynamic batch ceiling based on barracks & population, at +35% treasury and +25% equipment draw."),
            (MobilisationMode.TotalMobilisation, "Emergency mobilisation", "All-out emergency mobilisation: deploys in days (15% training time) and unlocks massive single-order batches, but drains stockpiles heavily (+50%) and costs national stability & regional calm.")
        })
        {
            var selectedMode = mode;
            var button = ActionButton(caption, () => { _recruitmentMode = selectedMode; RefreshRecruitment(); }, 0, 34);
            button.Name = "RecruitmentMode" + mode; button.SetMeta("atlas_tab_button", true);
            button.SizeFlagsHorizontal = SizeFlags.ExpandFill; Tip(button, tip);
            _recruitmentModeButtons[mode] = button; _recruitmentModeButtonsHost.AddChild(button);
        }

        var tabs = new HFlowContainer(); tabs.AddThemeConstantOverride("h_separation", 6); tabs.AddThemeConstantOverride("v_separation", 6);
        rows.AddChild(tabs);
        var pages = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
        rows.AddChild(pages);
        foreach (var (id, caption) in new[] { ("army", "Land forces"), ("service", "service_pool.tab"), ("queue", "Training queue"),
                     ("depots", "Strategic depots"), ("navy", "Naval shipyards"), ("contractors", "Military contractors") })
        {
            var pageId = id;
            var tab = ActionButton(caption, () => ShowRecruitmentPage(pageId), 0, 32);
            tab.Name = "RecruitmentTab" + char.ToUpperInvariant(id[0]) + id[1..]; tab.SetMeta("atlas_tab_button", true);
            tabs.AddChild(tab); _recruitmentPageButtons[id] = tab;
            var page = new VBoxContainer { Name = "RecruitmentPage_" + id, Visible = false,
                SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
            pages.AddChild(page); _recruitmentPages[id] = page;
        }

        var columns = new HBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        columns.AddThemeConstantOverride("separation", 14); _recruitmentPages["army"].AddChild(columns);
        var catalogue = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        catalogue.AddThemeConstantOverride("separation", 8); columns.AddChild(catalogue);
        catalogue.AddChild(Title("FORMATION CATALOGUE", 12, Ui.Colour("text.caption")));
        _recruitmentTemplateSearch = Placeholder(new LineEdit { Name = "RecruitmentTemplateSearch", ClearButtonEnabled = true }, "Find a formation...");
        Ui.ConfigureTouchInput(_recruitmentTemplateSearch);
        Tip(_recruitmentTemplateSearch, "Search formations by name or ID. Ctrl+F focuses search; Enter selects the first result.");
        _recruitmentTemplateSearch.TextChanged += _ => { if (!_bindingRecruitment) FilterRecruitmentTemplates(); };
        _recruitmentTemplateSearch.TextSubmitted += _ =>
        {
            var match = _recruitmentTemplates.FirstOrDefault(id => _recruitmentCardButtons.TryGetValue(id, out var b) && b.Visible);
            if (match is not null) { _recruitmentTemplate.Select(Array.IndexOf(_recruitmentTemplates, match)); RefreshRecruitment(); }
        };
        catalogue.AddChild(_recruitmentTemplateSearch);
        var catalogueRows = RecruitmentScroll(catalogue, "RecruitmentCatalogueScroll");
        // Retain the existing selector as the single selection index for map-return and mods,
        // without displaying a duplicate dropdown beside the same visible formation cards.
        _recruitmentTemplate = new OptionButton { Name = "RecruitmentTemplate", Visible = false };
        catalogueRows.AddChild(_recruitmentTemplate); _recruitmentTemplate.ItemSelected += _ => RefreshRecruitment();
        _recruitmentTemplateCards = new HFlowContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _recruitmentTemplateCards.AddThemeConstantOverride("h_separation", 8); _recruitmentTemplateCards.AddThemeConstantOverride("v_separation", 8);
        catalogueRows.AddChild(_recruitmentTemplateCards);
        _recruitmentNoTemplates = Title("No matching formations.", 14, Ui.Colour("text.muted")); catalogueRows.AddChild(_recruitmentNoTemplates);

        var order = new VBoxContainer { Name = "RecruitmentOrder", SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsStretchRatio = 1.1f };
        order.AddThemeConstantOverride("separation", 8); columns.AddChild(order);
        var document = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
        document.AddThemeStyleboxOverride("panel", WarInsetStyle(14, 10)); order.AddChild(document);
        var documentRows = new VBoxContainer(); documentRows.AddThemeConstantOverride("separation", 8); document.AddChild(documentRows);
        _recruitmentOrderTitle = Title("", 20, Ui.Colour("text.bright")); _recruitmentOrderTitle.Name = "RecruitmentOrderTitle";
        _recruitmentOrderTitle.AutowrapMode = TextServer.AutowrapMode.WordSmart; documentRows.AddChild(_recruitmentOrderTitle);
        _recruitmentOrderPrice = Title("", 16, Ui.Colour("text.accent")); _recruitmentOrderPrice.Name = "RecruitmentOrderPrice";
        _recruitmentOrderPrice.AutowrapMode = TextServer.AutowrapMode.WordSmart; documentRows.AddChild(_recruitmentOrderPrice);
        var form = RecruitmentScroll(documentRows, "RecruitmentOrderScroll");
        form.AddChild(Title("TRAINING REGION", 12, Ui.Colour("text.caption")));
        _recruitmentRegion = new OptionButton { Name = "RecruitmentRegion", SizeFlagsHorizontal = SizeFlags.ExpandFill,
            FitToLongestItem = false, ClipText = true };
        form.AddChild(_recruitmentRegion); _recruitmentRegion.ItemSelected += _ => RefreshRecruitmentQuote();
        _serviceAfter = Title("", 14, Ui.Colour("text.body"));
        _serviceAfter.Name = "RecruitmentServiceAfter";
        _serviceAfter.Visible = false;
        form.AddChild(_serviceAfter);
        _recruitmentBatchHeading = Title("", 12, Ui.Colour("text.caption")); form.AddChild(_recruitmentBatchHeading);
        var quantity = new HBoxContainer(); quantity.AddThemeConstantOverride("separation", 8); form.AddChild(quantity);
        _recruitmentSlider = new HSlider { Name = "RecruitmentBatchSlider", MinValue = 1, MaxValue = 6, Step = 1, Value = 1,
            CustomMinimumSize = new Vector2(0, 36),
            SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ShrinkCenter };
        quantity.AddChild(_recruitmentSlider);
        _recruitmentCount = new SpinBox { Name = "RecruitmentCount", MinValue = 1, MaxValue = 6, Step = 1, Value = 1, CustomMinimumSize = new Vector2(96, 36) };
        quantity.AddChild(_recruitmentCount);
        // Keep increments and fractions in separate rows. A narrow pane can fit two per row.
        var quick = new GridContainer { Name = "RecruitmentBatchPresets", Columns = 2, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        quick.AddThemeConstantOverride("h_separation", 6);
        quick.AddThemeConstantOverride("v_separation", 6);
        form.AddChild(quick);
        void AddPreset(Button button)
        {
            button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            quick.AddChild(button);
        }
        foreach (var increment in new[] { 1, 5, 10 })
        {
            var step = increment;
            AddPreset(ActionButton("+" + step, () => _recruitmentCount.Value = Math.Min(_recruitmentCount.MaxValue, _recruitmentCount.Value + step), 0, 34));
        }
        AddPreset(ActionButton("MAX", () => _recruitmentCount.Value = _recruitmentCount.MaxValue, 0, 34));
        foreach (var quarter in new[] { (1, "25%"), (2, "50%"), (3, "75%"), (4, "100%") })
        {
            var q = quarter.Item1;
            var btn = ActionButton(quarter.Item2, () =>
            {
                var maxInt = Math.Max(1, (int)_recruitmentCount.MaxValue);
                _recruitmentCount.Value = Math.Clamp(Simulation.Controls.QuickAmountRules.QuarterInteger(maxInt, q),
                    _recruitmentCount.MinValue, _recruitmentCount.MaxValue);
            }, 0, 34);
            btn.Name = "RecruitmentQuarter_" + (q * 25);
            AddPreset(btn);
        }
        void FitPresets()
        {
            var widest = 60f;
            foreach (var child in quick.GetChildren())
                if (child is Button button) widest = MathF.Max(widest, button.GetCombinedMinimumSize().X);
            var columnCount = form.Size.X >= 4 * widest + 18 ? 4 : 2;
            if (columnCount != quick.Columns) quick.Columns = columnCount;
        }
        form.Resized += FitPresets;
        _recruitmentSlider.ValueChanged += value =>
        {
            if (_updatingRecruitmentCount) return;
            _updatingRecruitmentCount = true; _recruitmentCount.Value = value; _updatingRecruitmentCount = false;
            RefreshRecruitmentQuote();
        };
        _recruitmentCount.ValueChanged += value =>
        {
            if (_updatingRecruitmentCount) return;
            _updatingRecruitmentCount = true; _recruitmentSlider.Value = value; _updatingRecruitmentCount = false;
            RefreshRecruitmentQuote();
        };
        SectionRule(form, "ORDER REVIEW");
        _recruitmentDetails = Title("", 14, Ui.Colour("text.body_soft")); _recruitmentDetails.Name = "RecruitmentOrderDetails";
        _recruitmentDetails.AddThemeConstantOverride("line_spacing", 3);
        _recruitmentDetails.AutowrapMode = TextServer.AutowrapMode.WordSmart; form.AddChild(_recruitmentDetails);

        var footer = new VBoxContainer { Name = "RecruitmentOrderFooter" }; footer.AddThemeConstantOverride("separation", 6); order.AddChild(footer);
        _recruitmentOrderStatus = Title("", 14, Ui.Colour("text.body")); _recruitmentOrderStatus.Name = "RecruitmentOrderStatus";
        _recruitmentOrderStatus.AutowrapMode = TextServer.AutowrapMode.WordSmart; footer.AddChild(_recruitmentOrderStatus);
        _recruitmentOnMap = ActionButton("Choose training region on map", () =>
            BeginRecruitmentPlacement(RecruitmentTemplateId(), (int)_recruitmentCount.Value, _recruitmentMode), 0, 38, true);
        _recruitmentOnMap.Name = "RecruitmentOnMap"; _recruitmentOnMap.ClipText = true;
        Tip(_recruitmentOnMap, "Keep this template, batch size and posture, then click an owned training region on the map."); footer.AddChild(_recruitmentOnMap);
        _recruitmentSubmit = ActionButton("Begin training", () =>
        {
            if (!RecruitmentChoiceAvailable()) { RefreshRecruitment(); return; }
            // Admission marks the interface dirty. The normal frame will refresh the world once.
            // Publish the paid order and visible totals immediately, even with the clock paused.
            CommitImmediateCampaignCommand(new RaiseArmyCommand
            {
                IssuerId = _campaign.Player.Id, StateMapIndex = _recruitmentRegion.GetSelectedId(),
                TemplateId = RecruitmentTemplateId(), Divisions = (int)_recruitmentCount.Value, Mode = _recruitmentMode
            }, refreshHud: !IsNewShellActive, wakeGlobe: false);
            if (IsNewShellActive) _shell?.Corner.RefreshResources(_campaign.Player);
            RefreshRecruitmentQuote();
        }, 0, 38, true);
        _recruitmentSubmit.Name = "RecruitmentSubmit";
        void TriggerRecruitEverywhere()
        {
            if (!RecruitmentChoiceAvailable()) { RefreshRecruitment(); return; }
            var plan = CommitImmediateCampaignWrite(c => Simulation.Controls.BatchActionUndo.ExecuteEverywhereRecruitment(c, c.Player, null, RecruitmentTemplateId(), _recruitmentMode, Math.Max(1, (int)_recruitmentCount.Value), isQuarter: false), true, true);
            if (_recruitmentOrderStatus is not null)
                _recruitmentOrderStatus.Text = plan.Items.Count > 0
                    ? Simulation.Loc.Format("Done in {0} region(s) ({1}) — Undo (Ctrl+Z)",
                        plan.Items.Count, Simulation.Loc.Format("{0} × {1}", plan.TotalDivisions,
                            Tr(RecruitmentSystem.Templates(_campaign).FirstOrDefault(t => t.Id == RecruitmentTemplateId())?.Name ?? RecruitmentTemplateId())))
                    : plan.Refusal;
            PlayStrategicCue(plan.Items.Count > 0 || IsNetworkClient ? "ui_select" : "ui_error");
            RefreshRecruitment();
        }
        EverywhereButtonHelper.Attach(_recruitmentSubmit, null, TriggerRecruitEverywhere, () =>
        {
            if (!RecruitmentChoiceAvailable()) return _recruitmentOrderStatus.Text;
            var plan = Simulation.Controls.QuickAmountRules.PlanEverywhereRecruitment(
                _campaign, _campaign.Player, null, RecruitmentTemplateId(), _recruitmentMode,
                Math.Max(1, (int)_recruitmentCount.Value), isQuarter: false);
            return plan.Items.Count == 0
                ? plan.Refusal
                : Simulation.Loc.Format(
                    Simulation.Controls.ControlSchemeRules.RmbEverywhereEnabled
                        ? "Click: apply to active region\nShift+click / Right-click: apply Everywhere ({0} region(s), {1} total, {2})"
                        : "Click: apply to active region\nShift+click: apply Everywhere ({0} region(s), {1} total, {2})",
                    plan.Items.Count, plan.TotalDivisions, Fmt.Money(plan.TotalCost));
        });
        var actions = new HFlowContainer { Name = "RecruitmentTrainingActions" };
        actions.AddThemeConstantOverride("h_separation", 8);
        actions.AddThemeConstantOverride("v_separation", 5);
        footer.AddChild(actions);
        _recruitmentSubmit.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        actions.AddChild(_recruitmentSubmit);

        var recruitEverywhereBtn = ActionButton("Do everywhere", TriggerRecruitEverywhere, 0, 38);
        _recruitmentEverywhere = recruitEverywhereBtn;
        recruitEverywhereBtn.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        recruitEverywhereBtn.Name = "RecruitmentEverywhere";
        EverywhereButtonHelper.Attach(recruitEverywhereBtn, null, null, () =>
        {
            if (!RecruitmentChoiceAvailable()) return _recruitmentOrderStatus.Text;
            var plan = Simulation.Controls.QuickAmountRules.PlanEverywhereRecruitment(
                _campaign, _campaign.Player, null, RecruitmentTemplateId(), _recruitmentMode,
                Math.Max(1, (int)_recruitmentCount.Value), isQuarter: false);
            return plan.Items.Count == 0
                ? plan.Refusal
                : Simulation.Loc.Format("Apply to {0} eligible region(s): {1} total for {2}\n\nRefundable via Ctrl+Z until your next order.",
                    plan.Items.Count, plan.TotalDivisions, Fmt.Money(plan.TotalCost));
        });
        actions.AddChild(recruitEverywhereBtn);

        var queue = RecruitmentScroll(_recruitmentPages["queue"], "RecruitmentQueueScroll");
        queue.AddChild(Title("Occupation pauses training. Cancellation returns all recruits and up to 75% of the unspent procurement budget.", 12, Ui.Colour("text.caption")));
        _recruitmentQueue = new VBoxContainer(); _recruitmentQueue.AddThemeConstantOverride("separation", 8); queue.AddChild(_recruitmentQueue);
        _recruitmentStockpileHost = RecruitmentScroll(_recruitmentPages["depots"], "RecruitmentDepotScroll");
        SectionRule(_recruitmentStockpileHost, "STRATEGIC STOCKPILE DEPOTS & DAILY BURN");
        _recruitmentNavalHost = RecruitmentScroll(_recruitmentPages["navy"], "RecruitmentNavyScroll");
        AddContractorRows(RecruitmentScroll(_recruitmentPages["contractors"], "RecruitmentContractorScroll"));
        panel.Resized += FitRecruitmentWorkbench;
        _hudNavigationPanel.Resized += () => FitWorkspaceNavigationInset(_recruitmentLayer);
        _recruitmentTemplateCards.Resized += FitRecruitmentCards;
    }

    private VBoxContainer RecruitmentScroll(Control parent, string name)
    {
        var scroll = new ScrollContainer { Name = name, SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        parent.AddChild(scroll);
        var rows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        rows.AddThemeConstantOverride("separation", 8); scroll.AddChild(rows); return rows;
    }

    private void ShowRecruitmentPage(string page, bool refresh = true)
    {
        if (_recruitmentPage != page)
        {
            foreach (var (id, body) in _recruitmentPages)
            {
                if (_recruitmentPage is not null && id != page && id != _recruitmentPage) continue;
                body.Visible = id == page;
                StyleButton(_recruitmentPageButtons[id], id == page);
            }
            _recruitmentPage = page;
            var hint = page == "navy" ? "yards.guide" : FormationGuide;
            _recruitmentGuide.Text = Tr(hint);
            _recruitmentGuide.SetMeta(LocSourceMeta, hint);
            _recruitmentGuide.SetMeta(LocAppliedMeta, _recruitmentGuide.Text);
        }
        if (refresh) RefreshRecruitment();
    }

    private void FilterRecruitmentTemplates()
    {
        var query = _recruitmentTemplateSearch.Text.Trim();
        var found = false;
        foreach (var (id, button) in _recruitmentCardButtons)
        {
            var show = query.Length == 0 || id.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                RecruitmentName(UnitTypeCatalog.Get(id)).Contains(query, StringComparison.OrdinalIgnoreCase);
            if (button.Visible != show) button.Visible = show;
            found |= show;
        }
        _recruitmentNoTemplates.Visible = !found;
    }

    private void FitRecruitmentCards()
    {
        if (!_recruitmentTemplateCards.IsVisibleInTree()) return;
        var scale = Ui.PixelScale(_recruitmentLayer);
        var width = _recruitmentTemplateCards.Size.X;
        var cardWidth = width * scale >= Ui.Metric("recruitment.two_card_width_pixels", 440) ? (width - 8) * .5f : width;
        var size = new Vector2(MathF.Max(100, MathF.Floor(cardWidth)), Ui.Metric("recruitment.card_height_pixels", 66) / scale);
        if (_recruitmentCardSize == size) return;
        _recruitmentCardSize = size;
        foreach (var card in _recruitmentCardButtons.Values)
            if (card.CustomMinimumSize != size) card.CustomMinimumSize = size;
    }

    private void FitRecruitmentWorkbench()
    {
        if (_recruitmentLayer is not { Visible: true } || _recruitmentTemplateSearch is null) return;
        var scale = Ui.PixelScale(_recruitmentLayer);
        var preference = InterfaceScale.Applied;
        // Width changes only affect the flow. A new subtree, scale, language or a
        // data-only skin override still updates the complete typography and targets.
        var heading = Ui.Metric("recruitment.minimum_heading_pixels", 20);
        var caption = Ui.Metric("recruitment.minimum_caption_pixels", 12);
        var text = Ui.Metric("recruitment.minimum_font_pixels", 14);
        var target = Ui.Metric("recruitment.target_pixels", 32);
        var fit = (scale, preference, heading, caption, text, target, Loc.Language);
        if (!_recruitmentFitDirty && _recruitmentFit == fit)
        {
            FitRecruitmentCards();
            return;
        }
        _recruitmentFitDirty = false;
        _recruitmentFit = fit;
        Fit(_recruitmentLayer);
        FitRecruitmentCards();
        if (_recruitmentDepotLabels.Count > 0) FitRecruitmentDepotReading();
        void Fit(Node node)
        {
            // Only retained depot values use their dedicated fitter, not the section heading.
            if (node is Label depot && (depot.Name.ToString().StartsWith("RecruitmentDepotName_", StringComparison.Ordinal) ||
                depot.Name.ToString().StartsWith("RecruitmentDepotValue_", StringComparison.Ordinal))) return;
            if (node is Control control && control is Label or Button or LineEdit or SpinBox or HSlider)
            {
                if (!control.HasMeta("recruitment_base_font")) control.SetMeta("recruitment_base_font", control.GetThemeFontSize("font_size"));
                var authored = control.GetMeta("recruitment_base_font").AsInt32();
                var floor = authored >= 20 ? heading : authored <= 12 ? caption : text;
                var size = DecisionReadability.FontSize(authored, scale, preference, Math.Clamp(floor, 8, 36));
                if (control.GetThemeFontSize("font_size") != size) control.AddThemeFontSizeOverride("font_size", size);
                // ScreenHeader and SectionRule reserve their caption's intrinsic width.
                // With WordSmart the expanding hairline takes the entire row except one glyph.
                if (control is Label label)
                {
                    if (label.Name != "ScreenHeaderTitle" && label.Name != "ScreenHeaderSubtitle" &&
                        label.Name != "SectionCaption" && label.Name != "SectionCount")
                        label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
                }
                else if (control.GetParent() != _recruitmentTemplateCards)
                {
                    if (!control.HasMeta("recruitment_base_height")) control.SetMeta("recruitment_base_height", control.CustomMinimumSize.Y);
                    var height = MathF.Max(control.GetMeta("recruitment_base_height").AsSingle(), target * preference / scale);
                    if (MathF.Abs(control.CustomMinimumSize.Y - height) > .1f) control.CustomMinimumSize = new Vector2(control.CustomMinimumSize.X, height);
                }
            }
            foreach (var child in node.GetChildren()) Fit(child);
        }
    }

    private bool HandleRecruitmentWorkbenchShortcut(InputEventKey key)
    {
        if (_recruitmentLayer is not { Visible: true } || !_recruitmentTemplateSearch.IsVisibleInTree() ||
            _pauseMenuLayer is { Visible: true } || _settingsLayer is { Visible: true } || _handbookLayer is { Visible: true } ||
            _navigatorLayer is { Visible: true } || _developerConsoleLayer is { Visible: true }) return false;
        if (key.Keycode == Key.Escape && GetViewport().GuiGetFocusOwner() == _recruitmentTemplateSearch)
        { _recruitmentLayer.Hide(); return true; }
        if (!(key.CtrlPressed || key.MetaPressed) || key.AltPressed || Letter(key) != Key.F) return false;
        // An explicit keyboard shortcut must also work on tablets with a keyboard.
        // ConfigureTouchInput keeps the virtual keyboard reserved for an actual tap.
        _recruitmentTemplateSearch.GrabFocus();
        _recruitmentTemplateSearch.SelectAll();
        return true;
    }
}
