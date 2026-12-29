// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // Do not rebuild the map bar between languages. This catches stale translated sources.
    private async Task VerifyMapToggleLabelsIfRequested(DealOrForceGame game)
    {
        if (System.Environment.GetEnvironmentVariable("DOF_VERIFY_MAP_SWITCHES") != "1") return;
        var world = game.VerificationWorld;
        var before = CampaignFingerprint.Of(world);
        var original = Loc.Language;
        game.ApplySettingChoice("ui_shell", "classic");
        await Wait(.3);
        CloseTourScreens(game);
        var panel = (Control)game.FindChild("MapControls", true, false);
        var trade = (Button)panel.FindChild("MapVisualToggle_map_trade_traffic", true, false);
        var pass = 0;
        foreach (var language in new[] { "english", "russian", "french", "italian", "german",
            "spanish", "portuguese", "hindi", "turkish", "chinese_simplified", "chinese_traditional",
            "cantonese", "english" })
        {
            Loc.Language = language;
            game.Call("RefreshLocalisedText");
            game.Call("Refresh");
            await Wait(.32);
            Check(trade.IsVisibleInTree(), language + " reuses the visible trade switch");
            CheckBarToggle(panel, language, "map_trade_traffic", "TRADE");
            CheckBarToggle(panel, language, "city_names", "CITIES");
            CheckBarToggle(panel, language, "region_names", "NAMES");
            CheckBarToggle(panel, language, "map_region_icons", "BUILDINGS");
            CheckBarToggle(panel, language, "map_clouds", "CLOUDS");
            CheckBarToggle(panel, language, "map_mist", "FOG");
            CheckBarToggle(panel, language, "map_event_pulses", "EVENTS");
            await Capture($"switch-{++pass:00}-{language}");
        }
        Loc.Language = original;
        game.Call("RefreshLocalisedText");
        game.Call("Refresh");
        Check(CampaignFingerprint.Of(world) == before, "switching languages does not change the campaign");
    }

    private void CheckBarToggle(Control panel, string language, string setting, string caption)
    {
        var button = (Button)panel.FindChild("MapVisualToggle_" + setting, true, false);
        var expected = Loc.TextIn(language, "map.toggle." + caption);
        if (string.IsNullOrEmpty(expected)) expected = Loc.Get(caption);
        Check(button.Text == expected && !button.Text.StartsWith("map.toggle.", StringComparison.Ordinal),
            $"{language} {setting} displays {button.Text}, expected {expected}");
        Check(button.AccessibilityName == Loc.Get(caption), language + " speaks the full label for " + setting);
        if (!button.IsVisibleInTree()) return;
        var screen = panel.GetViewport().GetVisibleRect().Grow(1);
        Check(screen.Encloses(button.GetGlobalRect()), language + " " + setting + " is on screen");
        CheckBarButtonWidth(button, language);
    }

    private void CheckBarButtonWidth(Button button, string language)
    {
        var style = button.GetThemeStylebox(button.ButtonPressed ? "pressed" : "normal");
        var room = button.Size.X - style.GetMinimumSize().X;
        if (button.Icon != null)
            room -= Math.Min(button.Icon.GetWidth(), button.GetThemeConstant("icon_max_width")) +
                button.GetThemeConstant("h_separation");
        var font = button.GetThemeFont("font");
        var need = font.GetStringSize(button.Text, fontSize: button.GetThemeFontSize("font_size")).X;
        Check(need <= room + 1, $"{language} {button.Text} fits beside the switch lamp ({need}/{room})");
    }
}
