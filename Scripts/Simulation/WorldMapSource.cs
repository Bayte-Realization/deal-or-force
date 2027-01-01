using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using CommunityToolkit.HighPerformance;

namespace DealOrForce.Simulation;

/// <summary>Authoritative external geography. No embedded legacy raster is read by the game.</summary>
public static class WorldMapSource
{
    public const int Width = 5760;
    public const int Height = 2880;
    public const float CellDegrees = 360f / Width;
    public static int CellCount => Width * Height;

    private static readonly object SyncLock = new();
    private static readonly RasterCache<ushort[]> ControlLayer = new();
    private static readonly RasterCache<ushort[]> StateLayer = new();
    private static Dictionary<int, ushort> _disputes;

    public static ushort[] Control => GetLayer(ControlLayer, loadControl: true);
    public static ushort[] States => GetLayer(StateLayer, loadControl: false);

    /// <summary>2D row-major view over <see cref="Control"/> (<c>[row, col]</c>).</summary>
    public static ReadOnlySpan2D<ushort> ControlGrid => new(Control, Height, Width);

    /// <summary>2D row-major view over <see cref="States"/> (<c>[row, col]</c>).</summary>
    public static ReadOnlySpan2D<ushort> StatesGrid => new(States, Height, Width);

    internal static ushort[] PeekControlIfLoaded() => ControlLayer.Value;
    internal static ushort[] PeekStatesIfLoaded() => StateLayer.Value;

    private static ushort[] GetLayer(RasterCache<ushort[]> layer, bool loadControl)
    {
        if (layer.Value is { } cached) return cached;
        lock (SyncLock) return layer.Value ??= ReadLayerLocked(loadControl);
    }

    private static ushort[] ReadLayerLocked(bool loadControl)
    {
        if (TerritorialTopology.TryReadBootRasterFromCache(Width, Height, loadControl, out var cached, out var lakes))
        {
            TerritorialTopology.MarkPreRepaired(cached);
            TerritorialTopology.SyncBootLakes(lakes);
            return cached;
        }
        if (TryLoadAndRepairBootPairLocked(loadControl, out var repaired)) return repaired;
        return loadControl ? Read(MapRasterCatalog.SourceControlPath, "source_control")
            : Read(MapRasterCatalog.SourceStatesPath, "source_states");
    }

    private static bool TryLoadAndRepairBootPairLocked(bool loadControl, out ushort[] requested)
    {
        requested = null;
        if (string.IsNullOrWhiteSpace(MapRasterCatalog.SourceControlPath) || !File.Exists(MapRasterCatalog.SourceControlPath) ||
            string.IsNullOrWhiteSpace(MapRasterCatalog.SourceStatesPath) || !File.Exists(MapRasterCatalog.SourceStatesPath))
            return false;
        if (ModOverlayPolicy.IsActive && !StockInputs()) return false;

        var control = ControlLayer.Value ?? Read(MapRasterCatalog.SourceControlPath, "source_control");
        var states = StateLayer.Value ?? Read(MapRasterCatalog.SourceStatesPath, "source_states");
        if (!TerritorialTopology.IsPreRepaired(control) || !TerritorialTopology.IsPreRepaired(states))
            TerritorialTopology.RepairRawGridsForBoot(control, states, Width, Height);

        ControlLayer.Value = control;
        StateLayer.Value = states;
        requested = loadControl ? control : states;
        return true;
    }

    private static bool StockInputs()
    {
        var control = GameDataLoader.FindDataFile("map_data", "source_control.png");
        var states = MapCatalog.ActiveMapId == OpeningMap.Compact2024
            ? Path.Combine(MapCatalog.ActiveEntry.Directory, "source_states.png")
            : GameDataLoader.FindDataFile("map_data", "source_states.png");
        return string.Equals(MapRasterCatalog.SourceControlPath, control, StringComparison.OrdinalIgnoreCase) &&
               string.Equals(MapRasterCatalog.SourceStatesPath, states, StringComparison.OrdinalIgnoreCase);
    }

    private static ushort[] Read(string path, string layer)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            throw new InvalidDataException($"Missing external world layer '{layer}'. Restore game/map_data or correct the mod's default.map; no compiled map fallback is used.");
        return SourceMapGrid.Load(path, Width, Height);
    }

    public static ushort DisputeAt(int cell)
    {
        var disputes = Volatile.Read(ref _disputes);
        if (disputes is null)
        {
            lock (SyncLock)
            {
                disputes = _disputes;
                if (disputes is null)
                {
                    var grid = Read(MapRasterCatalog.SourceDisputesPath, "source_disputes");
                    disputes = new Dictionary<int, ushort>();
                    for (var i = 0; i < grid.Length; i++)
                        if (grid[i] != 0) disputes[i] = grid[i];
                    Volatile.Write(ref _disputes, disputes);
                }
            }
        }
        return disputes.GetValueOrDefault(cell);
    }

    public static void ReleaseDecodedGrids()
    {
        lock (SyncLock)
        {
            ControlLayer.Value = null;
            StateLayer.Value = null;
            Volatile.Write(ref _disputes, null);
        }
    }

    public static int CellIndex(int column, int row) =>
        ((column % Width + Width) % Width) + Math.Clamp(row, 0, Height - 1) * Width;

    public static int ColumnOf(int cell) => cell % Width;
    public static int RowOf(int cell) => cell / Width;
    public static float LatitudeOf(int row) => 90f - (row + .5f) * 180f / Height;
    public static float LongitudeOf(int column) => -180f + (column + .5f) * 360f / Width;
}
