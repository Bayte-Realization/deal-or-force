// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Diagnostics;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    private async Task VerifyCampaignButtons(MainMenuScene menu)
    {
        await ConfigureVerificationWindow();
        var parent = new Control { Visible = false };
        menu.AddChild(parent);
        Button Make(string kind = "", bool toggle = false, Texture2D icon = null)
        {
            var b = new Button { CustomMinimumSize = new Vector2(108, 40), Text = "A", ToggleMode = toggle, Icon = icon };
            if (kind.Length > 0) b.SetMeta(kind, true);
            parent.AddChild(b);
            return b;
        }

        var flag = AtlasSurfaceSkin.ToggleLamp(false);
        var lamp = Make("atlas_tab_button", true);
        var tab = Make("atlas_tab_button", true, flag);
        var icon = Make(icon: flag);
        icon.Text = "";
        var row = Make();
        row.SetMeta("atlas_outliner_row", "text.accent");
        var nav = Make("atlas_nav_tile");
        var rail = Make("icon_above", icon: flag);
        var group = Make("atlas_outliner_group");
        var buttons = new[] { Make(), nav, lamp, tab, group, row, icon, rail, Make("atlas_round_button"), Make("atlas_music_button") };

        void Repaint(bool on)
        {
            foreach (var b in buttons) DealOrForceGame.StyleButton(b, on);
        }

        try
        {
            foreach (var on in new[] { false, true, false })
            {
                Repaint(on);
                Check(lamp.Icon == AtlasSurfaceSkin.ToggleLamp(on) && lamp.CustomMinimumSize.X == 128 &&
                    tab.Icon == flag && !tab.HasMeta("toggle_lamp") && tab.CustomMinimumSize.X == 108,
                    "toggle gets its own check mark once and a pictured tab keeps its flag");
                Check(nav.GetThemeStylebox("hover_pressed") == AtlasSurfaceSkin.NavTile(on, 2)
                    && tab.GetThemeStylebox("hover_pressed") == AtlasSurfaceSkin.TabPill(on, 2)
                    && lamp.GetThemeStylebox("hover_pressed") == AtlasSurfaceSkin.ToggleFace(on, 1)
                    && lamp.GetThemeStylebox("disabled") == AtlasSurfaceSkin.ToggleFace(on, 0)
                    && group.GetThemeStylebox("disabled") == AtlasSurfaceSkin.OutlinerGroupBar(0)
                    && row.GetThemeStylebox("hover") == AtlasSurfaceSkin.OutlinerCardRow("text.accent", 1),
                    "hover, disabled, pressed and selected faces stay distinct");
                Check(icon.IconAlignment == HorizontalAlignment.Center && icon.VerticalIconAlignment == VerticalAlignment.Center &&
                    rail.IconAlignment == HorizontalAlignment.Center && rail.VerticalIconAlignment == VerticalAlignment.Top &&
                    tab.IconAlignment == HorizontalAlignment.Left, "icons align to the caption or to their own centre");
                Check(lamp.GetThemeColor("font_color") == Ui.Colour(on ? "button.text_hover" : "text.muted") &&
                    nav.GetThemeColor("icon_normal_color") == Ui.Colour(on ? "text.accent" : "text.body_soft"),
                    "caption and rail icon retain the active palette");
            }
            lamp.ButtonPressed = true;
            Check(lamp.Icon == AtlasSurfaceSkin.ToggleLamp(true), "toggles refresh on a real state change");
            lamp.ButtonPressed = false;
            for (int pass = 0; pass < 9; pass++)
            {
                var begin = GC.GetAllocatedBytesForCurrentThread();
                var start = Stopwatch.GetTimestamp();
                for (int i = 0; i < 80; i++) Repaint((i & 1) == 1);
                var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                var bytes = GC.GetAllocatedBytesForCurrentThread() - begin;
                GD.Print(FormattableString.Invariant($"BUTTON_PAINT pass={pass} buttons={buttons.Length * 80} ms={elapsed:F3} allocated={bytes}"));
            }
            Check(lamp.CustomMinimumSize.X == 128, "repeated refresh does not accumulate padding");
            VerifyLiveButtonText(parent, tab, row);
            await VerifyButtonFocus(parent, lamp);
            if (Platform.PlatformProfile.Current?.IsTouchPrimary != true) await VerifyHoverPassage(menu);
        }
        finally { parent.QueueFree(); }
    }

    private void VerifyLiveButtonText(Control surface, Button tab, Button row)
    {
        var initial = Loc.Language;
        try
        {
            Loc.Language = "english";
            foreach (var b in new[] { tab, row })
            {
                b.Text = Loc.Get("save.archive.current");
                b.SetMeta("loc_source", "save.archive.current");
                b.SetMeta("loc_applied", b.Text);
                b.TooltipText = Ui.Tip(Loc.Get("save.archive.tip"));
                b.SetMeta("loc_tip", "save.archive.tip");
                b.SetMeta("loc_tip_applied", b.TooltipText);
            }
            row.Text = "New report";
            row.TooltipText = "Day 3";
            var search = new LineEdit();
            search.SetMeta("loc_hint", "save.archive.previous");
            surface.AddChild(search);
            Loc.Language = "russian";
            CampaignChromeRenderer.RefreshLocalisedTextTree(surface);
            Check(tab.Text == Loc.Get("save.archive.current") && tab.TooltipText == Ui.Tip(Loc.Get("save.archive.tip")) &&
                search.PlaceholderText == Loc.Get("save.archive.previous"), "button, hint and search change language together");
            Check(row.Text == "New report" && row.TooltipText == "Day 3", "a live caption and hint survive relabelling");
        }
        finally { Loc.Language = initial; }
    }

    private async Task VerifyButtonFocus(Control parent, Button button)
    {
        parent.Show();
        var view = button.GetViewport();
        using var keyboard = new InputEventKey { Pressed = true, Keycode = Key.Tab };
        using var finger = new InputEventScreenTouch { Index = 0, Pressed = true };
        ButtonFocusPresentation.Observe(view, keyboard);
        button.GrabFocus();
        await Wait(.08);
        Check(button.HasFocus(), "probe has actual keyboard focus");
        var custom = new StyleBoxFlat { BgColor = Colors.Gold };
        button.AddThemeStyleboxOverride("focus", custom);
        ButtonFocusPresentation.Observe(view, finger);
        Check(button.GetThemeStylebox("focus") is StyleBoxEmpty, "touch clears the keyboard ring");
        ButtonFocusPresentation.Observe(view, keyboard);
        Check(button.GetThemeStylebox("focus") == custom, "keyboard brings back the custom ring");
        button.SetMeta("atlas_round_button", true);
        DealOrForceGame.StyleButton(button, false);
        ButtonFocusPresentation.Observe(view, finger);
        ButtonFocusPresentation.Observe(view, keyboard);
        Check(button.GetThemeStylebox("focus") == AtlasSurfaceSkin.Focus(true), "repainting adopts the new rounded ring");
    }

    // At the right edge the date's tooltip can sit on the journal button.
    // Exercise a single direct pointer jump into that rectangle and a click
    // without waiting an extra frame for the old hint to disappear.
    private async Task VerifyHoverPassage(MainMenuScene menu)
    {
        var viewport = menu.GetViewport();
        var edge = viewport.GetVisibleRect().End.X - 170;
        var source = new Button { Position = new Vector2(edge, 5), Size = new Vector2(158, 40),
            Text = "Date", TooltipText = "Pause or resume campaign time (Space)." };
        var target = new Button { Position = new Vector2(edge, 48), Size = new Vector2(158, 32), Text = "Journal" };
        menu.AddChild(source);
        menu.AddChild(target);
        try
        {
            bool fired = false;
            target.Pressed += () => fired = true;
            await Wait(.1);
            var start = source.GetGlobalRect().End - new Vector2(92, 3);
            viewport.PushInput(new InputEventMouseMotion { Position = start }, true);
            await Wait(.85);
            Check(TooltipKeeper.VisibleTextFor(source) == source.TooltipText, "pointer opens a persistent hint near the right edge");
            await Capture("button-hover-edge");
            var at = new Vector2(start.X, start.Y + 21);
            viewport.PushInput(new InputEventMouseMotion { Position = at }, true);
            Check(viewport.GuiGetHoveredControl() == target, "the covered button receives the very first motion");
            viewport.PushInput(new InputEventMouseButton { Position = at, ButtonIndex = MouseButton.Left, Pressed = true,
                ButtonMask = MouseButtonMask.Left }, true);
            viewport.PushInput(new InputEventMouseButton { Position = at, ButtonIndex = MouseButton.Left }, true);
            Check(fired, "a hint never consumes a neighbouring button's first click");
        }
        finally
        {
            TooltipKeeper.DismissFor(menu);
            source.QueueFree();
            target.QueueFree();
        }
    }
}
