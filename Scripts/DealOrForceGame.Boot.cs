// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Diagnostics;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private readonly record struct BootSave(SaveMetadata File, bool Previous);

    private async Task EnterFromFrontMenu()
    {
        var request = MainMenuScene.Wanted;
        var heading = request == MenuIntent.Scenarios ? "Scenarios & workshop" : "Preparing the world";
        bool restored = false;
        var loaded = await RunLoadingOperation(heading, async () =>
        {
            restored = await PrepareFirstWorld(request);
        }, canReturn: true);

        // Publish the campaign only once the final covered frame succeeded.
        // Backgrounding the app before this point must not produce a suspend save.
        if (!loaded || !IsInstanceValid(this) || !IsInsideTree()) return;
        _startupComplete = true;
        TextureWarmup.StartDeferred(this);
        if (!restored)
        {
            OpenWhateverWasAskedFor();
            return;
        }
        MainMenuScene.Wanted = MenuIntent.None;
        MainMenuScene.WantedSlot = "";
        _campaignInProgress = true;
    }

    private async Task<bool> PrepareFirstWorld(MenuIntent request)
    {
        var bootClock = Stopwatch.StartNew();
        var catalogsMs = await PrepareCatalogues();
        var stage = Stopwatch.StartNew();
        if (request is MenuIntent.LoadLatest or MenuIntent.LoadSlot or MenuIntent.LoadPrevious)
            await LoadingPhase("loading.save_header", fast: true);
        var saved = SelectBootSave(request);
        await LoadingPhase("Preparing the interface", fast: true);
        BuildInterface(preserveMap: saved.HasValue);
        _globe.LoadingInputBlocked = true;
        _globe.SetViewportRenderingPaused(true);
        _globe.PreloadMapAsync();
        var uiMs = stage.Elapsed.TotalMilliseconds;

        var direct = saved.HasValue;
        await LoadingPhase(direct ? "Reading and checking the save" : "Creating countries and regions", fast: true);
        stage.Restart();
        SaveLoadResult restored = default;
        if (saved is { } selected)
            restored = await BindSavedCampaign(selected.File.Slot, selected.File.ProvinceCount, atBoot: true, selected.Previous);
        else await StartCampaignAsync();
        EnsureLoadingAlive();
        var campaignMs = stage.Elapsed.TotalMilliseconds;

        stage.Restart();
        await PrepareOpeningMap();
        var mapWaitMs = stage.Elapsed.TotalMilliseconds;
        if (saved is { } archive) CompleteBootRestore(archive.File, restored);
        else ApplyAllSettings();
        if (request == MenuIntent.NewCampaign) await PreparePicker();
        if (_isMobileRuntime && Campaign.StageSliceMilliseconds > 1.25)
            Campaign.StageSliceMilliseconds = 1.25;
        GD.Print($"[dof-kernels] available={Simulation.Kernels.NativeKernelsLoader.IsAvailable} abi={Simulation.Kernels.NativeKernelsLoader.AbiVersion} simd={Simulation.Kernels.NativeKernelsLoader.SimdLevel} caps=0x{Simulation.Kernels.NativeKernelsLoader.Capabilities:X} path={Simulation.Kernels.NativeKernelsLoader.LoadedPath}");
        GD.Print($"[dof-boot] total_ms={bootClock.Elapsed.TotalMilliseconds:F0} catalogs_ms={catalogsMs:F0} " +
                 $"ui_ms={uiMs:F0} campaign_ms={campaignMs:F0} map_wait_ms={mapWaitMs:F0}");
        GD.Print($"[dof-boot] direct={direct} request={request} map={_campaign.MapId}");
        return direct;
    }

    private async Task<double> PrepareCatalogues()
    {
        GamePaths.Prepare();
        StartDiagnostics();
        Simulation.SimProfiler.Enabled = string.Equals(System.Environment.GetEnvironmentVariable("DOF_PROFILE_SCOPES"), "1", StringComparison.Ordinal);
        Simulation.PlayerSettings.UseDirectory(GamePaths.Settings);
        Simulation.Shell.ShellSettingsMigration.ApplyOnce();
        Simulation.MobileFirstBootDefaults.ApplyOnce(IsMobilePlatform);
        // Phones with <= 6 GB: compact map and mobile tempo on first launch, never over a saved choice.
        Platform.GodotPlatformBridge.ApplyCompactFastFirstLaunchPresetIfUnset();
        await LoadingPhase("Loading interface and content catalogs");
        // Resolve/migrate old saves only after the first loading frame is visible.
        GD.Print($"[dof] saves: {SaveRoot}");
        InitializeModding();
        var catalogClock = Stopwatch.StartNew();
        await Task.WhenAll(
            Task.Run(() => Simulation.SpriteCatalog.Load(force: false, notify: false)),
            Task.Run(() => Simulation.SoundCatalog.Load(force: false, notify: false)),
            Task.Run(() => Simulation.MusicCatalog.Load(force: false, notify: false)),
            Task.Run(() => { if (Simulation.MediaLibraryCatalog.Revision == 0) Simulation.MediaLibraryCatalog.Load(); }),
            Task.Run(() => Simulation.FontCatalog.Load(force: false, notify: false)),
            Task.Run(WarmRuleCatalogues));
        EnsureLoadingAlive();
        _loadingGate.Checkpoint();
        ApplyDeclaredFont();
        ApplyDesktopCustomCursors();
        _saveWarmupTask = Task.Run(WarmSaveContracts);
        return catalogClock.Elapsed.TotalMilliseconds;
    }

    private static void WarmRuleCatalogues()
    {
        foreach (var _ in Simulation.EventCatalog.All) break;
        foreach (var _ in Simulation.GovernmentFocusCatalog.All) break;
        foreach (var _ in Simulation.TradePolicyCatalog.All) break;
        foreach (var _ in Simulation.DecisionCatalog.All) break;
        foreach (var _ in Simulation.SubjectCatalog.All) break;
        foreach (var _ in Simulation.TacticalDoctrineCatalog.All) break;
    }

    private static void WarmSaveContracts()
    {
        try { SaveSystem.WarmSerializationContracts(); }
        catch (Exception e) { DiagnosticLogs.Write("errors", "SAVE_WARMUP " + e.Message); }
    }

    private BootSave? SelectBootSave(MenuIntent request)
    {
        var previous = request == MenuIntent.LoadPrevious;
        var slot = previous || request == MenuIntent.LoadSlot ? MainMenuScene.WantedSlot : null;
        var id = MobileFirstBootDefaults.ResolveBootMapId(SettingsCatalog.Chosen("map_pack"),
            request == MenuIntent.LoadLatest, slot, SaveRoot, out var selected, previous);
        if (string.IsNullOrWhiteSpace(id) || !MapCatalog.SetActiveMap(id)) return null;
        var mods = ModOverlayPolicy.IsActive || _modLoader.Packages.Count > 0;
        return MobileFirstBootDefaults.CanRestoreDirectly(selected, MapCatalog.ActiveEntry, mods)
            ? new BootSave(selected, previous) : null;
    }

    private async Task PrepareOpeningMap()
    {
        var world = _campaign;
        var waterfront = world?.ProvinceMap is null ? Task.CompletedTask
            : Task.Run(() => Waterfront.OfRegion(world, 1));
        await WaitForMapPresentation();
        await waterfront;
        EnsureLoadingAlive();
    }

    private void CompleteBootRestore(SaveMetadata selected, SaveLoadResult restored)
    {
        if (_campaign.ProvinceMap?.ProvinceCount != selected.ProvinceCount)
            throw new InvalidOperationException(Loc.Format("save.load.count",
                selected.ProvinceCount, _campaign.ProvinceMap?.ProvinceCount ?? 0));
        if (_campaign.MapId != selected.MapId || MapCatalog.ActiveMapId != selected.MapId)
            throw new InvalidOperationException(Loc.Get("save.load.map_changed"));
        FinishSavedCampaign(restored, atBoot: true);
    }

    private async Task PreparePicker()
    {
        var geometry = _globe.PrepareRegionGeometryAsync(_campaign.ProvinceMap);
        await LoadingPhase("Preparing country selection", fast: true);
        EnsureScreen("picker", BuildCountryPicker);
        await geometry;
        EnsureLoadingAlive();
    }
}
