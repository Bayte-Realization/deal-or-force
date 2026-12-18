using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // --verify-build --verify-portugal-play --verify-language russian --verify-build-output DIR
    // A real day-zero seat. Only the player's clicks can create or cancel orders.
    private async Task VerifyPortugalPlay(MainMenuScene menu)
    {
        SettingsCatalog.Store("language", Loc.Language);
        SettingsCatalog.Store("ui_shell", "new");
        menu.Call("ApplyMenuSetting", "language");
        await Wait(.25);
        if (!await ClickCampaignIdentity(menu.FindChild("NewCampaign", true, false) as Button, "Portugal: New campaign")) return;
        await Wait(.5);
        var scenarios = menu.FindChild("ScenarioList", true, false);
        var card = scenarios?.FindChildren("*", "Button", true, false).OfType<Button>().SingleOrDefault(b =>
            b.HasMeta("scenario_id") && b.GetMeta("scenario_id").AsString() == "1619");
        if (!await ClickCampaignIdentity(card, "Portugal: choose 1619")) return;
        if (!await ClickCampaignIdentity(menu.FindChild("StartSelectedScenario", true, false) as Button, "Portugal: map")) return;
        var deadline = Time.GetTicksMsec() + 420_000;
        while (Time.GetTicksMsec() < deadline)
        {
            await Wait(.25);
            if (GetTree().CurrentScene is not DealOrForceGame game ||
                game.VerificationGlobe is not { IsMapPresentationReady: true } ||
                game.FindChild("PickerBeginButton", true, false) is not Button begin || !begin.IsVisibleInTree() ||
                game.FindChild("PickerCountrySearch", true, false) is not LineEdit search || !search.IsVisibleInTree()) continue;
            var world = game.VerificationWorld;
            var portugal = world.NationByTag("PRT");
            search.Text = "PRT";
            search.EmitSignal(LineEdit.SignalName.TextChanged, search.Text);
            await Wait(.35);
            var row = game.FindChild("PickerCountryRow0", true, false) as Button;
            var correct = world.ScenarioId == "1619" && world.Date.Year == 1619 && portugal is not null &&
                (row?.FindChild("PickerCountryTag", true, false) as Label)?.Text == "PRT";
            Check(correct, "PRT in 1619 country picker");
            if (!correct || !await ClickCampaignIdentity(row, "Portugal: country row")) return;
            await Wait(.4);
            Check(game.VerificationPickerUsesNation(portugal), "Portuguese territory highlighted on map");
            if (!await ClickCampaignIdentity(begin, "Portugal: start")) return;
            await Wait(1.5);
            var active = world.Player == portugal && portugal.IsHuman && world.IsPaused &&
                world.ElapsedDays == 0 && !world.ObserverMode && game.IsNewShellActive;
            Check(active, $"Portugal paused on first morning, shell={game.IsNewShellActive} player={world.Player?.Tag} day={world.ElapsedDays}");
            if (!active) { await Capture("portugal-start-failed"); return; }
            await PlayPortugalDayZero(game, world, portugal);
            return;
        }
        Check(false, "Portugal picker timeout");
    }

    private async Task PlayPortugalDayZero(DealOrForceGame game, Campaign world, Nation player)
    {
        var viewport = game.GetViewport();
        var hours = world.ElapsedHours;
        var random = world.Random.State;
        var opened = world.Recruitment.Count;
        var units = world.Armies.Count;
        var projects = world.Construction.Count;
        var cash = player.Treasury;
        var reserve = player.ManpowerReserve;
        var next = world.NextRecruitmentId;
        var snapshots = 0;
        Control Find(string name) => game.FindChild(name, true, false) as Control;
        bool Visible(string name) => Find(name)?.IsVisibleInTree() == true;
        bool Safe() => !game.VerificationConstructionPauseVisible && world.IsPaused && world.ElapsedHours == hours;
        bool Untouched() => player.Treasury == cash && player.ManpowerReserve == reserve &&
            world.NextRecruitmentId == next && world.Recruitment.Count == opened && world.Armies.Count == units;
        async Task Shot(string step)
        {
            var label = "portugal-" + step + "-" + Loc.Language;
            await Capture(label);
            var path = Path.Combine(_captureDirectory, "export-" + label + ".png");
            Check(File.Exists(path) && new FileInfo(path).Length > 0, "Portugal captured " + label);
            snapshots++;
            GD.Print(FormattableString.Invariant($"PORTUGAL_PLAY step={step} file={path} hours={world.ElapsedHours} cash={player.Treasury:R} reserve={player.ManpowerReserve:R} queue={world.Recruitment.Count} armies={world.Armies.Count} construction={world.Construction.Count} focus={viewport.GuiGetFocusOwner()?.Name}"));
        }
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
                Check(false, "Portugal action missing, hidden or disabled: " + label);
                await Shot("missing-" + label);
                return false;
            }
            await Reveal(target);
            var point = target.GetGlobalTransformWithCanvas() * (target.Size * .5f);
            viewport.PushInput(new InputEventMouseMotion { Position = point }, true);
            var hit = viewport.GuiGetHoveredControl();
            var reached = hit == target || hit is not null && target.IsAncestorOf(hit);
            Check(reached, $"Portugal action {label} at {point} hit={hit?.Name}");
            if (!reached) { await Shot("unreachable-" + label); return false; }
            Press(point);
            await Wait(.32);
            return true;
        }
        Task<bool> Tap(string name) => Click(Find(name), name);
        async Task Escape(string name)
        {
            await AllianceReviewKey(Key.Escape);
            await Wait(.18);
            var closed = !Visible(name) && Safe();
            Check(closed, "Portugal Escape closes " + name + " without opening Pause or running time");
            if (!closed) await Shot("escape-" + name);
        }
        async Task<bool> Book(string step)
        {
            if (!await Tap("RecruitmentTabService")) return false;
            var pool = ServicePool.Read(world, player);
            bool Shows(string name, long n) => Find("Service_service_pool_" + name) is Label l &&
                l.IsVisibleInTree() && l.Text == Fmt.PeopleExact(n);
            Check(ServicePool.Enabled(world) && Visible("RecruitmentPage_service") &&
                Shows("available", pool.Available) && Shows("eligible", pool.Eligible) &&
                Shows("serving", pool.Serving) && Shows("training", pool.Training) &&
                Shows("recovering", pool.Recovering) && Shows("captive", pool.Captive) &&
                Shows("headroom", pool.Headroom), "Portugal reserve book matches the live census " + step);
            GD.Print($"PORTUGAL_POOL step={step} eligible={pool.Eligible} free={pool.Available} serving={pool.Serving} training={pool.Training} recovering={pool.Recovering} captive={pool.Captive} room={pool.Headroom}");
            await Shot(step);
            return true;
        }

        async Task Recruit()
        {
            const string model = "pike_and_shot";
            const MobilisationMode mode = MobilisationMode.Standard;
            var troop = HistoricalInfantry.Current(world);
            var allowed = RecruitmentSystem.IsTemplateAvailable(world, player, model);
            var census = ServicePool.Read(world, player);
            Check(troop.Id == model && troop.RecruitmentPersonnel == 3000, "Portugal uses 3,000-person pike and shot");
            if (!await Tap("ShellStat_Manpower")) return;
            Check(Visible("RecruitmentPage_army"), "HUD manpower opens recruitment");
            if (!allowed)
            {
                var why = RecruitmentSystem.TemplateRefusal(world, player, model);
                var reason = (Find("RecruitmentOrderStatus") as Label)?.Text;
                Check(why.Length > 0 && (reason == why || reason == Loc.Get(why)) && Untouched(),
                    "unavailable pike and shot has a visible explanation: " + reason);
                await Shot("recruitment-refused");
                await Book("reserves");
                return;
            }
            if (!await Tap("RecruitmentCard_" + model)) return;
            var region = (Find("RecruitmentRegion") as OptionButton)?.GetSelectedId() ?? -1;
            var price = RecruitmentSystem.TotalBatchCost(world, player, troop, 1, mode, out var extra);
            var days = RecruitmentSystem.TrainingDaysOf(player, troop, mode);
            string Rule(int id) => RecruitmentSystem.Validate(world, player.Id, id, model, 1, false, mode);
            var refusal = Rule(region);
            var quote = (Find("RecruitmentOrderPrice") as Label)?.Text;
            var status = (Find("RecruitmentOrderStatus") as Label)?.Text;
            var name = Loc.Get(troop.Name);
            Check(game.VerificationRecruitmentChoice == (model, 1, mode) &&
                Find("RecruitmentCard_" + model) is Button b && b.Text.Contains(name) &&
                quote == Loc.Format("{0} · {1} days · {2:N0} recruits", Fmt.Money(price), days, troop.RecruitmentPersonnel) &&
                Find("RecruitmentServiceAfter") is Label after && after.IsVisibleInTree() &&
                after.Text == ServicePoolText.AfterOrder(census.Available, troop.RecruitmentPersonnel),
                "Portugal template, quoted people, time, price and remaining reserve");
            Check(Visible("RecruitmentOrderStatus") && Find("RecruitmentSubmit") is Button action &&
                action.Disabled == (refusal.Length > 0) && status == Loc.Get(refusal.Length == 0 ? "Ready to begin training." : refusal),
                "Portugal action and explanation match current admission: " + status);
            GD.Print(FormattableString.Invariant($"PORTUGAL_QUOTE model={model} name={name} region={region} price={price:R} missing_stock_cost={extra:R} days={days} status={status}"));
            await Shot("recruitment");
            if (!await Book("reserves") || !await Tap("RecruitmentServiceArmy")) return;
            Check(game.VerificationRecruitmentChoice == (model, 1, mode) &&
                (Find("RecruitmentRegion") as OptionButton)?.GetSelectedId() == region && Untouched(),
                "reserve book keeps template, region, posture and balances");
            if (game.VerificationRecruitmentChoice != (model, 1, mode) || !Untouched()) return;

            var paidRegion = region;
            var attempted = false;
            if (Find("RecruitmentOnMap") is Button { Disabled: false })
            {
                if (!await Tap("RecruitmentOnMap")) return;
                var panel = Find("RecruitmentPlacement");
                Check(panel?.IsVisibleInTree() == true && game.VerificationRecruitmentPrioritizesRegions && Untouched(),
                    "map preview prioritizes regions without spending");
                if (panel is null) return;
                game.VerificationContinuityView(false, player.CapitalLatitude, player.CapitalLongitude, 5.4f);
                await Wait(.35);
                var centre = viewport.GetVisibleRect().Size * .5f;
                ScenarioState target = null;
                var point = centre;
                // Lisbon can put the centre over water. Only try visible land belonging to the seat.
                foreach (var radius in new[] { 0, 14, 30, 52, 80, 110 })
                {
                    for (int d = 0; d < (radius == 0 ? 1 : 12); d++)
                    {
                        var test = centre + Vector2.Right.Rotated(d * MathF.PI / 6) * radius;
                        if (new Rect2(Vector2.Zero, panel.Size).HasPoint(panel.GetGlobalTransformWithCanvas().AffineInverse() * test))
                            continue;
                        var state = game.VerificationRecruitmentPickAt(test).State;
                        if (state?.NationMapIndex != player.MapIndex || LakeRegions.IsWaterState(state)) continue;
                        point = test;
                        target = state;
                        break;
                    }
                    if (target is not null) break;
                }
                Check(target is not null, "Portugal map exposes a land region near Lisbon");
                if (target is not null)
                {
                    viewport.PushInput(new InputEventMouseMotion { Position = point }, true);
                    await Wait(.35);
                    var mapReason = Rule(target.MapIndex);
                    var tip = (Find("RecruitmentPlacementPreview") as Label)?.Text ?? "";
                    var terms = (Find("RecruitmentPlacementTerms") as Label)?.Text ?? "";
                    var explained = tip.Contains(target.DisplayName) &&
                        tip.Contains(Loc.Get(mapReason.Length == 0 ? "Click to begin training here" : mapReason)) &&
                        tip.Contains(ServicePoolText.AfterOrder(census.Available, troop.RecruitmentPersonnel)) &&
                        terms.Contains(name) && terms.Contains(Fmt.Money(price));
                    Check(explained && Untouched(), "map displays service balance, region and legal quote: " + mapReason);
                    GD.Print($"PORTUGAL_MAP point={point} region={target.MapIndex} name={target.DisplayName} reason={mapReason} preview={tip.Replace('\n',' ')}");
                    await Shot("training-map");
                    if (explained && Untouched() && game.VerificationRecruitmentPickAt(point).State == target)
                    {
                        Press(point);
                        await Wait(.45);
                        if (mapReason.Length > 0)
                        {
                            Check(Untouched() && Find("RecruitmentPlacementFeedback") is Label feedback &&
                                feedback.Text == Loc.Get(mapReason), "refused map click explains why and charges nothing");
                            await Shot("map-refusal");
                        }
                        else { attempted = true; paidRegion = target.MapIndex; }
                    }
                }
                if (!await Tap("RecruitmentPlacementCatalogue")) return;
                Check(!Visible("RecruitmentPlacement") && Visible("RecruitmentPage_army") &&
                    game.VerificationRecruitmentChoice == (model, 1, mode), "map returns to same recruitment selection");
            }
            else Check(refusal.Length > 0 && !string.IsNullOrWhiteSpace(status), "disabled map option is explained");

            // A refused region must not suppress a legal order in the catalogue. Never repeat a paid click.
            if (!attempted && Untouched() && refusal.Length == 0)
            {
                if (!await Tap("RecruitmentSubmit")) return;
                attempted = true;
            }
            if (!attempted)
            {
                Check(Untouched() && refusal.Length > 0, "no training available, country unchanged");
                GD.Print($"PORTUGAL_TRAINING refused={refusal} cancelled=not_applicable");
                return;
            }
            var order = world.Recruitment.FirstOrDefault(o => o.Id == next && o.NationId == player.Id);
            var one = order is { Count: 1, TrainedDays: 0 } && order.TemplateId == model &&
                order.StateMapIndex == paidRegion && order.Mode == mode && order.DurationDays == days &&
                order.PersonnelPerDivision == troop.RecruitmentPersonnel && order.PaidCost == price &&
                world.Recruitment.Count == opened + 1 && world.NextRecruitmentId == next + 1;
            Check(one && world.Armies.Count == units && player.Treasury == cash - price &&
                player.ManpowerReserve == reserve - troop.RecruitmentPersonnel,
                "one accepted order, exact debit, no instant army");
            if (!one) { await Shot("unexpected-order"); return; }
            if (!await Book("reserves-training")) return;
            Check(ServicePool.Read(world, player).Training == census.Training + troop.RecruitmentPersonnel,
                "book counts the actual trainees");
            if (!await Tap("RecruitmentTabQueue")) return;
            var queue = Find("RecruitmentPage_queue");
            var regionName = world.StateByMapIndex(paidRegion)?.DisplayName ?? "";
            var progress = Loc.Format("{0}/{1} training days", 0, days);
            var labels = queue?.FindChildren("*", "Label", true, false).OfType<Label>().Where(l =>
                l.IsVisibleInTree() && l.Text.Contains(name) && l.Text.Contains(progress) && l.Text.Contains(regionName)).ToArray();
            if (labels?.Length != 1)
            {
                Check(false, "Portugal cannot uniquely identify its paid queue row");
                await Shot("queue-ambiguous");
                return;
            }
            var cancel = labels[0].GetParent().GetChildren().OfType<Button>().SingleOrDefault(b =>
                b.Text == Loc.Get("Cancel training") && b.IsVisibleInTree());
            if (cancel is not null) await Reveal(cancel);
            await Shot("training-queue");
            var paidCash = player.Treasury;
            if (!await Click(cancel, "cancel-training")) return;
            var refund = price * .75f;
            Check(world.Recruitment.Count == opened && world.Recruitment.All(o => o.Id != next) &&
                player.ManpowerReserve == reserve && player.Treasury == paidCash + refund &&
                world.Armies.Count == units && world.NextRecruitmentId == next + 1,
                "cancel the new order once, returning its people and 75% of the untrained batch price");
            GD.Print(FormattableString.Invariant($"PORTUGAL_TRAINING id={next} count=1 price={price:R} refunded={player.Treasury-paidCash:R} net_cost={cash-player.Treasury:R} people_returned={troop.RecruitmentPersonnel}"));
            if (!await Book("reserves-cancelled")) return;
            Check(ServicePool.Read(world, player).Training == census.Training, "training column returns to baseline");
        }

        async Task<bool> Construction()
        {
            if (!await Tap("ShellRail_Economy")) return false;
            if (!game.IsNewShellEconomyOpen) { Check(false, "Portugal economy opens"); return false; }
            var tab = Find("ShellEconomyBudgetTab")?.GetParent().GetChildren().OfType<Button>()
                .FirstOrDefault(b => b.Text == Loc.Get("shell.tab_build"));
            if (!await Click(tab, "economy-construction")) return false;
            Check(game.IsNewShellConstructionOpen && !game.IsNewShellEconomyOpen, "Portugal construction replaces economy");
            return game.IsNewShellConstructionOpen;
        }

        await Recruit();
        if (Visible("RecruitmentPlacement")) await Escape("RecruitmentPlacement");
        if (Visible("Recruitment")) await Escape("Recruitment");
        if (!Safe() || !await Construction()) return;
        const BuildingKind kind = BuildingKind.CivilianIndustry;
        var id = BuildingCatalog.IdOf(kind);
        var expected = Loc.Get("works.hand.CivilianIndustry.name");
        for (int i = 0; i < BuildingCatalog.All.Count() + 15 && !Visible("ShellBuildCard_" + id); i++)
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        var building = Find("ShellBuildCard_" + id);
        if (building is not null) await Reveal(building);
        var heading = building?.FindChildren("*", "Label", true, false).OfType<Label>()
            .FirstOrDefault(l => l.IsVisibleInTree() && l.Text == expected);
        Check(Loc.Has("works.hand.CivilianIndustry.name") && heading is not null &&
            BuildingEraPresentation.Definition(world, kind).Name == "works.hand.CivilianIndustry.name",
            "Portugal early goods manufactory is displayed in the actual catalogue");
        var selected = (Find("ShellConstructionRegionSelect") as OptionButton)?.GetSelectedId() ?? -1;
        var refusal = ConstructionAdmission.Refusal(world, player, world.StateByMapIndex(selected), kind);
        var build = Find("ShellBuildOne_" + id) as Button;
        Check(build is not null && build.Disabled == (refusal.Length > 0) &&
            (refusal.Length == 0 || !string.IsNullOrWhiteSpace(build.TooltipText)), "manufactory availability is explained: " + refusal);
        GD.Print($"PORTUGAL_BUILD title={heading?.Text} region={selected} action={build?.Text} refusal={refusal}");
        await Shot("construction");
        if (Find("ShellPlaceOnMap_" + id) is Button { Disabled: false } place)
        {
            if (!await Click(place, "manufactory-map")) return;
            var placement = Find("ConstructionPlacement");
            var titles = placement?.FindChildren("*", "Label", true, false).OfType<Label>()
                .Where(l => l.IsVisibleInTree()).Select(l => l.Text).ToArray() ?? Array.Empty<string>();
            Check(titles.Contains(Loc.Format("Place construction: {0}", expected)),
                "map placement keeps the manufactory name: " + titles.FirstOrDefault());
            await Shot("manufactory-map");
            await Escape("ConstructionPlacement");
            if (!Safe() || !await Construction()) return;
        }
        else Check(Find("ShellPlaceOnMap_" + id) is Button disabled && !string.IsNullOrWhiteSpace(disabled.TooltipText),
            "unavailable construction placement has an explanation");
        if (!await Tap("ShellBuildCat_Industry") || !await Tap("ShellBuildCat_All")) return;
        await Escape("ShellConstructionWorkspaceLayer");
        Check(!game.IsNewShellConstructionOpen && !game.IsNewShellEconomyOpen &&
            world.Construction.Count == projects && world.Armies.Count == units && world.Recruitment.Count == opened &&
            world.Random.State == random && world.Player == player && Safe(), "day-zero PRT returns to the map without extra orders or RNG draws");
        await Shot("return-to-map");
        GD.Print($"PORTUGAL_PLAY_COMPLETE shots={snapshots} failures={_failures}");
    }
}
