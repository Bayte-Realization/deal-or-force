using static DealOrForce.TerritoryLabelLayout;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Godot;
using SourceEarthData = DealOrForce.Simulation.WorldMapSource;

namespace DealOrForce;

public sealed partial class GlobePresentation
{
    private static MapBuildResult BuildPoliticalMap(
        Dictionary<int, uint> colors,
        Simulation.MapPlateShades shades,
        bool buildFrontier,
        bool reducedMap,
        bool lowMemoryMobile,
        bool compactRivers,
        string cacheDirectory,
        string shippedCachePath,
        string shippedHydrologyCachePath,
        string shippedPoliticalRasterCachePath,
        Action<string, int> reportProgress,
        bool halfResGpuMaps = false)
    {
        var totalWatch = System.Diagnostics.Stopwatch.StartNew();
        var stageWatch = new System.Diagnostics.Stopwatch();
        double cacheIoMs = 0, topoMs = 0, hydroMs = 0, anchorMs = 0, pixelMs = 0, plateMs = 0;

        ushort[] control = null;
        var states = SourceEarthData.PeekStatesIfLoaded();
        var sourceWidth = SourceEarthData.Width;
        var sourceHeight = SourceEarthData.Height;
        ulong regionFingerprint;
        if (states is { Length: > 0 })
        {
            regionFingerprint = Simulation.MapRasterCatalog.RegionFingerprint(states);
        }
        else if (!Simulation.TerritorialTopology.TryPeekBootCacheRegionFingerprint(
                     sourceWidth, sourceHeight, out regionFingerprint))
        {
            states = SourceEarthData.States;
            regionFingerprint = Simulation.MapRasterCatalog.RegionFingerprint(states);
        }

        Simulation.ProvinceTopology provinces;
        string provinceSource;
        string hydrologySource;
        Dictionary<int, TerritoryLabelAnchor> labelAnchors;
        Dictionary<int, TerritoryLabelAnchor> regionAnchors;
        IReadOnlyList<RiverLabelAnchor> riverAnchors;
        byte[] hydrologyPixels = null;
        byte[] riverCentrePixels = null;
        var halfLakeFromCache = false;
        Simulation.CachedRiverAtlas? stagedRiverAtlas = null;
        var tryRiverBands = lowMemoryMobile && halfResGpuMaps && compactRivers &&
            !Simulation.ModOverlayPolicy.IsActive && Simulation.MapCatalog.ActiveEntry is { IsBuiltIn: true, IsMod: false };
        bool cacheHit;
        var hydroCacheHit = false;
        var rasterCacheHit = false;

        bool TryReadWaterLayers()
        {
            if (!Simulation.MapBootCache.TryReadHydrology(
                    cacheDirectory, regionFingerprint, MapWidth, MapHeight,
                    out var water, out _, shippedHydrologyCachePath,
                    lowMemoryMobile && halfResGpuMaps && compactRivers ? HydrologySurfaceData.MobileCache : null))
                return false;
            hydroCacheHit = true;
            halfLakeFromCache = water.HalfResolutionLake;
            stagedRiverAtlas = water.RiverAtlas;
            hydrologyPixels = water.LakeSdfR8;
            riverCentrePixels = water.RiverCentreRgba8.Length > 0 ? water.RiverCentreRgba8 : null;
            if (!string.IsNullOrWhiteSpace(water.HydrologySource)) hydrologySource = water.HydrologySource;
            return true;
        }

        Simulation.HydrologyBootCacheData BuiltWaterLayers() => new()
        {
            LakeSdfR8 = hydrologyPixels ?? Array.Empty<byte>(),
            RiverCentreRgba8 = riverCentrePixels ?? Array.Empty<byte>(),
            HydrologySource = hydrologySource ?? "",
            FillRiverRow = stagedRiverAtlas is { } atlas
                ? HydrologySurfaceData.RiverRowWriter(atlas, MapWidth, MapHeight) : null
        };

        reportProgress?.Invoke("Checking map boot cache", 42);
        stageWatch.Restart();
        if (Simulation.MapBootCache.TryRead(
                cacheDirectory, regionFingerprint, sourceWidth, sourceHeight,
                out var cached, out var cacheReason, shippedCachePath, attachCrossings: true,
                halfTerrain: lowMemoryMobile && halfResGpuMaps && !reducedMap))
        {
            cacheHit = true;
            Simulation.MapRasterCatalog.ReleasePrefetch();
            cacheIoMs += stageWatch.Elapsed.TotalMilliseconds;
            provinces = cached.Provinces;
            provinceSource = cached.ProvinceSource;
            hydrologySource = cached.HydrologySource;
            labelAnchors = FromCachedAnchors(cached.CountryAnchors);
            regionAnchors = FromCachedAnchors(cached.RegionAnchors);
            riverAnchors = FromCachedRiverAnchors(cached.RiverAnchors);

            if (!reducedMap && provinces.PendingHalfTerrainSlots.Length == 0 &&
                provinces.TerrainSurfaceSlots.Length != sourceWidth * sourceHeight)
            {
                stageWatch.Restart();
                provinces.AttachTerrain();
                topoMs += stageWatch.Elapsed.TotalMilliseconds;
            }

            if (!reducedMap)
            {
                reportProgress?.Invoke("Loading cached river and lake layers", 47);
                stageWatch.Restart();
                if (TryReadWaterLayers())
                {
                    cacheIoMs += stageWatch.Elapsed.TotalMilliseconds;
                }
                else
                {
                    reportProgress?.Invoke("Building river and lake layers", 47);
                    var hydrology = Simulation.HydrologyCatalog.BuildRaster(sourceWidth, sourceHeight);
                    hydrologySource = hydrology.Source;
                    stagedRiverAtlas = BuildHydrologySurfaceLayers(hydrology, lowMemoryMobile, tryRiverBands,
                        out hydrologyPixels, out riverCentrePixels);
                    hydroMs += stageWatch.Elapsed.TotalMilliseconds;

                    stageWatch.Restart();
                    Simulation.MapBootCache.TryWriteHydrology(
                        cacheDirectory, regionFingerprint, MapWidth, MapHeight,
                        BuiltWaterLayers(), out _);
                    cacheIoMs += stageWatch.Elapsed.TotalMilliseconds;
                }
            }
        }
        else
        {
            cacheHit = false;
            cacheIoMs += stageWatch.Elapsed.TotalMilliseconds;
            states ??= SourceEarthData.States;
            control = SourceEarthData.Control;

            if (lowMemoryMobile)
            {
                reportProgress?.Invoke("Loading province topology", 44);
                stageWatch.Restart();
                if (!Simulation.MapRasterCatalog.TryBuildProvinceTopology(
                        states, control, sourceWidth, sourceHeight, out provinces, out provinceSource))
                    throw new InvalidDataException(
                        $"game/map_data/provinces.png + definition.csv could not be loaded ({provinceSource}). " +
                        "The base game never generates replacement province IDs at runtime; rebuild the data map with " +
                        "Tools/MapDataCompiler or install a mod that supplies a complete raster pair.");
                topoMs += stageWatch.Elapsed.TotalMilliseconds;

                reportProgress?.Invoke("Building river and lake layers", 47);
                stageWatch.Restart();
                var hydrology = Simulation.HydrologyCatalog.BuildRaster(sourceWidth, sourceHeight);
                hydrologySource = hydrology.Source;
                provinces.AttachHydrology(hydrology);
                if (!reducedMap && !TryReadWaterLayers())
                    stagedRiverAtlas = BuildHydrologySurfaceLayers(hydrology, lowMemoryMobile, tryRiverBands,
                        out hydrologyPixels, out riverCentrePixels);
                hydroMs += stageWatch.Elapsed.TotalMilliseconds;

                reportProgress?.Invoke("Computing territory labels", 49);
                stageWatch.Restart();
                labelAnchors = BuildTerritoryLabelAnchors(control, sourceWidth, sourceHeight);
                regionAnchors = BuildRegionAnchorsDownsampled(states, sourceWidth, sourceHeight);
                riverAnchors = RiverLabelLayout.BuildAnchors(Simulation.HydrologyCatalog.RiverFeatures);
                anchorMs += stageWatch.Elapsed.TotalMilliseconds;
            }
            else
            {
                reportProgress?.Invoke("Loading province topology", 44);
                stageWatch.Restart();
                var hydrologyWork = Task.Run(() => Simulation.HydrologyCatalog.BuildRaster(sourceWidth, sourceHeight));
                var anchorWork = Task.Run(() => BuildTerritoryLabelAnchors(control, sourceWidth, sourceHeight));
                var regionAnchorWork = Task.Run(() => BuildRegionAnchorsDownsampled(states, sourceWidth, sourceHeight));
                var riverAnchorWork = Task.Run(() => RiverLabelLayout.BuildAnchors(Simulation.HydrologyCatalog.RiverFeatures));
                if (!Simulation.MapRasterCatalog.TryBuildProvinceTopology(
                        states, control, sourceWidth, sourceHeight, out provinces, out provinceSource))
                    throw new InvalidDataException(
                        $"game/map_data/provinces.png + definition.csv could not be loaded ({provinceSource}). " +
                        "The base game never generates replacement province IDs at runtime; rebuild the data map with " +
                        "Tools/MapDataCompiler or install a mod that supplies a complete raster pair.");
                topoMs += stageWatch.Elapsed.TotalMilliseconds;

                reportProgress?.Invoke("Building river and lake layers", 47);
                stageWatch.Restart();
                var hydrology = hydrologyWork.GetAwaiter().GetResult();
                hydrologySource = hydrology.Source;
                provinces.AttachHydrology(hydrology);
                Task<byte[]> centreWork = null;
                Task<byte[]> surfaceWork = null;
                if (!reducedMap)
                {
                    centreWork = Task.Run(() => HydrologySurfaceData.BuildCentreline(MapWidth, MapHeight,
                        PictureWaters.Rivers(hydrology), lowMemoryMobile ? 6 : 9));
                    surfaceWork = Task.Run(() => PictureWaters.LakeSdf(hydrology));
                }

                var anchorWatch = System.Diagnostics.Stopwatch.StartNew();
                labelAnchors = anchorWork.GetAwaiter().GetResult();
                regionAnchors = regionAnchorWork.GetAwaiter().GetResult();
                riverAnchors = riverAnchorWork.GetAwaiter().GetResult();
                anchorMs += anchorWatch.Elapsed.TotalMilliseconds;

                if (surfaceWork is not null) hydrologyPixels = surfaceWork.GetAwaiter().GetResult();
                if (centreWork is not null) riverCentrePixels = centreWork.GetAwaiter().GetResult();
                hydroMs += stageWatch.Elapsed.TotalMilliseconds;
            }

            stageWatch.Restart();
            var cacheBundle = new Simulation.MapBootCacheData
            {
                Provinces = provinces,
                ProvinceSource = provinceSource,
                HydrologySource = hydrologySource,
                CountryAnchors = ToCachedAnchors(labelAnchors),
                RegionAnchors = ToCachedAnchors(regionAnchors),
                RiverAnchors = ToCachedRiverAnchors(riverAnchors),
                HasTerrainSurfaceSlots = !reducedMap && provinces.TerrainSurfaceSlots.Length == sourceWidth * sourceHeight
            };
            Simulation.MapBootCache.TryWrite(
                cacheDirectory, regionFingerprint, cacheBundle, out _, includeTerrainSurfaceSlots: !reducedMap);
            if (!reducedMap && !hydroCacheHit && hydrologyPixels is not null)
            {
                Simulation.MapBootCache.TryWriteHydrology(
                    cacheDirectory, regionFingerprint, MapWidth, MapHeight,
                    BuiltWaterLayers(), out _);
            }
            cacheIoMs += stageWatch.Elapsed.TotalMilliseconds;
        }

        var seaTopology = provinces;
        _ = Task.Run(() => { try { Simulation.SeaLanes.CoastalProvinces(seaTopology); } catch { } });
        _ = Task.Run(() => { try { _ = Simulation.CityCatalog.All.Count; } catch { } });

        var politicalWidth = MapWidth / PoliticalScale;
        var politicalHeight = MapHeight / PoliticalScale;
        ushort[] plateProvinces = null;
        ushort[] plateHolders = null;
        byte[] plateGeography = null;
        byte[] plateClass = null;
        byte[] provinceIds = null;
        // The extra frontier pass needs the full control grid. Only the
        // packed phone renderer can start with the three plate inputs alone.
        var allowMobilePlate = lowMemoryMobile && halfResGpuMaps && !buildFrontier && !reducedMap;
        var mobilePlateHit = false;
        var mobilePlateWritten = false;

        if (cacheHit)
        {
            reportProgress?.Invoke("Checking packed raster cache", 50);
            stageWatch.Restart();
            Simulation.PoliticalRasterBootCacheData cachedRasters = null;
            mobilePlateHit = allowMobilePlate && Simulation.MapBootCache.TryReadMobilePlate(
                cacheDirectory, regionFingerprint, provinces, MapWidth, MapHeight, PoliticalScale,
                out cachedRasters, out _);
            if (mobilePlateHit || Simulation.MapBootCache.TryReadPoliticalRasters(
                    cacheDirectory, regionFingerprint, MapWidth, MapHeight, PoliticalScale,
                    out cachedRasters, out _, shippedPoliticalRasterCachePath, retainDerivedIds: false))
            {
                rasterCacheHit = true;
                plateProvinces = cachedRasters.PlateProvinces;
                plateHolders = cachedRasters.PlateHolders;
                plateGeography = cachedRasters.PlateGeography;
                plateClass = cachedRasters.PlateClass;
                provinceIds = cachedRasters.ProvinceIds;
            }
            cacheIoMs += stageWatch.Elapsed.TotalMilliseconds;
        }

        ushort[] frontierAuthored = null;
        if (rasterCacheHit)
        {
            if (buildFrontier && !lowMemoryMobile)
                frontierAuthored = sourceWidth == MapWidth && sourceHeight == MapHeight
                    ? BuildFrontierHoldersFromProvinceIds(provinceIds, provinces.ProvinceToNation)
                    : SourceEarthData.Control;
        }
        else
        {
            states ??= SourceEarthData.States;
            control ??= SourceEarthData.Control;
            frontierAuthored = control;
        }

        Task<Image> frontierWork = (!lowMemoryMobile && buildFrontier && frontierAuthored is not null)
            ? Task.Run(() => FrontierImage(frontierAuthored, provinces, provinces.ProvinceToNation, provinces.ProvinceToNation))
            : null;

        // Both cold and warm phone plates use the same direct 2x2 ID projection.
        var directProvinceIds = (!rasterCacheHit || mobilePlateHit) && lowMemoryMobile && halfResGpuMaps;
        if (!rasterCacheHit)
        {
            plateProvinces = new ushort[politicalWidth * politicalHeight];
            plateHolders = new ushort[politicalWidth * politicalHeight];
            plateGeography = new byte[politicalWidth * politicalHeight];
            plateClass = new byte[politicalWidth * politicalHeight];
            provinceIds = directProvinceIds ? null : new byte[MapWidth * MapHeight * 2];
            var regionIds = lowMemoryMobile ? null : new byte[MapWidth * MapHeight * 2];
            var nationIds = lowMemoryMobile ? null : new byte[MapWidth * MapHeight * 2];

            reportProgress?.Invoke("Packing political map rasters", 51);
            stageWatch.Restart();
            var cellToProvince = provinces.CellToProvince;
            var provinceToNation = provinces.ProvinceToNation;
            var provinceToState = provinces.ProvinceToState;
            var parallelOpts = new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Clamp(System.Environment.ProcessorCount / 2, 1, 4)
            };
            if (sourceWidth == MapWidth && sourceHeight == MapHeight)
            {
                Parallel.For(0, politicalHeight, parallelOpts, band =>
                {
                    var yStart = band * PoliticalScale;
                    var yEnd = Math.Min(yStart + PoliticalScale, MapHeight);
                    var plateRow = band * politicalWidth;
                    for (var y = yStart; y < yEnd; y++)
                    {
                        var row = y * MapWidth;
                        var southRow = (y + 1 < MapHeight ? y + 1 : MapHeight - 1) * MapWidth;
                        var northRow = (y > 0 ? y - 1 : 0) * MapWidth;
                        var idWrite = row * 2;
                        for (var x = 0; x < MapWidth; x++, idWrite += 2)
                        {
                            var index = row + x;
                            var provinceId = cellToProvince[index];
                            var controlId = provinceId > 0 ? provinceToNation[provinceId] : control[index];
                            var regionId = provinceId > 0 ? provinceToState[provinceId] : states[index];
                            if (nationIds is not null)
                            {
                                nationIds[idWrite] = (byte)(controlId & 0xFF);
                                nationIds[idWrite + 1] = (byte)((controlId >> 8) & 0xFF);
                            }
                            if (regionIds is not null)
                            {
                                regionIds[idWrite] = (byte)(regionId & 0xFF);
                                regionIds[idWrite + 1] = (byte)((regionId >> 8) & 0xFF);
                            }
                            if (provinceIds is not null && provinceId > 0)
                            {
                                provinceIds[idWrite] = (byte)(provinceId & 0xFF);
                                provinceIds[idWrite + 1] = (byte)((provinceId >> 8) & 0xFF);
                            }
                            if (controlId == 0) continue;

                            var east = row + (x + 1 == MapWidth ? 0 : x + 1);
                            var west = row + (x == 0 ? MapWidth - 1 : x - 1);
                            var south = southRow + x;
                            var north = northRow + x;
                            var shore = control[east] == 0 || control[west] == 0 || control[south] == 0 || control[north] == 0;
                            var frontier = control[east] != controlId || control[west] != controlId ||
                                control[south] != controlId || control[north] != controlId;
                            var regionLine = states[east] != regionId || states[west] != regionId ||
                                states[south] != regionId || states[north] != regionId;
                            var cell = plateRow + (x / PoliticalScale);
                            if (shore) plateGeography[cell] |= Simulation.PoliticalPlate.Coast;
                            if (regionLine) plateGeography[cell] |= Simulation.PoliticalPlate.RegionLine;
                            var cellClass = (byte)(frontier ? 3 : regionLine ? 2 : 1);
                            if (cellClass <= plateClass[cell]) continue;
                            plateClass[cell] = cellClass;
                            plateProvinces[cell] = provinceId;
                            plateHolders[cell] = controlId;
                        }
                    }
                });
            }
            else
            {
                Parallel.For(0, politicalHeight, parallelOpts, band =>
                {
                    var yStart = band * PoliticalScale;
                    var yEnd = Math.Min(yStart + PoliticalScale, MapHeight);
                    var plateRow = band * politicalWidth;
                    for (var y = yStart; y < yEnd; y++)
                    {
                        var sourceY = y * sourceHeight / MapHeight;
                        var row = sourceY * sourceWidth;
                        var southRow = Math.Min(sourceY + 1, sourceHeight - 1) * sourceWidth;
                        var idWrite = y * MapWidth * 2;
                        for (var x = 0; x < MapWidth; x++, idWrite += 2)
                        {
                            var sourceX = x * sourceWidth / MapWidth;
                            var index = row + sourceX;
                            var provinceId = cellToProvince[index];
                            var controlId = provinceId > 0 ? provinceToNation[provinceId] : control[index];
                            var regionId = provinceId > 0 ? provinceToState[provinceId] : states[index];
                            if (nationIds is not null)
                            {
                                nationIds[idWrite] = (byte)(controlId & 0xFF);
                                nationIds[idWrite + 1] = (byte)((controlId >> 8) & 0xFF);
                            }
                            if (regionIds is not null)
                            {
                                regionIds[idWrite] = (byte)(regionId & 0xFF);
                                regionIds[idWrite + 1] = (byte)((regionId >> 8) & 0xFF);
                            }
                            if (provinceIds is not null && provinceId > 0)
                            {
                                provinceIds[idWrite] = (byte)(provinceId & 0xFF);
                                provinceIds[idWrite + 1] = (byte)((provinceId >> 8) & 0xFF);
                            }
                            if (controlId == 0) continue;

                            var east = row + (sourceX + 1 == sourceWidth ? 0 : sourceX + 1);
                            var west = row + (sourceX == 0 ? sourceWidth - 1 : sourceX - 1);
                            var south = southRow + sourceX;
                            var north = (sourceY == 0 ? row : row - sourceWidth) + sourceX;
                            var shore = control[east] == 0 || control[west] == 0 || control[south] == 0 || control[north] == 0;
                            var frontier = control[east] != controlId || control[west] != controlId ||
                                control[south] != controlId || control[north] != controlId;
                            var regionLine = states[east] != regionId || states[west] != regionId ||
                                states[south] != regionId || states[north] != regionId;
                            var cell = plateRow + (x / PoliticalScale);
                            if (shore) plateGeography[cell] |= Simulation.PoliticalPlate.Coast;
                            if (regionLine) plateGeography[cell] |= Simulation.PoliticalPlate.RegionLine;
                            var cellClass = (byte)(frontier ? 3 : regionLine ? 2 : 1);
                            if (cellClass <= plateClass[cell]) continue;
                            plateClass[cell] = cellClass;
                            plateProvinces[cell] = provinceId;
                            plateHolders[cell] = controlId;
                        }
                    }
                });
            }
            pixelMs = stageWatch.Elapsed.TotalMilliseconds;

            if (allowMobilePlate)
            {
                stageWatch.Restart();
                mobilePlateWritten = Simulation.MapBootCache.TryWriteMobilePlate(
                    cacheDirectory, regionFingerprint, provinces, MapWidth, MapHeight, PoliticalScale,
                    new Simulation.PoliticalRasterBootCacheData
                    {
                        PlateProvinces = plateProvinces,
                        PlateHolders = plateHolders,
                        PlateGeography = plateGeography
                    },
                    out _);
                cacheIoMs += stageWatch.Elapsed.TotalMilliseconds;
            }
            else if (regionIds is not null && nationIds is not null)
            {
                stageWatch.Restart();
                Simulation.MapBootCache.TryWritePoliticalRasters(
                    cacheDirectory, regionFingerprint, MapWidth, MapHeight, PoliticalScale,
                    new Simulation.PoliticalRasterBootCacheData
                    {
                        PlateProvinces = plateProvinces,
                        PlateHolders = plateHolders,
                        PlateGeography = plateGeography,
                        PlateClass = plateClass,
                        RegionIds = regionIds,
                        ProvinceIds = provinceIds,
                        NationIds = nationIds
                    },
                    out _);
                cacheIoMs += stageWatch.Elapsed.TotalMilliseconds;
            }
        }

        reportProgress?.Invoke("Painting strategic map plate", 53);
        stageWatch.Restart();
        var plateSource = new Simulation.PoliticalPlateSource
        {
            Width = politicalWidth,
            Height = politicalHeight,
            Provinces = plateProvinces,
            Holders = plateHolders,
            Geography = plateGeography
        };
        var plateOwners = (ushort[])provinces.ProvinceToNation.Clone();
        var political = Simulation.PoliticalPlate.Paint(plateSource, plateOwners, plateOwners, colors, shades);
        Image frontierImage = frontierWork is not null
            ? FrontierImageOrNull(frontierWork)
            : (lowMemoryMobile && buildFrontier && frontierAuthored is not null
                ? FrontierImageOrNull(Task.Run(() => FrontierImage(frontierAuthored, provinces, provinces.ProvinceToNation, provinces.ProvinceToNation)))
                : null);
        plateMs = stageWatch.Elapsed.TotalMilliseconds;

        if (provinces.ProvinceCount > ushort.MaxValue)
            throw new InvalidOperationException($"Province count {provinces.ProvinceCount} exceeds the 16-bit map contract.");

        var riverAtlas = stagedRiverAtlas ??
            (compactRivers ? HydrologySurfaceData.PackRiverCentreline(riverCentrePixels, MapWidth, MapHeight) : null);
        var riverPixelsOut = riverAtlas?.Pixels ?? riverCentrePixels;
        var riverWidthOut = riverAtlas?.Width ?? MapWidth;
        var riverHeightOut = riverAtlas?.Height ?? MapHeight;
        var riverHeaderRows = riverAtlas?.HeaderRows ?? 0;

        var gpuMapWidth = MapWidth;
        var gpuMapHeight = MapHeight;
        var gpuHydrologyWidth = MapWidth;
        var gpuHydrologyHeight = MapHeight;
        if (halfResGpuMaps)
        {
            if (directProvinceIds)
            {
                gpuMapWidth = MapWidth / 2;
                gpuMapHeight = MapHeight / 2;
                provinceIds = DownsampleMobileProvinceCells(
                    provinces.CellToProvince, sourceWidth, sourceHeight, MapWidth, MapHeight);
            }
            else
            {
                DownsampleMobileGpuIdLayersHalfRes(
                    null, provinceIds, null, MapWidth, MapHeight,
                    out _, out provinceIds, out _,
                    out gpuMapWidth, out gpuMapHeight);
            }
            if (halfLakeFromCache)
            {
                gpuHydrologyWidth = MapWidth / 2;
                gpuHydrologyHeight = MapHeight / 2;
            }
            else if (!reducedMap && hydrologyPixels is not null)
            {
                hydrologyPixels = DownsampleMobileHydrologyHalfRes(
                    hydrologyPixels, MapWidth, MapHeight,
                    out gpuHydrologyWidth, out gpuHydrologyHeight);
            }
            if (!reducedMap && riverAtlas is null && riverPixelsOut is not null &&
                riverWidthOut == MapWidth && riverHeightOut == MapHeight)
            {
                riverPixelsOut = DownsampleMobileRiverCentreHalfRes(
                    riverPixelsOut, riverWidthOut, riverHeightOut,
                    out riverWidthOut, out riverHeightOut);
            }
        }

        var idBlockW = 0;
        var idBlockH = 0;
        byte[] idBlockLayer = null;
        if (!reducedMap && (halfResGpuMaps || RenderingServer.GetCurrentRenderingMethod() != "gl_compatibility"))
        {
            idBlockLayer = MapIdBlocks.ReducedLayerFromProvinces(
                provinceIds, provinces.ProvinceToState, provinces.ProvinceToNation,
                gpuMapWidth, gpuMapHeight, halfResGpuMaps ? 2 : 4, out idBlockW, out idBlockH);
        }

        GD.Print($"[dof-boot] map_worker total_ms={totalWatch.Elapsed.TotalMilliseconds:F0} cache_hit={cacheHit} hydro_cache={hydroCacheHit} raster_cache={rasterCacheHit} " +
                 $"cache_io_ms={cacheIoMs:F0} topology_ms={topoMs:F0} hydrology_ms={hydroMs:F0} anchors_ms={anchorMs:F0} " +
                 $"pixel_loop_ms={pixelMs:F0} plate_ms={plateMs:F0} reduced={reducedMap} mobile={lowMemoryMobile} half_res_gpu={halfResGpuMaps} gpu_map={gpuMapWidth}x{gpuMapHeight} id_blocks={idBlockW}x{idBlockH} " +
                 $"mobile_plate_hit={mobilePlateHit} mobile_plate_written={mobilePlateWritten} streamed_terrain={provinces.PendingHalfTerrainSlots.Length > 0} ({cacheReason})");
        GD.Print($"[dof-boot] river_texture_bytes={riverPixelsOut?.Length ?? 0} compact={riverAtlas.HasValue} streamed={halfLakeFromCache} bands={!hydroCacheHit && stagedRiverAtlas.HasValue}");

        return new MapBuildResult
        {
            PoliticalPixels = political,
            PlateSource = plateSource,
            PlateOwners = plateOwners,
            FrontierAuthored = frontierAuthored,
            Frontier = frontierImage,
            ProvinceIds = provinceIds,
            GpuMapWidth = gpuMapWidth,
            GpuMapHeight = gpuMapHeight,
            IdBlocks = idBlockLayer is not null,
            IdBlockLayer = idBlockLayer,
            IdBlockWidth = idBlockW,
            IdBlockHeight = idBlockH,
            HydrologyPixels = hydrologyPixels,
            GpuHydrologyWidth = gpuHydrologyWidth,
            GpuHydrologyHeight = gpuHydrologyHeight,
            RiverCentrePixels = riverPixelsOut,
            RiverTextureWidth = riverWidthOut,
            RiverTextureHeight = riverHeightOut,
            RiverAtlasHeaderRows = riverHeaderRows,
            Provinces = provinces,
            LabelAnchors = labelAnchors,
            RegionAnchors = regionAnchors,
            RiverAnchors = riverAnchors,
            ProvinceRasterLoaded = true,
            ProvinceSource = provinceSource,
            HydrologySource = hydrologySource
        };
    }

    // Match the full RG8 raster's nearest-cell projection before choosing each 2x2 winner.
    // Resized maps only need a column index, never a second copy of the province grid.
    internal static byte[] DownsampleMobileProvinceCells(
        ushort[] cells, int sourceWidth, int sourceHeight, int mapWidth, int mapHeight)
    {
        if (sourceWidth < 1 || sourceHeight < 1 || cells is null || cells.Length != (long)sourceWidth * sourceHeight ||
            mapWidth < 2 || mapHeight < 2)
            throw new ArgumentException("Invalid province grid or map dimensions.");

        var width = mapWidth / 2;
        var height = mapHeight / 2;
        var result = new byte[checked(width * height * 2)];
        int[] columns = null;
        if (sourceWidth != mapWidth)
        {
            columns = new int[mapWidth];
            for (var x = 0; x < mapWidth; x++)
                columns[x] = (int)((long)x * sourceWidth / mapWidth);
        }

        Parallel.For(0, height, hy =>
        {
            var row0 = (int)((long)(hy * 2) * sourceHeight / mapHeight) * sourceWidth;
            var row1 = (int)((long)(hy * 2 + 1) * sourceHeight / mapHeight) * sourceWidth;
            var dst = hy * width * 2;
            for (var hx = 0; hx < width; hx++)
            {
                var x0 = columns is null ? hx * 2 : columns[hx * 2];
                var x1 = columns is null ? x0 + 1 : columns[hx * 2 + 1];
                var a = cells[row0 + x0];
                var b = cells[row0 + x1];
                var c = cells[row1 + x0];
                var d = cells[row1 + x1];
                var winner = a == b && a == c && a == d
                    ? a
                    : cells[PickWinningQuadOffset(a, b, c, d,
                        row0 + x0, row0 + x1, row1 + x0, row1 + x1, (hx ^ hy) & 1)];
                result[dst++] = (byte)(winner & 0xff);
                result[dst++] = (byte)(winner >> 8);
            }
        });
        return result;
    }
}
