using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // --verify-build --verify-construction-placement-only --verify-construction-escape
    // Exercise the standalone workspace, not the catalogue's map placement tool.
    private async Task VerifyConstructionEscape(DealOrForceGame game)
    {
        if (!HasIsolatedDocuments) throw new InvalidOperationException("Construction probe needs isolated documents.");
        var world = game.VerificationWorld;
        var viewport = game.GetViewport();
        var player = world.NationByTag("POL") ?? world.NationByTag("RUS");
        Check(player is not null, "construction escape uses a landed country");
        if (player is null) return;
        game.VerificationPause();
        world.ConfigureSinglePlayer(player.Id);
        game.VerificationOrderObserver(false);
        CloseTourScreens(game);
        game.VerificationSelectPlayerCountry();
        if (System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE") is { Length: > 0 } language)
        {
            Loc.Language = language;
            game.Call("RefreshLocalisedText");
        }
        SettingsCatalog.Store("ui_shell", "new");
        game.Call("ApplySetting", "ui_shell");
        await Wait(.5);
        Check(game.IsNewShellActive && world.IsPaused, "paused new-shell session");
        var role = "player";
        var economy = "ShellEconomyWorkspacePanel";
        var construction = "ShellConstructionWorkspacePanel";
        Control Named(string id) => game.FindChild(id, true, false) as Control;
        bool Shown(string id) => Named(id)?.IsVisibleInTree() == true;
        bool Open() => game.IsNewShellConstructionOpen && Shown(construction);
        bool Clear() => !game.IsNewShellConstructionOpen && !Shown(construction) &&
            !game.IsNewShellEconomyOpen && !Shown(economy);
        bool Safe() => world.IsPaused && !game.VerificationConstructionPauseVisible;
        void Trace(string step) => GD.Print($"CONSTRUCTION_ESC step={step} mode={role} lang={Loc.Language} " +
            $"window={GetTree().Root.Size} economy={game.IsNewShellEconomyOpen} construction={game.IsNewShellConstructionOpen} " +
            $"screen={game.VerificationConstructionScreen} focus={viewport.GuiGetFocusOwner()?.Name} hover={viewport.GuiGetHoveredControl()?.Name} " +
            $"pause={game.VerificationConstructionPauseVisible} paused={world.IsPaused} " +
            $"regions={(Named("ShellConstructionRegionSelect") as OptionButton)?.ItemCount} player={world.Player?.Tag}");
        Vector2 Centre(Control control) => control.GetGlobalTransformWithCanvas() * (control.Size * .5f);
        bool Target(Control control, string id)
        {
            if (control is null || !control.IsVisibleInTree() || control is BaseButton { Disabled: true })
            {
                Check(false, "construction control missing or disabled: " + id);
                return false;
            }
            var point = Centre(control);
            viewport.PushInput(new InputEventMouseMotion { Position = point }, true);
            var hit = viewport.GuiGetHoveredControl();
            var reached = hit == control || hit is not null && control.IsAncestorOf(hit);
            Check(reached, $"actual pointer reaches {id} at {point} (hit={hit?.Name})");
            return reached;
        }
        async Task<bool> Click(Control control, string id)
        {
            if (!Target(control, id)) return false;
            var point = Centre(control);
            viewport.PushInput(new InputEventMouseButton { Position = point, ButtonIndex = MouseButton.Left,
                ButtonMask = MouseButtonMask.Left, Pressed = true }, true);
            viewport.PushInput(new InputEventMouseButton { Position = point, ButtonIndex = MouseButton.Left,
                Pressed = false }, true);
            await Wait(.18);
            Trace(id);
            return true;
        }
        async Task<bool> Enter(string step)
        {
            if (!await Click(Named("ShellRail_Economy"), "economy-" + step)) return false;
            var ready = game.IsNewShellEconomyOpen && Shown(economy) && Safe();
            Check(ready, "economy opens via navigation rail " + step);
            if (!ready) return false;
            // This tab has no name. Restrict the localized match to the real economy tab strip.
            var tabs = Named("ShellEconomyBudgetTab")?.GetParent();
            var build = tabs?.GetChildren().OfType<Button>().FirstOrDefault(b => b.Text == Loc.Get("shell.tab_build"));
            if (!await Click(build, "construction-" + step)) return false;
            var opened = Open() && !game.IsNewShellEconomyOpen && !Shown(economy) && Safe();
            Check(opened, "construction replaces economy without opening Pause " + step);
            return opened;
        }
        async Task Escape(Viewport receiver, string step)
        {
            Trace("before-" + step);
            // A PopupMenu receives ui_cancel via its native window route. Direct
            // Viewport.PushInput bypasses that route on an embedded subwindow.
            foreach (var down in new[] { true, false })
            {
                var key = new InputEventKey { Keycode = Key.Escape, PhysicalKeycode = Key.Escape, Pressed = down };
                if (receiver is PopupMenu) Input.ParseInputEvent(key);
                else receiver.PushInput(key, true);
            }
            await Wait(.22);
            Trace(step);
            Check(Safe(), "Escape never opens the pause menu or resumes time " + step);
        }
        async Task<bool> Closed(string step)
        {
            var ok = Clear() && Safe();
            Check(ok, "back to map after " + step);
            if (!ok) await Capture("construction-escape-failed-" + step);
            return ok;
        }
        async Task<bool> Filter()
        {
            if (!await Click(Named("ShellBuildCat_Industry"), "industry-" + role) ||
                !await Click(Named("ShellBuildCat_All"), "all-" + role)) return false;
            Check(Open() && Safe(), "All remains in construction " + role);
            await Capture("construction-escape-all-" + role);
            await Escape(viewport, "filter-" + role);
            return await Closed("filter-" + role);
        }

        var before = CampaignFingerprint.Of(world);
        var projects = world.Construction.Count;
        if (!await Enter("player")) return;
        var regions = Named("ShellConstructionRegionSelect") as OptionButton;
        Check(regions is { ItemCount: > 0 }, "normal country has selectable regions");
        if (!await Filter()) return;

        if (!await Enter("search")) return;
        var search = Named("ShellConstructionSearch") as LineEdit;
        if (!await Click(search, "search-focus")) return;
        Check(viewport.GuiGetFocusOwner() == search, "click focuses construction search");
        viewport.PushInput(new InputEventKey { Keycode = Key.Z, PhysicalKeycode = Key.Z, Unicode = 'z', Pressed = true }, true);
        viewport.PushInput(new InputEventKey { Keycode = Key.Z, PhysicalKeycode = Key.Z, Pressed = false }, true);
        await Wait(.12);
        Check(search.Text.Length > 0 && search.HasFocus(), "construction search really received typed text");
        await Escape(viewport, "search");
        if (Open())
        {
            Check(!search.HasFocus(), "first Escape releases the search field");
            if (search.HasFocus()) return;
            await Escape(viewport, "search-after-blur");
        }
        if (!await Closed("search")) return;

        if (!await Enter("close-button") ||
            !await Click(Named("CloseShellConstructionWorkspace"), "close-button") ||
            !await Closed("close-button")) return;
        await Capture("construction-escape-map");

        if (!await Enter("rmb")) return;
        var all = Named("ShellBuildCat_All");
        if (!Target(all, "all-rmb")) return;
        var heldAt = viewport.GetFinalTransform() * Centre(all);
        try
        {
            Input.ParseInputEvent(new InputEventMouseButton { ButtonIndex = MouseButton.Right,
                ButtonMask = MouseButtonMask.Right, Position = heldAt, Pressed = true });
            await Wait(.1);
            Check(Input.IsMouseButtonPressed(MouseButton.Right), "right mouse is held before Escape");
            if (Open()) await Escape(viewport, "rmb");
            else Trace("rmb-alone-closed");
        }
        finally
        {
            Input.ParseInputEvent(new InputEventMouseButton { ButtonIndex = MouseButton.Right,
                Position = heldAt, Pressed = false });
        }
        await Wait(.15);
        if (!await Closed("rmb-release")) return;

        if (!await Enter("popup")) return;
        regions = Named("ShellConstructionRegionSelect") as OptionButton;
        if (!await Click(regions, "region-picker")) return;
        var popup = regions.GetPopup();
        Check(popup.Visible && Open(), "regional menu is open above the workspace");
        if (!popup.Visible) return;
        await Escape(popup, "popup");
        Check(!popup.Visible && Open(), "first Escape dismisses only the regional popup");
        if (popup.Visible || !Open()) return;
        await Escape(viewport, "after-popup");
        if (!await Closed("after-popup")) return;
        Check(world.Construction.Count == projects && CampaignFingerprint.Of(world) == before,
            "all construction exit routes leave the paused campaign unchanged");

        game.VerificationBeginObserving();
        game.VerificationPause();
        await Wait(.35);
        world = game.VerificationWorld;
        Check(world.ObserverMode && world.HumanSeats.Count == 0 && world.Player is null, "observer has no seat");
        var empty = world.Nations.FirstOrDefault(n => !n.Landless && n.MapIndex > 0 &&
            !world.States.Any(s => !LakeRegions.IsWaterState(s) && (s.NationMapIndex == n.MapIndex ||
                s.HeldById == n.Id && HeldRegions.Administered(world, s))));
        if (empty is not null)
        {
            game.VerificationWatchCountry(empty);
            await Wait(.25);
        }
        role = empty is null ? "observer-world" : "observer-zero";
        if (empty is null) GD.Print("CONSTRUCTION_ESC no zero-region non-landless country in this scenario; testing world observer only");
        before = CampaignFingerprint.Of(world);
        if (!await Enter(role)) return;
        if (empty is not null)
            Check(world.Player == empty && Named("ShellConstructionRegionSelect") is OptionButton { ItemCount: 0 },
                "observer really sees zero regions");
        if (!await Filter()) return;
        Check(CampaignFingerprint.Of(world) == before && world.ObserverMode && world.HumanSeats.Count == 0,
            "observer closes construction without taking control or issuing orders");
        Trace("complete");
    }
}

public partial class DealOrForceGame
{
    internal bool VerificationConstructionPauseVisible => _pauseMenuLayer is { Visible: true };
    internal string VerificationConstructionScreen => _openScreen;
}
