using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // Opt-in branch of --verify-army-activity-only, run before its artificial
    // activity examples. No saves, no background time, no artificial provinces.
    private async Task VerifyArmyOrderBar(DealOrForceGame game)
    {
        if (System.Environment.GetEnvironmentVariable("DOF_VERIFY_ORDER_BAR") != "1") return;
        if (DisplayServer.GetName() == "headless")
        {
            Check(false, "army order verification needs a rendered viewport");
            return;
        }
        var c = game.VerificationWorld;
        if (int.TryParse(System.Environment.GetEnvironmentVariable("DOF_ORDER_WIDTH"), out var requested) && requested >= 1000)
        {
            GetTree().Root.Mode = Window.ModeEnum.Windowed;
            await Wait(.15);
            GetTree().Root.Size = new Vector2I(requested, requested < 1800 ? 720 : 1080);
            await Wait(.2);
        }
        game.VerificationPause();
        c.ConfigureSinglePlayer(c.NationByTag("CHN").Id);
        game.VerificationOrderObserver(false);
        CloseTourScreens(game);
        game.VerificationResetArmyOrdersPanel();
        if (!string.IsNullOrEmpty(System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE")))
        {
            Loc.Language = System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE");
            game.Call("RefreshLocalisedText");
        }
        if (System.Environment.GetEnvironmentVariable("DOF_ORDER_SHELL") is "new" or "classic")
        {
            SettingsCatalog.Store("ui_shell", System.Environment.GetEnvironmentVariable("DOF_ORDER_SHELL"));
            game.Call("ApplySetting", "ui_shell");
        }
        await Wait(.3);
        var touch = Platform.PlatformProfile.Current?.IsTouchPrimary == true;
        var viewport = game.GetViewport();
        var stamp = (touch ? "touch-" : "pc-") + Loc.Language + "-" + GetTree().Root.Size.X;
        GD.Print($"ORDER_ENV mode={GetTree().Root.Mode} viewport={viewport.GetVisibleRect().Size} touch={touch} shell={SettingsCatalog.Chosen("ui_shell")}");
        Check(GetTree().Root.Size.X == requested && game.IsNewShellActive == (System.Environment.GetEnvironmentVariable("DOF_ORDER_SHELL") == "new"),
            "requested window and shell were actually opened");
        var pending = new HashSet<string>
        {
            "select-first", "select-repeat", "select-multi", "select-replace", "roster", "cancel", "automatic", "draft-cancel",
            "draft-switch", "draft-clear", "direct", "confirm", "foreign", "observer",
            "mixed-pause", "mixed-resume", "role-AdvanceFront", "role-Spearhead", "blocked-pause", "mixed-restore"
        };
        pending.UnionWith(touch ? new[] { "pan", "pinch", "android-back" } : new[] { "tab", "enter", "escape", "plan-rmb" });
        void Covered(string branch, bool success, string description)
        {
            Check(success, description);
            if (success) pending.Remove(branch);
        }
        Check(!Platform.GodotPlatformBridge.EmulatedPhone || touch, "requested phone emulation really uses touch input");
        var map = c.ProvinceMap;
        var player = c.Player;
        bool Ours(int p) => p > 0 && p <= map.ProvinceCount && !map.IsWater(p) &&
            map.ProvinceToNation[p] == player.MapIndex && c.ProvinceController[p] == player.MapIndex;
        var own = c.Armies.Where(a => a.NationId == player.Id && !a.InBattle && a.EmbarkedFleetId < 0 &&
            a.Personnel > 0 && Ours(a.ProvinceId)).ToArray();
        var foreign = c.Armies.FirstOrDefault(a => a.NationId != player.Id && a.ProvinceId > 0);
        Check(c.IsPaused && own.Length >= 2 && foreign is not null, "paused campaign with own and foreign formations");
        if (!c.IsPaused || own.Length < 2 || foreign is null) return;

        // The pick under the pointer is authoritative. A coastal province's
        // geometric centre can be in water, so try other real neighbours.
        var choices = own.SelectMany(a => map.LandNeighbors[a.ProvinceId].Where(Ours)
                .Select(p => (Unit: a, Target: p)))
            .GroupBy(pair => pair.Target).OrderByDescending(group => group.Count());
        int target = -1;
        Army[] marchers = Array.Empty<Army>();
        var point = viewport.GetVisibleRect().Size * .5f;
        foreach (var group in choices.Take(20))
        {
            var centre = map.CenterOf(group.Key);
            game.VerificationContinuityView(false, centre.Latitude, centre.Longitude, 5.4f);
            if (!game.VerificationGlobe.VerificationPickAt(point, out var pick) || pick.ProvinceId != group.Key) continue;
            target = group.Key;
            marchers = group.Select(pair => pair.Unit).Distinct().Take(3).ToArray();
            break;
        }
        Check(target > 0, "a visible owned destination shares land borders with the selected units");
        if (target <= 0) return;
        var single = new[] { marchers[0] };
        var several = marchers.Length > 1 ? marchers : new[] { single[0], own.First(a => a != single[0]) };
        foreach (var unit in marchers)
        {
            unit.OrderKind = ArmyOrder.AdvanceFront;
            unit.PlanActive = true;
            unit.DirectOrder = false;
        }
        await Wait(.2);
        var orders = new List<ICampaignCommand>();
        var baseline = CampaignFingerprint.Of(c);
        Button ButtonNamed(string name) => game.FindChild(name, true, false) as Button;
        bool Shown(string name) => game.FindChild(name, true, false) is Control control && control.IsVisibleInTree();
        void NoOrders(string label)
        {
            Check(orders.Count == 0 && c.Commands.Count == 0 && CampaignFingerprint.Of(c) == baseline,
                label + " leaves campaign and queue untouched");
        }
        async Task KeyStroke(Key key)
        {
            viewport.PushInput(new InputEventKey { Keycode = key, PhysicalKeycode = key, Pressed = true }, true);
            viewport.PushInput(new InputEventKey { Keycode = key, PhysicalKeycode = key, Pressed = false }, true);
            await Wait(.15);
        }
        void Mouse(Vector2 pixel, MouseButton key, bool alt = false)
        {
            viewport.PushInput(new InputEventMouseButton { ButtonIndex = key, Position = pixel, Pressed = true, AltPressed = alt,
                ButtonMask = key == MouseButton.Right ? MouseButtonMask.Right : MouseButtonMask.Left }, true);
            viewport.PushInput(new InputEventMouseButton { ButtonIndex = key, Position = pixel, Pressed = false, AltPressed = alt }, true);
        }
        async Task<bool> Click(string name, bool disabled = false)
        {
            var button = ButtonNamed(name);
            var ready = button is not null && button.Disabled == disabled && button.IsVisibleInTree();
            Check(ready, name + (disabled ? " remains visible and disabled" : " is available"));
            if (!ready) return false;
            for (var p = button.GetParent(); p is not null; p = p.GetParent())
                if (p is ScrollContainer scroll) scroll.EnsureControlVisible(button);
            await Wait(.12);
            var centre = button.GetGlobalTransformWithCanvas() * (button.Size * .5f);
            viewport.PushInput(new InputEventMouseMotion { Position = centre }, true);
            var hit = viewport.GuiGetHoveredControl();
            var reached = hit == button || hit is not null && button.IsAncestorOf(hit);
            Check(reached, $"{name} reachable at {centre}, hit={hit?.Name}");
            if (!reached) return false;
            var ticks = Time.GetTicksUsec();
            Mouse(centre, MouseButton.Left);
            var sync = Time.GetTicksUsec() - ticks;
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            GD.Print($"ORDER_BAR_CLICK {stamp} button={name} sync_us={sync} draw_us={Time.GetTicksUsec() - ticks}");
            await Wait(.12);
            return true;
        }
        async Task Select(Army[] units, string label)
        {
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            var ticks = Time.GetTicksUsec();
            game.VerificationPickOrderUnits(units);
            var sync = Time.GetTicksUsec() - ticks;
            var bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            GD.Print($"ORDER_BAR_SELECTION {stamp} pass={label} count={units.Length} sync_us={sync} draw_us={Time.GetTicksUsec() - ticks} bytes={bytes}");
            await Wait(.16);
            Covered("select-" + label, game.VerificationOrderSelection(units) && Shown("PlanningBar") && Shown("ArmyTapOrder"),
                label + " displays the selected formations and orders");
        }
        async Task MapInput(bool right)
        {
            Check(game.VerificationGlobe.VerificationPickAt(point, out var actual) && actual.ProvinceId == target,
                $"map pointer still addresses {target}, actual={actual.ProvinceId}");
            if (touch)
            {
                viewport.PushInput(new InputEventScreenTouch { Index = 0, Position = point, Pressed = true }, true);
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                viewport.PushInput(new InputEventScreenTouch { Index = 0, Position = point, Pressed = false }, true);
            }
            else
            {
                viewport.PushInput(new InputEventMouseMotion { Position = point }, true);
                Mouse(point, right ? MouseButton.Right : MouseButton.Left);
            }
            await Wait(.35);
        }

        async Task AimAtTarget()
        {
            var centre = map.CenterOf(target);
            game.VerificationContinuityView(false, centre.Latitude, centre.Longitude, 5.4f);
            await Wait(.15);
            Check(game.VerificationGlobe.VerificationPickAt(point, out var actual) && actual.ProvinceId == target,
                "camera returned to the intended neighbouring province");
        }

        async Task TouchGestures()
        {
            if (game.VerificationOrderRosterShown && !await Click("ArmyStripRoster")) return;
            if (!await Click("ArmyTapOrder")) return;
            var input = game.VerificationGlobe.TouchAdapter;
            if (input is null || !input.IsSingleArmyOrder || !game.VerificationOrderArmed)
            {
                Check(false, "touch target is armed in both the order strip and touch adapter");
                return;
            }
            float pan = 0;
            int pinches = 0, zooms = 0, dispatches = 0;
            void Pan(Vector2 delta) => pan += delta.Length();
            void Pinch() => pinches++;
            void Zoom(Vector2 anchor, float direction, float scale) { if (MathF.Abs(scale - 1f) > .0001f) zooms++; }
            void Dispatch(Vector2 p) => dispatches++;
            void Finger(int index, Vector2 at, bool down) => viewport.PushInput(
                new InputEventScreenTouch { Index = index, Position = at, Pressed = down }, true);
            void Drag(int index, Vector2 from, Vector2 to) => viewport.PushInput(
                new InputEventScreenDrag { Index = index, Position = to, Relative = to - from }, true);
            input.PanRequested += Pan;
            input.PinchStarted += Pinch;
            input.ZoomRequested += Zoom;
            input.LongPressContextRequested += Dispatch;
            try
            {
                var span = Vector2.Right * MathF.Min(64f, point.X * .14f);
                Finger(0, point - span, true);
                Drag(0, point - span, point);
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                Drag(0, point, point + span);
                Finger(0, point + span, false);
                await Wait(.15);
                Covered("pan", pan > 0 && dispatches == 0 && input.IsSingleArmyOrder && game.VerificationOrderArmed,
                    "one finger pans the map without consuming the pending target");
                NoOrders("pan in target mode");

                Finger(0, point - span, true);
                Finger(1, point + span, true);
                Drag(0, point - span, point - span * 1.5f);
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                Drag(1, point + span, point + span * 1.5f);
                Finger(1, point + span * 1.5f, false);
                Finger(0, point - span * 1.5f, false);
                await Wait(.2);
                Covered("pinch", pinches == 1 && zooms > 0 && dispatches == 0 && input.IsSingleArmyOrder && game.VerificationOrderArmed,
                    "pinch reaches camera zoom and neither release consumes the target");
                NoOrders("pinch in target mode");
                GD.Print($"ORDER_BAR_GESTURES {stamp} pan_px={pan:F1} pinches={pinches} zooms={zooms} dispatches={dispatches}");

                // ApplicationExit.Ensure wires this signal to the game's real Back handler.
                GD.Print($"ORDER_BAR_BACK quit={GetTree().QuitOnGoBack} auto={GetTree().AutoAcceptQuit}");
                GetTree().Root.EmitSignal(Window.SignalName.GoBackRequested);
                await Wait(.3);
                Covered("android-back", !input.IsSingleArmyOrder && !game.VerificationOrderArmed &&
                    !ApplicationExit.Requested && Shown("ArmyTapOrder") && game.VerificationOrderSelection(new[] { several[1] }),
                    "window Back cancels the target and preserves the selected formation");
                NoOrders("Android Back");
            }
            finally
            {
                input.PanRequested -= Pan;
                input.PinchStarted -= Pinch;
                input.ZoomRequested -= Zoom;
                input.LongPressContextRequested -= Dispatch;
            }
            await AimAtTarget();
            if (!game.VerificationOrderRosterShown) await Click("ArmyStripRoster");
        }

        async Task<bool> StageDraft(string reason)
        {
            if (!game.VerificationOrderInPlan && !await Click("ArmyStripPlan")) return false;
            if (!await Click("ArmyDrawFront")) return false;
            var staged = game.VerificationOrderDraftBorder();
            await Wait(.15);
            var usable = staged && game.VerificationOrderDrawing && Shown("PlanDrawDone") && Shown("PlanDrawCancel");
            Check(usable, reason + " has a real shared border and visible accept/cancel actions");
            NoOrders(reason + " before confirmation");
            return usable;
        }

        // Wrap the existing command gate, including the observer's gate. Counting
        // the queue after ApplyAll would miss even a double submission.
        async Task CountSubmissions(Func<Task> run)
        {
            var prior = c.Commands.SubmitInterceptor;
            c.Commands.SubmitInterceptor = command =>
            {
                orders.Add(command);
                return prior?.Invoke(command) ?? false;
            };
            try { await run(); }
            finally { c.Commands.SubmitInterceptor = prior; }
        }

        // Only the paused verification world is used. Draw real lines on an existing
        // border, then drive every action under test through the visible strip.
        async Task VerifyMixedOrders()
        {
            var group = own.Where(u => !marchers.Contains(u) && u.FrontLineId < 0 && !u.DirectOrder &&
                !StaffReasons.SupplyHoldsAttack(c, u)).Take(3).ToArray();
            Check(group.Length == 3 && c.IsPaused && c.Commands.Count == 0, "three fresh supplied formations for mixed orders");
            if (group.Length != 3 || !c.IsPaused || c.Commands.Count != 0) return;
            var a = group[0];
            var b = group[1];
            var guard = group[2];
            var pair = new[] { a, b };
            var original = CampaignFingerprint.Of(c);
            var originalLines = c.FrontLines.ToArray();
            var nextLine = c.NextFrontLineId;
            Action Snapshot(Army unit)
            {
                var role = (unit.OrderKind, unit.StaffNote, unit.FrontLineId, unit.PlanActive, unit.SupportOnly, unit.DirectOrder, unit.CutOff);
                var post = (unit.AssignedWarId, unit.OrderStateMapIndex, unit.OrderProvinceId, unit.ObjectiveStateMapIndex, unit.OrderIssuedDay);
                var progress = (unit.MoveProgress, unit.OrderRouteSteps, unit.OrderStepsCompleted);
                var route = unit.Route.ToArray();
                var planned = unit.PlannedRoute.ToArray();
                return () =>
                {
                    (unit.OrderKind, unit.StaffNote, unit.FrontLineId, unit.PlanActive, unit.SupportOnly, unit.DirectOrder, unit.CutOff) = role;
                    (unit.AssignedWarId, unit.OrderStateMapIndex, unit.OrderProvinceId, unit.ObjectiveStateMapIndex, unit.OrderIssuedDay) = post;
                    (unit.MoveProgress, unit.OrderRouteSteps, unit.OrderStepsCompleted) = progress;
                    unit.Route.Clear(); unit.Route.AddRange(route);
                    unit.PlannedRoute.Clear(); unit.PlannedRoute.AddRange(planned);
                };
            }
            var restore = group.Select(Snapshot).ToArray();
            void Trace(string step)
            {
                var submitted = orders.Select(command => command switch
                {
                    SetArmyOrderCommand role => $"SetArmyOrderCommand(issuer={role.IssuerId},army={role.ArmyId},order={role.Order})",
                    SetArmyPlanExecutionCommand run => $"SetArmyPlanExecutionCommand(issuer={run.IssuerId},army={run.ArmyId},active={run.Active})",
                    _ => command.GetType().Name
                });
                GD.Print($"ORDER_BAR_MATRIX {stamp} step={step} A={a.Id} B={b.Id} C={guard.Id} foreign={foreign.Id} " +
                    $"lines={a.FrontLineId},{b.FrontLineId},{guard.FrontLineId} active={a.PlanActive},{b.PlanActive},{guard.PlanActive} " +
                    $"total={orders.Count} queued={c.Commands.Count} commands=[{string.Join(";", submitted)}]");
            }
            bool OnlyExecution(Army unit, bool active) => orders.Count == 1 && c.Commands.Count == 0 &&
                orders[0] is SetArmyPlanExecutionCommand cmd && cmd.ArmyId == unit.Id &&
                cmd.IssuerId == player.Id && cmd.Active == active;
            bool Selected(Army[] units) => game.VerificationOrderSelection(units) &&
                game.VerificationGlobe.VerificationArmyIdsMatch(units.Select(u => u.Id));
            bool SupplyVisible()
            {
                var label = game.VerificationPlanFeedback;
                var reason = StaffReasons.Label(c, b);
                var explanation = StaffReasons.Explain(c, b);
                GD.Print($"ORDER_BAR_SUPPLY {stamp} army={b.Id} label={label?.Text} tip={label?.TooltipText}");
                return StaffReasons.SupplyHoldsAttack(c, b) && label is not null && label.IsVisibleInTree() &&
                    label.Size.X > 0 && label.Size.Y > 0 && label.GetGlobalRect().Intersects(viewport.GetVisibleRect()) &&
                    reason.Length > 0 && label.Text.Contains(reason) && label.Text.Contains(b.Name) && explanation.Length > 0 && label.TooltipText.Contains(explanation);
            }
            try
            {
                int start = 0, goal = 0;
                for (int p = 1; p <= map.ProvinceCount; p++)
                {
                    if (!Ours(p)) continue;
                    var neighbour = c.NationById(BorderFronts.ForeignAt(c, player.Id, p));
                    if (neighbour is null || neighbour == player) continue;
                    goal = map.LandNeighbors[p].FirstOrDefault(n => c.ProvinceController[n] == neighbour.MapIndex);
                    if (goal > 0) { start = p; break; }
                }
                if (start == 0) { Check(false, "mixed fixture needs a land border"); return; }
                new DrawFrontLineCommand { IssuerId = player.Id, Kind = FrontLineKind.Defence,
                    ArmyIds = group.Select(u => u.Id).ToArray(), Provinces = new[] { start } }.Apply(c);
                new DrawFrontLineCommand { IssuerId = player.Id, Kind = FrontLineKind.Offensive,
                    ArmyIds = pair.Select(u => u.Id).ToArray(), Provinces = new[] { goal } }.Apply(c);
                var attack = BattlePlanning.LineFor(c, a);
                var defence = BattlePlanning.LineFor(c, guard);
                var guardActive = guard.PlanActive;
                bool LinesIntact() => attack is { Kind: FrontLineKind.Offensive } && defence is { Kind: FrontLineKind.Defence } &&
                    pair.All(u => BattlePlanning.LineFor(c, u) == attack && attack.ArmyIds.Contains(u.Id) &&
                        attack.Objectives.TryGetValue(u.Id, out var destination) && destination == goal) &&
                    attack.ArmyIds.Count == 2 && attack.ObjectiveSequence.SequenceEqual(new[] { goal }) &&
                    BattlePlanning.LineFor(c, guard) == defence && defence.ArmyIds.SequenceEqual(new[] { guard.Id }) &&
                    guard.OrderKind == ArmyOrder.DefendFront && guard.PlanActive == guardActive;
                if (!LinesIntact()) { Check(false, "two offensive members and a separate defensive member"); return; }
                a.OrderKind = b.OrderKind = ArmyOrder.Spearhead;
                new SetArmyPlanExecutionCommand { IssuerId = player.Id, ArmyId = a.Id, Active = true }.Apply(c);
                var mixed = group.Select(Snapshot).ToArray();
                var mixedHash = CampaignFingerprint.Of(c);
                foreach (var resume in new[] { false, true })
                {
                    var step = resume ? "mixed-resume" : "mixed-pause";
                    var button = resume ? "ArmyStripExecute" : "ArmyStripPause";
                    game.VerificationResetArmyOrdersPanel();
                    foreach (var reset in mixed) reset();
                    orders.Clear();
                    game.VerificationPickOrderUnits(group.Append(foreign).ToArray());
                    await Wait(.16);
                    if (!await Click("ArmyStripPlan")) return;
                    var prepared = Selected(group) && LinesIntact() && a.PlanActive && !b.PlanActive &&
                        ButtonNamed("ArmyStripExecute") is { Disabled: false } && ButtonNamed("ArmyStripPause") is { Disabled: false } &&
                        orders.Count == 0 && c.Commands.Count == 0 && CampaignFingerprint.Of(c) == mixedHash;
                    Check(prepared, step + " begins with the same mixed plan, owned units and two choices");
                    if (!resume) await Capture("order-bar-mixed-" + stamp);
                    if (!prepared || !await Click(button)) return;
                    Trace(step);
                    var correct = OnlyExecution(resume ? b : a, resume) && a.PlanActive == resume && b.PlanActive == resume &&
                        Selected(group) && LinesIntact() && game.VerificationOrderInPlan;
                    var after = CampaignFingerprint.Of(c);
                    orders.Clear();
                    if (!await Click(button, disabled: true)) return;
                    Trace(step + "-repeat");
                    Covered(step, correct && orders.Count == 0 && c.Commands.Count == 0 && Selected(group) && LinesIntact() &&
                        CampaignFingerprint.Of(c) == after, step + " affects only one eligible member and repeating is inert");
                }

                game.VerificationResetArmyOrdersPanel();
                foreach (var reset in mixed) reset();
                b.CutOff = true;
                orders.Clear();
                game.VerificationPickOrderUnits(pair.Append(foreign).ToArray());
                await Wait(.16);
                foreach (var role in new[] { ArmyOrder.AdvanceFront, ArmyOrder.Spearhead })
                {
                    var step = "role-" + role;
                    if (!await Click("ArmyStripAuto")) return;
                    var ready = Selected(pair) && a.PlanActive && !b.PlanActive && !StaffReasons.SupplyHoldsAttack(c, a) &&
                        StaffReasons.SupplyHoldsAttack(c, b) && orders.Count == 0;
                    if (!await Click("ArmyAuto" + role)) return;
                    Trace(step);
                    var assigned = ready && orders.Count == 3 && c.Commands.Count == 0 && Selected(pair) && LinesIntact() &&
                        pair.All(u => !u.PlanActive && u.OrderKind == role && orders.OfType<SetArmyOrderCommand>().Count(cmd =>
                            cmd.IssuerId == player.Id && cmd.ArmyId == u.Id && cmd.Order == role) == 1) &&
                        orders.OfType<SetArmyPlanExecutionCommand>().Count(cmd =>
                            cmd.IssuerId == player.Id && cmd.ArmyId == a.Id && !cmd.Active) == 1;
                    Check(assigned, step + " assigns both roles and pauses only the previously active member");
                    orders.Clear();
                    if (!await Click("ArmyStripPlan") || !await Click("ArmyStripExecute")) return;
                    Trace(step + "-start");
                    var started = OnlyExecution(a, true) && a.PlanActive && !b.PlanActive && Selected(pair) && LinesIntact() && SupplyVisible();
                    if (role == ArmyOrder.AdvanceFront) await Capture("order-bar-supply-" + stamp);
                    orders.Clear();
                    var after = CampaignFingerprint.Of(c);
                    if (!await Click("ArmyStripExecute")) return;
                    Trace(step + "-blocked");
                    Covered(step, assigned && started && orders.Count == 0 && c.Commands.Count == 0 && Selected(pair) &&
                        LinesIntact() && SupplyVisible() && CampaignFingerprint.Of(c) == after,
                        step + " starts only supplied units and explains a blocked repeat without resending");
                    if (!await Click("ArmyStripBack")) return;
                }
                a.CutOff = true;
                if (!await Click("ArmyStripPlan") || !await Click("ArmyStripPause")) return;
                Trace("blocked-pause");
                Covered("blocked-pause", StaffReasons.SupplyHoldsAttack(c, a) && OnlyExecution(a, false) &&
                    !a.PlanActive && !b.PlanActive && Selected(pair) && LinesIntact(), "a supply hold does not prevent pausing");
            }
            finally
            {
                game.VerificationResetArmyOrdersPanel();
                c.FrontLines.Clear();
                c.FrontLines.AddRange(originalLines);
                c.NextFrontLineId = nextLine;
                foreach (var reset in restore) reset();
                Covered("mixed-restore", c.Commands.Count == 0 && CampaignFingerprint.Of(c) == original,
                    "mixed orders restore the previous campaign and routes");
            }
        }

        await CountSubmissions(async () =>
        {
            await Select(single, "first");
            await Capture("order-bar-single-" + stamp);
            game.VerificationResetArmyOrdersPanel();
            await Wait(.15);
            await Select(single, "repeat");
            await Select(several, "multi");
            Check(game.VerificationPickedArmies(several), "the roster opens with exactly the selected divisions");
            Check(Shown("ArmyStripHalt") && Shown("ArmyStripPlan") && Shown("ArmyStripRoster"),
                "march, halt, plan and roster are accessible for several formations");
            game.VerificationDescribeChrome();
            Check(game.VerificationOrderGeometry(), "orders, map controls, roster and army list have separate usable areas");
            await Capture("order-bar-multi-" + stamp);
            if (!await Click("ArmyStripRoster")) return;
            game.VerificationRosterRefresh();
            Check(!game.VerificationOrderRosterShown && Shown("ArmyTapOrder") && game.VerificationOrderSelection(several),
                "a refresh keeps the roster dismissed and preserves the selection and action strip");
            await Capture("order-bar-collapsed-" + stamp);
            if (game.VerificationDrawerMode)
            {
                foreach (var panel in new[] { "Navigation", "Reports", "Layers", "Armies" })
                {
                    if (!await Click("ArmyOpen" + panel)) return;
                    Check(game.VerificationDrawerOpen(panel), "only the requested campaign group opens " + panel);
                    Check(game.VerificationOrderGeometry(), "the active toolbar stays usable beside " + panel);
                    await Capture("order-bar-" + panel.ToLowerInvariant() + "-" + stamp);
                    if (!await Click("ArmyOpen" + panel)) return;
                    Check(game.VerificationDrawerOpen("None"), "closing " + panel + " restores map focus");
                    NoOrders("opening and closing " + panel);
                }
            }
            if (!await Click("ArmyStripRoster")) return;
            await Capture("order-bar-roster-" + stamp);
            Check(game.VerificationOrderGeometry(), "the roster leaves orders and navigation unobstructed");
            Covered("roster", game.VerificationOrderRosterShown && game.VerificationOrderSelection(several), "roster restored");
            if (!await Click("ArmyTapOrder")) return;
            Check(game.VerificationOrderArmed, "target mode armed");
            await Capture("order-bar-target-" + stamp);
            if (!await Click("ArmyTapOrder")) return;
            Covered("cancel", !game.VerificationOrderArmed, "visible cancellation disarms the target");
            if (!await Click("ArmyTapOrder")) return;
            await Select(new[] { several[1] }, "replace");
            Check(!game.VerificationOrderArmed, "changing formation cancels the previous target");
            NoOrders("selection, roster and cancellation");

            if (touch) await TouchGestures();
            else if (ButtonNamed("ArmyTapOrder") is { } move)
            {
                move.GrabFocus();
                await KeyStroke(Key.Tab);
                Covered("tab", viewport.GuiGetFocusOwner() is { } next && next != move, "Tab advances focus");
                NoOrders("Tab");
                move.GrabFocus();
                int presses = 0;
                void Pressed() => presses++;
                move.Pressed += Pressed;
                try { await KeyStroke(Key.Enter); }
                finally { move.Pressed -= Pressed; }
                Covered("enter", presses == 1 && game.VerificationOrderArmed && !game.VerificationOrderInPlan,
                    "Enter activates the focused move button once");
                await KeyStroke(Key.Escape);
                Covered("escape", !game.VerificationOrderArmed && game.VerificationOrderSelection(new[] { several[1] }),
                    "Escape cancels the target without dropping selection");
                NoOrders("keyboard targeting");
            }

            if (!await Click("ArmyStripMore")) return;
            Check(Shown("ArmyStripRail") && Shown("ArmyStripDetach") && Shown("ArmyStripClearQueue") &&
                Shown("ArmyStripReturn") && Shown("ArmyStripCohesion") && Shown("ArmyStripSupport"), "all six secondary actions are named");
            await Capture("order-bar-extra-" + stamp);
            if (!await Click("ArmyStripBack")) return;
            NoOrders("secondary actions and back");
            if (!await Click("ArmyStripMore") || !await Click("ArmyStripSupport")) return;
            Check(game.VerificationOrderArmed, "support awaits a specific destination");
            if (game.VerificationOrderRosterShown && !await Click("ArmyStripRoster")) return;
            await AimAtTarget();
            await MapInput(false);
            NoOrders("support on a friendly province");
            if (game.VerificationOrderArmed && !await Click("ArmyTapOrder")) return;
            if (!await Click("ArmyStripAuto")) return;
            Covered("automatic", Shown("ArmyStripBack") && !Shown("ArmyTapOrder"), "automatic tools have a visible exit");
            if (!await Click("ArmyStripBack")) return;
            NoOrders("opening automatic tools and returning");
            if (!await Click("ArmyStripPlan")) return;
            Check(game.VerificationOrderInPlan && Shown("ArmyDrawFront") && Shown("ArmyDrawOffensive") &&
                Shown("ArmyStripExecute") && Shown("ArmyStripPause") && Shown("ArmyStripBack"), "plan tools and exit are exposed");
            await Capture("order-bar-plan-" + stamp);
            if (several[1].FrontLineId < 0)
            {
                if (!await Click("ArmyStripClear")) return;
                NoOrders("clear without a plan");
            }
            if (!touch)
            {
                await MapInput(right: true);
                Covered("plan-rmb", orders.Count == 0 && game.VerificationOrderInPlan, "RMB inside plan tools sends no march");
            }
            NoOrders("entering the plan editor and right-clicking without a drawing tool");
            if (!await StageDraft("draft cancellation")) return;
            await Capture("order-bar-draft-" + stamp);
            if (touch) await Click("PlanDrawCancel");
            else await KeyStroke(Key.Escape);
            Covered("draft-cancel", !game.VerificationOrderDrawing, "cancelling abandons the draft");
            if (game.VerificationOrderInPlan) await Click("ArmyStripBack");
            Check(!game.VerificationOrderInPlan && Shown("ArmyTapOrder"), "back to movement tools");
            NoOrders("plan editing and cancellation");

            if (!await StageDraft("selection replacement")) return;
            await Select(single, "replace-draft");
            Covered("draft-switch", !game.VerificationOrderDrawing && !game.VerificationOrderInPlan &&
                !Shown("PlanDrawDone") && game.VerificationOrderSelection(single), "switching units abandons a staged draft");
            NoOrders("switching units with a pending draft");
            if (!await StageDraft("deselection")) return;
            game.VerificationClearOrderUnits();
            await Wait(.15);
            Covered("draft-clear", !game.VerificationOrderDrawing && !game.VerificationOrderInPlan &&
                !Shown("PlanningBar") && game.VerificationOrderSelectionEmpty, "clearing selection discards a staged draft and its recipients");
            NoOrders("deselection with a pending draft");
            if (orders.Count != 0) return;
            if (game.VerificationDrawerMode)
            {
                Check(game.VerificationOrderChromeRestored(), "clearing a draft restores campaign navigation");
                bool classicDesk = game.VerificationSetOrderDesk(true);
                await Select(single, "close-check");
                if (classicDesk)
                {
                    if (!await Click("ArmyOpenReports")) return;
                    Check(game.VerificationOrderDeskVisible, "reports reopen a desk that was visible before selection");
                    if (!await Click("ArmyOpenReports")) return;
                    Check(!game.VerificationOrderDeskVisible, "the desk leaves the way clear for the current order");
                }
                if (!await Click("ArmyEndSelection")) return;
                Check(game.VerificationOrderChromeRestored() && game.VerificationOrderSelectionEmpty,
                    "the visible close action returns the map to normal controls");
                if (classicDesk)
                {
                    Check(game.VerificationOrderDeskVisible, "temporary coverage respects the player's open-desk preference");
                    game.VerificationSetOrderDesk(false);
                }
                NoOrders("closing selection on touch");
            }

            await Select(marchers, "direct");
            if (!await Click("ArmyStripPlan")) return;
            foreach (bool execute in new[] { false, true })
            {
                orders.Clear();
                if (!await Click(execute ? "ArmyStripExecute" : "ArmyStripPause")) return;
                var toggles = orders.OfType<SetArmyPlanExecutionCommand>().ToArray();
                var unique = orders.Count == marchers.Length && marchers.All(a => a.PlanActive == execute &&
                    toggles.Count(t => t.ArmyId == a.Id && t.Active == execute && t.IssuerId == player.Id) == 1);
                Check(unique, "each recipient toggles its plan once");
                GD.Print($"ORDER_BAR_EXECUTE active={execute} total={orders.Count} unique={unique}");
            }
            orders.Clear();
            if (!await Click("ArmyStripBack")) return;
            if (game.VerificationOrderRosterShown) await Click("ArmyStripRoster");
            await AimAtTarget();
            if (touch && !await Click("ArmyTapOrder")) return;
            Check(marchers.All(a => a.PlanActive && !a.DirectOrder), "plans still active before the direct order");
            await MapInput(right: !touch);
            var moves = orders.OfType<MoveArmyCommand>().ToArray();
            GD.Print($"ORDER_BAR_SUBMIT {stamp} target={target} expected={marchers.Length} total={orders.Count} " +
                $"types={string.Join(",", orders.Select(o => o.GetType().Name))} results={string.Join(",", moves.Select(m => m.Result))}");
            Covered("direct", orders.Count == marchers.Length && moves.Length == marchers.Length &&
                marchers.All(a => moves.Count(m => m.ArmyId == a.Id && m.IssuerId == player.Id &&
                    m.TargetProvinceId == target && !m.AppendWaypoint && !m.SupportAttack && m.Result == ArmyMoveResult.Issued) == 1),
                (touch ? "one map touch" : "one RMB release") + " sends exactly one march per selected formation");
            Check(!game.VerificationOrderArmed && marchers.All(a => a.DirectOrder && !a.PlanActive && a.OrderProvinceId == target),
                "direct movement supersedes active plans and disarms single-order input");
            await Capture("order-bar-direct-" + stamp);
        });

        game.VerificationResetArmyOrdersPanel();
        // Use a different formation. The earlier order case must start
        // with active plans, so confirmation is measured only afterwards.
        orders.Clear();
        baseline = CampaignFingerprint.Of(c);
        await CountSubmissions(async () =>
        {
            var assignee = own.FirstOrDefault(a => !marchers.Contains(a));
            if (assignee is null) { Check(false, "need a fresh formation for the plan confirmation"); return; }
            await Select(new[] { assignee }, "plan-confirm");
            if (!await StageDraft("confirmable plan") || orders.Count != 0) return;
            int nextId = c.NextFrontLineId;
            if (!await Click("PlanDrawDone")) return;
            var line = BattlePlanning.LineFor(c, assignee);
            var accepted = orders.Count == 1 && orders[0] is DrawFrontLineCommand draw &&
                draw.IssuerId == player.Id && draw.Kind == FrontLineKind.Defence && draw.Provinces.Count > 0 &&
                draw.ArmyIds.SequenceEqual(new[] { assignee.Id }) && line is { Kind: FrontLineKind.Defence } &&
                line.Id == nextId && line.ArmyIds.Contains(assignee.Id) && line.Provinces.Count > 0 &&
                !game.VerificationOrderDrawing && c.Commands.Count == 0 && CampaignFingerprint.Of(c) != baseline;
            Covered("confirm", accepted, "accepting one draft issues exactly one defence line and assigns the selected formation");
            GD.Print($"ORDER_BAR_CONFIRM {stamp} orders={orders.Count} army={assignee.Id} line={line?.Id} accepted={accepted}");
            await Capture("order-bar-confirmed-" + stamp);
        });
        game.VerificationResetArmyOrdersPanel();
        orders.Clear();
        await CountSubmissions(VerifyMixedOrders);
        game.VerificationResetArmyOrdersPanel();
        orders.Clear();
        baseline = CampaignFingerprint.Of(c);
        await CountSubmissions(async () =>
        {
            game.VerificationPickOrderUnits(new[] { foreign });
            await Wait(.12);
            Covered("foreign", !Shown("ArmyTapOrder") && !game.VerificationOrderArmed, "a foreign formation grants no orders");
            NoOrders("foreign selection");
        });
        game.VerificationOrderObserver(true);
        try
        {
            baseline = CampaignFingerprint.Of(c);
            await CountSubmissions(async () =>
            {
                game.VerificationOpenArmyOrdersPanel(single);
                await Wait(.2);
                Covered("observer", !Shown("ArmyTapOrder") && !game.VerificationOrderArmed, "observer has no active order strip");
                await Capture("order-bar-observer-" + stamp);
                if (!touch) await MapInput(right: true);
                NoOrders("observer inspection and desktop order attempt");
            });
        }
        finally
        {
            game.VerificationResetArmyOrdersPanel();
            game.VerificationOrderObserver(false);
        }
        if (pending.Count == 0 && _failures == 0 && own.Length >= 3)
        {
            orders.Clear();
            baseline = CampaignFingerprint.Of(c);
            await CountSubmissions(async () =>
            {
                await VerifyRosterChoice(game, own.Take(3).ToArray());
                var all = c.Armies.Where(a => a.NationId == player.Id).ToArray();
                if (all.Length < 120) { Check(false, "large roster needed"); return; }
                game.VerificationPickArmies(all);
                await Wait(.25);
                Check(game.VerificationPickedArmies(all), "a new selection opens the full roster without a second tap");
                await CheckEntireRoster(game, all);
                await Capture("order-bar-tail-" + stamp);
                game.VerificationResetArmyOrdersPanel();
            });
            NoOrders("subgroup selection, cancellation, application and language changes");
        }
        if (!touch)
        {
            pending.UnionWith(new[] { "split-rejected", "split-issued" });
            game.VerificationResetArmyOrdersPanel();
            orders.Clear();
            await CountSubmissions(async () =>
            {
                // Last, in this disposable paused world only. A single-division
                // formation would fall through to ordinary RMB instead of a split.
                var source = single[0];
                source.Divisions = MathF.Max(2f, source.Divisions);
                var initial = source.Divisions;
                var half = Simulation.Controls.QuickAmountRules.QuarterInteger((int)MathF.Floor(initial), 2);
                var count = c.Armies.Count;
                var route = source.Route.ToArray();
                baseline = CampaignFingerprint.Of(c);
                await Select(single, "split");
                if (game.VerificationOrderRosterShown && !await Click("ArmyStripRoster")) return;
                bool Selected(Army unit) => unit is not null && game.VerificationOrderSelection(new[] { unit }) &&
                    game.VerificationGlobe.VerificationArmyIdsMatch(new[] { unit.Id });
                async Task<bool> SplitAt(int province)
                {
                    if (!game.VerificationGlobe.VerificationPickAt(point, out var actual) || actual.ProvinceId != province)
                    {
                        Check(false, $"Alt+RMB expected province {province}, got {actual.ProvinceId}");
                        return false;
                    }
                    viewport.PushInput(new InputEventMouseMotion { Position = point }, true);
                    Mouse(point, MouseButton.Right, alt: true);
                    await Wait(.15);
                    if (!Shown("SplitMoveQuickAmount")) { Check(false, "Alt+RMB opens the split quantity popup"); return false; }
                    NoOrders("opening the split quantity popup");
                    await KeyStroke(Key.Enter);
                    Check(!Shown("SplitMoveQuickAmount"), "Enter closes the split quantity popup");
                    return true;
                }

                // A real neutral province with neither access nor an active war.
                int blocked = -1;
                foreach (var p in c.Armies.Where(a => a.NationId != player.Id).Select(a => a.ProvinceId)
                    .Where(p => p > 0 && p <= map.ProvinceCount && !map.IsWater(p)).Distinct().Take(80))
                {
                    var holder = c.Nations.FirstOrDefault(n => n.MapIndex == c.ProvinceController[p]);
                    if (holder is null || MilitaryAccess.CanEnter(c, player.Id, c.ProvinceController[p]) ||
                        Warfare.OpenWars(c).Any(w => !w.Ended && w.Opposes(player.Id, holder.Id))) continue;
                    var centre = map.CenterOf(p);
                    game.VerificationContinuityView(false, centre.Latitude, centre.Longitude, 5.4f);
                    if (!game.VerificationGlobe.VerificationPickAt(point, out var actual) || actual.ProvinceId != p) continue;
                    blocked = p;
                    break;
                }
                if (blocked < 0) { Check(false, "need a neutral province without military access"); return; }
                await Wait(.15);
                if (!await SplitAt(blocked)) return;
                bool intact = orders.Count == 0 && c.Commands.Count == 0 && c.Armies.Count == count &&
                    source.Divisions == initial && Selected(source) && source.Route.SequenceEqual(route) &&
                    source.OrderProvinceId == target && CampaignFingerprint.Of(c) == baseline;
                GD.Print($"ORDER_BAR_SPLIT {stamp} case=refused target={blocked} commands={orders.Count} " +
                    $"army_delta={c.Armies.Count - count} selected_source={Selected(source)} intact={intact}");
                Covered("split-rejected", intact, "refused split preserves the march, selection, unit count and world");
                if (!intact) return;

                await AimAtTarget();
                if (!await SplitAt(target)) return;
                var split = orders.FirstOrDefault() as SplitArmyCommand;
                var move = orders.ElementAtOrDefault(1) as MoveArmyCommand;
                var child = c.Armies.FirstOrDefault(a => a.Id == split?.CreatedArmyId);
                bool issued = orders.Count == 2 && c.Commands.Count == 0 && c.Armies.Count == count + 1 &&
                    split is not null && split.IssuerId == player.Id && split.ArmyId == source.Id && split.DetachDivisions == half &&
                    child is not null && child != source && child.Divisions == half && source.Divisions == initial - half &&
                    move is not null && move.ArmyId == child.Id && move.IssuerId == player.Id &&
                    move.TargetProvinceId == target && move.Result == ArmyMoveResult.Issued &&
                    child.OrderProvinceId == target && child.DirectOrder && Selected(child);
                GD.Print($"ORDER_BAR_SPLIT {stamp} case=valid target={target} commands={orders.Count} " +
                    $"army_delta={c.Armies.Count - count} child={child?.Id} selected_child={Selected(child)} issued={issued}");
                Covered("split-issued", issued, "one split and one march select exactly the new detachment");
            });
            game.VerificationResetArmyOrdersPanel();
        }
        if (pending.Count > 0) Check(false, "missing or failed order branches: " + string.Join(", ", pending.OrderBy(k => k)));
        GD.Print($"ORDER_BAR_COVERAGE {stamp} missing={pending.Count} failures={_failures} complete={pending.Count == 0 && _failures == 0}");
    }
}

public partial class DealOrForceGame
{
    internal bool VerificationDrawerMode => UseOrdersDrawers;
    internal bool VerificationSetOrderDesk(bool open)
    {
        if (IsNewShellActive) return false;
        SetDeskOpen(open);
        return true;
    }

    internal bool VerificationOrderDeskVisible => _deskPanel is { Visible: true } &&
        _deskOpen && _campaign.Settings.TryGetValue("desk.open", out var value) && value == "1";
    internal bool VerificationOrderChromeRestored()
    {
        if (!IsNewShellActive)
            return !_classicOrdersActive && !_orderTabs.IsVisibleInTree() && !OrdersVisible &&
                _hudNavigationPanel.IsVisibleInTree() && _mapControlsPanel.IsVisibleInTree() &&
                (_outliner.IsVisibleInTree() || _deskPanel is { Visible: true });
        var ctx = _shell.Context;
        return !_orderTabs.IsVisibleInTree() && !OrdersVisible && ctx.NavigationRoot.IsVisibleInTree() &&
            ctx.ReportsRoot.IsVisibleInTree() && ctx.LayersRoot.IsVisibleInTree() && ctx.ArmiesRoot.IsVisibleInTree();
    }

    internal bool VerificationDrawerOpen(string name)
    {
        if (!IsNewShellActive)
            return _classicOrdersActive && _ordersDrawer.ToString() == name && _planningBar.IsVisibleInTree() &&
                _hudNavigationPanel.IsVisibleInTree() == (name == "Navigation") &&
                (_outliner.IsVisibleInTree() || _deskPanel is { Visible: true }) == (name == "Reports") &&
                _mapControlsPanel.IsVisibleInTree() == (name == "Layers") &&
                _armyBar.IsVisibleInTree() == (name == "Armies");
        var ctx = _shell.Context;
        return _ordersDrawer.ToString() == name && ctx.NavigationRoot.IsVisibleInTree() == (name == "Navigation") &&
            ctx.ReportsRoot.IsVisibleInTree() == (name == "Reports") && ctx.LayersRoot.IsVisibleInTree() == (name == "Layers") &&
            ctx.ArmiesRoot.IsVisibleInTree() == (name == "Armies") && _planningBar.IsVisibleInTree();
    }

    internal bool VerificationOrderGeometry()
    {
        var visible = new List<Control> { _planningBar };
        if (_armyPanel.IsVisibleInTree()) visible.Add(_armyPanel);
        if (_orderTabs is not null && _orderTabs.IsVisibleInTree()) visible.Add(_orderTabs);
        if (IsNewShellActive)
        {
            foreach (var name in new[] { "ShellBottomStrip", "ShellMapBar", "ShellMinimap", "ShellAlertColumn", "ShellDatePlate", "ShellTouchModeBar" })
                if (_newShellRoot.FindChild(name, true, false) is Control ui && ui.IsVisibleInTree()) visible.Add(ui);
        }
        else
            foreach (var ui in new Control[] { _armyBar, _hudNavigationPanel, _alertListPanel, _mapControlsPanel, _outliner })
                if (ui is not null && ui.IsVisibleInTree()) visible.Add(ui);
        bool valid = true;
        var viewport = _hudLayer.GetGlobalRect();
        for (var i = 0; i < visible.Count; i++)
        {
            var a = visible[i];
            var r = a.GetGlobalRect();
            if (!viewport.Grow(1).Encloses(r)) { GD.Print($"ORDER_CLIP {a.Name} {r}"); valid = false; }
            for (var j = 0; j < i; j++)
            {
                var b = visible[j];
                if (!r.Intersects(b.GetGlobalRect())) continue;
                GD.Print($"ORDER_OVERLAP {a.Name} {r} {b.Name} {b.GetGlobalRect()}");
                valid = false;
            }
        }
        return valid;
    }

    internal void VerificationDescribeChrome()
    {
        GD.Print($"ORDER_CANVAS shell={IsNewShellActive} viewport={GetViewportRect()} HUD={_hudLayer.Size} window={GetTree().Root.Size} mode={GetTree().Root.Mode}");
        void Describe(Control root)
        {
            foreach (var node in root.GetChildren())
                if (node is Control c && c.IsVisibleInTree())
                    GD.Print($"ORDER_SPACE {root.Name} {c.Name} {c.GetGlobalRect()} min={c.GetCombinedMinimumSize()}");
        }
        Describe(_hudLayer);
        if (IsNewShellActive) Describe(_newShellRoot);
        Describe(_planningBar.GetChild<Control>(0));
    }
    internal void VerificationOrderObserver(bool watching) => SetObserverMode(watching);
    internal void VerificationClearOrderUnits() => ClearArmySelectionAndClose();
    internal bool VerificationOrderSelectionEmpty => _selectedArmy is null && _selectedArmies.Count == 0 && _stripRecipients.Count == 0;
    internal void VerificationPickOrderUnits(Army[] units)
    {
        if (units.Length == 1) OnArmyPicked(units[0]);
        else OnArmiesBoxPicked(units);
    }

    internal bool VerificationOrderSelection(Army[] units) => StripSelectionMatches() &&
        _selectedArmies.Select(a => a.Id).OrderBy(id => id).SequenceEqual(units.Select(a => a.Id).OrderBy(id => id));
    internal bool VerificationOrderRosterShown => _armyPanel.IsVisibleInTree();
    internal Label VerificationPlanFeedback => _drawFeedback;
    internal bool VerificationOrderInPlan => _armyStripMode == ArmyStripMode.Plan;
    internal bool VerificationOrderArmed => StripPointArmed || _globe.TouchAdapter?.IsSingleArmyOrder == true;
    internal bool VerificationOrderDrawing => StripDrawing || _planDraftReady || _borderDraft is not null;

    internal bool VerificationOrderDraftBorder()
    {
        if (_drawingKind != FrontLineKind.Defence) return false;
        var map = _campaign.ProvinceMap;
        var player = _campaign.Player;
        for (int p = 1; p <= map.ProvinceCount; p++)
        {
            if (map.ProvinceToNation[p] != player.MapIndex || BorderFronts.ForeignAt(_campaign, player.Id, p) < 0) continue;
            var centre = map.CenterOf(p);
            BeginBorderStroke(new GlobePick(player, _campaign.StateByMapIndex(map.ProvinceToState[p]), p,
                centre.Latitude, centre.Longitude), true, false, false);
            if (_borderDraft is null || _drawnProvinces.Count == 0) continue;
            StagePlanStroke();
            return _planDraftReady;
        }
        return false;
    }
}
