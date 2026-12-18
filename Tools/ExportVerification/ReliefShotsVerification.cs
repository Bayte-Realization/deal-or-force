using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Presentation;
using DealOrForce.Simulation;
using Godot;
using HarborSite = DealOrForce.Presentation.CityMiniatureLayout.Placement;

namespace DealOrForce;

public partial class ExportVerification
{
    /// <summary>
    /// The same mountains from the same heights, as the map alone draws them: the evidence a change to
    /// the relief is judged by. `--verify-relief-shots-only`, with `--relief-shots-label NAME` to keep
    /// two runs apart and any number of `--relief-shots-set key=value` for the settings under test.
    /// `--relief-shots-variants "name:uniform=1.5,other=2;name2:..."` photographs every view once per
    /// variant with those numbers given to the map's material, for tuning without a run each.
    /// </summary>
    private async Task CaptureReliefShots(DealOrForceGame game, string[] args)
    {
        if (!HasIsolatedDocuments)
            throw new InvalidOperationException("Relief shots store settings: they require an isolated documents profile.");
        var harbors = Array.IndexOf(args, "--verify-harbors") >= 0;
        var cities = Array.IndexOf(args, "--verify-city-models") >= 0;
        if (harbors || cities)
        {
            SettingsCatalog.Store(MapLook.Setting, MapLook.RealisticValue);
            SettingsCatalog.Store("city_names", true);
            SettingsCatalog.Store("map_city_models", true);
        }
        var label = "relief";
        var variants = new System.Collections.Generic.List<(string Name, (string Uniform, float Value)[] Numbers)>();
        for (var i = 0; i + 1 < args.Length; i++)
        {
            if (args[i] == "--relief-shots-label") label = args[i + 1];
            if (args[i] == "--relief-shots-variants")
                foreach (var variant in args[i + 1].Split(';', StringSplitOptions.RemoveEmptyEntries))
                {
                    var parts = variant.Split(':', 2);
                    var numbers = new System.Collections.Generic.List<(string, float)>();
                    foreach (var number in (parts.Length > 1 ? parts[1] : "").Split(',', StringSplitOptions.RemoveEmptyEntries))
                        numbers.Add((number.Split('=')[0], float.Parse(number.Split('=')[1], CultureInfo.InvariantCulture)));
                    variants.Add((parts[0], numbers.ToArray()));
                }
            if (args[i] != "--relief-shots-set") continue;
            var pair = args[i + 1].Split('=', 2);
            if (pair.Length != 2 || SettingsCatalog.Of(pair[0]) is not { } setting) { Check(false, "relief shots setting exists: " + args[i + 1]); continue; }
            if (setting.Kind == SettingKind.Toggle) SettingsCatalog.Store(pair[0], pair[1] == "true");
            else if (setting.Kind == SettingKind.Slider) SettingsCatalog.Store(pair[0], float.Parse(pair[1], CultureInfo.InvariantCulture));
            else SettingsCatalog.Store(pair[0], pair[1]);
        }
        game.VerificationApplyAtlasStyle();
        game.VerificationRenderWeather = false;
        if (cities)
        {
            await CaptureCityModels(game, label, args);
            return;
        }
        if (harbors)
        {
            await CaptureHarbors(game, label);
            return;
        }
        var places = new[] { ("alps", 46.4f, 10.2f), ("himalaya", 29.5f, 84f), ("caucasus", 42.6f, 44.5f), ("andes", -17.5f, -68.5f) };
        var heights = new[] { ("near", 5.7f), ("mid", 7.4f), ("far", 11.5f) };
        foreach (var flat in new[] { false, true })
        foreach (var (place, latitude, longitude) in places)
        foreach (var (height, distance) in heights)
        {
            if (flat && height != "mid") continue;
            game.VerificationReliefCamera(flat, latitude, longitude, distance);
            await Wait(first: flat ? 2.5 : 2.2);
            DirAccess.MakeDirRecursiveAbsolute(_captureDirectory);
            if (variants.Count == 0) variants.Add(("", Array.Empty<(string, float)>()));
            foreach (var (variant, numbers) in variants)
            {
                foreach (var (uniform, value) in numbers) game.VerificationSetMapNumber(uniform, value);
                if (numbers.Length > 0) await Wait(first: .25);
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                using var image = game.VerificationMapImage();
                var name = $"{label}{(variant.Length > 0 ? "_" + variant : "")}-{(flat ? "flat" : "globe")}-{place}-{height}.png";
                Check(image.SavePng(System.IO.Path.Combine(_captureDirectory, name)) == Error.Ok, "relief shot " + name);
            }
        }
    }

    // All samples use one paused campaign. Only the harbor mesh changes between globe shots.
    private async Task CaptureHarbors(DealOrForceGame game, string label)
    {
        var globe = game.VerificationGlobe;
        var renderer = globe.VerificationHarbors;
        var world = game.VerificationWorld;
        var quality = game.VerificationAtlasQuality;
        var labels = globe.CityLabelsEnabled;
        var paused = world.IsPaused;
        world.IsPaused = true;
        var fingerprint = CampaignFingerprint.Of(world);
        try
        {
            game.VerificationAtlasQuality = new QualityProfile();
            globe.CityLabelsEnabled = SettingsCatalog.Flag("city_names");
            game.VerificationApplyAtlasStyle();
            if (!globe.VerificationHarborStyle || !SettingsCatalog.Flag("map_city_models") ||
                !globe.CityLabelsEnabled || !globe.QualityCityLabels)
            {
                Check(false, "harbors require realistic map, city names, city models and full city detail");
                return;
            }
            DirAccess.MakeDirRecursiveAbsolute(_captureDirectory);
            const float lat = 54.35f, lon = 18.65f;
            game.VerificationReliefCamera(false, lat, lon, GlobePresentation.VerificationHarborDistance);
            await Wait(first: 1.8);
            for (var i = 0; i < 50 && (renderer.PreparedPlacements is not { Length: > 0 } ||
                                        renderer.DisplayedPeriod is null); i++)
                await Wait(.1);
            var sites = renderer.PreparedPlacements
                .Where(p => p.Kind == CityMiniatureKind.PortHarbor)
                .OrderBy(p => MathF.Pow(p.Latitude - lat, 2) + MathF.Pow((p.Longitude - lon) * .58f, 2))
                .ToArray();
            if (sites.Length == 0 || renderer.DisplayedPeriod is not { } current)
            {
                Check(false, $"no prepared harbor after bounded wait, instances={renderer.VisibleInstanceCount}");
                return;
            }
            GD.Print("HARBOR_COAST " + renderer.ShoreReport);
            var site = sites[0];
            var id = globe.VerificationHarborCity(site);
            Check(current == HarborArchitecture.Period(world.HistoricalEra?.Id, world.Date.Year),
                $"natural harbor period {current} in {world.Date.Year}");
            GD.Print(FormattableString.Invariant($"HARBOR city={id} lat={site.Latitude:F5} lon={site.Longitude:F5} candidates={sites.Length} year={world.Date.Year} natural={current}"));
            game.VerificationReliefCamera(false, site.Latitude, site.Longitude, GlobePresentation.VerificationHarborDistance);
            await Wait(first: 2.2);
            var camera = globe.VerificationHarborCamera;
            var position = camera.GlobalTransform;
            async Task Save(string view)
            {
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                using var image = game.VerificationMapImage();
                var name = $"{label}-harbor-{view}.png";
                Check(image is not null && !image.IsEmpty() &&
                      image.SavePng(System.IO.Path.Combine(_captureDirectory, name)) == Error.Ok,
                    $"harbor shot {name} city={id} period={renderer.DisplayedPeriod} visible={renderer.VisibleInstanceCount}");
            }

            var meshes = new System.Collections.Generic.HashSet<ulong>();
            foreach (var period in new[] { HarborPeriod.Sail, HarborPeriod.Steam, HarborPeriod.Container })
            {
                renderer.PeriodOverride = period;
                globe.VerificationWakeHarbor();
                await Wait(first: .25);
                for (var i = 0; i < 24 && renderer.DisplayedPeriod != period; i++) await Wait(.1);
                if (renderer.DisplayedPeriod != period || !position.IsEqualApprox(camera.GlobalTransform) ||
                    !globe.VerificationVisibleHarbor(site, false, out var origin, out var mesh))
                {
                    Check(false, $"harbor {id} needs {period} in the original view, got {renderer.DisplayedPeriod}, visible={renderer.VisibleInstanceCount}");
                    return;
                }
                Check(meshes.Add(mesh), $"distinct harbor mesh for {period}");
                var key = period.ToString().ToLowerInvariant();
                Check(renderer.ClosePortCount is > 0 and <= 8 && globe.VerificationClosePort(site),
                    $"detail mesh for {period} in camera with {renderer.ClosePortCount} close ports");
                await Save("globe-" + key);
                // A second camera frames the actual geometry in the same world, without moving the orbit rig.
                var detail = new Camera3D { Near = .001f, Far = 30f, Fov = 28f, CullMask = camera.CullMask };
                camera.AddChild(detail);
                try
                {
                    var up = origin.Normalized();
                    detail.GlobalPosition = origin + up * .031f + camera.GlobalBasis.X * .0185f - camera.GlobalBasis.Y * .026f;
                    detail.LookAt(origin + up * .003f, up);
                    detail.MakeCurrent();
                    globe.VerificationWakeHarbor();
                    await Wait(first: .12);
                    Check(detail.Current, "harbor detail camera active " + key);
                    await Save("detail-" + key);
                }
                finally
                {
                    camera.MakeCurrent();
                    detail.QueueFree();
                }
            }
            renderer.PeriodOverride = null;
            game.VerificationReliefCamera(true, site.Latitude, site.Longitude, GlobePresentation.VerificationHarborDistance);
            await Wait(first: 2.5);
            Check(renderer.DisplayedPeriod == current && globe.VerificationVisibleHarbor(site, true, out _, out _),
                $"flat map restores {current} at {id}");
            await Save("flat-current");
            SettingsCatalog.Store("map_city_models", false);
            game.VerificationApplyAtlasStyle();
            globe.VerificationWakeHarbor();
            await Wait(first: .5);
            Check(renderer.VisibleInstanceCount == 0 && !globe.VerificationHarborLayerVisible,
                "disabled miniature layer hides the selected harbor");
            await Save("flat-off");
            if (Platform.PlatformProfile.Current?.IsMobile != true)
            {
                for (int i = 0; i < 80 && !globe.VerificationSailReady(); ++i) await Wait(.05);
                Check(globe.VerificationSailReady(), "detailed sail mesh loads on the render thread with a bounded instance count");
            }
            Check(world.IsPaused && CampaignFingerprint.Of(world) == fingerprint, "harbor comparison leaves campaign unchanged");
        }
        finally
        {
            renderer.PeriodOverride = null;
            SettingsCatalog.Store("map_city_models", true);
            globe.CityLabelsEnabled = labels;
            game.VerificationAtlasQuality = quality;
            game.VerificationApplyAtlasStyle();
            world.IsPaused = paused;
        }
    }

    private async Task Wait(double first, int frames = 4)
    {
        await Wait(first);
        for (var i = 0; i < frames; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }
}

public sealed partial class DealOrForceGame
{
    internal void VerificationReliefCamera(bool flat, float latitude, float longitude, float distance)
    { CloseMapSelection(); _globe.SetFlatMap(flat); _globe.FocusOn(latitude, longitude, distance); }
    internal Image VerificationMapImage() => _globe.VerificationMapImage();
    internal void VerificationSetMapNumber(string uniform, float value) => _globe.VerificationSetMapNumber(uniform, value);
}

public sealed partial class GlobePresentation
{
    internal const float VerificationHarborDistance = MinimumDistance;
    internal CityMiniatureRenderer VerificationHarbors => _cityMiniatures;
    internal Camera3D VerificationHarborCamera => _camera;
    internal bool VerificationHarborStyle => _mapLookMode == MapLook.RealisticValue;
    internal bool VerificationHarborLayerVisible =>
        _cityRoot.GetNodeOrNull<Node3D>("CityMiniatures3D")?.IsVisibleInTree() == true;
    internal string VerificationHarborCity(HarborSite site) => _cities[site.CityIndex].Id;
    internal void VerificationWakeHarbor() => WakeGlobeRendering();

    internal bool VerificationVisibleHarbor(HarborSite site, bool flat, out Vector3 origin, out ulong mesh)
    {
        origin = default;
        mesh = 0;
        if (_flatMap != flat || !VerificationHarborStyle || _cityMiniatures.VisibleInstanceCount == 0 ||
            (!flat && MathF.Abs(_distance - MinimumDistance) > .001f)) return false;
        var chunk = $"CityMiniatures3D/CityChunk_{site.ChunkIndex:D2}";
        var batch = _cityRoot.GetNodeOrNull<MultiMeshInstance3D>($"{chunk}/port_harbor");
        var fallback = _cityRoot.GetNodeOrNull<MultiMeshInstance3D>($"{chunk}/city_cluster");
        if (batch is null || !batch.IsVisibleInTree() || batch.MaterialOverride == fallback?.MaterialOverride ||
            batch.Multimesh.Mesh is null ||
            batch.Multimesh.Mesh.GetSurfaceCount() == 0) return false;
        // The renderer appends instances in placement order within each (chunk, kind).
        var index = 0;
        foreach (var p in _cityMiniatures.PreparedPlacements)
        {
            if (p.ChunkIndex != site.ChunkIndex || p.Kind != site.Kind) continue;
            if (p != site) { index++; continue; }
            if (index >= batch.Multimesh.VisibleInstanceCount) return false;
            origin = batch.ToGlobal(batch.Multimesh.GetInstanceTransform(index).Origin);
            mesh = batch.Multimesh.Mesh.GetInstanceId();
            return _camera.IsPositionInFrustum(origin);
        }
        return false;
    }

    /// <summary>The map's own picture, without the interface over it.</summary>
    internal Image VerificationMapImage() => _viewport.GetTexture().GetImage();

    internal bool VerificationSailReady()
    {
        PrepareCloseSail();
        return _closeSails?.Multimesh is { InstanceCount: CloseVesselLimit, Mesh: { } mesh } &&
            mesh.GetSurfaceCount() > 0 && _tradeModels.Any(m => m.Name == _detailedSailName && m.Ship);
    }

    internal bool VerificationClosePort(HarborSite site)
    {
        int i = 0;
        foreach (var other in _cityMiniatures.PreparedPlacements)
        {
            if (other.ChunkIndex != site.ChunkIndex || other.Kind != site.Kind) continue;
            if (other == site) return _cityMiniatures.IsClosePort(site.ChunkIndex, i);
            i++;
        }
        return false;
    }
    internal void VerificationSetMapNumber(string uniform, float value)
    { _globeMaterial.SetShaderParameter(uniform, value); WakeGlobeRendering(); }
}
