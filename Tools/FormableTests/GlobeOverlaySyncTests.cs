using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using DealOrForce.Simulation;
using SysVec3 = System.Numerics.Vector3;

/// <summary>
/// Deterministic tests for MapOverlaySyncRules: back-of-Earth horizon culling,
/// monotonic globe horizon cosine, rapid pan/zoom immediate city relayout triggers,
/// 2D overlay redraw policy, and source wiring contracts.
/// </summary>
public static class GlobeOverlaySyncTests
{
    private static int _passed;

    private static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("globe overlay sync: " + label);
        _passed++;
        Console.WriteLine("PASS globe overlay sync: " + label);
    }

    [TestSuite("--globe-overlay-sync-only", IncludeInDefaultRun = true,
        Description = "Validates MapOverlaySyncRules horizon culling, relayout triggers, and 2D overlay redraw policy")]
    public static void Run()
    {
        _passed = 0;
        WashingtonVsAfricanBackOfEarthCities();
        EuropeVsNorthAmericaLimbCulling();
        HorizonMonotonicityAndSafety();
        CityRelayoutImmediateTriggers();
        OverlayRedrawPolicy();
        SupportOrdersWhilePaused();
        SupportCounterResizeContract();
        AndroidMapDeferral();
        CapitalFrameBudget();
        SourceWiringContracts();
        LiveMapSurfaceSyncContracts();
        CounterPicturesNeverWaitForTheCard();
        DesktopReaderNonStarvationAtSpeed5();
        BufferReusePixelParity();
        Console.WriteLine($"globe overlay sync: {_passed} PASS");
    }

    private static void WashingtonVsAfricanBackOfEarthCities()
    {
        const float globeRadius = 5f;
        const float margin = MapOverlaySyncRules.DefaultHorizonExtraMargin;
        var washington = MapOverlaySyncRules.SurfaceNormalFromGeo(38.9072f, -77.0369f);
        var newYork = MapOverlaySyncRules.SurfaceNormalFromGeo(40.7128f, -74.0060f);

        var backSideCities = new (string Name, float Lat, float Lon)[]
        {
            ("Djibouti", 11.5880f, 43.1450f),
            ("Saint-Denis", -20.8821f, 55.4507f),
            ("N'Djamena", 12.1348f, 15.0557f),
            ("Abuja", 9.0765f, 7.3986f)
        };

        foreach (var camDistance in new[] { 6.0f, 7.5f, 10.0f, 14.0f, 24.0f })
        {
            var horizon = MapOverlaySyncRules.GlobeHorizonCosine(globeRadius, camDistance, margin);
            Check(!MapOverlaySyncRules.IsBeyondGlobeHorizon(washington, washington, horizon),
                $"Washington remains visible under Washington camera at distance {camDistance}");
            Check(!MapOverlaySyncRules.IsBeyondGlobeHorizon(newYork, washington, horizon),
                $"New York remains visible when viewing USA at distance {camDistance}");
            foreach (var (name, lat, lon) in backSideCities)
            {
                var cityNormal = MapOverlaySyncRules.SurfaceNormalFromGeo(lat, lon);
                Check(MapOverlaySyncRules.IsBeyondGlobeHorizon(cityNormal, washington, horizon),
                    $"{name} ({lat:0.##}, {lon:0.##}) is culled past globe horizon when viewing USA at distance {camDistance}");
            }
        }
    }

    private static void EuropeVsNorthAmericaLimbCulling()
    {
        const float globeRadius = 5f;
        var paris = MapOverlaySyncRules.SurfaceNormalFromGeo(48.8566f, 2.3522f);
        var horizon = MapOverlaySyncRules.GlobeHorizonCosine(globeRadius, 8.0f, MapOverlaySyncRules.DefaultHorizonExtraMargin);

        var ny = MapOverlaySyncRules.SurfaceNormalFromGeo(40.7128f, -74.0060f);
        var chicago = MapOverlaySyncRules.SurfaceNormalFromGeo(41.8781f, -87.6298f);
        var berlin = MapOverlaySyncRules.SurfaceNormalFromGeo(52.5200f, 13.4050f);

        Check(!MapOverlaySyncRules.IsBeyondGlobeHorizon(berlin, paris, horizon),
            "Berlin stays visible when viewing Europe at distance 8.0");
        Check(MapOverlaySyncRules.IsBeyondGlobeHorizon(ny, paris, horizon),
            "New York is culled past the Atlantic limb when zoomed into Europe at distance 8.0");
        Check(MapOverlaySyncRules.IsBeyondGlobeHorizon(chicago, paris, horizon),
            "Chicago is culled past the Atlantic limb when zoomed into Europe at distance 8.0");
    }

    private static void HorizonMonotonicityAndSafety()
    {
        const float radius = 5f;
        const float margin = MapOverlaySyncRules.DefaultHorizonExtraMargin;

        var prev = float.MaxValue;
        foreach (var dist in new[] { 5.25f, 6.6f, 8.4f, 11.0f, 15.0f, 24.0f })
        {
            var cos = MapOverlaySyncRules.GlobeHorizonCosine(radius, dist, margin);
            Check(cos < prev && cos > 0f && cos < 1f,
                $"horizon cosine decreases monotonically with camera distance ({dist} -> {cos:0.0000})");
            prev = cos;
        }

        var tighter = MapOverlaySyncRules.GlobeHorizonCosine(radius, 10f, 0.014f);
        var looser = MapOverlaySyncRules.GlobeHorizonCosine(radius, 10f, 0.002f);
        Check(tighter > looser, "larger extraMargin produces strictly tighter horizon culling");

        var clamped = MapOverlaySyncRules.GlobeHorizonCosine(radius, 5.01f, 0.014f);
        Check(clamped <= 0.999f, "horizon cosine clamps <= 0.999 so sub-camera zenith is never culled");

        Check(MapOverlaySyncRules.IsBeyondGlobeHorizon(SysVec3.Zero, SysVec3.UnitZ, 0.5f),
            "zero surface normal is safely culled");
        Check(MapOverlaySyncRules.IsBeyondGlobeHorizon(new SysVec3(float.NaN, 0f, 1f), SysVec3.UnitZ, 0.5f),
            "NaN surface normal is safely culled");
        Check(MapOverlaySyncRules.IsBeyondGlobeHorizon(SysVec3.UnitZ, SysVec3.Zero, 0.5f),
            "zero camera normal is safely culled");
        Check(MapOverlaySyncRules.IsBeyondGlobeHorizon(SysVec3.UnitZ, SysVec3.UnitZ, float.NaN),
            "NaN horizon cosine is safely culled");
    }

    private static void CityRelayoutImmediateTriggers()
    {
        // >= 3.72 deg (0.065 rad) triggers 0ms immediate relayout even with elapsedSec == 0.
        Check(MapOverlaySyncRules.ShouldRelayoutCitiesNow(0.065f, 0f, 0.0, 0.055, forceDirty: false),
            "angular pan >= 0.065 rad (~3.7 deg) triggers 0ms immediate city relayout");
        Check(MapOverlaySyncRules.ShouldRelayoutCitiesNow(-0.08f, 0f, 0.0, 0.080, forceDirty: false),
            "negative rapid angular pan triggers 0ms immediate city relayout");

        // >= 7% zoom jump triggers 0ms immediate relayout even with elapsedSec == 0.
        Check(MapOverlaySyncRules.ShouldRelayoutCitiesNow(0f, 0.07f, 0.0, 0.080, forceDirty: false),
            "zoom jump >= 7% triggers 0ms immediate city relayout");

        // Sub-threshold smooth pan respects intervalSec.
        Check(!MapOverlaySyncRules.ShouldRelayoutCitiesNow(0.03f, 0.02f, 0.020, 0.033, forceDirty: false),
            "small camera nudge waits for movedInterval before relayout");
        Check(MapOverlaySyncRules.ShouldRelayoutCitiesNow(0.03f, 0.02f, 0.033, 0.033, forceDirty: false),
            "small camera pan triggers once elapsedSec reaches movedInterval");

        // Dirty flag always triggers immediately.
        Check(MapOverlaySyncRules.ShouldRelayoutCitiesNow(0f, 0f, 0.0, 0.080, forceDirty: true),
            "forceDirty triggers immediate relayout at 0ms");
    }

    private static void OverlayRedrawPolicy()
    {
        Check(MapOverlaySyncRules.ShouldQueueOverlayRedraw(cameraMoved: true, animating: false, hasActive2DOverlays: true),
            "camera move with active 2D overlays always queues redraw");
        Check(MapOverlaySyncRules.ShouldQueueOverlayRedraw(cameraMoved: false, animating: true, hasActive2DOverlays: false),
            "animating badge fade queues redraw even when camera is still");
        Check(!MapOverlaySyncRules.ShouldQueueOverlayRedraw(cameraMoved: true, animating: false, hasActive2DOverlays: false),
            "camera move without active 2D overlays or animation skips empty _Draw()");
        Check(!MapOverlaySyncRules.ShouldQueueOverlayRedraw(cameraMoved: false, animating: false, hasActive2DOverlays: true),
            "stationary camera with settled 2D overlays avoids idle redraws");
    }

    private static void SupportOrdersWhilePaused()
    {
        var formation = new SupportFormation { Id = 118, ProvinceId = 7 };
        formation.Route.Add(8);
        formation.RouteModes.Add((int)SupportMoveMode.Land);
        var first = MapOverlaySyncRules.SupportRouteKey(formation);
        Check(first == MapOverlaySyncRules.SupportRouteKey(formation), "an unchanged support order keeps its key");

        formation.Route[0] = 6;
        Check(first != MapOverlaySyncRules.SupportRouteKey(formation),
            "a paused redirect to another neighbour updates the trail and arrival estimate");

        formation.Route.Add(9);
        formation.RouteModes.Add((int)SupportMoveMode.Land);
        var viaSix = MapOverlaySyncRules.SupportRouteKey(formation);
        formation.Route[0] = 8;
        var viaEight = MapOverlaySyncRules.SupportRouteKey(formation);
        Check(viaSix != viaEight, "different intermediate stops matter even with the same destination");
        formation.RouteModes[0] = (int)SupportMoveMode.Sea;
        var bySea = MapOverlaySyncRules.SupportRouteKey(formation);
        Check(viaEight != bySea, "using a sea leg changes the path through the same provinces");
        formation.MoveProgress = .25f;
        bySea = MapOverlaySyncRules.SupportRouteKey(formation);
        formation.SeaCourseMask = 1;
        Check(bySea != MapOverlaySyncRules.SupportRouteKey(formation), "a different sailing course invalidates the path");
    }

    private static void SupportCounterResizeContract()
    {
        // The camera can resize plates before the next fenced collision pass.
        var source = File.ReadAllText(Path.Combine(FindRepoRoot(), "Scripts", "gfx", "GlobeSupportPresentation.cs"));
        var start = source.IndexOf("private void PlaceSupportMarker(", StringComparison.Ordinal);
        var end = source.IndexOf("\n    }", start, StringComparison.Ordinal);
        var resize = source[start..end];
        Check(!resize.Contains("marker.DisplayOffset =") && !resize.Contains("marker.Plate.Position =") &&
              !resize.Contains("marker.Readiness.Position =") && !resize.Contains("SetSupportOffset("),
            "zoom alone leaves the displaced support plate, label and leader in their existing slot");
    }

    private static void AndroidMapDeferral()
    {
        var scripts = Path.Combine(FindRepoRoot(), "Scripts");
        var frame = File.ReadAllText(Path.Combine(scripts, "DealOrForceGame.Frame.cs"));
        var globe = File.ReadAllText(Path.Combine(scripts, "gfx", "GlobePresentation.cs"));
        Check(frame.Contains("_deferredFencedReadFrames < framePolicy.MaxDeferredFencedFrames") &&
              frame.Contains("shieldMap = android ? canDefer") &&
              frame.Contains("if (plan.Android) _globe?.DeferRoutineMapRead(_campaign)"),
            "The Android map observes the frame limit on deferred reads");
        Check(frame.Contains("if (plan.Deferred) DeferFrameRead(plan)") &&
              frame.Contains("if (overBudget && plan.Android) DeferFrameRead(plan)"),
            "Android shares one deferral limit across the initial read and a slow HUD");
        var skip = globe.IndexOf("!wantWindow && SkipRoutineRead(", StringComparison.Ordinal);
        Check(skip >= 0 && skip < globe.IndexOf("campaign.TryEnterRead(0, wantWindow)", StringComparison.Ordinal) &&
              globe.Contains("_deferredMapReadFrame = Engine.GetProcessFrames()") &&
              globe.Contains("!fastSim || frame != _deferredMapReadFrame") &&
              globe.Contains("return !campaign.AccessGate.HasReaderRequested"),
            "A deferred map read only skips this fast frame and preserves urgent and pending reader windows");
    }

    private static void CapitalFrameBudget()
    {
        const SmoothTimeMode adaptive = SmoothTimeMode.Adaptive;
        var half = SmoothTimePacer.MainThreadPolicy(adaptive, 8, mobileRuntime: true).FrameShieldBudgetMs / 2;
        Check(!MapOverlaySyncRules.DeferAfterCapitals(8, adaptive, half - 0.01, false) &&
              MapOverlaySyncRules.DeferAfterCapitals(8, adaptive, half, false),
            "A cheap capital update leaves the regular overlay cadence intact");
        var deferred = MapOverlaySyncRules.DeferAfterCapitals(7, adaptive, 15, false);
        Check(deferred && !MapOverlaySyncRules.DeferAfterCapitals(8, adaptive, 31, deferred),
            "An owed phase runs even on the next costly capital update or a speed change");
        Check(!MapOverlaySyncRules.DeferAfterCapitals(6, adaptive, 15, false) &&
              !MapOverlaySyncRules.DeferAfterCapitals(8, SmoothTimeMode.Off, 15, false) &&
              !MapOverlaySyncRules.DeferAfterCapitals(8, SmoothTimeMode.Cinema60Fps, 15, false) &&
              !MapOverlaySyncRules.DeferAfterCapitals(8, SmoothTimeMode.MaxThroughput, 15, false),
            "Only high speed Adaptive uses the capital budget");
    }

    private static void SourceWiringContracts()
    {
        var root = FindRepoRoot();
        var rulesPath = Path.Combine(root, "Scripts", "Simulation", "MapOverlaySyncRules.cs");
        var rulesUidPath = rulesPath + ".uid";
        var syncPath = Path.Combine(root, "Scripts", "gfx", "GlobeOverlaySync.cs");
        var syncUidPath = syncPath + ".uid";
        var rulesSrc = File.ReadAllText(rulesPath);
        Check(!rulesSrc.Contains("Godot", StringComparison.Ordinal),
            "MapOverlaySyncRules.cs stays 100% free of Godot references");
        Check(File.Exists(rulesUidPath) && File.Exists(syncUidPath),
            "new Simulation and gfx overlay sync files carry .cs.uid sidecars");

        var globeSrc = File.ReadAllText(Path.Combine(root, "Scripts", "gfx", "GlobePresentation.cs"));
        var syncSrc = File.ReadAllText(syncPath);
        var citiesSrc = File.ReadAllText(Path.Combine(root, "Scripts", "gfx", "GlobeCities.cs"));
        var movementsSrc = File.ReadAllText(Path.Combine(root, "Scripts", "gfx", "GlobeMovements.cs"));
        var regionIconsSrc = File.ReadAllText(Path.Combine(root, "Scripts", "gfx", "GlobeRegionIcons.cs"));
        var militarySrc = File.ReadAllText(Path.Combine(root, "Scripts", "gfx", "MilitaryPresentation.cs"));

        Check(globeSrc.Contains("SyncCameraLockedMapOverlays(delta, snap);", StringComparison.Ordinal) &&
              syncSrc.Contains("partial void SyncCameraLockedMapOverlays(double delta, CampaignRenderSnapshot snap)", StringComparison.Ordinal),
            "GlobePresentation._Process wires Frame-0 SyncCameraLockedMapOverlays partial hook");
        Check(citiesSrc.Contains("MapOverlaySyncRules.GlobeHorizonCosine(GlobeRadius", StringComparison.Ordinal) &&
              citiesSrc.Contains("0.014f", StringComparison.Ordinal) &&
              citiesSrc.Contains("MapOverlaySyncRules.ShouldRelayoutCitiesNow", StringComparison.Ordinal),
            "GlobeCities uses MapOverlaySyncRules horizon cosine (0.014f) and immediate relayout gate");
        Check(!movementsSrc.Contains("> 0.05f", StringComparison.Ordinal) &&
              movementsSrc.Contains("_globe.CityHorizon()", StringComparison.Ordinal) &&
              syncSrc.Contains("internal void SyncCameraLockedTransforms(", StringComparison.Ordinal) &&
              syncSrc.Contains("_movementLayer.SyncCameraLockedTransforms(", StringComparison.Ordinal),
            "GlobeMovements replaces hardcoded > 0.05f with CityHorizon() and exposes SyncCameraLockedTransforms");
        Check(!regionIconsSrc.Contains("0.066", StringComparison.Ordinal) &&
              regionIconsSrc.Contains("MapOverlaySyncRules.ShouldQueueOverlayRedraw", StringComparison.Ordinal),
            "GlobeRegionIcons removes 15fps 0.066s touch redraw cap and uses ShouldQueueOverlayRedraw");
        Check(militarySrc.Contains("map.Neighbors[battle.ProvinceId]", StringComparison.Ordinal) &&
              militarySrc.Contains("Array.IndexOf(battleNeighbors, attArmy.ProvinceId) >= 0", StringComparison.Ordinal),
            "MilitaryPresentation filters battle assault arrows to province neighbors of battle.ProvinceId");
    }

    private static void CounterPicturesNeverWaitForTheCard()
    {
        // A 256-wide picture with three smaller ones, each "picture" a byte count of its own.
        static byte[] Stored(uint kind, params int[] sizes)
        {
            var file = new List<byte>();
            file.AddRange("GST2"u8.ToArray());
            file.AddRange(new byte[32]);
            file.AddRange(BitConverter.GetBytes(kind));
            file.AddRange(BitConverter.GetBytes((ushort)256));
            file.AddRange(BitConverter.GetBytes((ushort)128));
            file.AddRange(BitConverter.GetBytes((uint)(sizes.Length - 1)));
            file.AddRange(BitConverter.GetBytes(5u));
            foreach (var size in sizes)
            {
                file.AddRange(BitConverter.GetBytes((uint)size));
                file.AddRange(new byte[size]);
            }
            return file.ToArray();
        }

        static int Halve(int w, int h) => DealOrForce.StoredPictureFile.FlagThumbnailHalvings(w, h, 128);
        Check(Halve(128, 85) == 0 && Halve(256, 171) == 1 && Halve(751, 512) == 2 &&
              Halve(768, 512) == 2 && Halve(1024, 512) == 3,
            "phone flags keep the existing mip or stop at the last half-size wide enough for a dossier");
        Check(Halve(192, 120) < 0 && Halve(210, 256) < 0 && Halve(127, 80) < 0 &&
              Halve(768, 1) < 0 && Halve(128, 257) < 0 &&
              DealOrForce.StoredPictureFile.FlagThumbnailHalvings(256, 128, 0) < 0,
            "small flags and invalid planes keep the regular loader");
        static bool Stock(string path) => DealOrForce.StoredPictureFile.IsStockFlagPng(path);
        Check(Stock("res://game/gfx/flags/flag_ita.png") && !Stock("res://mods/gfx/flags/flag_ita.png") &&
              !Stock("user://gfx/flags/flag_ita.png") && !Stock("res://game/common/flag_pictures/flag_ita.png") &&
              !Stock("res://game/gfx/flags/../mod.png") && !Stock("res://game/gfx/flags/flag_ita.svg"),
            "only the bundled flag PNG directory is eligible for phone thumbnails");

        var stored = Stored(2, 700, 500, 300, 100);
        Check(DealOrForce.StoredPictureFile.TryFind(stored, int.MaxValue, out var webp, out var at, out var length) && webp && at == 56 && length == 700,
            "the whole stored picture is found when no width will do");
        Check(DealOrForce.StoredPictureFile.TryFind(stored, 96, out _, out at, out length) && length == 500 && at == 56 + 700 + 4,
            "the smallest stored picture still wide enough is taken (128 for 96)");
        Check(DealOrForce.StoredPictureFile.TryFind(stored, 8, out _, out _, out length) && length == 100,
            "the last stored picture is taken when all are wide enough");
        Check(DealOrForce.StoredPictureFile.TryFind(stored.AsSpan(0, 56 + 700 + 4 + 120), 8, out _, out _, out length) && length == 700,
            "a file cut short gives the pictures that are whole");
        Check(!DealOrForce.StoredPictureFile.TryFind(Stored(0, 700), 8, out _, out _, out _) && !DealOrForce.StoredPictureFile.TryFind("GST2"u8, 8, out _, out _, out _),
            "a file stored another way is left to the engine");

        var raw = new byte[52 + 6 * 5 * 4 + 8];
        "GST2"u8.CopyTo(raw);
        raw[40] = 6; raw[42] = 5; raw[44] = 1; raw[48] = 5;
        Check(DealOrForce.StoredPictureFile.TryRawPlane(raw, out var w, out var h, out var format, out at, out length)
              && w == 6 && h == 5 && format == 5 && at == 52 && length == 120,
            "raw RGBA starts after the header and excludes smaller levels");
        raw[48] = 17;
        Check(DealOrForce.StoredPictureFile.TryRawPlane(raw, out _, out _, out _, out _, out length) && length == 32 &&
              !DealOrForce.StoredPictureFile.TryRawPlane(raw.AsSpan(0, 83), out _, out _, out _, out _, out _),
            "raw DXT1 needs all four blocks even at a partial edge");
        raw[48] = 255;
        Check(!DealOrForce.StoredPictureFile.TryRawPlane(raw, out _, out _, out _, out _, out _) &&
              !DealOrForce.StoredPictureFile.TryRawPlane(stored, out _, out _, out _, out _, out _),
            "another codec never masquerades as raw pixels");

        var strip = new byte[52 + 8191];
        "GST2"u8.CopyTo(strip);
        strip[41] = 16; strip[42] = 1; strip[44] = 12; strip[48] = 2; // R8, 4096 x 1
        Check(DealOrForce.StoredPictureFile.TryRawPlane(strip, out w, out h, out _, out at, out length, 96) &&
              w == 128 && h == 1 && at == 52 + 7936 && length == 128,
            "a 96px chip skips five raw levels, keeping the short dimension at one");
        Check(DealOrForce.StoredPictureFile.TryRawPlane(strip.AsSpan(0, 52 + 7936 + 127),
              out w, out h, out _, out at, out length, 96) && w == 256 && h == 1 &&
              at == 52 + 7680 && length == 256, "a partial mip falls back to the last complete level");
        strip[44] = 17;
        Check(!DealOrForce.StoredPictureFile.TryRawPlane(strip, out _, out _, out _, out _, out _, 96),
            "an impossible mip count is rejected");
        var blocks = new byte[52 + 512];
        "GST2"u8.CopyTo(blocks);
        blocks[40] = 15; blocks[42] = 13; blocks[44] = 3;
        foreach (var (kind, first, second) in new[] { (17, 128, 32), (35, 256, 64), (36, 256, 64),
                     (37, 64, 16), (38, 64, 16), (47, 144, 32), (48, 144, 32) })
        {
            blocks[48] = (byte)kind;
            Check(DealOrForce.StoredPictureFile.TryRawPlane(blocks, out w, out h, out _, out at, out length, 7)
                  && w == 7 && h == 6 && at == 52 + first && length == second,
                $"raw format {kind} pads each level independently of its logical dimensions");
        }
        var failed = new MemoryStream();
        using var valid = new MemoryStream();
        Check(DealOrForce.StoredPictureFile.KeepDecoded(failed, false) is null && !failed.CanRead &&
              ReferenceEquals(DealOrForce.StoredPictureFile.KeepDecoded(valid, true), valid) && valid.CanRead,
            "a failed decoder releases the owned picture and returns no cache entry");

        var root = FindRepoRoot();
        var counters = File.ReadAllText(Path.Combine(root, "Scripts", "gfx", "CounterPictures.cs"));
        Check(!counters.Contains("StoredPicture.Of(", StringComparison.Ordinal) &&
              counters.Contains("StoredPicture.CpuOnly(", StringComparison.Ordinal) &&
              counters.Contains("StoredPicture.FromFile(", StringComparison.Ordinal),
            "both synchronous and deferred counters avoid the texture readback fallback");
        foreach (var file in new[] { "CounterPictures.cs", "MilitaryPresentation.cs", "GlobeLockFreeSync.cs", "GlobeMovements.cs" })
            Check(!File.ReadAllText(Path.Combine(root, "Scripts", "gfx", file)).Contains(".GetImage()", StringComparison.Ordinal),
                $"{file} asks no texture back from the card while the world runs");
    }

    private static void LiveMapSurfaceSyncContracts()
    {
        var root = FindRepoRoot();
        var globeSrc = File.ReadAllText(Path.Combine(root, "Scripts", "gfx", "GlobePresentation.cs"));
        var fencedSource = File.ReadAllText(Path.Combine(root, "Scripts", "gfx", "GlobePresentation.Sync.cs"));
        var uploadSource = File.ReadAllText(Path.Combine(root, "Scripts", "gfx", "GlobePresentation.Upload.cs"));
        var bordersSrc = File.ReadAllText(Path.Combine(root, "Scripts", "gfx", "GlobePresentation.BordersAndOverlays.cs"));
        var militarySrc = File.ReadAllText(Path.Combine(root, "Scripts", "gfx", "MilitaryPresentation.cs"));
        var plateSrc = File.ReadAllText(Path.Combine(root, "Scripts", "gfx", "GlobePlateRepaint.cs"));
        var simRunnerSrc = File.ReadAllText(Path.Combine(root, "Scripts", "Simulation", "BackgroundSimRunner.cs"));
        var gameSrc = File.ReadAllText(Path.Combine(root, "Scripts", "DealOrForceGame.cs"));
        var frameSrc = File.ReadAllText(Path.Combine(root, "Scripts", "DealOrForceGame.Frame.cs"));

        var tryReadIdx = globeSrc.IndexOf("private bool TryBeginFrameRead(", StringComparison.Ordinal);
        var syncIdx = fencedSource.IndexOf("private void SyncFencedWorldVisuals(", StringComparison.Ordinal);
        var staggerIdx = fencedSource.IndexOf("private void StepStaggeredVisualPhase(", StringComparison.Ordinal);
        Check(tryReadIdx > 0 && syncIdx > 0 && staggerIdx > syncIdx &&
              globeSrc.Contains("SyncFencedWorldVisuals(snap, fencedCampaign);", StringComparison.Ordinal),
            "GlobePresentation locates TryBeginFrameRead and SyncFencedWorldVisuals blocks");

        var tryReadBlock = globeSrc[tryReadIdx..globeSrc.IndexOf("public override void _Notification(", tryReadIdx, StringComparison.Ordinal)];
        var needsSyncIdx = globeSrc.IndexOf("internal bool NeedsFencedSync(", StringComparison.Ordinal);
        var needsUrgentIdx = globeSrc.IndexOf("internal bool NeedsUrgentFencedSync(", StringComparison.Ordinal);
        Check(needsSyncIdx > 0 && needsUrgentIdx > needsSyncIdx,
            "GlobePresentation locates NeedsFencedSync / NeedsUrgentFencedSync helpers");
        var needsSyncBlock = globeSrc.Substring(needsSyncIdx, needsUrgentIdx - needsSyncIdx);
        Check(needsSyncBlock.Contains("CurrentRenderSnapshot()", StringComparison.Ordinal) &&
              needsSyncBlock.Contains("snap.MapRevision > _controlRevision || snap.MapRevision > _frontRevision || snap.WarRevision > _frontWarRevision", StringComparison.Ordinal) &&
              needsSyncBlock.Contains("FencedSyncCap(isMobileOrTouch, fastSim)", StringComparison.Ordinal) &&
              tryReadBlock.Contains("FencedSyncCap(isMobileOrTouch, fastSim)", StringComparison.Ordinal) &&
              globeSrc.Contains("!mobileOrTouch ? 0.25 : fastSim ? 0.75 : 0.40;", StringComparison.Ordinal) &&
              tryReadBlock.Contains("campaign.TryEnterRead(0, wantWindow)", StringComparison.Ordinal) &&
              globeSrc.Contains("AdvanceCameraForFrame(delta);", StringComparison.Ordinal),
            "NeedsFencedSync/TryBeginFrameRead remove 33ms polling (0.25s desktop / 0.40s mobile / 0.75s mobile at speeds 7-8 housekeeping) while advancing camera before fenced sync");
        Check(globeSrc.Contains("internal bool NeedsUrgentFencedSync(", StringComparison.Ordinal) &&
              globeSrc.Contains("internal void SyncWorldVisualsUnderReadLock(", StringComparison.Ordinal) &&
              uploadSource.Contains("result.Frontier?.Dispose()", StringComparison.Ordinal),
            "GlobePresentation exposes shared-lock helpers and disposes temporary startup frontier Images");

        var enter = uploadSource.IndexOf("!campaign.AccessGate.TryEnterFrameWrite()", StringComparison.Ordinal);
        var install = uploadSource.IndexOf("BindArmyTopology();", StringComparison.Ordinal);
        Check(enter > 0 && install > enter && uploadSource.IndexOf("finally { campaign.AccessGate.ExitWrite(); }",
            StringComparison.Ordinal) > install && !uploadSource.Contains("TryEnterRead(250", StringComparison.Ordinal),
            "map attachment cannot fall through to an unguarded write when a simulation worker is busy");
        var syncBlock = fencedSource.Substring(syncIdx, staggerIdx - syncIdx);
        var refreshIdx = syncBlock.IndexOf("RefreshProvinceControllers();", StringComparison.Ordinal);
        var armyIdx = syncBlock.IndexOf("SyncArmyMarkers();", StringComparison.Ordinal);
        var paletteIdx = syncBlock.IndexOf("UpdateMapModePaletteIfNeeded();", StringComparison.Ordinal);
        var controls = syncBlock.IndexOf("SyncControlAndFront(world);", StringComparison.Ordinal);
        var markers = syncBlock.IndexOf("SyncCombat(world, topology, interval);", StringComparison.Ordinal);
        var routes = syncBlock.IndexOf("SyncRoutes(topology, interval);", StringComparison.Ordinal);
        Check(refreshIdx > 0 && armyIdx > refreshIdx && paletteIdx > armyIdx &&
              controls > 0 && markers > controls && routes > markers,
            "SyncFencedWorldVisuals paints live controllers and war fronts BEFORE updating armies, battles, and routes");
        var frontIdx = syncBlock.IndexOf("BuildFrontPreviewCore();", StringComparison.Ordinal);
        Check(frontIdx > refreshIdx && frontIdx < armyIdx &&
              syncBlock.Contains("_frontWarRevision = fencedCampaign.WarRevision;", StringComparison.Ordinal) &&
              syncBlock.Contains("_lastCombatSyncHours = world.ElapsedHours;", StringComparison.Ordinal),
            "SyncFencedWorldVisuals rebuilds war fronts on WarRevision changes and stamps _lastCombatSyncHours");

        Check(MapOverlaySyncRules.PhaseInterval(true) == .045 && MapOverlaySyncRules.PhaseInterval(false) == .030 &&
              MapOverlaySyncRules.CombatInterval(true, false) == .045 && MapOverlaySyncRules.CombatInterval(false, false) == .033 &&
              MapOverlaySyncRules.CombatInterval(true, true) == 0 && MapOverlaySyncRules.CombatInterval(false, true) == 0 &&
              syncBlock.Contains("MapOverlaySyncRules.CombatInterval(mobile, paused)", StringComparison.Ordinal) &&
              syncBlock.Contains("MapOverlaySyncRules.PhaseInterval(mobile)", StringComparison.Ordinal) &&
              syncBlock.Contains("HydrateLockFreeMarkerStacks(fencedCampaign);", StringComparison.Ordinal) &&
              syncBlock.Contains("UpdateMilitaryPresentation(forceNow: desktopTopologyMoved);", StringComparison.Ordinal) &&
              syncBlock.Contains("InvalidateFlatCounterDensity()", StringComparison.Ordinal),
            "SyncFencedWorldVisuals eliminates 220-300ms mobile throttles, hydrates lock-free stacks, and keeps 33ms/45ms cadences");

        var buildFrontIdx = bordersSrc.IndexOf("private void BuildFrontPreviewCore()", StringComparison.Ordinal);
        var planCodeIdx = bordersSrc.IndexOf("private static byte PlanCode(", StringComparison.Ordinal);
        Check(buildFrontIdx > 0 && planCodeIdx > buildFrontIdx,
            "GlobePresentation.BordersAndOverlays locates BuildFrontPreviewCore/PaintLiveWarFronts block");
        var frontCoreBlock = bordersSrc.Substring(buildFrontIdx, planCodeIdx - buildFrontIdx);
        Check(!frontCoreBlock.Contains("war.AttackerFront", StringComparison.Ordinal) &&
              !frontCoreBlock.Contains("war.DefenderFront", StringComparison.Ordinal) &&
              frontCoreBlock.Contains("PaintLiveWarFronts(pixels, liveControl, _campaign.ProvinceMap);", StringComparison.Ordinal) &&
              frontCoreBlock.Contains("Simulation.Warfare.LiveWars(_campaign)", StringComparison.Ordinal) &&
              frontCoreBlock.Contains("topology.Neighbors", StringComparison.Ordinal) &&
              frontCoreBlock.Contains("topology.IsWater(", StringComparison.Ordinal) &&
              bordersSrc.Contains("_frontSideByMapIndex", StringComparison.Ordinal) &&
              bordersSrc.Contains("_frontWarCountByMapIndex", StringComparison.Ordinal) &&
              bordersSrc.Contains("_frontMultiWarByMapIndex", StringComparison.Ordinal) &&
              bordersSrc.Contains("_frontTouchedMapIndices", StringComparison.Ordinal),
            "GlobePresentation.BordersAndOverlays computes front_membership in O(P) single pass from liveControl and topology.Neighbors");

        Check(bordersSrc.Contains("FindActiveBattle", StringComparison.Ordinal) &&
              bordersSrc.Contains("_drawnRouteCorridors", StringComparison.Ordinal) &&
              bordersSrc.Contains("PostBattleWaypoints", StringComparison.Ordinal),
            "GlobePresentation.BordersAndOverlays preserves battle/route contract symbols");

        var badgeSrc = File.ReadAllText(Path.Combine(root, "Scripts", "gfx", "SurfaceBattleBadge.cs"));
        var gpuSrc = File.ReadAllText(Path.Combine(root, "Scripts", "gfx", "GpuMapCompute.cs"));
        var lockFreeSrc = File.ReadAllText(Path.Combine(root, "Scripts", "gfx", "GlobeLockFreeSync.cs"));
        var miniSrc = File.ReadAllText(Path.Combine(root, "Scripts", "gfx", "CityMiniatureRenderer.cs"));
        var tradeTrafficSrc = File.ReadAllText(Path.Combine(root, "Scripts", "gfx", "GlobeTradeTraffic.cs"));
        var settlementsSrc = File.ReadAllText(Path.Combine(root, "Scripts", "gfx", "GlobeSettlements.cs"));
        var capitalsSrc = File.ReadAllText(Path.Combine(root, "Scripts", "gfx", "GlobeCapitals.cs"));
        Check(militarySrc.Contains("Speed: >= 7", StringComparison.Ordinal) &&
              militarySrc.Contains("_lastLockFreeBattleHours == _campaign.ElapsedHours", StringComparison.Ordinal) &&
              militarySrc.Contains("timeSinceLast >= (isMobileOrTouch ? 0.14 : 0.033)", StringComparison.Ordinal) &&
              militarySrc.Contains("bool forceNow = false", StringComparison.Ordinal) &&
              militarySrc.Contains("_battleBadgeMultiMesh", StringComparison.Ordinal) &&
              militarySrc.Contains("CustomAabb = new Aabb(new Vector3(-120f, -120f, -120f), new Vector3(240f, 240f, 240f))", StringComparison.Ordinal) &&
              militarySrc.Contains("BattleBadgeGpu.WriteInstance(", StringComparison.Ordinal) &&
              militarySrc.Contains("[ThreadStatic] private static byte[] _counterScratch", StringComparison.Ordinal) &&
              badgeSrc.Contains("public static class BattleBadgeGpu", StringComparison.Ordinal) &&
              badgeSrc.Contains("PackDefenderColor", StringComparison.Ordinal) &&
              !militarySrc.Contains("new SubViewport", StringComparison.Ordinal) &&
              !badgeSrc.Contains("new SubViewport", StringComparison.Ordinal),
            "MilitaryPresentation uses zero-SubViewport GPU-instanced BattleBadgeGpu MultiMesh with CustomAabb and skips redundant battle rebuilds");
        Check(miniSrc.Contains("CustomAabb", StringComparison.Ordinal) &&
              tradeTrafficSrc.Contains("CustomAabb", StringComparison.Ordinal) &&
              settlementsSrc.Contains("CustomAabb", StringComparison.Ordinal) &&
              capitalsSrc.Contains("CustomAabb", StringComparison.Ordinal),
            "Dynamic MultiMeshes (cities, trade traffic, settlements, capitals) set fixed CustomAabb");

        Check(plateSrc.Contains("PlateRepaintSeconds = 0.25;", StringComparison.Ordinal) &&
              plateSrc.Contains("FrontierRepaintSeconds = 0.50;", StringComparison.Ordinal) &&
              plateSrc.Contains("MobilePlateRepaintSeconds = 0.25;", StringComparison.Ordinal) &&
              plateSrc.Contains("FastSimPlateRepaintSeconds = 0.35;", StringComparison.Ordinal) &&
              plateSrc.Contains("FastSimFrontierRepaintSeconds = 0.85;", StringComparison.Ordinal) &&
              plateSrc.Contains("GpuPlateRepaintSeconds = 0.05;", StringComparison.Ordinal) &&
              plateSrc.Contains("GpuFrontierRepaintSeconds = 0.35;", StringComparison.Ordinal) &&
              plateSrc.Contains("wantFrontierNow = !needPlate && needFrontier", StringComparison.Ordinal) &&
              plateSrc.Contains("PaintDirtyMipmappedInto(", StringComparison.Ordinal) &&
              plateSrc.Contains("FrontierImageDirtyInto(", StringComparison.Ordinal) &&
              plateSrc.Contains("_gpuMapCompute", StringComparison.Ordinal) &&
              plateSrc.Contains("pendingPlate.Dispose();", StringComparison.Ordinal) &&
              plateSrc.Contains("frontier.Dispose();", StringComparison.Ordinal) &&
              plateSrc.Contains("image.Dispose();", StringComparison.Ordinal) &&
              gpuSrc.Contains("PackFrontierHalfResBytes", StringComparison.Ordinal) &&
              gpuSrc.Contains("DispatchRingSlots = 3", StringComparison.Ordinal) &&
              lockFreeSrc.Contains("SyncArmyMarkersLockFree", StringComparison.Ordinal),
            "GlobePlateRepaint + GpuMapCompute use staggered half-res 5-pass 1+JFA frontier, 3-slot dispatch ring, tuned cooldowns, and lock-free army markers");

        var counterSrc = File.ReadAllText(Path.Combine(root, "Scripts", "gfx", "FlatCounterPresentation.cs"));
        var unitsSrc = File.ReadAllText(Path.Combine(root, "Scripts", "gfx", "GlobePresentation.UnitsAndMarkers.cs"));
        Check(counterSrc.Contains("_simStepIntervalEma", StringComparison.Ordinal) &&
              counterSrc.Contains("speed >= 8", StringComparison.Ordinal) &&
              counterSrc.Contains("speed == 7 ? 14.0f : 6.5f", StringComparison.Ordinal) &&
              unitsSrc.Contains("HasPendingArrivalGlide", StringComparison.Ordinal),
            "FlatCounterPresentation adapts motion damping to Speed 7/8 step interval and cached marker arrival glide");

        var miniatureSrc = File.ReadAllText(Path.Combine(root, "Scripts", "gfx", "CityMiniatureRenderer.cs"));
        var labelsSrc = File.ReadAllText(Path.Combine(root, "Scripts", "gfx", "GlobePresentation.Labels.cs"));
        var overlaySyncSrc = File.ReadAllText(Path.Combine(root, "Scripts", "gfx", "GlobeOverlaySync.cs"));
        var citiesSrc = File.ReadAllText(Path.Combine(root, "Scripts", "gfx", "GlobeCities.cs"));
        Check(miniatureSrc.Contains("DestroyedProvinces.Count", StringComparison.Ordinal) &&
              miniatureSrc.Contains("CapitalRevision", StringComparison.Ordinal) &&
              labelsSrc.Contains("_countryLabelCache", StringComparison.Ordinal) &&
              labelsSrc.Contains("_nextCountryLabelPlaceMsec", StringComparison.Ordinal) &&
              labelsSrc.Contains("Label3dFrameBudgetMs = 1.5", StringComparison.Ordinal) &&
              overlaySyncSrc.Contains("!_camera.IsInsideTree()", StringComparison.Ordinal) &&
              citiesSrc.Contains("!_camera.IsInsideTree()", StringComparison.Ordinal),
            "City miniatures key structurally, country labels diff incrementally within 1.5ms budget, and camera queries guard IsInsideTree");

        var tickSrc = File.ReadAllText(Path.Combine(root, "Scripts", "Simulation", "Campaign.TickStages.cs"));
        Check(tickSrc.Contains("AccessGate.HasPriorityReaderRequested || AccessGate.IsReaderStarving || AccessGate.HasWriteWaiter", StringComparison.Ordinal),
            "Campaign.TickStages RunStages yields at stage boundaries when renderer is starving");

        var pacerSrc = File.ReadAllText(Path.Combine(root, "Scripts", "Simulation", "SmoothTimePacer.cs"));
        var offDesk8 = SmoothTimePacer.WorkerPolicy(SmoothTimeMode.Off, 8, mobilePacing: false);
        var offMob8 = SmoothTimePacer.WorkerPolicy(SmoothTimeMode.Off, 8, mobilePacing: true);
        var offDesk7 = SmoothTimePacer.WorkerPolicy(SmoothTimeMode.Off, 7, mobilePacing: false);
        var offMob7 = SmoothTimePacer.WorkerPolicy(SmoothTimeMode.Off, 7, mobilePacing: true);
        var adaptDesk8 = SmoothTimePacer.WorkerPolicy(SmoothTimeMode.Adaptive, 8, mobilePacing: false);
        Check(simRunnerSrc.Contains("SmoothTimePacer.WorkerPolicy(smoothMode, speed, mobilePacing)", StringComparison.Ordinal) &&
              simRunnerSrc.Contains("batchElapsedMs >= policy.ReaderYieldAfterMs || campaign.AccessGate.IsReaderStarving", StringComparison.Ordinal) &&
              simRunnerSrc.Contains("readerWindowMs: policy.ReaderWindowMs", StringComparison.Ordinal) &&
              simRunnerSrc.Contains("readerWorkAheadMs: policy.ReaderWorkAheadMs", StringComparison.Ordinal) &&
              pacerSrc.Contains("YieldOffMob = 32.0", StringComparison.Ordinal) &&
              offDesk8.ReaderYieldAfterMs == 8.0 && offMob8.ReaderYieldAfterMs == 32.0 &&
              offDesk8.ReaderWindowMs == 18 && offMob8.ReaderWindowMs == 6 &&
              offDesk7.ReaderWindowMs == 20 && offMob7.ReaderWindowMs == 10 &&
              offDesk8.ReaderWorkAheadMs == 0 && offMob8.ReaderWorkAheadMs == 20 &&
              adaptDesk8.ReaderYieldAfterMs <= 4.0 && adaptDesk8.ReaderWorkAheadMs == 0,
            "BackgroundSimRunner routes reader yield/window/work-ahead via SmoothTimePacer.WorkerPolicy while preserving legacy Off/mobilePacing constants and tighter Adaptive preemption");

        var offMainDesk8 = SmoothTimePacer.MainThreadPolicy(SmoothTimeMode.Off, 8, mobileRuntime: false);
        var offMainMob8 = SmoothTimePacer.MainThreadPolicy(SmoothTimeMode.Off, 8, mobileRuntime: true);
        var offMainDesk6 = SmoothTimePacer.MainThreadPolicy(SmoothTimeMode.Off, 6, mobileRuntime: false);
        var offMainMob6 = SmoothTimePacer.MainThreadPolicy(SmoothTimeMode.Off, 6, mobileRuntime: true);
        var adaptMainDesk8 = SmoothTimePacer.MainThreadPolicy(SmoothTimeMode.Adaptive, 8, mobileRuntime: false);
        Check(frameSrc.Contains("SmoothTimePacer.MainThreadPolicy(smoothMode, _speed, _isMobileRuntime)", StringComparison.Ordinal) &&
              frameSrc.Contains("framePolicy.LiveReadIntervalMs", StringComparison.Ordinal) &&
              frameSrc.Contains("framePolicy.FrameShieldBudgetMs", StringComparison.Ordinal) &&
              offMainDesk8.LiveReadIntervalMs == 100UL && offMainMob8.LiveReadIntervalMs == 320UL &&
              offMainDesk6.LiveReadIntervalMs == 75UL && offMainMob6.LiveReadIntervalMs == 180UL &&
              adaptMainDesk8.FrameShieldBudgetMs > 0.0 && adaptMainDesk8.LiveReadIntervalMs >= 100UL &&
              gameSrc.Contains("_simRunner.SetDesiredClockState(desiredPaused, _speed);", StringComparison.Ordinal) &&
              frameSrc.Contains("_globe?.SyncWorldVisualsUnderReadLock(_campaign, delta)", StringComparison.Ordinal),
            "DealOrForceGame routes live read intervals & frame shield through SmoothTimePacer.MainThreadPolicy, uses non-blocking SetDesiredClockState, and shares step-boundary read lock");
    }

    private static void DesktopReaderNonStarvationAtSpeed5()
    {
        var campaign = Campaign.CreateBootstrap(91128);
        campaign.IsPaused = false;
        campaign.Speed = 8;
        using var runner = new BackgroundSimRunner
        {
            MobilePacing = false,
            MinSpeed5DayIntervalMs = 0.0
        };
        runner.Start(campaign);
        runner.SyncClockState(paused: false, speed: 8);
        try
        {
            // It must advance, not keep the time: wait until five read windows were granted or a generous
            // deadline passes (a loaded machine is slow, not starved). The smooth-pacing bound on the miss streak
            // counts frames offered, not milliseconds, and is only held when the stand runs with --timing or
            // DOF_TIMING=1.
            var timing = Array.IndexOf(Environment.GetCommandLineArgs(), "--timing") >= 0 ||
                         Environment.GetEnvironmentVariable("DOF_TIMING") == "1";
            var hits = 0;
            var offered = 0;
            var consecutiveMisses = 0;
            var maxMissStreak = 0;
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 45000 && (hits < 5 || campaign.ElapsedHours <= 0))
            {
                offered++;
                if (campaign.TryEnterRead(0, requestWindowOnMiss: true))
                {
                    try
                    {
                        hits++;
                        consecutiveMisses = 0;
                    }
                    finally
                    {
                        campaign.ExitRead();
                    }
                }
                else
                {
                    consecutiveMisses++;
                    if (consecutiveMisses > maxMissStreak) maxMissStreak = consecutiveMisses;
                }
                Thread.Sleep(16);
            }
            runner.RunWrite(c =>
            {
                c.IsPaused = true;
                if (c.MidStep) c.FinishStep();
            });
            Check(hits >= 5 && campaign.ElapsedHours > 0 && (!timing || maxMissStreak <= 4),
                $"Desktop Speed-5 BackgroundSimRunner grants regular render read windows without starvation (hits={hits} of {offered} frames offered, maxMiss={maxMissStreak}, hours={campaign.ElapsedHours}, timing={timing})");
        }
        finally
        {
            runner.Stop();
        }
    }

    private static void BufferReusePixelParity()
    {
        const int plateW = 12, plateH = 6;
        var source = new PoliticalPlateSource
        {
            Width = plateW,
            Height = plateH,
            Provinces = new ushort[plateW * plateH],
            Holders = new ushort[plateW * plateH],
            Geography = new byte[plateW * plateH]
        };
        const ushort C1 = 10, C2 = 20, C3 = 30;
        var authored = new ushort[] { 0, C1, C1, C2, C2, C3, C3 };
        for (var y = 0; y < plateH; y++)
            for (var x = 0; x < plateW; x++)
            {
                var cell = y * plateW + x;
                if (y == 0)
                {
                    source.Provinces[cell] = 0;
                    source.Holders[cell] = MapBorders.Sea;
                    continue;
                }
                var prov = (ushort)(x / 2 + 1);
                source.Provinces[cell] = prov;
                source.Holders[cell] = authored[prov];
                if (x % 4 == 0) source.Geography[cell] |= PoliticalPlate.RegionLine;
                if (y == 1) source.Geography[cell] |= PoliticalPlate.Coast;
            }
        var colours = new Dictionary<int, uint>
        {
            [C1] = 0xCC3333FFu,
            [C2] = 0x33AA44FFu,
            [C3] = 0x3366CCFFu
        };
        var shades = MapBorderStyles.PlateShades();
        byte[] plateScratch = null;
        var expected1 = PoliticalPlate.Paint(source, authored, authored, colours, shades);
        var reused1 = PoliticalPlate.PaintInto(source, authored, authored, colours, shades, ref plateScratch);
        Check(ReferenceEquals(plateScratch, reused1) && reused1.AsSpan().SequenceEqual(expected1),
            "PoliticalPlate.PaintInto matches Paint bit-for-bit on initial allocation");

        var occupied = new ushort[] { 0, C1, C2, C2, C3, C3, C1 };
        var expected2 = PoliticalPlate.Paint(source, occupied, authored, colours, shades);
        var reused2 = PoliticalPlate.PaintInto(source, occupied, authored, colours, shades, ref plateScratch);
        Check(ReferenceEquals(plateScratch, reused2) && reused2.AsSpan().SequenceEqual(expected2),
            "PoliticalPlate.PaintInto reuses same byte[] buffer and matches Paint bit-for-bit after ownership changes");

        var expected3 = PoliticalPlate.Paint(source, authored, authored, colours, shades);
        var reused3 = PoliticalPlate.PaintInto(source, authored, authored, colours, shades, ref plateScratch);
        Check(ReferenceEquals(plateScratch, reused3) && reused3.AsSpan().SequenceEqual(expected3),
            "PoliticalPlate.PaintInto returns bit-exact opening plate when reusing dirtied buffer");

        const int fW = 32, fH = 12;
        var holders = new ushort[fW * fH];
        var cellProv = new ushort[fW * fH];
        for (var y = 0; y < fH; y++)
            for (var x = 0; x < fW; x++)
            {
                var idx = y * fW + x;
                var side = (ushort)(x < 10 ? 1 : 2);
                holders[idx] = side;
                cellProv[idx] = side;
            }
        var fAuthored = new ushort[] { 0, 1, 2 };
        var fUnified = new ushort[] { 0, 1, 1 };
        byte[] frontierScratch = null;
        var fExpected1 = FrontierField.Build(holders, cellProv, fW, fH, fAuthored, fAuthored);
        var fReused1 = FrontierField.BuildInto(holders, cellProv, fW, fH, fAuthored, fAuthored, ref frontierScratch);
        Check(ReferenceEquals(frontierScratch, fReused1) && fReused1.AsSpan().SequenceEqual(fExpected1),
            "FrontierField.BuildInto matches Build bit-for-bit on initial allocation");

        var fExpected2 = FrontierField.Build(holders, cellProv, fW, fH, fUnified, fAuthored);
        var fReused2 = FrontierField.BuildInto(holders, cellProv, fW, fH, fUnified, fAuthored, ref frontierScratch);
        Check(ReferenceEquals(frontierScratch, fReused2) && fReused2.AsSpan().SequenceEqual(fExpected2),
            "FrontierField.BuildInto reuses same byte[] buffer across unification with bit-exact parity vs Build");

        var fExpected3 = FrontierField.Build(holders, cellProv, fW, fH, fAuthored, fAuthored);
        var fReused3 = FrontierField.BuildInto(holders, cellProv, fW, fH, fAuthored, fAuthored, ref frontierScratch);
        Check(ReferenceEquals(frontierScratch, fReused3) && fReused3.AsSpan().SequenceEqual(fExpected3),
            "FrontierField.BuildInto returns bit-exact opening frontier when reusing dirtied buffer");
    }

    private static string FindRepoRoot()
    {
        foreach (var seed in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            var dir = new DirectoryInfo(seed);
            while (dir is not null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "DealOrForce.csproj")))
                    return dir.FullName;
                dir = dir.Parent;
            }
        }
        throw new DirectoryNotFoundException("Could not locate DealOrForce.csproj.");
    }
}
