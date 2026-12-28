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
        bool caspian = HasIsolatedDocuments && System.Environment.GetEnvironmentVariable("DOF_REGION_CASPIAN") == "1";
        string site = caspian ? "kz_man" : "hr_13";
        var state = world.States.FirstOrDefault(s => s.Id == site);
        var owner = world.Nations.FirstOrDefault(n => n.MapIndex == state?.NationMapIndex);
        var map = world.ProvinceMap;
        Check(state is not null && owner is not null && map is not null, site + " is present in the campaign");
        if (state is null || owner is null || map is null) return;
        var province = Enumerable.Range(1, map.ProvinceCount).FirstOrDefault(p =>
            map.ProvinceToState[p] == state.MapIndex && map.ProvinceToNation[p] == owner.MapIndex && !map.IsWater(p));
        Check(province > 0, site + " has a selectable land province");
        if (province == 0) return;

        CloseTourScreens(game);
        game.VerificationPause();
        world.AccessGate.EnterWrite();
        try { world.FinishStep(); world.ConfigureSinglePlayer(owner.Id); world.IsPaused = true; }
        finally { world.AccessGate.ExitWrite(); }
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
        if (caspian)
        {
            if (!await ClickCampaignIdentity(tabs.GetChild<Button>(2), "inspect the Caspian yard")) return;
            if (touch) CheckRegionalBuildRows(scroll, 5, "Caspian");
            await CheckRegionalShipyard(scroll, world, state, WaterAccess.Inland, touch);
            Check(CampaignFingerprint.Of(world) == before, "previewing an inland shipyard did not place orders");
            return;
        }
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
            if (touch)
            {
                if (!await ClickCampaignIdentity(Find("PinShellWorkPanel"), "pin the building list")) return;
                Check(game.VerificationRegionWorkspace.IsPinned, "construction list stays pinned beside the map");
                CheckRegionalBuildRows(scroll, 5, "opening");
                await Capture("region-zadar-build");
                if (!await PressRegionFilter(Find("RegionBuildFilter"), "show building categories")) return;
            }
            var categories = panel.FindChildren("ShellRegBuildCat_*", "Button", true, false).OfType<Button>().ToArray();
            Check(categories.Length == ShellConstructionCards.Categories.Length &&
                categories.All(b => !touch || (b.IsVisibleInTree() && b.Size.Y >= 44 && !b.ClipText &&
                    scroll.GetGlobalRect().Grow(1).Encloses(b.GetGlobalRect()))), "all building categories fit");
            await Capture(touch ? "region-zadar-filter" : "region-zadar-build");
            if (!touch)
            {
                await CheckRegionalShipyard(scroll, world, state, WaterAccess.Sea, touch);
                continue;
            }
            if (!await PressRegionFilter(Find("RegionBuildFilter"), "fold building categories")) return;
            await CheckRegionalShipyard(scroll, world, state, WaterAccess.Sea, touch);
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
            if (!await PressRegionFilter(Find("RegionBuildFilter"), "return to building categories") ||
                !await PressRegionFilter(Find("ShellRegBuildCat_Industry"), "industry filter")) return;
            var filtered = scroll.FindChildren("RegionBuildControls", "HBoxContainer", true, false).Count;
            Check(filtered > 0 && filtered < controls.Length, "the industry filter changes the catalogue");
            await ReachEnd(caption);
            if (!await CloseAndReopen(caption)) return;
        }
        if (!await ClickCampaignIdentity(Find("CloseShellWorkPanel"), "close Zadar")) return;
        Check(!panel.IsVisibleInTree(), "the region can be closed after scrolling");
        if (touch) await VerifyRegionNavigation(game, pick, panel, scroll, tabs);
        if (HasIsolatedDocuments) await VerifyLiveRegion(game, pick, panel, scroll, tabs, footer);
        Check(CampaignFingerprint.Of(world) == before, "scrolling, paging and filtering did not issue orders");
    }

    private async Task CheckRegionalShipyard(ScrollContainer scroll, Campaign world, ScenarioState state,
        WaterAccess access, bool touch)
    {
        var card = scroll.FindChild("RegionBuilding_Shipyard", true, false) as PanelContainer;
        Check(card != null && Waterfront.OfRegion(world, state) == access, state.Id + " shipyard access");
        if (card is null) return;
        var start = scroll.ScrollVertical;
        scroll.EnsureControlVisible(card);
        await Wait(.25);
        var preview = BuildingEraPresentation.ShipyardPreview(world, state, BuildingKind.Shipyard);
        var labels = card.FindChildren("*", "Label", true, false).OfType<Label>().ToArray();
        bool inline = labels.Any(l => l.Text.Contains(preview.Amount) && CourtVisible(l));
        GD.Print($"YARD {state.Id} {access} inline={inline} amount={preview.Amount} text=" +
            string.Join(" / ", labels.Select(l => l.Text.Replace('\n', ' '))));
        Check(preview.Amount.Length > 0 && CourtVisible(card) && (!touch || inline),
            state.Id + " slipway yield can be read before ordering");
        // Desktop wraps each paragraph to the configured tooltip width.
        Check(card.TooltipText.Contains(Ui.Tip(preview.Detail)), state.Id + " full coastal comparison is in the tooltip");
        await Capture("region-shipyard-" + access);
        scroll.ScrollVertical = start;
        await Wait(.15);
    }

    private async Task<bool> PressRegionFilter(Button button, string name)
    {
        if (button is not { Disabled: false } || !button.IsVisibleInTree())
        {
            Check(false, "region input available " + name);
            return false;
        }
        await PressRosterTarget(button, name, true);
        await Wait(.2);
        return true;
    }

    private void CheckRegionalBuildRows(ScrollContainer scroll, int required, string stage)
    {
        var viewport = scroll.GetGlobalRect();
        var cards = scroll.FindChildren("RegionBuilding_*", "PanelContainer", true, false).OfType<PanelContainer>().ToArray();
        int complete = cards.Count(c => c.IsVisibleInTree() && viewport.Encloses(c.GetGlobalRect()));
        GD.Print($"REGION_BUILD stage={stage} complete={complete}/{cards.Length} body={viewport} " +
            $"card={cards.FirstOrDefault()?.GetGlobalRect()} total={scroll.GetVScrollBar().MaxValue}");
        Check(complete >= required, $"{stage} at least {required} whole building rows, saw {complete}");
        foreach (var card in cards)
        {
            var chips = card.FindChild("RegionBuildControls", true, false) as Control;
            var text = card.FindChildren("*", "Label", true, false).OfType<Label>().ToArray();
            var bounds = card.GetGlobalRect();
            bool blocked = text.Any(label => label.Name == "RegionBuildingRefusal" && label.Text.Length > 0);
            bool actions = chips is not null ? bounds.Grow(1).Encloses(chips.GetGlobalRect()) &&
                chips.GetChildren().OfType<Button>().All(b => b.Size.X >= 44 && b.Size.Y >= 44 && (!blocked || b.Text == "−")) : blocked;
            bool readable = actions &&
                bounds.End.X <= scroll.GetVScrollBar().GetGlobalRect().Position.X + 1 &&
                text.Any(label => label.Name == "RegionBuildingPrice") &&
                text.All(label => label.GetVisibleLineCount() == label.GetLineCount() &&
                    label.Size.X >= 90 && bounds.Grow(1).Encloses(label.GetGlobalRect()) &&
                    (chips is null || !chips.GetGlobalRect().Intersects(label.GetGlobalRect())));
            Check(readable, $"{stage} {card.Name} has uncut price, name and refusal clear of its buttons");
        }
    }

    private async Task VerifyLiveRegion(DealOrForceGame game, GlobePick pick, Control panel,
        ScrollContainer scroll, HBoxContainer tabs, Control footer)
    {
        var world = game.VerificationWorld;
        var map = world.ProvinceMap;
        var dossier = game.VerificationRegionWorkspace;
        var other = world.NationByTag("ITA");
        var otherState = world.States.First(s => s.NationMapIndex == other.MapIndex);
        int p = pick.ProvinceId;
        var stateIndex = map.ProvinceToState[p];
        var owner = map.ProvinceToNation[p];
        var controller = world.ProvinceController[p];
        var occupation = world.ProvinceOccupation[p];
        var treasury = pick.Nation.Treasury;
        var oldFloor = SettingsCatalog.Chosen(Ui.PhoneTextSetting);
        var touch = Platform.PlatformProfile.Current?.IsTouchPrimary == true;
        int commands = world.Commands.Count;
        Control Find(string name) => panel.FindChild(name, true, false) as Control;
        bool Offers(string key) => footer.FindChildren("*", "Button", true, false)
            .OfType<Button>().Any(b => b.IsVisibleInTree() && b.Text == Loc.Get(key));
        void Change(ushort state, ushort country, ushort control)
        {
            world.AccessGate.EnterWrite();
            try
            {
                if (map.ProvinceToState[p] != state)
                {
                    map.ProvinceToState[p] = state;
                    map.InvalidateStateProvinces();
                }
                map.ProvinceToNation[p] = country;
                world.SetProvinceController(p, control);
                if (control == controller) world.ProvinceOccupation[p] = occupation;
            }
            finally { world.AccessGate.ExitWrite(); }
            dossier.Refresh(priority: true);
        }
        game.VerificationInspectPick(pick);
        await Wait(.25);
        try
        {
            if (!await ClickCampaignIdentity(Find("PinShellWorkPanel") as Button, "pin a province")) return;
            Check(dossier.IsPinned && dossier.TargetNationId == pick.Nation.Id && Offers("shell.btn_recruit"),
                "pin starts on the selected province with its own orders");
            CompareRegionReads(world, pick);
            var link = Find("RegionCountryLink");
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            const int passes = 60;
            for (int i = 0; i < passes; i++) dossier.Refresh();
            var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            Check(link is not null && link == Find("RegionCountryLink"),
                $"static region reused its controls across {passes} refreshes in {elapsed:0.000} ms");

            if (touch) SettingsCatalog.Store(Ui.PhoneTextSetting, "18");
            Change(stateIndex, owner, (ushort)other.MapIndex);
            await Wait(.25);
            var status = Find("RegionControlStatus") as Label;
            Check(dossier.TargetNationId == pick.Nation.Id && Offers("shell.btn_recruit") &&
                status?.Text == Loc.Format("shell.ws.reg.occupied_by_fmt", other.DisplayName),
                "occupation changes the controller, not the owner or its own province actions");
            if (status is not null)
            {
                var grid = Find("ShellRegionKpiGrid");
                scroll.EnsureControlVisible(grid ?? status);
                await Wait(.18);
                Check(scroll.GetGlobalRect().Grow(1).Encloses(status.GetGlobalRect()) &&
                    status.GetVisibleLineCount() == status.GetLineCount(), "controller fits the region card");
                if (touch && grid is not null)
                {
                    var values = grid.FindChildren("*", "Label", true, false).OfType<Label>().Where(l => l.IsVisibleInTree()).ToArray();
                    foreach (var label in values)
                    {
                        var width = label.GetThemeFont("font").GetStringSize(label.Text, fontSize: label.GetThemeFontSize("font_size")).X;
                        Check((label.GetLineCount() > 1 || width <= label.Size.X + 1) &&
                            label.GetVisibleLineCount() == label.GetLineCount(), $"complete KPI '{label.Text}' at {label.GetGlobalRect()}");
                    }
                    var meter = Find("RegionStabilityMeter");
                    Check(Ui.PhoneTextFloor == 18 && values.Any(l => l.Text == Loc.Get("shell.ws.reg.kpi_stability")) &&
                        meter is not null && meter.Size.Y >= 7 && scroll.GetGlobalRect().Grow(1).Encloses(meter.GetGlobalRect()) &&
                        values.All(label => !label.GetGlobalRect().Intersects(meter.GetGlobalRect())),
                        "large text preserves the stability readout and its dedicated indicator");
                }
                await Capture("region-occupied");
            }
            if (touch)
            {
                world.AccessGate.EnterWrite();
                try { pick.Nation.Treasury = 0; }
                finally { world.AccessGate.ExitWrite(); }
            }
            if (!await ClickCampaignIdentity(tabs.GetChild<Button>(2), "inspect construction before the border changes")) return;
            if (touch)
            {
                CheckRegionalBuildRows(scroll, 3, "refusal");
                Check(scroll.FindChildren("RegionBuildingRefusal", "Label", true, false).OfType<Label>().Any(
                    reason => reason.Text.Contains(Loc.Get("The treasury cannot start it."))),
                    "the rejection is visible without pressing a disabled order");
                await Capture("region-build-refusal");
                world.AccessGate.EnterWrite();
                try { pick.Nation.Treasury = treasury; }
                finally { world.AccessGate.ExitWrite(); }
            }
            Change((ushort)otherState.MapIndex, (ushort)other.MapIndex, (ushort)other.MapIndex);
            await Wait(.3);
            Check(dossier.IsPinned && dossier.TargetNationId == other.Id && !Offers("shell.btn_recruit") && Offers("Diplomacy") &&
                Find("RegionBuildControls") is null && scroll.ScrollVertical == 0 &&
                panel.FindChildren("*", "Label", true, false).OfType<Label>().Any(l => l.Text == otherState.DisplayName),
                "pinned province follows its new legal region and clears stale build and recruitment actions");
            await Capture("region-reassigned");
            Change(stateIndex, owner, controller);
            await Wait(.2);
            Check(dossier.IsPinned && dossier.TargetNationId == pick.Nation.Id && Offers("shell.btn_recruit") &&
                !Offers("Diplomacy") && world.Commands.Count == commands, "restoring a province restores only its current actions");
        }
        finally
        {
            if (touch) SettingsCatalog.Store(Ui.PhoneTextSetting, oldFloor);
            if (pick.Nation.Treasury != treasury)
            {
                world.AccessGate.EnterWrite();
                try { pick.Nation.Treasury = treasury; }
                finally { world.AccessGate.ExitWrite(); }
            }
            if (map.ProvinceToState[p] != stateIndex || map.ProvinceToNation[p] != owner || world.ProvinceController[p] != controller)
                Change(stateIndex, owner, controller);
            game.CloseNewShellWorkPanel(unpinnedOnly: false);
        }
    }

    private void CompareRegionReads(Campaign world, GlobePick pick)
    {
        var map = world.ProvinceMap;
        int id = pick.State.MapIndex;
        (int Count, int Occupied) Scan()
        {
            int count = 0, occupied = 0;
            for (int p = 1; p <= map.ProvinceCount && p < map.ProvinceToState.Length; p++)
            {
                if (map.ProvinceToState[p] != id) continue;
                count++;
                if (!map.WaterByProvince[p] && world.ProvinceController[p] > 0 &&
                    world.ProvinceController[p] != pick.Nation.MapIndex) occupied++;
            }
            return (count, occupied);
        }
        (int Count, int Occupied) Indexed() => (ShellRegionKpiCardsView.CountStateProvinces(world, id),
            ShellRegionKpiCardsView.InspectRegionControl(world, pick.Nation, pick.State).OccupiedProvinces);
        var reference = Scan();
        Check(Indexed() == reference, "indexed region count and occupation agree with the whole-map scan");
        const int repeats = 48;
        foreach (bool fast in new[] { false, true })
        {
            long bytes = GC.GetAllocatedBytesForCurrentThread();
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            int sum = 0;
            for (int i = 0; i < repeats; i++)
            {
                var (count, occupied) = fast ? Indexed() : Scan();
                sum += count + occupied;
            }
            double elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
            Check(sum == (reference.Count + reference.Occupied) * repeats, "stable region lookup, indexed=" + fast);
            GD.Print($"REGION_READ indexed={fast} provinces={map.ProvinceCount} members={reference.Count} " +
                $"samples={repeats} total_ms={elapsed:0.000} bytes={bytes}");
        }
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

public partial class DealOrForceGame
{
    internal ShellWorkPanelView VerificationRegionWorkspace => _shell.WorkPanel;
}
