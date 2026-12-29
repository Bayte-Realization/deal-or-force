// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    private async Task CheckPickerDirectory(DealOrForceGame game, bool touch)
    {
        var world = game.VerificationWorld;
        var random = world.Random.State;
        var fingerprint = CampaignFingerprint.ForNetwork(world);
        var all = PickerButton(game, "PickerAllCountries");
        var profile = PickerButton(game, "PickerProfile");
        var movements = PickerButton(game, "PickerMovementsFold");
        var first = PickerButton(game, "PickerCountryRow0");
        var expected = world.Nations.Where(n => !n.Landless && world.StatesOf(n).Length != 0)
            .OrderByDescending(n => n.Gdp).ToArray();
        CheckDirectoryLabels(game, all, profile, movements);
        CheckPickerRows(game, touch);
        await Capture("picker-countries");
        await PressRosterTarget(PickerButton(game, "PickerNext"), "next 16 countries", touch);
        await Wait(.3);
        Check(PickerTag(first) == expected[16].Tag, "countries outside the initial sixteen can be reached");
        await ChooseAndReturn(game, first, all, touch);
        Check(PickerTag(first) == expected[16].Tag, "dossier remembers the current page");
        await PressRosterTarget(PickerButton(game, "PickerPrevious"), "previous 16 countries", touch);
        await Wait(.3);
        Check(PickerTag(first) == expected[0].Tag, "previous page reaches the leading economy");
        if (movements.IsVisibleInTree())
            await CheckMovementDirectory(game, first, movements, touch);
        await PressRosterTarget(all, "return to all countries", touch);
        await Wait(.3);
        Check(fingerprint == CampaignFingerprint.ForNetwork(world) && random == world.Random.State,
            "browsing countries and movements has no simulation effect");
    }

    private async Task CheckPickerLanguages(DealOrForceGame game, bool touch, string restore)
    {
        var all = PickerButton(game, "PickerAllCountries");
        var profile = PickerButton(game, "PickerProfile");
        var movements = PickerButton(game, "PickerMovementsFold");
        var actions = (Control)game.FindChild("PickerActionsFlow", true, false);
        var choices = actions.GetChildren().OfType<Button>().ToArray();
        Check(choices.Length == 5, "five visible start commands");
        foreach (var language in Loc.Languages.ToArray())
        {
            game.ApplySettingChoice("language", language);
            await Wait(.35);
            Check(Loc.Language == language && all.Text == Loc.Get("picker.all_countries") &&
                movements.Text == Loc.Get("picker.show_movements") && profile.Text == Loc.Get("picker.show_profile"),
                "all picker labels translated to " + language);
            CheckDirectoryLabels(game, all, profile, movements);
            CheckDirectoryLabels(game, choices);
            CheckPickerRows(game, touch);
            await Capture("picker-language-" + language);
        }
        game.ApplySettingChoice("language", restore);
        await Wait(.3);
    }

    private void CheckDirectoryLabels(DealOrForceGame game, params Button[] tabs)
    {
        foreach (var tab in tabs.Where(t => t.IsVisibleInTree()))
        {
            var font = tab.GetThemeFont("font");
            var width = font.GetStringSize(tab.Text, fontSize: tab.GetThemeFontSize("font_size")).X;
            if (tab.Icon != null) width += tab.GetThemeConstant("icon_max_width") + tab.GetThemeConstant("h_separation");
            var padding = tab.GetThemeStylebox("normal").GetMinimumSize().X;
            Check(width + padding <= tab.Size.X + 1 && game.GetViewportRect().Grow(1).Encloses(tab.GetGlobalRect()),
                $"picker tab fits {tab.Name} {tab.Text} {width + padding:F1}/{tab.Size.X:F1}");
        }
    }

    private void CheckPickerRows(DealOrForceGame game, bool touch)
    {
        var scroll = (ScrollContainer)game.FindChild("PickerResultsScroll", true, false);
        var viewport = scroll.GetGlobalRect().Grow(1);
        var rows = scroll.FindChildren("PickerCountryRow*", "Button", true, false).Cast<Button>()
            .Where(b => b.IsVisibleInTree() && viewport.Encloses(b.GetGlobalRect())).ToArray();
        Check(rows.Length >= 6 && rows.All(b => b.Size.Y >= (touch ? 52 : 34)),
            $"picker shows {rows.Length} complete rows on {game.GetViewportRect().Size} ({Loc.Language})");
        foreach (var row in rows) CheckPickerName(row);
    }

    private void CheckPickerName(Button row)
    {
        var title = (Label)row.FindChild("PickerCountryTitle", true, false);
        var height = title.GetThemeFont("font").GetHeight(title.GetThemeFontSize("font_size"));
        var inside = row.GetGlobalRect().Grow(1).Encloses(title.GetGlobalRect());
        var readable = title.GetVisibleLineCount() > 0 && title.Size.Y >= height - 1;
        Check(inside && readable && !string.IsNullOrWhiteSpace(title.Text),
            $"country name {PickerTag(row)} {Loc.Language} box={title.Size} lines={title.GetVisibleLineCount()}/{title.GetLineCount()}");
    }

    private static string PickerTag(Button row) => ((Label)row.FindChild("PickerCountryTag", true, false)).Text;

    private async Task ChooseAndReturn(DealOrForceGame game, Button first, Button list, bool touch)
    {
        var tag = PickerTag(first);
        await PressRosterTarget(first, "profile " + tag, touch);
        await Wait(.4);
        var dossier = (Control)game.FindChild("PickerDossierScroll", true, false);
        var usesCountry = game.VerificationPickerUsesNation(game.VerificationWorld.NationByTag(tag));
        Check(usesCountry && dossier.IsVisibleInTree() && !first.IsVisibleInTree(), "selected dossier " + tag);
        await Capture("picker-profile-" + tag);
        await PressRosterTarget(list, "back to list", touch);
        await Wait(.3);
        Check(!dossier.IsVisibleInTree() && first.IsVisibleInTree(), "list is accessible after " + tag);
    }

    private async Task CheckMovementDirectory(DealOrForceGame game, Button first, Button movements, bool touch)
    {
        await PressRosterTarget(movements, "landless movements", touch);
        await Wait(.4);
        Check(game.VerificationWorld.NationByTag(PickerTag(first))?.Landless == true,
            "movement tab starts with a landless movement");
        CheckPickerName(first);
        await Capture("picker-movements");
        await ChooseAndReturn(game, first, movements, touch);
    }
}
