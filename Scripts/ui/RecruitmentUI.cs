using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private Control _recruitmentLayer;
    private OptionButton _recruitmentTemplate, _recruitmentRegion;
    private SpinBox _recruitmentCount;
    private HSlider _recruitmentSlider;
    private Label _recruitmentBatchHeading;
    private Label _recruitmentDetails;
    private Button _recruitmentSubmit, _recruitmentOnMap, _recruitmentEverywhere;
    private VBoxContainer _recruitmentQueue;
    private VBoxContainer _recruitmentStockpileHost;
    private readonly Dictionary<string, (Label Caption, Label Value)> _recruitmentDepotLabels = new();
    private HFlowContainer _recruitmentTemplateCards;
    private HFlowContainer _recruitmentModeButtonsHost;
    private VBoxContainer _recruitmentNavalHost;
    private MobilisationMode _recruitmentMode = MobilisationMode.Standard;
    private readonly Dictionary<MobilisationMode, Button> _recruitmentModeButtons = new();
    private string[] _recruitmentTemplates = Array.Empty<string>();
    private int _recruitmentViewer = -1;
    private string _recruitmentQueueState = "";
    private bool _updatingRecruitmentCount;
    private bool _bindingRecruitment;
    private MobilisationMode? _styledRecruitmentMode;
    private readonly Dictionary<string, (UnitTypeDefinition Template, string Language, float Cost, int Days, bool Selected)>
        _recruitmentCardState = new(StringComparer.Ordinal);

    // Called only under the opaque campaign loading screen. Build a fresh workbench,
    // then give the actual Army page one frame for text shaping and layout. Showing
    // this layer directly avoids navigation, placement, focus and campaign commands.
    private IEnumerable<int> PrepareRecruitmentCatalogue()
    {
        if (_recruitmentLayer is { Visible: true } || _campaign?.Player is not { } player) yield break;
        if (_recruitmentLayer is null) BuildRecruitmentWorkbench();
        if (RecruitmentSystem.Templates(_campaign).Take(65).Count() > 64 || _campaign.Player != player) yield break;
        BindRecruitmentTemplates(HistoricalInfantry.Current(_campaign).Id);
        ShowRecruitmentPage("army", refresh: false);
        RefreshRecruitmentCatalogue(player);
        if (_campaign.Player != player || _campaign.StatesOf(player).Length > 256) yield break;
        BindRecruitmentRegions(player, -1);
        _bindingRecruitment = true;
        try
        {
            _recruitmentViewer = player.Id;
            _recruitmentLayer.Show();
            StyleRecruitmentModes();
            RefreshRecruitmentQuote();
            FitRecruitmentWorkbench();
            yield return 0;
        }
        finally
        {
            _bindingRecruitment = false;
            _recruitmentViewer = -1;
            if (IsInstanceValid(_recruitmentLayer)) _recruitmentLayer.Hide();
        }
    }

    private void OpenRecruitment(int region = -1, bool preserveSelection = false)
    {
        using var step = new FrameSeams.Step("recruitment_open");
        if (_campaign?.Player is not { IsHuman: true }) return;
        var templateId = preserveSelection ? RecruitmentTemplateId() : HistoricalInfantry.Current(_campaign).Id;
        if (preserveSelection && _recruitmentRegion is not null) region = _recruitmentRegion.GetSelectedId();
        CancelRecruitmentPlacement(); CancelConstructionPlacement();
        if (_recruitmentLayer is null) BuildRecruitmentWorkbench();
        // Raising the workspace can synchronously request a refresh of the whole HUD.
        // Bind all inputs first and publish a single quote for the final selection.
        _bindingRecruitment = true;
        try
        {
            _recruitmentViewer = _campaign.Player.Id;
            BindRecruitmentTemplates(templateId);
            BindRecruitmentRegions(_campaign.Player, region);
            ShowRecruitmentPage("army", refresh: false);
            if (_recruitmentTemplateSearch.Text.Length > 0)
            {
                _recruitmentTemplateSearch.Clear();
                FilterRecruitmentTemplates();
            }
            RaiseWorkspaceLayer(_recruitmentLayer);
            _recruitmentQueueState = "";
        }
        finally { _bindingRecruitment = false; }
        RefreshRecruitment();
    }

    private void BindRecruitmentRegions(Nation player, int region)
    {
        var states = _campaign.StatesOf(player).OrderByDescending(s => s.Buildings.GetValueOrDefault(BuildingKind.Barracks))
            .ThenBy(s => s.Name).ToArray();
        var rebuild = states.Length != _recruitmentRegion.ItemCount;
        for (var i = 0; !rebuild && i < states.Length; i++)
            rebuild = _recruitmentRegion.GetItemId(i) != states[i].MapIndex;
        if (rebuild) _recruitmentRegion.Clear();
        var selected = 0;
        for (var i = 0; i < states.Length; i++)
        {
            var state = states[i];
            var b = state.Buildings.GetValueOrDefault(BuildingKind.Barracks);
            var label = b > 0 ? Loc.Format("{0} (★ {1} barracks · {2})", state.DisplayName, b, Fmt.People(state.Population)) : $"{state.DisplayName} ({Fmt.People(state.Population)})";
            if (rebuild) _recruitmentRegion.AddItem(label, state.MapIndex);
            else if (_recruitmentRegion.GetItemText(i) != label) _recruitmentRegion.SetItemText(i, label);
            if (state.MapIndex == region) selected = i;
        }
        if (states.Length > 0 && _recruitmentRegion.Selected != selected) _recruitmentRegion.Select(selected);
    }

    private string RecruitmentName(UnitTypeDefinition t)
    {
        if (t.Id == MilitiaCore.TemplateId) return MilitiaCore.ServiceName(t, true);
        if (HistoricalInfantry.Current(_campaign).HistoricalInfantry)
        {
            if (t.Id == "marine_brigade" && t.Name == "Marine brigade") return Tr("era_army.marine");
            if (t.Id == "artillery_corps" && t.Name == "Artillery corps") return Tr("era_army.guns");
        }
        return Tr(t.Name);
    }

    private static string EarlyRecruitmentStats(UnitTypeDefinition t) =>
        Loc.Format("era_army.stats", t.SoftAttack * t.Attack, t.Defense, t.Speed, t.SupplyUse);

    private bool _infantryRefitAvailable;
    private int _infantrySelection = -1;
    private Label _infantrySummary;
    private Button _infantryOrder;
    private ReequipInfantryCommand _infantryOffer;

    // Keep a single picker and quote even for a large standing army. Prices,
    // condition and progress change without rebuilding the list of formations.
    private void BuildInfantryPicker(Nation player, List<Army> candidates)
    {
        _infantrySummary = null;
        _infantryOrder = null;
        _infantryOffer = null;
        if (candidates is not { Count: > 0 }) return;
        var panel = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        panel.AddThemeStyleboxOverride("panel", WarInsetStyle(12, 8));
        _recruitmentQueue.AddChild(panel);
        var row = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        panel.AddChild(row);
        row.AddChild(Title("era_army.refit", 14, Ui.Colour("text.body")));
        var picker = new OptionButton { Name = "InfantryRefitArmy", FitToLongestItem = false,
            SizeFlagsHorizontal = SizeFlags.ExpandFill };
        var selection = 0;
        for (var i = 0; i < candidates.Count; i++)
        {
            var a = candidates[i];
            if (a.Id == _infantrySelection) selection = i;
            picker.AddItem((a.Refit is null ? "" : "↻ ") + a.Name, a.Id);
        }
        picker.Select(selection);
        _infantrySelection = candidates[selection].Id;
        picker.ItemSelected += index =>
        {
            _infantrySelection = picker.GetItemId((int)index);
            RefreshInfantryOffer(player);
        };
        row.AddChild(picker);
        _infantrySummary = Title("", 13, Ui.Colour("text.body_soft"));
        _infantrySummary.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        row.AddChild(_infantrySummary);
        _infantryOrder = ActionButton("era_army.refit", () =>
        {
            if (_infantryOffer is not { } order || _campaign.Player?.Id != order.IssuerId) return;
            CommitImmediateCampaignCommand(order, refreshHud: true, wakeGlobe: true);
            _recruitmentQueueState = "";
            RefreshRecruitment();
            if (order.FailureReason.Length > 0 && _infantrySummary is not null)
                _infantrySummary.Text += "\n" + order.FailureReason;
        }, 190, 32);
        row.AddChild(_infantryOrder);
    }

    private void RefreshInfantryOffer(Nation player)
    {
        if (_infantrySummary is null || _infantryOrder is null) return;
        _infantryOffer = null;
        _infantryOrder.Disabled = true;
        var army = _campaign.Armies.Find(a => a.Id == _infantrySelection && a.NationId == player.Id);
        if (army is null) { _infantrySummary.Text = Tr("era_army.stale"); return; }
        var job = army.Refit;
        var target = job is null ? HistoricalInfantry.Current(_campaign) : UnitTypeCatalog.Get(job.Target);
        var details = Loc.Format("era_army.change", RecruitmentName(UnitTypeCatalog.Get(army.TemplateId)),
            RecruitmentName(target), army.Personnel) + "\n";
        _infantryOrder.Visible = job is null;
        if (job is not null)
            details += Loc.Format("era_army.work", job.Worked, job.Days, Fmt.Money(job.Paid));
        else if (HistoricalInfantry.Eligible(_campaign, player, army, target))
        {
            var cost = HistoricalInfantry.Quote(_campaign, player, army, target, out var bill);
            details += Loc.Format("era_army.price", Fmt.Money(cost), target.RefitDays) + "\n" +
                string.Join(" · ", bill.Select(k => $"{RecruitmentDepotName(k.Key)} {k.Value:0.###}"));
            if (player.Treasury < cost) details += "\n" + Tr("era_army.need");
            else if (HistoricalInfantry.CanWork(army) && player.IsHuman)
            {
                _infantryOffer = new ReequipInfantryCommand
                {
                    IssuerId = player.Id, ArmyId = army.Id, ExpectedTemplateId = army.TemplateId,
                    TargetTemplateId = target.Id, ExpectedCost = cost, ExpectedDays = target.RefitDays
                };
                _infantryOrder.Disabled = false;
            }
        }
        else details += Tr("era_army.stale");
        if (job is null || !HistoricalInfantry.CanWork(army)) details += "\n" + Tr("era_army.wait");
        _infantrySummary.Text = details;
    }

    private void BindRecruitmentTemplates(string templateId)
    {
        var templates = RecruitmentSystem.Templates(_campaign)
            .Where(t => RecruitmentSystem.IsTemplateAvailable(_campaign, _campaign.Player, t.Id))
            .OrderBy(t => t.RecruitmentCost).Select(t => t.Id).ToArray();
        if (!_recruitmentTemplates.SequenceEqual(templates))
        {
            _recruitmentTemplates = templates;
            _recruitmentTemplate.Clear();
            foreach (var id in templates) _recruitmentTemplate.AddItem(RecruitmentName(UnitTypeCatalog.Get(id)));
            _recruitmentCardsChanged = true;
        }
        else
        {
            for (var i = 0; i < templates.Length; i++)
            {
                var name = RecruitmentName(UnitTypeCatalog.Get(templates[i]));
                if (_recruitmentTemplate.GetItemText(i) != name) _recruitmentTemplate.SetItemText(i, name);
            }
        }
        var selected = Array.IndexOf(templates, templateId);
        if (selected < 0) selected = Math.Max(0, Array.IndexOf(templates, HistoricalInfantry.Current(_campaign).Id));
        if (templates.Length > 0 && _recruitmentTemplate.Selected != selected) _recruitmentTemplate.Select(selected);
    }

    private string RecruitmentTemplateId() => _recruitmentTemplates.Length == 0 ? "" :
        _recruitmentTemplates[Math.Clamp(_recruitmentTemplate?.Selected ?? 0, 0, _recruitmentTemplates.Length - 1)];

    private bool RecruitmentChoiceAvailable() =>
        _campaign?.Player is { IsHuman: true } player && player.Id == _recruitmentViewer &&
        _recruitmentTemplates.Length > 0 && RecruitmentSystem.IsTemplateAvailable(_campaign, player, RecruitmentTemplateId());

    // Technologies and mod conditions can change while the catalogue is open.
    // Rebind only on a membership change, keeping the selected ID whenever it survives.
    private bool RecruitmentTemplateSetChanged(Nation player)
    {
        var available = 0;
        foreach (var template in RecruitmentSystem.Templates(_campaign))
        {
            if (!RecruitmentSystem.IsTemplateAvailable(_campaign, player, template.Id)) continue;
            if (!_recruitmentCardButtons.ContainsKey(template.Id)) return true;
            available++;
        }
        return available != _recruitmentTemplates.Length;
    }

    private void StyleRecruitmentModes()
    {
        if (_styledRecruitmentMode == _recruitmentMode) return;
        foreach (var (mode, button) in _recruitmentModeButtons)
            if (_styledRecruitmentMode is null || mode == _styledRecruitmentMode || mode == _recruitmentMode)
                StyleButton(button, mode == _recruitmentMode);
        _styledRecruitmentMode = _recruitmentMode;
    }

    private void RefreshRecruitment()
    {
        if (_bindingRecruitment || _recruitmentLayer is not { Visible: true } || _campaign?.Player is null) return;
        var player = _campaign.Player;
        if (player.Id != _recruitmentViewer) { _recruitmentLayer.Hide(); return; }

        StyleRecruitmentModes();

        if (_recruitmentPages["depots"].Visible) RefreshRecruitmentDepots(player);
        if (_recruitmentPages["army"].Visible) RefreshRecruitmentCatalogue(player);
        if (_recruitmentPages["navy"].Visible) RefreshRecruitmentNavalSection(player);
        if (_recruitmentPages["contractors"].Visible) RefreshContractors();
        if (_recruitmentPages["queue"].Visible) RefreshRecruitmentQueue(player);
        RefreshRecruitmentQuote();
        FitRecruitmentWorkbench();
    }

    private void RefreshRecruitmentDepots(Nation player)
    {
        if (_recruitmentDepotLabels.Count == 0) BuildRecruitmentDepotRows();
        foreach (var goodId in StrategicStockpiles.TrackedGoods)
        {
            var have = StrategicStockpiles.Peek(_campaign, player, goodId);
            var cap = StrategicStockpiles.Capacity(_campaign, player, goodId);
            var gain = player.DailyStockpileGain.GetValueOrDefault(goodId);
            var burn = player.DailyStockpileBurn.GetValueOrDefault(goodId);
            var replacements = player.DailyEquipmentReplacement.GetValueOrDefault(goodId);
            var net = gain - burn;
            var fill = cap <= 0f ? 0f : have / cap;
            var token = have <= 0.1f ? "state.negative" : fill < 0.25f || net < -0.05f ? "state.warning" : "state.positive";
            var valText = $"{have:0.0}/{cap:0} ({net:+0.00;-0.00;0.00}/d)";
            var tip = Simulation.Loc.Format(
                "{0} strategic depot: {1:0.0} of {2:0.0} capacity ({3:P0})\nDaily refill from industry & imports: +{4:0.00}\nDaily operations: -{5:0.00}\nDaily durable equipment replacements: -{6:0.00}\nPersonnel losses, durable equipment and ammunition are separate. Deliveries spend real depot materials.",
                RecruitmentDepotName(goodId), have, cap, fill, gain, Math.Max(0f, burn - replacements), replacements);
            var (caption, value) = _recruitmentDepotLabels[goodId];
            caption.Text = RecruitmentDepotName(goodId);
            value.Text = valText;
            value.AddThemeColorOverride("font_color", Ui.Colour(token));
            ((Control)caption.GetParent()).TooltipText = Ui.Tip(tip);
        }
    }

    private bool _recruitmentCardsChanged;

    private void RefreshRecruitmentCatalogue(Nation player)
    {
        if (!_recruitmentCardsChanged && RecruitmentTemplateSetChanged(player))
            BindRecruitmentTemplates(RecruitmentTemplateId());
        // Membership and order come from the binding. Prices and training times stay live.
        if (_recruitmentCardsChanged)
        {
            _recruitmentFitDirty = true;
            _recruitmentCardSize = default;
            var liveTemplates = _recruitmentTemplates.ToHashSet(StringComparer.Ordinal);
            foreach (var stale in _recruitmentCardButtons.Keys.Where(id => !liveTemplates.Contains(id)).ToArray())
            {
                var old = _recruitmentCardButtons[stale];
                _recruitmentCardState.Remove(stale);
                _recruitmentTemplateCards.RemoveChild(old); old.QueueFree(); _recruitmentCardButtons.Remove(stale);
            }
        }
        var filterChanged = _recruitmentCardsChanged;
        var selectedIndex = _recruitmentTemplate.Selected;
        var infantry = HistoricalInfantry.Current(_campaign);
        var early = infantry.HistoricalInfantry;
        _infantryRefitAvailable = RecruitmentSystem.UsesHistoricalPrices(_campaign) &&
            _campaign.Armies.Any(a => a.NationId == player.Id &&
                (a.Refit is not null || HistoricalInfantry.Eligible(_campaign, player, a, infantry)));
        var language = early ? Loc.Language + ":" + infantry.Id : Loc.Language;
        for (var idx = 0; idx < _recruitmentTemplates.Length; idx++)
        {
            var tmpl = UnitTypeCatalog.Get(_recruitmentTemplates[idx]);
            var selected = selectedIndex == idx;
            var days = RecruitmentSystem.TrainingDaysOf(player, tmpl, _recruitmentMode);
            var unitCost = RecruitmentSystem.TotalBatchCost(_campaign, player, tmpl, 1, _recruitmentMode, out _);
            var known = _recruitmentCardState.TryGetValue(tmpl.Id, out var previous);
            var sameTemplate = known && ReferenceEquals(previous.Template, tmpl) && previous.Language == language;
            if (!_recruitmentCardsChanged && sameTemplate && previous.Cost == unitCost &&
                previous.Days == days && previous.Selected == selected) continue;
            if (!_recruitmentCardButtons.TryGetValue(tmpl.Id, out var cardBtn))
            {
                var id = tmpl.Id;
                cardBtn = ActionButton("", () =>
                {
                    _recruitmentTemplate.Select(Array.IndexOf(_recruitmentTemplates, id));
                    RefreshRecruitment();
                }, 210, 66);
                cardBtn.Name = "RecruitmentCard_" + id;
                cardBtn.ClipText = true; cardBtn.SetMeta("atlas_tab_button", true);
                _recruitmentCardButtons[id] = cardBtn; _recruitmentTemplateCards.AddChild(cardBtn);
            }
            if (!sameTemplate || previous.Cost != unitCost || previous.Days != days)
                cardBtn.Text = $"{CounterGlyph(tmpl.CounterSymbol)} {RecruitmentName(tmpl)}\n" + Loc.Format("{0} · {1} training days", Fmt.Money(unitCost), days);
            if (!sameTemplate)
                cardBtn.TooltipText = Ui.Tip(RecruitmentName(tmpl) + "\n" + (early ? EarlyRecruitmentStats(tmpl) : Loc.Format(
                    "Stats: Soft attack {0:0.00} · Hard attack {1:0.00} · Defense {2:0.00} · Breakthrough {3:0.00} · Armour {4:0.00} · Speed ×{5:0.00}",
                    tmpl.SoftAttack, tmpl.HardAttack, tmpl.Defense, tmpl.Breakthrough, tmpl.Armour, tmpl.Speed)));
            if (!known || previous.Selected != selected) StyleButton(cardBtn, selected);
            if (_recruitmentCardsChanged && cardBtn.GetIndex() != idx) _recruitmentTemplateCards.MoveChild(cardBtn, idx);
            _recruitmentCardState[tmpl.Id] = (tmpl, language, unitCost, days, selected);
            filterChanged |= !sameTemplate;
        }
        _recruitmentCardsChanged = false;
        if (filterChanged) FilterRecruitmentTemplates();
    }

    // Slider ticks only change the bill. Keep the catalogue, layouts and other tabs out of this path.
    private void RefreshRecruitmentQuote()
    {
        if (_recruitmentLayer is not { Visible: true } || _campaign?.Player is not { } player ||
            player.Id != _recruitmentViewer) return;
        var selectedRegionId = _recruitmentRegion.GetSelectedId();
        var service = ServicePoolText.Active(_campaign, player);
        _recruitmentPageButtons["service"].Visible = service;
        if (!service && _recruitmentPage == "service") ShowRecruitmentPage("army", refresh: false);
        var pool = service ? ServicePool.Read(_campaign, player) : default;
        if (_recruitmentPage == "service") RefreshServicePage(player, pool);
        var queueCap = RecruitmentSystem.DynamicQueueCap(_campaign, player, _recruitmentMode);
        var activeBatches = service ? pool.Batches : _campaign.Recruitment.Count(o => o.NationId == player.Id);
        _recruitmentPageButtons["queue"].Text = Loc.Format("Training queue ({0}/{1})", activeBatches, queueCap);
        if (!_recruitmentPages["army"].Visible) return;

        if (!RecruitmentChoiceAvailable())
        {
            _serviceAfter.Visible = false;
            var unavailable = _recruitmentTemplates.Length == 0 ? Tr("No matching formations.") :
                RecruitmentSystem.TemplateRefusal(_campaign, player, RecruitmentTemplateId());
            _recruitmentOrderTitle.Text = Tr("Land forces");
            _recruitmentOrderPrice.Text = _recruitmentBatchHeading.Text = _recruitmentDetails.Text = "";
            _recruitmentOrderStatus.Text = unavailable;
            _recruitmentOrderStatus.AddThemeColorOverride("font_color", Ui.Colour("state.warning"));
            _recruitmentSubmit.TooltipText = Ui.Tip(unavailable);
            _recruitmentSubmit.Disabled = _recruitmentOnMap.Disabled = _recruitmentEverywhere.Disabled = true;
            return;
        }
        _recruitmentEverywhere.Disabled = false;
        _recruitmentRegion.TooltipText = _recruitmentRegion.Selected >= 0
            ? Ui.Tip(_recruitmentRegion.GetItemText(_recruitmentRegion.Selected)) : "";

        var selectedState = _campaign.StateByMapIndex(selectedRegionId);
        var maxBatch = RecruitmentSystem.MaxDivisionsPerBatch(_campaign, player, selectedState, _recruitmentMode, RecruitmentTemplateId());
        _updatingRecruitmentCount = true;
        _recruitmentCount.MaxValue = maxBatch;
        _recruitmentSlider.MaxValue = maxBatch;
        if (_recruitmentCount.Value > maxBatch) _recruitmentCount.Value = maxBatch;
        _recruitmentSlider.Value = _recruitmentCount.Value;
        _updatingRecruitmentCount = false;

        _recruitmentBatchHeading.Text = Simulation.Loc.Format(
            "Batch size: 1–{0} · training queue {1}/{2}",
            maxBatch, activeBatches, queueCap);

        var t = UnitTypeCatalog.Get(RecruitmentTemplateId());
        var count = (int)_recruitmentCount.Value;
        _serviceAfter.Visible = service;
        if (service)
        {
            var required = (long)t.RecruitmentPersonnel * count;
            _serviceAfter.Text = ServicePoolText.AfterOrder(pool.Available, required);
            _serviceAfter.AddThemeColorOverride("font_color", Ui.Colour(required > pool.Available ? "state.warning" : "text.body"));
        }
        var reason = RecruitmentSystem.Validate(_campaign, player.Id, selectedRegionId, t.Id, count, allowDeficit: false, _recruitmentMode);
        var totalCost = RecruitmentSystem.TotalBatchCost(_campaign, player, t, count, _recruitmentMode, out var surcharge);
        var trainDays = RecruitmentSystem.TrainingDaysOf(player, t, _recruitmentMode);
        var bill = RecruitmentSystem.MaterialBill(_campaign, t, count, _recruitmentMode);
        var billText = string.Join("\n", bill.Select(kv =>
        {
            var have = StrategicStockpiles.Peek(_campaign, player, kv.Key);
            return Loc.Format("{0} {1:0.#} (available {2:0.#})", RecruitmentDepotName(kv.Key), kv.Value, have);
        }));

        var modeNote = _recruitmentMode switch
        {
            MobilisationMode.RapidCallUp => Simulation.Loc.Format("Rapid Call-Up: -{0:P1} stability · accelerated 40% training time",
                _campaign.Defines.RapidCallUpStabilityPerDivision * count),
            MobilisationMode.TotalMobilisation => Simulation.Loc.Format("TOTAL MOBILISATION: -{0:P1} stability · emergency 15% training time · regional strain",
                _campaign.Defines.TotalMobilisationStabilityPerDivision * count),
            _ => Tr("Standard peacetime/wartime cadre training (no stability penalty)")
        };

        _recruitmentDetails.Text = HistoricalInfantry.Current(_campaign).HistoricalInfantry
            ? Loc.Format("era_army.details", count, RecruitmentName(t), count * t.RecruitmentPersonnel, modeNote,
                Fmt.Money(totalCost), trainDays, Fmt.Money(surcharge), billText.Length == 0 ? "—" : "\n" + billText,
                EarlyRecruitmentStats(t), Fmt.Money(player.Treasury), service ? pool.Available : player.ManpowerReserve)
            : Simulation.Loc.Format(
            "{0} × {1} · {2:N0} personnel · {3}\n" +
            "Total cost: {4} ({5} days) · Surcharge for missing depot stock: {6}\n" +
            "Depot draw: {7}\n" +
            "Stats: Soft attack {8:0.00} · Hard attack {9:0.00} · Defense {10:0.00} · Breakthrough {11:0.00} · Armour {12:0.00} · Speed ×{13:0.00}\n" +
            "Available: Treasury {14} · Manpower reserve {15:N0}\n",
            count, RecruitmentName(t), count * t.RecruitmentPersonnel, modeNote,
            Fmt.Money(totalCost), trainDays, Fmt.Money(surcharge),
            billText.Length == 0 ? "—" : "\n" + billText,
            t.SoftAttack, t.HardAttack, t.Defense, t.Breakthrough, t.Armour, t.Speed,
            Fmt.Money(player.Treasury), service ? pool.Available : player.ManpowerReserve);

        if (_infantryRefitAvailable) _recruitmentDetails.Text += "\n" + Tr("era_army.queue");
        _recruitmentOrderTitle.Text = Loc.Format("{0} × {1}", count, RecruitmentName(t));
        _recruitmentOrderPrice.Text = Loc.Format("{0} · {1} days · {2:N0} recruits", Fmt.Money(totalCost), trainDays, count * t.RecruitmentPersonnel);
        _recruitmentOrderStatus.Text = reason.Length > 0 ? Tr(reason) :
            t.Id == MilitiaCore.TemplateId ? MilitiaCore.ServiceTerms(true) : Tr("Ready to begin training.");
        _recruitmentOrderStatus.AddThemeColorOverride("font_color", Ui.Colour(reason.Length == 0 ? "state.positive" : "state.warning"));

        var submitCaption = _recruitmentMode switch
        {
            MobilisationMode.RapidCallUp => Simulation.Loc.Format("RAPID CALL-UP: {0} × {1} ({2}d)", count, Tr(t.Name), trainDays),
            MobilisationMode.TotalMobilisation => Simulation.Loc.Format("EMERGENCY MOBILISE: {0} × {1} ({2}d)", count, Tr(t.Name), trainDays),
            _ => Simulation.Loc.Format("Begin training: {0} × {1} ({2}d)", count, Tr(t.Name), trainDays)
        };
        _recruitmentSubmit.Text = Tr("Begin training");
        _recruitmentSubmit.TooltipText = Ui.Tip(submitCaption);
        _recruitmentSubmit.Disabled = reason.Length > 0;
        _recruitmentOnMap.Disabled = !RecruitmentSystem.Enabled(_campaign) || _recruitmentTemplates.Length == 0;
    }

    private void RefreshRecruitmentQueue(Nation player)
    {
        var queueState = _recruitmentViewer + ":" + string.Join(";", _campaign.Recruitment.Where(o => o.NationId == _recruitmentViewer)
            .Select(o => $"{o.Id}:{o.TrainedDays}:{o.Mode}:{RecruitmentSystem.DeploymentProvince(_campaign, o.NationId, o.StateMapIndex)}"));
        if (InterfaceInteractionGuard.Busy(_recruitmentQueue)) return;
        List<Army> candidates = null;
        if (RecruitmentSystem.UsesHistoricalPrices(_campaign))
        {
            var target = HistoricalInfantry.Current(_campaign);
            candidates = _campaign.Armies.Where(a => a.NationId == player.Id &&
                (a.Refit is not null || HistoricalInfantry.Eligible(_campaign, player, a, target))).ToList();
            queueState += "|" + Loc.Language + "|" + target.Id + "|" +
                string.Join(";", candidates.Select(a => $"{a.Id}:{a.Name}:{a.Refit?.Target}"));
        }
        if (queueState == _recruitmentQueueState) { RefreshInfantryOffer(player); return; }
        _recruitmentQueueState = queueState;
        _recruitmentFitDirty = true;
        foreach (var child in _recruitmentQueue.GetChildren()) { _recruitmentQueue.RemoveChild(child); child.QueueFree(); }
        BuildInfantryPicker(player, candidates);
        RefreshInfantryOffer(player);
        foreach (var order in _campaign.Recruitment.Where(o => o.NationId == player.Id))
        {
            var block = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            block.AddThemeStyleboxOverride("panel", WarInsetStyle(12, 8));
            _recruitmentQueue.AddChild(block);
            var row = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            row.AddThemeConstantOverride("separation", 4);
            block.AddChild(row);

            var state = _campaign.States.Find(s => s.MapIndex == order.StateMapIndex);
            var paused = RecruitmentSystem.DeploymentProvince(_campaign, order.NationId, order.StateMapIndex) <= 0;
            var modeBadge = order.Mode == MobilisationMode.TotalMobilisation ? " · " + Tr("Emergency mobilisation") :
                            order.Mode == MobilisationMode.RapidCallUp ? " · " + Tr("Rapid call-up") : "";
            row.AddChild(Title($"{order.Count} × {RecruitmentName(UnitTypeCatalog.Get(order.TemplateId))}{modeBadge} — {state?.DisplayName}\n" +
                Loc.Format("{0}/{1} training days", order.TrainedDays, order.DurationDays) + " · " +
                Tr(paused ? "Training paused: region unavailable" : "Training in progress"), 13, Ui.Colour("text.body_soft")));
            row.AddChild(new ProgressBar { MaxValue = Math.Max(1, order.DurationDays), Value = order.TrainedDays, CustomMinimumSize = new Vector2(0, 14) });
            var id = order.Id;
            row.AddChild(ActionButton("Cancel training", () =>
            {
                CommitImmediateCampaignCommand(new CancelRecruitmentCommand { IssuerId = player.Id, OrderId = id },
                    refreshHud: true, wakeGlobe: true);
                _recruitmentQueueState = "";
                RefreshRecruitment();
            }, 140, 28));
        }
        if (_recruitmentQueue.GetChildCount() == 0)
            _recruitmentQueue.AddChild(Title("No divisions in training.", 13, Ui.Colour("text.caption")));
    }

    private void RefreshRecruitmentNavalSection(Nation player)
    {
        if (_recruitmentNavalHost is null) return;
        _recruitmentFitDirty = true;
        ClearRuntimeChildren(_recruitmentNavalHost);

        var slips = Shipbuilding.Slipways(_campaign, player, _recruitmentMode);
        var fleets = _campaign.Fleets.Where(f => f.NationId == player.Id && f.Hulls > 0).ToList();
        var buildDays = Shipbuilding.BuildDays(_campaign, player) * (_recruitmentMode switch
        {
            MobilisationMode.RapidCallUp => 0.40f,
            MobilisationMode.TotalMobilisation => 0.16f,
            _ => 1f
        });

        _recruitmentNavalHost.AddChild(Title(Simulation.Loc.Format(
            "Active naval slipways: {0:0.#} · Est. hull completion at current posture: ~{1:0} days · Daily yard outlay: {2}",
            slips, MathF.Max(14f, buildDays), Fmt.Money(Shipbuilding.DailyCost(_campaign, player))), 12, Ui.Colour("text.body_soft")));

        var newFleetRow = new HFlowContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        newFleetRow.AddThemeConstantOverride("h_separation", 8);
        newFleetRow.AddThemeConstantOverride("v_separation", 6);
        _recruitmentNavalHost.AddChild(newFleetRow);

        foreach (var (hulls, label) in new[]
        {
            (5, "Commission new 5-hull squadron"),
            (15, "Commission new 15-hull task force"),
            (30, "Mobilise 30-hull battle fleet")
        })
        {
            var h = hulls;
            var cost = _campaign.Defines.HullCost * h * (_recruitmentMode == MobilisationMode.TotalMobilisation ? 1.5f : 1.15f);
            var btn = ActionButton($"{Tr(label)} ({Fmt.Money(cost)})", () =>
            {
                CommitImmediateCampaignCommand(new CommissionNewFleetCommand
                {
                    IssuerId = player.Id,
                    ProvinceId = -1,
                    Hulls = h,
                    Mode = _recruitmentMode
                }, refreshHud: true, wakeGlobe: true);
                RefreshRecruitment();
            }, 0, 32, h == 15);
            btn.Disabled = player.Treasury < cost;
            btn.TooltipText = Ui.Tip(Tr("Immediately commissions a new naval squadron in your primary coastal port and lays down the remaining hulls under the selected mobilisation posture."));
            newFleetRow.AddChild(btn);
        }

        foreach (var fleet in fleets)
        {
            var captured = fleet;
            var fCard = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            fCard.AddThemeStyleboxOverride("panel", WarInsetStyle(12, 8));
            _recruitmentNavalHost.AddChild(fCard);

            var fRow = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            fRow.AddThemeConstantOverride("separation", 10);
            fCard.AddChild(fRow);

            var fInfo = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            var posture = Tr(fleet.HullOrderMode switch { MobilisationMode.RapidCallUp => "Rapid call-up",
                MobilisationMode.TotalMobilisation => "Emergency mobilisation", _ => "Standard training" });
            fInfo.AddChild(Title(Loc.Format("{0} · {1} hulls afloat · {2} on slipways ({3})",
                Loc.Get(fleet.Name), fleet.Hulls, fleet.HullsOrdered, posture), 13, Ui.Colour("text.bright")));
            fInfo.AddChild(Title(Simulation.Loc.Format("Strength {0:P0} · Supply {1:P0} · Readiness {2:P0}", fleet.Strength, fleet.Supply, fleet.Readiness), 11, Ui.Colour("text.caption")));
            fRow.AddChild(fInfo);

            var fleetActions = new HFlowContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            fleetActions.AddThemeConstantOverride("h_separation", 8);
            fleetActions.AddThemeConstantOverride("v_separation", 6);
            fRow.AddChild(fleetActions);

            foreach (var addCount in new[] { 5, 15, 30 })
            {
                var c = addCount;
                var addBtn = ActionButton(Loc.Format("Order {0} hulls", c), () =>
                {
                    CommitImmediateCampaignCommand(new OrderHullsCommand
                    {
                        IssuerId = player.Id,
                        FleetId = captured.Id,
                        Count = c,
                        Mode = _recruitmentMode
                    }, refreshHud: true, wakeGlobe: true);
                    RefreshRecruitment();
                }, 86, 30);
                fleetActions.AddChild(addBtn);
            }
            if (fleet.HullsOrdered > 0)
            {
                var cancelBtn = ActionButton("Cancel", () =>
                {
                    CommitImmediateCampaignCommand(new OrderHullsCommand
                    {
                        IssuerId = player.Id,
                        FleetId = captured.Id,
                        Count = -captured.HullsOrdered
                    }, refreshHud: true, wakeGlobe: true);
                    RefreshRecruitment();
                }, 76, 30);
                fleetActions.AddChild(cancelBtn);
            }
        }
    }
}
