#nullable enable
using System;

namespace DealOrForce.Simulation;

/// <summary>
/// What the scenario map editor draws a map format with: which province each cell is, where a province's
/// middle is, and which provinces are water. The running map gives it from its topology; any other map of
/// the catalogue from its picture (<see cref="MapProvinceGrid"/>), so the editor can show and paint a format
/// the game is not running - the switch of map in the editor does not rebuild the world.
/// </summary>
public sealed class ScenarioMapSurface
{
    public string MapId { get; }
    public int Width { get; }
    public int Height { get; }
    public ushort[] CellToProvince { get; }
    public int[] ProvinceCenterCell { get; }
    public bool[] WaterByProvince { get; }
    public int ProvinceCount => WaterByProvince.Length - 1;
    /// <summary>The grid itself, for a crosswalk to another map without reading this one's picture again.</summary>
    public MapProvinceGrid Grid { get; }

    private ScenarioMapSurface(string mapId, int width, int height, ushort[] cells, int[] centers, bool[] water, MapProvinceGrid grid)
    {
        MapId = mapId;
        Width = width;
        Height = height;
        CellToProvince = cells;
        ProvinceCenterCell = centers;
        WaterByProvince = water;
        Grid = grid;
    }

    public static ScenarioMapSurface FromTopology(string mapId, ProvinceTopology topology) =>
        new(mapId, topology.Width, topology.Height, topology.CellToProvince, topology.ProvinceCenterCell, topology.WaterByProvince,
            MapProvinceGrid.FromTopology(mapId, topology));

    /// <summary>A map read from its picture. A province's middle is the cell nearest the mean of its cells.</summary>
    public static ScenarioMapSurface FromGrid(MapProvinceGrid grid)
    {
        var count = grid.ProvinceCount;
        var sumX = new long[count + 1];
        var sumY = new long[count + 1];
        var cells = new int[count + 1];
        for (var cell = 0; cell < grid.Cells.Length; cell++)
        {
            var p = grid.Cells[cell];
            if (p == 0 || p > count) continue;
            sumX[p] += cell % grid.Width;
            sumY[p] += cell / grid.Width;
            cells[p]++;
        }
        var centers = new int[count + 1];
        var best = new long[count + 1];
        Array.Fill(best, long.MaxValue);
        for (var cell = 0; cell < grid.Cells.Length; cell++)
        {
            var p = grid.Cells[cell];
            if (p == 0 || p > count || cells[p] == 0) continue;
            long dx = cell % grid.Width * (long)cells[p] - sumX[p], dy = cell / grid.Width * (long)cells[p] - sumY[p];
            var distance = dx * dx + dy * dy;
            if (distance < best[p]) { best[p] = distance; centers[p] = cell; }
        }
        var water = new bool[count + 1];
        for (var p = 1; p <= count && p < grid.StateOf.Length; p++) water[p] = LakeRegions.IsLakeRegion(grid.StateOf[p]);
        return new ScenarioMapSurface(grid.MapId, grid.Width, grid.Height, grid.Cells, centers, water, grid);
    }
}
