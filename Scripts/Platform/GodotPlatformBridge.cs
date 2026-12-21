using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime;
using Godot;

namespace DealOrForce.Platform;

/// <summary>
/// Thin Godot runtime adapter that samples <see cref="OS"/>, <see cref="DisplayServer"/>,
/// and <see cref="RenderingServer"/> once to build and cache <see cref="PlatformProfile.Current"/>,
/// plus Android-safe guards for desktop-only OS calls.
/// </summary>
public static class GodotPlatformBridge
{
    private static bool _initialized;

    // The Android export has a persistent autoload which receives the same
    // notification as each scene. Standalone and desktop exports may lack it.
    internal static bool HasAndroidLifecycleOverlay(Node scene) =>
        scene.IsInsideTree() && scene.GetTree().Root.HasNode("AndroidCampaignOverlay");

    private static readonly object LifecycleLock = new();
    private static readonly List<Action> PauseAutosaveHandlers = new();
    private static readonly List<Action<bool>> MemoryTrimHandlers = new();

    /// <summary>
    /// Registers an atomic pause-autosave callback invoked when the app is paused/backgrounded
    /// (e.g. incoming call or Android home-switcher) so campaign progress is preserved safely.
    /// </summary>
    public static void RegisterPauseAutosaveHandler(Action handler)
    {
        if (handler is null) return;
        lock (LifecycleLock)
        {
            if (!PauseAutosaveHandlers.Contains(handler))
                PauseAutosaveHandlers.Add(handler);
        }
    }

    /// <summary>Removes a previously registered pause-autosave callback.</summary>
    public static void UnregisterPauseAutosaveHandler(Action handler)
    {
        if (handler is null) return;
        lock (LifecycleLock)
            PauseAutosaveHandlers.Remove(handler);
    }

    /// <summary>
    /// Registers a transient texture/Image/buffer cache trim callback (<c>isLowMemory == true</c> on OS low-memory warning).
    /// Cache eviction is best effort. Android vitals measures retained bitmaps independently.
    /// </summary>
    public static void RegisterMemoryTrimHandler(Action<bool> handler)
    {
        if (handler is null) return;
        lock (LifecycleLock)
        {
            if (!MemoryTrimHandlers.Contains(handler))
                MemoryTrimHandlers.Add(handler);
        }
    }

    /// <summary>Removes a previously registered transient memory trim callback.</summary>
    public static void UnregisterMemoryTrimHandler(Action<bool> handler)
    {
        if (handler is null) return;
        lock (LifecycleLock)
            MemoryTrimHandlers.Remove(handler);
    }

    /// <summary>
    /// Invoked on <see cref="Node.NotificationApplicationPaused"/> / background transitions:
    /// runs registered pause-autosave handlers first, then trims decoded map grids and transient
    /// image caches and requests a non-blocking Gen-2 collection.
    /// </summary>
    public static void NotifyApplicationPaused()
    {
        Action[] handlers;
        lock (LifecycleLock)
            handlers = PauseAutosaveHandlers.ToArray();

        for (var i = 0; i < handlers.Length; i++)
        {
            try
            {
                handlers[i]();
            }
            catch (Exception ex)
            {
                GD.PushWarning($"[platform] Pause autosave handler failed: {ex.Message}");
            }
        }

        TrimBackgroundMemory(compactLoh: true, clearDecodedGrids: true, lowMemory: false);
    }

    /// <summary>
    /// Invoked on <see cref="Node.NotificationOsMemoryWarning"/> / low-memory trim callbacks:
    /// clears decoded source grids, flushes transient texture caches and requests non-blocking Gen-2 GC.
    /// </summary>
    public static void NotifyLowMemory()
    {
        TrimBackgroundMemory(compactLoh: true, clearDecodedGrids: true, lowMemory: true);
    }

    /// <summary>
    /// Releases reloadable world grids and transient buffers. A collection request cannot
    /// guarantee a drop in resident memory, which also includes native allocations.
    /// </summary>
    public static void TrimBackgroundMemory(bool compactLoh = true, bool clearDecodedGrids = true, bool lowMemory = false)
    {
        if (clearDecodedGrids)
        {
            try
            {
                DealOrForce.Simulation.WorldMapSource.ReleaseDecodedGrids();
            }
            catch (Exception ex)
            {
                GD.PushWarning($"[platform] ReleaseDecodedGrids failed during memory trim: {ex.Message}");
            }
        }

        Action<bool>[] trimHandlers;
        lock (LifecycleLock)
            trimHandlers = MemoryTrimHandlers.ToArray();

        for (var i = 0; i < trimHandlers.Length; i++)
        {
            try
            {
                trimHandlers[i](lowMemory);
            }
            catch (Exception ex)
            {
                GD.PushWarning($"[platform] Memory trim handler failed: {ex.Message}");
            }
        }

        try
        {
            // The embedded CoreCLR can report Linux on an Android phone.
            if (compactLoh && PlatformProfile.Current?.IsAndroid != true &&
                !OperatingSystem.IsAndroid() && !OperatingSystem.IsIOS())
            {
                try
                {
                    GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
                }
                catch (PlatformNotSupportedException)
                {
                }
            }
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: false);
        }
        catch (Exception ex)
        {
            GD.PushWarning($"[platform] Non-blocking Gen2 GC failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Applies first-launch <c>world_compact</c> + <c>fast_mobile</c> defaults on Android devices with &lt;= 6 GB RAM
    /// without overriding any explicit saved player choice. Intended to run after <c>PlayerSettings.UseDirectory</c>.
    /// </summary>
    public static bool ApplyCompactFastFirstLaunchPresetIfUnset()
    {
        var profile = EnsureInitialized();
        var hasMapPack = DealOrForce.Simulation.PlayerSettings.Has("map_pack");
        var hasTempo = DealOrForce.Simulation.PlayerSettings.Has("sim_tempo_preset");
        if (!PlatformProfile.TryResolveFirstLaunchCompactFastPreset(
                profile, hasMapPack, hasTempo,
                out var mapPackId, out var tempoPreset,
                out var hoursPerTick, out var economyTickDays, out var aiCalmCadence))
        {
            return false;
        }

        var changed = false;
        if (mapPackId is not null)
        {
            if (!DealOrForce.Simulation.MapCatalog.IsAvailable(mapPackId))
                DealOrForce.Simulation.MapCatalog.RefreshCatalog();
            if (DealOrForce.Simulation.MapCatalog.IsAvailable(mapPackId))
            {
                DealOrForce.Simulation.PlayerSettings.Set("map_pack", mapPackId);
                changed = true;
            }
        }
        if (tempoPreset is not null)
        {
            DealOrForce.Simulation.PlayerSettings.Set("sim_tempo_preset", tempoPreset);
            if (!DealOrForce.Simulation.PlayerSettings.Has("hours_per_tick"))
                DealOrForce.Simulation.PlayerSettings.Set("hours_per_tick", hoursPerTick);
            if (!DealOrForce.Simulation.PlayerSettings.Has("economy_tick_days"))
                DealOrForce.Simulation.PlayerSettings.Set("economy_tick_days", economyTickDays);
            if (!DealOrForce.Simulation.PlayerSettings.Has("ai_calm_cadence"))
                DealOrForce.Simulation.PlayerSettings.Set("ai_calm_cadence", aiCalmCadence);
            changed = true;
        }
        return changed;
    }

    /// <summary>Ensure <see cref="PlatformProfile.Current"/> reflects the running device.</summary>
    public static PlatformProfile EnsureInitialized(float logicalViewportHeight = 1080f)
    {
        if (_initialized) return PlatformProfile.Current;
        return Refresh(logicalViewportHeight);
    }

    /// <summary>Re-query display/safe-area metrics (call on startup and on window resize / rotation).</summary>
    public static PlatformProfile Refresh(float logicalViewportHeight = 1080f)
    {
        var osName = OS.GetName();
        var hasMobile = OS.HasFeature("mobile") || OS.HasFeature("android") || OS.HasFeature("ios");
        var hasTouch = DisplayServer.IsTouchscreenAvailable();

        var screenSize = DisplayServer.ScreenGetSize();
        if (screenSize.X <= 0 || screenSize.Y <= 0)
            screenSize = DisplayServer.WindowGetSize();

        var dpi = DisplayServer.ScreenGetDpi();
        var safeRect = DisplayServer.GetDisplaySafeArea();
        var safeInsets = SafeAreaInsets.FromRects(
            screenSize.X,
            screenSize.Y,
            safeRect.Position.X,
            safeRect.Position.Y,
            safeRect.Size.X,
            safeRect.Size.Y);

        var adapter = RenderingServer.GetVideoAdapterName();
        var method = RenderingServer.GetCurrentRenderingMethod();
        var lowEndGpu = hasMobile && PlatformProfile.IsLowEndMobileAdapter(adapter, method);
        var memoryMb = TryQueryPhysicalMemoryMb();

        var snapshot = new PlatformSnapshot(
            OsName: osName,
            HasMobileFeature: hasMobile,
            HasTouchscreen: hasTouch,
            ScreenWidthPx: Math.Max(1, screenSize.X),
            ScreenHeightPx: Math.Max(1, screenSize.Y),
            ScreenDpi: dpi > 0 ? dpi : (hasMobile ? 320f : 96f),
            SafeAreaRawPx: safeInsets,
            SystemMemoryMb: memoryMb,
            IsLowEndGpu: lowEndGpu,
            ViewportHeightLogical: logicalViewportHeight > 0f ? logicalViewportHeight : 1080f);
        if (EmulatedPhone) snapshot = EmulatePhone(snapshot);

        var profile = PlatformProfile.Evaluate(snapshot);
        PlatformProfile.SetCurrent(profile);
        DealOrForce.Simulation.SettingsCatalog.TouchDevice = profile.IsTouchPrimary;
        DealOrForce.Simulation.Loc.TextAdapter = profile.IsTouchPrimary
            ? static (key, text) => MobileTextAdapter.Adapt(
                text,
                isTouchPrimary: true,
                localizationKey: key,
                overrideLookup: static overrideKey => DealOrForce.Simulation.Loc.RawText(overrideKey))
            : null;
        _initialized = true;
        return profile;
    }

    /// <summary>
    /// DOF_EMULATE_PHONE=1: a PC run laid out as the S22 lays the game out - a touch-first profile,
    /// a 2340x1080 screen of 425 dpi and the Android project's 1280x720 canvas (deal-or-force-android
    /// stretches from 1280x720, the PC project from 1920x1080, so the same window has 720 canvas
    /// pixels of height on the phone and 1080 on a monitor). For probes that measure the phone's
    /// layout on a PC (the screens tour's fit pass); start the game at --resolution 2340x1080 with it.
    /// Paths, storage and the renderer still read the real OS.
    /// </summary>
    public static bool EmulatedPhone => EmulatedCanvas.X > 0;

    /// <summary>
    /// The canvas the emulated phone has at interface size 1: "1" is the S22's 1560x720 (its 2340x1080
    /// over the Android project's 1280x720, stretched to fill), "1280x720" a 16:9 phone. The canvas
    /// is kept whole inside whatever window the PC gives the game (Windows will not open one wider
    /// than the monitor), with bars at the sides.
    /// </summary>
    public static Vector2I EmulatedCanvas { get; } = ParseCanvas(System.Environment.GetEnvironmentVariable("DOF_EMULATE_PHONE"));

    private static Vector2I ParseCanvas(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return Vector2I.Zero;
        if (value.Trim() == "1") return new Vector2I(1560, 720);
        var parts = value.Split('x', 'X');
        return parts.Length == 2 && int.TryParse(parts[0], out var w) && int.TryParse(parts[1], out var h) && w > 0 && h > 0
            ? new Vector2I(w, h) : Vector2I.Zero;
    }

    /// <summary>The S22's memory as the OS reports it, in megabytes.</summary>
    public const int EmulatedMemoryMb = PhoneEmulation.MemoryMb;

    private static bool _rendererWarned;

    private static PlatformSnapshot EmulatePhone(PlatformSnapshot snapshot)
    {
        if (Engine.GetMainLoop() is SceneTree { Root: { } root } && root.ContentScaleSize != EmulatedCanvas)
        {
            root.ContentScaleAspect = Window.ContentScaleAspectEnum.Keep;
            root.ContentScaleSize = EmulatedCanvas;
        }
        // The map's phone branch (GlobePresentation.PhoneMap: baked phone ground, packed map, half-resolution
        // textures) needs the phone's renderer. The renderer cannot be changed from inside a running game.
        if (!_rendererWarned && RenderingServer.GetCurrentRenderingMethod() != "gl_compatibility")
        {
            _rendererWarned = true;
            GD.PushWarning("DOF_EMULATE_PHONE: the renderer is " + RenderingServer.GetCurrentRenderingMethod() +
                ", the phone's is gl_compatibility. The map takes the PC branch (no baked phone ground); start with --rendering-method gl_compatibility.");
        }
        return PhoneEmulation.Apply(snapshot, EmulatedCanvas.Y);
    }

    /// <summary>
    /// Android-safe wrapper around <see cref="OS.ShellOpen"/> for local folders.
    /// Returns <c>false</c> cleanly on mobile platforms where desktop file managers are unsupported.
    /// </summary>
    public static bool TryOpenLocalFolderSafely(string directoryPath)
    {
        var profile = EnsureInitialized();
        if (!profile.IsDesktopFileDialogSupported || string.IsNullOrWhiteSpace(directoryPath))
            return false;

        try
        {
            return OS.ShellOpen(directoryPath) == Error.Ok;
        }
        catch (Exception ex)
        {
            GD.PushWarning($"[platform] ShellOpen failed for '{directoryPath}': {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Guaranteed writable data root: on Android/iOS always uses <c>user://</c> inside the
    /// app sandbox (safe under Android 11+ Scoped Storage); on Desktop uses <see cref="GamePaths.Root"/>.
    /// </summary>
    public static string ResolveWritableDataRoot()
    {
        var profile = EnsureInitialized();
        if (profile.IsMobile)
            return ProjectSettings.GlobalizePath("user://");
        return GamePaths.Root;
    }

    /// <summary>One-line startup diagnostic summary suitable for logs and bug reports.</summary>
    public static string DescribeRuntimeSummary()
    {
        var p = EnsureInitialized();
        return string.Create(CultureInfo.InvariantCulture,
            $"[platform] form={p.FormFactor} android={p.IsAndroid} touch={p.IsTouchPrimary} " +
            $"diag={p.ScreenDiagonalInches:0.0}in ui_scale={p.UiScaleFactor:0.00} " +
            $"min_target={p.MinimumTouchTargetPx:0.0}px tier={p.GraphicsQualityTier} " +
            $"safe=({p.SafeArea.Left:0},{p.SafeArea.Top:0},{p.SafeArea.Right:0},{p.SafeArea.Bottom:0}) " +
            $"steam={p.IsSteamSupported} file_dialog={p.IsDesktopFileDialogSupported}");
    }

    private static int TryQueryPhysicalMemoryMb()
    {
        try
        {
            var info = OS.GetMemoryInfo();
            if (info is not null && info.ContainsKey("physical"))
            {
                var bytes = (long)info["physical"];
                if (bytes > 0) return (int)Math.Clamp(bytes / (1024L * 1024L), 0L, int.MaxValue);
            }
        }
        catch
        {
            // Older or restricted sandboxes may omit physical RAM reporting.
        }

        // Godot Android's FileAccess procfs reader sees size == 0 on /proc/meminfo and returns -1.
        if (OperatingSystem.IsAndroid() || OperatingSystem.IsLinux())
        {
            try
            {
                if (System.IO.File.Exists("/proc/meminfo"))
                {
                    foreach (var line in System.IO.File.ReadLines("/proc/meminfo"))
                    {
                        if (!line.StartsWith("MemTotal:", StringComparison.Ordinal)) continue;
                        var kb = ParseMemInfoKb(line);
                        if (kb > 0) return (int)Math.Clamp(kb / 1024L, 0L, int.MaxValue);
                        break;
                    }
                }
            }
            catch
            {
                // Procfs may be inaccessible in restricted sandboxes.
            }
        }
        return 0;
    }

    private static long ParseMemInfoKb(string line)
    {
        long value = 0;
        var inDigits = false;
        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (ch is >= '0' and <= '9')
            {
                inDigits = true;
                value = value * 10 + (ch - '0');
            }
            else if (inDigits)
            {
                break;
            }
        }
        return inDigits ? value : 0;
    }
}
