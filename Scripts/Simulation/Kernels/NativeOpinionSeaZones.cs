// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation.Kernels;

/// <summary>Project the unchanged geographic graph onto the current port
/// controllers. One native call covers both complete and partial cells.</summary>
internal sealed class NativeOpinionSeaZones
{
    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct Cell(int Start, int End);

    // Fully connected cells use one bit per destination. Links near the
    // distance threshold still name the two exact harbours, 16 bits each.
    internal sealed class Graph
    {
        internal readonly Cell[] Cells;
        internal readonly int Stride;
        internal readonly ulong[] Interior;
        internal uint[] Boundary = Array.Empty<uint>();

        internal Graph(int count)
        {
            Cells = new Cell[count];
            Stride = (count + 63) / 64;
            Interior = new ulong[count * Stride];
        }

        internal void Connect(int first, int second) =>
            Interior[first * Stride + (second >> 6)] |= 1UL << (second & 63);
    }

    private const string Export = "dof_opinion_zones_v1";
    internal static bool Available => NativeOpinionReview.Available &&
        NativeKernelsLoader.TryOptionalExport(NativeKernelsLoader.CapOpinionReview, Export, out _);

    private ulong[] _reachable = Array.Empty<ulong>();

    internal unsafe bool TryProject(Graph graph, int[] owners, int countries, ulong[] pairs, long packStart)
    {
        if (graph is null || graph.Cells.Length is < 1 or > 4096 ||
            owners.Length is < 2 or > 65536 || countries is < 2 or > 2048 ||
            pairs is null || pairs.Length != (countries * countries + 63) / 64 ||
            !NativeOpinionReview.Available ||
            !NativeKernelsLoader.TryOptionalExport(NativeKernelsLoader.CapOpinionReview, Export, out var address))
            return false;

        const KernelId id = KernelId.OpinionSeaZones;
        int words = graph.Stride * countries;
        if (_reachable.Length < words)
            _reachable = new ulong[words + 16 * graph.Stride];
        var call = (delegate* unmanaged[Cdecl]<Cell*, int, ulong*, int, uint*, int, int*, int, int,
            ulong*, int, ulong*, int, int>)address;
        KernelTelemetry.EndPack(id, packStart);
        long timer = KernelTelemetry.Begin();
        int result;
        fixed (Cell* cells = graph.Cells)
        fixed (ulong* interior = graph.Interior)
        fixed (uint* boundary = graph.Boundary)
        fixed (int* ports = owners)
        fixed (ulong* reachable = _reachable)
        fixed (ulong* output = pairs)
            result = call(cells, graph.Cells.Length, interior, graph.Interior.Length,
                boundary, graph.Boundary.Length, ports, owners.Length, countries,
                reachable, words, output, pairs.Length);
        if (result != 0)
        {
            Array.Clear(pairs);
            KernelTelemetry.RecordFallback(id, KernelFallbackReason.NativeError, timer, owners.Length);
            return false;
        }
        KernelTelemetry.RecordSuccess(id, timer, owners.Length);
        return true;
    }
}
