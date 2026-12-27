// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation.Kernels;

/// <summary>One synchronous range of buyers. The input matrix is shared
/// read-only. Receipts and deliveries belong to the calling worker.</summary>
internal static class NativeTradeSettlement
{
    internal static bool Enabled { get; set; } =
        Environment.GetEnvironmentVariable("DOF_NATIVE_TRADE_SETTLEMENT")?.ToLowerInvariant() is "1" or "true";

    internal const int MaxBuyers = 96;
    internal const int Seats = NativeTradeWeek.Seats;
    internal const uint Agreement = 1, Blocked = 2;

    internal static bool TryEntry(out nint address)
    {
        address = 0;
        return Enabled && NativeTradeWeek.Enabled && CompatibleLayout &&
            NativeKernelsLoader.TryOptionalExport(NativeKernelsLoader.CapAbiV1Base, "dof_trade_settlement_v1", out address);
    }

    internal static unsafe bool CompatibleLayout =>
        sizeof(Frame) == 52 && sizeof(Buyer) == 48 && sizeof(Seller) == 28 &&
        sizeof(Condition) == 16 && sizeof(Receipt) == 8 && sizeof(Delivery) == 12;

    [StructLayout(LayoutKind.Sequential)]
    internal struct Frame
    {
        internal int Buyers, Sellers, Stride, Cells, Conditions, Deliveries;
        internal float Ration, AlertFactor, GreyAccess, WorldAccess;
        internal float PartnerWeight, ReliefWeight, BasePrice;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Buyer
    {
        internal int Nation, Row;
        internal uint Conditions, HasSettings;
        internal float Production, Demand, Access, Ceiling, Limit, Guaranteed, Priority, MaxPrice;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Seller
    {
        internal int Nation, Column;
        internal uint HasSettings;
        internal float Price, MinPrice, Access, Capacity;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Condition
    {
        internal uint Flags;
        internal float Preference, Cut, BlockedReach;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Receipt
    {
        internal int DeliveryEnd;
        internal float Grey;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Delivery
    {
        internal int Seat;
        internal float Volume, Cut;
    }

    internal sealed class Batch
    {
        internal readonly Buyer[] Buyers = new Buyer[MaxBuyers];
        internal readonly Seller[] Sellers = new Seller[Seats];
        internal Condition[] Conditions = new Condition[64];
        internal readonly Receipt[] Receipts = new Receipt[MaxBuyers];
        // A successful delivery satisfies the buyer or exhausts one seller.
        internal readonly Delivery[] Deliveries = new Delivery[MaxBuyers + Seats];

        internal void AddCondition(ref Frame frame, Condition entry)
        {
            if (frame.Conditions == Conditions.Length)
                Array.Resize(ref Conditions, Math.Min(MaxBuyers * Seats, Conditions.Length * 2));
            Conditions[frame.Conditions++] = entry;
        }

        internal unsafe bool TryRun(nint address, Frame frame, ReadOnlySpan<float> affinities)
        {
            if (address == 0 || !CompatibleLayout || frame.Buyers is < 1 or > MaxBuyers ||
                frame.Sellers is < 1 or > Seats || (uint)frame.Conditions > (uint)Conditions.Length ||
                frame.Cells < 1 || frame.Cells > affinities.Length) return false;
            frame.Deliveries = frame.Buyers + frame.Sellers;
            var run = (delegate* unmanaged[Cdecl]<Frame*, Buyer*, Seller*, float*, Condition*, Receipt*, Delivery*, int>)address;
            int count;
            var timer = KernelTelemetry.Begin();
            fixed (Buyer* buyers = Buyers)
            fixed (Seller* sellers = Sellers)
            fixed (float* scores = affinities)
            fixed (Condition* controls = Conditions)
            fixed (Receipt* receipts = Receipts)
            fixed (Delivery* deliveries = Deliveries)
                count = run(&frame, buyers, sellers, scores, controls, receipts, deliveries);
            if (!ValidOutput(frame, count))
            {
                KernelTelemetry.RecordFallback(KernelId.TradeSettlement, KernelFallbackReason.NativeError, timer, frame.Buyers);
                return false;
            }
            KernelTelemetry.RecordSuccess(KernelId.TradeSettlement, timer, frame.Buyers);
            return true;
        }

        private bool ValidOutput(Frame frame, int count)
        {
            if ((uint)count > (uint)frame.Deliveries) return false;
            int start = 0;
            for (int i = 0; i < frame.Buyers; i++)
            {
                ref readonly var row = ref Receipts[i];
                if (row.DeliveryEnd < start || row.DeliveryEnd > count || !float.IsFinite(row.Grey)) return false;
                start = row.DeliveryEnd;
            }
            if (start != count) return false;
            for (int i = 0; i < count; i++)
            {
                ref readonly var sale = ref Deliveries[i];
                if ((uint)sale.Seat >= (uint)frame.Sellers || !float.IsFinite(sale.Volume) ||
                    sale.Volume <= .0001f || !float.IsFinite(sale.Cut)) return false;
            }
            return true;
        }
    }
}
