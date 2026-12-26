using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Platform;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // --verify-blocked-actions-only. Inspect disabled orders in a paused, isolated campaign.
    private async Task VerifyBlockedActions(DealOrForceGame game)
    {
        if (!HasIsolatedDocuments) throw new InvalidOperationException("Order help needs isolated documents.");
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
        var touch = PlatformProfile.Current?.IsTouchPrimary == true;
        var screen = game.GetViewport().GetVisibleRect();
        var nation = world.Player;
        Check(world.IsPaused && game.IsNewShellActive, $"paused orders, touch={touch} screen={screen.Size} language={Loc.Language}");
        Button Btn(string name) => game.FindChild(name, true, false) as Button;
        Window Help() => GetTree().Root.FindChild("BlockedActionHelp", true, false) as Window;
        async Task Press(Button button, string name)
        {
            if (touch) await PressRosterTarget(button, name, true);
            else await ClickCampaignIdentity(button, name);
        }
        async Task CloseHelp(Button close, string stage)
        {
            if (!touch) { await ClickCampaignIdentity(close, stage + " close"); return; }
            // Embedded Window controls report local coordinates. Deliver a physical screen
            // tap in the root viewport, just as on the command that opened the sheet.
            var root = GetTree().Root;
            Vector2 point = close.GetGlobalTransformWithCanvas() * (close.Size * .5f) + close.GetWindow().Position;
            root.PushInput(new InputEventMouseMotion { Position = point }, true);
            Check(close.GetViewport().GuiGetHoveredControl() == close, stage + " close target belongs to the explanation");
            var position = root.GetFinalTransform() * point;
            Input.ParseInputEvent(new InputEventScreenTouch { Index = 0, Position = position, Pressed = true });
            await Wait(.06);
            Input.ParseInputEvent(new InputEventScreenTouch { Index = 0, Position = position, Pressed = false });
            await Wait(.2);
            Check(Help() is null, stage + " a tap closes the explanation without leaking to the map");
        }
        async Task<bool> Inspect(string stage, string orderName, string whyName, string reason, string hint,
            string price, Func<bool> selected, bool mixed = false)
        {
            var order = Btn(orderName);
            var why = Btn(whyName);
            bool ready = order is { Disabled: true } && order.IsVisibleInTree() &&
                why is { Disabled: false } && why.IsVisibleInTree();
            Check(ready, stage + " has a visible explanation alongside a disabled command");
            if (!ready) return false;
            var fingerprint = CampaignFingerprint.Of(world);
            var funds = nation.Treasury;
            var sites = world.Construction.Count;
            bool Unchanged() => selected() && order.Disabled && world.IsPaused && world.Commands.Count == 0 &&
                nation.Treasury == funds && world.Construction.Count == sites && CampaignFingerprint.Of(world) == fingerprint;
            Check(why.Text == Loc.Get("blocked.why") && why.AccessibilityName.Length > why.Text.Length &&
                why.FocusMode == Control.FocusModeEnum.All && why.Size.Y >= (touch ? 44 : 30) &&
                why.GetCombinedMinimumSize().X <= why.Size.X + 1 && !why.GetGlobalRect().Intersects(order.GetGlobalRect()),
                $"{stage} readable target, why={why.GetGlobalRect()} order={order.GetGlobalRect()}");
            await Press(why, stage);
            await Wait(.15);
            var window = Help();
            Check(window is { Visible: true, Exclusive: true }, stage + " opens an explanation");
            if (window is null || !window.Visible) return false;
            Label Row(string name) => window.FindChild("BlockedAction" + name, true, false) as Label;
            var scroll = window.FindChild("BlockedActionScroll", true, false) as ScrollContainer;
            var close = window.FindChild("CloseBlockedActionHelp", true, false) as Button;
            var rows = new[] { Row("Subject"), Row("Price"), Row("Reason0"), Row("Hint0") };
            Check(screen.Grow(1).Encloses(new Rect2(window.Position, window.Size)) &&
                close is { Visible: true } && close.Size.X >= 44 && close.Size.Y >= 44,
                $"{stage} inside viewport with a reachable close button, bounds={window.Position}/{window.Size}");
            Check(scroll is not null && rows.All(r => r is not null && r.Text.Length > 0 &&
                r.GetLineCount() <= r.GetVisibleLineCount() && scroll.GetGlobalRect().Grow(1).Encloses(r.GetGlobalRect())),
                stage + " full subject, price, rule and next action fit");
            Check(Row("Price")?.Text == price && Row("Reason0")?.Text == reason && Row("Hint0")?.Text == hint,
                $"{stage} actual price and rule with localised route: {Row("Price")?.Text} / {Row("Reason0")?.Text} / {Row("Hint0")?.Text}");
            if (mixed)
                Check(Row("Reason1")?.Text == Loc.Format("blocked.return.group", 1, Loc.Get(ArmyHomecoming.RefusalVolunteers)) &&
                    Row("Hint1")?.Text == Loc.Get("blocked.return.volunteer") && Row("Reason2") is null &&
                    scroll.GetGlobalRect().Grow(1).Encloses(Row("Hint1").GetGlobalRect()),
                    "the mixed selection explains both distinct blockers, with separate counts and next actions");
            Check(Unchanged(), stage + " reading preserves selection, treasury, orders and fingerprint");
            await Capture("blocked-" + stage);
            if (close is null) return false;
            await CloseHelp(close, stage);
            Check(Help() is null && Unchanged(), stage + " closing preserves selection, treasury, orders and fingerprint");
            return Help() is null;
        }

        var units = world.Armies.Where(a => ArmyInteraction.CanSelect(world, a) && a.Personnel > 0 &&
            ArmyHomecoming.AssessReturn(world, a).Refusal == ArmyHomecoming.RefusalAlreadyHome).Take(2).ToArray();
        Check(units.Length == 2, "two own divisions already in the homeland");
        if (units.Length != 2) return;
        game.VerificationPickOrderUnits(units);
        await Wait(.3);
        if (!game.VerificationOrderRosterShown) await Press(Btn("ArmyStripRoster"), "show roster");
        bool ArmySelection() => game.VerificationOrderSelection(units) && !game.VerificationOrderArmed &&
            game.VerificationGlobe.VerificationArmyIdsMatch(units.Select(unit => unit.Id));
        var refusal = Loc.Format("blocked.return.group", units.Length, Loc.Get(ArmyHomecoming.RefusalAlreadyHome));
        var route = Loc.Format("blocked.return.march", Loc.Get("army.strip.move"));
        var cost = Loc.Get("blocked.return.price");
        await Capture("blocked-army-actions");
        if (!await Inspect("return", "ReturnSelectedToHomeland", "ArmyReturnWhy", refusal, route, cost, ArmySelection)) return;
        // A temporary volunteer in the isolated fixture supplies a second real refusal.
        // No lock spans a frame and no fixture change occurs while the explanation is open.
        var original = CampaignFingerprint.Of(world);
        var sponsor = units[1].LentById;
        void SetSponsor(int id)
        {
            world.AccessGate.EnterWrite();
            try { units[1].LentById = id; }
            finally { world.AccessGate.ExitWrite(); }
        }
        try
        {
            game.VerificationClearOrderUnits();
            SetSponsor(world.NationByTag("POL").Id);
            game.VerificationPickOrderUnits(units);
            await Wait(.25);
            await Press(Btn("ArmyStripMore"), "more orders");
            foreach (var (name, key) in new[] { ("Rail", "rail"), ("Support", "support"), ("ClearQueue", "queue_clear"),
                ("Detach", "detach"), ("Return", "return"), ("Cohesion", "cohesion"), ("ReturnHome", "return_home") })
            {
                var button = Btn("ArmyStrip" + name);
                Check(button is not null && button.Text == Loc.Get("army.strip." + key) &&
                    button.AccessibilityName == button.Text && button.IsVisibleInTree() &&
                    button.GetThemeFont("font").GetStringSize(button.Text, fontSize: button.GetThemeFontSize("font_size")).X
                        <= button.Size.X - button.GetThemeStylebox("normal").GetMinimumSize().X + 1,
                    $"extra order {name} visible, localised and accessible: {button?.Text}");
            }
            await Capture("blocked-more-actions");
            var home = Loc.Format("blocked.return.group", 1, Loc.Get(ArmyHomecoming.RefusalAlreadyHome));
            if (!await Inspect("more", "ArmyStripReturnHome", "ArmyStripReturnWhy", home, route, cost, ArmySelection, mixed: true)) return;
        }
        finally { SetSponsor(sponsor); }
        Check(CampaignFingerprint.Of(world) == original, "the volunteer fixture restores the complete campaign");
        game.VerificationResetArmyOrdersPanel();
        game.OpenNewShellConstructionWorkspace();
        await Wait(.4);
        var selector = game.FindChild("ShellConstructionRegionSelect", true, false) as OptionButton;
        const BuildingKind kind = BuildingKind.Port;
        var id = BuildingCatalog.IdOf(kind);
        var inland = world.States.FirstOrDefault(s => s.NationMapIndex == nation.MapIndex && !LakeRegions.IsWaterState(s) &&
            Waterfront.Refusal(world, s.MapIndex, kind).Length > 0);
        var site = world.States.FirstOrDefault(s => Waterfront.OfRegion(world, s.MapIndex) == WaterAccess.Sea &&
            ConstructionAdmission.Refusal(world, nation, s, kind).Length == 0);
        Check(selector is not null && inland is not null && site is not null, "inland site and a legal port alternative");
        if (selector is null || inland is null || site is null) return;
        async Task SelectRegion(ScenarioState region)
        {
            int index = selector.GetItemIndex(region.MapIndex);
            selector.Select(index);
            selector.EmitSignal(OptionButton.SignalName.ItemSelected, (long)index);
            await Wait(.2);
            for (int i = 0; i < BuildingCatalog.All.Count() + 10 && Btn("ShellBuildOne_" + id) is null; i++)
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            await Wait(.15);
        }
        await SelectRegion(inland);
        if (game.FindChild("ShellConstructionCatalogScroll", true, false) is ScrollContainer catalog &&
            game.FindChild("ShellBuildCard_" + id, true, false) is Control card)
            catalog.EnsureControlVisible(card);
        await Wait(.2);
        await Capture("blocked-build-actions");
        var estimate = Loc.Format("shell.ws.build.cost_line_fmt", Fmt.Money(ConstructionCost.Of(world, nation, inland, kind)),
            ConstructionCost.ExpectedDays(world, nation, kind), Fmt.Money(ConstructionCost.WeeklyPayment(world, nation, inland, kind)));
        var suggestion = Loc.Format("blocked.build.site", site.DisplayName, Fmt.Money(ConstructionCost.Of(world, nation, site, kind)));
        if (!await Inspect("construction", "ShellBuildOne_" + id, "ShellBuildWhy_" + id,
            ConstructionAdmission.Refusal(world, nation, inland, kind), suggestion, Loc.Format("blocked.build.cost", estimate),
            () => selector.GetSelectedId() == inland.MapIndex && Btn("ShellBuildThree_" + id) is { Disabled: true })) return;
        await SelectRegion(site);
        Check(selector.GetSelectedId() == site.MapIndex && Btn("ShellBuildOne_" + id) is { Disabled: false } &&
            Btn("ShellBuildWhy_" + id) is null, "selecting the proposed site enables the real action and removes its help");
    }
}
