using System;

namespace DealOrForce.Platform;

/// <summary>Device form factor classification used to tune HUD scale, touch targets, and camera defaults.</summary>
public enum PlatformFormFactor
{
    Desktop = 0,
    AndroidPhone = 1,
    AndroidTablet = 2
}

/// <summary>Coarse graphics tier bridging platform capabilities with the map quality ladder.</summary>
public enum PlatformGraphicsTier
{
    DesktopHigh = 0,
    MobileMedium = 1,
    MobileLow = 2
}

/// <summary>
/// Display safe-area insets (notch, camera cutout, rounded corners, gesture navigation bar)
/// clamped to sensible fractions so malformed OS metrics can never collapse the HUD.
/// </summary>
public readonly record struct SafeAreaInsets(float Left, float Top, float Right, float Bottom)
{
    public static SafeAreaInsets Zero => default;

    public bool HasAny => Left > 0f || Top > 0f || Right > 0f || Bottom > 0f;

    /// <summary>
    /// Derive clamped insets from full display dimensions and OS-reported safe rectangle.
    /// Any invalid, NaN, or degenerate rectangle yields <see cref="Zero"/>.
    /// </summary>
    public static SafeAreaInsets FromRects(
        float screenWidth,
        float screenHeight,
        float safeX,
        float safeY,
        float safeWidth,
        float safeHeight,
        float maxInsetFraction = 0.25f)
    {
        if (!ValidSize((screenWidth, screenHeight)) || !ValidSize((safeWidth, safeHeight))) return Zero;
        if (!float.IsFinite(safeX) || !float.IsFinite(safeY)) return Zero;

        var fraction = float.IsFinite(maxInsetFraction) ? Math.Clamp(maxInsetFraction, 0.01f, 0.45f) : 0.25f;
        var maxHorizontal = screenWidth * fraction;
        var maxVertical = screenHeight * fraction;

        var rawLeft = MathF.Max(0f, safeX);
        var rawTop = MathF.Max(0f, safeY);
        var rawRight = MathF.Max(0f, screenWidth - (safeX + safeWidth));
        var rawBottom = MathF.Max(0f, screenHeight - (safeY + safeHeight));

        var left = Math.Clamp(rawLeft, 0f, maxHorizontal);
        var top = Math.Clamp(rawTop, 0f, maxVertical);
        var right = Math.Clamp(rawRight, 0f, maxHorizontal);
        var bottom = Math.Clamp(rawBottom, 0f, maxVertical);

        // Guard combined opposite edges so usable viewport never collapses below 50%.
        if (left + right > screenWidth * 0.5f)
        {
            var scale = (screenWidth * 0.5f) / (left + right);
            left *= scale;
            right *= scale;
        }
        if (top + bottom > screenHeight * 0.5f)
        {
            var scale = (screenHeight * 0.5f) / (top + bottom);
            top *= scale;
            bottom *= scale;
        }

        return new SafeAreaInsets(left, top, right, bottom);
    }

    /// <summary>Scale insets into logical UI coordinates (never negative or non-finite).</summary>
    public SafeAreaInsets Scale(float factor)
    {
        if (!IsFinitePositive(factor)) return Zero;
        return new SafeAreaInsets(
            MathF.Max(0f, Left * factor),
            MathF.Max(0f, Top * factor),
            MathF.Max(0f, Right * factor),
            MathF.Max(0f, Bottom * factor));
    }

    /// <summary>Physical display edges mapped to the current centred logical canvas.
    /// Letterbox bars already cover part of an inset. Round the remainder away from the cutout.</summary>
    public SafeAreaInsets OnCanvas(float displayW, float displayH, float canvasW, float canvasH)
    {
        if (!ValidSize((displayW, displayH)) || !ValidSize((canvasW, canvasH))) return Zero;
        var scale = MathF.Min(displayW / canvasW, displayH / canvasH);
        if (!IsFinitePositive(scale)) return Zero;
        var barX = MathF.Max(0, (displayW - canvasW * scale) * .5f);
        var barY = MathF.Max(0, (displayH - canvasH * scale) * .5f);
        return new(LogicalInset((Left, barX), scale), LogicalInset((Top, barY), scale),
            LogicalInset((Right, barX), scale), LogicalInset((Bottom, barY), scale));
    }

    private static bool ValidSize((float Width, float Height) size) =>
        IsFinitePositive(size.Width) && IsFinitePositive(size.Height);

    private static float LogicalInset((float Pixels, float Bar) edge, float scale) =>
        edge.Pixels > edge.Bar && float.IsFinite(edge.Pixels)
            ? MathF.Ceiling((edge.Pixels - edge.Bar) / scale) : 0f;

    /// <summary>Compute the unobstructed HUD rectangle inside a viewport of the given size.</summary>
    public (float X, float Y, float Width, float Height) ApplyToViewport(float viewportWidth, float viewportHeight)
    {
        if (!ValidSize((viewportWidth, viewportHeight)))
            return (0f, 0f, 0f, 0f);

        var left = Math.Clamp(float.IsFinite(Left) ? Left : 0f, 0f, viewportWidth * 0.45f);
        var top = Math.Clamp(float.IsFinite(Top) ? Top : 0f, 0f, viewportHeight * 0.45f);
        var right = Math.Clamp(float.IsFinite(Right) ? Right : 0f, 0f, viewportWidth * 0.45f);
        var bottom = Math.Clamp(float.IsFinite(Bottom) ? Bottom : 0f, 0f, viewportHeight * 0.45f);

        // Guarantee at least 50% of viewport width and height remain usable for HUD chrome.
        if (left + right > viewportWidth * 0.5f)
        {
            var scale = (viewportWidth * 0.5f) / (left + right);
            left *= scale;
            right *= scale;
        }
        if (top + bottom > viewportHeight * 0.5f)
        {
            var scale = (viewportHeight * 0.5f) / (top + bottom);
            top *= scale;
            bottom *= scale;
        }

        var usableW = MathF.Max(0f, viewportWidth - left - right);
        var usableH = MathF.Max(0f, viewportHeight - top - bottom);
        return (left, top, usableW, usableH);
    }

    private static bool IsFinitePositive(float value) => float.IsFinite(value) && value > 0f;
}

/// <summary>
/// Pure-data runtime facts gathered once from Godot (or fabricated in headless unit tests)
/// so <see cref="PlatformProfile.Evaluate"/> stays 100% deterministic and engine-independent.
/// </summary>
public readonly record struct PlatformSnapshot(
    string OsName,
    bool HasMobileFeature,
    bool HasTouchscreen,
    int ScreenWidthPx,
    int ScreenHeightPx,
    float ScreenDpi,
    SafeAreaInsets SafeAreaRawPx,
    int SystemMemoryMb = 0,
    bool IsLowEndGpu = false,
    float ViewportHeightLogical = 1080f);

/// <summary>The S22 as DOF_EMULATE_PHONE lays a PC out: pure, so the tests can run what the bridge runs.</summary>
public static class PhoneEmulation
{
    /// <summary>The S22's memory as the OS reports it, in megabytes.</summary>
    public const int MemoryMb = 8192;

    public static PlatformSnapshot Apply(PlatformSnapshot snapshot, float canvasHeight) => snapshot with
    {
        // The S22 reports 8 GB, which is what makes it take the compact texture budget; a PC reports its own.
        SystemMemoryMb = snapshot.SystemMemoryMb > 0 ? System.Math.Min(snapshot.SystemMemoryMb, MemoryMb) : MemoryMb,
        IsLowEndGpu = false,
        HasMobileFeature = true,
        HasTouchscreen = true,
        ScreenWidthPx = 2340,
        ScreenHeightPx = 1080,
        ScreenDpi = 425f,
        SafeAreaRawPx = SafeAreaInsets.FromRects(2340, 1080, 0, 0, 2340, 1080),
        ViewportHeightLogical = canvasHeight
    };
}

/// <summary>
/// Central platform capability and mobile ergonomics profile for Deal or Force.
/// Pure C# core with zero Godot dependencies; populated on startup by <c>GodotPlatformBridge</c>.
/// </summary>
public sealed class PlatformProfile
{
    public const float TabletDiagonalThresholdInches = 7.0f;
    public const float BaselineDpi = 160f;
    public const float PhoneMinTouchTargetDp = 48f;
    public const float TabletMinTouchTargetDp = 44f;
    public const float DesktopMinTargetPx = 32f;
    public const int CompactFastMobileMemoryThresholdMb = 6144;

    public static PlatformProfile DesktopDefault { get; } = Evaluate(new PlatformSnapshot(
        OsName: "Windows",
        HasMobileFeature: false,
        HasTouchscreen: false,
        ScreenWidthPx: 1920,
        ScreenHeightPx: 1080,
        ScreenDpi: 96f,
        SafeAreaRawPx: SafeAreaInsets.Zero,
        SystemMemoryMb: 16384,
        IsLowEndGpu: false,
        ViewportHeightLogical: 1080f));

    private static volatile PlatformProfile _current = DesktopDefault;

    /// <summary>Active runtime profile; defaults cleanly to <see cref="DesktopDefault"/> in headless runs and can never be null.</summary>
    public static PlatformProfile Current => _current ?? DesktopDefault;

    /// <summary>Set by <c>GodotPlatformBridge.DetectCurrent</c> or tests.</summary>
    public static void SetCurrent(PlatformProfile profile) => _current = profile ?? DesktopDefault;

    public PlatformFormFactor FormFactor { get; }
    public bool IsAndroid { get; }
    public bool IsMobile { get; }
    public bool IsTouchPrimary { get; }
    public SafeAreaInsets SafeAreaRawPx { get; }
    public SafeAreaInsets SafeArea { get; }
    public float ScreenDiagonalInches { get; }
    public float DensityScale { get; }
    public float UiScaleFactor { get; }
    public float MinimumTouchTargetDp { get; }
    public float MinimumTouchTargetPx { get; }
    public PlatformGraphicsTier GraphicsQualityTier { get; }
    public bool IsSteamSupported { get; }
    public bool IsDesktopFileDialogSupported { get; }
    public bool IsExternalWorkerModSupported { get; }
    public bool ShouldUseCompactTextureBudget { get; }
    public int RecommendedIdleFpsCap { get; }
    public int RecommendedActiveFpsCap { get; }
    public int SystemMemoryMb { get; }
    /// <summary>Compatibility for older mods. The main menu no longer makes a neutrality claim.</summary>
    public bool SensitiveEventsDisclaimerRequired => false;
    /// <summary>True on Android devices with &lt;= 6 GB physical RAM (or unreported RAM) that should default to world_compact + fast_mobile on first launch.</summary>
    public bool PreferCompactAndFastMobileOnFirstBoot => IsAndroid && SystemMemoryMb <= CompactFastMobileMemoryThresholdMb;
    // Up to 64 canvas pixels on a phone: 32 dp on the S22, where a pixel is half a dp. It was 52 (26 dp),
    // and most windows drew their cross at 38x32 regardless - 16 dp, a third of a fingertip.
    public float RecommendedCloseButtonPx => IsTouchPrimary ? Math.Clamp(MinimumTouchTargetPx * 0.92f, 42f, 64f) : 32f;

    private PlatformProfile(
        PlatformFormFactor formFactor,
        bool isAndroid,
        bool isMobile,
        bool isTouchPrimary,
        SafeAreaInsets safeAreaRawPx,
        SafeAreaInsets safeArea,
        float screenDiagonalInches,
        float densityScale,
        float uiScaleFactor,
        float minimumTouchTargetDp,
        float minimumTouchTargetPx,
        PlatformGraphicsTier graphicsQualityTier,
        bool isSteamSupported,
        bool isDesktopFileDialogSupported,
        bool isExternalWorkerModSupported,
        bool shouldUseCompactTextureBudget,
        int recommendedIdleFpsCap,
        int recommendedActiveFpsCap,
        int systemMemoryMb)
    {
        FormFactor = formFactor;
        IsAndroid = isAndroid;
        IsMobile = isMobile;
        IsTouchPrimary = isTouchPrimary;
        SafeAreaRawPx = safeAreaRawPx;
        SafeArea = safeArea;
        ScreenDiagonalInches = screenDiagonalInches;
        DensityScale = densityScale;
        UiScaleFactor = uiScaleFactor;
        MinimumTouchTargetDp = minimumTouchTargetDp;
        MinimumTouchTargetPx = minimumTouchTargetPx;
        GraphicsQualityTier = graphicsQualityTier;
        IsSteamSupported = isSteamSupported;
        IsDesktopFileDialogSupported = isDesktopFileDialogSupported;
        IsExternalWorkerModSupported = isExternalWorkerModSupported;
        ShouldUseCompactTextureBudget = shouldUseCompactTextureBudget;
        RecommendedIdleFpsCap = recommendedIdleFpsCap;
        RecommendedActiveFpsCap = recommendedActiveFpsCap;
        SystemMemoryMb = Math.Max(0, systemMemoryMb);
    }

    public static PlatformProfile Evaluate(PlatformSnapshot snapshot)
    {
        var os = snapshot.OsName ?? string.Empty;
        var isAndroid = os.Equals("Android", StringComparison.OrdinalIgnoreCase);
        var isIos = os.Equals("iOS", StringComparison.OrdinalIgnoreCase);
        var isMobile = isAndroid || isIos || snapshot.HasMobileFeature;

        var widthPx = Math.Max(1, snapshot.ScreenWidthPx);
        var heightPx = Math.Max(1, snapshot.ScreenHeightPx);
        var safeDpi = float.IsFinite(snapshot.ScreenDpi) && snapshot.ScreenDpi >= 72f
            ? Math.Clamp(snapshot.ScreenDpi, 72f, 800f)
            : (isMobile ? 320f : 96f);

        var diagonal = ComputeDiagonalInches(widthPx, heightPx, safeDpi);
        var densityScale = Math.Clamp(safeDpi / BaselineDpi, 0.75f, 4.5f);

        PlatformFormFactor formFactor;
        if (!isMobile)
        {
            formFactor = PlatformFormFactor.Desktop;
        }
        else
        {
            formFactor = diagonal >= TabletDiagonalThresholdInches
                ? PlatformFormFactor.AndroidTablet
                : PlatformFormFactor.AndroidPhone;
        }

        var isTouchPrimary = isMobile || (snapshot.HasTouchscreen && formFactor != PlatformFormFactor.Desktop);

        // Convert raw pixel safe-area insets into logical canvas units using viewport height ratio.
        var logicalH = float.IsFinite(snapshot.ViewportHeightLogical) && snapshot.ViewportHeightLogical > 0f
            ? snapshot.ViewportHeightLogical
            : 1080f;
        var shortPx = Math.Min(widthPx, heightPx);
        var pxToLogical = shortPx > 0 ? logicalH / shortPx : 1f;
        var clampedRawSafe = SafeAreaInsets.FromRects(
            widthPx, heightPx,
            snapshot.SafeAreaRawPx.Left,
            snapshot.SafeAreaRawPx.Top,
            MathF.Max(1f, widthPx - snapshot.SafeAreaRawPx.Left - snapshot.SafeAreaRawPx.Right),
            MathF.Max(1f, heightPx - snapshot.SafeAreaRawPx.Top - snapshot.SafeAreaRawPx.Bottom));
        var safeAreaLogical = clampedRawSafe.Scale(pxToLogical);

        float uiScale;
        float minTargetDp;
        float minTargetPx;
        if (formFactor == PlatformFormFactor.Desktop)
        {
            uiScale = 1.0f;
            minTargetDp = DesktopMinTargetPx;
            minTargetPx = DesktopMinTargetPx;
        }
        else if (formFactor == PlatformFormFactor.AndroidPhone)
        {
            // Phones have small physical screens; boost readable chrome and enforce >= 48dp hit targets.
            var sizeBoost = diagonal < 6.0f ? 1.35f : (diagonal < 6.6f ? 1.25f : 1.18f);
            uiScale = Math.Clamp(sizeBoost, 1.15f, 1.45f);
            minTargetDp = PhoneMinTouchTargetDp;
            var physicalTargetPx = minTargetDp * densityScale;
            minTargetPx = Math.Clamp(physicalTargetPx * pxToLogical, 48f, 96f);
        }
        else
        {
            // Tablets have ample canvas area; subtle touch-friendly scale and >= 44dp hit targets.
            uiScale = diagonal < 9.5f ? 1.15f : 1.08f;
            minTargetDp = TabletMinTouchTargetDp;
            var physicalTargetPx = minTargetDp * densityScale;
            minTargetPx = Math.Clamp(physicalTargetPx * pxToLogical, 44f, 84f);
        }

        PlatformGraphicsTier graphicsTier;
        if (!isMobile)
        {
            graphicsTier = PlatformGraphicsTier.DesktopHigh;
        }
        else
        {
            var lowRam = snapshot.SystemMemoryMb > 0 && snapshot.SystemMemoryMb <= 4096;
            graphicsTier = (snapshot.IsLowEndGpu || lowRam)
                ? PlatformGraphicsTier.MobileLow
                : PlatformGraphicsTier.MobileMedium;
        }

        var isDesktop = formFactor == PlatformFormFactor.Desktop;
        var compactTextures = graphicsTier == PlatformGraphicsTier.MobileLow ||
                              (formFactor == PlatformFormFactor.AndroidPhone && snapshot.SystemMemoryMb > 0 && snapshot.SystemMemoryMb <= 8500);

        return new PlatformProfile(
            formFactor: formFactor,
            isAndroid: isAndroid,
            isMobile: isMobile,
            isTouchPrimary: isTouchPrimary,
            safeAreaRawPx: clampedRawSafe,
            safeArea: safeAreaLogical,
            screenDiagonalInches: diagonal,
            densityScale: densityScale,
            uiScaleFactor: uiScale,
            minimumTouchTargetDp: minTargetDp,
            minimumTouchTargetPx: minTargetPx,
            graphicsQualityTier: graphicsTier,
            isSteamSupported: isDesktop,
            isDesktopFileDialogSupported: isDesktop,
            isExternalWorkerModSupported: isDesktop,
            shouldUseCompactTextureBudget: compactTextures,
            recommendedIdleFpsCap: isMobile ? 30 : 60,
            recommendedActiveFpsCap: isMobile ? 60 : 0,
            systemMemoryMb: snapshot.SystemMemoryMb);
    }

    /// <summary>
    /// Returns true on first launch on Android devices with &lt;= 6 GB physical RAM when the player has not
    /// already persisted an explicit choice.
    /// </summary>
    public static bool ShouldAutoSelectCompactFastMobile(PlatformProfile profile, bool hasExplicitPlayerChoice) =>
        profile is { PreferCompactAndFastMobileOnFirstBoot: true } && !hasExplicitPlayerChoice;

    /// <summary>
    /// Resolves recommended first-launch preset keys for Android devices with &lt;= 6 GB physical RAM without
    /// ever overriding an explicit player choice stored in settings.
    /// </summary>
    public static bool TryResolveFirstLaunchCompactFastPreset(
        PlatformProfile profile,
        bool hasExplicitMapPackChoice,
        bool hasExplicitTempoChoice,
        out string mapPackId,
        out string tempoPreset,
        out string hoursPerTick,
        out string economyTickDays,
        out string aiCalmCadence)
    {
        mapPackId = null;
        tempoPreset = null;
        hoursPerTick = null;
        economyTickDays = null;
        aiCalmCadence = null;
        if (profile is not { PreferCompactAndFastMobileOnFirstBoot: true })
            return false;

        var any = false;
        if (!hasExplicitMapPackChoice)
        {
            mapPackId = "world_compact";
            any = true;
        }
        if (!hasExplicitTempoChoice)
        {
            tempoPreset = "fast_mobile";
            hoursPerTick = "12";
            economyTickDays = "14";
            aiCalmCadence = "30";
            any = true;
        }
        return any;
    }

    public static float ComputeDiagonalInches(int widthPx, int heightPx, float dpi)
    {
        if (widthPx <= 0 || heightPx <= 0 || !float.IsFinite(dpi) || dpi <= 0f) return 0f;
        var wIn = widthPx / dpi;
        var hIn = heightPx / dpi;
        return MathF.Sqrt(wIn * wIn + hIn * hIn);
    }

    /// <summary>Ensure an interactive control height/width meets the active platform's minimum touch target.</summary>
    public static float ClampTouchTarget(float requestedPx, PlatformProfile profile = null)
    {
        var active = profile ?? Current;
        var value = float.IsFinite(requestedPx) ? MathF.Max(0f, requestedPx) : 0f;
        return MathF.Max(value, active.MinimumTouchTargetPx);
    }

    private static readonly string[] LowEndMobileAdapterTokens =
    {
        "swiftshader",
        "llvmpipe",
        "powervr ge8",
        "mali-g52",
        "mali-g57",
        "mali-t8",
        "mali-400",
        "adreno (tm) 5",
        "adreno 5",
        "adreno (tm) 610",
        "adreno 610",
        "bluestacks",
        "bst",
        "emulator",
        "android sdk built",
        "virtio",
        "goldfish",
        "ranchu",
        "vbox",
        "vmware",
        "direct3d",
        "d3d11",
        "microsoft basic"
    };

    /// <summary>
    /// Heuristic detector for budget/legacy mobile GPUs and desktop/emulator software translators
    /// while letting flagship Android GPUs (e.g. Samsung Xclipse via ANGLE-on-Vulkan, Mali-G78, Adreno 7xx)
    /// run at PC-faithful <see cref="PlatformGraphicsTier.MobileMedium"/> quality on <c>gl_compatibility</c>.
    /// </summary>
    public static bool IsLowEndMobileAdapter(string adapterName, string renderingMethod)
    {
        if (string.IsNullOrWhiteSpace(adapterName)) return false;

        var name = adapterName.ToLowerInvariant();
        foreach (var token in LowEndMobileAdapterTokens)
        {
            if (name.Contains(token, StringComparison.Ordinal))
                return true;
        }

        if (name.Contains("angle", StringComparison.Ordinal))
        {
            if (ContainsAnyDesktopOrHostAngleToken(name)) return true;
            if (ContainsAnyMobileHardwareGpuToken(name)) return false;
            return true;
        }
        return false;
    }

    private static bool ContainsAnyDesktopOrHostAngleToken(string name) =>
        name.Contains("nvidia", StringComparison.Ordinal) ||
        name.Contains("amd", StringComparison.Ordinal) ||
        name.Contains("radeon", StringComparison.Ordinal) ||
        name.Contains("intel", StringComparison.Ordinal) ||
        name.Contains("mesa", StringComparison.Ordinal) ||
        name.Contains("google", StringComparison.Ordinal) ||
        name.Contains("direct3d", StringComparison.Ordinal) ||
        name.Contains("d3d", StringComparison.Ordinal) ||
        name.Contains("llvmpipe", StringComparison.Ordinal) ||
        name.Contains("swiftshader", StringComparison.Ordinal);

    private static bool ContainsAnyMobileHardwareGpuToken(string name) =>
        name.Contains("xclipse", StringComparison.Ordinal) ||
        name.Contains("adreno", StringComparison.Ordinal) ||
        name.Contains("mali", StringComparison.Ordinal) ||
        name.Contains("immortalis", StringComparison.Ordinal) ||
        name.Contains("powervr", StringComparison.Ordinal) ||
        name.Contains("maleoon", StringComparison.Ordinal) ||
        name.Contains("apple", StringComparison.Ordinal);
}
