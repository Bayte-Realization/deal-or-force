using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // A presentation fixture in this verification process only. Never loads or writes a save.
    private Task VerifyArmyActivity(DealOrForceGame game)
    {
        if (System.Environment.GetEnvironmentVariable("DOF_VERIFY_MIXED_SELECTION") == "1")
            return VerifyMixedSelection(game);
        if (System.Environment.GetEnvironmentVariable("DOF_VERIFY_FIRST_SELECTION") == "1")
            return VerifyFirstArmySelection(game);
        if (System.Environment.GetEnvironmentVariable("DOF_VERIFY_ORDER_BAR") == "1")
            return VerifyArmyOrderBar(game);
        return VerifyArmyActivityPanel(game);
    }

    private async Task VerifyArmyActivityPanel(DealOrForceGame game)
    {
        await ConfigureVerificationWindow();
        var world = game.VerificationWorld;
        game.VerificationPause();
        game.VerificationOrderObserver(false);
        CloseTourScreens(game);
        var units = SetActivityFixture(world);
        Check(units.Length == 4, "army activity fixture has four actual formations");
        if (units.Length != 4) return;
        game.VerificationSelectPlayerCountry();
        SettingsCatalog.Store("ui_shell", System.Environment.GetEnvironmentVariable("DOF_ORDER_SHELL") == "classic"
            ? "classic" : "new");
        game.Call("ApplySetting", "ui_shell");
        await Wait(.35);
        // Run the real selection handlers before the four presentation checks warm the panel.
        if (System.Environment.GetEnvironmentVariable("DOF_TRACE_ARMY_PANEL") == "1" &&
            DisplayServer.GetName() != "headless")
        {
            game.VerificationPause();
            GetTree().Root.Size = new(1920, 1080);
            var own = world.Armies.Where(a => a.NationId == world.Player.Id).Take(120).ToArray();
            Check(own.Length == 120, "army pick fixture has 120 player formations");
            var first = true;
            foreach (var size in new[] { 1, 12, 60, 120 }.Where(n => n <= own.Length))
            for (var pass = 0; pass < 3; pass++)
            {
                if (!first) game.VerificationResetArmyOrdersPanel();
                await Wait(.15);
                var selection = own.Take(size).ToArray();
                var sample = new ArmyPickSample();
                var allocated = System.GC.GetAllocatedBytesForCurrentThread();
                var start = Time.GetTicksUsec();
                ArmyPickSample.Current = sample;
                try { game.VerificationPickArmies(selection); }
                finally { ArmyPickSample.Current = null; }
                var sync = Time.GetTicksUsec() - start;
                var bytes = System.GC.GetAllocatedBytesForCurrentThread() - allocated;
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePreDraw);
                var pre = Time.GetTicksUsec() - start;
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                var draw = Time.GetTicksUsec() - start;
                var phase = first ? "first" : pass == 0 ? "resize" : "repeat";
                first = false;
                GD.Print($"ARMY_PICK_TIME size={size} pass={pass} phase={phase} language={Loc.Language} sync_us={sync} wait_draw_us={pre-sync} render_us={draw-pre} draw_us={draw} bytes={bytes} {sample}");
                if (size == 1 && sample.Recorded > 0)
                    GD.Print($"ARMY_PICK_SINGLE pass={pass} {sample.SingleDetails(start, sync)}");
                Check(sample.ReadOk && game.VerificationPickedArmies(selection) &&
                    game.VerificationArmyOrdersVisible && !game.VerificationArmyBookPrepared,
                    $"army selection {size}/{pass} reaches map, roster and orders without preparing doctrines");
            }
            game.VerificationResetArmyOrdersPanel();
        }
        foreach (var language in new[] { "english", "russian" })
        {
            Loc.Language = language; game.Call("RefreshLocalisedText");
            foreach (var size in new[] { new Vector2I(1920, 1080), new Vector2I(1280, 720) })
            {
                GetTree().Root.Size = size;
                game.VerificationResetArmyOrdersPanel();
                await Wait(.22);
                var before = CampaignFingerprint.Of(world);
                if (size.X == 1280 && Platform.PlatformProfile.Current?.IsTouchPrimary == true &&
                    System.Environment.GetEnvironmentVariable("DOF_ORDER_SHELL") == "classic")
                    await VerifyTouchFigures(game, language);
                game.VerificationPickOrderUnits(units);
                await Wait(.2);
                await VerifyActivityRows(game, units, language + "-" + size.X);
                var label = game.FindChild("AssaultReadinessText", true, false) as Label;
                Check(label is not null && VisibleWithoutScroll(label) &&
                    label.Text.Contains(Loc.Format("Marching: {0:N0}", 1)) &&
                    label.Text.Contains(Loc.Format("Support fire only: {0:N0}", 1)) &&
                    label.Text.Contains(Loc.Format("Embarked: {0:N0}", 1)),
                    $"army activity summary in view {language} {size.X} at {label?.GetGlobalRect()}");
                Check(CampaignFingerprint.Of(world) == before,
                    "reading the army activity card changes no simulation state");
                await Capture("army-activity-" + language + "-" + size.X);
            }
        }
        GetTree().Root.Size = new(1920, 1080);
        if (System.Environment.GetEnvironmentVariable("DOF_TRACE_ARMY_PANEL") == "1" &&
            DisplayServer.GetName() != "headless")
        {
            game.VerificationPause();
            var own = world.Armies.Where(a => a.NationId == world.Player.Id).Take(120).ToArray();
            foreach (var size in new[] { 1, 12, 60, 120 }.Select(n => System.Math.Min(n, own.Length)).Distinct())
            for (var pass = 0; pass < 3; pass++)
            {
                game.VerificationResetArmyOrdersPanel();
                await Wait(.15);
                var selection = own.Take(size).ToArray();
                var start = Time.GetTicksUsec();
                var allocated = System.GC.GetAllocatedBytesForCurrentThread();
                game.VerificationOpenArmyOrdersPanel(selection);
                var sync = Time.GetTicksUsec() - start;
                var bytes = System.GC.GetAllocatedBytesForCurrentThread() - allocated;
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                var draw = Time.GetTicksUsec() - start;
                Check(game.VerificationArmyOrdersVisible && !game.VerificationArmyBookPrepared,
                    "actual army orders open without preparing the hidden doctrine book");
                GD.Print(System.FormattableString.Invariant($"ARMY_PANEL_TIME size={size} pass={pass} sync_us={sync} draw_us={draw} bytes={bytes}"));
            }
            game.VerificationOpenArmyDoctrines();
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            Check(game.VerificationDoctrineVisible, "army doctrine tab displays its controls");
            Check(game.VerificationArmyBookPrepared, "the army doctrine book still prepares when explicitly opened");
            game.VerificationResetArmyOrdersPanel();

            // End-to-end input checks live outside both timed series.
            if (own.Length == 120)
            {
                game.VerificationPickArmies(own);
                await Wait(.25);
                var last = own.OrderBy(a => a.Name, ArmyRosterNames.Instance).Last();
                await CheckEntireRoster(game, own);
                var row = game.VerificationRosterButton(last.Id);
                var scroll = row?.GetParent()?.GetParent()?.GetParent()?.GetParent() as ScrollContainer;
                Check(scroll is not null && row.IsVisibleInTree(), "120th formation has its own button and scroll path");
                if (scroll is not null)
                {
                    scroll.EnsureControlVisible(row);
                    await Wait(.15);
                    var bar = row.GetParent().FindChild("EquipmentBar_" + last.Id, false, false) as ProgressBar;
                    Check(bar is not null && bar.Size.X >= 30 && !bar.ShowPercentage &&
                        !string.IsNullOrEmpty(bar.TooltipText) && Mathf.IsEqualApprox((float)bar.Value, Mathf.Clamp(last.Equipment, 0f, 1f)),
                        "120th formation keeps equipment, value, tooltip and hit width");
                    Check(scroll.ScrollVertical > 0 && scroll.GetGlobalRect().Intersects(row.GetGlobalRect()),
                        "roster scroll reaches the last formation");
                    await Capture("army-roster-last");
                    var before = CampaignFingerprint.Of(world);
                    await PressRosterTarget(row, "last army roster row");
                    await Wait(.15);
                    Check(game.VerificationPickedArmies(new[] { last }) && game.VerificationArmyOrdersVisible &&
                        before == CampaignFingerprint.Of(world), "last formation opens its own orders without changing the world");
                    game.VerificationResetArmyOrdersPanel();
                }
                await VerifyArmyRosterUpdates(game, own.Take(3).ToArray());
                await VerifyRosterChoice(game, own.Take(3).ToArray());
            }
        }
    }

    private async Task VerifyTouchFigures(DealOrForceGame game, string language)
    {
        var top = game.FindChild("CampaignTopBar", true, false) as Control;
        var more = game.FindChild("HudMoreFigures", true, false) as Button;
        var drawer = game.FindChild("HudResourceDrawer", true, false) as Control;
        Check(top is not null && top.IsVisibleInTree() && top.Size.Y <= 108,
            $"classic touch figures in one line {language} {top?.GetGlobalRect()}");
        Check(more is not null && VisibleWithoutScroll(more) && more.Size.Y >= 44 && drawer is { Visible: false },
            $"extra figures have a visible touch target {language} {more?.GetGlobalRect()}");
        if (more is null || drawer is null || !more.IsVisibleInTree()) return;
        await PressRosterTarget(more, "more figures", screenTap: true);
        await Wait(.25);
        var cells = game.FindChildren("HudStat_*", "Control", true, false).Cast<Control>().ToArray();
        int extra = cells.Count(drawer.IsAncestorOf);
        Check(extra > 0 && more.Text == Loc.Format("hud.stats.more", extra) && VisibleWithoutScroll(drawer),
            $"extra figures stay open and fit {language} {drawer.GetGlobalRect()} extra={extra}");
        Check(cells.Length == 12 && cells.All(VisibleWithoutScroll) &&
            cells.All(a => cells.All(b => a == b || !a.GetGlobalRect().Intersects(b.GetGlobalRect()))),
            $"all twelve figures are readable {language} visible={cells.Count(VisibleWithoutScroll)} of {cells.Length}");
        await Capture("touch-figures-" + language);
        await PressRosterTarget(more, "close figures", screenTap: true);
        Check(!drawer.Visible, "one touch returns to the map");
    }

    private async Task CheckEntireRoster(DealOrForceGame game, Army[] own)
    {
        var world = game.VerificationWorld;
        var expected = CampaignFingerprint.Of(world);
        var seen = new System.Collections.Generic.HashSet<int>();
        var scroll = game.VerificationRosterScroll;
        int maximum = 0;
        var bar = scroll.GetVScrollBar();
        var max = Mathf.CeilToInt(bar.MaxValue - bar.Page);
        for (int y = 0; ; y += Mathf.Max(1, (int)bar.Page / 2))
        {
            scroll.ScrollVertical = System.Math.Min(y, max);
            await Wait(.08);
            int mounted = 0;
            foreach (var a in own)
            {
                var button = game.VerificationRosterButton(a.Id);
                if (button is null) continue;
                mounted++;
                if (button.IsVisibleInTree() && !button.Disabled && scroll.GetGlobalRect().Intersects(button.GetGlobalRect()))
                    seen.Add(a.Id);
            }
            maximum = System.Math.Max(maximum, mounted);
            if (y >= max || bar.Page < 1) break;
        }
        GD.Print($"ARMY_VIRTUAL rows={own.Length} seen={seen.Count} max_mounted={maximum} max_scroll={max} page={bar.Page}");
        Check(seen.SetEquals(own.Select(a => a.Id)) && maximum < own.Length && CampaignFingerprint.Of(world) == expected &&
            game.VerificationPickedArmies(own), "scroll exposes every selected division without commands or a truncated roster");
    }

    private static Army[] SetActivityFixture(Campaign world)
    {
        world.AccessGate.EnterWrite();
        try
        {
            world.FinishStep();
            world.ConfigureSinglePlayer(world.NationByTag("CHN").Id);
            world.IsPaused = true;
            var units = world.Armies.Where(a => a.NationId == world.Player.Id).Take(4).ToArray();
            if (units.Length < 4) return units;
            foreach (var unit in units)
            {
                unit.BattleId = -1; unit.EmbarkedFleetId = -1; unit.SupportOnly = false;
                unit.Route.Clear(); unit.OrderKind = ArmyOrder.AdvanceFront;
                unit.Organisation = .8f; unit.SupplyLevel = .8f; unit.PlanActive = true;
                unit.DirectOrder = false;
            }
            units[0].Route.Add(world.ProvinceMap.Neighbors[units[0].ProvinceId].First());
            units[1].SupportOnly = true;
            units[2].EmbarkedFleetId = 999;
            units[3].PlanActive = false; units[3].Planning = .42f;
            return units;
        }
        finally { world.AccessGate.ExitWrite(); }
    }

    private async Task VerifyActivityRows(DealOrForceGame game, Army[] units, string layout)
    {
        bool touch = Platform.PlatformProfile.Current?.IsTouchPrimary == true;
        async Task Open(string name)
        {
            var button = game.FindChild(name, true, false) as Button;
            await PressRosterTarget(button, name, touch);
            await Wait(.2);
        }
        if (!game.VerificationOrderRosterShown) await Open("ArmyStripRoster");
        string[] labels = { "army.workspace.march", "army.workspace.support", "At sea", "army.workspace.paused" };
        var viewport = game.VerificationRosterScroll.GetGlobalRect().Grow(1);
        for (int i = 0; i < units.Length; i++)
        {
            var label = game.FindChild("StaffReason_" + units[i].Id, true, false) as Label;
            Check(label is not null && label.IsVisibleInTree() && label.Text == Loc.Get(labels[i]) &&
                viewport.Encloses(label.GetGlobalRect()), $"activity in roster {layout} {labels[i]} found {label?.Text}");
        }
        await Capture("army-roles-" + layout);
        await Open("ArmyPageOrders");
        var roster = game.VerificationRosterScroll;
        Check(!roster.GetVScrollBar().Visible && units.All(u => game.VerificationRosterButton(u.Id) is { } row &&
            roster.GetGlobalRect().Grow(1).Encloses(row.GetGlobalRect())), "orders retain all four activity rows " + layout);
    }

    private async Task PressRosterTarget(Button button, string name, bool screenTap = false)
    {
        if (button is null || !button.IsVisibleInTree() || button.Disabled)
        {
            Check(false, "army input target is enabled: " + name);
            return;
        }
        if (!await EntireRosterButtonVisible(button)) return;
        if (!screenTap && button.GetWindow() != GetTree().Root)
        {
            await ClickCampaignIdentity(button, name);
            return;
        }
        var viewport = button.GetViewport();
        var root = GetTree().Root;
        // Embedded windows expose local layout coordinates. The actual input still
        // enters through the root, exactly as it does on the map beneath them.
        var point = button.GetGlobalTransformWithCanvas() * (button.Size * .5f);
        if (button.GetWindow() != root) point += button.GetWindow().Position;
        root.PushInput(new InputEventMouseMotion { Position = point }, true);
        var hit = viewport.GuiGetHoveredControl() == button;
        Check(hit, $"army input reaches {name} at {point} (hit={viewport.GuiGetHoveredControl()?.Name})");
        if (!hit) return; // Never send a click to a different control such as Move.
        if (!screenTap)
        {
            ClickBattleControl(button, name);
            return;
        }
        var windowPoint = root.GetFinalTransform() * point;
        // Queue both edges before the next draw. A 60 ms game timer can take
        // over half a second on a busy GPU and send a genuine hold instead.
        // CountryBriefVerification sends a separate, timed long press.
        Input.ParseInputEvent(new InputEventScreenTouch { Index = 0, Position = windowPoint, Pressed = true });
        Input.ParseInputEvent(new InputEventScreenTouch { Index = 0, Position = windowPoint, Pressed = false });
        await Wait(.15);
    }

    private async Task<bool> EntireRosterButtonVisible(Control button)
    {
        // A visible node can be clipped by the roster. Reveal it exactly as a user
        // scrolling the list would and require the complete target, not a sliver.
        for (var parent = button.GetParent(); parent is not null; parent = parent.GetParent())
        {
            if (parent is not ScrollContainer scroll) continue;
            scroll.EnsureControlVisible(button);
            await Wait(.08);
            var view = scroll.GetGlobalRect().Grow(1);
            var bounds = button.GetGlobalRect();
            var reachable = view.Encloses(bounds);
            Check(reachable, $"army target inside list {button.Name} row={bounds} scroll={view}");
            return reachable;
        }
        return true;
    }


    private async Task VerifyRosterChoice(DealOrForceGame game, Army[] units)
    {
        var world = game.VerificationWorld;
        var before = CampaignFingerprint.Of(world);
        var language = Loc.Language;
        Button Find(string name) => game.FindChild(name, true, false) as Button;
        Button Row(int index) => game.VerificationRosterButton(units[index].Id);
        async Task Press(Button button, string name)
        {
            Check(button is { Disabled: false } && button.IsVisibleInTree(), "roster active target " + name);
            if (button is null || !button.IsVisibleInTree() || button.Disabled) return;
            await PressRosterTarget(button, name);
            await Wait(.12);
        }
        async Task OpenList()
        {
            if (game.VerificationDrawerMode && !game.VerificationOrderRosterShown)
                await Press(Find("ArmyStripRoster"), "expand the list while keeping all recipients");
        }
        try
        {
            game.VerificationPickArmies(units);
            await Wait(.15);
            await OpenList();
            await Wait(.2);
            var begin = Find("ArmyChooseSeveral");
            var apply = Find("ArmyChooseApply");
            var cancel = Find("ArmyChooseCancel");
            Check(begin is not null && apply is not null && cancel is not null, "roster chooser controls exist");
            if (begin is null || apply is null || cancel is null) return;
            if (Platform.PlatformProfile.Current?.IsTouchPrimary == true)
            {
                var move = Find("ArmyTapOrder");
                Check(move is { Disabled: false } && move.IsVisibleInTree() &&
                    !move.GetGlobalRect().Intersects(begin.GetGlobalRect()), "touch order and subgroup have separate targets");
                var first = Row(0);
                var list = first?.GetParent()?.GetParent()?.GetParent()?.GetParent() as ScrollContainer;
                if (list is not null)
                {
                    list.ScrollVertical = 0;
                    await Wait(.1);
                    Check(list.GetGlobalRect().Grow(1).Encloses(first.GetGlobalRect()),
                        "first division is entirely visible at top of phone roster");
                }
                else Check(false, "phone roster has a scroll path");
                await PressRosterTarget(first, "single touch on first division", true);
                Check(game.VerificationPickedArmies(new[] { units[0] }) && game.VerificationRosterLead(units[0]),
                    "one real screen touch selects one division without Ctrl");
                game.VerificationPickArmies(units);
                await Wait(.25);
            }
            var point = Find("ArmyTapOrder");
            Check(point is { Disabled: false, FocusMode: Control.FocusModeEnum.All } && point.IsVisibleInTree() &&
                point.AccessibilityName == point.Text && !point.GetGlobalRect().Intersects(begin.GetGlobalRect()),
                "focusable point order and subgroup buttons have separate targets");
            if (point is null) return;
            await Press(point, "arm order for second-click cancellation");
            await OpenList();
            Check(game.VerificationPointTargetArmed && game.VerificationPickedArmies(units),
                "arming a point order preserves the selection");
            if (game.VerificationPointTargetArmed) await Press(point, "cancel armed order by second click");
            Check(!game.VerificationPointTargetArmed && game.VerificationPickedArmies(units),
                "second click cancels the target without issuing an order");
            if (Platform.PlatformProfile.Current?.IsTouchPrimary != true)
            {
                await Press(point, "arm desktop order before Escape");
                Check(game.VerificationDesktopPointHook && point.Text == Loc.Get("army.strip.cancel"),
                    "map hook and desktop cancellation prompt are active together");
                if (game.VerificationDesktopPointHook)
                {
                    Input.ParseInputEvent(new InputEventKey { Keycode = Key.Escape, Pressed = true });
                    await Wait(.08);
                    Input.ParseInputEvent(new InputEventKey { Keycode = Key.Escape, Pressed = false });
                    await Wait(.12);
                }
                Check(!game.VerificationPointTargetArmed && !game.VerificationDesktopPointHook &&
                    game.VerificationArmyOrdersVisible && game.VerificationPickedArmies(units),
                    "Escape cancels desktop targeting and leaves orders open");
            }
            await Press(point, "arm before subgroup");
            Check(game.VerificationPointTargetArmed, "an order is armed before entering the subgroup draft");
            await OpenList();
            await Press(begin, "open subgroup");
            Check(!point.IsVisibleInTree() && !game.VerificationPointTargetArmed && !game.VerificationDesktopPointHook,
                "subgroup draft disarms map targeting and hides the order button");
            if (game.VerificationDrawerMode)
                Check(game.VerificationSubgroupFocus(), "subgroup editing keeps other map panels folded");
            if (Platform.PlatformProfile.Current?.IsTouchPrimary != true)
            {
                var viewport = game.GetViewport();
                var spot = viewport.GetVisibleRect().Size / 2;
                viewport.PushInput(new InputEventMouseButton { ButtonIndex = MouseButton.Right, Position = spot, Pressed = true }, true);
                viewport.PushInput(new InputEventMouseButton { ButtonIndex = MouseButton.Right, Position = spot, Pressed = false }, true);
                await Wait(.12);
                Check(apply.IsVisibleInTree() && CampaignFingerprint.Of(world) == before,
                    "RMB during subgroup selection does not send an order");
            }
            Check(apply.Disabled && apply.IsVisibleInTree() && !Input.IsKeyPressed(Key.Ctrl), "empty subgroup cannot be applied");
            await Press(Row(1), "mark second");
            await Press(Row(1), "unmark second");
            Check(apply.Disabled && game.VerificationPickedArmies(units), "second tap unmarks without changing the map");
            await Press(Row(0), "mark first");
            await Press(cancel, "cancel subgroup");
            Check(point.IsVisibleInTree() && !game.VerificationPointTargetArmed && !game.VerificationDesktopPointHook &&
                point.Text == Loc.Get("army.strip.move"), "cancel restores the idle order button");
            Check(game.VerificationPickedArmies(units) && begin.IsVisibleInTree(), "cancel preserves all selected divisions");
            await Press(begin, "choose subgroup");
            await Press(Row(1), "choose second");
            await Press(Row(2), "choose third");
            Check(!apply.Disabled && game.VerificationPickedArmies(units), "pending subgroup leaves the selection intact");
            await Capture("army-subgroup");
            await Press(apply, "apply subgroup");
            Check(point.IsVisibleInTree() && !game.VerificationPointTargetArmed && !game.VerificationDesktopPointHook,
                "applying a subgroup restores only the idle order button");
            Check(game.VerificationPickedArmies(units.Skip(1).ToArray()) && game.VerificationRosterLead(units[1]),
                "apply replaces the map and panel selection with the two marked divisions");
            await Press(begin, "draft before external change");
            await Press(Row(1), "draft second");
            game.VerificationPickArmies(units);
            await Wait(.15);
            Check(begin.IsVisibleInTree() && !apply.IsVisibleInTree() && game.VerificationPickedArmies(units),
                "external selection discards stale marks");
            await Press(begin, "draft before language switch");
            Loc.Language = language == "english" ? "russian" : "english";
            game.Call("RefreshLocalisedText");
            await Wait(.15);
            Check(begin.IsVisibleInTree() && !apply.IsVisibleInTree() && begin.Text == Loc.Get("army.roster.choose"),
                "language switch discards the draft and relabels the control");
            Check(point.Text == Loc.Get("army.strip.move") && point.AccessibilityName == point.Text,
                "changing language refreshes the point order caption and accessibility name");
            Check(CampaignFingerprint.Of(world) == before, "subgroup selection issues no simulation orders");
        }
        finally
        {
            Loc.Language = language;
            game.Call("RefreshLocalisedText");
            game.VerificationResetArmyOrdersPanel();
        }
    }

    private async Task VerifyArmyRosterUpdates(DealOrForceGame game, Army[] original)
    {
        var world = game.VerificationWorld;
        var first = original[0]; var lead = original[1]; var tail = original[2];
        var survivors = original.Skip(1).ToArray();
        var before = CampaignFingerprint.Of(world);
        var language = Loc.Language;
        var equipment = lead.Equipment;
        var battle = lead.BattleId;
        var nation = tail.NationId;
        var savedColour = InterfaceSkin.Colour("combat.equipment");
        var errors = new System.Collections.Generic.List<string>();
        Button Row(Army a) => game.VerificationRosterButton(a.Id);
        ProgressBar Gauge() => Row(lead)?.GetParent()?.FindChild("EquipmentBar_" + lead.Id, false, false) as ProgressBar;
        Control Pip() => Row(lead)?.GetParent()?.FindChild("SupplyStatus_" + lead.Id, false, false) as Control;
        void Skin(string colour)
        {
            // LoadDirectory publishes the finished overlay, unlike a bare Merge.
            var folder = System.IO.Path.Combine(_captureDirectory, "army-skin-probe", "interface");
            System.IO.Directory.CreateDirectory(folder);
            var file = System.IO.Path.Combine(folder, "roster.json");
            var colours = new System.Collections.Generic.Dictionary<string, string> { ["combat.equipment"] = colour };
            System.IO.File.WriteAllText(file, System.Text.Json.JsonSerializer.Serialize(new { colours }));
            InterfaceSkin.LoadDirectory(folder, errors);
        }

        try
        {
            game.VerificationPickArmies(original);
            await Wait(.2);
            Check(Row(first) is { Flat: false } && Row(lead) is { Flat: true }, "roster marks the initial leader");
            try
            {
                Input.ParseInputEvent(new InputEventKey { Keycode = Key.Ctrl, Pressed = true });
                await Wait(.1);
                Check(Input.IsKeyPressed(Key.Ctrl), "Ctrl is held for the roster click");
                if (Row(first) is { } firstButton) await PressRosterTarget(firstButton, "Ctrl removes roster leader");
            }
            finally { Input.ParseInputEvent(new InputEventKey { Keycode = Key.Ctrl, Pressed = false }); }
            await Wait(.15);
            Check(!Input.IsKeyPressed(Key.Ctrl) && game.VerificationPickedArmies(survivors) &&
                game.VerificationRosterLead(lead) && Row(lead) is { Flat: false } && Row(first) is null,
                "Ctrl removal promotes the next division and synchronizes map and roster");
            if (Row(lead) is null || Gauge() is null) return;

            var oldTip = Gauge().TooltipText;
            lead.Equipment = equipment > .5f ? .17f : .89f;
            game.VerificationRosterRefresh();
            Check(Gauge() is { } changed && Mathf.IsEqualApprox((float)changed.Value, lead.Equipment) &&
                changed.TooltipText != oldTip, "equipment and its tooltip refresh on a paused day");
            lead.Equipment = equipment;
            game.VerificationRosterRefresh();
            Check(Gauge()?.TooltipText == oldTip, "equipment tooltip returns after replenishment");
            var oldLang = Gauge()?.TooltipText;
            Loc.Language = language == "english" ? "russian" : "english";
            game.Call("RefreshLocalisedText");
            Check(Gauge()?.TooltipText != oldLang && game.VerificationPickedArmies(survivors),
                "language switch updates tooltips without losing buttons");
            Loc.Language = language;
            game.Call("RefreshLocalisedText");

            var brush = Gauge()?.GetThemeStylebox("fill");
            Skin(savedColour == "#2baad3" ? "#41496a" : "#2baad3");
            game.VerificationRosterRefresh();
            Check(Gauge() is { } tinted && tinted.GetThemeStylebox("fill") != brush &&
                tinted.GetThemeStylebox("fill") == InstrumentMaterials.Meter("combat.equipment"),
                "skin change reaches equipment without reopening the panel");
            Skin(savedColour);
            game.VerificationRosterRefresh();
            Check(errors.Count == 0 && InterfaceSkin.Colour("combat.equipment") == savedColour,
                "roster equipment skin restores cleanly");

            lead.BattleId = 987654;
            game.VerificationRosterRefresh();
            Check(Pip() is Button { Disabled: false }, "battle status becomes a clickable button");
            var previous = Pip();
            lead.BattleId++;
            game.VerificationRosterRefresh();
            Check(Pip() is Button && Pip() != previous, "new battle ID replaces the previous click target");
            lead.BattleId = battle;
            game.VerificationRosterRefresh();
            Check(Pip() is Label, "leaving battle replaces the button with a status label");

            tail.NationId = world.NationByTag("POL").Id;
            game.VerificationRosterRefresh();
            Check(game.VerificationPickedArmies(new[] { lead }) && Row(tail) is null,
                "an ineligible nonleader leaves both map and roster");
            tail.NationId = nation;
            game.VerificationPickArmies(survivors);
            var position = world.Armies.IndexOf(lead);
            world.Armies.RemoveAt(position);
            try
            {
                game.VerificationRosterRefresh();
                Check(game.VerificationPickedArmies(new[] { tail }) && game.VerificationRosterLead(tail) && Row(lead) is null,
                    "removed division with intact nation is pruned and its successor remains selectable");
            }
            finally { world.Armies.Insert(position, lead); }
        }
        finally
        {
            lead.Equipment = equipment; lead.BattleId = battle; tail.NationId = nation;
            Loc.Language = language;
            if (InterfaceSkin.Colour("combat.equipment") != savedColour) Skin(savedColour);
            game.VerificationResetArmyOrdersPanel();
        }
        Check(CampaignFingerprint.Of(world) == before, "roster edge cases restore the campaign fingerprint");
    }
}

public partial class DealOrForceGame
{
    internal bool VerificationDesktopPointHook => _globe.IsDesktopArmyPointOrderArmed?.Invoke() == true;
    internal bool VerificationSubgroupFocus() =>
        _rosterChoiceSource is not null && !OrdersVisible && !_shell.Context.NavigationRoot.IsVisibleInTree() &&
        !_shell.Context.ReportsRoot.IsVisibleInTree() && !_shell.Context.ArmiesRoot.IsVisibleInTree() &&
        !_shell.Context.LayersRoot.IsVisibleInTree();
    internal bool VerificationPointTargetArmed => _desktopArmyPointOrderArmed ||
        _globe.TouchAdapter?.IsSingleArmyOrder == true || VerificationDesktopPointHook;
    internal void VerificationRosterRefresh() => RefreshArmyPanel();
    internal bool VerificationRosterLead(Army a) => ReferenceEquals(_selectedArmy, a);
    internal Button VerificationRosterButton(int id) => _armyRosterRows.TryGetValue(id, out var button) ? button : null;

    internal void VerificationPickArmies(Army[] armies)
    {
        if (armies.Length == 1) OnArmyPicked(armies[0]);
        else OnArmiesBoxPicked(armies);
    }

    internal ScrollContainer VerificationRosterScroll => _rosterScroll;
    internal bool VerificationPickedArmies(Army[] armies) =>
        _selectedArmies.SequenceEqual(armies) &&
        _rosterOrder.SequenceEqual(armies.OrderBy(a => a.Name, ArmyRosterNames.Instance)) &&
        _armyRosterRows.Count > 0 && _armyRosterRows.Count == _rosterEnd - _rosterStart &&
        _globe.VerificationArmyIdsMatch(armies.Select(army => army.Id)) &&
        _armyPanel.IsVisibleInTree() && _armyCommandTabs.IsVisibleInTree() &&
        (_rosterChoiceSource is not null
            ? _armyChooseCancel.IsVisibleInTree() && !_armyChooseCancel.Disabled
            : _armyTapOrder.IsVisibleInTree() && !_armyTapOrder.Disabled) &&
        _rosterOrder.Skip(_rosterStart).Take(_rosterEnd - _rosterStart)
            .All(a => _armyRosterRows.TryGetValue(a.Id, out var row) && row.IsVisibleInTree() && !row.Disabled);

    internal bool VerificationDoctrineVisible => _armyCommandTabs.CurrentTab == _armyDoctrineTab &&
        _armyDoctrineRows.IsVisibleInTree() && _armyDoctrineRows.GetChildCount() > 0;

    internal void VerificationResetArmyOrdersPanel()
    {
        ClearArmySelectionAndClose();
        _armyCommandTabs.CurrentTab = 0;
        _armyDoctrineDay = -1;
    }

    internal void VerificationOpenArmyOrdersPanel(Army[] units)
    {
        _selectedArmies.Clear();
        _selectedArmies.AddRange(units);
        _selectedArmy = units.FirstOrDefault();
        _globe.SelectArmies(units.Select(unit => unit.Id));
        ShowSelectedArmies();
    }

    internal bool VerificationArmyOrdersVisible => _armyPanel is { Visible: true } && _armyCommandTabs.CurrentTab == 0;
    internal bool VerificationArmyBookPrepared => _armyDoctrineDay >= 0;
}

public sealed partial class GlobePresentation
{
    internal bool VerificationArmyIdsMatch(System.Collections.Generic.IEnumerable<int> ids) =>
        _selectedArmyIds.SetEquals(ids);
}
