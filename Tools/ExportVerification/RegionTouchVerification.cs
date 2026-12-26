using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // --verify-region-touch-only, DOF_EMULATE_PHONE=1560x720 or 1280x720.
    // The same route without emulation checks that desktop keeps its fixed summary.
    private async Task VerifyRegionTouch(DealOrForceGame game)
    {
        await ConfigureVerificationWindow();
        if (System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE") is "english" or "russian")
        {
            Loc.Language = System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE");
            game.Call("RefreshLocalisedText");
        }
        if (Loc.Language is "english" or "russian")
        {
            var russian = Loc.Language == "russian";
            var counts = new[] { 1, 2, 5, 11, 12, 13, 14, 15, 21, 22 };
            Check(counts.All(n =>
            {
                var noun = russian
                    ? n is 1 or 21 ? "провинция" : n is 2 or 22 ? "провинции" : "провинций"
                    : n == 1 ? "province" : "provinces";
                return ShellRegionKpiCardsView.ProvinceCountText(n) == $"{n} {noun}";
            }), "province count uses the right noun, including 11 to 14");
        }
        var world = game.VerificationWorld;
        var state = world.States.FirstOrDefault(s => s.Id == "hr_13");
        var owner = world.Nations.FirstOrDefault(n => n.MapIndex == state?.NationMapIndex);
        var map = world.ProvinceMap;
        Check(state is not null && owner is not null && map is not null, "Zadar is present in the campaign");
        if (state is null || owner is null || map is null) return;
        var province = Enumerable.Range(1, map.ProvinceCount).FirstOrDefault(p =>
            map.ProvinceToState[p] == state.MapIndex && map.ProvinceToNation[p] == owner.MapIndex && !map.IsWater(p));
        Check(province > 0, "Zadar has a selectable land province");
        if (province == 0) return;

        CloseTourScreens(game);
        world.ConfigureSinglePlayer(owner.Id);
        world.IsPaused = true;
        SettingsCatalog.Store("ui_shell", "new");
        game.Call("ApplySetting", "ui_shell");
        game.Call("Refresh");
        game.VerificationFocusProvince(province);
        await Wait(.5);
        var before = CampaignFingerprint.Of(world);
        var pos = map.CenterOf(province);
        var pick = new GlobePick(owner, state, province, pos.Latitude, pos.Longitude);
        game.VerificationInspectPick(pick);
        await Wait(.4);
        var panel = game.FindChild("ShellWorkPanel", true, false) as Control;
        var scroll = panel?.FindChild("WorkPanelBodyScroll", true, false) as ScrollContainer;
        var tabs = panel?.FindChild("WorkPanelTabs", true, false) as HBoxContainer;
        var footer = panel?.FindChild("WorkPanelFooterHost", true, false) as Control;
        var figures = panel?.FindChild("WorkPanelHeadlineKpis", true, false) as Control;
        var touch = Platform.PlatformProfile.Current?.IsTouchPrimary == true;
        Check(panel?.IsVisibleInTree() == true && scroll is not null && tabs?.GetChildCount() == 4 &&
            footer is not null && figures is not null, "province opens the four-tab region dossier");
        if (panel is null || scroll is null || tabs?.GetChildCount() != 4 || footer is null || figures is null) return;
        var bar = scroll.GetVScrollBar();
        var viewport = game.GetViewport();
        Button Find(string name) => panel.FindChild(name, true, false) as Button;
        bool CaptionFits(Button b)
        {
            var size = b.GetThemeFontSize("font_size");
            var textWidth = b.GetThemeFont("font").GetStringSize(b.Text, fontSize: size).X;
            return b.Size.Y >= 44 && size >= 14 &&
                textWidth + b.GetThemeStylebox("normal").GetMinimumSize().X <= b.Size.X + 1;
        }
        void CheckGeometry(string page)
        {
            GD.Print($"REGION_TOUCH page={page} state={state.Id} owner={owner.Tag} language={Loc.Language} " +
                $"touch={touch} canvas={viewport.GetVisibleRect().Size} panel={panel.GetGlobalRect()} " +
                $"body={scroll.GetGlobalRect()} value={bar.Value} pageHeight={bar.Page} total={bar.MaxValue}");
            CheckFits(panel, "region " + page);
            Check(panel.GetGlobalRect().Grow(1).Encloses(footer.GetGlobalRect()) &&
                panel.GetGlobalRect().Grow(1).Encloses(scroll.GetGlobalRect()) &&
                !scroll.GetGlobalRect().Intersects(footer.GetGlobalRect()), page + " body and footer fit");
            if (!touch) return;
            Check(scroll.Size.Y >= panel.Size.Y * .45f && scroll.Size.X >= 320 &&
                scroll.GetChild<Control>(0).Size.X <= scroll.Size.X + 1, page + " has a usable vertical scroll without horizontal overflow");
            Check(tabs.GetChildren().OfType<Button>().All(CaptionFits), page + " all four tab captions fit");
            Check(footer.FindChildren("*", "Button", true, false).OfType<Button>().All(CaptionFits),
                page + " footer text and touch buttons fit");
        }
        void Swipe(Control from, float distance)
        {
            var start = from.GetGlobalTransformWithCanvas() * (from.Size * .5f);
            viewport.PushInput(new InputEventScreenTouch { Index = 0, Position = start, Pressed = true }, true);
            var step = new Vector2(0, distance / 6f);
            for (var i = 1; i <= 6; i++)
                viewport.PushInput(new InputEventScreenDrag { Index = 0, Position = start + step * i, Relative = step }, true);
            viewport.PushInput(new InputEventScreenTouch { Index = 0, Position = start + step * 6f }, true);
        }
        async Task ReachEnd(string caption)
        {
            var camera = game.VerificationCameraTarget;
            for (var i = 0; i < 80 && bar.Value + bar.Page < bar.MaxValue - 1; i++)
            {
                Swipe(scroll, -scroll.Size.Y * .65f);
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            }
            await Wait(.15);
            var rows = scroll.FindChild("WorkPanelBodyRows", true, false) as Control;
            Check(bar.Value + bar.Page >= bar.MaxValue - 1 && Find("RegionPageDown")?.Disabled == true &&
                rows is not null && rows.GetGlobalRect().End.Y <= scroll.GetGlobalRect().End.Y + 1,
                caption + " reaches the last line and disables the down button");
            Check(SameView(game.VerificationCameraTarget, camera), caption + " swipes do not pan or zoom the map");
        }
        async Task<bool> CloseAndReopen(string caption)
        {
            if (!await ClickCampaignIdentity(Find("CloseShellWorkPanel"), "close " + caption)) return false;
            Check(!panel.IsVisibleInTree(), caption + " closes at the end of the page");
            game.VerificationInspectPick(pick);
            await Wait(.25);
            Check(panel.IsVisibleInTree() && scroll.ScrollVertical == 0 && figures.IsVisibleInTree(),
                caption + " reopens at the overview headline");
            return panel.IsVisibleInTree();
        }

        CheckGeometry("overview");
        Check(scroll.IsAncestorOf(figures) == touch && figures.IsVisibleInTree(),
            "the overview figures scroll only in touch mode");
        Check(panel.FindChildren("*", "Label", true, false).OfType<Label>().Any(l => l.Text == state.DisplayName),
            "the selected province opens its own region");
        await Capture("region-zadar-overview");
        if (touch)
        {
            var link = Find("RegionCountryLink");
            var actions = scroll.FindChild("ShellRegionActionsCard", true, false) as Control;
            Check(link is not null && actions is not null && bar.MaxValue > bar.Page &&
                scroll.GetGlobalRect().Encloses(link.GetGlobalRect()), "region link and scrollable local actions exist");
            if (link is null || actions is null) return;
            var commands = actions.FindChildren("*", "Button", true, false).OfType<Button>().ToArray();
            Check(commands.Length > 0 && commands.All(b => b.Size.Y >= 44 &&
                b.GetGlobalRect().Position.X >= scroll.GetGlobalRect().Position.X &&
                b.GetGlobalRect().End.X <= bar.GetGlobalRect().Position.X + 1),
                "all region commands stay to the left of the scroll bar");
            var camera = game.VerificationCameraTarget;
            Swipe(link, -84);
            Check(scroll.ScrollVertical > 0 && actions.IsInsideTree(), "a swipe on the country link scrolls instead of navigating");
            var offset = scroll.ScrollVertical;
            Swipe(scroll, 64);
            Check(scroll.ScrollVertical < offset, "a reverse swipe moves back toward the headline");
            await Wait(.25);
            Check(SameView(camera, game.VerificationCameraTarget), "swiping over a link leaves the camera alone");
            var previous = scroll.ScrollVertical;
            if (!await ClickCampaignIdentity(Find("RegionPageDown"), "page down in Zadar")) return;
            Check(scroll.ScrollVertical > previous, "page down reaches later content");
            await Capture("region-zadar-actions");
            if (!await ClickCampaignIdentity(Find("RegionPageUp"), "page up in Zadar")) return;
            Check(scroll.ScrollVertical <= previous + 1, "page up returns to the preceding text");
            await ReachEnd("Overview");
            await Capture("region-zadar-bottom");
            if (!await CloseAndReopen("Overview")) return;
        }
        foreach (var index in new[] { 1, 2, 3, 0 })
        {
            var tab = tabs.GetChild<Button>(index);
            var caption = tab.Text;
            if (!await ClickCampaignIdentity(tab, caption)) return;
            CheckGeometry(caption);
            if (touch) Check(scroll.ScrollVertical == 0, caption + " opens at the top");
            if (index != 2)
            {
                if (touch && index != 0)
                {
                    await ReachEnd(caption);
                    if (!await CloseAndReopen(caption)) return;
                }
                continue;
            }
            var categories = panel.FindChildren("ShellRegBuildCat_*", "Button", true, false).OfType<Button>().ToArray();
            Check(categories.Length == ShellConstructionCards.Categories.Length &&
                categories.All(b => !touch || (b.Size.Y >= 44 && !b.ClipText)), "all building categories fit");
            await Capture("region-zadar-build");
            if (!touch) continue;
            var controls = scroll.FindChildren("RegionBuildControls", "HBoxContainer", true, false).OfType<Control>().ToArray();
            Check(controls.Length > 0 && controls.All(c => c.GetChildren().OfType<Button>().All(b =>
                b.Size.X >= 44 && b.Size.Y >= 44 && c.GetGlobalRect().Grow(1).Encloses(b.GetGlobalRect()))),
                "build and demolish controls have separate touch targets");
            if (controls.Length == 0) return;
            var first = controls[0].GetChildren().OfType<Button>().First(b => b.Text == "+1");
            scroll.EnsureControlVisible(first);
            await Wait(.15);
            var oldOffset = scroll.ScrollVertical;
            var camera = game.VerificationCameraTarget;
            Swipe(first, -90);
            Check(scroll.ScrollVertical > oldOffset, "a swipe starting on +1 moves the building list");
            await Wait(.25);
            Check(SameView(camera, game.VerificationCameraTarget), "swiping on +1 leaves the camera alone");
            await ReachEnd("Full construction catalogue");
            if (!await ClickCampaignIdentity(Find("ShellRegBuildCat_Industry"), "industry filter")) return;
            var filtered = scroll.FindChildren("RegionBuildControls", "HBoxContainer", true, false).Count;
            Check(filtered > 0 && filtered < controls.Length, "the industry filter changes the catalogue");
            await ReachEnd(caption);
            if (!await CloseAndReopen(caption)) return;
        }
        if (!await ClickCampaignIdentity(Find("CloseShellWorkPanel"), "close Zadar")) return;
        Check(!panel.IsVisibleInTree(), "the region can be closed after scrolling");
        if (touch) await VerifyRegionNavigation(game, pick, panel, scroll, tabs);
        Check(CampaignFingerprint.Of(world) == before, "scrolling, paging and filtering did not issue orders");
    }

    private async Task VerifyRegionNavigation(DealOrForceGame game, GlobePick pick, Control panel,
        ScrollContainer scroll, HBoxContainer tabs)
    {
        var world = game.VerificationWorld;
        var map = world.ProvinceMap;
        var oldFloor = SettingsCatalog.Chosen(Ui.PhoneTextSetting);
        var oldPoints = pick.Nation.PoliticalPoints;
        var oldRadicalism = pick.State.Radicalism;
        Button Find(string name) => panel.FindChild(name, true, false) as Button;
        async Task Open(GlobePick select)
        {
            game.VerificationInspectPick(select);
            await Wait(.25);
        }
        GlobePick PickOtherProvince(ScenarioState state)
        {
            var other = Enumerable.Range(1, map.ProvinceCount).First(p => p != pick.ProvinceId &&
                map.ProvinceToState[p] == state.MapIndex && map.ProvinceToNation[p] == state.NationMapIndex && !map.IsWater(p));
            var centre = map.CenterOf(other);
            return new GlobePick(world.NationByMapIndex(state.NationMapIndex), state, other, centre.Latitude, centre.Longitude);
        }
        try
        {
            SettingsCatalog.Store(Ui.PhoneTextSetting, "18");
            await Wait(.1);
            var wide = world.States.First(s => s.Id == "pk_ta");
            await Open(PickOtherProvince(wide));
            var title = panel.FindChildren("*", "Label", true, false).OfType<Label>()
                .FirstOrDefault(l => l.Text == wide.DisplayName && l.IsVisibleInTree());
            Check(Ui.PhoneTextFloor == 18 && title is not null && title.GetLineCount() >= 2 &&
                title.GetVisibleLineCount() == title.GetLineCount() && panel.GetGlobalRect().Encloses(title.GetGlobalRect()),
                "long region name wraps completely at the largest phone text setting");
            Check(scroll.Size.Y >= panel.Size.Y * .45f && panel.GetGlobalRect().Encloses(scroll.GetGlobalRect()),
                "larger type leaves room for scrolling");
            await Capture("region-long-name");

            // In the isolated, paused game make a real two-tap order available.
            // Only its first tap is exercised. Do not execute the command.
            pick.State.Radicalism = Math.Max(oldRadicalism, world.Defines.AiAutonomyRadicalism);
            pick.Nation.PoliticalPoints = Math.Max(oldPoints, world.Defines.AutonomyPoliticalCost);
            await Open(pick);
            const string action = "ShellRegionAction_GrantAutonomy";
            var initial = Loc.Get("Grant autonomy");
            async Task<bool> Arm()
            {
                var button = Find(action);
                var available = button is { Disabled: false } && button.Text == initial;
                Check(available, "autonomy requires a fresh first tap");
                if (!available || !await ClickCampaignIdentity(button, "arm regional autonomy")) return false;
                var armed = Find(action)?.Text == Loc.Format("shell.reg_act.confirm_btn_fmt", initial);
                Check(armed && !RegionalAutonomy.Autonomous(pick.State), "one tap arms autonomy without executing it");
                return armed;
            }
            if (!await Arm()) return;
            await Capture("region-autonomy-confirm");
            if (!await ClickCampaignIdentity(tabs.GetChild<Button>(1), "leave actions") ||
                !await ClickCampaignIdentity(tabs.GetChild<Button>(0), "return to actions")) return;
            Check(Find(action)?.Text == initial, "a different tab cancels an unconfirmed action");
            if (!await Arm()) return;
            await Open(PickOtherProvince(pick.State));
            Check(Find(action)?.Text == initial, "even a different province in the same region cancels confirmation");
            if (!await Arm() || !await ClickCampaignIdentity(Find("CloseShellWorkPanel"), "dismiss a confirmation")) return;
            await Open(pick);
            Check(Find(action)?.Text == initial && !RegionalAutonomy.Autonomous(pick.State),
                "closing and reopening the region cannot confirm an old order");
            if (!await ClickCampaignIdentity(Find("RegionCountryLink"), "go to the country dossier")) return;
            var figures = panel.FindChild("WorkPanelHeadlineKpis", true, false) as Control;
            Check(figures?.IsVisibleInTree() == true && !scroll.IsAncestorOf(figures) && Find("RegionPageDown") is null,
                "the country dossier restores its fixed headline and original footer");
        }
        finally
        {
            game.CloseNewShellWorkPanel(unpinnedOnly: false);
            pick.State.Radicalism = oldRadicalism;
            pick.Nation.PoliticalPoints = oldPoints;
            SettingsCatalog.Store(Ui.PhoneTextSetting, oldFloor);
        }
    }
}
