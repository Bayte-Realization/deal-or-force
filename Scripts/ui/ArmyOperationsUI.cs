using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private Control _armyOrders = null!;
    private Army _selectedArmy;
    private readonly List<Army> _selectedArmies = new();
    private readonly Dictionary<ReinforcementPriority, Button> _armyPriorityButtons = new();
    private Label _armyCommandFeedback = null!;

    /// <summary>
    /// The divisions whose orders the region dossier was opened from. Asking where the lead
    /// division stands is not the end of giving it orders, so the dossier carries a way back
    /// to them - the button in its header, or Escape - for as long as it shows that ground.
    /// </summary>
    private int[] _dossierReturnArmyIds;
    private int _dossierReturnLeadId = -1;
    private Button _sideBackToOrders;

    /// <summary>Shift means "these as well".</summary>
    private static bool AddingToSelection =>
        Input.IsKeyPressed(Key.Shift) && !Input.IsKeyPressed(Key.Ctrl);

    /// <summary>Control means "not these".</summary>
    private static bool RemovingFromSelection => Input.IsKeyPressed(Key.Ctrl);

    /// <summary>
    /// Whether the next right-click puts the selection on the railways.
    ///
    /// A mode rather than a modifier because Control is already spoken for on the right
    /// button - it means "help with this attack" - and because redeployment is a decision
    /// about a whole move rather than about one click. Ctrl+B arms it, the next order
    /// spends it, Escape or a second Ctrl+B puts it away.
    /// </summary>
    private bool _redeploymentArmed;

    private void OnArmyPicked(Army army)
    {
        var timing = ArmyPickSample.Current;
        if (timing is not null) timing.PickStart = Time.GetTicksUsec();
        if (TryNuclearArmyPick(army)) return;
        if (!_hudLayer.Visible || !ArmyInteraction.CanSelect(_campaign, army)) return;
        if (timing is not null) timing.Checked = Time.GetTicksUsec();
        CancelConstructionPlacement();
        if (timing is not null) timing.Placement = Time.GetTicksUsec();
        CloseFleetPanel();
        if (_supportLayer is { Visible: true }) CloseSupportRoster(AddingToSelection || RemovingFromSelection);
        if (timing is not null) timing.Fleet = Time.GetTicksUsec();
        // Divisions and long-range formations are one selection on the map: a plain click takes
        // this division alone, Shift keeps the formations selected beside it.
        if (!AddingToSelection && !RemovingFromSelection) ClearSupportMapSelection();
        else RefreshFormationBar();
        if (timing is not null) timing.Support = Time.GetTicksUsec();
        // Shift adds, control takes away - the Paradox reading, and the one that lets a
        // player build a selection without fear. A single key that toggled did both, so
        // shift-clicking a stack you had half-selected removed the ones you wanted and
        // added the ones you did not, and there was no way to say "this one, definitely".
        var player = _campaign.Player;
        var observing = ObserverUiRules.IsObserving(_campaign, _observerMode);
        if (player is not null && !observing && army.NationId == player.Id && (AddingToSelection || RemovingFromSelection))
        {
            if (RemovingFromSelection) _selectedArmies.Remove(army);
            else if (!_selectedArmies.Contains(army)) _selectedArmies.Add(army);
            if (_selectedArmies.Count == 0)
            {
                ClearArmySelectionAndClose();
                return;
            }
            _selectedArmy = _selectedArmies[0];
            _selectedNation = player;
            _globe.SelectArmies(_selectedArmies.Select(candidate => candidate.Id));
            PrepareArmySelection();
            ShowSelectedArmies();
            SetArmyFeedback(Simulation.Loc.Format(
                                Simulation.Plural.Key("{0:N0} division selected.", _selectedArmies.Count),
                                _selectedArmies.Count) + " " +
                            Simulation.Loc.Get(IsTouchPrimaryUi ? "mobile.override.army_orders" : "Shift-click adds, Ctrl-click removes."));
            return;
        }
        _selectedArmy = army;
        _selectedArmies.Clear();
        _selectedArmies.Add(army);
        _selectedNation = _campaign.NationById(army.NationId);
        if (timing is not null) timing.Chosen = Time.GetTicksUsec();
        _globe.SelectArmy(army.Id);
        if (timing is not null) timing.Selected = Time.GetTicksUsec();
        PrepareArmySelection();
        ShowSelectedArmy();
        if (timing is not null) timing.Shown = Time.GetTicksUsec();
        if (Platform.PlatformProfile.Current.IsTouchPrimary)
        {
            SetArmyFeedback((army.InBattle ? Tr("mobile.override.army_in_battle") + " " : "") + Tr("mobile.override.army_orders"));
        }
        else
        {
            SetArmyFeedback((army.InBattle ? Tr("In combat: H leaves battle immediately. RMB on the formation's current province breaks off an attack and holds a defence. Other map orders wait; Alt+H cancels only the queue.") + " " : "") + Tr("RMB march · Shift+RMB waypoint · Alt+RMB split & move · Ctrl+RMB support · " +
                  "Shift-click adds · H halt · Ctrl+H off plan · Shift+H back · Ctrl+B rail · G consolidate · " +
                  ". next idle \u00b7 Ctrl+Alt+H brake all."));
        }
        if (timing is not null) timing.Feedback = Time.GetTicksUsec();
        RecordHistoryArmies();
        if (timing is not null) timing.Recorded = Time.GetTicksUsec();
    }

    /// <summary>
    /// Several divisions picked at once without a box: a click on a stack of two or more, an
    /// army in the army bar, select-all. A plain pick of these replaces the whole selection as a
    /// single click does, formations included - left selected and out of sight behind the
    /// divisions' panel, they were what the next right-click sent first.
    /// </summary>
    private void OnArmiesBoxPicked(IReadOnlyList<Army> armies) => PickArmies(armies, formationsTaken: false);

    /// <param name="formationsTaken">The box drawn on the map has already applied the rule to the
    /// formations in it (OnSelectionBoxPicked); every other way here picked divisions only.</param>
    private void PickArmies(IReadOnlyList<Army> armies, bool formationsTaken)
    {
        if (!_hudLayer.Visible) return;
        var playerArmies = armies.Where(army => ArmyInteraction.CanSelect(_campaign, army)).Distinct().ToArray();
        if (playerArmies.Length == 0) return;
        // Replacing an open multi-select draft discards its marks but the
        // player is still organising that group. Leave the roster available.
        bool keepRoster = _rosterChoiceSource is not null || AddingToSelection || RemovingFromSelection;
        CancelConstructionPlacement();
        // Aggregated-card clicks arrive here too, not through OnArmyPicked.
        // They must replace the previous military inspector just like a single click.
        CloseFleetPanel();
        if (_supportLayer is { Visible: true }) CloseSupportRoster(formationsTaken || AddingToSelection || RemovingFromSelection);

        // A box does the same three things a click does: replace, add, or take away. The
        // formations in the same box were taken by OnSelectionBoxPicked before this; a pick of
        // divisions alone picks no formation, and by the same rule a plain one lets them go.
        if (!formationsTaken)
        {
            if (!AddingToSelection && !RemovingFromSelection) ClearSupportMapSelection();
            else RefreshFormationBar();
        }
        MapSelection.Apply(_selectedArmies, playerArmies, AddingToSelection, RemovingFromSelection);
        if (_selectedArmies.Count == 0)
        {
            ClearArmySelectionAndClose();
            return;
        }
        _selectedArmy = _selectedArmies[0];
        _selectedNation = _campaign.Player;
        _globe.SelectArmies(_selectedArmies.Select(army => army.Id));
        PrepareArmySelection();
        ShowSelectedArmies();
        // A box is typically followed by a map order. Keep the centre clear
        // and retain a one-tap roster. A single pick still shows its details.
        if (!keepRoster && _selectedArmies.Count > 1 && UseOrdersDrawers && CanOrderFromStrip())
        {
            CollapseTouchRoster();
            RefreshPlanningBar();
        }
        SetArmyFeedback(Simulation.Loc.Format(
                            Simulation.Plural.Key("{0:N0} division selected.", _selectedArmies.Count),
                            _selectedArmies.Count) + " " +
                        Simulation.Loc.Get(Platform.PlatformProfile.Current.IsTouchPrimary
                            ? "mobile.override.army_orders"
                            : "RMB march · Shift+RMB waypoint · Alt+RMB split & move · G consolidate · Ctrl+6..0 bind group."));
        RecordHistoryArmies();
    }

    /// <summary>
    /// One division selected. The roster shows it alone; the region inspector steps aside,
    /// because a player looking at a division wants the division, not the province it is
    /// standing in with the division mentioned underneath.
    /// </summary>
    private void ShowSelectedArmy()
    {
        if (_selectedArmy is null) return;
        ForgetDossierReturn();
        _openScreen = "";
        _sidePanel.Visible = false;
        _militarySpending.Visible = false;
        _countryActions.Visible = false;
        HideRegionInteractionControls();
        _economyControls.Visible = false;
        _decisionControls.Visible = false;
        _battleDetailControls.Visible = false;
        UpdateScreenButtons();
        RefreshArmyPanel();
    }

    private void ShowSelectedArmies()
    {
        if (_selectedArmies.Count <= 1 && _selectedArmy is not null)
        {
            ShowSelectedArmy();
            return;
        }
        ForgetDossierReturn();
        _openScreen = "";
        _sidePanel.Visible = false;
        _militarySpending.Visible = false;
        _countryActions.Visible = false;
        HideRegionInteractionControls();
        _economyControls.Visible = false;
        _decisionControls.Visible = false;
        _battleDetailControls.Visible = false;
        UpdateScreenButtons();
        RefreshArmyPanel();
    }

    private void CreateGroupFromSelection()
    {
        var targets = SelectedPlayerDivisions();
        if (targets.Length == 0) return;
        _campaign.Commands.Enqueue(new CreateArmyGroupCommand { IssuerId = _campaign.Player.Id });
        _campaign.Commands.ApplyAll(_campaign);
        var group = _campaign.ArmyGroups.Where(candidate => candidate.NationId == _campaign.Player.Id)
            .OrderByDescending(candidate => candidate.Id).FirstOrDefault();
        if (group is not null) AssignSelectionToGroup(group.Id);
    }

    private void AssignSelectionToNextGroup()
    {
        var targets = SelectedPlayerDivisions();
        var groups = _campaign.ArmyGroups.Where(group => group.NationId == _campaign.Player.Id)
            .OrderBy(group => group.Id).ToArray();
        if (targets.Length == 0 || groups.Length == 0) return;
        var current = System.Array.FindIndex(groups, group => group.Id == targets[0].ArmyGroupId);
        AssignSelectionToGroup(groups[(current + 1 + groups.Length) % groups.Length].Id);
    }

    private void AssignSelectionToGroup(int groupId)
    {
        foreach (var division in SelectedPlayerDivisions())
            _campaign.Commands.Enqueue(new AssignArmyGroupCommand
            {
                IssuerId = _campaign.Player.Id,
                ArmyId = division.Id,
                ArmyGroupId = groupId
            });
        _campaign.Commands.ApplyAll(_campaign);
        ShowSelectedArmies();
    }

    private void RemoveLeadFromSelection()
    {
        if (_selectedArmies.Count <= 1) return;
        _selectedArmies.Remove(_selectedArmy);
        _selectedArmy = _selectedArmies[0];
        _globe.SelectArmies(_selectedArmies.Select(army => army.Id));
        ShowSelectedArmies();
    }

    private Army[] SelectedPlayerDivisions() => (_selectedArmies.Count > 0
            ? _selectedArmies : new List<Army> { _selectedArmy })
        .Where(army => ArmyInteraction.CanSelect(_campaign, army)).Distinct().ToArray();

    // Hotkeys reach this code independently of button visibility. A spectator
    // can still have a selected country and a roster open for inspection.
    private bool MayIssueArmyUiOrder() =>
        _rosterChoiceSource is null && _campaign?.Player is { IsHuman: true } && !ObserverUiRules.IsObserving(_campaign, _observerMode) &&
        !IsSystemModalBlockingCampaignInput() && !EvaluateAnyShellModalOpen();

    private void AddReinforcementPriorityButton(Container row, string caption, ReinforcementPriority priority,
        string tooltip, bool primary = false)
    {
        var button = ActionButton(caption, () => IssueReinforcementPriority(priority), 96, ArmyCommandHeight, primary);
        button.Name = "ArmyPriority" + priority;
        button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        Tip(button, tooltip);
        row.AddChild(button);
        _armyPriorityButtons[priority] = button;
    }

    private void IssueReinforcementPriority(ReinforcementPriority priority)
    {
        var targets = _selectedArmies.Count > 0 ? _selectedArmies : new List<Army> { _selectedArmy };
        foreach (var army in targets.Where(army => army is not null && army.NationId == _campaign.Player.Id))
            _campaign.Commands.Enqueue(new SetArmyReinforcementPriorityCommand
            {
                IssuerId = _campaign.Player.Id,
                ArmyId = army.Id,
                Priority = priority
            });
        _campaign.Commands.ApplyAll(_campaign);
        ShowSelectedArmies();
    }

    private void IssueArmyStance(ArmyStance stance)
    {
        var targets = _selectedArmies.Count > 0 ? _selectedArmies : new List<Army> { _selectedArmy };
        foreach (var army in targets.Where(army => army is not null && army.NationId == _campaign.Player.Id))
            _campaign.Commands.Enqueue(new SetArmyStanceCommand
            {
                IssuerId = _campaign.Player.Id,
                ArmyId = army.Id,
                Stance = stance
            });
        _campaign.Commands.ApplyAll(_campaign);
        ShowSelectedArmies();
    }

    private void IssueArmyOrder(ArmyOrder order)
    {
        if (!MayIssueArmyUiOrder()) return;
        if (order == ArmyOrder.Manual) { HaltSelectedDivisions(); return; }
        foreach (var army in SelectedPlayerDivisions())
        {
            _campaign.Commands.Enqueue(new SetArmyOrderCommand
            {
                IssuerId = _campaign.Player.Id,
                ArmyId = army.Id,
                Order = order,
                ObjectiveStateMapIndex = order == ArmyOrder.Spearhead &&
                    _selectedState is not null && _selectedState.NationMapIndex != _campaign.Player.MapIndex
                    ? _selectedState.MapIndex
                    : -1
            });
            // Assigning a role prepares it. Execution always has its own explicit command.
            if (army.PlanActive && order is (ArmyOrder.AdvanceFront or ArmyOrder.Spearhead))
                _campaign.Commands.Enqueue(new SetArmyPlanExecutionCommand
                {
                    IssuerId = _campaign.Player.Id, ArmyId = army.Id, Active = false
                });
        }
        _campaign.Commands.ApplyAll(_campaign);
        ShowSelectedArmies();
    }

    private void IssuePlanExecution(bool active)
    {
        if (!MayIssueArmyUiOrder()) return;
        _planTransientHint = "";
        Army blocked = null;
        var submitted = false;
        foreach (var army in SelectedPlayerDivisions())
        {
            if (!IsOffensive(army) || army.PlanActive == active) continue;
            if (active && StaffReasons.SupplyHoldsAttack(_campaign, army))
            {
                blocked ??= army;
                continue;
            }
            _campaign.Commands.Enqueue(new SetArmyPlanExecutionCommand
            {
                IssuerId = _campaign.Player.Id, ArmyId = army.Id, Active = active
            });
            submitted = true;
        }
        if (submitted)
        {
            _campaign.Commands.ApplyAll(_campaign);
            ShowSelectedArmies();
        }
        if (blocked is not null)
        {
            _planTransientHint = StaffReasons.Label(_campaign, blocked) + " · " + blocked.Name;
            _drawFeedback.TooltipText = StaffReasons.Explain(_campaign, blocked);
            SetArmyFeedback(blocked.Name + " · " + _drawFeedback.TooltipText);
        }
    }

    /// <summary>
    /// Open the diplomacy screen with whoever owns a province, if that is somebody else.
    ///
    /// Right-clicking a country to see where you stand with it is the thing a player reaches
    /// for. With no formation selected, own ground opens one's own dossier too.
    /// A selected formation keeps the right button for movement, never diplomacy.
    /// </summary>
    private void OpenDiplomacyWithOwnerOf(int provinceId)
    {
        var topology = _campaign?.ProvinceMap;
        var player = _campaign?.Player;
        if (topology is null || player is null) return;
        if (provinceId <= 0 || provinceId > topology.ProvinceCount) return;

        var owner = topology.ProvinceToNation[provinceId];
        // Unowned water still has no country dossier.
        if (owner == 0)
        {
            _globe?.HighlightNation(-1);
            return;
        }

        var nation = _campaign.Nations.Find(candidate => candidate.MapIndex == owner);
        if (nation is null) return;
        // Say which country, on the map, before saying anything about it in a window. A
        // screen that has just changed to name a country without showing where it is has
        // answered a question the player did not ask.
        _globe?.HighlightNation(nation.MapIndex);
        OpenDiplomacyScreenFor(nation);
    }

    private void OnProvinceCommanded(GlobePick pick)
    {
        if (!_hudLayer.Visible) return;
        if (_rosterChoiceSource is not null || _armyStripMode != ArmyStripMode.Direct || StripDrawing) return;
        var intent = _pointIntent;
        if (intent == PointIntent.Forecast)
        {
            ShowAssaultPreview(pick.ProvinceId);
            return;
        }
        // A live order and the roster it updates must see the same map.
        CommitImmediateCampaignWrite(_ => ApplyProvinceOrder(pick, intent), refreshHud: false);
    }

    private void ApplyProvinceOrder(GlobePick pick, PointIntent intent)
    {
        if (StripPointArmed)
        {
            var allowed = CanSetArmyPointTarget() && _stripRecipients.TrueForAll(a => _campaign.Armies.Contains(a));
            CancelArmyPointOrder();
            if (!allowed) return;
        }
        if ((_selectedArmy is not null || _supportSelected.Count > 0 || _selectedFleet is not null) &&
            !MayIssueArmyUiOrder()) return;
        if (intent == PointIntent.Support && !CanSupportAt(pick.ProvinceId))
        {
            OrderReceipt(Tr("army.strip.support") + " · " + Tr("invalid destination"));
            PlayStrategicCue("ui_error");
            return;
        }
        RouteMapOrder(pick, intent);
    }

    // A support order on friendly ground would otherwise become a march.
    private bool CanSupportAt(int province)
    {
        var map = _campaign.ProvinceMap;
        var controllers = _campaign.ProvinceController ?? map?.ProvinceToNation;
        if (map is null || controllers is null || province <= 0) return false;
        if (province > map.ProvinceCount || province >= controllers.Length || map.IsWater(province)) return false;
        return WarCoalition.FindWarAgainstController(_campaign, _campaign.Player.Id, controllers[province]) is not null;
    }

    private void RouteMapOrder(GlobePick pick, PointIntent intent)
    {
        // Selected long-range formations take the right button first - to any province, by their
        // own way there - and divisions selected beside them take the same order after. Only the
        // ones still this player's: a selection left by the seat before in a hot-seat game, or
        // by a formation since lost, would otherwise swallow the click with "Not our formation".
        if (_supportSelected.Count > 0 && _campaign?.Player is { } commander)
        {
            var before = _supportSelected.Count;
            LongRangeMovement.KeepCommandable(_campaign, commander.Id, _supportSelected);
            if (_supportSelected.Count != before) { _globe.SelectSupportFormations(_supportSelected); RefreshFormationBar(); }
        }
        if (intent == PointIntent.Normal && _supportSelected.Count > 0 && pick.ProvinceId > 0)
        {
            RelocateSupportSelection(pick.ProvinceId, Input.IsKeyPressed(Key.Shift));
            if (_selectedArmy is null) return;
        }
        else if (_supportLayer is { Visible: true }) return;

        // A fleet is ordered to a place rather than to a province - most of the sea is not
        // one - so it is handled before the province guard below rejects open water.
        if (intent == PointIntent.Normal && _selectedFleet is not null &&
            SendSelectedFleet(pick.Latitude, pick.Longitude, pick.ProvinceId)) return;

        if (pick.ProvinceId <= 0) return;

        // Nothing selected to command, so the right button is free to mean the other
        // obvious thing: what can be done about the ground under the cursor - its region,
        // its owner's diplomacy, a network, a reconnaissance flight (ProvinceContextMenuUI).
        //
        // It cannot mean both. An army or a fleet selected keeps the order - that is the
        // convention every game of this shape uses and the one a player's hands already
        // know - and this only takes the case where the click did nothing at all.
        if (_selectedArmy is null)
        {
            ShowProvinceContextMenu(pick);
            return;
        }
        if (_selectedArmy.NationId != _campaign.Player.Id)
        {
            OrderReceipt(Tr("That formation is foreign. Select one of your own divisions before issuing an order."));
            return;
        }
        IssueDivisionMoves(pick, intent);
    }

    private void IssueDivisionMoves(GlobePick pick, PointIntent intent)
    {
        var targets = SelectedPlayerDivisions();
        var append = intent == PointIntent.Normal && Input.IsKeyPressed(Key.Shift);
        // Control on the right button is the support attack: fight for the province and
        // stay where you are. It cannot also mean "append", so a modified click is one
        // order rather than a queued one.
        var supporting = intent == PointIntent.Support ||
            (intent == PointIntent.Normal && Input.IsKeyPressed(Key.Ctrl) && !append);
        var railing = intent == PointIntent.Redeploy || (_redeploymentArmed && !append && !supporting);
        var withdrawalFeedback = "";
        // Returning an order to the formation's own position is an explicit stop, not a
        // new destination. An attack is broken off at once and the attacker stays where
        // it stands; a defence is held - it used to retreat out of the very province the
        // player had clicked to keep (BattleMovementOrders.OwnProvinceClickBreaksOff).
        // Ordinary orders elsewhere still wait for combat to finish.
        if (!append && !supporting && !railing)
        {
            var leaving = targets.Where(army =>
                    Simulation.BattleMovementOrders.OwnProvinceClickBreaksOff(_campaign, army, pick.ProvinceId))
                .Select(army => army.Id).ToHashSet();
            if (leaving.Count > 0)
            {
                ProcessHaltTargets(leaving.ToArray(), true);
                withdrawalFeedback = _armyCommandFeedback?.Text ?? "";
                targets = targets.Where(army => !leaving.Contains(army.Id)).ToArray();
                if (targets.Length == 0) return;
            }
        }
        var results = new Dictionary<ArmyMoveResult, int>();
        var overseas = new List<int>();
        foreach (var army in targets)
        {
            if (railing)
            {
                var rail = new StrategicRedeploymentCommand
                {
                    IssuerId = _campaign.Player.Id,
                    ArmyId = army.Id,
                    TargetProvinceId = pick.ProvinceId
                };
                _campaign.Commands.Enqueue(rail);
                _campaign.Commands.ApplyAll(_campaign);
                results[rail.Result] = results.GetValueOrDefault(rail.Result) + 1;
                continue;
            }

            var command = new MoveArmyCommand
            {
                IssuerId = _campaign.Player.Id,
                ArmyId = army.Id,
                TargetProvinceId = pick.ProvinceId,
                AppendWaypoint = append,
                SupportAttack = supporting
            };
            _campaign.Commands.Enqueue(command);
            _campaign.Commands.ApplyAll(_campaign);
            if (command.Result == ArmyMoveResult.NoLandRoute && !append && !supporting) { overseas.Add(army.Id); continue; }
            results[command.Result] = results.GetValueOrDefault(command.Result) + 1;

            // Support is applied atomically by MoveArmyCommand after validation. A
            // rejected click must not change the previously executing order's mode.
        }
        if (railing) _redeploymentArmed = false;
        // No march gets there: across the sea, by one order - a port, a fleet, a beach, and on.
        var seaReport = TrySeaLiftForMarch(overseas, pick.ProvinceId, results);
        ShowSelectedArmies();
        if (IsNetworkClient)
        {
            OrderReceipt(Simulation.Loc.Format(
                Simulation.Plural.Key("Order for {0:N0} division submitted to the host.", targets.Length),
                targets.Length) + " " +
                Simulation.Loc.Get("The host will confirm the route."));
            return;
        }
        OrderReceipt((withdrawalFeedback.Length > 0 ? withdrawalFeedback + " · " : "") +
                        (seaReport.Length > 0 ? seaReport + (results.Count > 0 ? " · " : "") : "") +
                        (results.Count > 0 || seaReport.Length == 0 ? MoveResultSummary(results, pick, append) : "") +
                        (supporting && targets.Any(army => army.SupportOnly)
                            ? " · " + Simulation.Loc.Get("supporting: they will fight and hold their ground.") : "") +
                        (railing
                            ? " · " + Simulation.Loc.Get("by rail: fast, and they will arrive shaken.") : ""));
    }

    private string TrySeaLiftForMarch(List<int> overseas, int province, Dictionary<ArmyMoveResult, int> results)
    {
        if (overseas.Count == 0) return "";
        var lift = new SeaLiftCommand { IssuerId = _campaign.Player.Id, ArmyIds = overseas.ToArray(), TargetProvinceId = province };
        _campaign.Commands.Enqueue(lift);
        _campaign.Commands.ApplyAll(_campaign);
        if (lift.Order is { } order)
        {
            var fleetName = _campaign.Fleets.Find(f => f.Id == order.FleetId) is { } carrier ? Simulation.Loc.Get(carrier.Name) : "?";
            return Simulation.Loc.Format("By sea: {0:N0} formation(s) march to {1}, where {2} takes them aboard and lands them at {3}.",
                order.ArmyIds.Count, ProvinceCaption(order.PortProvinceId), fleetName, ProvinceCaption(order.LandingProvinceId));
        }
        results[ArmyMoveResult.NoLandRoute] = results.GetValueOrDefault(ArmyMoveResult.NoLandRoute) + overseas.Count;
        return Simulation.Loc.Get("Not by sea either:") + " " + lift.Refusal;
    }

    /// <summary>A province by the region it lies in, for an order's report.</summary>
    private string ProvinceCaption(int province)
    {
        var map = _campaign.ProvinceMap;
        if (map is null || province <= 0 || province > map.ProvinceCount) return Simulation.Loc.Format("Province #{0:N0}", province);
        var region = _campaign.States.Find(s => s.MapIndex == map.ProvinceToState[province]);
        return region?.DisplayName ?? Simulation.Loc.Format("Province #{0:N0}", province);
    }

    private string MoveResultSummary(IReadOnlyDictionary<ArmyMoveResult, int> results, GlobePick pick, bool append)
    {
        var destination = pick.State is null
            ? Simulation.Loc.Format("Province #{0:N0}", pick.ProvinceId)
            : pick.State.DisplayName;
        var parts = new List<string>();
        AddResult(parts, results, ArmyMoveResult.Issued, append ? "waypoint appended" : "moving");
        AddResult(parts, results, ArmyMoveResult.AttackIssued, "advancing along the marked route; defended provinces require a battle");
        AddResult(parts, results, ArmyMoveResult.WithdrawnAndMoving, "disengaged from battle and moving");
        AddResult(parts, results, ArmyMoveResult.RouteInterrupted, "route blocked");
        AddResult(parts, results, ArmyMoveResult.QueuedAfterBattle, "queued until battle ends");
        AddResult(parts, results, ArmyMoveResult.OrderCancelled, "order cancelled");
        AddResult(parts, results, ArmyMoveResult.AlreadyAtDestination, "already there");
        AddResult(parts, results, ArmyMoveResult.TargetNotControlled, "neutral territory: no military access or active war");
        AddResult(parts, results, ArmyMoveResult.NoLandRoute, "no way through by land");
        AddResult(parts, results, ArmyMoveResult.NotControlled, "not under your control");
        AddResult(parts, results, ArmyMoveResult.InvalidTarget, "invalid destination");
        AddResult(parts, results, ArmyMoveResult.ArmyNotFound, "formation no longer exists");
        AddResult(parts, results, ArmyMoveResult.QueueFull, "post-battle queue is full (32 waypoints)");
        return Simulation.Loc.Format("Order to {0}: {1}", destination,
            parts.Count == 0 ? Simulation.Loc.Get("no eligible divisions.") : string.Join(" · ", parts));
    }

    private static void AddResult(List<string> parts, IReadOnlyDictionary<ArmyMoveResult, int> results,
        ArmyMoveResult result, string caption)
    {
        // The caption arrives as the English key its call site spells, so the ten reasons a
        // move can fail are looked up here rather than translated ten times over.
        if (results.TryGetValue(result, out var count) && count > 0)
            parts.Add(count.ToString("N0") + " " + Simulation.Loc.Get(caption));
    }

    /// <summary>
    /// Stop marching, come off the plan, go back on it - three separate things.
    ///
    /// They used to be one button whose effect the player could not predict. "Halt" that
    /// also silently took a division off its front is how a carefully drawn line loses a
    /// quarter of its strength without anybody noticing; "halt" that also handed it back to
    /// the planner is how a hand-driven attack gets marched away from its objective on the
    /// next tick. So each is its own key and each says what it did.
    /// </summary>
    private void HaltSelectedDivisions()
        => ProcessHaltSelected(false);

    private void WithdrawSelectedDivisions()
        => ProcessHaltSelected(true);

    private void ReturnSelectedToHomeland()
    {
        if (_campaign?.Player is not { } player) return;
        var targets = SelectedPlayerDivisions().ToArray();
        if (targets.Length == 0) return;
        var marching = 0;
        var repatriated = 0;
        var blocked = 0;
        var alreadyHome = 0;
        var lastRefusal = "";
        foreach (var army in targets)
        {
            var command = new ReturnArmyHomeCommand { IssuerId = player.Id, ArmyId = army.Id };
            _campaign.Commands.Enqueue(command);
            _campaign.Commands.ApplyAll(_campaign);
            switch (command.Outcome)
            {
                case ReturnHomeOutcome.MarchingHome: marching++; break;
                case ReturnHomeOutcome.Repatriated: repatriated++; break;
                case ReturnHomeOutcome.AlreadyHome: alreadyHome++; break;
                default:
                    blocked++;
                    if (lastRefusal.Length == 0 && command.Refusal.Length > 0) lastRefusal = command.Refusal;
                    break;
            }
        }
        ShowSelectedArmies();
        if (marching == 0 && repatriated == 0)
        {
            SetArmyFeedback(lastRefusal.Length > 0
                ? Tr(lastRefusal)
                : Tr(alreadyHome > 0 ? ArmyHomecoming.RefusalAlreadyHome : "army.return_home.none"));
            return;
        }
        SetArmyFeedback(Simulation.Loc.Format("army.return_home.result", marching, repatriated, blocked));
    }

    private void CancelSelectedQueuedOrders()
    {
        var cancelled = 0;
        foreach (var army in SelectedPlayerDivisions().Where(army => army.InBattle))
        {
            var command = new HaltArmyCommand { IssuerId = _campaign.Player.Id, ArmyId = army.Id };
            _campaign.Commands.Enqueue(command);
            _campaign.Commands.ApplyAll(_campaign);
            if (command.Halted) cancelled++;
        }
        ShowSelectedArmies();
        RefreshBattleDossier();
        SetArmyFeedback(IsNetworkClient ? Tr("Order sent to the host. Awaiting confirmation.") :
            Loc.Format("Cancelled post-battle orders: {0}. Engaged formations keep fighting.", cancelled));
    }

    private void ProcessHaltSelected(bool battlesOnly)
    {
        var targets = SelectedPlayerDivisions().Where(army => !battlesOnly || army.InBattle).ToArray();
        var ids = targets.Select(army => army.Id).ToArray();
        if (targets.Any(army => army.InBattle))
            ConfirmLastDefenderWithdrawal(ids, 1f, () => ProcessHaltTargets(ids, battlesOnly));
        else ProcessHaltTargets(ids, battlesOnly);
    }

    private void ProcessHaltTargets(int[] ids, bool battlesOnly)
    {
        var targets = _campaign.Armies.Where(army => ids.Contains(army.Id) &&
            army.NationId == _campaign.Player.Id && (!battlesOnly || army.InBattle)).ToArray();
        if (targets.Length == 0) return;
        var stopped = 0;
        var withdrawn = 0;
        var blocked = 0;
        var pending = 0;
        foreach (var army in targets)
        {
            // H/Stop is the player's explicit request to stop this fight. Keep the
            // simulation's internal Halt command non-destructive: planners and the
            // queue-only shortcut still use it without accidentally abandoning combat.
            if (army.InBattle)
            {
                var withdrawal = new WithdrawArmyFromBattleCommand { IssuerId = _campaign.Player.Id, ArmyId = army.Id };
                _campaign.Commands.Enqueue(withdrawal);
                _campaign.Commands.ApplyAll(_campaign);
                if (!withdrawal.Applied) { pending++; continue; }
                if (withdrawal.Withdrawn) withdrawn++; else blocked++;
                continue;
            }
            var command = new HaltArmyCommand { IssuerId = _campaign.Player.Id, ArmyId = army.Id };
            _campaign.Commands.Enqueue(command);
            _campaign.Commands.ApplyAll(_campaign);
            if (command.Halted) stopped++;
        }
        ShowSelectedArmies();
        if (pending > 0)
        {
            SetArmyFeedback(Tr("Order sent to the host. Awaiting confirmation."));
            return;
        }
        if (withdrawn > 0 || blocked > 0)
        {
            SetArmyFeedback(Loc.Format("Left battle: {0} · stopped: {1} · no retreat route: {2}", withdrawn, stopped, blocked));
            RefreshBattleDossier();
            return;
        }
        SetArmyFeedback(stopped == 0
            ? Simulation.Loc.Format(
                Simulation.Plural.Key("{0:N0} division was already standing still. They keep their plan.",
                    targets.Length), targets.Length)
            : Simulation.Loc.Format(
                Simulation.Plural.Key("{0:N0} division stopped where they stand.", stopped), stopped) + " " +
              Simulation.Loc.Get(IsTouchPrimaryUi ? "mobile.plan.still_on_plan" : "They are still on their plan - Ctrl+H takes them off it."));
    }

    private void DetachSelectedDivisions()
    {
        var targets = SelectedPlayerDivisions();
        if (targets.Length == 0) return;
        var taken = 0;
        foreach (var army in targets)
        {
            var command = new DetachArmyFromPlanCommand { IssuerId = _campaign.Player.Id, ArmyId = army.Id };
            _campaign.Commands.Enqueue(command);
            _campaign.Commands.ApplyAll(_campaign);
            if (command.Detached) taken++;
        }
        ShowSelectedArmies();
        SetArmyFeedback(taken == 0
            ? Simulation.Loc.Format(
                Simulation.Plural.Key("{0:N0} division was already under hand control.", targets.Length),
                targets.Length)
            : Simulation.Loc.Format(
                Simulation.Plural.Key("{0:N0} division taken off their plan.", taken), taken) + " " +
              Simulation.Loc.Get(IsTouchPrimaryUi ? "mobile.plan.off_plan" : "Nothing will move them but you, and the front no longer counts them - Shift+H hands them back."));
    }

    private void ReturnSelectedDivisionsToPlan()
    {
        var targets = SelectedPlayerDivisions();
        if (targets.Length == 0) return;
        foreach (var army in targets)
        {
            _campaign.Commands.Enqueue(new ReturnArmyToPlanCommand
            {
                IssuerId = _campaign.Player.Id, ArmyId = army.Id
            });
            _campaign.Commands.ApplyAll(_campaign);
        }
        ShowSelectedArmies();
        SetArmyFeedback(Simulation.Loc.Format(
                            Simulation.Plural.Key("{0:N0} division handed back to the plan.", targets.Length),
                            targets.Length) + " " +
                        Simulation.Loc.Get("They will hold the line until the operation orders them forward."));
    }

    /// <summary>
    /// Step the cohesion of the line the selection is standing on.
    ///
    /// One setting per plan rather than per formation, so this reads the line the first
    /// selected division is on and moves everybody on it together - which is what the
    /// setting means. A player who wants one division exempt takes that division off the
    /// plan, which is Ctrl+H and a different idea.
    /// </summary>
    private void CyclePlanCohesion()
    {
        var army = SelectedPlayerDivisions().FirstOrDefault(candidate => candidate.FrontLineId >= 0);
        if (army is null)
        {
            SetArmyFeedback(Tr("None of the selected divisions is on a drawn plan, so there is no cohesion to set."));
            return;
        }
        var line = _campaign.FrontLines.Find(candidate => candidate.Id == army.FrontLineId);
        if (line is null) return;

        var next = line.Cohesion switch
        {
            PlanCohesion.Flexible => PlanCohesion.Balanced,
            PlanCohesion.Balanced => PlanCohesion.Rigid,
            PlanCohesion.Rigid => PlanCohesion.Immobile,
            _ => PlanCohesion.Flexible
        };
        _campaign.Commands.Enqueue(new SetPlanCohesionCommand
        {
            IssuerId = _campaign.Player.Id,
            FrontLineId = line.Id,
            Cohesion = next
        });
        _campaign.Commands.ApplyAll(_campaign);
        SetArmyFeedback(Simulation.Loc.Format("Plan cohesion: {0}.", CohesionName(next)) + " " +
            Simulation.Loc.Get(next switch
            {
                PlanCohesion.Flexible => "Whoever is best, from anywhere on the line - it will close holes fast and its divisions will spend a lot of the war walking sideways.",
                PlanCohesion.Balanced => "The planner prefers a formation's neighbours. Right nearly always.",
                PlanCohesion.Rigid => "Only the next post along, and only when it is empty. Dispositions hold; a hole two provinces away stays open.",
                _ => "Nobody moves. Where they are put is where they stay, and the plan will not shuffle them."
            }));
    }

    /// <summary>Arm or disarm the railways for the next order.</summary>
    private void ToggleStrategicRedeployment()
    {
        if (!CanOrderFromStrip() || _armyStripMode != ArmyStripMode.Direct || StripDrawing) return;
        if (StripPointArmed) CancelArmyPointOrder(includeToolbar: true);
        _redeploymentArmed = !_redeploymentArmed;
        SetArmyFeedback(_redeploymentArmed
            ? Tr(IsTouchPrimaryUi ? "mobile.plan.rail_armed" : "Strategic redeployment armed: the next right-click rails the selection there through your own territory - about three times a marching pace, paid for in organisation. Ctrl+B again to cancel.")
            : Tr(IsTouchPrimaryUi ? "mobile.plan.rail_cancelled" : "Strategic redeployment cancelled. The next right-click is an ordinary march."));
    }

    /// <summary>
    /// Fold the selected formations into each other.
    ///
    /// The point is not a bigger division - it is fewer of them. Supply is charged per
    /// formation, so six divisions at a third strength eat like six and fight like two;
    /// consolidating makes them two that eat like two.
    /// </summary>
    private void ConsolidateSelectedDivisions()
    {
        if (!MayIssueArmyUiOrder()) return;
        var targets = SelectedPlayerDivisions();
        if (targets.Length < 2)
        {
            SetArmyFeedback(Tr("Select at least two formations of the same kind, standing together, to consolidate."));
            return;
        }
        var command = new ConsolidateArmiesCommand
        {
            IssuerId = _campaign.Player.Id,
            ArmyIds = targets.Select(army => army.Id).ToArray()
        };
        _campaign.Commands.Enqueue(command);
        _campaign.Commands.ApplyAll(_campaign);

        // The selection may have just lost members to the merge.
        _selectedArmies.RemoveAll(army => !_campaign.Armies.Contains(army));
        if (_selectedArmies.Count == 0)
        {
            ClearArmySelectionAndClose();
        }
        else
        {
            _selectedArmy = _selectedArmies[0];
            _globe.SelectArmies(_selectedArmies.Select(candidate => candidate.Id));
            ShowSelectedArmies();
        }
        SetArmyFeedback(command.Merged > 0
            ? Simulation.Loc.Format(
                Simulation.Plural.Key("{0:N0} formation folded in; {1:N0} men kept.", command.Merged),
                command.Merged, command.PersonnelKept) + " " +
              Simulation.Loc.Get("They are now in fewer divisions, which is fewer mouths for the supply network to reach.")
            : command.Refusal);
    }

    private void SetArmyFeedback(string text)
    {
        if (_armyCommandFeedback is not null) _armyCommandFeedback.Text = text;
    }

    private void SelectCurrentArmyGroup()
    {
        if (_selectedArmy is null || _selectedArmy.NationId != _campaign.Player.Id) return;
        var divisions = _selectedArmy.ArmyGroupId < 0
            ? new[] { _selectedArmy }
            : _campaign.Armies.Where(army => army.NationId == _campaign.Player.Id &&
                army.ArmyGroupId == _selectedArmy.ArmyGroupId).OrderBy(army => army.Id).ToArray();
        _selectedArmies.Clear();
        _selectedArmies.AddRange(divisions);
        _selectedArmy = divisions[0];
        _globe.SelectArmies(divisions.Select(army => army.Id));
        ShowSelectedArmies();
        SetArmyFeedback(Simulation.Loc.Format(
            Simulation.Plural.Key("Selected all {0:N0} division assigned to this headquarters.", divisions.Length),
            divisions.Length));
    }

    private void ClearArmySelectionAndClose()
    {
        _selectedArmy = null;
        _selectedArmies.Clear();
        _globe.SelectArmy(-1);
        SetArmyPanelVisible(false);
        _redeploymentArmed = false;
        _sidePanel.Visible = false;
        _openScreen = "";
        RefreshFormationBar();
    }

    private void SelectAllPlayerArmies()
    {
        OnArmiesBoxPicked(_campaign.Armies.Where(army => army.NationId == _campaign.Player.Id).ToArray());
    }

    private void AutoDeployFront()
    {
        var selected = _selectedArmies.Where(army => army.NationId == _campaign.Player.Id).Distinct().ToArray();
        var armies = (selected.Length > 0 ? selected : _campaign.Armies.Where(army => army.NationId == _campaign.Player.Id))
            .OrderByDescending(army => army.Power).ThenBy(army => army.Id).ToArray();
        if (armies.Length == 0) return;
        // Every war's stretch of our own front, not only the first war's: a country fighting an
        // alliance in two wars spreads the selection over both, and each division is told which
        // war its sector belongs to so the order does not snap it back to the nearest one.
        var player = _campaign.Player;
        var controllers = _campaign.ProvinceController;
        var sectorWar = new Dictionary<int, StrategicWar>();
        foreach (var candidate in _campaign.Wars)
        {
            if (candidate.Ended || !candidate.Involves(player.Id)) continue;
            foreach (var province in candidate.FriendlyFront(player.Id))
                if (controllers is not null && province < controllers.Length &&
                    controllers[province] == player.MapIndex) sectorWar.TryAdd(province, candidate);
        }
        var front = sectorWar.Keys.OrderBy(value => value).ToArray();
        var war = front.Length > 0 ? sectorWar[front[0]] : null;
        if (war is null || front.Length == 0)
        {
            ShowSelectedArmies();
            _sideBody.Text += "\n\nNo active land front is available for this country.";
            return;
        }
        _selectedArmies.Clear();
        _selectedArmies.AddRange(armies);
        _selectedArmy = armies[0];
        var spearheads = System.Math.Max(1, (int)System.MathF.Round(armies.Length * 0.12f));
        var advances = System.Math.Max(spearheads, (int)System.MathF.Round(armies.Length * 0.58f));
        var defenders = System.Math.Max(advances, (int)System.MathF.Round(armies.Length * 0.84f));
        for (var index = 0; index < armies.Length; index++)
        {
            var targetIndex = System.Math.Min(front.Length - 1,
                (int)System.MathF.Floor((index + 0.5f) / armies.Length * front.Length));
            var sector = sectorWar[front[targetIndex]];
            var order = index < spearheads ? ArmyOrder.Spearhead :
                index < advances ? ArmyOrder.AdvanceFront :
                index < defenders ? ArmyOrder.DefendFront : ArmyOrder.ReserveFront;
            _campaign.Commands.Enqueue(new SetArmyOrderCommand
            {
                IssuerId = _campaign.Player.Id,
                ArmyId = armies[index].Id,
                WarId = sector.Id,
                ObjectiveStateMapIndex = sector.ClaimedStateMapIndex,
                PreferredProvinceId = front[targetIndex],
                Order = order
            });
            _campaign.Commands.Enqueue(new SetArmyStanceCommand
            {
                IssuerId = _campaign.Player.Id,
                ArmyId = armies[index].Id,
                Stance = order == ArmyOrder.Spearhead ? ArmyStance.Aggressive :
                    order == ArmyOrder.DefendFront ? ArmyStance.Cautious : ArmyStance.Balanced
            });
            if (order == ArmyOrder.AdvanceFront || order == ArmyOrder.Spearhead)
                _campaign.Commands.Enqueue(new SetArmyPlanExecutionCommand
                {
                    IssuerId = _campaign.Player.Id,
                    ArmyId = armies[index].Id,
                    Active = false
                });
        }
        _campaign.Commands.ApplyAll(_campaign);
        _globe.SelectArmies(armies.Select(army => army.Id));
        ShowSelectedArmies();
    }

    /// <summary>
    /// Ctrl+X: halve what is selected. Several formations: the first half by strength stays
    /// selected and takes the next order, the rest stay where they are. One formation of two
    /// or more divisions is cut in two. A fleet is split by its own panel's rule.
    /// </summary>
    private void SplitSelectionInHalf()
    {
        var mine = SelectedPlayerDivisions();
        if (mine.Length >= 2)
        {
            var kept = mine.OrderByDescending(army => army.Divisions * army.Strength).ThenBy(army => army.Id)
                .Where((_, index) => index % 2 == 0).ToList();
            _selectedArmies.Clear();
            _selectedArmies.AddRange(kept);
            _selectedArmy = kept[0];
            _globe.SelectArmies(kept.Select(army => army.Id));
            ShowSelectedArmies();
            SetArmyFeedback(Simulation.Loc.Format("Split in half: {0:N0} formations selected, {1:N0} left where they stand.",
                kept.Count, mine.Length - kept.Count));
            return;
        }
        if (mine.Length == 1) { _selectedArmy = mine[0]; SplitSelectedArmy(); }
    }

    private void SplitSelectedArmy()
    {
        if (_selectedArmy is null || _selectedArmy.NationId != _campaign.Player.Id) return;
        var before = _campaign.Armies.Count;
        _campaign.Commands.Enqueue(new SplitArmyCommand
        {
            IssuerId = _campaign.Player.Id,
            ArmyId = _selectedArmy.Id
        });
        _campaign.Commands.ApplyAll(_campaign);
        var detached = _campaign.Armies.Count > before
            ? _campaign.Armies.OrderByDescending(army => army.Id).FirstOrDefault()
            : null;
        if (detached is not null)
        {
            _selectedArmies.Clear();
            _selectedArmies.Add(_selectedArmy);
            _selectedArmies.Add(detached);
            _globe.SelectArmies(_selectedArmies.Select(army => army.Id));
            ShowSelectedArmies();
            _sideBody.Text += "\n\n" + Simulation.Loc.Get("Split in two.");
        }
        else
        {
            ShowSelectedArmies();
            _sideBody.Text += "\n\nCannot split: at least two divisions and no active battle are required.";
        }
    }

    private void ShowSelectedArmyRegion()
    {
        if (_selectedArmy is null) return;
        _selectedState = _campaign.States.FirstOrDefault(state => state.MapIndex == _selectedArmy.StateMapIndex);
        _selectedProvinceId = _selectedArmy.ProvinceId;
        _selectedNation = _campaign.NationById(_selectedArmy.NationId);
        if (_selectedState is null || _selectedNation is null) return;
        // This is an inspector shortcut, not an army order. The dossier lives in the
        // generic side panel, so hand the corner over to it instead of hiding the
        // command tabs inside a still-visible army panel (which left a blank deck).
        var returnIds = (_selectedArmies.Count > 0 ? _selectedArmies : new List<Army> { _selectedArmy })
            .Where(army => army is not null).Select(army => army.Id).ToArray();
        var leadId = _selectedArmy.Id;
        OpenSelectedRegionDossier();
        _dossierReturnArmyIds = returnIds;
        _dossierReturnLeadId = leadId;
        if (_sideBackToOrders is not null) _sideBackToOrders.Visible = true;
    }

    /// <summary>Back from the region dossier to the orders of the divisions it was opened from.</summary>
    private void ReturnToArmyOrders()
    {
        var ids = _dossierReturnArmyIds;
        var leadId = _dossierReturnLeadId;
        ForgetDossierReturn();
        if (ids is null || _campaign is null) return;
        var armies = ids.Select(id => _campaign.Armies.FirstOrDefault(army => army.Id == id))
            .Where(army => ArmyInteraction.CanSelect(_campaign, army)).ToList();
        // Every one of them gone while the dossier was read - destroyed, merged, disbanded:
        // there are no orders to go back to, so the dossier simply closes.
        if (armies.Count == 0) { CloseSidePanel(); return; }
        _selectedArmies.Clear();
        _selectedArmies.AddRange(armies);
        _selectedArmy = armies.FirstOrDefault(army => army.Id == leadId) ?? armies[0];
        _globe.SelectArmies(armies.Select(army => army.Id));
        ShowSelectedArmies();
    }

    /// <summary>The dossier is showing something else now: the way back no longer leads anywhere.</summary>
    private void ForgetDossierReturn()
    {
        _dossierReturnArmyIds = null;
        _dossierReturnLeadId = -1;
        if (_sideBackToOrders is not null) _sideBackToOrders.Visible = false;
    }

    /// <summary>How tightly a plan is allowed to shuffle its divisions, in words.</summary>
    private static string CohesionName(PlanCohesion cohesion) => Simulation.Loc.Get(cohesion switch
    {
        PlanCohesion.Flexible => "Flexible",
        PlanCohesion.Balanced => "Balanced plan",
        PlanCohesion.Rigid => "Rigid",
        _ => "Static"
    });

    // The words themselves live with the orders, in Simulation/ArmyVocabulary.cs, so that
    // the map tooltip and this panel cannot disagree about what a division is doing.
    private static string OrderName(ArmyOrder order) => ArmyVocabulary.OrderName(order);

    private static string StanceName(ArmyStance stance) => ArmyVocabulary.StanceName(stance);

    private static bool IsOffensive(Army army) => ArmySelectionMetrics.Attacking(army);
}
