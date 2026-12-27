using System;
using System.IO;
using System.Collections.Generic;
using DealOrForce.Simulation.Controls;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // --verify-build --verify-placement-marks --verify-language russian --verify-build-output DIR
    // A real day-zero seat. Only the player's clicks can create or cancel orders.
    private async Task VerifyPlacementMarks(MainMenuScene menu)
    {
        SettingsCatalog.Store("language", Loc.Language);
        SettingsCatalog.Store("ui_shell", "new");
        menu.Call("ApplyMenuSetting", "language");
        await Wait(.25);
        if (!await ClickCampaignIdentity(menu.FindChild("NewCampaign", true, false) as Button, "Germany: New campaign")) return;
        await Wait(.5);
        var scenarios = menu.FindChild("ScenarioList", true, false);
        var card = scenarios?.FindChildren("*", "Button", true, false).OfType<Button>().SingleOrDefault(b =>
            b.HasMeta("scenario_id") && b.GetMeta("scenario_id").AsString() == "2024");
        if (!await ClickCampaignIdentity(card, "Germany: choose 2024")) return;
        if (!await ClickCampaignIdentity(menu.FindChild("StartSelectedScenario", true, false) as Button, "Germany: map")) return;
        var deadline = Time.GetTicksMsec() + 420_000;
        while (Time.GetTicksMsec() < deadline)
        {
            await Wait(.25);
            if (GetTree().CurrentScene is not DealOrForceGame game ||
                game.VerificationGlobe is not { IsMapPresentationReady: true } ||
                game.FindChild("PickerBeginButton", true, false) is not Button begin || !begin.IsVisibleInTree() ||
                game.FindChild("PickerCountrySearch", true, false) is not LineEdit search || !search.IsVisibleInTree()) continue;
            var world = game.VerificationWorld;
            var germany = world.NationByTag("DEU");
            search.Text = "DEU";
            search.EmitSignal(LineEdit.SignalName.TextChanged, search.Text);
            await Wait(.35);
            var row = game.FindChild("PickerCountryRow0", true, false) as Button;
            var correct = world.ScenarioId == "2024" && world.Date.Year == 2024 && germany is not null &&
                (row?.FindChild("PickerCountryTag", true, false) as Label)?.Text == "DEU";
            Check(correct, "DEU in 2024 country picker");
            if (!correct || !await ClickCampaignIdentity(row, "Germany: country row")) return;
            await Wait(.4);
            Check(game.VerificationPickerUsesNation(germany), "German territory highlighted on map");
            if (!await ClickCampaignIdentity(begin, "Germany: start")) return;
            await Wait(1.5);
            var active = world.Player == germany && germany.IsHuman && world.IsPaused &&
                world.ElapsedDays == 0 && !world.ObserverMode && game.IsNewShellActive;
            Check(active, $"Germany paused on first morning, shell={game.IsNewShellActive} player={world.Player?.Tag} day={world.ElapsedDays}");
            if (!active) { await Capture("germany-start-failed"); return; }
            await VerifyGermanPlacements(game, world, germany);
            return;
        }
        Check(false, "Germany picker timeout");
    }

    private async Task VerifyGermanPlacements(DealOrForceGame game, Campaign world, Nation player)
    {
        var viewport = game.GetViewport();
        var hours = world.ElapsedHours;
        Control Find(string name) => game.FindChild(name, true, false) as Control;
        bool Visible(string name) => Find(name)?.IsVisibleInTree() == true;
        bool Safe() => !game.VerificationConstructionPauseVisible && world.IsPaused && world.ElapsedHours == hours;
        async Task Reveal(Control target)
        {
            var item = target;
            for (Node node = target.GetParent(); node is not null; node = node.GetParent())
                if (node is ScrollContainer scroll) { scroll.EnsureControlVisible(item); item = scroll; }
            await Wait(.16);
        }
        void Press(Vector2 point)
        {
            viewport.PushInput(new InputEventMouseButton { Position = point, ButtonIndex = MouseButton.Left,
                ButtonMask = MouseButtonMask.Left, Pressed = true }, true);
            viewport.PushInput(new InputEventMouseButton { Position = point, ButtonIndex = MouseButton.Left, Pressed = false }, true);
        }
        async Task<bool> Click(Control target, string label)
        {
            if (target is null || !target.IsVisibleInTree() || target is BaseButton { Disabled: true })
            {
                Check(false, "Germany action missing, hidden or disabled: " + label);
                await Shot("missing-" + label);
                return false;
            }
            await Reveal(target);
            var point = target.GetGlobalTransformWithCanvas() * (target.Size * .5f);
            viewport.PushInput(new InputEventMouseMotion { Position = point }, true);
            var hit = viewport.GuiGetHoveredControl();
            var reached = hit == target || hit is not null && target.IsAncestorOf(hit);
            Check(reached, $"Germany action {label} at {point} hit={hit?.Name}");
            if (!reached) { await Shot("unreachable-" + label); return false; }
            Press(point);
            await Wait(.32);
            return true;
        }
        Task<bool> Tap(string name) => Click(Find(name), name);

        var globe = game.VerificationGlobe;
        var phone = Platform.GodotPlatformBridge.EmulatedPhone;
        const BuildingKind kind = BuildingKind.CivilianIndustry;
        var industry = BuildingCatalog.IdOf(kind);
        var infantry = HistoricalInfantry.Current(world).Id;
        var tool = "";
        var captures = 0;
        var baselineBuild = world.Construction.Count;
        var baselineTrain = world.Recruitment.Count;
        var startArmies = world.Armies.Count;
        Vector2 Screen(Vector2 local) => globe.GetGlobalTransformWithCanvas() * local;
        Rect2 OnMap(Control ui)
        {
            var transform = globe.GetGlobalTransformWithCanvas().AffineInverse() * ui.GetGlobalTransformWithCanvas();
            return transform * new Rect2(Vector2.Zero, ui.Size);
        }
        async Task Shot(string step)
        {
            var label = "marks-" + tool + "-" + step + "-" + Loc.Language;
            await Capture(label);
            var path = Path.Combine(_captureDirectory, "export-" + label + ".png");
            Check(File.Exists(path) && new FileInfo(path).Length > 0, "queue capture " + label);
            captures++;
            GD.Print($"PLACEMENT_SHOT path={path} camera={globe.DirectorViewNow} flat={globe.IsFlatMap} phone={phone} builds={world.Construction.Count} training={world.Recruitment.Count}");
        }
        string pausedQuote = "";
        async Task<bool> Open(bool recruitment, bool reopen = false)
        {
            if (recruitment)
            {
                if (!await Tap("ShellStat_Manpower") || !await Tap("RecruitmentCard_" + infantry)) return false;
                Check(game.VerificationRecruitmentChoice == (infantry, 1, MobilisationMode.Standard),
                    "DEU one standard infantry formation");
                if (reopen) pausedQuote = (Find("RecruitmentOrderPrice") as Label)?.Text ?? "";
                else await Shot("00-catalogue");
                return await Tap("RecruitmentOnMap");
            }
            if (!await Tap("ShellRail_Economy")) return false;
            var tab = Find("ShellEconomyBudgetTab")?.GetParent().GetChildren().OfType<Button>()
                .FirstOrDefault(b => b.Text == Loc.Get("shell.tab_build"));
            if (!await Click(tab, "economy-construction")) return false;
            var place = "ShellPlaceOnMap_" + industry;
            for (int i = 0; i < BuildingCatalog.All.Count() + 20 && !Visible(place); i++)
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if (Find(place) is { } action) await Reveal(action);
            if (!reopen) await Shot("00-catalogue");
            return await Tap(place);
        }
        async Task Framed(bool flat)
        {
            // Centre playable territory in the open part of the screen, clear of the tool.
            var occupied = OnMap(Find(tool)).End.X / globe.Size.X;
            var offset = Math.Clamp(occupied * .46f, .14f, .26f) * globe.Size.X / globe.Size.Y;
            game.VerificationContinuityView(flat, 51, 10.6f - offset * (flat ? 11.6f : 15f), flat ? 5.32f : 6.24f);
            await Wait(.48);
            Check(globe.IsFlatMap == flat, "DEU projection " + (flat ? "flat" : "globe"));
        }
        void Finger(int index, Vector2 at, bool down) => viewport.PushInput(
            new InputEventScreenTouch { Index = index, Position = at, Pressed = down }, true);
        void Drag(int index, Vector2 from, Vector2 to) => viewport.PushInput(
            new InputEventScreenDrag { Index = index, Position = to, Relative = to - from }, true);
        async Task MoveMap(Vector2 local, bool zoom)
        {
            var at = Screen(local);
            var start = globe.DirectorViewNow;
            var span = Vector2.Right * Math.Clamp(globe.Size.Y * .045f, 30f, 56f);
            viewport.PushInput(new InputEventMouseMotion { Position = at }, true);
            if (phone && zoom)
            {
                Finger(0, at - span, true);
                Finger(1, at + span, true);
                Drag(0, at - span, at - span * .8f);
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                Drag(1, at + span, at + span * .8f);
                Finger(1, at + span * .8f, false);
                Finger(0, at - span * .8f, false);
            }
            else if (phone)
            {
                Finger(0, at, true);
                Drag(0, at, at + span);
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                Finger(0, at + span, false);
            }
            else if (zoom)
            {
                viewport.PushInput(new InputEventMouseButton { Position = at, ButtonIndex = MouseButton.WheelDown,
                    Factor = 1, Pressed = true }, true);
                viewport.PushInput(new InputEventMouseButton { Position = at, ButtonIndex = MouseButton.WheelDown,
                    Factor = 1, Pressed = false }, true);
            }
            else
            {
                bool direct = ControlSchemeRules.ActiveMouseScheme == MouseControlScheme.DirectPan;
                var button = direct ? MouseButton.Left : MouseButton.Middle;
                var mask = direct ? MouseButtonMask.Left : MouseButtonMask.Middle;
                viewport.PushInput(new InputEventMouseButton { Position = at, ButtonIndex = button,
                    ButtonMask = mask, Pressed = true }, true);
                // A zero-duration synthetic throw creates a full-screen inertial fling in 2D.
                await Wait(.1);
                viewport.PushInput(new InputEventMouseMotion { Position = at + span, Relative = span, ButtonMask = mask }, true);
                viewport.PushInput(new InputEventMouseButton { Position = at + span, ButtonIndex = button, Pressed = false }, true);
            }
            await Wait(.65);
            var end = globe.DirectorViewNow;
            Check(MathF.Abs(zoom ? start.Distance - end.Distance : start.Longitude - end.Longitude) > .0001f,
                $"{tool} real {(zoom ? "zoom" : "pan")} from {start} to {end}");
        }


        // Compare both the model and the actual last draw to the orders in this
        // paused, initially empty day-zero queue. No tick has paid a site yet.
        async Task Inspect(string stage, bool recruit, int orders)
        {
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            var expected = recruit
                ? world.Recruitment.Where(o => o.NationId == player.Id).GroupBy(o => o.StateMapIndex)
                    .ToDictionary(g => g.Key, g => g.Sum(o => o.Count))
                : world.Construction.Where(o => o.NationId == player.Id).GroupBy(o => o.StateMapIndex)
                    .ToDictionary(g => g.Key, g => g.Count());
            var slots = ConstructionCost.WorkingSites(world, player);
            var active = recruit ? expected : world.Construction.Where(o => o.NationId == player.Id)
                .OrderBy(o => o.Id).Take(ConstructionQueue.FrozenForMoney(world, player) ? 0 : slots)
                .GroupBy(o => o.StateMapIndex).ToDictionary(g => g.Key, g => g.Count());
            var running = active.Values.Sum();
            var drawn = globe.DrawnPlacementQueueMarks.ToArray();
            var snapshot = PlacementQueueMark.Snapshot(world, recruit);
            var open = Visible(tool) && (recruit ? game.VerificationRecruitmentPrioritizesRegions
                : game.VerificationConstructionPrioritizesRegions);
            Check(open && Safe() && expected.Values.Sum() == orders && expected.Count == globe.PlacementQueueMarkCount &&
                expected.Count == drawn.Length && expected.Count == snapshot.Length &&
                drawn.Select(m => m.StateMapIndex).Distinct().Count() == drawn.Length &&
                (orders == 0 || globe.PlacementQueueRecruitment == recruit),
                $"{tool} {stage} queue={orders} states={expected.Count} draw={drawn.Length} badges={globe.PlacementQueueMarkCount}");
            if (orders > 0)
            {
                var legend = Find("PlacementQueueLegend") as Label;
                var text = Loc.Format(recruit ? "placement.queue.recruit" : "placement.queue.build", running, orders - running)
                    + "\n" + Loc.Get("placement.queue.key");
                Check(legend?.IsVisibleInTree() == true && legend.Text == text &&
                    viewport.GetVisibleRect().Grow(1).Encloses(legend.GetGlobalTransformWithCanvas() * new Rect2(Vector2.Zero, legend.Size)),
                    $"{tool} {stage} visible legend: {legend?.Text}");
            }
            else Check(!Visible("PlacementQueueLegend"), tool + " starts without another tool's legend");
            foreach (var m in drawn)
            {
                var state = m.StateMapIndex;
                var count = expected.GetValueOrDefault(state);
                var working = active.GetValueOrDefault(state);
                var waiting = count - working;
                var caption = working > 0 && waiting > 0 ? $"{working} +{waiting}" : count.ToString();
                var mark = snapshot.FirstOrDefault(b => b.StateMapIndex == state);
                var good = count > 0 && m.Active == working && m.Waiting == waiting && m.Text == caption &&
                    m.Progress == 0 && mark?.Total == count && mark.Types.Count == 1 &&
                    mark.Types[0].TypeId == (recruit ? infantry : industry) && mark.Types[0].Total == count;
                Check(good, $"{tool} {stage} region={state} active={m.Active} waiting={m.Waiting} label={m.Text} expected={caption}");
                if (mark is null) continue;
                var anchor = globe.VerificationQueueAnchor(mark.Latitude, mark.Longitude);
                var error = anchor?.DistanceTo(m.Anchor) ?? float.PositiveInfinity;
                var region = world.ProvinceMap.ProvinceToState[mark.ProvinceId];
                Check(region == state && (!recruit || mark.ProvinceId == RecruitmentSystem.DeploymentProvince(world, player.Id, state)) &&
                    error < 2 && m.Rect.Size.X > 0 && m.Rect.Size.Y > 0 &&
                    new Rect2(Vector2.Zero, globe.Size).Encloses(m.Rect) && open && !OnMap(Find(tool)).Intersects(m.Rect) &&
                    drawn.All(b => b.StateMapIndex == state || !b.Rect.Intersects(m.Rect)),
                    $"{tool} {stage} state={state} province={mark.ProvinceId} anchor={m.Anchor} driftPx={error:F2} rect={m.Rect}");
            }
            await Shot(stage);
        }

        // Candidate pixels are tested against the live country/region raster.
        // Prefer broad regions which give the overlay room above the anchor.
        List<(int State, Vector2 Point)> Targets(bool recruit)
        {
            var samples = new Dictionary<int, List<Vector2>>();
            var panel = OnMap(Find(tool)).Grow(16);
            for (float y = .23f; y <= .78f; y += .032f)
            for (float x = .42f; x <= .91f; x += .018f)
            {
                var point = new Vector2(x, y) * globe.Size;
                if (panel.HasPoint(point) || !globe.VerificationPickAt(point, out var pick) ||
                    pick.State?.NationMapIndex != player.MapIndex || LakeRegions.IsWaterState(pick.State)) continue;
                var id = pick.State.MapIndex;
                if (!samples.TryGetValue(id, out var hits)) samples.Add(id, hits = new());
                hits.Add(point);
            }
            var result = new List<(int State, Vector2 Point)>();
            foreach (var (id, hits) in samples.OrderByDescending(g => g.Value.Count))
            {
                var blocked = Refusal(recruit, id);
                if (blocked.Length > 0) { GD.Print($"PLACEMENT_SKIP region={id} reason={blocked}"); continue; }
                var centre = hits.Aggregate(Vector2.Zero, (sum, p) => sum + p) / hits.Count;
                result.Add((id, hits.OrderBy(p => p.DistanceSquaredTo(centre)).First()));
            }
            return result;
        }
        string Refusal(bool recruit, int state) => recruit
            ? RecruitmentSystem.Validate(world, player.Id, state, infantry, 1, false, MobilisationMode.Standard)
            : ConstructionAdmission.Refusal(world, player, world.StateByMapIndex(state), kind);

        (int State, Vector2 Point)? ThroughLabel()
        {
            var samples = new[] { .5f, .22f, .78f, .08f, .92f };
            foreach (var mark in globe.DrawnPlacementQueueMarks)
            foreach (var y in samples)
            foreach (var x in samples)
            {
                var p = mark.Rect.Position + mark.Rect.Size * new Vector2(x, y);
                if (globe.VerificationPickAt(p, out var pick) && pick.State?.MapIndex == mark.StateMapIndex)
                    return (mark.StateMapIndex, p);
            }
            return null;
        }


        async Task<bool> Place(bool recruit, (int State, Vector2 Point) target, bool through)
        {
            var (region, local) = target;
            var at = Screen(local);
            viewport.PushInput(new InputEventMouseMotion { Position = at }, true);
            await Wait(.22);
            var hit = viewport.GuiGetHoveredControl();
            var reason = Refusal(recruit, region);
            var overLabel = globe.DrawnPlacementQueueMarks.Any(m =>
                m.StateMapIndex == region && m.Rect.HasPoint(local));
            var clear = globe.VerificationPickAt(local, out var pick) && pick.State?.MapIndex == region &&
                !OnMap(Find(tool)).HasPoint(local) && reason.Length == 0 && (!through || overLabel);
            Check(clear, $"{tool} region={region} at={at} through={overLabel} hit={hit?.Name} refused={reason}");
            if (!clear) return false;
            if (through) await Shot("04-pointer-on-label");
            var beforeBuild = world.Construction.Count;
            var beforeTrain = world.Recruitment.Count;
            var previous = recruit ? world.Recruitment.Select(o => o.Id).ToHashSet()
                : world.Construction.Select(o => o.Id).ToHashSet();
            var oldNext = world.NextRecruitmentId;
            if (phone)
            {
                Finger(0, at, true);
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                Finger(0, at, false);
            }
            else Press(at);
            await Wait(.42);
            var deltaBuild = world.Construction.Count - beforeBuild;
            var deltaTrain = world.Recruitment.Count - beforeTrain;
            var added = recruit ? world.Recruitment.Where(o => !previous.Contains(o.Id) &&
                o.NationId == player.Id && o.StateMapIndex == region && o.TemplateId == infantry &&
                o.Count == 1 && o.Id == oldNext && o.Mode == MobilisationMode.Standard).Select(o => o.Id).ToArray()
                : world.Construction.Where(o => !previous.Contains(o.Id) && o.NationId == player.Id &&
                    o.StateMapIndex == region && o.Building == kind).Select(o => o.Id).ToArray();
            var ok = Visible(tool) && Safe() && added.Length == 1 && deltaBuild == (recruit ? 0 : 1) &&
                deltaTrain == (recruit ? 1 : 0) && world.NextRecruitmentId == oldNext + deltaTrain;
            GD.Print($"PLACEMENT_INPUT tool={tool} state={region} name={pick.State?.DisplayName} point={at} through={overLabel} touch={phone} builds={deltaBuild} trains={deltaTrain} ids={string.Join(",", added)}");
            Check(ok, $"{tool} one pointer action creates exactly one matching order");
            if (!ok) await Shot("dispatch-failed");
            return ok;
        }
        async Task Exercise(bool recruit)
        {
            tool = recruit ? "RecruitmentPlacement" : "ConstructionPlacement";
            if (!await Open(recruit)) return;
            if (!Visible(tool)) { Check(false, tool + " not open"); await Shot("missing-map"); return; }
            await Framed(recruit);
            await Inspect("01-empty", recruit, 0);
            var targets = Targets(recruit);
            Check(targets.Count >= 2, $"{tool} eligible DEU regions={targets.Count}");
            if (targets.Count < 2) return;
            if (!await Place(recruit, targets[0], false)) return;
            await Inspect("02-first", recruit, 1);
            if (!await Place(recruit, targets[1], false)) return;
            await Inspect("03-two-regions", recruit, 2);
            var repeat = ThroughLabel();
            if (repeat is null)
            {
                // A label can straddle a border at country scale. Reframe the same
                // real region, without moving the label or bypassing hit testing.
                foreach (var mark in PlacementQueueMark.Snapshot(world, recruit))
                {
                    game.VerificationContinuityView(false, mark.Latitude, mark.Longitude - 1.65f, 5.42f);
                    await Wait(.45);
                    repeat = ThroughLabel();
                    if (repeat is not null) break;
                }
            }
            Check(repeat.HasValue, tool + " label overlaps its own region at a clickable pixel");
            if (repeat is null || !await Place(recruit, repeat.Value, true)) return;
            await Framed(recruit);
            await Inspect("05-repeat", recruit, 3);
            var repeated = globe.DrawnPlacementQueueMarks.Any(m => m.StateMapIndex == repeat.Value.State &&
                m.Active + m.Waiting == 2);
            Check(repeated && globe.DrawnPlacementQueueMarks.Count == 2, $"{tool} two orders here, one elsewhere");
            if (!recruit)
            {
                // Three slots in the DEU 2024 start. A fourth site in the second
                // region must retain its active neighbour and show a waiting count.
                if (!await Place(false, targets[1], false)) return;
                await Inspect("05b-waiting", false, 4);
                var badges = globe.DrawnPlacementQueueMarks;
                Check(ConstructionCost.WorkingSites(world, player) == 3 && badges.Sum(m => m.Active) == 3 &&
                    badges.Sum(m => m.Waiting) == 1 && badges.Any(m => m.StateMapIndex == targets[1].State &&
                    m.Active > 0 && m.Waiting == 1 && m.Text == $"{m.Active} +1"),
                    "DEU fourth civilian industry in second region: three working, one visibly queued");
            }
            int total = recruit ? 3 : 4;
            var point = targets[0].Point;
            await MoveMap(point, false);
            await Inspect("06-pan", recruit, total);
            await MoveMap(point, true);
            await Inspect("07-zoom", recruit, total);
            await Framed(!recruit);
            await Inspect(recruit ? "08-globe" : "08-flat", recruit, total);
        }
        // Calm defaults archive foreign-only headlines. Only a dispatch addressed to the
        // player should be restored after placement. Neither entry starts an actual war.
        world.Chronicle.Record(world, "war_started", world.NationByTag("FRA").Id, world.NationByTag("ESP").Id);
        await Wait(.4);
        Check(!Visible("ShellNewspaperCard"), "Placement does not promote unrelated foreign news to a popup");
        world.Chronicle.Record(world, "war_started", world.NationByTag("FRA").Id, player.Id);
        for (var frame = 0; frame < 20 && !Visible("ShellNewspaperCard"); frame++) await Wait(.1);
        Check(Visible("ShellNewspaperCard"), "Placement starts with a live dispatch");
        foreach (var recruit in new[] { false, true })
        {
            await Exercise(recruit);
            Check(!Visible("ShellNewspaperCard"), tool + " keeps dispatch off the placement heading");
            if (!Visible(tool)) break;
            var before = (world.Construction.Count, world.Recruitment.Count, world.NextRecruitmentId, player.Treasury, player.ManpowerReserve);
            await AllianceReviewKey(Key.Escape);
            await Wait(.35);
            await Shot("09-escape");
            Check(Visible("ShellNewspaperCard"), tool + " restores dispatch on exit");
            var clean = Safe() && !Visible(tool) && !Visible("PlacementQueueLegend") &&
                !game.VerificationConstructionPrioritizesRegions && globe.PlacementQueueMarkCount == 0 &&
                globe.DrawnPlacementQueueMarks.Count == 0 && before ==
                    (world.Construction.Count, world.Recruitment.Count, world.NextRecruitmentId, player.Treasury, player.ManpowerReserve);
            Check(clean, tool + " Escape clears badges, keeps orders, neither pauses nor advances the day");
            if (!clean) break;
        }
        var build = world.Construction.Count - baselineBuild;
        var train = world.Recruitment.Count - baselineTrain;
        Check(Safe() && world.Armies.Count == startArmies && build == 4 && train == 3 && captures == 21,
            $"DEU day zero: orders construction={build} infantry={train} screenshots={captures}");
        // A fast mobile clock can park between stages on pause. The map must
        // show existing orders before the player queues anything else.
        if (Safe() && !world.MidStep && !Visible(tool))
        {
            world.AccessGate.EnterWrite();
            try
            {
                world.IsPaused = false;
                world.StepFor(0.001);
            }
            finally
            {
                world.IsPaused = true;
                world.AccessGate.ExitWrite();
            }
            Check(world.MidStep, "DEU clock parked after first simulation stage");
            var parked = (world.ElapsedHours, world.Random.State, world.Construction.Count, world.Recruitment.Count);
            foreach (var recruit in new[] { false, true })
            {
                tool = recruit ? "RecruitmentPlacement" : "ConstructionPlacement";
                if (!await Open(recruit, reopen: true) || !Visible(tool)) { Check(false, "Paused queue tool missing"); break; }
                await Framed(recruit);
                await Wait(.4);
                Check(world.MidStep && world.IsPaused && Visible("PlacementQueueLegend") &&
                    globe.PlacementQueueMarkCount > 0 && globe.DrawnPlacementQueueMarks.Count > 0 &&
                    parked == (world.ElapsedHours, world.Random.State, world.Construction.Count, world.Recruitment.Count),
                    tool + " shows existing orders on a paused partial step with no command or clock advance");
                if (recruit)
                {
                    var heading = Find("RecruitmentPlacementHeading") as Label;
                    var terms = Find("RecruitmentPlacementTerms") as Label;
                    Check(!string.IsNullOrWhiteSpace(pausedQuote) && heading?.IsVisibleInTree() == true &&
                        !string.IsNullOrWhiteSpace(heading.Text) && terms?.IsVisibleInTree() == true &&
                        terms.Text.Contains(pausedQuote, StringComparison.Ordinal),
                        "Paused recruitment retains the title and the displayed price, days and personnel");
                }
                await Shot("10-paused");
                await AllianceReviewKey(Key.Escape);
                await Wait(.35);
            }
            world.AccessGate.EnterWrite();
            try { world.FinishStep(); }
            finally { world.AccessGate.ExitWrite(); }
        }
        else Check(false, "Paused queue test could not start");
        GD.Print($"PLACEMENT_MARKS language={Loc.Language} canvas={globe.Size} phone={phone} construction={build} infantry={train} captures={captures} failures={_failures}");
    }
}

public sealed partial class GlobePresentation
{
    // Re-project the current region independently of the overlay's cached screen position.
    internal Vector2? VerificationQueueAnchor(float latitude, float longitude) => BadgeScreenPoint(latitude, longitude);
}
