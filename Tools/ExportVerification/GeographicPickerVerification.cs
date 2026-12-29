// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    private async Task VerifyGeographicPicker(DealOrForceGame game)
    {
        if (DisplayServer.GetName() == "headless")
            throw new InvalidOperationException("The geographic picker requires a rendered window.");
        var language = VerificationArgument(OS.GetCmdlineUserArgs(), "--verify-language") ?? "english";
        game.ApplySettingChoice("language", language);
        game.VerificationOpenScenarioLibrary("1986");
        await Wait(.5);
        if (!await game.VerificationLoadScenario("1986"))
            throw new InvalidOperationException("Could not load the 1986 scenario.");
        await Wait(.6);
        var original = game.VerificationWorld;
        var touch = Platform.PlatformProfile.Current?.IsTouchPrimary == true;
        Check(Loc.Language == language, "country picker uses " + language);
        await CheckPickerDirectory(game, touch);
        if (OS.GetCmdlineUserArgs().Contains("--picker-languages"))
            await CheckPickerLanguages(game, touch, language);
        await PressRosterTarget(PickerButton(game, "PickerWorldFormatToggle"), "world format", touch);
        await Wait(.45);
        var option = CheckPickerMapButtons(game);
        await Capture("geographic-formats");
        if (original.MapId == MapCatalog.GeographicId)
            throw new InvalidOperationException("Start with a clean profile on a different map.");
        await PressRosterTarget(option, "Geographic map", touch);
        await AwaitGeographicSwitch(game, original);
        Check(Loc.Language == language, "map changes retain " + language);
        await Capture("geographic-picker");
        await VerifyGeographicStart(game, touch);
    }

    private async Task VerifyGeographicStart(DealOrForceGame game, bool touch)
    {
        if (!game.VerificationPickScenarioNation("SLV"))
            throw new InvalidOperationException("1986 government seat unavailable.");
        await Wait(.55);
        await PressRosterTarget(PickerButton(game, "PickerBeginButton"), "start as SLV", touch);
        await Wait(1);
        game.VerificationPause();
        await Wait(.75);
        var world = game.VerificationWorld;
        Check(world.Player is { Tag: "SLV", IsHuman: true } && world.ElapsedDays == 0 &&
            world.MapId == MapCatalog.GeographicId && CapitalCore.HasSeat(world, world.Player),
            "Geographic 1986 starts with San Salvador held by its government");
        Check(world.NationByTag("FML") is { } front && world.HasOwnedLand(front) && CapitalCore.HasSeat(world, front),
            "Geographic 1986 has a separate FMLN seat");
        await Capture("geographic-government");
    }

    private static Button PickerButton(DealOrForceGame game, string name) =>
        game.FindChild(name, true, false) as Button ??
        throw new InvalidOperationException("Missing picker button " + name);

    private Button CheckPickerMapButtons(DealOrForceGame game)
    {
        var viewport = game.GetViewportRect().Grow(1f);
        foreach (var id in MapCatalog.WorldIds)
        {
            var option = PickerButton(game, "PickerMapBtn_" + id);
            var width = option.GetThemeFont("font").GetStringSize(option.Text,
                fontSize: option.GetThemeFontSize("font_size")).X;
            var padding = option.GetThemeStylebox("normal").GetMinimumSize().X;
            Check(option.IsVisibleInTree() && !option.Disabled && viewport.Encloses(option.GetGlobalRect()),
                $"visible map choice {id} {option.GetGlobalRect()} on {viewport}");
            Check(!string.IsNullOrWhiteSpace(option.Text) && width + padding <= option.Size.X + 1,
                $"map name fits {id} {option.Text} {width + padding:F1}/{option.Size.X:F1}");
        }
        var chosen = PickerButton(game, "PickerMapBtn_" + MapCatalog.GeographicId);
        Check(chosen.Text == Loc.Get("map_pack.geographic_short") && !chosen.Text.StartsWith("map_pack.", StringComparison.Ordinal),
            "localized map name");
        return chosen;
    }

    private async Task AwaitGeographicSwitch(DealOrForceGame game, Campaign original)
    {
        var deadline = Time.GetTicksMsec() + 120_000;
        while (Time.GetTicksMsec() < deadline && !GeographicReady(game, original))
            await Wait(.2);
        await Wait(.5);
        var world = game.VerificationWorld;
        if (!GeographicReady(game, original))
            throw new InvalidOperationException($"Map switch failed at {world.MapId}/{world.ProvinceMap?.ProvinceCount}");
        Check(world is { ScenarioId: "1986", MapId: MapCatalog.GeographicId, ProvinceMap.ProvinceCount: 34000 } &&
            MapCatalog.ActiveMapId == world.MapId, "1986 world rebuilt with the selected 34000 provinces");
        Check(game.VerificationPickerWorldSummary.Contains(Loc.Get("map_pack.geographic_short"), StringComparison.Ordinal),
            "picker summary and the loaded map agree on Geographic");
    }

    private static bool GeographicReady(DealOrForceGame game, Campaign original) =>
        !ReferenceEquals(original, game.VerificationWorld) && !game.VerificationLoading &&
        game.VerificationGlobe is { IsMapPresentationReady: true, LoadingInputBlocked: false };
}
