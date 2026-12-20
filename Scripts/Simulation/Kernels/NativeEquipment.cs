// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation.Kernels;

/// <summary>One country's sorted list is also the native input. The first two fields
/// identify the army in the campaign. Only local numeric buffers are changed here.</summary>
internal static partial class NativeEquipment
{
    [InlineArray(4)]
    internal struct Bill
    {
        private float _first;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Request
    {
        public int ArmyId, Index;
        public float Divisions, Equipment;
        public double Left, Given;
        public Bill Kit;
    }

    [LibraryImport(NativeKernelsLoader.LibraryName)]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe partial int dof_equipment_allocate_v1(int count, Request* rows, double* ledger);

    internal static bool Available => NativeKernelsLoader.EnableEquipment &&
        NativeKernelsLoader.HasCapability(NativeKernelsLoader.CapEquipment);

    // One FFI call is worthwhile only for a sufficiently large national queue.
    internal const int MinimumBatch = 8;

    internal static bool TryDispatch(Span<Request> rows, Span<double> ledger)
    {
        if (rows.Length >= MinimumBatch) return TryAllocate(rows, ledger);
        KernelTelemetry.RecordFallback(KernelId.EquipmentAllocate, KernelFallbackReason.ThresholdSkipped, elements: rows.Length);
        return false;
    }

    internal static unsafe bool TryAllocate(Span<Request> rows, Span<double> ledger)
    {
        if (!Available || rows.IsEmpty || ledger.Length != 4 || sizeof(Request) != 48) return false;
        const KernelId id = KernelId.EquipmentAllocate;
        var timer = KernelTelemetry.Begin();
        int status;
        fixed (Request* data = rows)
        fixed (double* stock = ledger)
            status = dof_equipment_allocate_v1(rows.Length, data, stock);
        if (status != 0)
        {
            KernelTelemetry.RecordFallback(id, KernelFallbackReason.InvalidArgs, timer, rows.Length);
            return false;
        }
        KernelTelemetry.RecordSuccess(id, timer, rows.Length);
        return true;
    }
}
