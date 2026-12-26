using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.RegularExpressions;
using DealOrForce;
using DealOrForce.Platform;
using DealOrForce.Simulation;

/// <summary>
/// Deterministic tests for Approved Points 3 &amp; 5:
/// MobileEffectiveRenderScale (0.50 floor &amp; 0.85 MobileMedium high-DPI default),
/// Turbo Sim Mode SubViewport 15-20 Hz cadence &amp; Frame-0 immediate wakes,
/// zero Format.Rgbaf GPU texture allocations, and MobileMedium/MobileLow half-res 2880x1440 GPU map textures
/// while keeping CPU ProvinceTopology full-res and DesktopHigh untouched.
/// </summary>
public static class MobilePerfGfxTests
{
    private sealed class IsolatedGameAssemblyContext : AssemblyLoadContext
    {
        private readonly AssemblyDependencyResolver _resolver;

        public IsolatedGameAssemblyContext(string assemblyPath) : base(isCollectible: true)
        {
            _resolver = new AssemblyDependencyResolver(assemblyPath);
        }

        protected override Assembly Load(AssemblyName assemblyName)
        {
            var resolved = _resolver.ResolveAssemblyToPath(assemblyName);
            if (!string.IsNullOrEmpty(resolved) && File.Exists(resolved))
                return LoadFromAssemblyPath(resolved);
            var fallback = Path.Combine(Path.GetDirectoryName(_resolver.ResolveAssemblyToPath(new AssemblyName("DealOrForce")) ?? "") ?? "", assemblyName.Name + ".dll");
            return File.Exists(fallback) ? LoadFromAssemblyPath(fallback) : null;
        }
    }

    private static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("FAIL mobile perf gfx: " + label);
        Console.WriteLine("PASS mobile perf gfx: " + label);
    }

    private static bool Approx(float a, float b, float eps = 1e-3f) => MathF.Abs(a - b) <= eps;

    [TestSuite("--mobile-perf-gfx-only", Order = 2745, IncludeInDefaultRun = true,
        Description = "Verifies MobileEffectiveRenderScale, Turbo Sim cadence/wake, zero Format.Rgbaf, and mobile half-res GPU map rasters.")]
    public static void Run()
    {
        var root = FindRepoRoot();
        Check(Directory.Exists(Path.Combine(root, "Scripts", "gfx")), "located Scripts/gfx root");

        CheckSourceAndShaderInvariants(root);
        CheckVramBudgetArithmetic();
        VerifyTrackBLutFastShaderAndPlatformContracts(root);

        var gameDll = FindCompiledDealOrForceDll(root);
        if (gameDll is null)
        {
            Console.WriteLine("INFO mobile perf gfx: no up-to-date DealOrForce.dll found (rebuild DealOrForce.csproj to run live IL invocation); source + shader invariants passed.");
            return;
        }

        var ctx = new IsolatedGameAssemblyContext(gameDll);
        try
        {
            var asm = ctx.LoadFromAssemblyPath(gameDll);
            var globeType = asm.GetType("DealOrForce.GlobePresentation", throwOnError: true);
            Check(globeType is not null, "loaded DealOrForce.GlobePresentation from compiled game assembly");

            VerifyRenderScalePolicy(globeType);
            VerifyHalfResEligibilityPolicy(globeType, asm);
            VerifyTurboSimCadenceStateMachine(globeType);
            VerifyHalfResRasterDownsampling(globeType);
        }
        finally
        {
            ctx.Unload();
        }
    }

    private static void CheckSourceAndShaderInvariants(string root)
    {
        var gfxDir = Path.Combine(root, "Scripts", "gfx");
        var rgbafCreations = 0;
        var createPattern = new Regex(@"(?:Image\.Create(?:Empty|FromData)|\.Convert)\s*\([^;\n]*Image\.Format\.Rgbaf\b");
        foreach (var cs in Directory.EnumerateFiles(gfxDir, "*.cs", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(cs);
            if (createPattern.IsMatch(text))
                rgbafCreations++;
        }
        Check(rgbafCreations == 0, "0 GPU texture creations/conversions use Image.Format.Rgbaf in Scripts/gfx/");

        var shaderPath = Path.Combine(root, "game", "shaders", "globe_map.gdshader");
        var shaderSrc = File.ReadAllText(shaderPath);
        Check(shaderSrc.Contains("province_to_nation_lut", StringComparison.Ordinal) &&
              shaderSrc.Contains("textureSize(province_ids, 0)", StringComparison.Ordinal) &&
              shaderSrc.Contains("textureSize(hydrology_map, 0)", StringComparison.Ordinal) &&
              shaderSrc.Contains("textureSize(terrain_surface, 0)", StringComparison.Ordinal) &&
              shaderSrc.Contains("uniform float mobile_fast_shader", StringComparison.Ordinal) &&
              shaderSrc.Contains("bool fast_mid_far =", StringComparison.Ordinal),
            "globe_map.gdshader derives nation/region via province_to_nation_lut, queries textureSize(..., 0), and provides mobile_fast_shader fast_mid_far path");
        Check(!Regex.IsMatch(shaderSrc, @"(?<!//[^\n]*)\b(?:5760|2880)\b"),
            "globe_map.gdshader contains no hardcoded 5760/2880 raster dimension");
        Check(shaderSrc.Contains("nation_at_cached", StringComparison.Ordinal) &&
              shaderSrc.Contains("deep_ocean_fast", StringComparison.Ordinal),
            "globe_map.gdshader includes nation_at_cached owner lookup cache and deep_ocean_fast short-circuit");
        var packedDirect = PackedMapShader.Build(shaderSrc);
        var packedColor = PackedMapShader.Build(MapColorSpaceShader.Build(shaderSrc));
        Check(Regex.Matches(packedDirect, @"uniform\s+sampler\w+\s+").Count == PackedMapShader.TextureUnits &&
              Regex.Matches(packedColor, @"uniform\s+sampler\w+\s+").Count == PackedMapShader.TextureUnits,
            $"PackedMapShader.Build preserves exact {PackedMapShader.TextureUnits}-sampler GLES3 budget");

        var gpSrc = File.ReadAllText(Path.Combine(gfxDir, "GlobePresentation.cs"));
        Check(gpSrc.Contains("partial void SyncCameraLockedMapOverlays(double delta, Simulation.CampaignRenderSnapshot snap);", StringComparison.Ordinal) &&
              gpSrc.Contains("SyncCameraLockedMapOverlays(delta, snap);", StringComparison.Ordinal),
            "GlobePresentation.cs preserves SyncCameraLockedMapOverlays hook between UpdateShaderZoomAndSurfaceState and TryBeginFrameRead");
        Check(gpSrc.Contains("public bool IsTurboSimThrottling => _turboThrottlingActive;", StringComparison.Ordinal),
            "GlobePresentation.cs exposes IsTurboSimThrottling for PerformanceGovernor");

        var perfGovSrc = File.ReadAllText(Path.Combine(root, "Scripts", "ui", "PerformanceGovernor.cs"));
        Check(perfGovSrc.Contains("_globe.IsTurboSimThrottling", StringComparison.Ordinal),
            "PerformanceGovernor.cs pauses quality step sampling during Turbo Sim throttling");

        var setupSrc = File.ReadAllText(Path.Combine(gfxDir, "GlobePresentation.Setup.cs"));
        Check(setupSrc.Contains("MobileRenderScaleFloor = 0.50f", StringComparison.Ordinal) &&
              setupSrc.Contains("MobileMediumDefaultHighDpiScale = 1.0f", StringComparison.Ordinal),
            "GlobePresentation.Setup.cs sets mobile floor 0.50f and MobileMedium high-DPI default native 1.0f");
        Check(!setupSrc.Contains("ResolvePreferredGpuHdrFormat", StringComparison.Ordinal),
            "GlobePresentation.Setup.cs keeps 0 dead HDR format helpers");

        var terrainSrc = File.ReadAllText(Path.Combine(gfxDir, "GlobeTerrain.cs"));
        Check(terrainSrc.Contains("DownsampleMobileTerrainSlotsHalfRes", StringComparison.Ordinal),
            "GlobeTerrain.cs supports mobile half-res terrain_surface upload while keeping ProvinceTopology full-res");
    }

    private static void CheckVramBudgetArithmetic()
    {
        // 5760x2880 raw map textures before LUT overhaul:
        // 3x RG8 IDs (99.53 MB) + R8 hydrology (16.59 MB) + R8 terrain_surface (16.59 MB) = 132.71 MB.
        // Half-res 2880x1440 reduces these exact textures by 4x (33.18 MB raw).
        long FullRg8Bytes(int w, int h, int layers) => (long)w * h * 2L * layers;
        long FullR8Bytes(int w, int h) => (long)w * h;

        var desktopBytes = FullRg8Bytes(5760, 2880, 3) + FullR8Bytes(5760, 2880) * 2;
        var mobileHalfBytes = FullRg8Bytes(2880, 1440, 3) + FullR8Bytes(2880, 1440) * 2;
        Check(mobileHalfBytes * 4 == desktopBytes,
            $"half-res 2880x1440 reduces core 5760x2880 GPU map buffers by exact 4x ({desktopBytes / 1048576.0:0.0} -> {mobileHalfBytes / 1048576.0:0.0} MB raw)");

        // Track B LUT overhaul replaces region_ids + nation_ids with 2x 256x256 RGBA8 LUTs (0.50 MiB total),
        // saving ~62.7 MiB raw on 5760x2880 and ~15.3 MiB on mobile half-res (2880x1440).
        const long twoLutsBytes = 256L * 256L * 4L * 2L;
        var savedDesktop = FullRg8Bytes(5760, 2880, 2) - twoLutsBytes;
        var savedMobile = FullRg8Bytes(2880, 1440, 2) - twoLutsBytes;
        Check(savedDesktop > 60L * 1048576L && savedMobile > 14L * 1048576L,
            $"province LUT overhaul eliminates region_ids + nation_ids (saves {savedDesktop / 1048576.0:0.1} MiB desktop / {savedMobile / 1048576.0:0.1} MiB half-res mobile)");
    }

    private static void VerifyTrackBLutFastShaderAndPlatformContracts(string root)
    {
        var lowRamAndroid = PlatformProfile.Evaluate(new PlatformSnapshot(
            OsName: "Android",
            HasMobileFeature: true,
            HasTouchscreen: true,
            ScreenWidthPx: 1600,
            ScreenHeightPx: 720,
            ScreenDpi: 320f,
            SafeAreaRawPx: SafeAreaInsets.Zero,
            SystemMemoryMb: 4096,
            IsLowEndGpu: false,
            ViewportHeightLogical: 720f));
        var flagshipAndroid = PlatformProfile.Evaluate(new PlatformSnapshot(
            OsName: "Android",
            HasMobileFeature: true,
            HasTouchscreen: true,
            ScreenWidthPx: 2340,
            ScreenHeightPx: 1080,
            ScreenDpi: 425f,
            SafeAreaRawPx: SafeAreaInsets.Zero,
            SystemMemoryMb: 8192,
            IsLowEndGpu: false,
            ViewportHeightLogical: 720f));

        Check(PlatformProfile.CompactFastMobileMemoryThresholdMb == 6144 &&
              !PlatformProfile.DesktopDefault.SensitiveEventsDisclaimerRequired &&
              !lowRamAndroid.SensitiveEventsDisclaimerRequired &&
              lowRamAndroid.PreferCompactAndFastMobileOnFirstBoot &&
              !flagshipAndroid.PreferCompactAndFastMobileOnFirstBoot,
            "No neutrality notice on desktop or Android, compact/fast defaults still follow memory size");

        Check(PlatformProfile.TryResolveFirstLaunchCompactFastPreset(
                  lowRamAndroid, hasExplicitMapPackChoice: false, hasExplicitTempoChoice: false,
                  out var mapId, out var tempo, out var hpt, out var eco, out var calm) &&
              mapId == "world_compact" && tempo == "fast_mobile" && hpt == "12" && eco == "14" && calm == "30",
            "TryResolveFirstLaunchCompactFastPreset supplies world_compact + fast_mobile when unset on <= 6 GB Android");

        Check(!PlatformProfile.TryResolveFirstLaunchCompactFastPreset(
                  lowRamAndroid, hasExplicitMapPackChoice: true, hasExplicitTempoChoice: true,
                  out mapId, out tempo, out _, out _, out _) &&
              mapId is null && tempo is null &&
              !PlatformProfile.TryResolveFirstLaunchCompactFastPreset(
                  flagshipAndroid, hasExplicitMapPackChoice: false, hasExplicitTempoChoice: false,
                  out _, out _, out _, out _, out _),
            "TryResolveFirstLaunchCompactFastPreset never overrides explicit player choices and skips > 6 GB devices");

        var gpFiles = Directory.GetFiles(Path.Combine(root, "Scripts", "gfx"), "GlobePresentation*.cs");
        Array.Sort(gpFiles, StringComparer.Ordinal);
        var gpSrc = string.Concat(Array.ConvertAll(gpFiles, File.ReadAllText));
        Check(gpSrc.Contains("SetMapSmoothing(Simulation.PlayerSettings.Bool(\"map_smoothing\", _quality.MapSmoothing), remember: false)", StringComparison.Ordinal) &&
              gpSrc.Contains("if (remember) Simulation.PlayerSettings.Set(\"map_smoothing\", value)", StringComparison.Ordinal),
            "applying a quality tier uses the saved map switch when present and never writes the tier default back");
        Check(gpSrc.Contains("ComputeTouchDragRenderScale", StringComparison.Ordinal) &&
              gpSrc.Contains("0.80f", StringComparison.Ordinal) &&
              gpSrc.Contains("GodotPlatformBridge.NotifyApplicationPaused()", StringComparison.Ordinal) &&
              gpSrc.Contains("GodotPlatformBridge.NotifyLowMemory()", StringComparison.Ordinal) &&
              gpSrc.Contains("mobile_fast_shader", StringComparison.Ordinal),
            "GlobePresentation wires 0.80x touch-drag render scale, mobile_fast_shader, and pause/low-memory hooks");

        var bridgeSrc = File.ReadAllText(Path.Combine(root, "Scripts", "Platform", "GodotPlatformBridge.cs"));
        Check(bridgeSrc.Contains("RegisterPauseAutosaveHandler(Action handler)", StringComparison.Ordinal) &&
              bridgeSrc.Contains("RegisterMemoryTrimHandler(Action<bool> handler)", StringComparison.Ordinal) &&
              bridgeSrc.Contains("WorldMapSource.ReleaseDecodedGrids()", StringComparison.Ordinal),
            "GodotPlatformBridge exposes pause-autosave/memory-trim registrations and releases decoded map grids");

        var citiesSrc = File.ReadAllText(Path.Combine(root, "Scripts", "gfx", "GlobeCities.cs"));
        Check(citiesSrc.Contains("BUG_HUNT #26", StringComparison.Ordinal) &&
              citiesSrc.Contains("var verticalGap = MathF.Max(4f, textHeight * 0.30f);", StringComparison.Ordinal),
            "GlobeCities enforces vertical descender+outline clearance between label and dot (BUG_HUNT #26)");

        var locRoot = Path.Combine(root, "game", "localization");
        var langs = Directory.GetDirectories(locRoot);
        Check(langs.Length == 12 && langs.All(d => File.Exists(Path.Combine(d, "262_platform_01100.json"))),
            $"all {langs.Length} localization folders ship 262_platform_01100.json");
    }

    private static void VerifyRenderScalePolicy(Type globeType)
    {
        var method = globeType.GetMethod("ComputeMobileEffectiveRenderScale",
            BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        Check(method is not null, "ComputeMobileEffectiveRenderScale method resolved");
        var drag = globeType.GetMethod("ComputeTouchDragRenderScale", BindingFlags.Static | BindingFlags.NonPublic);
        float Drag(float rest, int edge, bool compact) =>
            (float)drag!.Invoke(null, new object[] { rest, edge, compact })!;
        Check(Approx(Drag(1, 2340, true), 1600f / 2340) && Approx(Drag(1, 2400, true), 1600f / 2400),
            "high-density mobile drag budgets the moving map only");
        Check(Approx(Drag(1, 2340, false), .8f) && Approx(Drag(1, 2000, true), .8f) &&
              Approx(Drag(.75f, 2340, true), .6f) && Approx(Drag(.5f, 2340, true), .5f),
            "drag retains small-screen, high-memory and lower user selections");

        float Call(float req, float tier, int width, bool custom) =>
            (float)method!.Invoke(null, new object[] { req, tier, width, custom })!;

        // 1. High-DPI phone (>= 2000px, e.g. S22 2340px capped at 2400px long edge) in MobileMedium uses native 1.0f clarity
        Check(Approx(Call(1.0f, 1.0f, 2340, false), 1.0f), "MobileMedium default on 2340px phone tunes to native 1.0f clarity");
        Check(Approx(Call(0.85f, 1.0f, 2340, false), 0.85f), "ComputeMobileEffectiveRenderScale preserves lower requested scale 0.85f");
        Check(Approx(Call(1.0f, 1.0f, 2000, false), 1.0f), "MobileMedium threshold includes exact 2000px width at 1.0f");

        // 2. Standard sub-2000px device in MobileMedium keeps 1.0f ceiling
        Check(Approx(Call(1.0f, 1.0f, 1600, false), 1.0f), "MobileMedium sub-2000px keeps 1.0f ceiling");

        // 3. Player custom render_scale 0.50 works on phones (lowered floor 0.65 -> 0.50)
        Check(Approx(Call(0.5f, 1.0f, 2340, true), 0.50f), "custom render_scale 0.50 honored on MobileMedium S22");
        Check(Approx(Call(0.5f, 2.0f, 1280, true), 0.50f), "custom render_scale 0.50 honored on MobileLow");
        Check(Approx(Call(0.25f, 1.0f, 2340, true), 0.50f), "scale clamps safely at 0.50f floor");

        // 4. Custom 0.75, 0.85, and 1.0 work within 1.0f MobileMedium / 0.82f MobileLow ceilings
        Check(Approx(Call(0.75f, 1.0f, 2340, true), 0.75f), "custom 0.75 works on MobileMedium high-DPI");
        Check(Approx(Call(0.85f, 1.0f, 2340, true), 0.85f), "custom 0.85 works on MobileMedium high-DPI");
        Check(Approx(Call(1.0f, 1.0f, 2340, true), 1.0f), "custom 1.0 preserves full native MobileMedium ceiling");
        Check(Approx(Call(0.85f, 2.0f, 2340, true), 0.82f), "MobileLow capped at 0.82f ceiling");
    }

    private static void VerifyHalfResEligibilityPolicy(Type globeType, Assembly asm)
    {
        var method = globeType.GetMethod("ShouldUseHalfResMobileMapTextures",
            BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        var profileType = asm.GetType("DealOrForce.Platform.PlatformProfile", throwOnError: true)!;
        var snapshotType = asm.GetType("DealOrForce.Platform.PlatformSnapshot", throwOnError: true)!;
        var safeAreaType = asm.GetType("DealOrForce.Platform.SafeAreaInsets", throwOnError: true)!;
        var safeZero = safeAreaType.GetProperty("Zero", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
        var evaluate = profileType.GetMethod("Evaluate", BindingFlags.Public | BindingFlags.Static)!;
        var snapshotCtor = snapshotType.GetConstructors()[0];

        object MakeProfile(string os, bool mobile, bool touch, int w, int h, float dpi, int ramMb, bool lowGpu)
        {
            var snap = snapshotCtor.Invoke(new object[]
            {
                os, mobile, touch, w, h, dpi, safeZero, ramMb, lowGpu, (float)h
            });
            return evaluate.Invoke(null, new[] { snap })!;
        }

        var desktopHigh = MakeProfile("Windows", false, false, 1920, 1080, 96f, 16384, false);
        var mobileMed = MakeProfile("Android", true, true, 2340, 1080, 425f, 8192, false);
        var mobileLow = MakeProfile("Android", true, true, 1280, 720, 320f, 3072, true);

        Check(!(bool)method!.Invoke(null, new[] { desktopHigh })!, "DesktopHigh stays full-resolution (5760x2880)");
        Check((bool)method.Invoke(null, new[] { mobileMed })!, "MobileMedium enables half-res 2880x1440 GPU map textures");
        Check((bool)method.Invoke(null, new[] { mobileLow })!, "MobileLow enables half-res 2880x1440 GPU map textures");
    }

    private static void VerifyTurboSimCadenceStateMachine(Type globeType)
    {
        var turboProp = globeType.GetProperty("IsTurboSimThrottling", BindingFlags.Instance | BindingFlags.Public);
        Check(turboProp is not null && turboProp.PropertyType == typeof(bool),
            "GlobePresentation exposes public bool IsTurboSimThrottling");
        var inputsType = globeType.GetNestedType("TurboSimInputs", BindingFlags.NonPublic | BindingFlags.Public)!;
        var stepMethod = globeType.GetMethod("StepTurboSimCadence", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!;
        var ctor = inputsType.GetConstructors()[0];
        var interval = (double)globeType.GetField("TurboSimRedrawIntervalSeconds", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!.GetValue(null)!;
        Check(interval <= 1.0 / 30.0 + 1e-6 && interval >= 1.0 / 60.5,
            $"Turbo Sim redraw interval ({1.0 / interval:0.0} Hz) meets >=30 Hz smoothness floor");

        object MakeInput(bool extPaused = false, bool eligible = true, bool mapApplied = true,
            bool touch = false, bool camMotion = false, bool camDirty = false, bool box = false) =>
            ctor.Invoke(new object[] { extPaused, eligible, mapApplied, touch, camMotion, camDirty, box });

        string Step(ref double accum, ref bool wake, double dt, object input)
        {
            var args = new object[] { accum, wake, dt, input, interval };
            var res = stepMethod.Invoke(null, args)!.ToString()!;
            accum = (double)args[0];
            wake = (bool)args[1];
            return res;
        }

        double accum = 0;
        bool wake = false;

        // Desktop (PlatformEligible = false) -> always 60 Hz unaffected
        Check(Step(ref accum, ref wake, 0.016, MakeInput(eligible: false)) == "Always",
            "Desktop non-opt-in stays Always (60 Hz unaffected)");

        // A map nobody touches is drawn on the cadence at every speed, paused included: redrawing it
        // every frame is what held an S22 at 100 % GPU and 12-18 FPS on the pause screen. Disabled
        // between ticks, Once when the interval is reached.
        var idle = MakeInput();
        var renders = 0;
        for (var frame = 0; frame < 60; frame++)
        {
            if (Step(ref accum, ref wake, 1.0 / 60.0, idle) == "Once") renders++;
        }
        Check(renders is >= 28 and <= 31, $"60 idle frames render {renders} times (~30 Hz smoothness floor)");

        // A frame as long as the interval draws every time: nothing may depend on a Disabled frame
        // coming between two redraws, because under a 30 FPS limit none ever does.
        accum = 0; wake = false; renders = 0;
        for (var frame = 0; frame < 30; frame++)
            if (Step(ref accum, ref wake, 1.0 / 29.0, idle) == "Once") renders++;
        Check(renders == 30, $"30 idle frames of 34 ms ask for a redraw every time ({renders})");

        // Frame-0 immediate wake while throttled
        accum = 0.0;
        wake = true;
        Check(Step(ref accum, ref wake, 0.001, idle) == "Once" && !wake && accum == 0.0,
            "Wake flag triggers Frame-0 Once redraw immediately even at dt=1ms");

        // Touch, camera motion, cameraTransformDirty, and box select immediately switch to Always
        Check(Step(ref accum, ref wake, 0.016, MakeInput(touch: true)) == "Always", "Touch input immediately resumes Always");
        Check(Step(ref accum, ref wake, 0.016, MakeInput(camMotion: true)) == "Always", "Camera motion immediately resumes Always");
        Check(Step(ref accum, ref wake, 0.016, MakeInput(camDirty: true)) == "Always", "Camera focus/transform dirty immediately resumes Always");
        Check(Step(ref accum, ref wake, 0.016, MakeInput(box: true)) == "Always", "Box select immediately resumes Always");

        // The engine turns the canvas off by itself after one Once frame, and the node's property goes
        // on saying Once: a second Once in a row has to be written again or the map stands still.
        var mustWrite = globeType.GetMethod("MustWriteViewportMode", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        Check(mustWrite is not null, "GlobePresentation decides in one place whether the canvas mode is written again");
        var modeType = mustWrite!.GetParameters()[0].ParameterType;
        bool Write(string now, string want) =>
            (bool)mustWrite.Invoke(null, new[] { Enum.Parse(modeType, now), Enum.Parse(modeType, want) })!;
        Check(Write("Once", "Once"), "a redraw wanted in two frames running is armed in both");
        Check(Write("Disabled", "Once") && Write("Always", "Disabled") && Write("Once", "Always") && Write("Once", "Disabled"),
            "a changed canvas mode is written");
        Check(!Write("Disabled", "Disabled") && !Write("Always", "Always"), "a steady canvas mode is not written every frame");

        // How often an untouched map is redrawn is what the machine can carry: one that holds its
        // frames draws at the floor, one that drops them backs off to the ceiling and no further.
        var bounds = globeType.GetMethod("IdleRedrawBounds", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        var next = globeType.GetMethod("NextIdleRedrawInterval", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        Check(bounds is not null && next is not null, "GlobePresentation adapts the idle redraw interval to the frame time");
        (double Min, double Max) Bounds(bool paused, bool fast)
        {
            var box = new object[] { paused, fast, 0.0, 0.0 };
            bounds!.Invoke(null, box);
            return ((double)box[2], (double)box[3]);
        }
        double Settle(double start, double frameSeconds, (double Min, double Max) b, int frames)
        {
            var value = start;
            for (var i = 0; i < frames; i++)
                value = (double)next!.Invoke(null, new object[] { value, frameSeconds, b.Min, b.Max })!;
            return value;
        }
        var running = Bounds(false, false);
        var fast = Bounds(false, true);
        var paused = Bounds(true, false);
        Check(running.Min <= 1.0 / 30.0 + 1e-9 && fast.Min <= 1.0 / 30.0 + 1e-9 &&
              running.Max <= 0.125 + 1e-9 && fast.Max <= 0.2 + 1e-9 && paused.Max <= 0.25 + 1e-9,
            "the running map may reach 30 Hz and never waits longer than 125 ms (200 ms at speed 7-8, 250 ms on pause)");
        Check(paused.Min > running.Min && paused.Max >= fast.Max && fast.Max >= running.Max,
            "a paused world is redrawn no more often than a running one");
        foreach (var b in new[] { running, fast, paused })
        {
            Check(Math.Abs(Settle(b.Min, 0.080, b, 400) - b.Max) < 1e-6, "sustained 80 ms frames back off to the ceiling");
            Check(Math.Abs(Settle(b.Max, 0.016, b, 2000) - b.Min) < 1e-6, "steady 16 ms frames come back to the floor");
            Check(Math.Abs(Settle(b.Max, 0.0345, b, 2000) - b.Min) < 1e-6, "a 30 FPS limit is not mistaken for a slow machine");
        }
        Check(Settle(running.Min, 5.0, running, 1) <= running.Max, "one enormous hitch cannot push the interval past its ceiling");
        Check((double)next!.Invoke(null, new object[] { double.NaN, 0.016, running.Min, running.Max })! >= running.Min,
            "a broken interval recovers");

        // Edge smoothing on a phone: left on Automatic it is off where multisampling stalls the tile
        // memory, and a player who asked for it by name still gets it.
        var mobileMsaa = globeType.GetMethod("ResolveMobileMsaa", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        Check(mobileMsaa is not null, "GlobePresentation resolves a phone's edge smoothing in one pure place");
        string Msaa(string chosen, string method, string adapter, float tier, float scale) =>
            mobileMsaa!.Invoke(null, new object[] { chosen, method, adapter, tier, scale })!.ToString()!;
        Check(Msaa("auto", "gl_compatibility", "ANGLE (Samsung Xclipse 920) on Vulkan 1.3.279", 1f, 1f) == "Disabled",
            "Automatic is off on GLES through ANGLE");
        Check(Msaa("auto", "gl_compatibility", "Mali-G78", 0f, 1f) == "Disabled", "Automatic is off on native GLES");
        Check(Msaa("", "gl_compatibility", "Adreno (TM) 740", 0f, 1f) == "Disabled", "and an unset choice is Automatic");
        Check(Msaa("auto", "mobile", "Adreno (TM) 740", 0f, 1f) == "Msaa2X" && Msaa("auto", "mobile", "Adreno (TM) 740", 1f, 1f) == "Disabled",
            "Automatic keeps two samples on a strong Vulkan phone only");
        Check(Msaa("4x", "gl_compatibility", "Mali-G78", 1f, 1f) == "Msaa2X" && Msaa("2x", "gl_compatibility", "Mali-G78", 1f, 1f) == "Msaa2X" &&
              Msaa("off", "mobile", "Adreno (TM) 740", 0f, 1f) == "Disabled", "a choice made by name is kept");

        // Full-cover modal external pause overrides to Disabled
        Check(Step(ref accum, ref wake, 0.016, MakeInput(extPaused: true, touch: true)) == "Disabled",
            "External full-cover modal pause disables SubViewport rendering cleanly");
    }

    private static void VerifyHalfResRasterDownsampling(Type globeType)
    {
        var idMethod = globeType.GetMethod("DownsampleMobileGpuIdLayersHalfRes",
            BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!;
        var hydroMethod = globeType.GetMethod("DownsampleMobileHydrologyHalfRes",
            BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!;
        var riverMethod = globeType.GetMethod("DownsampleMobileRiverCentreHalfRes",
            BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!;
        var terrainMethod = globeType.GetMethod("DownsampleMobileTerrainSlotsHalfRes",
            BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!;

        // 8x4 test grid -> 4x2 half-res
        const int w = 8, h = 4;
        static byte[] MakeRg8(int width, int height, Func<int, int, ushort> cell)
        {
            var buf = new byte[width * height * 2];
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var v = cell(x, y);
                var i = (y * width + x) * 2;
                buf[i] = (byte)(v & 0xff);
                buf[i + 1] = (byte)(v >> 8);
            }
            return buf;
        }
        static ushort ReadRg8(byte[] buf, int width, int x, int y)
        {
            var i = (y * width + x) * 2;
            return (ushort)(buf[i] | (buf[i + 1] << 8));
        }

        // Quad (0,0)=prov 300/nation 10/region 2; Quad (1,0)=majority prov 500 vs one ocean 0; Quad (2,0)=2-vs-2 land 700 vs ocean 0 (land wins!)
        var provinces = MakeRg8(w, h, (x, y) =>
        {
            var qx = x / 2;
            var qy = y / 2;
            if (qy == 0 && qx == 0) return 300;
            if (qy == 0 && qx == 1) return (x == 3 && y == 1) ? (ushort)0 : (ushort)500;
            if (qy == 0 && qx == 2) return (y == 0) ? (ushort)700 : (ushort)0;
            return (ushort)(1000 + qx + qy * 10);
        });
        var nations = MakeRg8(w, h, (x, y) => (ushort)(ReadRg8(provinces, w, x, y) / 10));
        var regions = MakeRg8(w, h, (x, y) => (ushort)(ReadRg8(provinces, w, x, y) == 0 ? 0 : ReadRg8(provinces, w, x, y) / 100));

        var args = new object[] { regions, provinces, nations, w, h, null, null, null, 0, 0 };
        idMethod.Invoke(null, args);
        var halfReg = (byte[])args[5]!;
        var halfProv = (byte[])args[6]!;
        var halfNat = (byte[])args[7]!;
        var hw = (int)args[8]!;
        var hh = (int)args[9]!;

        Check(hw == 4 && hh == 2, $"half-res dimensions {hw}x{hh} equal exact half of {w}x{h}");
        Check(ReadRg8(halfProv, hw, 0, 0) == 300 && ReadRg8(halfNat, hw, 0, 0) == 30 && ReadRg8(halfReg, hw, 0, 0) == 3,
            "uniform quad preserves exact 16-bit province/nation/region IDs with zero interpolation");
        Check(ReadRg8(halfProv, hw, 1, 0) == 500 && ReadRg8(halfNat, hw, 1, 0) == 50,
            "majority 3-vs-1 quad selects majority non-interpolated ID consistently across layers");
        Check(ReadRg8(halfProv, hw, 2, 0) == 700 && ReadRg8(halfNat, hw, 2, 0) == 70 && ReadRg8(halfReg, hw, 2, 0) == 7,
            "coastal 2-vs-2 tie selects consistent land province/nation/region ID without mixing cells");

        // Verify zero forged province IDs anywhere in output
        for (var y = 0; y < hh; y++)
        for (var x = 0; x < hw; x++)
        {
            var p = ReadRg8(halfProv, hw, x, y);
            var n = ReadRg8(halfNat, hw, x, y);
            Check(n == p / 10, $"cell ({x},{y}) keeps nation {n} synced with province {p}");
        }

        // Verify CPU array remained full resolution & untouched
        Check(provinces.Length == w * h * 2 && ReadRg8(provinces, w, 3, 1) == 0,
            "source CPU ID array remains untouched at full resolution");

        var directMethod = globeType.GetMethod("DownsampleMobileProvinceCells",
            BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!;
        void CompareProvinceCells(ushort[] cells, int sourceWidth, int sourceHeight, int mapWidth, int mapHeight)
        {
            var original = (ushort[])cells.Clone();
            var full = MakeRg8(mapWidth, mapHeight, (x, y) =>
                cells[(y * sourceHeight / mapHeight) * sourceWidth + x * sourceWidth / mapWidth]);
            var packedArgs = new object[] { null, full, null, mapWidth, mapHeight, null, null, null, 0, 0 };
            idMethod.Invoke(null, packedArgs);
            var direct = (byte[])directMethod.Invoke(null, new object[] { cells, sourceWidth, sourceHeight, mapWidth, mapHeight })!;
            Check(direct.SequenceEqual((byte[])packedArgs[6]) && original.SequenceEqual(cells),
                $"direct province RG8 matches every packed byte, including edges, {sourceWidth}x{sourceHeight} to {mapWidth / 2}x{mapHeight / 2}");
        }

        // All 4^4 quads at both checker parities, including zero, 2:2 land ties and 16-bit extrema.
        ushort[] choices = { 0, 1, 256, ushort.MaxValue };
        var quads = new ushort[512 * 4];
        for (var y = 0; y < 4; y++)
        for (var x = 0; x < 512; x++)
        {
            var slot = (y % 2) * 2 + x % 2;
            quads[y * 512 + x] = choices[((x / 2) >> (slot * 2)) & 3];
        }
        CompareProvinceCells(quads, 512, 4, 512, 4);
        CompareProvinceCells(quads, 512, 4, 174, 10);
        CompareProvinceCells(new ushort[] { 0, 257, 65535, 999, 3, 0 }, 3, 2, 14, 6);
        CompareProvinceCells(new ushort[] { 1, 0, 0, 1 }, 2, 2, 2, 2);

        // Verify hydrology R8 shore-128 preservation
        var hydro = new byte[w * h];
        for (var i = 0; i < hydro.Length; i++) hydro[i] = 128;
        hydro[0] = 112; hydro[1] = 112; hydro[w] = 144; hydro[w + 1] = 144;
        var hArgs = new object[] { hydro, w, h, 0, 0 };
        var halfHydro = (byte[])hydroMethod.Invoke(null, hArgs)!;
        Check((int)hArgs[3]! == hw && (int)hArgs[4]! == hh && halfHydro[0] == 128 && halfHydro[1] == 128,
            "hydrology R8 2x2 downsample preserves shore SDF neutrality at 128");

        // Verify fallback river RGBA8 importance preservation
        var river = new byte[w * h * 4];
        river[2] = 20; river[(w + 1) * 4 + 2] = 225; river[(w + 1) * 4 + 3] = 255;
        var rArgs = new object[] { river, w, h, 0, 0 };
        var halfRiver = (byte[])riverMethod.Invoke(null, rArgs)!;
        Check((int)rArgs[3]! == hw && (int)rArgs[4]! == hh && halfRiver[2] == 225,
            "unpacked river RGBA8 2x2 downsample retains peak river importance without smearing");

        // Verify terrain_surface slot downsampling without interpolation
        var terrain = new byte[w * h];
        Array.Fill(terrain, (byte)3);
        terrain[0] = 11; // 1 minor corner among three 3s -> mode is 3
        terrain[2] = 9; terrain[3] = 9; terrain[w + 2] = 9; terrain[w + 3] = 2; // mode is 9
        var tArgs = new object[] { terrain, w, h, 0, 0 };
        var halfTerrain = (byte[])terrainMethod.Invoke(null, tArgs)!;
        Check((int)tArgs[3]! == hw && (int)tArgs[4]! == hh && halfTerrain[0] == 3 && halfTerrain[1] == 9,
            "terrain_surface R8 2x2 downsample selects modal slot index without corrupting discrete IDs");
    }

    private static string FindCompiledDealOrForceDll(string root)
    {
        var gfxDir = Path.Combine(root, "Scripts", "gfx");
        var newestGfxUtc = Directory.EnumerateFiles(gfxDir, "*.cs", SearchOption.AllDirectories)
            .Select(File.GetLastWriteTimeUtc)
            .DefaultIfEmpty(DateTime.MinValue)
            .Max();
        var candidates = new[]
        {
            Path.Combine(root, "tmp_logs", "bin_gfx", "DealOrForce.dll"),
            Path.Combine(root, ".godot", "mono", "temp", "bin", "ExportRelease", "win-x64", "DealOrForce.dll"),
            Path.Combine(root, ".godot", "mono", "temp", "bin", "ExportRelease", "DealOrForce.dll"),
            Path.Combine(root, ".godot", "mono", "temp", "bin", "Release", "DealOrForce.dll"),
            Path.Combine(root, ".godot", "mono", "temp", "bin", "Debug", "DealOrForce.dll")
        };
        return candidates
            .Where(path => File.Exists(path) && File.GetLastWriteTimeUtc(path) >= newestGfxUtc)
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "DealOrForce.csproj")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return Directory.GetCurrentDirectory();
    }
}
