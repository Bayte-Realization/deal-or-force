// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation.Kernels;

/// <summary>The daily queue groups eligible claims into distinct national ledgers.
/// The legacy single-owner route accepts one already sorted list of requests.</summary>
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

    // Independent owner ledgers share a single issue call. An older host can
    // continue using its one-owner export and the managed small-queue route.
    internal static bool EnableQueues { get; set; } =
        Environment.GetEnvironmentVariable("DOF_NATIVE_EQUIPMENT_QUEUES")?.ToLowerInvariant() switch
        {
            "1" or "true" => true,
            "0" or "false" => false,
            _ => OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture == Architecture.X64
        };

    [InlineArray(4)]
    internal struct Stock { private double _first; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DailyClaim
    {
        public int ArmyId, Index, Owner, Combat;
        public float Divisions, Equipment, Supply, Priority;
        public Bill Kit;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Depot
    {
        public Stock Available;
        public float Spending, Electronics;
        public int NationId, First, End;
        public float Rate;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DeliveryRates
    {
        public float Daily, Baseline, Combat;

        internal readonly unsafe bool TryIssue(nint run, ReadOnlySpan<DailyClaim> claims,
            Span<Depot> depots, Span<Request> output)
        {
            if (run == 0 || !QueueLayout) return false;
            if (claims.IsEmpty || depots.IsEmpty || output.Length < claims.Length) return false;
            var rates = this;
            const KernelId kernel = KernelId.EquipmentAllocate;
            var call = (delegate* unmanaged[Cdecl]<DeliveryRates*, DailyClaim*, int, Depot*, int, Request*, int, int>)run;
            var timer = KernelTelemetry.Begin();
            int rc;
            fixed (DailyClaim* input = claims)
            fixed (Depot* owners = depots)
            fixed (Request* result = output)
                rc = call(&rates, input, claims.Length, owners, depots.Length, result, output.Length);
            if (rc != 0)
            {
                KernelTelemetry.RecordFallback(kernel, KernelFallbackReason.InvalidArgs, timer, claims.Length);
                return false;
            }
            KernelTelemetry.RecordSuccess(kernel, timer, claims.Length);
            return true;
        }
    }

    internal static unsafe bool QueueLayout => sizeof(DailyClaim) == 48 && sizeof(Depot) == 56 &&
        sizeof(DeliveryRates) == 12 && sizeof(Request) == 48;

    internal static bool TryQueueExport(out nint run)
    {
        run = 0;
        return EnableQueues && NativeKernelsLoader.EnableEquipment && QueueLayout &&
            NativeKernelsLoader.TryOptionalExport(NativeKernelsLoader.CapEquipment, "dof_equipment_queues_v1", out run);
    }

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
