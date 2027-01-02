using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Platform;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    private async Task VerifyObserverTouchModes(DealOrForceGame game)
    {
        var world = game.VerificationWorld;
        var home = world.Player;
        var target = world.Nations.First(n => n != home);
        var input = game.VerificationGlobe.TouchAdapter;
        var bar = (Control)game.FindChild("ShellTouchModeBar", true, false);
        Button Mode(TouchTapMode mode) => (Button)bar.FindChild("ShellTouchMode_" + mode, true, false);
        var select = Mode(TouchTapMode.Select);
        var pan = Mode(TouchTapMode.Pan);
        var order = Mode(TouchTapMode.Order);
        var box = Mode(TouchTapMode.BoxSelect);
        var fullHeight = bar.Size.Y;
        bool CommandsVisible() => order.IsVisibleInTree() && box.IsVisibleInTree();
        bool CommandsHidden() => !order.Visible && !box.Visible;
        bool SingleRow() => bar.Size.Y < fullHeight && select.Size.Y >= 44 && pan.Size.Y >= 44 &&
            select.GetGlobalRect().Position.Y == pan.GetGlobalRect().Position.Y;

        if (!await ClickCampaignIdentity(order, "arm before observing")) return;
        Check(input.ActiveMode == TouchTapMode.Order, "order is armed before entering observation");
        game.VerificationToggleObserverMode();
        try
        {
            await Wait(.2);
            Check(input.ActiveMode == TouchTapMode.Select && CommandsHidden(),
                "observing disarms the order and hides both command modes");
            game.VerificationWatchCountry(target);
            await Wait(.2);
            Check(world.Player == target && CommandsHidden(),
                "inspecting a foreign country never enables commands");
            Check(SingleRow(), "observer modes share one touch-sized row and release the map below");
            await Capture("touch-guide-observer");
            await ClickCampaignIdentity(pan, "pan while observing");
            Check(input.ActiveMode == TouchTapMode.Pan, "observer can pan safely");
            await ClickCampaignIdentity(select, "select while observing");
            Check(input.ActiveMode == TouchTapMode.Select, "observer can select countries");
        }
        finally { game.VerificationToggleObserverMode(); }
        await Wait(.2);
        Check(world.Player == home && bar.Size.Y == fullHeight && CommandsVisible(),
            "leaving observation restores both commands for the player's country");
    }

    // --verify-touch-guide-only. Keep time paused and issue one intentional
    // march at the end, in an isolated campaign with real divisions.
    private async Task VerifyTouchGuide(DealOrForceGame game)
    {
        if (!HasIsolatedDocuments) throw new InvalidOperationException("Touch help needs isolated documents.");
        await ConfigureVerificationWindow();
        if (System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE") is "english" or "russian")
        {
            Loc.Language = System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE");
            game.Call("RefreshLocalisedText");
        }
        var world = game.VerificationWorld;
        game.VerificationPause();
        world.AccessGate.EnterWrite();
        try
        {
            world.FinishStep();
            world.ConfigureSinglePlayer(world.NationByTag("RUS").Id);
        }
        finally { world.AccessGate.ExitWrite(); }
        game.VerificationOrderObserver(false);
        CloseTourScreens(game);
        game.VerificationResetArmyOrdersPanel();
        SettingsCatalog.Store("ui_shell", "new");
        game.Call("ApplySetting", "ui_shell");
        await Wait(.4);
        var viewport = game.GetViewport();
        var canvas = viewport.GetVisibleRect();
        var globe = game.VerificationGlobe;
        var input = globe.TouchAdapter;
        Control Find(string name) => game.FindChild(name, true, false) as Control;
        bool Visible(string name) => Find(name)?.IsVisibleInTree() == true;
        Button Btn(string name) => Find(name) as Button;
        Task<bool> Press(string name) => ClickCampaignIdentity(Btn(name), name);
        if (PlatformProfile.Current?.IsTouchPrimary != true)
        {
            Check(Find("ShellTouchModeBar") is null && Find("ShellTouchGuide") is null,
                "desktop has no touch buttons or guidance");
            return;
        }
        const string toggle = "ShellTouchGuide", next = "ShellTouchGuideNext", tip = "ShellTouchModeToast";
        const string select = "ShellTouchMode_Select", order = "ShellTouchMode_Order";
        const string box = "ShellTouchMode_BoxSelect", pan = "ShellTouchMode_Pan";
        var label = Find("ShellTouchModeToastLabel") as Label;
        var ready = input is not null && label is not null && Visible(toggle) && world.IsPaused &&
            game.IsNewShellActive && game.VerificationDrawerMode;
        Check(ready, $"paused touch campaign with optional guidance, canvas={canvas.Size} language={Loc.Language}");
        if (!ready) return;
        bool Fits(Button button) => button is not null &&
            button.GetThemeFont("font").GetStringSize(button.Text, fontSize: button.GetThemeFontSize("font_size")).X
                <= button.Size.X - button.GetThemeStylebox("normal").GetMinimumSize().X + 1;
        void CheckGuide(string expected, string stage)
        {
            var message = label.Text;
            var font = label.GetThemeFont("font");
            var size = label.GetThemeFontSize("font_size");
            var lines = message.Split('\n');
            var listed = new[] { tip, toggle, next }.Where(Visible).Select(n => Find(n).GetGlobalRect()).ToArray();
            var blockers = new[] { "ShellTouchModeBar", "ShellDatePlate", "ShellXpStrip", "ShellOutputNote",
                "OrdersDrawerTabs", "ArmyRosterFrame", "ArmyCommandBanner", "ShellNewspaperCard", "ShellWorkPanel" }
                .Where(Visible).Select(n => Find(n).GetGlobalRect()).ToArray();
            var bounds = Find(tip).GetGlobalRect();
            GD.Print($"TOUCH_HELP stage={stage} panel={bounds} text={label.Size} font={size} content={message.Replace('\n', ' ')}");
            Check(Visible(tip) && Visible(toggle) && !string.IsNullOrWhiteSpace(message) &&
                message.Replace('\n', ' ') == expected.Replace('\n', ' '), stage + " shows the live localized instruction");
            Check(label.Size.Y >= size * lines.Length && label.GetVisibleLineCount() == lines.Length &&
                lines.All(line => font.GetStringSize(line, fontSize: size).X <= label.Size.X + 1) &&
                bounds.Grow(1).Encloses(label.GetGlobalRect()), stage + " all words and lines fit");
            Check(bounds.Size.X <= Math.Max(185f, lines.Max(line => font.GetStringSize(line, fontSize: size).X) + 36f),
                stage + " avoids covering the map with unused space");
            Check(listed.All(r => canvas.Grow(1).Encloses(r) && listed.Count(s => r.Intersects(s)) == 1 &&
                !blockers.Any(s => r.Intersects(s))), stage + " leaves other controls clear");
            Check(new[] { toggle, next }.Where(Visible).All(n => Btn(n).Size.X >= 44 && Btn(n).Size.Y >= 44 &&
                Btn(n).AccessibilityName == Btn(n).TooltipText && Btn(n).TooltipText.Length > 0),
                stage + " help targets remain readable and touch-sized");
        }
        void Finger(Vector2 at, bool down) => viewport.PushInput(
            new InputEventScreenTouch { Index = 0, Position = at, Pressed = down }, true);
        void Drag(Vector2 start, Vector2 delta)
        {
            Finger(start, true);
            var step = delta / 6f;
            for (var i = 1; i <= 6; i++)
                viewport.PushInput(new InputEventScreenDrag { Index = 0, Position = start + step * i, Relative = step }, true);
            Finger(start + delta, false);
        }

        var units = world.Armies.Where(a => ArmyInteraction.CanSelect(world, a) &&
            a.Personnel > 0 && !a.InBattle && a.EmbarkedFleetId < 0 && a.ProvinceId > 0)
            .OrderBy(a => a.Id).Take(14).ToArray();
        Check(units.Length == 14, "fourteen divisions can be inspected");
        if (units.Length != 14) return;
        var baseline = CampaignFingerprint.Of(world);
        var modes = new[] { select, order, box, pan };
        Check(modes.All(n => Fits(Btn(n)) && Btn(n).AccessibilityName == Btn(n).Text &&
            Btn(n).AccessibilityDescription == Btn(n).TooltipText), "all four mode labels and accessible descriptions fit");
        if (Visible(tip))
        {
            CheckGuide(Loc.Get("mobile.guide.first"), "first");
            await Capture("touch-guide-first");
        }
        await VerifyObserverTouchModes(game);
        if (!await Press(box)) return;
        CheckGuide(Loc.Get("mobile.mode.box.toast"), "box");
        Check(input.ActiveMode == TouchTapMode.BoxSelect, "box selects the drag gesture");
        if (canvas.Size.X <= 1280 && Loc.Language == "russian")
        {
            // Older language packs can supply an entire paragraph in one
            // string. Exercise real wrapping and the language refresh path.
            var language = Loc.Language;
            try
            {
                Loc.Language = "german";
                game.Call("RefreshLocalisedText");
                await Wait(.2);
                if (!await Press(box)) return;
                var lines = label.GetLineCount();
                var seen = label.GetVisibleLineCount();
                GD.Print($"TOUCH_HELP long size={label.Size} visible={seen} total={lines} wrap={label.AutowrapMode}");
                Check(label.Text == Loc.Get("mobile.mode.box.toast") && seen > 0 && label.LinesSkipped == 0,
                    "a long translated hint starts with its first line");
                for (var page = 1; seen < lines && page <= lines; page++)
                {
                    if (!await Press(next)) return;
                    Check(label.LinesSkipped == seen && label.GetVisibleLineCount() > 0 &&
                        label.Text == Loc.Get("mobile.mode.box.toast"), "next shows consecutive lines of the same instruction");
                    lines = label.GetLineCount();
                    seen = label.LinesSkipped + label.GetVisibleLineCount();
                    if (page == 1) await Capture("touch-guide-long");
                }
                Check(seen >= lines && input.ActiveMode == TouchTapMode.BoxSelect &&
                    !Find(tip).GetGlobalRect().Intersects(Find("ShellXpStrip").GetGlobalRect()),
                    "every translated line is reachable without changing mode or obscuring XP");
            }
            finally
            {
                Loc.Language = language;
                game.Call("RefreshLocalisedText");
                await Wait(.2);
            }
            CheckGuide(Loc.Get("mobile.mode.box.toast"), "language restored");
        }
        if (!await Press(toggle) || !await Press(pan)) return;
        Check(input.ActiveMode == TouchTapMode.Pan && !Visible(tip) && !Visible(next) && Btn(toggle).Text == "?",
            "dismissing a hint silences subsequent mode hints");
        await PressRosterTarget(Btn(toggle), "open the guide by touch", true);
        CheckGuide(Loc.Get("mobile.mode.pan.toast"), "pan");
        Check(input.ActiveMode == TouchTapMode.Pan && Visible(next), "opening help leaves the map mode untouched");
        await Capture("touch-guide-map");
        foreach (var key in new[] { "hold", "roster", "scroll", "cancel", "series", "pause" })
        {
            if (!await Press(next)) return;
            CheckGuide(Loc.Get("mobile.guide." + key), key);
        }
        if (!await Press(next)) return;
        CheckGuide(Loc.Get("mobile.mode.pan.toast"), "back to live");
        if (Visible("ShellMetricPage"))
        {
            if (!await Press("ShellMetricPage")) return;
            Check(Visible("ShellOutputNote") && !Visible(tip) && !Visible(toggle) && !Visible(next),
                "the GDP explanation has the whole row");
            if (!await Press("ShellMetricPage")) return;
            CheckGuide(Loc.Get("mobile.mode.pan.toast"), "overview restored");
        }
        if (!await Press(select) || !await Press(order)) return;
        Check(input.ActiveMode == TouchTapMode.Order && input.OneShotOrderMode, "first order is one-shot");
        CheckGuide(Loc.Get("mobile.guide.no_army"), "no army");
        if (!await Press(order)) return;
        Check(input.IsStickyOrder && Fits(Btn(order)), "pressing active Order switches to the fitted series caption");
        CheckGuide(Loc.Get("mobile.mode.order.sticky.toast"), "series active");
        if (!await Press(select)) return;
        Check(!input.IsStickyOrder && !input.OneShotOrderMode && Btn(order).Text == Loc.Get("mobile.mode.order.sticky"),
            "inactive Order displays the remembered preference");
        if (!await Press(order)) return;
        Check(input.IsStickyOrder, "returning to Order matches its caption");
        if (!await Press(box)) return;

        var map = world.ProvinceMap;
        var centre = map.CenterOf(units[0].ProvinceId);
        game.VerificationContinuityView(false, centre.Latitude, centre.Longitude, 5.4f);
        await Wait(.25);
        var point = canvas.GetCenter();
        int boxes = 0;
        void BoxCompleted(Rect2 rect) { if (rect.HasPoint(point)) boxes++; }
        input.BoxSelectCompleted += BoxCompleted;
        try { Drag(point - new Vector2(130, 100), new Vector2(260, 200)); }
        finally { input.BoxSelectCompleted -= BoxCompleted; }
        await Wait(.25);
        Check(boxes == 1, "one finger draws exactly one selection box around the map centre");
        Check(!game.VerificationOrderSelectionEmpty, "the gesture selects real formations under the box");
        if (!await Press(select)) return;
        game.VerificationPickOrderUnits(units);
        await Wait(.3);
        Check(game.VerificationOrderSelection(units), "real army selection contains every requested division");
        CheckGuide(Loc.Format("mobile.guide.selected.paused", units.Length), "army");
        await Capture("touch-guide-army");
        if (!await Press("ArmyTapOrder")) return;
        Check(input.IsSingleArmyOrder && !input.IsStickyOrder && game.VerificationOrderArmed &&
            Btn(order).Text == Loc.Get("mobile.mode.order.oneshot") && Btn("ArmyTapOrder").Text == Loc.Get("army.strip.cancel"),
            "army strip arms a single target over the stored series preference");
        CheckGuide(Loc.Get("mobile.mode.order.oneshot.toast"), "aim");
        Check(Loc.Get("mobile.mode.order.oneshot.toast").Contains('\n') &&
            label.Text.Contains(Loc.Get("army.strip.cancel"), StringComparison.Ordinal),
            "the mobile override points to the visible Cancel button");
        await Capture("touch-guide-aim");
        if (!await Press("ArmyTapOrder")) return;
        Check(!game.VerificationOrderArmed && input.ActiveMode == TouchTapMode.Select &&
            Btn(order).Text == Loc.Get("mobile.mode.order.sticky") && game.VerificationOrderSelection(units),
            "Cancel restores selection and the stored preference");
        if (!await Press("ArmyStripRoster") || !await Press("ArmyChooseSeveral")) return;
        CheckGuide(Loc.Get("mobile.guide.draft"), "draft");
        await Capture("touch-guide-roster");
        var apply = Btn("ArmyChooseApply");
        var list = Find("ArmyRosterFrame")?.FindChildren("*", "ScrollContainer", true, false)
            .OfType<ScrollContainer>().FirstOrDefault(s => s.IsVisibleInTree());
        var first = game.VerificationRosterButton(units[0].Id);
        if (list is null)
            for (Node node = first?.GetParent(); node is not null; node = node.GetParent())
                if (node is ScrollContainer scroll) { list = scroll; break; }
        Check(list is not null && first is not null && apply?.Disabled == true, "touch subgroup starts with no rows marked");
        if (list is null || first is null || apply is null) return;
        list.ScrollVertical = 0;
        await Wait(.2);
        var from = first.GetGlobalTransformWithCanvas() * (first.Size * .5f);
        Drag(from, new Vector2(0, -85));
        await Wait(.2);
        Check(list.ScrollVertical > 0 && apply.Disabled && game.VerificationOrderSelection(units),
            "swiping over a row scrolls without marking or ordering it");
        list.ScrollVertical = 0;
        await Wait(.2);
        await PressRosterTarget(game.VerificationRosterButton(units[0].Id), "first recipient", true);
        await PressRosterTarget(game.VerificationRosterButton(units[1].Id), "second recipient", true);
        Check(!apply.Disabled && game.VerificationOrderSelection(units), "taps change only the draft until Apply");
        if (!await Press("ArmyChooseApply")) return;
        Check(game.VerificationOrderSelection(units.Take(2).ToArray()), "Apply leaves exactly two recipients");
        CheckGuide(Loc.Format("mobile.guide.selected.paused", 2), "subgroup");
        Check(CampaignFingerprint.Of(world) == baseline && world.Commands.Count == 0,
            "help, scroll, selection and cancellation leave the campaign unchanged");

        game.VerificationResetArmyOrdersPanel();
        var player = world.Player;
        bool Owned(int p) => p > 0 && p <= map.ProvinceCount && !map.IsWater(p) &&
            map.ProvinceToNation[p] == player.MapIndex && world.ProvinceController[p] == player.MapIndex;
        var candidates = units.Where(a => Owned(a.ProvinceId))
            .SelectMany(a => map.LandNeighbors[a.ProvinceId].Where(Owned).Select(p => (Unit: a, Target: p)));
        foreach (var (unit, target) in candidates.Take(60))
        {
            var position = map.CenterOf(target);
            game.VerificationContinuityView(false, position.Latitude, position.Longitude, 5.4f);
            if (!globe.VerificationPickAt(point, out var pick) || pick.ProvinceId != target) continue;
            game.VerificationPickOrderUnits(new[] { unit });
            await Wait(.25);
            if (!await Press("ArmyTapOrder")) return;
            var origin = unit.ProvinceId;
            var before = world.ElapsedDays;
            var sent = new List<ICampaignCommand>();
            var prior = world.Commands.SubmitInterceptor;
            world.Commands.SubmitInterceptor = command => { sent.Add(command); return prior?.Invoke(command) ?? false; };
            try
            {
                Finger(point, true);
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                Finger(point, false);
                await Wait(.4);
            }
            finally { world.Commands.SubmitInterceptor = prior; }
            Check(sent.Count == 1 && sent[0] is MoveArmyCommand move && move.ArmyId == unit.Id &&
                move.TargetProvinceId == target && move.Result == ArmyMoveResult.Issued, "one map touch submits one real march");
            Check(world.IsPaused && world.ElapsedDays == before && unit.ProvinceId == origin &&
                unit.DirectOrder && unit.OrderProvinceId == target, "the route is set while the paused division stays put");
            Check(!game.VerificationOrderArmed && input.ActiveMode == TouchTapMode.Select && !input.OneShotOrderMode,
                "the single target returns to Select and preserves the toolbar lock");
            CheckGuide(Loc.Get("mobile.guide.route"), "paused route");
            await Capture("touch-guide-march");
            return;
        }
        Check(false, "a real neighboring destination can be targeted on the map");
    }
}
