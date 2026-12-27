using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Shell;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private VBoxContainer _battleActions;
    private bool _battleRosterExpanded = true;
    private int _battleLayoutRevision;
    private int? _battleRosterScrollToRestore;
    private bool? _battleRosterJump;
    private bool _battleNarrowColumns;
    private int _battleAttackPage, _battleDefencePage;
    private Control _battleAttackAnchor, _battleDefenceAnchor, _battleFactorsAnchor;
    private readonly List<int> _battleOwnIds = new();
    private readonly Dictionary<int, BattleWithdrawalQuote> _battleWithdrawalQuotes = new();

    // Both side columns need enough room for names, a page range and
    // formation commands. Do not cover the map centre or either news state.
    private ShellRect BattleDossierDock(ShellLayoutProfile profile, ShellRect box, ShellRect orders)
    {
        if (_sidePanel is not { Visible: true } || _battleDetailControls is not { Visible: true }) return box;
        var target = Math.Min(Ui.Metric("combat.dossier_minimum_width_pixels", 640) / BattlePixelScale(),
            Math.Max(476, profile.ViewportWidth * .42f));
        float right = profile.ViewportWidth * .5f - 12;
        if (profile.AlertColumn.W > 0) right = Math.Min(right, profile.AlertColumn.X - 12);
        if (profile.NewsCard.W > 0) right = Math.Min(right, profile.NewsCard.X - 12);
        float width = Math.Max(box.W, Math.Min(target, right - box.X));
        var resolved = box with { W = width };
        if (_planningBar is not { Visible: true } || !resolved.Intersects(orders)) return resolved;
        var available = orders.Y - box.Y - 8;
        return available >= 340 ? resolved with { H = available }
            : box with { W = Math.Min(width, Math.Max(box.W, orders.X - box.X - 8)) };
    }

    private void FitClassicBattleDock(float top, float gap)
    {
        // The classic side panel normally reserves two command rows even
        // when they are absent. Measure each visible obstacle in HUD space.
        float bottom = _hudLayer.Size.Y - gap;
        void KeepClear(Control element)
        {
            if (element is null || !element.IsVisibleInTree()) return;
            var local = _hudLayer.GetGlobalTransformWithCanvas().AffineInverse() * element.GetGlobalTransformWithCanvas();
            var bounds = local * new Rect2(Vector2.Zero, element.Size);
            if (bounds.Position.Y > top && bounds.Position.X < _sidePanel.Position.X + _sidePanel.Size.X + gap &&
                bounds.End.X > _sidePanel.Position.X) bottom = Math.Min(bottom, bounds.Position.Y - gap);
        }
        // The army strip itself slides to the right of a tall panel. Reserve
        // its row by height even when the previous layout left just a sliver.
        if (_armyBar is { Visible: true } && _armyBar.Position.Y > top)
            bottom = Math.Min(bottom, _armyBar.Position.Y - gap);
        KeepClear(_planningBar);
        KeepClear(_mapControlsPanel);
        if (bottom <= top + 180) return;
        var space = Math.Max(420, _hudLayer.Size.X * .5f - _sidePanel.Position.X - 30);
        _sidePanel.Position = new Vector2(_sidePanel.Position.X, top);
        _sidePanel.Size = new Vector2(Math.Min(_sidePanel.Size.X, space), bottom - top);
    }

    private void ResetBattleReading()
    {
        _battleAttackPage = _battleDefencePage = 0;
        _battleRosterJump = null;
        _battleRosterScrollToRestore = null;
        _dossierScroll.ScrollVertical = 0;
    }

    // One world traversal covers both the visible roster and telemetry, including
    // withdrawn formations. Retain only the requested participants for this read.
    private Dictionary<int, Army> IndexBattleArmies(LandBattle battle, int viewer)
    {
        _battleAttackAnchor = _battleDefenceAnchor = _battleFactorsAnchor = null;
        _battleOwnIds.Clear();
        _battleWithdrawalQuotes.Clear();
        var index = new Dictionary<int, Army>(battle.Attackers.Count + battle.Defenders.Count);
        foreach (var group in new[] { battle.Attackers, battle.Defenders, battle.WithdrawnAttackers, battle.WithdrawnDefenders })
            foreach (int id in group) index.TryAdd(id, null);
        foreach (var army in _campaign.Armies)
        {
            if (army is null) continue;
            if (army.BattleId == battle.Id && army.NationId == viewer) _battleOwnIds.Add(army.Id);
            if (index.TryGetValue(army.Id, out var fromWorld) && fromWorld is null) index[army.Id] = army;
        }
        foreach (var (id, unit) in index)
            if (unit is null) index.Remove(id);
        return index;
    }

    // Quotes are for presentation only and never survive the next rebuild.
    // A real click still resolves live participants and executes the command.
    private BattleWithdrawalQuote BattleDeparture(int issuer, int id)
    {
        if (!_battleWithdrawalQuotes.TryGetValue(id, out var quote))
            _battleWithdrawalQuotes.Add(id, quote = BattleWithdrawalPreview.Read(_campaign, issuer, id));
        return quote;
    }

    private void ScrollBattleTo(Control anchor)
    {
        if (anchor is null || !IsInstanceValid(anchor) || !anchor.IsVisibleInTree()) return;
        var relative = _dossierScroll.GetGlobalTransformWithCanvas().AffineInverse() * anchor.GetGlobalTransformWithCanvas();
        _dossierScroll.ScrollVertical = Math.Max(0, _dossierScroll.ScrollVertical + Mathf.RoundToInt(relative.Origin.Y));
    }

    private void RevealBattleRoster(bool attacking)
    {
        if (_battleRosterExpanded)
        {
            ScrollBattleTo(BattleRosterAnchor(attacking));
            return;
        }
        _battleRosterExpanded = true;
        _battleRosterJump = attacking;
        RefreshBattleDossier();
    }

    private Control BattleRosterAnchor(bool attacking) => attacking
        ? _battleAttackAnchor ?? _battleDefenceAnchor : _battleDefenceAnchor ?? _battleAttackAnchor;

    private void BattleReaderAction(Action action)
    {
        var battleId = _selectedBattleId;
        NavigateWorkspace(_sidePanel, () =>
        {
            if (_battleDetailControls.Visible && battleId == _selectedBattleId) action();
        });
    }

    private Button BattleControl(string name, string key, Action action)
    {
        var button = ActionButton(key, action, 0, ArmyTouch ? 44 : 32);
        button.Name = name;
        button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        button.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        button.ClipText = true;
        button.AddThemeFontSizeOverride("font_size", Ui.ChromeText(13));
        ApplyBattleControlStyle(button);
        return button;
    }

    private readonly Dictionary<string, StyleBox> _battleControlStyles = new();
    private void ApplyBattleControlStyle(Button button)
    {
        if (_battleControlStyles.Count == 0)
        {
            foreach (var state in new[] { "normal", "hover", "pressed", "disabled", "hover_pressed" })
            {
                if (button.GetThemeStylebox(state)?.Duplicate() is not StyleBox plate) continue;
                plate.ContentMarginLeft = plate.ContentMarginRight = 2;
                _battleControlStyles[state] = plate;
            }
        }
        foreach (var (state, style) in _battleControlStyles) button.AddThemeStyleboxOverride(state, style);
    }

    private HBoxContainer BuildBattleNavigation(LandBattle battle, bool detailed)
    {
        HBoxContainer Row(string name)
        {
            var row = new HBoxContainer { Name = name, SizeFlagsHorizontal = SizeFlags.ExpandFill };
            row.AddThemeConstantOverride("separation", 4);
            _battleActions.AddChild(row);
            return row;
        }
        var jump = Row("BattleNavigation");
        jump.AddChild(BattleControl("BattleToTop", "battle.nav.top", () => _dossierScroll.ScrollVertical = 0));
        if (!battle.Ended)
        {
            bool attacking = _campaign.Player?.Id != battle.DefenderId;
            jump.AddChild(BattleControl("BattleToRoster", "battle.nav.units",
                () => BattleReaderAction(() => RevealBattleRoster(attacking))));
        }
        if (detailed) jump.AddChild(BattleControl("BattleToFactors", "battle.nav.factors",
            () => ScrollBattleTo(_battleFactorsAnchor)));
        var focus = BattleControl("BattleOnMap", "battle.nav.map", () => FocusProvince(battle.ProvinceId, 6.5f));
        focus.AccessibilityName = Tr("Focus battle");
        jump.AddChild(focus);
        var war = BattleControl("BattleWar", "battle.nav.war", () => OpenScreen("Wars"));
        war.AccessibilityName = Tr("War dossier");
        jump.AddChild(war);
        if (battle.Ended) return null;
        var actions = Row("BattleFormationCommands");
        actions.AddChild(BattleControl("BattleRosterToggle", _battleRosterExpanded ? "Hide formations" : "Show formations",
            () => BattleReaderAction(ToggleBattleRoster)));
        return actions;
    }

    private IEnumerable<Army> BattleRosterPage(VBoxContainer column, bool attacking, List<Army> ordered)
    {
        int limit = Math.Clamp((int)InterfaceSkin.Metric("combat.roster_rows", 6), 1, 30);
        int last = Math.Max(0, ordered.Count - 1) / limit;
        int page = Math.Clamp(attacking ? _battleAttackPage : _battleDefencePage, 0, last);
        var side = attacking ? "Attack" : "Defence";
        var row = new HBoxContainer { Name = "Battle" + side + "Roster", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        row.AddThemeConstantOverride("separation", 3);
        column.AddChild(row);
        if (attacking) { _battleAttackAnchor = row; _battleAttackPage = page; }
        else { _battleDefenceAnchor = row; _battleDefencePage = page; }
        if (last == 0) return ordered;

        Button Arrow(bool forward)
        {
            var button = BattleControl("Battle" + side + (forward ? "Next" : "Previous"), forward ? "›" : "‹",
                () => BattleReaderAction(() =>
                {
                    int next = page + (forward ? 1 : -1);
                    if (attacking) _battleAttackPage = next;
                    else _battleDefencePage = next;
                    _battleRosterJump = attacking;
                    RefreshBattleDossier();
                }));
            button.Disabled = forward ? page == last : page == 0;
            button.AccessibilityName = Tr(forward ? "battle.nav.next" : "battle.nav.previous");
            button.AddThemeFontSizeOverride("font_size", Ui.ChromeText(20));
            button.SizeFlagsHorizontal = SizeFlags.Fill;
            button.CustomMinimumSize = new Vector2(ArmyTouch ? 44 : 32, ArmyTouch ? 44 : 32);
            return button;
        }
        row.AddChild(Arrow(false));
        var range = BattleText(Loc.Format("battle.nav.range", page * limit + 1,
            Math.Min(ordered.Count, (page + 1) * limit), ordered.Count), 12, "text.accent", tabular: true);
        range.HorizontalAlignment = HorizontalAlignment.Center;
        range.VerticalAlignment = VerticalAlignment.Center;
        row.AddChild(range);
        row.AddChild(Arrow(true));
        return ordered.Skip(page * limit).Take(limit);
    }

    private float BattlePixelScale() => Ui.PixelScale(_hudLayer);

    private void FitBattleReading()
    {
        var scale = BattlePixelScale();
        var preference = InterfaceScale.Applied;
        var floor = Ui.Metric("combat.minimum_font_pixels", 14);
        foreach (var root in new Control[] { _battleDetailControls, _battleActions })
        {
            if (root is null) continue;
            foreach (var control in root.FindChildren("*", "Control", true, false).OfType<Control>())
            {
                if (control is not (Label or Button)) continue;
                var authored = control is Label { LabelSettings: not null } label
                    ? label.LabelSettings.FontSize : control.GetThemeFontSize("font_size");
                var size = DecisionReadability.FontSize(authored, scale, preference, floor);
                if (control is Label { LabelSettings: not null } paragraph)
                {
                    paragraph.LabelSettings = (LabelSettings)paragraph.LabelSettings.Duplicate();
                    paragraph.LabelSettings.FontSize = size;
                }
                else control.AddThemeFontSizeOverride("font_size", size);
                if (control is Button)
                    control.CustomMinimumSize = new Vector2(control.CustomMinimumSize.X,
                        DecisionReadability.TargetHeight(control.CustomMinimumSize.Y, scale, preference,
                            Math.Max(ArmyTouch ? 44 : 32, Ui.Metric("combat.minimum_target_pixels", 32))));
            }
        }
        SettleBattleDossierLayout(++_battleLayoutRevision);
    }

    private async void SettleBattleDossierLayout(int revision)
    {
        // A flow row first reports its minimum height before it receives its new
        // width. Font floors and folding replace that row, so a PanelContainer can
        // temporarily grow past its anchored bottom. Reapply the authored bounds
        // after the nested containers have sorted, not just before adding content.
        for (var frame = 0; frame < 4; frame++)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if (revision != _battleLayoutRevision || !IsInsideTree() ||
                _battleDetailControls is not { Visible: true } || !_sidePanel.Visible) return;
            LayoutCampaignDossier();
        }
        if (_battleRosterJump is { } attacking)
        {
            _battleRosterJump = null;
            _battleRosterScrollToRestore = null;
            ScrollBattleTo(BattleRosterAnchor(attacking));
            return;
        }
        if (_battleRosterScrollToRestore is not { } scroll) return;
        _battleRosterScrollToRestore = null;
        _dossierScroll.ScrollVertical = scroll;
        (_battleActions?.FindChild("BattleRosterToggle", true, false) as Button)?.GrabFocus();
    }

    private string RegroupTime(BattleWithdrawalQuote quote) =>
        Loc.Format("battle.nav.regroup", Math.Max(0, quote.ReadyDay - _campaign.ElapsedDays));

    private string WithdrawalTip(BattleWithdrawalQuote quote)
    {
        if (!quote.Available) return Tr(quote.Refusal);
        var summary = Loc.Format("Withdraw {0:0} division(s); {1:0} remain in combat.", quote.Leaving, quote.Remaining);
        var departure = quote.Attacking ? Tr("Stop this attack without moving or healing the formation.")
            : Loc.Format("Retreat destination: {0}.", BattlePlaceName(quote.Destination));
        return summary + "\n" + departure + "\n" + RegroupTime(quote) + "\n" + Tr("battle.nav.regroup_tip");
    }

    private void ToggleBattleRoster()
    {
        _battleRosterExpanded = !_battleRosterExpanded;
        _battleRosterScrollToRestore = _dossierScroll.ScrollVertical;
        _battleDossierFingerprint = int.MinValue;
        RefreshBattleDossier();
    }
}

