using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Presentation;
using DealOrForce.Simulation;
using Godot;
using CitySite = DealOrForce.Presentation.CityMiniatureLayout.Placement;

namespace DealOrForce;

public partial class ExportVerification
{
    // --verify-development --verify-relief-shots-only --verify-city-models [--city-models-year 1619|1854|2024]
    private async Task CaptureCityModels(DealOrForceGame game, string label, string[] args)
    {
        var option = Array.IndexOf(args, "--city-models-year");
        var year = option < 0 ? "2024" : args.ElementAtOrDefault(option + 1);
        if (year is not ("1619" or "1854" or "2024") || DisplayServer.GetName() == "headless")
        {
            Check(false, "city models require a rendered window and scenario 1619, 1854 or 2024");
            return;
        }
        if (game.VerificationWorld.Date.Year != int.Parse(year))
        {
            game.VerificationOpenScenarioLibrary(year);
            await Wait(.7);
            if (!await game.VerificationLoadScenario(year) || !game.VerificationPickScenarioNation("RUS"))
            {
                Check(false, $"city models could not load RUS in {year}");
                return;
            }
            game.VerificationBeginPicked();
            await Wait(1);
            game.VerificationPause();
            await Wait(1);
        }

        var world = game.VerificationWorld;
        var rus = world.NationByTag("RUS");
        var seat = rus is null ? null : CapitalCore.SeatCity(world, rus);
        if (seat is null || world.Date.Year != int.Parse(year) || (year == "2024" && seat.Id != "moscow_rus"))
        {
            Check(false, $"city models require RUS seat in {year}, got {seat?.Id} in {world.Date.Year}");
            return;
        }
        var globe = game.VerificationGlobe;
        var quality = game.VerificationAtlasQuality;
        var labels = globe.CityLabelsEnabled;
        var weather = game.VerificationRenderWeather;
        var isolate = args.Contains("--city-models-no-units");
        var paused = world.IsPaused;
        world.IsPaused = true;
        if (world.Player?.Id != rus.Id) world.ConfigureSinglePlayer(rus.Id);
        var fingerprint = CampaignFingerprint.Of(world);
        try
        {
            game.VerificationAtlasQuality = new QualityProfile();
            globe.CityLabelsEnabled = SettingsCatalog.Flag("city_names");
            game.VerificationApplyAtlasStyle();
            game.VerificationRenderWeather = false;
            DirAccess.MakeDirRecursiveAbsolute(_captureDirectory);
            const float near = GlobePresentation.VerificationHarborDistance;
            game.VerificationContinuityView(false, seat.Latitude, seat.Longitude, near);
            await Wait(first: 1.2);
            var renderer = globe.VerificationHarbors;
            bool IsRussian(CitySite site)
            {
                var map = world.ProvinceMap;
                var province = CityCatalog.ProvinceUnder(map, site.Latitude, site.Longitude);
                return province > 0 && map.ProvinceToNation[province] == rus.MapIndex;
            }
            bool IsSeat(CitySite site) => site.Kind == CityMiniatureKind.CapitalMonument &&
                globe.VerificationHarborCity(site) == seat.Id;
            for (int i = 0; i < 50 && !renderer.PreparedPlacements.Any(IsSeat); i++) await Wait(.1);
            var sites = renderer.PreparedPlacements;
            var capital = sites.FirstOrDefault(IsSeat);
            GD.Print($"CITY_DISTRIBUTION {year} {seat.Id} towns={sites.Count(x => x.Kind == CityMiniatureKind.CityCluster && IsRussian(x))} seatMatches={string.Join(",", sites.Where(x => globe.VerificationHarborCity(x)==seat.Id).Select(x=>x.Kind.ToString()))}");
            var ordinary = sites.Where(p => p.Kind == CityMiniatureKind.CityCluster && IsRussian(p))
                .OrderBy(p => MathF.Pow(p.Latitude - seat.Latitude, 2) +
                              MathF.Pow((p.Longitude - seat.Longitude) * p.LongitudeScale, 2))
                .ThenBy(p => p.CityIndex).FirstOrDefault();
            if (capital == default || !IsRussian(capital) || ordinary == default || !globe.VerificationHarborStyle)
            {
                Check(false, $"city models require realistic RUS seat {seat.Id} and ordinary city, prepared={sites.Length} capital={capital} ordinary={ordinary}");
                return;
            }

            foreach (var site in new[] { capital, ordinary })
            {
                var city = globe.VerificationHarborCity(site);
                Check(CityMiniatureLayout.FootprintOnLand(world.ProvinceMap, world.DestroyedProvinces,
                    site.Latitude, site.Longitude, site.FootprintDeg, site.LongitudeScale), $"city {city} on land");
                foreach (var (view, distance) in new[] { ("medium", 6.8f), ("near", near) })
                {
                    game.VerificationContinuityView(false, site.Latitude, site.Longitude, distance);
                    await Wait(first: .4);
                    var camera = globe.VerificationHarborCamera;
                    var (batch, slot, detailed, hasDetailLayer) = globe.VerificationCityBatch(site);
                    if (batch is null || !batch.IsVisibleInTree() || slot < 0 ||
                        slot >= batch.Multimesh.VisibleInstanceCount || batch.Multimesh.Mesh is not ArrayMesh mesh)
                    {
                        Check(false, $"missing live model {city} {view} slot={slot}");
                        continue;
                    }
                    var origin = batch.ToGlobal(batch.Multimesh.GetInstanceTransform(slot).Origin);
                    var triangles = CityMeshTriangles(mesh);
                    Check(camera.IsPositionInFrustum(origin) && origin.Dot(camera.GlobalPosition - origin) > 0 &&
                        triangles > 0 && globe.VerificationHarborLayerVisible, $"visible {city} {view}");
                    var (batches, instances, inFrame) = globe.VerificationCityCounts(site.Kind, detailed);
                    if (hasDetailLayer) Check(detailed == (view == "near"), $"city {city} {view} detail={detailed}");
                    GD.Print(FormattableString.Invariant($"CITY_MODELS year={year} city={city} kind={site.Kind} view={view} distance={distance:F2} detail={detailed} batches={batches} instances={instances} frontOrigins={inFrame} meshTriangles={triangles} batchTriangles={instances * (long)triangles}"));
                    var key = $"{label}-city-{year}-{city}";
                    await CaptureCityPixels(game, camera, batch, slot, key + "-" + view, isolate);
                    if (view != "near") continue;
                    // Same live map, oblique inspection of the selected mesh with the orbit rig untouched.
                    var detail = new Camera3D { Near = .001f, Far = 30f, Fov = 28f, CullMask = camera.CullMask };
                    camera.AddChild(detail);
                    try
                    {
                        var up = origin.Normalized();
                        detail.GlobalPosition = origin + up * .043f + camera.GlobalBasis.X * .026f - camera.GlobalBasis.Y * .038f;
                        detail.LookAt(origin + up * .004f, up);
                        detail.MakeCurrent();
                        globe.VerificationWakeHarbor();
                        await Wait(first: .12);
                        await CaptureCityPixels(game, detail, batch, slot, key + "-detail", isolate);
                    }
                    finally
                    {
                        camera.MakeCurrent();
                        globe.VerificationWakeHarbor();
                        detail.QueueFree();
                    }
                }
            }
            Check(world.IsPaused && CampaignFingerprint.Of(world) == fingerprint, "city shots leave the paused campaign unchanged");
        }
        finally
        {
            globe.CityLabelsEnabled = labels;
            game.VerificationAtlasQuality = quality;
            game.VerificationApplyAtlasStyle();
            game.VerificationRenderWeather = weather;
            world.IsPaused = paused;
        }
    }

    private static int CityMeshTriangles(ArrayMesh mesh)
    {
        var count = 0;
        for (var i = 0; i < mesh.GetSurfaceCount(); i++)
        {
            var indices = mesh.SurfaceGetArrayIndexLen(i);
            count += (indices > 0 ? indices : mesh.SurfaceGetArrayLen(i)) / 3;
        }
        return count;
    }

    // Hide only the selected instance inside the planet for one comparison. Require its
    // pixels to disappear AND return, so drifting clouds or a changing label can't pass.
    private async Task CaptureCityPixels(DealOrForceGame game, Camera3D camera, MultiMeshInstance3D batch, int slot, string key, bool isolate)
    {
        var globe = game.VerificationGlobe;
        var mm = batch.Multimesh;
        var transform = mm.GetInstanceTransform(slot);
        var position = camera.UnprojectPosition(batch.ToGlobal(transform.Origin));
        var view = camera.GlobalTransform;
        async Task<Image> Shot(string phase)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            globe.VerificationWakeHarbor();
            if (!isolate)
            {
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                return game.VerificationMapImage();
            }

            // The game reapplies MilitaryMarkersEnabled in _Process, even while
            // paused. Mask the actual counter roots for exactly this draw, after
            // presentation has positioned them. Never write the campaign flag.
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePreDraw);
            var roots = globe.VerificationCityCounterRoots();
            var supportId = globe.VerificationCitySupportAt(camera, position);
            try
            {
                foreach (var (node, _) in roots) node.Visible = false;
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                var visible = roots.Count(r => GodotObject.IsInstanceValid(r.Node) && r.Node.IsVisibleInTree());
                GD.Print($"CITY_ISOLATION shot={key} phase={phase} supportAtCentre={supportId} roots={roots.Length} shownBefore={roots.Count(r => r.WasVisible)} visibleAfterDraw={visible}");
                Check(roots.Length > 0 && visible == 0, $"city counters isolated {key} {phase}");
                return game.VerificationMapImage();
            }
            finally
            {
                foreach (var (node, wasVisible) in roots)
                    if (GodotObject.IsInstanceValid(node)) node.Visible = wasVisible;
                globe.VerificationWakeHarbor();
            }
        }

        using var on = await Shot("on");
        Check(on.SavePng(System.IO.Path.Combine(_captureDirectory, key + ".png")) == Error.Ok, $"city shot {key}");
        var hidden = transform;
        hidden.Origin = Vector3.Zero;
        Image comparison;
        try
        {
            mm.SetInstanceTransform(slot, hidden);
            comparison = await Shot("off");
        }
        finally
        {
            mm.SetInstanceTransform(slot, transform);
            globe.VerificationWakeHarbor();
        }
        using var off = comparison;
        using var restored = await Shot("restored");
        if (!camera.Current || !view.IsEqualApprox(camera.GlobalTransform) ||
            on.GetSize() != off.GetSize() || on.GetSize() != restored.GetSize())
        {
            Check(false, $"city camera or frame dimensions changed {key}");
            return;
        }

        var centre = position * (Vector2)on.GetSize() / camera.GetViewport().GetVisibleRect().Size;
        var region = new Rect2I((Vector2I)centre - new Vector2I(96, 96), new Vector2I(192, 192))
            .Intersection(new Rect2I(Vector2I.Zero, on.GetSize()));
        if (!region.HasArea()) { Check(false, $"city {key} outside image"); return; }
        static byte[] Read(Image image, Rect2I area)
        {
            using var crop = image.GetRegion(area);
            crop.Convert(Image.Format.Rgba8);
            return crop.GetData();
        }
        var a = Read(on, region);
        var b = Read(off, region);
        var c = Read(restored, region);
        int pixels = 0;
        for (int i = 0; i < a.Length; i += 4)
        {
            static int Delta(byte[] x, byte[] y, int at) =>
                Math.Abs(x[at] - y[at]) + Math.Abs(x[at + 1] - y[at + 1]) + Math.Abs(x[at + 2] - y[at + 2]);
            if (Delta(a, b, i) > 24 && Delta(b, c, i) > 24 && Delta(a, c, i) <= 6) pixels++;
        }
        GD.Print($"CITY_PIXELS shot={key} pixels={pixels} region={region}");
        Check(pixels >= 3, $"city {key} has visible geometry, changed pixels={pixels}");
    }
}

public sealed partial class GlobePresentation
{
    internal (Node3D Node, bool WasVisible)[] VerificationCityCounterRoots() =>
        new Node3D[] { _armyRoot, _fleetRoot, _battleRoot, _supportMarkerRoot, _supportRangeNode }
            .Where(node => GodotObject.IsInstanceValid(node))
            .Select(node => (Node: node, WasVisible: node.Visible)).ToArray();

    // Support plates ("REST") live under LongRangeBases, independently of armies.
    internal int VerificationCitySupportAt(Camera3D camera, Vector2 pixel) =>
        camera == _camera && GodotObject.IsInstanceValid(_supportMarkerRoot) &&
        TryPickSupport(pixel, out var formation) ? formation.Id : -1;

    private MultiMeshInstance3D VerificationCityLayer(CityMiniatureKind kind, int chunk)
    {
        var path = chunk < 0
            ? (kind == CityMiniatureKind.CapitalMonument ? "CapitalDetail" : "TownDetail")
            : $"CityChunk_{chunk:D2}/{CityMiniatureLayout.ModelNames[(int)kind]}";
        return _cityRoot.GetNodeOrNull<MultiMeshInstance3D>("CityMiniatures3D/" + path);
    }

    // The original renderer has only chunks. A promoted district masks its overview
    // slot and uses a separate layer with the same world transform.
    internal (MultiMeshInstance3D Batch, int Slot, bool Detail, bool HasDetailLayer) VerificationCityBatch(CitySite site)
    {
        var normal = VerificationCityLayer(site.Kind, site.ChunkIndex);
        var close = VerificationCityLayer(site.Kind, -1);
        var slot = 0;
        foreach (var p in _cityMiniatures.PreparedPlacements)
        {
            if (p.ChunkIndex != site.ChunkIndex || p.Kind != site.Kind) continue;
            if (p != site) { slot++; continue; }
            if (normal is null || slot >= normal.Multimesh.VisibleInstanceCount) break;
            if (close is null) return (normal, slot, false, false);
            var position = normal.ToGlobal(normal.Multimesh.GetInstanceTransform(slot).Origin);
            var masked = normal.Multimesh.UseCustomData && normal.Multimesh.GetInstanceCustomData(slot).R > .5f;
            for (int i = 0; i < close.Multimesh.VisibleInstanceCount; i++)
            {
                var point = close.ToGlobal(close.Multimesh.GetInstanceTransform(i).Origin);
                if (position.DistanceSquaredTo(point) < .00000001f)
                    return (close, masked ? i : -1, true, true);
            }
            return (normal, masked ? -1 : slot, false, true);
        }
        return (null, -1, false, close is not null);
    }

    // Counts describe the chosen kind and LOD only. In-frame origins exclude
    // the opposite hemisphere. Neither count is a GPU primitive query.
    internal (int Batches, int Instances, int InFrame) VerificationCityCounts(CityMiniatureKind kind, bool detailed)
    {
        int batches = 0, instances = 0, visible = 0;
        for (int chunk = detailed ? -1 : 0; chunk < (detailed ? 0 : CityMiniatureLayout.ChunkCount); chunk++)
        {
            var node = VerificationCityLayer(kind, chunk);
            if (node is null || !node.IsVisibleInTree() || node.Multimesh.VisibleInstanceCount <= 0) continue;
            var mm = node.Multimesh;
            batches++;
            instances += mm.VisibleInstanceCount;
            for (int slot = 0; slot < mm.VisibleInstanceCount; slot++)
            {
                if (mm.UseCustomData && mm.GetInstanceCustomData(slot).R > .5f) continue;
                var point = node.ToGlobal(mm.GetInstanceTransform(slot).Origin);
                if (_camera.IsPositionInFrustum(point) && point.Dot(_camera.GlobalPosition - point) > 0) visible++;
            }
        }
        return (batches, instances, visible);
    }
}
