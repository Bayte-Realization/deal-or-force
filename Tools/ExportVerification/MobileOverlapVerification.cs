using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // DOF_EMULATE_PHONE=1, --windowed --resolution 1280x591 --rendering-method gl_compatibility
    // -- --verify-build --verify-mobile-overlap --verify-language english --verify-build-output DIR
    // The emulated logical canvas is fixed for the process. Repeat with DOF_EMULATE_PHONE=1280x720 for 16:9.
    private async Task VerifyMobileOverlap(MainMenuScene menu)
    {
        SettingsCatalog.Store("fresh_world_each_game", false);
        SettingsCatalog.Store("language", Loc.Language);
        SettingsCatalog.Store("ui_shell", "new");
        SettingsCatalog.Store("interface_scale", 1f);
        menu.Call("ApplyMenuSetting", "language");
        await Wait(.3);
        ((Button)menu.FindChild("NewCampaign", true, false)).EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(.6);
        var list = menu.FindChild("ScenarioList", true, false);
        var card = list.FindChildren("*", "Button", true, false).OfType<Button>().Single(b =>
            b.HasMeta("scenario_id") && b.GetMeta("scenario_id").AsString() == "2024");
        card.EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(.3);
        ((Button)menu.FindChild("StartSelectedScenario", true, false)).EmitSignal(BaseButton.SignalName.Pressed);
        var deadline = Time.GetTicksMsec() + 420_000;
        while (Time.GetTicksMsec() < deadline)
        {
            await Wait(.25);
            if (GetTree().CurrentScene is not DealOrForceGame game ||
                game.VerificationGlobe is not { IsMapPresentationReady: true } ||
                game.FindChild("PickerBeginButton", true, false) is not Button begin || !begin.IsVisibleInTree()) continue;
            var world = game.VerificationWorld;
            game.VerificationPickerSelect(world.NationByTag("RUS"));
            await Wait(.75);
            begin.EmitSignal(BaseButton.SignalName.Pressed);
            await Wait(1.5);
            if (world.ScenarioId != "2024" || world.Player is not { Tag: "RUS", IsHuman: true } ||
                !world.IsPaused || world.ElapsedDays != 0 || (IsInstanceValid(begin) && begin.IsVisibleInTree()))
            {
                Check(false, "mobile overlap requires a paused RUS 2024 start on day zero");
                return;
            }
            CloseTourScreens(game);
            game.VerificationResetArmyOrdersPanel();
            game.Call("ApplySetting", "ui_shell");
            game.Call("ApplySetting", "interface_scale");
            await Wait(.45);
            await VerifyMobileOrdersAndRegion(game);
            return;
        }
        Check(false, "2024 picker and map ready before timeout");
    }

    private async Task VerifyMobileOrdersAndRegion(DealOrForceGame game)
    {
        var world = game.VerificationWorld;
        var root = GetTree().Root;
        var view = game.GetViewport();
        // The shipping project can open fullscreen even when the CLI requested a window.
        // Change only this verification window, after startup settings have settled.
        var wide = new Vector2I(1280, 591);
        var standard = new Vector2I(1280, 720);
        var initial = Platform.GodotPlatformBridge.EmulatedCanvas == standard ? standard : wide;
        root.Mode = Window.ModeEnum.Windowed;
        await Wait(.25);
        root.Size = initial;
        await Wait(.45);
        // In Godot 4.8 a root ViewportTexture's width and height also include its
        // stretch transform (viewport.cpp). Read the same render buffer as Capture.
        async Task<Vector2I> RenderedSize()
        {
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            using var image = root.GetTexture().GetImage();
            return image.GetSize();
        }
        // Keep can trim one row when 1560x720 scales to 1280x590.77. Only in that case
        // fill the last row in the renderer, keeping the very same logical canvas.
        var aspect = root.ContentScaleAspect;
        var previousCanvas = view.GetVisibleRect().Size;
        var frame = await RenderedSize();
        GD.Print($"MOBILE_NATIVE client={root.Size} image={frame} texture_metrics=({root.GetTexture().GetWidth()}, {root.GetTexture().GetHeight()}) canvas={previousCanvas} aspect={aspect}");
        if (initial == wide && frame.X == wide.X && frame.Y == wide.Y - 1)
        {
            root.ContentScaleAspect = Window.ContentScaleAspectEnum.Ignore;
            await Wait(.25);
            frame = await RenderedSize();
            Check(view.GetVisibleRect().Size.IsEqualApprox(previousCanvas), "pixel rounding preserves the phone canvas");
        }
        GD.Print($"MOBILE_WINDOW mode={root.Mode} requested={initial} client={root.Size} frame={frame} canvas={view.GetVisibleRect().Size} aspect={root.ContentScaleAspect}");
        Check(root.Mode == Window.ModeEnum.Windowed && root.Size == initial && frame == initial,
            "window client and rendered frame match the requested phone resolution");
        var map = world.ProvinceMap;
        var player = world.Player;
        var units = world.Armies.Where(a => ArmyInteraction.CanSelect(world, a) &&
            a.Personnel > 0 && !a.InBattle && a.EmbarkedFleetId < 0 && a.ProvinceId > 0)
            .OrderBy(a => a.Id).Take(14).ToArray();
        var ready = Platform.PlatformProfile.Current?.IsTouchPrimary == true && InterfaceScale.CompactCanvas &&
            game.IsNewShellActive && game.VerificationDrawerMode && units.Length == 14;
        Check(ready, "compact touch shell, five order tabs and fourteen real divisions");
        if (!ready) return;
        var orders = world.Recruitment.Count;
        var unitIds = units.Select(a => a.Id).ToArray();
        Control Visible(string name) =>
            game.FindChild(name, true, false) is Control ui && ui.IsVisibleInTree() ? ui : null;
        Button Recruit() => Visible("WorkPanelFooterHost")?.FindChildren("*", "Button", true, false)
            .OfType<Button>().FirstOrDefault(b => b.IsVisibleInTree() && b.Text == Loc.Get("shell.btn_recruit"));
        bool Selected() => game.VerificationOrderSelection(units) && game.VerificationGlobe.VerificationArmyIdsMatch(unitIds);
        bool Reachable(Button b, float x = .5f)
        {
            if (b is null || b.Disabled || !b.IsVisibleInTree()) return false;
            var point = b.GetGlobalTransformWithCanvas() * (b.Size * new Vector2(x, .5f));
            view.PushInput(new InputEventMouseMotion { Position = point }, true);
            var hit = view.GuiGetHoveredControl();
            return hit == b || (hit is not null && b.IsAncestorOf(hit));
        }
        async Task<bool> Press(string name) => await ClickCampaignIdentity(Visible(name) as Button, name);

        // These are the map indices of RU-LIP and RU-TAM on the 2024 map. Use the same handlers
        // as a region pick and a box selection. Never force panel visibility or simulate deployments.
        async Task OpenRegion(int index)
        {
            var state = world.StateByMapIndex(index);
            var province = Enumerable.Range(1, map.ProvinceCount).First(p => map.ProvinceToState[p] == index &&
                map.ProvinceToNation[p] == player.MapIndex && !map.IsWater(p));
            var pos = map.CenterOf(province);
            game.VerificationContinuityView(false, pos.Latitude, pos.Longitude, 5.4f);
            game.VerificationInspectPick(new GlobePick(player, state, province, pos.Latitude, pos.Longitude));
            await Wait(.35);
            Check(Visible("ShellWorkPanel")?.FindChildren("*", "Label", true, false).OfType<Label>()
                .Any(l => l.IsVisibleInTree() && l.Text == state.DisplayName) == true, "opened " + state.DisplayName);
        }

        async Task Inspect(string stage)
        {
            await Wait(.25);
            await Capture("mobile-overlap-" + stage);
            if (stage == "more" || stage == "navigation")
            {
                if (_captureDirectory.Length > 0)
                {
                    using var saved = Image.LoadFromFile(System.IO.Path.Combine(_captureDirectory, "export-mobile-overlap-" + stage + ".png"));
                    frame = saved?.GetSize() ?? Vector2I.Zero;
                }
                else frame = await RenderedSize();
                Check(frame == initial && root.Size == initial, stage + " captured at " + initial);
            }
            if (stage == "resized") frame = await RenderedSize();
            var panel = Visible("ShellWorkPanel");
            var strip = Visible("PlanningBar");
            var tabs = Visible("OrdersDrawerTabs");
            var button = Recruit();
            var canvas = view.GetVisibleRect();
            // Capture saves the viewport texture, without the window's letterbox margins.
            var scale = (Vector2)frame / canvas.Size;
            Rect2? Pixels(Control ui) => ui is null ? null : new Rect2(
                ui.GetGlobalRect().Position * scale, ui.GetGlobalRect().Size * scale);
            var retained = Selected();
            var overlap = panel is not null && strip is not null
                ? panel.GetGlobalRect().Intersection(strip.GetGlobalRect()) : default;
            GD.Print($"MOBILE_OVERLAP {stage} window={root.Size} canvas={canvas.Size} region={panel?.GetGlobalRect()} " +
                $"orders={strip?.GetGlobalRect()} tabs={tabs?.GetGlobalRect()} recruit={button?.GetGlobalRect()} overlap={overlap} retained={retained}");
            GD.Print($"MOBILE_PIXELS {stage} frame={frame} region={Pixels(panel)} orders={Pixels(strip)} tabs={Pixels(tabs)} recruit={Pixels(button)}");
            Check(retained, stage + " keeps the exact fourteen units in the map and order strip");
            Check(strip is not null && tabs is not null && Visible("ShellTouchModeBar") is not null &&
                Visible("ShellDatePlate") is not null && game.VerificationOrderGeometry(), stage + " order and map controls fit");
            if (panel is null || strip is null || tabs is null || button is null)
            {
                Check(false, stage + " requires simultaneous region, Recruit, selection strip and drawer tabs");
                return;
            }
            var region = panel.GetGlobalRect();
            Check(canvas.Grow(1).Encloses(region) && !region.Intersects(strip.GetGlobalRect()) &&
                !region.Intersects(tabs.GetGlobalRect()), stage + " region is on screen and clear of orders");
            Check(region.Grow(1).Encloses(button.GetGlobalRect()) && Reachable(button) && Reachable(button, .92f),
                stage + " Recruit is reachable at its centre and near the right edge");
        }

        await OpenRegion(1580);
        game.VerificationPickOrderUnits(units);
        await Inspect("lipetsk");
        Check(new[] { "ArmyTapOrder", "ArmyStripPlan", "ArmyStripRoster", "ArmyOpenNavigation", "ArmyOpenReports",
            "ArmyOpenLayers", "ArmyOpenArmies", "ArmyEndSelection" }.All(n => Reachable(Visible(n) as Button)),
            "order, roster and navigation controls are reachable");
        if (!await Press("ArmyStripMore")) return;
        await Inspect("more");
        Check(new[] { "Rail", "Support", "ClearQueue", "Detach", "Return", "Cohesion" }
            .All(n => Visible("ArmyStrip" + n) is Button), "all six secondary commands are present");
        if (!await Press("ArmyStripBack")) return;
        await Inspect("back");
        foreach (var page in new[] { "Navigation", "Layers", "Reports", "Armies" })
        {
            if (!await Press("ArmyOpen" + page)) return;
            Check(game.VerificationDrawerOpen(page), "opened only " + page);
            await Inspect(page.ToLowerInvariant());
            if (!await Press("ArmyOpen" + page)) return;
            Check(game.VerificationDrawerOpen("None") && Selected(), "closing " + page + " keeps selection");
        }
        if (!await Press("ArmyStripPlan")) return;
        Check(game.VerificationOrderInPlan, "switched to plans");
        await Inspect("plan");
        if (!await Press("ArmyStripBack")) return;
        Check(Selected(), "leaving plan mode keeps selection");
        // A fresh map inspection dismisses army orders by design. Start a new box selection
        // for each region. Changing pages or resizing must not require this.
        await OpenRegion(1581);
        game.VerificationPickOrderUnits(units);
        await Inspect("tambov");
        await OpenRegion(1580);
        game.VerificationPickOrderUnits(units);
        await Wait(.3);
        Check(Selected(), "all fourteen selected before resizing");
        var before = root.Size;
        var target = initial == standard ? wide : standard;
        root.ContentScaleAspect = aspect;
        root.Size = target;
        await Wait(.45);
        Check(root.Size == target && before == initial, $"phone window resized from {before} to {root.Size}");
        await Inspect("resized");
        if (!await ClickCampaignIdentity(Recruit(), "Recruit from Lipetsk")) return;
        await Wait(.4);
        await Capture("mobile-overlap-recruit");
        Check(Visible("RecruitmentWorkbench") is not null, "Recruit opens the recruitment catalogue");
        Check(world.IsPaused && world.ElapsedDays == 0 && world.Recruitment.Count == orders &&
            world.Commands.Count == 0, "inspecting controls issues no recruitment or queued order and advances no time");
    }
}
