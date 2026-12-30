using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using Godot;
using Activity = DealOrForce.Simulation.ArmyAssaultPresentation.Activity;

namespace DealOrForce;

/// <summary>
/// Division roster rows, stack readiness KPIs, manual selection, condition bars,
/// clickable active-battle status pips, and division tooltips for <see cref="ArmyPanelUI"/>.
/// </summary>
public partial class DealOrForceGame
{
    private static string CounterGlyph(string counterSymbol) => counterSymbol switch
    {
        "armor" => "▬",
        "mechanized" => "◈",
        "motorized" => "⊙",
        "artillery" => "●",
        "cavalry" => "╱",
        _ => "✕"
    };

    private string SeaLiftCaption(Simulation.Army army)
    {
        if (Simulation.SeaLift.Of(_campaign, army) is not { } lift) return "";
        string Region(int province)
        {
            var map = _campaign.ProvinceMap;
            if (map is null || province <= 0 || province > map.ProvinceCount) return "?";
            return _campaign.States.Find(s => s.MapIndex == map.ProvinceToState[province])?.DisplayName ?? "?";
        }
        var fleet = _campaign.Fleets.Find(f => f.Id == lift.FleetId);
        var fleetName = fleet is null ? "?" : Simulation.Loc.Get(fleet.Name);
        if (army.EmbarkedFleetId >= 0) return Simulation.Loc.Format("⚓ aboard {0}, landing at {1}", fleetName, Region(lift.LandingProvinceId));
        return army.ProvinceId == lift.PortProvinceId
            ? Simulation.Loc.Format("⚓ waiting at {0} for {1}", Region(lift.PortProvinceId), fleetName)
            : Simulation.Loc.Format("⚓ marching to {0} to board {1}", Region(lift.PortProvinceId), fleetName);
    }

    private void RefreshArmyReadinessStrip(in ArmySelectionMetrics selected)
    {
        if (_armyKpiValues[0] is null) return;
        var str = selected.Strength;
        var org = selected.Organisation;
        var sup = selected.Supply;
        var offensive = selected.Offensive;
        DrawGauge(0, str, str < .45f ? "state.negative" : str < .70f ? "state.warning" : "combat.strength");
        DrawGauge(1, org, org < .35f ? "state.negative" : org < .60f ? "state.warning" : "combat.organisation");
        DrawGauge(2, sup, sup < .45f ? "state.negative" : sup < .75f ? "state.warning" : "combat.supply");
        DrawGauge(3, selected.Preparation, offensive ? "state.info" : "state.positive");

        void DrawGauge(int i, float value, string tone)
        {
            var v = Math.Clamp(value, 0f, 1f);
            var caption = _armyGaugeCaptions[i];
            caption.Text = Tr(i switch {
                0 => "army.workspace.strength",
                3 => offensive ? "army.workspace.plan" : "army.workspace.entrench",
                _ => ArmyGaugeKeys[i]
            });
            caption.TooltipText = caption.Text;
            caption.MouseFilter = MouseFilterEnum.Pass;
            _armyKpiValues[i].Text = $"{v:P0}";
            var colour = Ui.Colour(tone);
            _armyKpiValues[i].AddThemeColorOverride("font_color", Ui.Colour("text.bright").Lerp(colour, 0.45f));
            _armyKpiFills[i].Color = colour;
            _armyKpiFills[i].AnchorRight = Math.Max(0.02f, v);
        }
    }

    // Keep at most the visible roster (120 rows). A button never changes the
    // division it invokes, even across a reorder, a campaign reload or an ID reuse.
    private sealed record RosterView(RosterBand Line, Button Pick, Button TouchStats, ProgressBar Organisation,
        ProgressBar Strength, ProgressBar Equipment, Label Reason, int Id,
        RosterStatus Status);
    private readonly record struct RosterStatus(string Glyph, string Token, string Help, int Battle, int Width);
    private readonly Dictionary<Army, RosterView> _rosterViews = new(ReferenceEqualityComparer.Instance);
    private VBoxContainer _rosterHost;
    private (int, string, int, int, int, int) _rosterLook;

    private static class RosterTheme
    {
        internal static int Revision;
        static RosterTheme() => InterfaceSkin.Changed += () => Revision++;
    }

    // Keep the entire selection, including officers outside the visible page.
    // The top/bottom margins reserve exact scroll space for unmounted rows.
    // Never rebind a button under a pointer to a different division.
    private ScrollContainer _rosterScroll;
    private MarginContainer _rosterMargin;
    private Army[] _rosterOrder = Array.Empty<Army>();
    private (Army Unit, string Name)[] _rosterInput = Array.Empty<(Army, string)>();
    private int _rosterStart, _rosterEnd, _rosterPitch;
    private bool _rosterScrollQueued;
    private const int RosterOverscan = 4;
    private const int CompactRosterLimit = 18;
    private const int OrgWidth = 32, StrengthWidth = 30, EquipmentWidth = 30, ReasonWidth = 80, ColumnGap = 4;

    private (int Start, int End) RosterRange(int count)
    {
        if (count <= CompactRosterLimit) return (0, count);
        int pitch = _rosterPitch > 0 ? _rosterPitch : ArmyRowHeight + RosterGap;
        int top = Math.Clamp(_rosterScroll.ScrollVertical / pitch, 0, count - 1);
        int visible = Math.Max(6, Mathf.CeilToInt(_rosterScroll.Size.Y / pitch) + 2);
        return (Math.Max(0, top - RosterOverscan), Math.Min(count, top + visible + RosterOverscan));
    }

    private void QueueRosterScroll()
    {
        if (_rosterScrollQueued || _rosterOrder.Length <= CompactRosterLimit || !_armyRoster.IsVisibleInTree()) return;
        _rosterScrollQueued = true;
        Callable.From(ScrollRoster).CallDeferred();
    }

    private void ScrollRoster()
    {
        _rosterScrollQueued = false;
        if (_campaign is null || _rosterOrder.Length <= CompactRosterLimit || !IsInstanceValid(_armyRoster) ||
            !_armyRoster.IsVisibleInTree()) return;
        var range = RosterRange(_rosterOrder.Length);
        if (range == (_rosterStart, _rosterEnd)) return;
        var world = _campaign;
        bool needRead = ReferenceEquals(_simRunner.Campaign, world) && _simRunner.IsActive &&
            !world.AccessGate.IsHeldByCurrentThread;
        if (needRead && !world.TryEnterRead(0, requestWindowOnMiss: true))
        {
            // Retry on a later frame. Requeuing directly here would starve the event loop.
            if (!_rosterScrollQueued)
            {
                _rosterScrollQueued = true;
                GetTree().Connect(SceneTree.SignalName.ProcessFrame, Callable.From(ScrollRoster), (uint)ConnectFlags.OneShot);
            }
            return;
        }
        try
        {
            if (_selectedArmy is null || _selectedArmies.Count != _rosterOrder.Length) return;
            DrawRosterRange(_selectedArmy.Id);
        }
        finally { if (needRead) world.ExitRead(); }
    }

    private Button _returnWhy, _stripReturnWhy;
    private readonly Dictionary<string, int> _returnRefusals = new();
    private int _returnDivisionCount;

    private static string ReturnAdvice(string refusal) => refusal switch
    {
        ArmyHomecoming.RefusalAlreadyHome => Loc.Format("blocked.return.march", Loc.Get("army.strip.move")),
        ArmyHomecoming.RefusalInBattle => Loc.Format("blocked.return.battle", Loc.Get("Leave battle")),
        ArmyHomecoming.RefusalAtSea => Loc.Get("blocked.return.sea"),
        ArmyHomecoming.RefusalVolunteers => Loc.Get("blocked.return.volunteer"),
        ArmyHomecoming.RefusalNoHomeland => Loc.Get("blocked.return.control"),
        ArmyHomecoming.RefusalEncircled => Loc.Get("blocked.return.relieve"),
        _ => Loc.Get("blocked.return.own")
    };

    private void ExplainReturnHome(Button source)
    {
        var issues = new List<BlockedActionHelp.Issue>();
        foreach (var (refusal, count) in _returnRefusals)
        {
            string reason = Loc.Get(refusal);
            if (_returnDivisionCount > 1) reason = Loc.Format("blocked.return.group", count, reason);
            issues.Add(new(reason, ReturnAdvice(refusal)));
        }
        BlockedActionHelp.Show(source, Loc.Get("blocked.order"),
            Loc.Format("blocked.return.subject", Loc.Get("Return home"), _returnDivisionCount),
            Loc.Get("blocked.return.price"), issues);
    }

    private (bool Allowed, string Reason) ReadReturnOptions(List<Army> divisions, bool mine)
    {
        _returnRefusals.Clear();
        _returnDivisionCount = divisions.Count;
        if (_campaign is null || divisions.Count == 0) return (false, Tr("army.return_home.tip"));
        if (!mine)
        {
            var key = ObserverUiRules.IsObserving(_campaign, _observerMode)
                ? "obs.ui.action.readonly" : "This formation does not answer to you.";
            _returnRefusals[key] = divisions.Count;
            return (false, Tr(key));
        }

        bool allowed = false, march = false;
        int restDays = 0;
        foreach (var army in divisions)
        {
            var option = ArmyHomecoming.AssessReturn(_campaign, army);
            if (!option.CanReturn)
            {
                if (option.Refusal.Length > 0)
                    _returnRefusals[option.Refusal] = _returnRefusals.GetValueOrDefault(option.Refusal) + 1;
                continue;
            }
            allowed = true;
            if (option.UsesLandMarch) march = true;
            else restDays = Math.Max(restDays, option.RestDays);
        }
        if (restDays > 0) return (true, Loc.Format("army.return_home.repatriate_tip", restDays));
        if (march) return (true, Tr("army.return_home.march_tip"));
        if (allowed) return (true, Tr("army.return_home.tip"));
        return (false, Tr(_returnRefusals.Keys.FirstOrDefault() ?? "army.return_home.tip"));
    }

    private void RefreshReturnHome(List<Army> divisions, bool mine)
    {
        // Both places show the exact same preview. The help action only reads its refusal keys.
        var (allowed, reason) = ReadReturnOptions(divisions, mine);
        var tip = Ui.Tip(reason);
        void Paint(Button action, Button help)
        {
            if (action is null) return;
            action.Disabled = !allowed;
            action.TooltipText = tip;
            if (help is null) return;
            help.Visible = !allowed && _returnRefusals.Count > 0;
            if (help.Visible && help.Text != Loc.Get("blocked.why"))
                BlockedActionHelp.LabelButton(help, Tr("Return home"));
        }
        Paint(_returnHomeButton, _returnWhy);
        Paint(_stripReturnHome, _stripReturnWhy);
    }

    private void RefreshRoster(List<Army> divisions, bool mine)
    {
        if (_withdrawSelectedButton is not null)
            _withdrawSelectedButton.Disabled = !mine || !divisions.Any(army => army.InBattle);
        RefreshReturnHome(divisions, mine);
        var look = (RosterTheme.Revision, Loc.Language, Ui.TooltipMeasure, Ui.Text(Ui.TypeStep(10)),
            Ui.Text(Ui.TypeStep(12)), Ui.Text((int)Ui.Metric("ui.font.button", 12)));
        if (_rosterHost != _armyRoster || _rosterLook != look)
        {
            _rosterHost = _armyRoster;
            _rosterLook = look;
            _rosterViews.Clear();
            _rosterPitch = 0;
        }
        if (!SameRosterInput(divisions))
        {
            _rosterInput = divisions.Select(a => (a, a.Name)).ToArray();
            var ordered = divisions.OrderBy(a => a.Name, ArmyRosterNames.Instance).ToArray();
            if (!_rosterOrder.SequenceEqual(ordered)) _rosterScroll.ScrollVertical = 0;
            _rosterOrder = ordered;
        }
        DrawRosterRange(divisions.Count == 0 ? -1 : divisions[0].Id);
    }

    private bool SameRosterInput(List<Army> divisions)
    {
        if (_rosterInput.Length != divisions.Count) return false;
        for (int i = 0; i < _rosterInput.Length; i++)
            if (!ReferenceEquals(divisions[i], _rosterInput[i].Unit) || divisions[i].Name != _rosterInput[i].Name)
                return false;
        return true;
    }

    // Translate only the bootstrap/recruitment convention "12. TAG Division".
    // Custom, historical and modded names pass through unchanged.
    private string RosterDisplayName(Army army)
    {
        const string suffix = " Division";
        var name = army.Name ?? "";
        if (!name.EndsWith(suffix, StringComparison.Ordinal)) return name;
        int digits = name.IndexOf(". ", StringComparison.Ordinal);
        if (digits is < 1 or > 9) return name;
        for (int i = 0; i < digits; i++) if (!char.IsAsciiDigit(name[i])) return name;
        var tag = _campaign.NationById(army.NationId)?.Tag;
        if (tag is null || digits + 2 + tag.Length + suffix.Length != name.Length ||
            !name.AsSpan(digits + 2, tag.Length).SequenceEqual(tag.AsSpan())) return name;
        return Loc.Format("army.workspace.division", name[..digits], tag);
    }

    private void DrawRosterRange(int leadArmyId)
    {
        (_rosterStart, _rosterEnd) = RosterRange(_rosterOrder.Length);
        var shown = _rosterOrder.AsSpan(_rosterStart, _rosterEnd - _rosterStart);
        var retain = new HashSet<Node>();
        foreach (var army in shown)
            if (_rosterViews.TryGetValue(army, out var kept)) retain.Add(kept.Line);
        foreach (var child in _armyRoster.GetChildren())
        {
            if (retain.Contains(child)) continue;
            _armyRoster.RemoveChild(child);
            child.QueueFree();
        }
        foreach (var (army, old) in _rosterViews)
            if (!retain.Contains(old.Line)) _rosterViews.Remove(army);
        _armyRosterRows.Clear();

        int pitch = ArmyRowHeight + RosterGap;
        var index = 0;
        foreach (var army in shown)
        {
            var view = BindRosterRow(army, army.Id == leadArmyId && _rosterOrder.Length > 1, _rosterStart + index);
            if (view.Line.GetIndex() != index) _armyRoster.MoveChild(view.Line, index);
            index++;
            pitch = Math.Max(pitch, Mathf.CeilToInt(view.Line.GetCombinedMinimumSize().Y) + RosterGap);
            _armyRosterRows[army.Id] = view.Pick;
        }

        if (_rosterOrder.Length > CompactRosterLimit)
        {
            // Keep the pitch stable across a tall status label and short rows.
            pitch = Math.Max(_rosterPitch, pitch);
            foreach (var view in _rosterViews.Values)
                if (view.Line.CustomMinimumSize.Y != pitch - RosterGap)
                    view.Line.CustomMinimumSize = new Vector2(0, pitch - RosterGap);
        }
        _rosterPitch = pitch;
        _rosterMargin.AddThemeConstantOverride("margin_top", _rosterStart * pitch);
        _rosterMargin.AddThemeConstantOverride("margin_bottom", (_rosterOrder.Length - _rosterEnd) * pitch);
        UpdateRosterPages();
    }

    private RosterView BindRosterRow(Army army, bool isLead, int position)
    {
        var activity = ArmyInteraction.CanSelect(_campaign, army) && !ObserverUiRules.IsObserving(_campaign, _observerMode)
            ? ArmyAssaultPresentation.Current(army) : (Activity?)null;
        var status = ReadRosterStatus(army, activity);
        if (!_rosterViews.TryGetValue(army, out var view) || view.Id != army.Id || view.Status != status)
        {
            if (view is not null)
            {
                _armyRoster.RemoveChild(view.Line);
                view.Line.QueueFree();
            }
            _rosterViews[army] = view = CreateRosterRow(army, status);
            _armyRoster.AddChild(view.Line);
        }
        // Keep the actual button under a finger as the lead or the scroll
        // window changes. All values and tooltips still update on pause.
        view.Line.Alternate = (position & 1) != 0;
        var reasonText = RosterActivity(army, activity);
        var template = UnitTypeCatalog.Get(army.TemplateId);
        var equipment = EquipmentLogistics.Description(_campaign, army);
        var reason = Simulation.StaffReasons.Explain(_campaign, army);
        var displayName = RosterDisplayName(army);
        if (army.TemplateId == MilitiaCore.TemplateId)
            displayName = MilitiaCore.ServiceLabel(army.RecruitedMilitia) + " · " + displayName;
        view.Pick.Text = Simulation.Loc.Format(" {0}  {1}", CounterGlyph(template.CounterSymbol), displayName);
        view.Reason.Text = reasonText;
        view.Pick.AccessibilityName = displayName + " · " + reasonText;
        PaintRosterSelection(view, army, isLead);
        view.Pick.TooltipText = Ui.Tip((isLead ? Tr("shell.ws.army.lead_tip") + "\n" : "") +
            DivisionTooltip(army, equipment, reason));
        if (view.TouchStats is not null)
        {
            view.TouchStats.AccessibilityName = view.Pick.AccessibilityName;
            view.TouchStats.TooltipText = view.Pick.TooltipText;
        }
        view.Reason.TooltipText = Ui.Tip(reasonText + "\n" + reason);
        UpdateRosterMeter(view.Organisation, army.Organisation,
            army.Organisation < 0.35f ? "state.negative" : army.InBattle ? "state.warning" : "state.info",
            Simulation.Loc.Format("Organisation {0:P0} — how much fight is left in it", army.Organisation));
        UpdateRosterMeter(view.Strength, army.Strength,
            army.Strength < 0.55f ? "state.warning" : "state.positive",
            Simulation.Loc.Format("Fighting strength {0:P0} — {1:N0} of {2:N0} men", army.Strength, army.Personnel, army.MaxPersonnel));
        UpdateRosterMeter(view.Equipment, army.Equipment, "combat.equipment",
            Simulation.Loc.Format("Equipment: {0:P0}", army.Equipment) + "\n" + equipment, tooltipMeasure: 72);
        return view;
    }

    private RosterView CreateRosterRow(Army army, RosterStatus status)
    {
        var line = new RosterBand { SizeFlagsHorizontal = SizeFlags.ExpandFill, ClipContents = true };
        line.AddThemeConstantOverride("separation", ColumnGap);
        var pick = new Button
        {
            Name = "ArmyRosterPick_" + army.Id,
            CustomMinimumSize = new Vector2(64, ArmyRowHeight),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            Alignment = HorizontalAlignment.Left, ClipText = true,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
        };
        pick.AddThemeColorOverride("font_hover_color", Ui.Colour("shell.highlight"));
        pick.AddThemeFontSizeOverride("font_size", Ui.Text(ArmyTouch ? 14 : 13));
        pick.Pressed += () => OnRosterRowPressed(army);
        line.AddChild(pick);
        line.Watch(pick);
        var organisation = RosterMeter(OrgWidth);
        var strength = RosterMeter(StrengthWidth);
        var equipment = RosterMeter(EquipmentWidth);
        equipment.Name = "EquipmentBar_" + army.Id;
        line.AddChild(organisation);
        line.AddChild(strength);
        line.AddChild(equipment);
        var reason = Fixed(Title("", 12, Ui.Colour("shell.paper_muted")), ReasonWidth);
        reason.Name = "StaffReason_" + army.Id;
        reason.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        reason.CustomMinimumSize = new Vector2(ReasonWidth, 16);
        reason.SizeFlagsHorizontal = SizeFlags.ShrinkEnd;
        line.AddChild(reason);
        line.AddChild(StatusPip(army, status));
        var stats = ArmyTouch ? ExtendRosterTouch(pick, army, organisation, strength, equipment, reason) : null;
        if (stats is not null) line.Watch(stats);
        return new RosterView(line, pick, stats, organisation, strength, equipment, reason, army.Id, status);
    }

    private sealed partial class RosterBand : HBoxContainer
    {
        internal bool Alternate;
        private StyleBox _normal, _hover;
        private bool _pointed;
        private static readonly StyleBoxEmpty Transparent = new()
        {
            ContentMarginLeft = 5, ContentMarginRight = 4, ContentMarginTop = 2, ContentMarginBottom = 2
        };

        internal void Watch(Button button)
        {
            button.AddThemeStyleboxOverride("normal", Transparent);
            button.AddThemeStyleboxOverride("pressed", Transparent);
            button.AddThemeStyleboxOverride("hover", Transparent);
            button.MouseEntered += () => Highlight(true);
            button.MouseExited += () => Highlight(false);
        }

        internal void Paint(bool selected)
        {
            var style = AtlasSurfaceSkin.LedgerRow(selected, Alternate);
            if (_normal == style) return;
            _normal = style;
            _hover = AtlasSurfaceSkin.LedgerRow(selected, Alternate, 1);
            QueueRedraw();
        }

        private void Highlight(bool value)
        {
            if (_pointed == value) return;
            _pointed = value;
            QueueRedraw();
        }

        public override void _Draw()
        {
            if (_normal is not null)
                DrawStyleBox(_pointed ? _hover : _normal, new Rect2(Vector2.Zero, Size));
        }
    }

    private string RosterActivity(Army army, Activity? activity)
    {
        // The order and its staff justification remain in the division tip.
        // A formation on a ship or firing in support is not occupying ground.
        switch (activity)
        {
            case Activity.Fighting: return Tr("In battle");
            case Activity.Embarked: return Tr("At sea");
            case Activity.Supporting: return Tr("army.workspace.support");
            case Activity.Marching: return Tr("army.workspace.march");
            case null: return StaffReasons.Label(_campaign, army);
        }
        if (army.LastMoveResult == ArmyMoveResult.RouteInterrupted) return Tr("No route");
        if (!army.PlanActive && !army.DirectOrder && IsOffensive(army))
            return Tr("army.workspace.paused");
        var role = StaffReasons.Label(_campaign, army);
        if (army.OrderKind != ArmyOrder.Manual || army.DirectOrder || role != Tr("No staff role")) return role;
        if (army.ReadyDay > _campaign.ElapsedDays)
            return Loc.Format("army.workspace.regroup", army.ReadyDay - _campaign.ElapsedDays);
        return Tr(army.FrontLineId >= 0 ? "army.workspace.front" : "army.workspace.holding");
    }

    // Keep meters as direct children of the row for live telemetry and desktop
    // tooltips. A real Button lets the touch scroller cancel a press on drag.
    // The target ends before the separate jump-to-battle shortcut.
    private Button ExtendRosterTouch(Button row, Army army, params Control[] readings)
    {
        foreach (var reading in readings) reading.MouseFilter = MouseFilterEnum.Ignore;
        var stats = new Button { Name = "ArmyRosterStats_" + army.Id, Flat = true, FocusMode = FocusModeEnum.None };
        stats.Pressed += () => { if (!row.Disabled) OnRosterRowPressed(army); };
        row.AddChild(stats);
        stats.SetAnchorsAndOffsetsPreset(LayoutPreset.RightWide);
        stats.OffsetLeft = 0;
        stats.OffsetRight = OrgWidth + StrengthWidth + EquipmentWidth + ReasonWidth + ColumnGap * 4;
        return stats;
    }

    private static ProgressBar RosterMeter(int width)
    {
        var meter = new ProgressBar
        {
            MinValue = 0, MaxValue = 1, Step = 0, ShowPercentage = false,
            CustomMinimumSize = new Vector2(width, Mathf.Clamp(Simulation.InterfaceSkin.Metric("combat.panel_bar_height", 12), 10, 20)),
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
            SizeFlagsHorizontal = SizeFlags.ShrinkCenter,
            MouseFilter = MouseFilterEnum.Stop
        };
        meter.AddThemeStyleboxOverride("background", InstrumentMaterials.Meter("surface.inset", inset: true));
        return meter;
    }

    private static void UpdateRosterMeter(ProgressBar meter, float value, string fillToken, string tooltip, int tooltipMeasure = 0)
    {
        meter.Value = Mathf.Clamp(value, 0f, 1f);
        meter.TooltipText = tooltipMeasure > 0 ? Ui.Tip(tooltip, Mathf.Min(Ui.TooltipMeasure, tooltipMeasure)) : Ui.Tip(tooltip);
        var fill = InstrumentMaterials.Meter(fillToken);
        if (!meter.HasThemeStyleboxOverride("fill") || meter.GetThemeStylebox("fill") != fill) meter.AddThemeStyleboxOverride("fill", fill);
    }

    private RosterStatus ReadRosterStatus(Army army, Activity? activity)
    {
        var stores = Simulation.StrandedGarrisons.StoresBadge(_campaign, army);
        var (glyph, token, help) =
            army.CutOff ? (stores.Text.Length > 0 ? "⊘ " + stores.Text : "⊘",
                stores.Severity == Simulation.StrandedGarrisons.BadgeNegative ? "state.negative" : "state.warning",
                LogisticsSystem.DescribeSupply(_campaign, army)) :
            army.InBattle ? ("⚔", "state.warning", Tr("In battle") + "\n" + Tr("shell.ws.battle.jump_battle_tip")) :
            activity == Activity.Embarked ? ("≈", "state.info", ArmyAssaultPresentation.Description(_campaign, army)) :
            activity == Activity.Supporting ? ("↗", "state.info", ArmyAssaultPresentation.Description(_campaign, army)) :
            army.LastMoveResult == ArmyMoveResult.RouteInterrupted ? ("!", "state.warning", "Route interrupted by changed territorial control. Issue a new destination.") :
            army.LivingOffLand ? ("≈", "state.info", LogisticsSystem.DescribeSupply(_campaign, army)) :
            army.SupplyCongestion < 0.999f ? ("△", "state.warning", LogisticsSystem.DescribeSupply(_campaign, army)) :
            army.SupplyLevel < 0.45f ? ("△", "state.warning", "Short of supply") :
            army.Organisation < 0.35f ? ("↓", "state.critical", "Organisation is spent") :
            LandCrossings.WaitingAt(_campaign, army) is { } shutFerry ? ("!", "state.warning", LandCrossings.WaitingSentence(shutFerry)) :
            army.IsMoving ? ("→", "state.info", "On the march") :
            IsOffensive(army) && army.PlanActive ? ("▶", "state.positive", "Plan executing") :
            IsOffensive(army) ? ("◷", "text.muted", "Plan preparing") :
            ("▪", "text.faint", Tr("army.workspace.holding"));

        return new RosterStatus(glyph, token, help, army.InBattle ? army.BattleId : -1,
            army.CutOff && stores.Text.Length > 0 ? 28 : 16);
    }

    private Control StatusPip(Army army, RosterStatus status)
    {
        var (glyph, token, help, battleId, width) = status;
        if (battleId >= 0)
        {
            var btn = new Button
            {
                Name = "SupplyStatus_" + army.Id,
                Text = glyph,
                Flat = true,
                CustomMinimumSize = new Vector2(ArmyTouch ? 44 : 24, ArmyRowHeight),
                FocusMode = FocusModeEnum.All,
                AccessibilityName = help,
                MouseDefaultCursorShape = CursorShape.PointingHand,
                TooltipText = Ui.Tip(help, Mathf.Min(Ui.TooltipMeasure, 72))
            };
            btn.AddThemeColorOverride("font_color", Ui.Colour(token));
            btn.AddThemeFontSizeOverride("font_size", Ui.Text(12));
            btn.Pressed += () =>
            {
                var b = _campaign?.Battles.FirstOrDefault(x => x.Id == battleId);
                if (b is not null) ShowBattleDetails(b);
            };
            return btn;
        }

        var pip = Title(glyph, 12, Ui.Colour(token));
        pip.AddThemeFontOverride("font", PresentationFonts.Tabular());
        pip.Name = "SupplyStatus_" + army.Id;
        pip.CustomMinimumSize = new Vector2(Math.Max(width, ArmyTouch ? 44 : 24), 0);
        pip.HorizontalAlignment = HorizontalAlignment.Center;
        pip.TooltipText = Ui.Tip(help, Mathf.Min(Ui.TooltipMeasure, 72));
        pip.MouseFilter = MouseFilterEnum.Stop;
        return pip;
    }

    private string DivisionTooltip(Army army, string equipment = null, string staffReason = null)
    {
        var template = UnitTypeCatalog.Get(army.TemplateId);
        var state = _campaign.StateByMapIndex(army.StateMapIndex);
        var text =
            army.Name + "\n" + MilitiaCore.ServiceName(template, army.RecruitedMilitia) +
            (army.TemplateId == MilitiaCore.TemplateId ? "\n" + MilitiaCore.ServiceTerms(army.RecruitedMilitia) : "") + "\n\n" +
            Simulation.Loc.Format("Organisation: {0:P0}", army.Organisation) + "\n" +
            Simulation.Loc.Format("Cohesion: {0:P0}", army.Cohesion) + "\n" +
            Simulation.Loc.Format("Fighting strength: {0:P0}", army.Strength) + "\n" +
            Simulation.Loc.Format("Manpower: {0:N0} of {1:N0}", army.Personnel, army.MaxPersonnel) + "\n" +
            Simulation.Loc.Format("Equipment: {0:P0} · experience: {1:P0}", army.Equipment, army.Experience) + "\n" +
            (equipment ?? EquipmentLogistics.Description(_campaign, army)) + "\n" +
            Simulation.Loc.Format("Supply: {0:P0}", army.SupplyLevel) + "\n" +
            LogisticsSystem.DescribeSupply(_campaign, army) + "\n" +
            Simulation.Loc.Format("Entrenchment: {0:P0}", army.Entrenchment) + "\n";
        if (IsOffensive(army))
            text += Simulation.Loc.Format("Plan preparation: {0:P0} (up to +{1:P0} attack)", army.Planning, _campaign.Defines.MaxPlanningAttackBonus) + "\n";
        if (IsOffensive(army) && !army.InBattle)
            text += ArmyAssaultPresentation.Description(_campaign, army) + "\n";
        text += "\n" + Simulation.Loc.Format("{0} · province #{1:N0}",
                    state is null ? Simulation.Loc.Get("Unmapped ground") : state.DisplayName, army.ProvinceId) + "\n" +
                Simulation.Loc.Format("Order: {0} · posture: {1}", OrderName(army.OrderKind), StanceName(army.Stance)) + "\n" +
                Simulation.ArmyVocabulary.Situation(_campaign, army) + "\n" +
                (staffReason ?? Simulation.StaffReasons.Explain(_campaign, army));
        if (army.LastMoveResult == ArmyMoveResult.RouteInterrupted)
            text += "\n" + Simulation.Loc.Get("The route is cut. Choose a new destination.");
        return text;
    }

    private void RefreshAssaultReadiness(List<Army> divisions)
    {
        var offensive = divisions.Where(IsOffensive).ToArray();
        _armyAssaultReadiness.Visible = offensive.Length > 0;
        if (offensive.Length == 0) return;
        // A group summary already starts with a heading and a readiness count.
        _armyAssaultHeading.Visible = offensive.Length == 1;
        string summary = ArmyAssaultPresentation.Summary(_campaign, offensive);
        _armyAssaultReadinessText.Text = ArmyTouch ? summary.Replace("\n", "  ·  ") : summary;
        _armyAssaultReadinessText.TooltipText = Ui.Tip(
            summary + "\n\n" + Simulation.Loc.Get(
                "These are minimum conditions for an automatic assault, not an estimate of victory. Orders, access, enemy strength and battle frontage still matter."));
    }

    private string OneLineSummary(Army army)
    {
        var state = _campaign.StateByMapIndex(army.StateMapIndex);
        return Simulation.Loc.Format("{0} · {1} · {2:N0} men",
            MilitiaCore.ServiceName(UnitTypeCatalog.Get(army.TemplateId), army.RecruitedMilitia),
            state is null ? Simulation.Loc.Get("unmapped") : state.DisplayName,
            army.Personnel.ToString("N0", Loc.InterfaceCulture));
    }

    private static string Shorten(string text, int limit) =>
        string.IsNullOrEmpty(text) || text.Length <= limit ? text ?? "" : text[..(limit - 1)] + "…";

    // A draft only marks existing rows. The live map selection stays intact until Apply.
    private HBoxContainer _armyRosterChooser;
    private Button _armyChoose, _armyChooseApply, _armyChooseCancel, _armyChooseTypes;
    private Label _armyChooseCount;
    private Army[] _rosterChoiceSource;
    private string _rosterChoiceLanguage;
    private readonly HashSet<Army> _rosterChoice = new(ReferenceEqualityComparer.Instance);

    private bool RosterChoiceCurrent() => _rosterChoiceSource is not null &&
        _rosterChoiceLanguage == Loc.Language && _selectedArmies.SequenceEqual(_rosterChoiceSource);

    private void PaintRosterSelection(RosterView view, Army army, bool lead = false)
    {
        var row = view.Pick;
        var selected = _rosterChoiceSource is null ? lead : _rosterChoice.Contains(army);
        view.Line.Paint(selected);
        row.AddThemeColorOverride("font_color", Ui.Colour(selected ? "shell.brass_hi" : "shell.paper"));
        if (_rosterChoiceSource is null)
        {
            if (row.Icon != null) row.Icon = null;
            return;
        }
        row.Icon = row.GetThemeIcon(selected ? "checked" : "unchecked", "CheckBox");
    }

    private void UpdateRosterChoice(bool available, int total)
    {
        var active = _rosterChoiceSource is not null;
        _armyRosterChooser.Visible = available && (active || total > 1);
        _armyRosterHint.Visible = !active && !ArmyPointOrderUsesTouch && available;
        _armyChoose.Visible = !active && total > 1;
        _armyChooseApply.Visible = _armyChooseCancel.Visible = active;
        _armyChooseCount.Visible = active && _choosingTypes;
        _armyChooseTypes.Text = !active ? Tr("army.workspace.types") : _choosingTypes ? Tr("army.workspace.to_roster")
            : Loc.Format("army.workspace.type_count", _rosterChoice.Count, total);
        _armyChooseTypes.AccessibilityName = _armyChooseTypes.Text;
        FitRosterCaption(_armyChooseTypes);
        if (_choosingTypes) _rosterPrevious.Visible = _rosterNext.Visible = false;
        if (!active) return;
        FitRosterCaption(_armyChooseApply);
        FitRosterCaption(_armyChooseCancel);
        _armyChooseCount.Text = Loc.Format("army.workspace.marked", _rosterChoice.Count, total);
        _armyChooseApply.Disabled = _rosterChoice.Count == 0;
    }

    private void ResetRosterChoice()
    {
        if (_rosterChoiceSource is not null && !OrdersVisible) RestoreOrderChrome();
        _rosterChoiceSource = null;
        _choosingTypes = false;
        _rosterChoiceLanguage = null;
        _rosterChoice.Clear();
        _lastRosterClickId = -1;
        _lastRosterClickMsec = 0;
    }

    private bool StartRosterChoice()
    {
        if (_selectedArmies.Count < 2 || ObserverUiRules.IsObserving(_campaign, _observerMode)) return false;
        // A pending target must never consume the next click while choosing a subgroup.
        CancelArmyPointOrder(includeToolbar: true);
        ResetRosterChoice();
        _rosterChoiceSource = _selectedArmies.ToArray();
        _rosterChoiceLanguage = Loc.Language;
        SetArmySection(0);
        return true;
    }

    private void BeginRosterChoice() { if (StartRosterChoice()) RefreshArmyPanel(); }

    private void CancelRosterChoice()
    {
        ResetRosterChoice();
        RefreshArmyPanel();
    }

    private void ApplyRosterChoice()
    {
        if (_rosterChoice.Count == 0) return;
        var observing = ObserverUiRules.IsObserving(_campaign, _observerMode);
        PruneArmySelection(observing);
        if (observing || !RosterChoiceCurrent())
        {
            CancelRosterChoice();
            return;
        }
        var chosen = _rosterChoiceSource.Where(_rosterChoice.Contains).ToArray();
        ResetRosterChoice();
        _selectedArmies.Clear();
        _selectedArmies.AddRange(chosen);
        _selectedArmy = chosen[0];
        _globe.SelectArmies(chosen.Select(army => army.Id));
        RefreshArmyPanel();
    }

    private void OnRosterRowPressed(Army army)
    {
        var additive = Input.IsKeyPressed(Key.Ctrl);
        var when = Time.GetTicksMsec();
        NavigateWorkspace(_armyPanel, () => SelectRosterRow(army, additive, when));
    }

    private void SelectRosterRow(Army army, bool additive, ulong now)
    {
        if (_rosterChoiceSource is not null)
        {
            if (!RosterChoiceCurrent() || !ArmyInteraction.CanSelect(_campaign, army) ||
                !_campaign.Armies.Contains(army) || !_rosterViews.TryGetValue(army, out var item))
            {
                CancelRosterChoice();
                return;
            }
            if (!_rosterChoice.Add(army)) _rosterChoice.Remove(army);
            PaintRosterSelection(item, army);
            UpdateRosterChoice(true, _rosterChoiceSource.Length);
            return;
        }
        if (!ArmyInteraction.CanSelect(_campaign, army) || !_campaign.Armies.Contains(army)) return;
        var doubleClick = _lastRosterClickId == army.Id && now - _lastRosterClickMsec < 400;
        _lastRosterClickId = army.Id;
        _lastRosterClickMsec = now;

        if (doubleClick)
        {
            var template = army.TemplateId;
            _selectedArmies.Clear();
            _selectedArmies.AddRange(_campaign.Armies.Where(candidate =>
                _campaign?.Player is { } player && candidate.NationId == player.Id && candidate.TemplateId == template));
            _selectedArmy = _selectedArmies.FirstOrDefault();
            SetArmyFeedback(Simulation.Loc.Format(
                Simulation.Plural.Key("{0:N0} division of {1} selected.", _selectedArmies.Count),
                _selectedArmies.Count, Simulation.Loc.Get(UnitTypeCatalog.Get(template).Name)));
        }
        else if (additive)
        {
            if (_selectedArmies.Contains(army)) _selectedArmies.Remove(army);
            else _selectedArmies.Add(army);
            if (_selectedArmies.Count == 0) { ClearArmySelectionAndClose(); return; }
            _selectedArmy = _selectedArmies[0];
            SetArmyFeedback(Simulation.Loc.Format(
                Simulation.Plural.Key("{0:N0} division selected.", _selectedArmies.Count), _selectedArmies.Count));
        }
        else
        {
            _selectedArmies.Clear();
            _selectedArmies.Add(army);
            _selectedArmy = army;
            _globe.FocusOn(army.Latitude, army.Longitude, 6.8f);
            SetArmyFeedback(Simulation.Loc.Format("{0} has the orders.", army.Name));
        }

        _globe.SelectArmies(_selectedArmies.Select(candidate => candidate.Id));
        PrepareArmySelection();
        RefreshArmyPanel();
    }

    private string CommanderCaption(ArmyGroup group) =>
        group is null || group.Commander == Simulation.Generals.Unassigned || group.CommanderTrait.Length == 0
            ? Tr(group?.Commander ?? "No commander assigned")
            : Simulation.Loc.Format("{0} ({1}, skill {2:0}%, {3} won / {4} lost)", group.Commander,
                Tr(Simulation.Generals.Trait(group.CommanderTrait).Name), group.StaffSkill * 100f, group.Victories, group.Defeats);
}
