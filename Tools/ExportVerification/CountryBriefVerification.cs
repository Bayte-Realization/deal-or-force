// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    private async Task VerifyCountryBrief(DealOrForceGame game)
    {
        if (!HasIsolatedDocuments) throw new InvalidOperationException("Isolated profile required.");
        await ConfigureVerificationWindow();
        bool touch = Platform.PlatformProfile.Current?.IsTouchPrimary == true;
        bool classic = System.Environment.GetEnvironmentVariable("DOF_ORDER_SHELL") == "classic";
        bool russian = System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE") == "russian";
        Loc.Language = russian ? "russian" : "english";
        game.Call("RefreshLocalisedText");
        game.VerificationPause();
        game.VerificationOrderObserver(false);
        CloseTourScreens(game);
        var world = game.VerificationWorld;
        var country = world.NationByTag("DEU");
        var movement = world.Nations.First(n => n.Movement is { Landless: true, Dissolved: false });
        world.AccessGate.EnterWrite();
        try
        {
            world.FinishStep();
            world.ConfigureSinglePlayer(world.NationByTag("POL").Id);
            world.IsPaused = true;
            country.CustomName = russian ? "Федеративная Демократическая Республика Северных и Южных Островов" :
                "Federal Democratic Republic of the Northern and Southern Islands";
            movement.CustomName = russian ? "Объединённое движение за независимость Восточного Архипелага" :
                "United Movement for the Independence of the Eastern Archipelago";
        }
        finally { world.AccessGate.ExitWrite(); }
        game.ApplySettingChoice("ui_shell", classic ? "classic" : "new");
        await Wait(.6);
        var fingerprint = CampaignFingerprint.Of(world);
        var canvas = game.GetViewport().GetVisibleRect();
        Check(game.IsNewShellActive != classic, "chosen shell active");
        Control Find(string name) => game.FindChild(name, true, false) as Control;
        Rect2 Area(Control c) => c.GetGlobalTransformWithCanvas() * new Rect2(Vector2.Zero, c.Size);

        void FullName(Label name, string expected, string location)
        {
            if (name?.IsVisibleInTree() != true) { Check(false, location + " title visible"); return; }
            var box = Area(name);
            var lines = name.GetLineCount();
            bool visible = name.Text == expected && lines <= name.GetVisibleLineCount() &&
                (name.MaxLinesVisible < 0 || lines <= name.MaxLinesVisible) && canvas.Grow(1).Encloses(box);
            if (lines == 1) visible &= name.GetThemeFont("font").GetStringSize(expected,
                fontSize: name.GetThemeFontSize("font_size")).X <= name.Size.X + 2;
            for (var p = name.GetParent() as Control; p != null; p = p.GetParent() as Control)
                if (p.ClipContents && !Area(p).Grow(2).Encloses(box)) visible = false;
            GD.Print($"COUNTRY_BRIEF {location} box={box} lines={lines}/{name.GetVisibleLineCount()} max={name.MaxLinesVisible} visible={visible}");
            Check(visible, location + " full title stays on the page");
        }

        async Task ReadTip(Control flag, string key, string location)
        {
            if (flag?.IsVisibleInTree() != true) { Check(false, location + " flag visible"); return; }
            var at = Area(flag).GetCenter();
            var root = game.GetTree().Root;
            var point = root.GetFinalTransform() * at;
            void Move(Vector2 pos) => Input.ParseInputEvent(new InputEventMouseMotion { Position = pos, GlobalPosition = pos });
            // The first event on a phone is a touch. Pre-positioning the mouse
            // over the flag hides bugs that depend on the last hovered control.
            Move(touch ? new Vector2(5, 5) : point);
            await Wait(.14);
            if (touch) Input.ParseInputEvent(new InputEventScreenTouch { Index = 0, Position = point, Pressed = true });
            await Wait(touch ? .61 : .8);
            var text = TooltipKeeper.VisibleTextFor(game);
            GD.Print($"COUNTRY_TIP {location} hit={root.GuiGetHoveredControl()?.Name} at={at} mouse={root.GetMousePosition()} emulate={Input.EmulateMouseFromTouch} hold={Input.IsMouseButtonPressed(MouseButton.Left)} chars={text.Length}");
            Check(text.Contains(key, StringComparison.Ordinal) && text.Length < 185 && text.Count(c => c == '\n') < 4,
                location + " compact flag brief from input");
            if (text.Length != 0) await Capture("country-brief-" + location);
            if (touch) Input.ParseInputEvent(new InputEventScreenTouch { Index = 0, Position = point, Pressed = false });
            await Wait(.18);
            if (touch) Check(text.Length > 0 && TooltipKeeper.VisibleTextFor(game) == text,
                location + " brief remains readable after release");
            TooltipKeeper.DismissFor(game);
            Move(new Vector2(5, 5));
            await Wait(.16);
        }

        game.VerificationIdentityPanel(country);
        await Wait(.75);
        var title = game.FindChildren("*", "Label", true, false).OfType<Label>()
            .FirstOrDefault(n => n.IsVisibleInTree() && n.Text == country.DisplayName);
        FullName(title, country.DisplayName, "country");
        await Capture("country-brief-title");
        await ReadTip(classic ? game.VerificationClassicCountryFlag : Find("ShellDossierEmblem"), country.Tag, "header");
        if (!classic)
        {
            var panel = Find("ShellWorkPanel");
            var tab = panel?.FindChildren("*", "Button", true, false).OfType<Button>()
                .FirstOrDefault(b => b.Text == Loc.Get("Diplomacy"));
            tab?.EmitSignal(BaseButton.SignalName.Pressed);
            await Wait(.45);
            var view = Find("WorkPanelBodyScroll") as ScrollContainer;
            var bloc = Find("ShellDipOrganization") as Button;
            var tile = Find("ShellDipFlag_*") as Button;
            if (bloc != null && view != null)
            {
                view.EnsureControlVisible(bloc);
                await Wait(.25);
                await ReadTip(bloc, bloc.TooltipText.Split('\n')[0], "bloc");
            }
            else Check(false, "organisation pill found");
            if (tile != null && view != null)
            {
                view.EnsureControlVisible(tile);
                await Wait(.25);
                await ReadTip(tile, tile.TooltipText.Split('\n')[0], "ally");
            }
            else Check(false, "flag tile found");
            Check(title?.IsVisibleInTree() == true && title.Text == country.DisplayName, "hold never switches country");
            game.CloseNewShellWorkPanel(false);
        }
        else game.Call("CloseMapSelection");
        await Wait(.32);
        game.VerificationOpenDiplomacy(country.Tag);
        await Wait(.6);
        if (touch)
        {
            var countries = Find("DiplomacyListRows");
            var listRows = countries.GetChildren().OfType<Button>().Where(b => b.IsVisibleInTree()).Take(9).ToArray();
            foreach (var b in listRows)
                GD.Print($"COUNTRY_HEIGHT {b.Name} {b.Size.Y:0.0} {(b.FindChild("DiplomacyCountryName", true, false) as Label)?.Text}");
            Check(listRows.Length >= 7 && listRows.All(b => b.Size.Y < 88), "country rows settle without empty space");
            await VerifyCountryRowReuse(game.VerificationCountryListRow);
            var search = Find("DiplomacySearch") as LineEdit;
            search.Text = country.Tag;
            search.EmitSignal(LineEdit.SignalName.TextChanged, search.Text);
            await Wait(.5);
            var row = Find("DiplomacyListRows")?.GetChildren().OfType<Button>()
                .FirstOrDefault(b => b.IsVisibleInTree() && (b.FindChild("DiplomacyCountryName", true, false) as Label)?.Text == country.DisplayName);
            if (row == null) { Check(false, "visible DEU entry"); return; }
            await ReadTip(row, country.Tag, "list");
            Check(row.IsVisibleInTree(), "press and hold leaves the country list open");
            await VerifyBusyHold(game, row, country.Tag);
            await VerifyBusyHold(game, row, country.Tag, repeated: true);
            await PressRosterTarget(row, "open with a short tap after the hold", true);
            await Wait(.45);
        }
        FullName(Find("DiplomacyDossierName") as Label, country.DisplayName, "diplomacy");
        await ReadTip(game.VerificationDiplomacyFlag, country.Tag, "diplomacy");
        game.Call("CloseDiplomacyScreen");
        await Wait(.3);
        game.VerificationIdentityPanel(movement);
        await Wait(.6);
        FullName(Find("MovementIdentity") as Label, movement.DisplayName, "movement");
        var movementBox = Area(Find("MovementPanel"));
        GD.Print($"MOVEMENT_DOCK {movementBox} visible at {canvas.Size}");
        Check(canvas.Grow(1).Encloses(movementBox), "movement panel fits the viewport");
        if (touch) Check(movementBox.Size.Y >= canvas.Size.Y * (classic ? .50f : .65f), "movement uses the available height");
        await ReadTip(Find("MovementFlag"), movement.Tag, "movement-flag");
        await Capture("country-brief-movement");
        Check(CampaignFingerprint.Of(world) == fingerprint, "reading names and holding flags leaves campaign unchanged");
    }

    // Let Godot do two real layouts. Setting Size on a child of a Container
    // directly is overwritten before its wrapped lines can be measured.
    private async Task VerifyCountryRowReuse(DiplomacyRow sample)
    {
        var (name, identity) = (sample.Name, sample.Identity);
        var original = (name.SizeFlagsHorizontal, name.CustomMinimumSize, identity.Text);
        var flags = identity.SizeFlagsHorizontal;
        var minimum = identity.CustomMinimumSize;
        try
        {
            name.SizeFlagsHorizontal = identity.SizeFlagsHorizontal = Control.SizeFlags.ShrinkBegin;
            name.CustomMinimumSize = new Vector2(name.Size.X, 0);
            identity.CustomMinimumSize = new Vector2(56, 0);
            identity.Text = "Culture and religion of the next country in the list";
            await Wait(.3);
            DiplomacyListController.FitDiplomacyName(sample);
            await Wait(.15);
            var narrow = sample.Select.Size.Y;
            var width = identity.Size.X;
            identity.SizeFlagsHorizontal = flags;
            identity.CustomMinimumSize = new Vector2(minimum.X, identity.CustomMinimumSize.Y);
            await Wait(.3);
            GD.Print($"REUSED_COUNTRY width={width}->{identity.Size.X} lines={identity.GetLineCount()} height={narrow}->{sample.Select.Size.Y}");
            Check(narrow > 88 && sample.Select.Size.Y < 88 && identity.GetLineCount() <= identity.GetVisibleLineCount(),
                $"reused row shrinks as the identity column settles ({narrow:0} to {sample.Select.Size.Y:0})");
        }
        finally
        {
            (name.SizeFlagsHorizontal, name.CustomMinimumSize, identity.Text) = original;
            identity.SizeFlagsHorizontal = flags;
            identity.CustomMinimumSize = minimum;
            DiplomacyListController.FitDiplomacyName(sample);
        }
    }

    // Both touch events can arrive without a free processing frame in between.
    // Keep input delivery live and skip only the tooltip's polling loop.
    private async Task VerifyBusyHold(DealOrForceGame game, Button row, string tag, bool repeated = false)
    {
        var root = game.GetTree().Root;
        var keeper = root.GetNode<TooltipKeeper>("TooltipKeeper");
        var pos = root.GetFinalTransform() * (row.GetGlobalTransformWithCanvas() * new Vector2(26, row.Size.Y * .5f));
        keeper.SetProcess(false);
        try
        {
            Input.ParseInputEvent(new InputEventScreenTouch { Index = 0, Position = pos, Pressed = true });
            await Wait(.50);
            // Samsung trace: a second touch-down, same index and no new mouse-down,
            // roughly 500 ms after the first. The next mouse-up is the original release.
            if (repeated)
                keeper._Input(new InputEventScreenTouch { Index = 0, Position = pos, Pressed = true });
            await Wait(.10);
            Input.ParseInputEvent(new InputEventScreenTouch { Index = 0, Position = pos, Pressed = false });
            await Wait(.2);
            Check(row.IsVisibleInTree() && TooltipKeeper.VisibleTextFor(game).Contains(tag, StringComparison.Ordinal),
                $"release after a missed frame reads the flag without opening the dossier, repeated={repeated}");
        }
        finally
        {
            keeper.SetProcess(true);
            TooltipKeeper.DismissFor(game);
        }
    }
}

public partial class DealOrForceGame
{
    internal Control VerificationClassicCountryFlag => _countryCardFlag;
    internal Control VerificationDiplomacyFlag => _diplomacyDossierFlag;
    internal DiplomacyRow VerificationCountryListRow => _diplomacyRows.First(row => row.Select.IsVisibleInTree());
    internal void VerificationIdentityPanel(Nation nation)
    {
        if (nation.Movement is { Landless: true }) ShowMovement(nation);
        else if (IsNewShellActive) OpenNewShellCountryDossier(nation);
        else ShowMapSelection(new GlobePick(nation, null, -1, 0, 0));
    }
}
