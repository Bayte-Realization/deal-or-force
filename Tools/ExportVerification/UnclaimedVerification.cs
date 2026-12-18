using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // --verify-build --verify-unclaimed --verify-language english --verify-build-output DIR
    private async Task VerifyUnclaimedLand(MainMenuScene menu)
    {
        static void Press(Node root, string name) =>
            ((Button)root.FindChild(name, true, false)).EmitSignal(BaseButton.SignalName.Pressed);

        Press(menu, "ScenariosEditor");
        await Wait(.75);
        var chooser = menu.FindChild("ScenarioList", true, false);
        var card = chooser.FindChildren("*", "Button", true, false).OfType<Button>()
            .First(b => b.HasMeta("scenario_id") && b.GetMeta("scenario_id").AsString() == "1619");
        card.EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(.25);
        Press(menu, "StartSelectedScenario");
        var deadline = Time.GetTicksMsec() + 420_000;
        while (Time.GetTicksMsec() < deadline)
        {
            await Wait(.25);
            if (GetTree().CurrentScene is not DealOrForceGame game ||
                game.FindChild("PickerBeginButton", true, false) is not Button begin || !begin.IsVisibleInTree() ||
                game.VerificationGlobe is not { IsMapPresentationReady: true }) continue;
            var world = game.VerificationWorld;
            game.VerificationPickerSelect(world.NationByTag("RUS"));
            await Wait(.75);
            begin.EmitSignal(BaseButton.SignalName.Pressed);
            await Wait(1.5);
            Check(world.ScenarioId == "1619" && world.Player?.Tag == "RUS" && world.IsPaused &&
                  world.ProvinceMap.ProvinceCount == 34_140, "1619 RUS starts paused on the standard map");
            if (world.Player?.Tag != "RUS" || !world.IsPaused) return;
            await VerifyUnclaimedViews(game);
            return;
        }
        throw new TimeoutException("The 1619 picker and map did not become ready.");
    }

    private async Task VerifyUnclaimedViews(DealOrForceGame game)
    {
        var world = game.VerificationWorld;
        var map = world.ProvinceMap;
        var globe = game.VerificationGlobe;
        var random = world.Random.State;
        var fingerprint = CampaignFingerprint.Of(world);
        var oldShell = SettingsCatalog.Chosen("ui_shell");
        var available = world.States.Where(ColonisationCore.IsUnclaimed)
            .Where(s => ColonisationCore.Provinces(world, s) > 1).ToArray();
        // Eastern Province also names regions in other countries. Identify the Saudi region by its map id.
        var eastern = available.FirstOrDefault(s => s.Id == "sa_04");
        Check(eastern is not null && ColonisationCore.Provinces(world, eastern) == 100,
            $"Saudi Eastern Province, expected 100 provinces, found {ColonisationCore.Provinces(world, eastern)}");
        if (eastern is null) return;
        var western = available.Where(s => s.Id.StartsWith("ru_sta_", StringComparison.Ordinal))
            .OrderByDescending(s => s.Name.StartsWith("Western ", StringComparison.Ordinal))
            .ThenBy(s => Math.Abs(ColonisationCore.Provinces(world, s) - 11)).FirstOrDefault();
        if (western is null)
        {
            // A later scenario can allocate Stavropol. Keep exercising a split live region.
            western = available.Where(s => s.ParentMapIndex > 0 && s != eastern)
                .OrderBy(s => SplitDistance(map, s)).ThenBy(s => s.MapIndex).FirstOrDefault();
            GD.Print($"UNCLAIMED fallback for Stavropol: {western?.Id} {western?.Name}");
        }
        Check(western is not null && western.ParentMapIndex > 0, "a split unclaimed region is available");
        if (western is null) return;
        var other = world.NationByTag("OTT");
        var prior = Enumerable.Range(1, map.ProvinceCount)
            .First(p => map.ProvinceToNation[p] == other.MapIndex && map.ProvinceToState[p] != 0 && !map.IsWater(p));
        try
        {
            foreach (var shell in new[] { "classic", "new" })
            {
                SettingsCatalog.Store("ui_shell", shell);
                game.Call("ApplySetting", "ui_shell");
                await Wait(.4);
                Check(game.IsNewShellActive == (shell == "new"), "active shell " + shell);
                foreach (var flat in new[] { true, false })
                foreach (var region in new[] { eastern, western })
                {
                    var projection = flat ? "flat" : "globe";
                    var tag = $"unclaimed-{shell}-{projection}-{region.Id}";
                    var prev = map.CenterOf(prior);
                    globe.VerificationContinuityView(flat, prev.Latitude, prev.Longitude, 5.85f);
                    await Wait(.45);
                    var centre = globe.Size * .5f;
                    Check(globe.IsFlatMap == flat && globe.VerificationPickAt(centre, out var pick, updateSelection: true) &&
                          pick.Nation == other && pick.ProvinceId == prior,
                        tag + " starts on a different country's live region");
                    var position = MiddleProvince(map, region);
                    var target = map.CenterOf(position);
                    globe.VerificationContinuityView(flat, target.Latitude, target.Longitude,
                        region == eastern ? 6.45f : 5.55f);
                    await Wait(.65);
                    var hover = globe._GetTooltip(centre) ?? "";
                    Check(hover.Contains(region.DisplayName, StringComparison.Ordinal) &&
                          globe.VerificationLiveSelection(map, map.ProvinceToState[prior], prior),
                        $"{tag} hover reads {region.DisplayName} without changing the prior mask ({hover.Split('\n')[0]})");
                    // Feed the same left press and release as a player. This reaches DispatchPrimaryClick,
                    // the unclaimed pick event, and the live dossier without assigning any selection fields.
                    foreach (var down in new[] { true, false })
                    {
                        using var mouse = new InputEventMouseButton
                        {
                            ButtonIndex = MouseButton.Left, Pressed = down, Position = centre, Device = 0
                        };
                        globe._GuiInput(mouse);
                    }
                    await Wait(.45);
                    var count = ColonisationCore.Provinces(world, region);
                    Check(game.VerificationUnclaimedDossier(region, position) &&
                          globe.VerificationLiveSelection(map, region.MapIndex, position),
                        $"{tag} {region.DisplayName} region={region.MapIndex} province={position} members={count}");
                    await Capture(tag);
                    game.VerificationCloseUnclaimedDossier();
                    await Wait(.2);
                    Check(game.VerificationUnclaimedClosed() && game.VerificationRegionSelectionCleared(),
                        tag + " closing the dossier clears all ground selection");
                    if (region == western) await Capture(tag + "-closed");
                }
            }
            Check(world.Random.State == random && CampaignFingerprint.Of(world) == fingerprint,
                "hovering, selecting and closing never change the 1619 campaign or RNG");
        }
        finally
        {
            SettingsCatalog.Store("ui_shell", oldShell);
            game.Call("ApplySetting", "ui_shell");
        }
    }

    private static double SplitDistance(ProvinceTopology map, ScenarioState state)
    {
        var centre = map.CenterOf(MiddleProvince(map, state));
        return Math.Abs(centre.Latitude - 45f) + Math.Abs(centre.Longitude - 42f);
    }

    private static int MiddleProvince(ProvinceTopology map, ScenarioState state)
    {
        var members = map.ProvincesOfState(state.MapIndex).ToArray();
        var lat = members.Average(p => map.CenterOf(p).Latitude);
        var lon = members.Average(p => map.CenterOf(p).Longitude);
        return members.OrderBy(p =>
        {
            var centre = map.CenterOf(p);
            return Math.Abs(centre.Latitude - lat) + Math.Abs(centre.Longitude - lon);
        }).ThenBy(p => p).First();
    }
}

public partial class DealOrForceGame
{
    internal bool VerificationUnclaimedDossier(ScenarioState state, int province) =>
        _selectedUnclaimed == state && _selectedProvinceId == province && _selectedState is null &&
        _sidePanel.IsVisibleInTree() && _sideTitle.Text == state.DisplayName;

    internal void VerificationCloseUnclaimedDossier() => CloseSidePanel();
    internal bool VerificationUnclaimedClosed() => _selectedUnclaimed is null && !_sidePanel.Visible;
}

public sealed partial class GlobePresentation
{
    internal bool VerificationLiveSelection(ProvinceTopology map, int region, int province)
    {
        if (!VerificationShowsRegionSelection(province) ||
            _globeMaterial.GetShaderParameter("selected_region_id").AsSingle() != region) return false;
        // Read the actual sampler used by each renderer, including Compatibility's RGBA atlas.
        var packed = _packedLookups is null ? null :
            _globeMaterial.GetShaderParameter("packed_lookups").AsGodotObject() as Texture2DArray;
        using var image = packed is not null
            ? packed.GetLayerData(PackedMapShader.Layer(PackedMapShader.Lookups, "selected_region_members"))
            : (_globeMaterial.GetShaderParameter("selected_region_members").AsGodotObject() as Texture2D)?.GetImage();
        if (image is null || image.GetWidth() != 256 || image.GetHeight() != 256) return false;
        if (image.GetFormat() != Image.Format.R8) image.Convert(Image.Format.R8);
        var pixels = image.GetData();
        for (int p = 0; p < pixels.Length; ++p)
        {
            var expected = p > 0 && p < map.ProvinceToState.Length && map.ProvinceToState[p] == region;
            if (pixels[p] == (expected ? 255 : 0)) continue;
            GD.Print($"UNCLAIMED unexpected region={region} p={p} membership={pixels[p]} expected={expected}");
            return false;
        }
        return true;
    }
}
