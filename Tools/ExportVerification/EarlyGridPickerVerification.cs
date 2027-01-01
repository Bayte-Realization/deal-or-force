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
        await CaptureEuropeanPicker(game);
        await LoadEarlyPicker(game, "1986");
        await VisitDistrict(game, MapCatalog.CompactId, "SLV");
        CheckSalvadorSeats(game.VerificationWorld);
        await LoadEarlyPicker(game, "1619");
        await VisitDistrict(game, MapCatalog.CompactId, "HOZ");
        await BeginPrincipality(game);
    }

    private async Task BeginPrincipality(DealOrForceGame game)
    {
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

    private async Task CaptureEuropeanPicker(DealOrForceGame game)
    {
        if (!OS.GetCmdlineUserArgs().Contains("--verify-docs-images")) return;
        var world = game.VerificationWorld;
        await SelectOpeningNation(game, "PRU");
        await PressRosterTarget(PickerButton(game, "PickerAllCountries"), "view world ranking",
            Platform.PlatformProfile.Current?.IsTouchPrimary == true);
        foreach (int distance in new[] { 10, 12, 14 })
            await CaptureEurope(game, distance);
        Check(game.VerificationWorld == world && world.ElapsedDays == 0, "picker navigation keeps the opening date");
    }

    private async Task CaptureEurope(DealOrForceGame game, int distance)
    {
        using var move = new InputEventMouseMotion { Position = new Vector2(8f, 4f) };
        GetTree().Root.PushInput(move, true);
        game.VerificationGlobe.FocusOn(47f, 17f, distance);
        await Wait(1.35);
        await Capture("1854-europe-" + distance);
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
        await SelectOpeningNation(game, tag);
        CheckOpeningAuthority(game, tag);
        await Capture(game.VerificationWorld.ScenarioId + "-picker-" + tag);
    }

    private async Task SelectOpeningNation(DealOrForceGame game, string tag)
    {
        if (!game.VerificationPickScenarioNation(tag)) throw new InvalidOperationException("Cannot choose " + tag);
        await Wait(.75);
    }

    private void CheckOpeningAuthority(DealOrForceGame game, string tag)
    {
        var well = game.FindChild("PickerLeaderWell", true, false) as Control;
        if (well is null) throw new InvalidOperationException("Missing picker leadership panel");
        var card = well.FindChild("OpeningAuthority", true, false) as Control;
        if (tag != "GNV")
        {
            Check(card is null, "personal ruler retained for " + tag);
            return;
        }
        CheckGenevaLeadership(game.VerificationWorld, well, card);
    }

    private void CheckGenevaLeadership(Campaign world, Control well, Control card)
    {
        var country = world.NationByTag("GNV");
        var name = Loc.Language == "russian" ? "Синдики Женевы" : Loc.Get("ruler.body.1619.GNV");
        var politics = Loc.Get(PoliticsCore.GovernmentOf(country).Name) + " · " + Loc.Get(PoliticsCore.IdeologyOf(country).Name);
        var labels = well.FindChildren("*", "Label", true, false).OfType<Label>().Where(l => l.IsVisibleInTree()).ToArray();
        Check(card is not null && labels.Select(l => l.Text).SequenceEqual(new[] { Loc.Get("ruler.body.heading"), name, politics }),
            "Geneva shows its syndics without a personal age, trait or invented deputy");
        Check(labels.All(l => l.Size.X > 40 && l.Size.Y >= 9), "Geneva leadership text has room");
        Check(well.FindChildren("*", "TextureRect", true, false).Count == 0, "no individual portrait for the syndics");
        Check(Rulers.HeadOfState(world, country).Name == "Syndics of Geneva", "localized card preserves the saved name");
    }

    private void CheckDistrict(DealOrForceGame game, string family, string tag)
    {
        var world = game.VerificationWorld;
        var id = OpeningMap.Edition(family, world.ScenarioId);
        Check(world.MapId == id && MapCatalog.ActiveMapId == id, world.ScenarioId + " physical map " + id);
        CheckPickerCount(game, world.ProvinceMap.ProvinceCount);
        if (world.ScenarioId == "1619")
        {
            var live = world.Nations.Count(n => n.Movement == null && world.HasOwnedLand(n));
            Check(live == 309, $"all 309 countries have land on {family} ({live})");
        }
        var seat = world.NationByTag(tag);
        Check(seat != null && CapitalCore.HasSeat(world, seat), "landed country " + tag);
    }

    private void CheckPickerCount(DealOrForceGame game, int count)
    {
        Check(count == MapCatalog.ActiveEntry.CompiledProvinceCount, "physical province count " + count);
        var summary = game.FindChild("PickerMapSummaryLabel", true, false) as Label;
        var number = count.ToString("N0", Loc.InterfaceCulture);
        Check(summary != null && summary.Text.Contains(number, StringComparison.Ordinal) &&
            !summary.Text.Contains("map_pack.", StringComparison.Ordinal),
            "picker shows the actual province count " + summary?.Text);
    }

    private void CheckSalvadorSeats(Campaign world)
    {
        Check(world is { MapId: OpeningMap.Compact1986, ProvinceMap.ProvinceCount: 10371 },
            "Compact 1986 uses the split grid");
        Check(world.NationByTag("SLV") is { CapitalProvinceId: 8709 } government && CapitalCore.HasSeat(world, government),
            "San Salvador stays with the government");
        Check(world.NationByTag("FML") is { CapitalProvinceId: 10371 } front && CapitalCore.HasSeat(world, front),
            "the FMLN holds its separate seat");
    }
}
