using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    private async Task ConfigureVerificationWindow()
    {
        var root = GetTree().Root;
        if (!int.TryParse(System.Environment.GetEnvironmentVariable("DOF_ORDER_WIDTH"), out var width)) return;
        if (width is < 1000 or > 3840) throw new ArgumentOutOfRangeException(nameof(width));
        root.Mode = Window.ModeEnum.Windowed;
        await Wait(.15);
        root.Size = new Vector2I(width, width < 1800 ? 720 : 1080);
        await Wait(.25);
        Check(root.Size.X == width, $"requested window is active ({root.Size})");
    }

    private async Task VerifyMenuSettingsGestures(MainMenuScene menu)
    {
        await ConfigureVerificationWindow();
        menu.Call("ShowSettings");
        await Wait(.35);
        var scroll = menu.FindChild("SettingsContentsScroll", true, false) as ScrollContainer;
        var list = scroll?.FindChild("SettingsContentsList", true, false) as VBoxContainer;
        Check(scroll is not null && list is not null && scroll.IsVisibleInTree(), "Settings contents open");
        if (scroll is null || list is null) return;
        var viewport = menu.GetViewport();
        var touch = Platform.PlatformProfile.Current?.IsTouchPrimary == true;
        var bar = scroll.GetVScrollBar();
        Button[] VisibleButtons() => list.GetChildren().OfType<Button>().Where(b =>
            b.IsVisibleInTree() && scroll.GetGlobalRect().HasPoint(b.GetGlobalRect().GetCenter())).ToArray();
        void Mouse(Vector2 point, MouseButton key, bool pressed)
        {
            viewport.PushInput(new InputEventMouseButton
            {
                ButtonIndex = key, Position = point, GlobalPosition = point, Pressed = pressed,
                ButtonMask = pressed && key == MouseButton.Left ? MouseButtonMask.Left : 0
            }, true);
        }
        void Swipe(Vector2 point, float dy)
        {
            if (!touch)
            {
                var button = dy < 0 ? MouseButton.WheelDown : MouseButton.WheelUp;
                Mouse(point, button, true);
                Mouse(point, button, false);
                return;
            }
            viewport.PushInput(new InputEventScreenTouch { Index = 0, Position = point, Pressed = true }, true);
            var delta = new Vector2(0, dy / 6f);
            for (var i = 1; i <= 6; i++)
                viewport.PushInput(new InputEventScreenDrag { Index = 0, Position = point + delta * i, Relative = delta }, true);
            viewport.PushInput(new InputEventScreenTouch { Index = 0, Position = point + delta * 6f, Pressed = false }, true);
        }
        var visible = VisibleButtons();
        GD.Print($"SETTINGS_INPUT lang={Loc.Language} touch={touch} viewport={viewport.GetVisibleRect().Size} rail={scroll.GetGlobalRect()} buttons={visible.Length} max={bar.MaxValue} page={bar.Page}");
        Check(visible.Length >= 2, "at least two section buttons fit");
        if (visible.Length < 2) return;
        if (touch && viewport.GetVisibleRect().Size.Y >= 700)
        {
            var complete = visible.Count(b => scroll.GetGlobalRect().Encloses(b.GetGlobalRect()) && b.Size.Y >= 44);
            Check(complete >= 8, $"touch Settings shows at least eight whole categories ({complete})");
        }
        var selected = visible[visible.Length / 2];
        var centre = selected.GetGlobalRect().GetCenter();
        var target = selected.Name.ToString()["SettingsSection_".Length..];
        Mouse(centre, MouseButton.Left, true);
        Mouse(centre, MouseButton.Left, false);
        await Wait(.25);
        Check(menu.VerificationSettingsSection == target, "clicking a section changes the page");
        await Capture("settings-selected");
        if (bar.MaxValue > bar.Page + 1)
        {
            var start = scroll.ScrollVertical;
            Swipe(selected.GetGlobalRect().GetCenter(), -120);
            var down = scroll.ScrollVertical;
            await Wait(.2);
            Check(down > start && scroll.ScrollVertical > start, $"swipe on active section scrolls and stays ({start} to {down} to {scroll.ScrollVertical})");
            var before = scroll.ScrollVertical;
            var next = VisibleButtons().FirstOrDefault(b => b != selected);
            Check(next is not null, "another category can be reached");
            if (next is not null) Swipe(next.GetGlobalRect().GetCenter(), 120);
            Check(scroll.ScrollVertical < before, "reverse swipe works on another category");
            await Wait(.30);
            Check(menu.VerificationSettingsSection == target, "scrolling changes neither section nor search");
        }
        else Check(!touch || VisibleButtons().Length == list.GetChildCount(), "all sections fit without scrolling");
        if (touch)
        {
            var nextPage = (Button)menu.FindChild("SettingsNext", true, false);
            var prevPage = (Button)menu.FindChild("SettingsPrevious", true, false);
            int steps = list.GetChildCount();
            while (!nextPage.Disabled && steps-- > 0) nextPage.EmitSignal(BaseButton.SignalName.Pressed);
            await Wait(.25);
            var last = list.GetChildren().OfType<Button>().Last();
            GD.Print($"SETTINGS_LAST current={menu.VerificationSettingsSection} last={last.Name} y={last.Position.Y} shown={last.GetGlobalRect()} scroll={scroll.ScrollVertical} nextDisabled={nextPage.Disabled}");
            Check(nextPage.Disabled && scroll.GetGlobalRect().Encloses(last.GetGlobalRect()) &&
                last.Name.ToString() == "SettingsSection_" + menu.VerificationSettingsSection,
                "last category is reachable via the fixed controls");
            prevPage.EmitSignal(BaseButton.SignalName.Pressed);
            await Wait(.15);
            Check(!nextPage.Disabled && last.Name.ToString() != "SettingsSection_" + menu.VerificationSettingsSection,
                "fixed previous and next buttons stay usable after changing sections");
        }
        menu.Call("OpenSettingsSection", "video");
        await Wait(.25);
        await Capture("settings-graphics");
        if (touch)
        {
            var help = menu.FindChildren("SettingHelp_*", "Button", true, false).OfType<Button>().FirstOrDefault();
            Check(help is not null && help.Size.Y >= 44, "settings expose an explicit touch explanation");
            if (help is not null)
            {
                var name = help.Name.ToString().Replace("SettingHelp_", "SettingNote_");
                var note = menu.FindChild(name, true, false) as Label;
                Check(note is { Visible: false }, "the page starts with its actual controls in view");
                help.ButtonPressed = true;
                await Wait(.15);
                Check(note?.IsVisibleInTree() == true && note.Text.Length > 0, "a tap reveals the full explanation");
                help.ButtonPressed = false;
                await Wait(.15);
                Check(note is { Visible: false }, "a second tap closes the explanation");
            }
            var saver = (Button)menu.FindChild("Preset_phone_cool", true, false);
            saver.EmitSignal(BaseButton.SignalName.Pressed);
            await Wait(.4);
            saver = (Button)menu.FindChild("Preset_phone_cool", true, false);
            var selectedLabel = (Label)menu.FindChild("SelectedPreset", true, false);
            Check(saver.ButtonPressed && saver.Text.Contains("30") && saver.Text.Contains("75") &&
                selectedLabel.Text.Contains("20") && SettingsCatalog.Chosen("max_fps") == "30" &&
                SettingsCatalog.Chosen("rest_fps") == "20", "active preset and actual limits agree after page rebuild");
            await Capture("settings-battery");
            var video = (Button)menu.FindChild("SettingsSection_video", true, false);
            Check(VisibleButtons().Contains(video), "current category remains visible after a graphics change");
            Swipe(video.GetGlobalRect().GetCenter(), 120);
            Check(scroll.ScrollVertical < bar.MaxValue - bar.Page, "can swipe back after a graphics change");
        }
        menu.Call("HideSettings");
        await Wait(.1);
        Check(!scroll.IsVisibleInTree(), "menu settings close after a swipe");
    }
}

public partial class MainMenuScene
{
    internal string VerificationSettingsSection => _settingsCategory;
}
