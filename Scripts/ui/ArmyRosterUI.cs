using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// Division roster rows, stack readiness KPIs, template composition pills, condition bars,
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

    private void RefreshArmyReadinessStrip(List<Army> divisions)
    {
        if (divisions.Count == 0 || _armyKpiValues[0] is null) return;
        var str = divisions.Average(a => a.Strength);
        var org = divisions.Average(a => a.Organisation);
        var sup = divisions.Average(a => a.SupplyLevel);
        var offensive = divisions.Any(IsOffensive);
        var prep = offensive ? divisions.Average(a => a.Planning) : divisions.Average(a => a.Entrenchment);

        var metrics = new (float Val, string Tone)[]
        {
            (str, str < 0.45f ? "state.negative" : str < 0.70f ? "state.warning" : "combat.strength"),
            (org, org < 0.35f ? "state.negative" : org < 0.60f ? "state.warning" : "combat.organisation"),
            (sup, sup < 0.45f ? "state.negative" : sup < 0.75f ? "state.warning" : "combat.supply"),
            (prep, offensive ? "state.info" : "state.positive")
        };

        for (var i = 0; i < 4; i++)
        {
            var v = Math.Clamp(metrics[i].Val, 0f, 1f);
            var caption = _armyGaugeCaptions[i];
            caption.Text = Tr(ArmyGaugeKeys[i]);
            caption.TooltipText = caption.Text;
            caption.MouseFilter = MouseFilterEnum.Pass;
            _armyKpiValues[i].Text = $"{v:P0}";
            _armyKpiValues[i].AddThemeColorOverride("font_color", Ui.Colour("text.bright").Lerp(Ui.Colour(metrics[i].Tone), 0.45f));
            _armyKpiFills[i].Color = Ui.Colour(metrics[i].Tone);
            _armyKpiFills[i].AnchorRight = Math.Max(0.02f, v);
        }
    }

    private void RefreshComposition(List<Army> divisions)
    {
        foreach (var child in _armyComposition.GetChildren()) { _armyComposition.RemoveChild(child); child.QueueFree(); }

        foreach (var group in divisions.GroupBy(army => army.TemplateId).OrderByDescending(group => group.Count()))
        {
            var template = UnitTypeCatalog.Get(group.Key);
            var pill = new PanelContainer
            {
                ClipContents = true,
                MouseFilter = MouseFilterEnum.Stop,
                TooltipText = Ui.Tip(Simulation.Loc.Format("{0} × {1}\nSoft attack {2:0.##} · hard attack {3:0.##}\nDefence {4:0.##} · breakthrough {5:0.##}\nArmour {6:0.##} · piercing {7:0.##}\nFrontage {8:0.#} of the 80 a province gives",
                    group.Count(), template.Name, template.SoftAttack, template.HardAttack, template.Defense, template.Breakthrough, template.Armour, template.Piercing, template.CombatWidth))
            };
            var sb = new StyleBoxFlat
            {
                BgColor = Ui.Colour("surface.inset"), BorderColor = Ui.Colour("surface.line"),
                ContentMarginLeft = 6, ContentMarginRight = 6, ContentMarginTop = 2, ContentMarginBottom = 2
            };
            sb.SetBorderWidthAll(1);
            sb.SetCornerRadiusAll(3);
            pill.AddThemeStyleboxOverride("panel", sb);

            var entry = Title($"{CounterGlyph(template.CounterSymbol)} {group.Count()}", 12, Ui.Colour("text.body_soft"));
            entry.AddThemeFontOverride("font", PresentationFonts.Tabular());
            entry.MouseFilter = MouseFilterEnum.Ignore;
            entry.AutowrapMode = TextServer.AutowrapMode.Off;
            pill.AddChild(entry);
            _armyComposition.AddChild(pill);
        }
    }

    // Keep at most the visible roster (120 rows). A button never changes the
    // division it invokes, even across a reorder, a campaign reload or an ID reuse.
    private sealed record RosterView(HBoxContainer Line, Button Pick, ProgressBar Organisation,
        ProgressBar Strength, ProgressBar Equipment, Label Reason, int Id, bool Lead,
        string ReasonText, RosterStatus Status);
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
    private int _rosterStart, _rosterEnd, _rosterPitch;
    private bool _rosterScrollQueued;
    private const int RosterOverscan = 4;
    private const int CompactRosterLimit = 18;

    private (int Start, int End) RosterRange(int count)
    {
        if (count <= CompactRosterLimit) return (0, count);
        int pitch = _rosterPitch > 0 ? _rosterPitch : (ArmyPointOrderUsesTouch ? 45 : 33);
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

    private void ExplainReturnHome(Button source)
    {
        var issues = new List<BlockedActionHelp.Issue>();
        foreach (var (refusal, count) in _returnRefusals)
        {
            string hint = refusal switch
            {
                ArmyHomecoming.RefusalAlreadyHome => Loc.Format("blocked.return.march", Loc.Get("army.strip.move")),
                ArmyHomecoming.RefusalInBattle => Loc.Format("blocked.return.battle", Loc.Get("Leave battle")),
                ArmyHomecoming.RefusalAtSea => Loc.Get("blocked.return.sea"),
                ArmyHomecoming.RefusalVolunteers => Loc.Get("blocked.return.volunteer"),
                ArmyHomecoming.RefusalNoHomeland => Loc.Get("blocked.return.control"),
                ArmyHomecoming.RefusalEncircled => Loc.Get("blocked.return.relieve"),
                _ => Loc.Get("blocked.return.own")
            };
            string reason = Loc.Get(refusal);
            if (_returnDivisionCount > 1) reason = Loc.Format("blocked.return.group", count, reason);
            issues.Add(new(reason, hint));
        }
        BlockedActionHelp.Show(source, Loc.Get("blocked.order"),
            Loc.Format("blocked.return.subject", Loc.Get("Return home"), _returnDivisionCount),
            Loc.Get("blocked.return.price"), issues);
    }

    private void RefreshReturnHome(List<Army> divisions, bool mine)
    {
        // Keep only the refusal keys from the existing preview. Inspection needs no army or world reads.
        _returnRefusals.Clear();
        _returnDivisionCount = divisions.Count;
        if (_returnHomeButton is not null || _stripReturnHome is not null)
        {
            var canReturn = false;
            var anyMarch = false;
            var maxRest = 0;
            string refusal = "";
            if (mine && _campaign is not null)
            {
                foreach (var army in divisions)
                {
                    var assess = Simulation.ArmyHomecoming.AssessReturn(_campaign, army);
                    if (assess.CanReturn)
                    {
                        canReturn = true;
                        if (assess.UsesLandMarch) anyMarch = true;
                        else if (assess.RestDays > maxRest) maxRest = assess.RestDays;
                    }
                    else if (assess.Refusal.Length > 0)
                    {
                        if (refusal.Length == 0) refusal = assess.Refusal;
                        _returnRefusals[assess.Refusal] = _returnRefusals.GetValueOrDefault(assess.Refusal) + 1;
                    }
                }
            }
            else if (_campaign is not null && divisions.Count > 0)
            {
                refusal = ObserverUiRules.IsObserving(_campaign, _observerMode)
                    ? "obs.ui.action.readonly" : "This formation does not answer to you.";
                _returnRefusals[refusal] = divisions.Count;
            }
            var tip = Ui.Tip(canReturn
                ? (maxRest > 0
                    ? Simulation.Loc.Format("army.return_home.repatriate_tip", maxRest)
                    : (anyMarch ? Tr("army.return_home.march_tip") : Tr("army.return_home.tip")))
                : (refusal.Length > 0 ? Tr(refusal) : Tr("army.return_home.tip")));
            if (_returnHomeButton is not null)
            {
                _returnHomeButton.Disabled = !canReturn;
                _returnHomeButton.TooltipText = tip;
            }
            if (_stripReturnHome is not null)
            {
                _stripReturnHome.Disabled = !canReturn;
                _stripReturnHome.TooltipText = tip;
            }
            void RefreshWhy(Button why)
            {
                if (why is null) return;
                why.Visible = !canReturn && _returnRefusals.Count > 0;
                if (why.Visible && why.Text != Loc.Get("blocked.why"))
                    BlockedActionHelp.LabelButton(why, Tr("Return home"));
            }
            RefreshWhy(_returnWhy);
            RefreshWhy(_stripReturnWhy);
        }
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
        var ordered = divisions.OrderBy(army => army.Name, StringComparer.Ordinal).ToArray();
        if (!_rosterOrder.SequenceEqual(ordered))
            _rosterScroll.ScrollVertical = 0;
        _rosterOrder = ordered;
        DrawRosterRange(divisions.Count == 0 ? -1 : divisions[0].Id);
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

        // Column-aligned micro-header matching exact right-hand bar/status widths
        var colHead = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, ClipContents = true };
        colHead.AddThemeConstantOverride("separation", 4);
        var divHdr = Title(Tr("shell.ws.army.col_div"), 10, Ui.Colour("text.accent"));
        divHdr.SizeFlagsHorizontal = SizeFlags.ExpandFill; divHdr.AutowrapMode = TextServer.AutowrapMode.Off;
        colHead.AddChild(divHdr);
        foreach (var (key, w) in new[] { ("shell.ws.army.col_org", 32), ("shell.ws.army.col_str", 26), ("shell.ws.army.col_eqp", 30), ("shell.ws.army.col_state", 98) })
        {
            var h = Title(Tr(key), 10, Ui.Colour("text.accent"));
            h.CustomMinimumSize = new Vector2(w, 0);
            h.HorizontalAlignment = HorizontalAlignment.Center;
            h.AutowrapMode = TextServer.AutowrapMode.Off;
            colHead.AddChild(h);
        }
        _armyRoster.AddChild(colHead);
        _armyRoster.MoveChild(colHead, 0);

        // Ordinary rows use one pair of brushes for this refresh, including after a skin change.
        var normal = new StyleBoxEmpty { ContentMarginLeft = 2, ContentMarginRight = 4, ContentMarginTop = 2, ContentMarginBottom = 2 };
        static StyleBoxFlat Hover(int left)
        {
            var hover = new StyleBoxFlat
            {
                BgColor = Ui.Colour("button.fill_hover", 0.55f),
                ContentMarginLeft = left, ContentMarginRight = 4, ContentMarginTop = 2, ContentMarginBottom = 2
            };
            hover.SetCornerRadiusAll(2);
            return hover;
        }
        var hover = Hover(2);
        int pitch = ArmyPointOrderUsesTouch ? 45 : 33;
        var index = 1;
        foreach (var army in shown)
        {
            var template = UnitTypeCatalog.Get(army.TemplateId);
            var isLead = army.Id == leadArmyId && _rosterOrder.Length > 1;
            var equipment = EquipmentLogistics.Description(_campaign, army);
            var reason = Simulation.StaffReasons.Explain(_campaign, army);
            var reasonText = Simulation.StaffReasons.Label(_campaign, army);
            var status = ReadRosterStatus(army);

            // Recreate a changed status (including its battle target), label metadata
            // or lead style. Every meter, text and tip is refreshed even when paused.
            _rosterViews.TryGetValue(army, out var view);
            var fresh = view is null || view.Id != army.Id || view.Lead != isLead ||
                        view.ReasonText != reasonText || view.Status != status;
            if (fresh)
            {
                if (view is not null)
                {
                    _armyRoster.RemoveChild(view.Line);
                    view.Line.QueueFree();
                }
                var line = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, ClipContents = true };
                line.AddThemeConstantOverride("separation", 4);

                StyleBox rowNormal = isLead
                    ? new StyleBoxFlat
                    {
                        BgColor = Ui.Colour("button.primary_fill", 0.95f),
                        BorderColor = Ui.Colour("button.primary_border"),
                        BorderWidthLeft = 3,
                        ContentMarginLeft = 4, ContentMarginRight = 4, ContentMarginTop = 2, ContentMarginBottom = 2
                    }
                    : normal;
                var rowHover = isLead ? Hover(4) : hover;

                var row = new Button
                {
                    CustomMinimumSize = new Vector2(64, Platform.PlatformProfile.Current?.IsTouchPrimary == true ? 42 : 30),
                    SizeFlagsHorizontal = SizeFlags.ExpandFill,
                    SizeFlagsStretchRatio = 1f,
                    Alignment = HorizontalAlignment.Left,
                    ClipText = true,
                    TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
                    Flat = !isLead
                };
                row.AddThemeStyleboxOverride("normal", rowNormal);
                row.AddThemeStyleboxOverride("pressed", rowNormal);
                row.AddThemeStyleboxOverride("focus", rowNormal);
                row.AddThemeStyleboxOverride("hover", rowHover);
                row.AddThemeColorOverride("font_color", Ui.Colour(isLead ? "text.accent" : "text.body"));
                row.AddThemeColorOverride("font_hover_color", Ui.Colour("button.text_hover"));
                row.AddThemeFontSizeOverride("font_size", Ui.Text((int)Ui.Metric("ui.font.button", 12)));
                var captured = army;
                row.Pressed += () => OnRosterRowPressed(captured);
                line.AddChild(row);
                var organisation = RosterMeter(32);
                var strength = RosterMeter(26);
                var equipmentBar = RosterMeter(30);
                equipmentBar.Name = "EquipmentBar_" + army.Id;
                line.AddChild(organisation);
                line.AddChild(strength);
                line.AddChild(equipmentBar);
                var reasonMark = Fixed(Title(reasonText, 10, Ui.Colour("text.caption")), 80);
                reasonMark.Name = "StaffReason_" + army.Id;
                reasonMark.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
                reasonMark.CustomMinimumSize = new Vector2(80, 16);
                reasonMark.SizeFlagsHorizontal = SizeFlags.ShrinkEnd;
                line.AddChild(reasonMark);
                line.AddChild(StatusPip(army, status));
                _rosterViews[army] = view = new RosterView(line, row, organisation, strength, equipmentBar,
                    reasonMark, army.Id, isLead, reasonText, status);
            }
            view.Pick.Text = Simulation.Loc.Format(" {0}  {1}", CounterGlyph(template.CounterSymbol), army.Name);
            ShowRosterCheck(view.Pick, army);
            view.Pick.TooltipText = Ui.Tip((isLead ? Tr("shell.ws.army.lead_tip") + "\n" : "") +
                DivisionTooltip(army, equipment, reason));
            view.Reason.TooltipText = Ui.Tip(reason);
            UpdateRosterMeter(view.Organisation, army.Organisation,
                army.Organisation < 0.35f ? "state.negative" : army.InBattle ? "state.warning" : "state.info",
                Simulation.Loc.Format("Organisation {0:P0} — how much fight is left in it", army.Organisation));
            UpdateRosterMeter(view.Strength, army.Strength,
                army.Strength < 0.55f ? "state.warning" : "state.positive",
                Simulation.Loc.Format("Fighting strength {0:P0} — {1:N0} of {2:N0} men", army.Strength, army.Personnel, army.MaxPersonnel));
            UpdateRosterMeter(view.Equipment, army.Equipment, "combat.equipment",
                Simulation.Loc.Format("Equipment: {0:P0}", army.Equipment) + "\n" + equipment, tooltipMeasure: 72);
            if (fresh) _armyRoster.AddChild(view.Line);
            if (view.Line.GetIndex() != index) _armyRoster.MoveChild(view.Line, index);
            index++;
            pitch = Math.Max(pitch, Mathf.CeilToInt(view.Line.GetCombinedMinimumSize().Y) + 3);
            _armyRosterRows[army.Id] = view.Pick;
        }

        if (_rosterOrder.Length > CompactRosterLimit)
        {
            // Keep the pitch stable across a tall status label and short rows.
            pitch = Math.Max(_rosterPitch, pitch);
            foreach (var view in _rosterViews.Values)
                if (view.Line.CustomMinimumSize.Y != pitch - 3)
                    view.Line.CustomMinimumSize = new Vector2(0, pitch - 3);
        }
        _rosterPitch = pitch;
        _rosterMargin.AddThemeConstantOverride("margin_top", _rosterStart * pitch);
        _rosterMargin.AddThemeConstantOverride("margin_bottom", (_rosterOrder.Length - _rosterEnd) * pitch);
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

    private RosterStatus ReadRosterStatus(Army army)
    {
        var stores = Simulation.StrandedGarrisons.StoresBadge(_campaign, army);
        var (glyph, token, help) =
            army.CutOff ? (stores.Text.Length > 0 ? "⊘ " + stores.Text : "⊘",
                stores.Severity == Simulation.StrandedGarrisons.BadgeNegative ? "state.negative" : "state.warning",
                LogisticsSystem.DescribeSupply(_campaign, army)) :
            army.InBattle ? ("⚔", "state.warning", Tr("In battle") + "\n" + Tr("shell.ws.battle.jump_battle_tip")) :
            army.LastMoveResult == ArmyMoveResult.RouteInterrupted ? ("!", "state.warning", "Route interrupted by changed territorial control. Issue a new destination.") :
            army.LivingOffLand ? ("≈", "state.info", LogisticsSystem.DescribeSupply(_campaign, army)) :
            army.SupplyCongestion < 0.999f ? ("△", "state.warning", LogisticsSystem.DescribeSupply(_campaign, army)) :
            army.SupplyLevel < 0.45f ? ("△", "state.warning", "Short of supply") :
            army.Organisation < 0.35f ? ("↓", "state.critical", "Organisation is spent") :
            LandCrossings.WaitingAt(_campaign, army) is { } shutFerry ? ("!", "state.warning", LandCrossings.WaitingSentence(shutFerry)) :
            army.IsMoving ? ("→", "state.info", "On the march") :
            IsOffensive(army) && army.PlanActive ? ("▶", "state.positive", "Plan executing") :
            IsOffensive(army) ? ("◷", "text.muted", "Plan preparing") :
            ("▪", "text.faint", "Holding");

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
                CustomMinimumSize = new Vector2(20, 20),
                FocusMode = FocusModeEnum.None,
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
        pip.CustomMinimumSize = new Vector2(width, 0);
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
            army.Name + "\n" + Simulation.Loc.Get(template.Name) + "\n\n" +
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
        _armyAssaultReadinessText.Text = ArmyAssaultPresentation.Summary(_campaign, offensive);
        _armyAssaultReadinessText.TooltipText = Ui.Tip(
            _armyAssaultReadinessText.Text + "\n\n" + Simulation.Loc.Get(
                "These are minimum conditions for an automatic assault, not an estimate of victory. Orders, access, enemy strength and battle frontage still matter."));
    }

    private string OneLineSummary(Army army)
    {
        var state = _campaign.StateByMapIndex(army.StateMapIndex);
        return Simulation.Loc.Format("{0} · {1} · {2:N0} men",
            Simulation.Loc.Get(UnitTypeCatalog.Get(army.TemplateId).Name),
            state is null ? Simulation.Loc.Get("unmapped") : state.DisplayName,
            army.Personnel);
    }

    private static string Shorten(string text, int limit) =>
        string.IsNullOrEmpty(text) || text.Length <= limit ? text ?? "" : text[..(limit - 1)] + "…";

    // A draft only marks existing rows. The live map selection stays intact until Apply.
    private HBoxContainer _armyRosterChooser;
    private Button _armyChoose, _armyChooseApply, _armyChooseCancel;
    private Label _armyChooseCount;
    private Army[] _rosterChoiceSource;
    private string _rosterChoiceLanguage;
    private readonly HashSet<Army> _rosterChoice = new(ReferenceEqualityComparer.Instance);

    private bool RosterChoiceCurrent() => _rosterChoiceSource is not null &&
        _rosterChoiceLanguage == Loc.Language && _selectedArmies.SequenceEqual(_rosterChoiceSource);

    private void ShowRosterCheck(Button row, Army army)
    {
        if (_rosterChoiceSource is null)
        {
            if (row.Icon != null) row.Icon = null;
            return;
        }
        row.Icon = row.GetThemeIcon(_rosterChoice.Contains(army) ? "checked" : "unchecked", "CheckBox");
    }

    private void UpdateRosterChoice(bool available, int total)
    {
        var active = _rosterChoiceSource is not null;
        _armyRosterChooser.Visible = available && (total > 1 || active);
        _armyRosterHint.Visible = !active && !ArmyPointOrderUsesTouch && available;
        _armyChoose.Visible = !active && total > 1;
        _armyChooseCount.Visible = _armyChooseApply.Visible = _armyChooseCancel.Visible = active;
        if (!active) return;
        _armyChooseCount.Text = Simulation.Loc.Format("{0:N0} / {1:N0}", _rosterChoice.Count, total);
        _armyChooseApply.Disabled = _rosterChoice.Count == 0;
    }

    private void ResetRosterChoice()
    {
        if (_rosterChoiceSource is not null && !OrdersVisible) RestoreOrderChrome();
        _rosterChoiceSource = null;
        _rosterChoiceLanguage = null;
        _rosterChoice.Clear();
        _lastRosterClickId = -1;
        _lastRosterClickMsec = 0;
    }

    private void BeginRosterChoice()
    {
        if (_selectedArmies.Count < 2 || ObserverUiRules.IsObserving(_campaign, _observerMode)) return;
        // A pending target must never consume the next click while choosing a subgroup.
        CancelArmyPointOrder(includeToolbar: true);
        ResetRosterChoice();
        _rosterChoiceSource = _selectedArmies.ToArray();
        _rosterChoiceLanguage = Loc.Language;
        RefreshArmyPanel();
    }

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
        if (_rosterChoiceSource is not null)
        {
            if (!RosterChoiceCurrent() || !ArmyInteraction.CanSelect(_campaign, army) ||
                !_campaign.Armies.Contains(army) || !_rosterViews.TryGetValue(army, out var item))
            {
                CancelRosterChoice();
                return;
            }
            if (!_rosterChoice.Add(army)) _rosterChoice.Remove(army);
            ShowRosterCheck(item.Pick, army);
            UpdateRosterChoice(true, _rosterChoiceSource.Length);
            return;
        }
        if (!ArmyInteraction.CanSelect(_campaign, army) || !_campaign.Armies.Contains(army)) return;
        var now = Time.GetTicksMsec();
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
        else if (Input.IsKeyPressed(Key.Ctrl))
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
        RefreshArmyPanel();
    }

    private string CommanderCaption(ArmyGroup group) =>
        group is null || group.Commander == Simulation.Generals.Unassigned || group.CommanderTrait.Length == 0
            ? Tr(group?.Commander ?? "No commander assigned")
            : Simulation.Loc.Format("{0} ({1}, skill {2:0}%, {3} won / {4} lost)", group.Commander,
                Tr(Simulation.Generals.Trait(group.CommanderTrait).Name), group.StaffSkill * 100f, group.Victories, group.Defeats);
}
