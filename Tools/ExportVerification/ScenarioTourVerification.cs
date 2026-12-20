using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    /// <summary>
    /// DOF_TOUR_SCENARIO=&lt;id&gt; (with --verify-tour-only): a scenario as a player meets it, photographed. The
    /// scenario window with it chosen, its world loaded the way "Choose country on map" loads it, the country
    /// picker on its first morning, its seat played on the opening day over the world and over Europe (with
    /// the interface and without), and the played country's screens (DOF_TOUR_SCENARIO_SCREENS, a comma or
    /// slash list of OpenScreen names; State Affairs and Diplomacy by default). Written for the 1986 test
    /// scenario (7 December 2026); any listed scenario works.
    /// </summary>
    private async Task TourScenario(DealOrForceGame game, string id)
    {
        if (TraceScenarioZoom)
        {
            if (!HasIsolatedDocuments || DisplayServer.GetName() == "headless")
                throw new InvalidOperationException("The map benchmark needs isolated documents and a rendered window.");
            // Same picture as PC High. Remove only frame caps, including the paused background cap.
            foreach (var key in GraphicsPresets.Choose("pc_high"))
                game.Call("ApplySetting", key);
            SettingsCatalog.Store("vsync", false);
            SettingsCatalog.Store("max_fps", "0");
            SettingsCatalog.Store("background_fps", "0");
            game.Call("ApplySetting", "vsync");
            game.Call("ApplySetting", "max_fps");
            Check(SettingsCatalog.Chosen("graphics_quality") == "high" && SettingsCatalog.Chosen("map_antialiasing") == "2x",
                "high graphics with 2x map antialiasing requested");
        }
        if (TraceScenarioZoom && System.Environment.GetEnvironmentVariable("DOF_VERIFY_MOVEMENT_ART") == "1")
            await VerifyMovementArtwork(game);
        game.VerificationOpenScenarioLibrary(id);
        await Wait(2.0);
        await Capture($"scenario-{id}-library");

        var loaded = await game.VerificationLoadScenario(id);
        Check(loaded, $"scenario {id} is listed and loads from the scenario window");
        if (!loaded) return;
        await Wait(4.0);
        var world = game.VerificationWorld;
        Check(world.ScenarioId == id && (id == "2024" || world.OwnWorld), $"the world behind the picker is scenario {id} ({world.ScenarioId})");
        GD.Print($"TOUR_SCENARIO {id} date={world.Date} countries={world.Nations.Count(n => n.Movement is null && world.HasOwnedLand(n))} " +
                 $"wars={world.Wars.Count(w => !w.Ended)} player={world.Player?.Tag} language={Loc.Language}");
        await Capture($"scenario-{id}-picker");

        // Optional isolated proof of the same controls used on phones and desktops.
        var eraMode = System.Environment.GetEnvironmentVariable("DOF_TOUR_ERA_MODE");
        if (!string.IsNullOrEmpty(eraMode))
        {
            if (eraMode is not ("free" or "historical" or "none"))
                throw new ArgumentException("DOF_TOUR_ERA_MODE expects free, historical or none.");
            game.VerificationOpenPickerWorldDrawer();
            await Wait(.5);
            var row = game.FindChild("PickerEraMode", true, false) as Control;
            Check(row is not null && row.IsVisibleInTree() == (eraMode != "none"),
                "era choices only appear for scenarios with progression");
            if (eraMode != "none")
            {
                var free = eraMode == "free";
                var choice = game.FindChild(free ? "PickerEraFree" : "PickerEraHistorical", true, false) as Button;
                var hint = game.FindChild("PickerEraHint", true, false) as Label;
                Check(choice is { Disabled: false } && choice.IsVisibleInTree(), "era choice is reachable");
                choice?.EmitSignal(BaseButton.SignalName.Pressed);
                await Wait(.5);
                Check(choice is { ButtonPressed: true } && choice.GetNodeOrNull<ColorRect>("SelectedMark") is { Visible: true } &&
                    hint is not null &&
                    hint.Text == Loc.Get(free ? "picker.era.free_hint" : "picker.era.historical_hint") &&
                    game.VerificationPickerWorldSummary.Contains(choice.Text, StringComparison.Ordinal),
                    "era hint, button and picker summary reflect the choice");
                if (choice is not null && hint is not null)
                {
                    var screen = game.GetViewportRect().Grow(1f);
                    Check(screen.Encloses(choice.GetGlobalRect()) && screen.Encloses(hint.GetGlobalRect()),
                        "era switch and explanation fit the viewport");
                }
            }
            await Capture($"scenario-{id}-era-mode");
        }

        if (System.Environment.GetEnvironmentVariable("DOF_TOUR_SCENARIO_PLAYER") is { Length: > 0 } tag)
        {
            var picked = game.VerificationPickScenarioNation(tag);
            Check(picked, $"scenario {id} country picker contains {tag}");
            if (!picked) return;
        }
        game.VerificationBeginPicked();
        await Wait(1.0);
        game.VerificationPause();
        // The opening day is in January: its borders are photographed without the snow, as the store's pictures are.
        if (game.FindChildren("*", "", true, false).OfType<GlobePresentation>().FirstOrDefault() is { } globe) globe.ShowSeasonThisSession(null, 7);
        await Wait(3.0);
        Check(world.ElapsedDays == 0, "the pictures are of the opening day");
        if (!string.IsNullOrEmpty(eraMode))
        {
            var era = game.VerificationWorld.HistoricalEra;
            Check(eraMode == "none" ? era is null : era is not null && era.FreeProgression == (eraMode == "free"),
                "the new campaign has the era mode selected in the picker");
            return;
        }
        if (System.Environment.GetEnvironmentVariable("DOF_VERIFY_MANDATES") == "1")
        {
            await VerifyScenarioMandate(game, id);
            return;
        }
        if (System.Environment.GetEnvironmentVariable("DOF_TOUR_SCENARIO_VIEWS") is { Length: > 0 } viewsPath)
        {
            await CaptureScenarioViews(game, id, viewsPath);
            return;
        }
        var views = new[] { ("world", 28f, 25f, 12.5f), ("europe", 50f, 20f, 9f), ("central-asia", 36f, 66f, 8.6f), ("africa", -8f, 25f, 9.4f), ("berlin", 52.5f, 13.4f, 5.6f) };
        foreach (var (name, latitude, longitude, distance) in views)
        {
            game.VerificationFocusMap(latitude, longitude, distance);
            await Wait(4.0);
            await Capture($"scenario-{id}-{name}");
        }
        game.Call("ToggleInterfaceHidden");
        foreach (var (name, latitude, longitude, distance) in views)
        {
            game.VerificationFocusMap(latitude, longitude, distance);
            await Wait(4.0);
            await Capture($"scenario-{id}-{name}-map");
        }
        game.Call("ToggleInterfaceHidden");
        await Wait(1.0);

        var screens = System.Environment.GetEnvironmentVariable("DOF_TOUR_SCENARIO_SCREENS") is { Length: > 0 } asked ? asked : "State Affairs/Diplomacy";
        foreach (var screen in screens.Split(new[] { ',', '/' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            CloseTourScreens(game);
            await Wait(0.6);
            game.Call("OpenScreen", screen);
            await Wait(2.0);
            GD.Print($"TOUR_SCENARIO_SCREEN {screen} country={world.Player?.Tag}");
            await Capture($"scenario-{id}-screen-" + screen.Replace(' ', '-').ToLowerInvariant());
        }
        CloseTourScreens(game);
    }
    // Camera and actual map hit test. This is separate from the timed POL route.
    private async Task VerifyMovementArtwork(DealOrForceGame game)
    {
        var (tag, lat, lon) = game.VerificationWaitingHeadquarters();
        Check(!string.IsNullOrEmpty(tag), "movement artwork probe finds a deferred headquarters");
        if (string.IsNullOrEmpty(tag)) return;
        game.VerificationFocusMap(lat, lon, 6.4f);
        await Wait(2.5);
        game.VerificationWakeMap();
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        var (ready, inView, picked) = game.VerificationPickHeadquarters(tag);
        GD.Print(FormattableString.Invariant(
            $"MOVEMENT_REVEAL tag={tag} lat={lat:F3} lon={lon:F3} ready={ready} in_view={inView} picked={picked}"));
        Check(ready && inView && picked == tag, "a deferred headquarters shows its flag and resolves its map hit");
        await Capture("movement-reveal");
        if (ready && inView && picked == tag &&
            System.Environment.GetEnvironmentVariable("DOF_VERIFY_MOVEMENT_TAP") == "1")
        {
            try
            {
                var delivered = game.VerificationTapHeadquarters(tag);
                await Wait(.5);
                var opened = game.VerificationHeadquartersPanel(tag);
                GD.Print($"MOVEMENT_TAP tag={tag} dispatched={delivered} opened={opened}");
                Check(delivered && opened, "the map tap handler opens the selected movement's visible panel");
                await Capture("movement-panel");
            }
            finally { game.VerificationCloseHeadquarters(); }
        }
    }

    private static bool TraceScenarioZoom => System.Environment.GetEnvironmentVariable("DOF_TRACE_ZOOM") == "1";

    // Measure the real transition and then the stopped, redrawn viewport. A paused world normally
    // reuses many frames. Wake it before each draw just as the world-ground test does.
    private async Task MeasureScenarioZoom(DealOrForceGame game, string id, string name, float distance)
    {
        var viewport = game.VerificationMapViewport;
        RenderingServer.ViewportSetMeasureRenderTime(viewport, true);
        var previous = Time.GetTicksUsec();
        var start = previous;
        var transition = new System.Collections.Generic.List<double>(256);
        while (previous - start < 2000000)
        {
            game.VerificationWakeMap();
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            var now = Time.GetTicksUsec();
            transition.Add((now - previous) / 1000.0);
            previous = now;
        }
        const int frames = 60;
        var cpu = new System.Collections.Generic.List<double>(frames);
        var gpu = new System.Collections.Generic.List<double>(frames);
        var wall = new System.Collections.Generic.List<double>(frames);
        for (var i = -12; i < frames; i++)
        {
            game.VerificationWakeMap();
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            var now = Time.GetTicksUsec();
            var dt = (now - previous) / 1000.0;
            previous = now;
            if (i < 0) continue;
            wall.Add(dt);
            var cpuMs = RenderingServer.ViewportGetMeasuredRenderTimeCpu(viewport);
            var gpuMs = RenderingServer.ViewportGetMeasuredRenderTimeGpu(viewport);
            if (cpuMs > 0) cpu.Add(cpuMs);
            if (gpuMs > 0) gpu.Add(gpuMs);
        }
        var view = game.VerificationTourViewport;
        var actual = game.VerificationZoomDistance;
        Check(MathF.Abs(distance - actual) < .04f, $"zoom {name} reaches the requested globe distance");
        Check(game.VerificationWorld.ElapsedDays == 0, $"zoom {name} remains paused on opening day");
        GD.Print(FormattableString.Invariant(
            $"ZOOM_FRAME id={id} player={game.VerificationWorld.Player?.Tag} name={name} renderer={RenderingServer.GetCurrentRenderingMethod()} size={game.VerificationMapSize} aa={view.Msaa3D} cap={Engine.MaxFps} distance={actual:F4} move_n={transition.Count} move_p95_ms={Percentile(transition, .95):F3} move_max_ms={transition.Max():F3} n={frames} frame_p50_ms={Median(wall):F3} frame_p95_ms={Percentile(wall, .95):F3} frame_max_ms={wall.Max():F3} cpu_n={cpu.Count} cpu_p50_ms={(cpu.Count > 0 ? Median(cpu) : -1):F3} cpu_p95_ms={(cpu.Count > 0 ? Percentile(cpu, .95) : -1):F3} gpu_n={gpu.Count} gpu_p50_ms={(gpu.Count > 0 ? Median(gpu) : -1):F3} gpu_p95_ms={(gpu.Count > 0 ? Percentile(gpu, .95) : -1):F3}"));
    }


    // Disposable, paused tour world. VerifyTour exits after this branch.
    // Pay the prerequisite through its command and skip the waiting period
    // without simulating the intervening days or altering the votes.
    private async Task VerifyScenarioMandate(DealOrForceGame game, string id)
    {
        var c = game.VerificationWorld;
        if (!HasIsolatedDocuments || _captureDirectory.Length == 0 || DisplayServer.GetName() == "headless" ||
            c.ScenarioId != id || !c.IsPaused || c.ElapsedDays != 0 || c.Player is not { } n)
        {
            Check(false, "mandate capture needs an isolated, rendered, paused opening and --verify-build-output");
            return;
        }
        var (firstId, targetId, days) = (id, n.Tag) switch
        {
            ("1619", "PLC") => ("h1619_vistula_roll", "h1619_vistula_charter", 90),
            ("1854", "GBR") => ("h1854_health_survey", "h1854_health_works", 60),
            _ => throw new InvalidOperationException("Set DOF_TOUR_SCENARIO and DOF_TOUR_SCENARIO_PLAYER to 1619/PLC or 1854/GBR.")
        };
        // The parish returns open at the 31 July sitting. Only this disposable
        // UI fixture advances the calendar without ticking the rest of the world.
        int offset = id == "1854" ? 211 : 0;
        if (offset > 0)
        {
            var sitting = c.Date;
            sitting.Advance(offset * 24);
            c.Date = sitting;
            typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, offset * 24L);
        }
        if (DecisionCatalog.Find(firstId) is not { } first || DecisionCatalog.Find(targetId) is not { } target ||
            target.Chapter is null || !DecisionCatalog.Visible(c, n, first) || DecisionCatalog.Visible(c, n, target))
        {
            Check(false, $"expected {firstId} before {targetId} in the opening catalogue");
            return;
        }
        var points = DecisionResources.Of(first).Concat(DecisionResources.Of(target))
            .Where(p => p.Currency == "political_points").Sum(p => p.Amount);
        var price = DecisionCatalog.Cost(n, first) + DecisionCatalog.Cost(n, target);
        GD.Print($"MANDATE_FIXTURE {id}/{n.Tag} skip_days={offset + days} added_points={Math.Max(0, points - n.PoliticalPoints)} added_cash={Math.Max(0, price - n.Treasury)}");
        n.PoliticalPoints = Math.Max(n.PoliticalPoints, points);
        n.Treasury = Math.Max(n.Treasury, price);
        new TakeDecisionCommand { IssuerId = n.Id, DecisionId = firstId }.Apply(c);
        if (!n.DecisionAvailableDay.ContainsKey(firstId) || !DecisionCatalog.Visible(c, n, target) ||
            DecisionCatalog.BlockReason(c, n, target) != Loc.Format("early.wait", days))
        {
            Check(false, $"the paid opening decision starts the {days}-day wait for {targetId}");
            return;
        }
        var date = c.Date;
        date.Advance(days * 24);
        c.Date = date;
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, c.ElapsedHours + days * 24L);
        CloseTourScreens(game);
        game.Call("Refresh");
        await Wait(.5);

        var before = CampaignFingerprint.Of(c);
        var summary = target.Chapter.ConsentSummary(c, n);
        var refusal = DecisionCatalog.BlockReason(c, n, target);
        Check(c.ElapsedDays == offset + days && (summary.Contains('✓') || summary.Contains('×')), $"{targetId} has measured votes at the deadline");
        game.Call("OpenScreen", "Decisions");
        await Wait(.6);
        if (game.FindChild("AgendaEntries", true, false) is not ItemList list || !list.IsVisibleInTree())
        {
            Check(false, "the decisions screen exposes the agenda catalogue");
            return;
        }
        int index = Enumerable.Range(0, list.ItemCount).FirstOrDefault(i => list.GetItemMetadata(i).AsString() == targetId, -1);
        Check(index is 0 or 1, $"the player can find {targetId} in the unfiltered agenda");
        if (index < 0) return;
        list.Select(index);
        list.EnsureCurrentIsVisible();
        list.EmitSignal(ItemList.SignalName.ItemSelected, index);
        await Wait(.3);
        var detail = game.FindChild("AgendaSelectedDetail", true, false) as Control;
        var vote = detail?.GetChildren().OfType<Label>().FirstOrDefault(l => l.Text.Contains(summary, StringComparison.Ordinal));
        if (vote is null || detail.FindChild("Decision_" + targetId, true, false) is not Button button)
        {
            Check(false, $"{targetId} selected detail contains both vote indicators and the matching order");
            await Capture($"scenario-{id}-{targetId}-missing");
            return;
        }
        Check(list.GetSelectedItems().SequenceEqual(new[] { index }) &&
            (detail.FindChild("AgendaTitle", true, false) as Label)?.Text == Loc.Get(target.Name), $"{targetId} selection and title agree");
        foreach (var name in new[] { "AgendaCost", "AgendaEffects" })
            Check(detail.FindChild(name, true, false) is Label { Text.Length: > 0 } label && label.IsVisibleInTree(), targetId + " " + name);
        Check(button.Disabled == (refusal.Length > 0) && (refusal.Length == 0 ||
            (detail.FindChild("AgendaReason", true, false) as Label)?.Text == Loc.Get(refusal)), $"{targetId} order availability and reason match the campaign");
        foreach (var control in new Control[] { vote, button })
        {
            for (var parent = control.GetParent(); parent is not null; parent = parent.GetParent())
                if (parent is ScrollContainer scroll) scroll.EnsureControlVisible(control);
            await Wait(.25);
            var part = control == vote ? "votes" : "action";
            Check(control.IsVisibleInTree() && control.Size.X > 0 && control.Size.Y > 0, $"{targetId} {part} is visible");
            CheckFits(control, $"{targetId} {part}");
            await Capture($"scenario-{id}-{targetId}-{part}");
        }
        var after = CampaignFingerprint.Of(c);
        Check(before == after && !n.DecisionAvailableDay.ContainsKey(targetId), $"reading {targetId} issued no order or simulation change");
        GD.Print($"MANDATE_UI {id}/{n.Tag} decision={targetId} day={c.ElapsedDays} index={index} disabled={button.Disabled} before={before} after={after} votes={summary.Replace('\n', ' ')}");
    }

    // QA-only: same scenario, season, camera centre and viewport across a zoom sweep.
    private async Task CaptureScenarioViews(DealOrForceGame game, string id, string path)
    {
        var views = new System.Collections.Generic.List<(string Name, float Latitude, float Longitude, float Distance)>();
        var names = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(path)) { Check(false, "scenario zoom fixture not found"); return; }
        var format = System.Globalization.CultureInfo.InvariantCulture;
        foreach (var line in File.ReadLines(path))
        {
            var clean = line.Trim();
            if (clean.Length == 0 || clean.StartsWith('#')) continue;
            var parts = clean.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            var valid = parts.Length == 4 &&
                parts[0].All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_') &&
                float.TryParse(parts[1], System.Globalization.NumberStyles.Float, format, out var lat) &&
                float.TryParse(parts[2], System.Globalization.NumberStyles.Float, format, out var lon) &&
                float.TryParse(parts[3], System.Globalization.NumberStyles.Float, format, out var dist) &&
                float.IsFinite(lat) && lat >= -90 && lat <= 90 &&
                float.IsFinite(lon) && lon >= -180 && lon <= 180 &&
                float.IsFinite(dist) && dist > 0;
            if (!valid || !names.Add(parts[0]) || views.Count >= 24)
            { Check(false, "invalid, duplicate or excessive scenario zoom fixture rows"); return; }
            views.Add((parts[0], float.Parse(parts[1], format), float.Parse(parts[2], format), float.Parse(parts[3], format)));
        }
        Check(views.Count > 0, "scenario zoom fixture contains at least one valid view");
        if (views.Count == 0) return;
        game.Call("ToggleInterfaceHidden");
        try
        {
            foreach (var (name, latitude, longitude, distance) in views)
            {
                game.VerificationFocusMap(latitude, longitude, distance);
                if (TraceScenarioZoom) await MeasureScenarioZoom(game, id, name, distance);
                else await Wait(4.0);
                GD.Print(FormattableString.Invariant($"TOUR_SCENARIO_VIEW id={id} name={name} lat={latitude} lon={longitude} distance={distance}"));
                await Capture($"scenario-{id}-{name}-map");
            }
        }
        finally { game.Call("ToggleInterfaceHidden"); }
    }
}

public sealed partial class GlobePresentation
{
    internal float VerificationZoomDistance => _flatMap ? -1f : _distance;
    internal bool VerificationTapHeadquarters(string tag)
    {
        if (_movementLayer is null || CountrySelectionOnly || PlanEraseMode || SupportRebaseArmed || IsDesktopArmyPointOrderArmed?.Invoke() == true ||
            HasMapPlacementTool?.Invoke() == true ||
            IsMapCovered?.Invoke() == true || !_movementLayer.TryVerifiedCentre(tag, out var centre)) return false;
        DispatchPrimaryClick(centre);
        return true;
    }
    internal (string, float, float) VerificationWaitingHeadquarters() =>
        _movementLayer?.FindWaitingHeadquarters() ?? ("", 0f, 0f);
    internal (bool, bool, string) VerificationPickHeadquarters(string tag) =>
        _movementLayer?.PickHeadquarters(tag, _camera) ?? (false, false, "");

    private sealed partial class MovementLayer
    {
        internal (string, float, float) FindWaitingHeadquarters()
        {
            var marker = _markers.Where(m => m.WaitingFlag is not null && m.IsStanding &&
                IsInstanceValid(m.Node) && MathF.Abs(m.Latitude) < 55f)
                .OrderBy(m => m.Node.Visible).ThenBy(m => MathF.Abs(m.Offset)).FirstOrDefault();
            return marker is null ? ("", 0f, 0f) : (marker.Nation.Tag, marker.Latitude, marker.Longitude);
        }

        private Vector2 _verifiedCentre;
        internal bool TryVerifiedCentre(string tag, out Vector2 centre)
        {
            centre = _verifiedCentre;
            return TryPickAt(centre, out var nation) && nation?.Tag == tag;
        }

        internal (bool, bool, string) PickHeadquarters(string tag, Camera3D camera)
        {
            var marker = _markers.FirstOrDefault(m => m.Nation.Tag == tag);
            if (marker is null || !IsInstanceValid(marker.Node) || !marker.Node.IsVisibleInTree())
                return (false, false, "");
            var ready = marker.WaitingFlag is null && marker.RoundelResolved &&
                        marker.Art.IsVisibleInTree() && IsInstanceValid(marker.Art.Texture) &&
                        !ReferenceEquals(marker.Art.Texture, _mark);
            var at = marker.Node.GlobalPosition;
            var scale = FixedWorldScale(camera, at) * marker.Node.Scale.X * PixelSize;
            var centre = camera.UnprojectPosition(at +
                camera.GlobalBasis.X.Normalized() * (marker.Offset * scale) -
                camera.GlobalBasis.Y.Normalized() * (RowSink * scale));
            var inView = camera.GetViewport().GetVisibleRect().HasPoint(centre);
            _verifiedCentre = centre;
            return (ready, inView, TryPickAt(centre, out var nation) ? nation.Tag : "");
        }
    }
}

public partial class DealOrForceGame
{
    internal float VerificationZoomDistance => _globe.VerificationZoomDistance;
    internal bool VerificationTapHeadquarters(string tag) => _globe.VerificationTapHeadquarters(tag);
    internal bool VerificationHeadquartersPanel(string tag) =>
        _movementShown?.Tag == tag && _movementPanel is not null && _movementPanel.IsVisibleInTree() &&
        _movementPanel.Size.X > 0 && _movementPanel.Size.Y > 0 &&
        _movementPanel.GetGlobalRect().Intersects(GetViewport().GetVisibleRect());
    internal void VerificationCloseHeadquarters() => CloseMovementPanel();
    internal (string, float, float) VerificationWaitingHeadquarters() => _globe.VerificationWaitingHeadquarters();
    internal (bool, bool, string) VerificationPickHeadquarters(string tag) => _globe.VerificationPickHeadquarters(tag);
    /// <summary>The scenario window (Singleplayer), opened with scenario <paramref name="id"/> chosen.</summary>
    internal void VerificationOpenScenarioLibrary(string id)
    {
        _authorScenarioId = id ?? "";
        OpenScenarioLibrary();
    }

    /// <summary>Scenario <paramref name="id"/> loaded as "Choose country on map" loads it, and the country picker opened on it.</summary>
    internal async Task<bool> VerificationLoadScenario(string id)
    {
        var entry = ScenarioLibrary.Discover(ScenarioRoots, Path.Combine(AuthorRoot, "scenarios"))
            .FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase));
        if (entry is null || _isLoading) return false;
        if (!await RebuildAuthoredScenarioWithLoading(entry)) return false;
        CloseAuthorWindow(restoreClock: false);
        OpenCountryPicker();
        return true;
    }

    /// <summary>The picker's "Begin as" button.</summary>
    internal void VerificationBeginPicked() => BeginPickedCampaign();

    internal bool VerificationPickScenarioNation(string tag)
    {
        if (_campaign?.NationByTag(tag) is not { } nation) return false;
        SetPickerNation(nation, focus: true);
        return true;
    }

}
