// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    private async Task VerifyEarlyPicker(DealOrForceGame game)
    {
        if (DisplayServer.GetName() == "headless") throw new InvalidOperationException("The picker requires a rendered window.");
        var language = VerificationArgument(OS.GetCmdlineUserArgs(), "--verify-language") ?? "english";
        game.ApplySettingChoice("language", language);
        await LoadEarlyPicker(game, "1619");
        await VisitDistrict(game, MapCatalog.CompactId, "GNV");
        await VisitDistrict(game, MapCatalog.TacticalId, "BAM");
        await LoadEarlyPicker(game, "1854");
        Check(game.VerificationWorld.MapId == MapCatalog.TacticalId &&
              game.VerificationWorld.ProvinceMap.ProvinceCount == 18493, "1854 uses the original Tactical grid");
        await LoadEarlyPicker(game, "1619");
        await VisitDistrict(game, MapCatalog.CompactId, "HOZ");
        var touch = Platform.PlatformProfile.Current?.IsTouchPrimary == true;
        await PressRosterTarget(PickerButton(game, "PickerBeginButton"), "start as HOZ", touch);
        await Wait(1);
        game.VerificationPause();
        await Wait(.7);
        var world = game.VerificationWorld;
        var player = world.Player;
        Check(player is { Tag: "HOZ", IsHuman: true } && world.HasOwnedLand(player) && CapitalCore.HasSeat(world, player),
            "a small principality has a capital and playable land");
        var id = world.MapId;
        game.ApplySettingChoice("map_pack", MapCatalog.StandardId);
        Check(MapCatalog.ActiveMapId == id && world.MapId == id, "settings do not replace a running map");
        await Capture("1619-small-country");
    }

    private async Task LoadEarlyPicker(DealOrForceGame game, string id)
    {
        game.VerificationOpenScenarioLibrary(id);
        await Wait(.35);
        if (!await game.VerificationLoadScenario(id)) throw new InvalidOperationException("Could not load " + id);
        await Wait(.6);
        Check(game.VerificationWorld.ScenarioId == id, "scenario selected " + id);
        Check(game.VerificationWorld.MapId == MapCatalog.ActiveMapId, "scenario and map agree on " + MapCatalog.ActiveMapId);
    }

    private async Task VisitDistrict(DealOrForceGame game, string family, string tag)
    {
        var touch = Platform.PlatformProfile.Current?.IsTouchPrimary == true;
        var original = game.VerificationWorld;
        var toggle = PickerButton(game, "PickerWorldFormatToggle");
        var pick = PickerButton(game, "PickerMapBtn_" + family);
        if (!pick.IsVisibleInTree())
        {
            await PressRosterTarget(toggle, "open world formats", touch);
            await Wait(.4);
        }
        CheckPickerMapButtons(game);
        if (OpeningMap.Family(original.MapId) != family)
        {
            await PressRosterTarget(pick, "change format to " + family, touch);
            var until = Time.GetTicksMsec() + 120_000;
            while (!GeographicReady(game, original) && Time.GetTicksMsec() < until) await Wait(.2);
            if (!GeographicReady(game, original)) throw new InvalidOperationException("Picker could not reach " + family);
            await Wait(.45);
        }
        CheckDistrict(game, family, tag);
        if (pick.IsVisibleInTree()) await PressRosterTarget(toggle, "close world formats", touch);
        if (!game.VerificationPickScenarioNation(tag)) throw new InvalidOperationException("Cannot choose " + tag);
        await Wait(.75);
        await Capture("1619-picker-" + tag);
    }

    private void CheckDistrict(DealOrForceGame game, string family, string tag)
    {
        var world = game.VerificationWorld;
        var id = OpeningMap.Edition(family);
        Check(world.MapId == id && MapCatalog.ActiveMapId == id, "1619 physical map " + id);
        var count = world.ProvinceMap.ProvinceCount;
        var summary = game.FindChild("PickerMapSummaryLabel", true, false) as Label;
        Check(count == MapCatalog.ActiveEntry.CompiledProvinceCount, "physical province count " + count);
        Check(summary != null && summary.Text.Contains(count.ToString("N0", Loc.InterfaceCulture), StringComparison.Ordinal) &&
            !summary.Text.Contains("map_pack.", StringComparison.Ordinal),
            "picker shows the actual province count " + summary?.Text);
        var live = world.Nations.Count(n => n.Movement == null && world.HasOwnedLand(n));
        Check(live == 309, $"all 309 countries have land on {family} ({live})");
        var seat = world.NationByTag(tag);
        Check(seat != null && CapitalCore.HasSeat(world, seat), "landed country " + tag);
    }
}
