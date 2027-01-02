// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Diagnostics;
using Godot;
using SourceEarthData = DealOrForce.Simulation.WorldMapSource;

namespace DealOrForce;

public sealed partial class GlobePresentation
{
    private void AdvanceMapUpload()
    {
        if (_mapApplied || _mapFailureReported || _mapTask is not { IsCompleted: true }) return;
        try
        {
            if (_pendingMapResult is null)
            {
                _pendingMapResult = _mapTask.GetAwaiter().GetResult();
                _mapApplyStage = 0;
            }
            ApplyPoliticalMapStage();
        }
        catch (Exception exception)
        {
            _mapFailureReported = true;
            MapLoadingError = string.IsNullOrWhiteSpace(exception.Message) ? exception.GetType().Name : exception.Message;
            ReleasePendingMap();
            GD.PushError($"[dof] map upload failed: {exception}");
        }
    }

    private void ReleasePendingMap()
    {
        if (_pendingMapResult is not { } result) return;
        result.Frontier?.Dispose();
        result.Frontier = null;
        _pendingMapResult = null;
    }

    // One upload per live frame. During loading, stop at the first stage
    // boundary after 12 ms and reserve a fresh frame for the final bind.
    private void ApplyPoliticalMapStage()
    {
        var start = Stopwatch.GetTimestamp();
        do
        {
            var stage = _mapApplyStage;
            var stamp = TraceMapEntry ? Stopwatch.GetTimestamp() : 0L;
            if (!ApplySinglePoliticalMapStage(_pendingMapResult, stage)) return;
            _mapApplyStage++;
            if (TraceMapEntry)
            {
                var work = Stopwatch.GetElapsedTime(stamp);
                GD.Print(FormattableString.Invariant($"FIRST_MAP_UPLOAD stage={stage} cpu_ms={work.TotalMilliseconds:F3}"));
            }
            if (!LoadingInputBlocked || stage >= 5) return;
        }
        while (Stopwatch.GetElapsedTime(start).TotalMilliseconds < 12);
    }

    private bool ApplySinglePoliticalMapStage(MapBuildResult result, int stage)
    {
        switch (stage)
        {
            case 0:
                _mapUploadStartTicks = Stopwatch.GetTimestamp();
                UploadPoliticalPlate(result);
                break;
            case 1:
                UploadProvinceLookupLuts(result.Provinces);
                break;
            case 2:
                if (_packedLookups is null) UploadProvinceIds(result, packed: false);
                break;
            case 3:
                if (_packedLookups is not null) UploadProvinceIds(result, packed: true);
                UploadBoundaryBlocks(result);
                break;
            case 4:
                UploadMapWater(result);
                break;
            case 5:
                ApplyTerrainPresentation(result.Provinces);
                break;
            case 6:
                return TryInstallMap(result);
            default:
                throw new InvalidOperationException($"Unknown map upload stage {stage}.");
        }
        return true;
    }

    private void UploadPoliticalPlate(MapBuildResult result)
    {
        using var plate = Image.CreateFromData(MapWidth / PoliticalScale, MapHeight / PoliticalScale,
            false, Image.Format.Rgba8, result.PoliticalPixels);
        plate.GenerateMipmaps();
        _plateTexture = ImageTexture.CreateFromImage(plate);
        _globeMaterial.SetShaderParameter("political_map", _plateTexture);
        PlateApplied(result.PlateSource, result.PlateOwners);
        result.PoliticalPixels = null;
        result.PlateSource = null;
        _frontierAuthored = FrontierFieldWanted() && Platform.PlatformProfile.Current?.IsTouchPrimary != true
            ? result.FrontierAuthored : null;
        result.FrontierAuthored = null;
        ApplyFrontier(result.Frontier);
        if (result.Frontier is not null) FrontierApplied(result.PlateOwners);
        result.Frontier?.Dispose();
        result.Frontier = null;
        result.PlateOwners = null;
        WakeGlobeRendering();
    }

    private void UploadProvinceIds(MapBuildResult result, bool packed)
    {
        if (result.ProvinceIds is null) return;
        using var image = Image.CreateFromData(result.GpuMapWidth, result.GpuMapHeight,
            false, Image.Format.Rg8, result.ProvinceIds);
        if (packed) UploadPackedIds(image);
        else UploadMapImage("province_ids", image);
        result.ProvinceIds = null;
    }

    private void UploadBoundaryBlocks(MapBuildResult result)
    {
        _globeMaterial.SetShaderParameter("id_coarse", (float)MapWidth / result.GpuMapWidth);
        if (result.IdBlockLayer is { } pixels)
        {
            using var blocks = Image.CreateFromData(result.IdBlockWidth, result.IdBlockHeight, false, Image.Format.R8, pixels);
            UploadMapImage("id_block_map", blocks);
            _globeMaterial.SetShaderParameter("id_block_ready", 1f);
            double Percent(byte value) => 100.0 * pixels.AsSpan().Count(value) / pixels.Length;
            GD.Print($"[map] boundary marks ({result.IdBlockWidth}x{result.IdBlockHeight}): {Percent(255):0.0}% one province, {Percent(128):0.0}% one country");
            result.IdBlockLayer = null;
        }
        else _globeMaterial.SetShaderParameter("id_block_ready", 0f);
        WakeGlobeRendering();
    }

    private void UploadMapWater(MapBuildResult result)
    {
        _crossoverHydrology = null;
        if (!ReducedMap)
        {
            using var image = Image.CreateFromData(result.GpuHydrologyWidth, result.GpuHydrologyHeight,
                false, Image.Format.R8, result.HydrologyPixels);
            BindWaterImage("hydrology_map", image, ref _phoneHydrology);
            if (result.RiverCentrePixels is { } pixels) UploadRiverCentres(result, pixels);
            WakeGlobeRendering();
        }
        result.HydrologyPixels = null;
        result.RiverCentrePixels = null;
    }

    private void UploadRiverCentres(MapBuildResult result, byte[] pixels)
    {
        using var lines = Image.CreateFromData(result.RiverTextureWidth, result.RiverTextureHeight,
            false, Image.Format.Rgba8, pixels);
        BindWaterImage("river_centre_map", lines, ref _phoneRiverCentres);
        _globeMaterial.SetShaderParameter("river_atlas_header_rows", result.RiverAtlasHeaderRows);
        var source = result.RiverAtlasHeaderRows > 0
            ? new Vector2(MapWidth, MapHeight) : new Vector2(result.RiverTextureWidth, result.RiverTextureHeight);
        _globeMaterial.SetShaderParameter("river_source_size", source);
    }

    private bool TryInstallMap(MapBuildResult result)
    {
        // Binding attaches the topology and deploys armies. Never enter this path
        // without exclusive access, even if the worker has been busy for a while.
        var campaign = _campaign;
        if (campaign is null || !campaign.AccessGate.TryEnterFrameWrite()) return false;
        try
        {
            _provinceTopology = result.Provinces;
            _paintedOwner = (ushort[])result.Provinces.ProvinceToNation.Clone();
            _labelOwner = (ushort[])result.Provinces.ProvinceToNation.Clone();
            TryStartGpuMapCompute(_provinceTopology, _plateShownOwners ?? _paintedOwner);
            result.Provinces.RememberAuthoredBorders();
            BindArmyTopology();
            ReconcileArmyMarkers(campaign);
            BuildCountryLabels(result.LabelAnchors);
            AdoptRegionLabelAnchors(result.RegionAnchors);
            AdoptRiverAnchors(result.RiverAnchors);
            result.LabelAnchors = result.RegionAnchors = null;
            result.RiverAnchors = null;
            BuildFrontPreview();
            RefreshProvinceControllers();
        }
        finally { campaign.AccessGate.ExitWrite(); }

        ReleasePendingMap();
        SourceEarthData.ReleaseDecodedGrids();
        Simulation.LakeRegions.ReleaseWaterCache();
        _lastSelectedRegionLive = int.MinValue;
        _lastSelectedRegionCampaign = null;
        _lastSelectedRegionMap = null;
        LogAppliedMap(result);
        _mapApplied = true;
        return true;
    }

    private void LogAppliedMap(MapBuildResult result)
    {
        if (result.ProvinceRasterLoaded) GD.Print($"[dof] province data map loaded: {result.ProvinceSource}");
        else GD.PushWarning($"[dof] province data map fallback: {result.ProvinceSource}");
        GD.Print($"[dof] hydrology data source: {result.HydrologySource}");
        var start = Stopwatch.GetTimestamp();
        CollectMapScratch();
        var gcMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        var uploadMs = _mapUploadStartTicks > 0 ? Stopwatch.GetElapsedTime(_mapUploadStartTicks).TotalMilliseconds : 0.0;
        GD.Print($"[dof-boot] gpu_upload_ms={uploadMs:F0} gc_ms={gcMs:F0}");
        GD.Print($"[dof] map applied; managed heap {GC.GetTotalMemory(false) / (1024 * 1024):N0} MB");
        GD.Print($"[dof] tactical province topology ready: {_provinceTopology.ProvinceCount:N0} land provinces, " +
                 $"{_provinceTopology.RiverCrossingCount:N0} river crossings, {_riverAnchors.Count:N0} river labels");
    }

    private static void LogMobileMapHeap()
    {
        var info = GC.GetGCMemoryInfo();
        GD.Print($"[dof-ram] committed={info.TotalCommittedBytes >> 20} heap={info.HeapSizeBytes >> 20} " +
                 $"frag={info.FragmentedBytes >> 20} compact={info.Compacted} unit=MiB");
    }

    private static void CollectMapScratch()
    {
        // The large raster and save buffers are dead here, before the first live frame.
        // Android ships both Mono and CoreCLR. Only the latter can compact the LOH.
        try
        {
            var android = OperatingSystem.IsAndroid();
            var androidMono = android && Type.GetType("Mono.RuntimeStructs") is not null;
            if (OperatingSystem.IsIOS() || androidMono)
            {
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
                return;
            }

            System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            if (android) LogMobileMapHeap();
        }
        catch (PlatformNotSupportedException) { GC.Collect(); }
    }
}
