// SPDX-License-Identifier: GPL-3.0-only
#nullable enable
using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace DealOrForce.Simulation.Kernels;

/// <summary>
/// Discovers, validates (ABI v1), and binds optional native <c>dof_kernels</c> SIMD/Rust arenas.
/// Every caller silently falls back to bit-identical pure C# when the native library is absent,
/// disabled by environment/settings, or reports an incompatible ABI version.
/// </summary>
public static partial class NativeKernelsLoader
{
    internal const string LibraryName = "dof_kernels";
    internal const uint ExpectedAbiVersion = 1;

    private static readonly object InitGate = new();
    private static int _resolverRegistered;
    private static int _initialized;
    private static IntPtr _libraryHandle;
    private static bool _available;
    private static uint _abiVersion;
    private static uint _simdLevel;
    private static uint _capabilities;
    private static string _loadedPath = string.Empty;
    private static string _diagnostic = "not initialized";

    /// <summary>Capability bitflags returned by <c>dof_kernels_capabilities()</c>.</summary>
    public const uint CapAbiV1Base = 1u << 0;
    public const uint CapDiplomacy = 1u << 1;
    public const uint CapMarket = 1u << 2;
    public const uint CapDistance = 1u << 3;
    public const uint CapAvx2 = 1u << 4;
    public const uint CapRenderPrep = 1u << 6;
    public const uint CapEconomyDemo = 1u << 7;
    public const uint CapIncrementalRaster = 1u << 8;
    public const uint CapWartimeGraph = 1u << 9;
    public const uint CapEconCombat = 1u << 10;
    public const uint CapWideMigration = 1u << 11;
    public const uint CapProductionStage = 1u << 12;
    public const uint CapScenarioTerritories = 1u << 13;
    public const uint CapCultureCounts = 1u << 14;
    public const uint CapDemographyCensus = 1u << 25;
    internal static bool EnableDemographyCensus { get; set; } =
        ReadEnvFlag("DOF_NATIVE_DEMOGRAPHY_CENSUS", defaultValue: OperatingSystem.IsWindows() &&
            RuntimeInformation.ProcessArchitecture == Architecture.X64);
    // Only whole-day steps showed repeatable gains. An explicit 1 also
    // enables the census in budgeted frames for measurement.
    internal static readonly bool EnableSlicedDemographyCensus =
        ReadEnvFlag("DOF_NATIVE_DEMOGRAPHY_CENSUS", defaultValue: false);
    public const uint CapCohortMerge = 1u << 23;
    internal static bool EnableCohortMerge { get; set; } =
        ReadEnvFlag("DOF_NATIVE_COHORT_MERGE", defaultValue: false);
    public const uint CapRegionAlienation = 1u << 19;
    public const uint CapEquipment = 1u << 30;
    public const uint CapAiDiplomacyPrecheck = 1u << 31;
    public static bool EnableAiPrecheck { get; set; } =
        ReadEnvFlag("DOF_NATIVE_AI_PRECHECK", defaultValue: false);
    internal static bool EnableEquipment { get; set; } =
        ReadEnvFlag("DOF_NATIVE_EQUIPMENT", defaultValue: OperatingSystem.IsWindows() &&
            RuntimeInformation.ProcessArchitecture == Architecture.X64);
    public const uint CapMovementPeople = 1u << 22;
    internal static bool EnableMovementPeople { get; set; } =
        ReadEnvFlag("DOF_NATIVE_MOVEMENT_PEOPLE", defaultValue: OperatingSystem.IsWindows() &&
            RuntimeInformation.ProcessArchitecture == Architecture.X64);
    internal static bool EnableRegionAlienation { get; set; } =
        ReadEnvFlag("DOF_NATIVE_REGION_ALIENATION", defaultValue: OperatingSystem.IsWindows() &&
            RuntimeInformation.ProcessArchitecture == Architecture.X64);
    // Older v1 DLLs use different float trig. They can still evaluate affinity.
    public const uint CapTradeDistancePrecision = 1u << 15;
    public const uint CapPocketBreakout = 1u << 16;
    public const uint CapLogisticsTrace = 1u << 18;
    internal static bool EnableLogisticsTrace { get; set; } =
        ReadEnvFlag("DOF_NATIVE_LOGISTICS_TRACE", defaultValue: false);
    internal static bool EnableLogisticsCoasts { get; set; } =
        ReadEnvFlag("DOF_NATIVE_LOGISTICS_COASTS", defaultValue: EnableLogisticsTrace ||
            (OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture == Architecture.X64));
    public const uint CapSeaGraph = 1u << 17;
    public const uint CapHarbours = 1u << 20;
    public const uint CapOpinionReview = 1u << 24;
    public const uint CapStockpiles = 1u << 28;
    internal static bool EnableStockpiles { get; set; } = ReadEnvFlag("DOF_NATIVE_STOCKPILES",
        defaultValue: OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture == Architecture.X64);
    // Small rosters are already fast in managed code. An explicit 1 enables
    // the same ABI for all sizes so tests can compare the two implementations.
    internal static bool StockpilesAllSizes { get; set; } =
        ReadEnvFlag("DOF_NATIVE_STOCKPILES", defaultValue: false);
    public const uint CapSocialPlan = 1u << 29;
    internal static bool EnableSocialPlan { get; set; } =
        ReadEnvFlag("DOF_NATIVE_SOCIAL_PLAN", defaultValue: OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture == Architecture.X64);
    internal static bool EnableOpinionReview { get; set; } = ReadEnvFlag("DOF_NATIVE_OPINION_REVIEW",
        defaultValue: OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture == Architecture.X64);
    public const uint CapPeaceAnchors = 1u << 26;
    internal static bool EnablePeaceAnchors { get; set; } = ReadEnvFlag("DOF_NATIVE_PEACE_ANCHORS",
        defaultValue: OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture == Architecture.X64);
    public const uint CapPassage = 1u << 27;
    internal static bool EnablePassage { get; set; } =
        ReadEnvFlag("DOF_NATIVE_PASSAGE", defaultValue: OperatingSystem.IsWindows() &&
            RuntimeInformation.ProcessArchitecture == Architecture.X64);
    public const uint CapKindredRegions = 1u << 21;
    internal static bool EnableKindredRegions { get; set; } =
        ReadEnvFlag("DOF_NATIVE_KINDRED_REGIONS", defaultValue: OperatingSystem.IsWindows() &&
            RuntimeInformation.ProcessArchitecture == Architecture.X64);
    internal static bool EnableHarbours { get; set; } =
        ReadEnvFlag("DOF_NATIVE_HARBOURS", defaultValue: OperatingSystem.IsWindows() &&
            RuntimeInformation.ProcessArchitecture == Architecture.X64);
    internal static bool EnableSeaGraph { get; set; } =
        ReadEnvFlag("DOF_NATIVE_SEA_GRAPH", defaultValue: OperatingSystem.IsWindows() || OperatingSystem.IsAndroid());
    internal static bool EnablePocketBreakout { get; set; } =
        ReadEnvFlag("DOF_NATIVE_POCKET_BREAKOUT", defaultValue: false);
    internal static readonly bool EnableCultureCounts =
        ReadEnvFlag("DOF_NATIVE_CULTURE_COUNTS", defaultValue: false);
    internal static bool EnableScenarioTerritories { get; set; } =
        ReadEnvFlag("DOF_NATIVE_SCENARIO_TERRITORIES", defaultValue: false);

    /// <summary>Allows differential and fallback tests to force the pure-C# path cleanly in-process.</summary>
    public static volatile bool SimulateUnavailableForTests;

    /// <summary>
    /// Policy switches determined by end-to-end benchmarks + fingerprint parity.
    /// Individual kernels only default ON once proven strictly faster end-to-end AND bit-identical.
    /// Env overrides: <c>DOF_NATIVE_RASTER=0|1</c>, <c>DOF_NATIVE_DISTANCE_FIELD=0|1</c>,
    /// <c>DOF_NATIVE_SUPPLY=0|1</c>, <c>DOF_NATIVE_TRADE=0|1</c>,
    /// <c>DOF_NATIVE_DIPLOMACY=0|1</c>, <c>DOF_NATIVE_MARKET=0|1</c>, <c>DOF_NATIVE_DISTANCE=0|1</c>,
    /// <c>DOF_NATIVE_ECONOMY_DEMO=0|1</c>, <c>DOF_NATIVE_DEMO_AGGREGATE=0|1</c>,
    /// <c>DOF_NATIVE_INCREMENTAL_RASTER=0|1</c>, <c>DOF_NATIVE_WARTIME_GRAPH=0|1</c>,
    /// <c>DOF_NATIVE_POLITICAL_COHORTS=0|1</c>, <c>DOF_NATIVE_ECON_COMBAT=0|1</c>.
    /// </summary>
    public static bool EnableRasterDefault { get; set; } = ReadEnvFlag("DOF_NATIVE_RASTER", defaultValue: true);
    public static bool EnableDistanceFieldDefault { get; set; } = ReadEnvFlag("DOF_NATIVE_DISTANCE_FIELD", defaultValue: true);
    public static bool EnableTradeDefault { get; set; } = ReadEnvFlag("DOF_NATIVE_TRADE", defaultValue: OperatingSystem.IsAndroid() || OperatingSystem.IsIOS());
    public static bool EnableDiplomacyDefault { get; set; } = ReadEnvFlag("DOF_NATIVE_DIPLOMACY", defaultValue: true);
    public static bool EnableMarketDefault { get; set; } = ReadEnvFlag("DOF_NATIVE_MARKET", defaultValue: true);
    public static bool EnableDistanceDefault { get; set; } = ReadEnvFlag("DOF_NATIVE_DISTANCE", defaultValue: true);
    public static bool EnableEconomyDemoDefault { get; set; } = ReadEnvFlag("DOF_NATIVE_ECONOMY_DEMO", defaultValue: true);
    // Let each worker finish a region while its groups are hot. Keep the batch path for
    // serial execution and platforms where the fused pass has not been measured.
    internal static readonly bool FuseRegionWeek = ReadEnvFlag("DOF_FUSED_REGION_WEEK",
        defaultValue: OperatingSystem.IsWindows() || OperatingSystem.IsAndroid());
    public static bool EnableDemoAggregateDefault { get; set; } = ReadEnvFlag("DOF_NATIVE_DEMO_AGGREGATE", defaultValue: OperatingSystem.IsAndroid() || OperatingSystem.IsIOS());
    public static readonly bool EnableIncrementalRasterDefault = ReadEnvFlag("DOF_NATIVE_INCREMENTAL_RASTER", defaultValue: true);
    public static readonly bool EnableWartimeGraphDefault = ReadEnvFlag("DOF_NATIVE_WARTIME_GRAPH", defaultValue: true);
    public static readonly bool EnablePoliticalCohortsDefault = ReadEnvFlag("DOF_NATIVE_POLITICAL_COHORTS", defaultValue: true);
    public static bool EnableEconCombatDefault { get; set; } = ReadEnvFlag("DOF_NATIVE_ECON_COMBAT", defaultValue: true);
    public static bool EnableWideMigrationDefault { get; set; } = ReadEnvFlag("DOF_NATIVE_WIDE_MIGRATION", defaultValue: true);
    // Experimental until an end-to-end gain is confirmed on release targets.
    public static bool EnableProductionStageDefault { get; set; } = ReadEnvFlag("DOF_NATIVE_PRODUCTION_STAGE", defaultValue: false);

    public static bool IsAvailable
    {
        get
        {
            if (SimulateUnavailableForTests) return false;
            EnsureInitialized();
            return _available;
        }
    }

    public static uint AbiVersion
    {
        get { EnsureInitialized(); return _abiVersion; }
    }

    public static uint SimdLevel
    {
        get { EnsureInitialized(); return _simdLevel; }
    }

    public static uint Capabilities
    {
        get
        {
            if (SimulateUnavailableForTests) return 0;
            EnsureInitialized();
            return _capabilities;
        }
    }

    public static bool HasCapability(uint capMask)
    {
        if (SimulateUnavailableForTests) return false;
        EnsureInitialized();
        return _available && (_capabilities & capMask) == capMask;
    }

    // The verified handle is retained for the process lifetime. Optional additions to a
    // feature can be absent on an older DLL. Probe each name just once, including misses.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, nint> OptionalExports =
        new(StringComparer.Ordinal);

    internal static bool TryOptionalExport(uint capabilities, string name, out nint address)
    {
        address = 0;
        if (!HasCapability(capabilities) || string.IsNullOrEmpty(name)) return false;
        address = OptionalExports.GetOrAdd(name, static symbol =>
            NativeLibrary.TryGetExport(_libraryHandle, symbol, out var entry) ? entry : 0);
        return address != 0;
    }

    // This pair shares an allocation. Resolve both entry points on the verified
    // handle, even when the host provides its own assembly-level resolver.
    internal static bool TrySeaGraph(out nint build, out nint free, out nint ports)
    {
        build = free = ports = 0;
        if (EnableHarbours && HasCapability(CapHarbours | CapSeaGraph))
            NativeLibrary.TryGetExport(_libraryHandle, "dof_sea_graph_with_harbours_v1", out ports);
        return HasCapability(CapSeaGraph) &&
               NativeLibrary.TryGetExport(_libraryHandle, "dof_sea_graph_build_v1", out build) &&
               NativeLibrary.TryGetExport(_libraryHandle, "dof_sea_graph_free_v1", out free);
    }

    public static string LoadedPath
    {
        get { EnsureInitialized(); return _loadedPath; }
    }

    public static string Diagnostic
    {
        get { EnsureInitialized(); return _diagnostic; }
    }

    [LibraryImport(LibraryName)]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static partial uint dof_kernels_abi_version();

    [LibraryImport(LibraryName)]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static partial uint dof_kernels_simd_level();

    [LibraryImport(LibraryName)]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static partial uint dof_kernels_capabilities();

    internal static void EnsureInitialized()
    {
        if (Volatile.Read(ref _initialized) == 1) return;

        lock (InitGate)
        {
            if (Volatile.Read(ref _initialized) == 1) return;

            RegisterResolverOnce();

            if (IsDisabledByEnv())
            {
                _available = false;
                _diagnostic = "disabled by DOF_KERNELS_DISABLE";
                Volatile.Write(ref _initialized, 1);
                return;
            }

            try
            {
                var isMobileRuntime = OperatingSystem.IsAndroid() || OperatingSystem.IsIOS();
                foreach (var candidate in CandidateLibraryPaths())
                {
                    if (string.IsNullOrWhiteSpace(candidate) || !File.Exists(candidate)) continue;
                    if (!NativeLibrary.TryLoad(candidate, out var handle)) continue;

                    if (TryActivateLibraryHandle(handle, candidate))
                        return;
                    return;
                }

                if (isMobileRuntime && !ReadEnvFlag("DOF_KERNELS_ALLOW_MOBILE", defaultValue: true))
                {
                    _available = false;
                    _diagnostic = "disabled on mobile via DOF_KERNELS_ALLOW_MOBILE=0 (using pure C# fallback)";
                    Volatile.Write(ref _initialized, 1);
                    return;
                }

                // Final attempt via default OS library search paths (covers APK lib/<abi>/libdof_kernels.so).
                var sysLibName = PlatformLibraryFileName();
                if (NativeLibrary.TryLoad(sysLibName, typeof(NativeKernelsLoader).Assembly, null, out var sysHandle))
                {
                    if (TryActivateLibraryHandle(sysHandle, sysLibName, viaOsSearch: true))
                        return;
                }

                if (!string.Equals(sysLibName, LibraryName, StringComparison.Ordinal) &&
                    NativeLibrary.TryLoad(LibraryName, typeof(NativeKernelsLoader).Assembly, null, out var shortHandle))
                {
                    if (TryActivateLibraryHandle(shortHandle, LibraryName, viaOsSearch: true))
                        return;
                }

                _available = false;
                _diagnostic = $"{PlatformLibraryFileName()} not found beside the game or its data folder (using pure C# fallback)";
            }
            catch (Exception ex)
            {
                _available = false;
                _libraryHandle = IntPtr.Zero;
                _diagnostic = $"load error ({ex.GetType().Name}: {ex.Message}); using pure C# fallback";
            }

            Volatile.Write(ref _initialized, 1);
        }
    }

    private static bool TryActivateLibraryHandle(IntPtr handle, string sourceLabel, bool viaOsSearch = false)
    {
        if (handle == IntPtr.Zero) return false;
        _libraryHandle = handle;
        try
        {
            var abi = dof_kernels_abi_version();
            if (abi != ExpectedAbiVersion)
            {
                NativeLibrary.Free(handle);
                _libraryHandle = IntPtr.Zero;
                _abiVersion = abi;
                _available = false;
                _diagnostic = $"abi mismatch (got {abi}, expected {ExpectedAbiVersion}) at {sourceLabel}";
                Volatile.Write(ref _initialized, 1);
                return false;
            }

            _abiVersion = abi;
            _simdLevel = dof_kernels_simd_level();
            _capabilities = NativeLibrary.TryGetExport(handle, "dof_kernels_capabilities", out _)
                ? dof_kernels_capabilities()
                : CapAbiV1Base;
            // Some experimental ABI v1 builds used bit 12 for an unrelated kernel.
            if ((_capabilities & CapProductionStage) != 0 &&
                (!NativeLibrary.TryGetExport(handle, "dof_production_upload_catalog_v1", out _) ||
                 !NativeLibrary.TryGetExport(handle, "dof_production_eval_chunk_v1", out _)))
                _capabilities &= ~CapProductionStage;
            if ((_capabilities & CapScenarioTerritories) != 0 &&
                !NativeLibrary.TryGetExport(handle, "dof_scenario_territories_v1", out _))
                _capabilities &= ~CapScenarioTerritories;
            if ((_capabilities & CapCohortMerge) != 0 &&
                (!NativeLibrary.TryGetExport(handle, "dof_cohort_shift_v1", out _) ||
                 !NativeLibrary.TryGetExport(handle, "dof_cohort_merge_v1", out _)))
                _capabilities &= ~CapCohortMerge;
            if ((_capabilities & CapDemographyCensus) != 0 &&
                !NativeLibrary.TryGetExport(handle, "dof_demography_census_v1", out _))
                _capabilities &= ~CapDemographyCensus;
            if ((_capabilities & CapCultureCounts) != 0 &&
                !NativeLibrary.TryGetExport(handle, "dof_culture_counts_v1", out _))
                _capabilities &= ~CapCultureCounts;
            if ((_capabilities & CapRegionAlienation) != 0 &&
                !NativeLibrary.TryGetExport(handle, "dof_region_alienation_v1", out _))
                _capabilities &= ~CapRegionAlienation;
            if ((_capabilities & CapEquipment) != 0 &&
                !NativeLibrary.TryGetExport(handle, "dof_equipment_allocate_v1", out _))
                _capabilities &= ~CapEquipment;
            if ((_capabilities & CapAiDiplomacyPrecheck) != 0 &&
                !NativeLibrary.TryGetExport(handle, "dof_dip_ai_precheck_batch_v1", out _))
                _capabilities &= ~CapAiDiplomacyPrecheck;
            if ((_capabilities & CapMovementPeople) != 0 &&
                !NativeLibrary.TryGetExport(handle, "dof_movement_support_v1", out _))
                _capabilities &= ~CapMovementPeople;
            if ((_capabilities & CapStockpiles) != 0 &&
                !NativeLibrary.TryGetExport(handle, "dof_stockpiles_v1", out _))
                _capabilities &= ~CapStockpiles;
            if ((_capabilities & CapSocialPlan) != 0 &&
                !NativeLibrary.TryGetExport(handle, "dof_social_plan_v1", out _))
                _capabilities &= ~CapSocialPlan;
            if ((_capabilities & CapOpinionReview) != 0 &&
                !NativeLibrary.TryGetExport(handle, "dof_opinion_review_v1", out _))
                _capabilities &= ~CapOpinionReview;
            if ((_capabilities & CapPassage) != 0 &&
                !NativeLibrary.TryGetExport(handle, "dof_passage_candidates_v1", out _))
                _capabilities &= ~CapPassage;
            if ((_capabilities & CapKindredRegions) != 0 &&
                !NativeLibrary.TryGetExport(handle, "dof_graph_kindred_regions_v1", out _))
                _capabilities &= ~CapKindredRegions;
            if ((_capabilities & CapPeaceAnchors) != 0 &&
                !NativeLibrary.TryGetExport(handle, "dof_peace_anchors_v1", out _))
                _capabilities &= ~CapPeaceAnchors;
            if ((_capabilities & CapPocketBreakout) != 0 &&
                !NativeLibrary.TryGetExport(handle, "dof_graph_breakout_v1", out _))
                _capabilities &= ~CapPocketBreakout;
            if ((_capabilities & CapLogisticsTrace) != 0 &&
                (!NativeLibrary.TryGetExport(handle, "dof_logistics_coasts_v1", out _) ||
                 !NativeLibrary.TryGetExport(handle, "dof_logistics_network_v1", out _) ||
                 !NativeLibrary.TryGetExport(handle, "dof_logistics_depots_v1", out _)))
                _capabilities &= ~CapLogisticsTrace;
            if ((_capabilities & CapSeaGraph) != 0 &&
                (!NativeLibrary.TryGetExport(handle, "dof_sea_graph_build_v1", out _) ||
                 !NativeLibrary.TryGetExport(handle, "dof_sea_graph_free_v1", out _)))
                _capabilities &= ~CapSeaGraph;
            if ((_capabilities & CapSeaGraph) == 0 ||
                !NativeLibrary.TryGetExport(handle, "dof_sea_graph_with_harbours_v1", out _))
                _capabilities &= ~CapHarbours;
            _loadedPath = sourceLabel;
            _available = true;
            _diagnostic = viaOsSearch
                ? $"loaded abi={abi} simd={_simdLevel} caps=0x{_capabilities:X} via OS search"
                : $"loaded abi={abi} simd={_simdLevel} caps=0x{_capabilities:X} path={sourceLabel}";
            Volatile.Write(ref _initialized, 1);
            return true;
        }
        catch
        {
            _libraryHandle = IntPtr.Zero;
            try { NativeLibrary.Free(handle); } catch { }
            throw;
        }
    }

    private static void RegisterResolverOnce()
    {
        if (Interlocked.Exchange(ref _resolverRegistered, 1) != 0) return;
        try
        {
            NativeLibrary.SetDllImportResolver(typeof(NativeKernelsLoader).Assembly, ResolveDllImport);
        }
        catch (Exception)
        {
            // Another resolver is already registered or mobile AOT runtime forbids custom resolvers.
        }
    }

    private static IntPtr ResolveDllImport(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (!string.Equals(libraryName, LibraryName, StringComparison.Ordinal)) return IntPtr.Zero;
        return _libraryHandle;
    }

    private static string PlatformLibraryFileName() =>
        LibraryFileNameFor(OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : "linux");

    /// <summary>
    /// The file the library is shipped as on a platform: <c>dof_kernels.dll</c> on Windows,
    /// <c>libdof_kernels.dylib</c> on macOS, <c>libdof_kernels.so</c> on Linux and Android.
    /// </summary>
    internal static string LibraryFileNameFor(string platform) => platform switch
    {
        "windows" => "dof_kernels.dll",
        "macos" => "libdof_kernels.dylib",
        _ => "libdof_kernels.so",
    };

    private static string[] CandidateLibraryPaths()
    {
        string? asmDir = null;
        try
        {
            var asmLocation = typeof(NativeKernelsLoader).Assembly.Location;
            asmDir = string.IsNullOrEmpty(asmLocation) ? null : Path.GetDirectoryName(asmLocation);
        }
        catch (Exception)
        {
            asmDir = null;
        }
        string? exeDir = null;
        try
        {
            var process = Environment.ProcessPath;
            exeDir = string.IsNullOrEmpty(process) ? null : Path.GetDirectoryName(process);
        }
        catch (Exception)
        {
            exeDir = null;
        }

        return CandidateLibraryPaths(PlatformLibraryFileName(),
            Environment.GetEnvironmentVariable("DOF_KERNELS_PATH"),
            Environment.GetEnvironmentVariable("DOF_KERNELS_DIR"),
            AppContext.BaseDirectory, asmDir, exeDir);
    }

    /// <summary>
    /// Where the library is looked for, in order: the explicit file and folder from the
    /// environment, the .NET base folder and the game assembly's folder (both the
    /// <c>data_DealOrForce_&lt;platform&gt;_&lt;arch&gt;</c> folder in an exported build), then the
    /// folder of the executable itself, so a Linux player who drops <c>libdof_kernels.so</c>
    /// beside <c>Deal or Force.x86_64</c> gets it too. Empty entries are skipped by the caller.
    /// </summary>
    internal static string[] CandidateLibraryPaths(string file, string? explicitPath, string? explicitDir,
        string? baseDir, string? asmDir, string? exeDir) => new[]
    {
        explicitPath ?? string.Empty,
        string.IsNullOrWhiteSpace(explicitDir) ? string.Empty : Path.Combine(explicitDir, file),
        string.IsNullOrWhiteSpace(baseDir) ? string.Empty : Path.Combine(baseDir, file),
        string.IsNullOrWhiteSpace(asmDir) ? string.Empty : Path.Combine(asmDir, file),
        string.IsNullOrWhiteSpace(exeDir) ? string.Empty : Path.Combine(exeDir, file),
    };

    private static bool IsDisabledByEnv()
    {
        var val = Environment.GetEnvironmentVariable("DOF_KERNELS_DISABLE");
        return string.Equals(val, "1", StringComparison.Ordinal) ||
               string.Equals(val, "true", StringComparison.OrdinalIgnoreCase);
    }

    private static bool ReadEnvFlag(string name, bool defaultValue)
    {
        var val = Environment.GetEnvironmentVariable(name);
        if (string.Equals(val, "1", StringComparison.Ordinal) ||
            string.Equals(val, "true", StringComparison.OrdinalIgnoreCase)) return true;
        if (string.Equals(val, "0", StringComparison.Ordinal) ||
            string.Equals(val, "false", StringComparison.OrdinalIgnoreCase)) return false;
        return defaultValue;
    }
}
