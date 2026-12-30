// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using DealOrForce.Simulation;

namespace DealOrForce;

/// <summary>Geometry only. The caller still checks ownership, fog and projection.</summary>
internal readonly record struct IslandRasterProbe(ProvinceTopology Map)
{
    internal const int Radius = 3;
    private const int MinimumRegularArea = 24;
    internal readonly record struct Hit(int Province, int Cell);
    private readonly record struct Step(int X, int Y, int Squared);
    private static readonly Step[] Nearby = MakeSteps(Radius, Radius * Radius);
    private static readonly Step[] Around = MakeSteps(1, 2);

    private int Width => Map.Width;
    private int Height => Map.Height;
    private ushort[] Cells => Map.CellToProvince;

    // Generated once per process. Keep a press allocation-free and cap the walk
    // even for a mainland shore that stretches to the opposite side of the map.
    private static Step[] MakeSteps(int reach, int maximum)
    {
        var axis = Enumerable.Range(-reach, 2 * reach + 1);
        return (from dy in axis from dx in axis
                let squared = dx * dx + dy * dy
                where squared > 0 && squared <= maximum
                select new Step(dx, dy, squared)).ToArray();
    }

    internal bool TryFind(int ocean, out Hit hit)
    {
        hit = default;
        if (!IsOcean(ocean) || !SingleNeighbour(ocean, out var near)) return false;
        if (near.Province >= Map.ProvinceCenterCell.Length) return false;
        if (!Isolated(near)) return false;
        hit = near;
        return true;
    }

    private bool IsOcean(int cell) =>
        Map is { Width: >= 2, Height: >= 2, CellToProvince: not null, ProvinceCenterCell: not null }
        && (long)Width * Height == Cells.Length && (uint)cell < (uint)Cells.Length && Cells[cell] == 0;

    private int Offset(int cell, Step step)
    {
        int y = cell / Width + step.Y;
        if ((uint)y >= (uint)Height) return -1;
        int x = (cell % Width + step.X + 2 * Width) % Width;
        return y * Width + x;
    }

    // One candidate only. A second land ID, a lake or another shore makes the
    // miss ambiguous. Distances are capped again in screen space by the caller.
    private bool SingleNeighbour(int ocean, out Hit near)
    {
        near = default;
        int best = int.MaxValue;
        foreach (var step in Nearby)
        {
            int at = Offset(ocean, step);
            if (Empty(at)) continue;
            if (Different(near, at)) return false;
            if (step.Squared >= best) continue;
            best = step.Squared;
            near = new Hit(Cells[at], at);
        }
        return near.Province > 0;
    }

    private bool Empty(int at) => at < 0 || Cells[at] == 0;
    private bool Different(Hit near, int at) => near.Province != 0 && near.Province != Cells[at];

    // Reject mainland fragments. A detached dot in a much larger province
    // must not redirect a tap to another coast. Never scan a whole map.
    private bool Isolated(Hit near)
    {
        Span<int> frontier = stackalloc int[MinimumRegularArea];
        frontier[0] = near.Cell;
        int count = 1;
        for (int i = 0; i < count; i++)
            if (!Expand(near with { Cell = frontier[i] }, frontier, ref count)) return false;
        return frontier[..count].Contains(Map.ProvinceCenterCell[near.Province]);
    }

    private bool Expand(Hit cell, Span<int> frontier, ref int count)
    {
        foreach (var step in Around)
        {
            int at = Offset(cell.Cell, step);
            if (Empty(at)) continue;
            if (Cells[at] != cell.Province) return false;
            if (frontier[..count].Contains(at)) continue;
            if (count + 1 >= MinimumRegularArea) return false;
            frontier[count++] = at;
        }
        return true;
    }
}
