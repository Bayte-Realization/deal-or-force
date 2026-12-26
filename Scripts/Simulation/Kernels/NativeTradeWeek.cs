// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation.Kernels;

/// <summary>Optional quote selection and affinity exports. Both calls borrow
/// numeric storage for one synchronous worker range. No native world handle.</summary>
internal static class NativeTradeWeek
{
    internal const int Seats = 24;
    // Keep an explicit opt-out from all native trade authoritative. The
    // earlier mobile arena remains available when the new exports are absent.
    internal static bool Enabled { get; set; } =
        Environment.GetEnvironmentVariable("DOF_NATIVE_TRADE")?.ToLowerInvariant() is not ("0" or "false") &&
        Environment.GetEnvironmentVariable("DOF_NATIVE_TRADE_WEEK")?.ToLowerInvariant() switch
        {
            "1" or "true" => true,
            "0" or "false" => false,
            _ => OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture == Architecture.X64
        };

    internal static bool TryOffers(out nint address) => Resolve("dof_trade_offers_v1", out address);
    internal static bool TryAffinity(out nint address) => Resolve("dof_trade_affinity_slice_v1", out address);

    private static bool Resolve(string symbol, out nint address)
    {
        address = 0;
        return Enabled && CompatibleLayout &&
            NativeKernelsLoader.TryOptionalExport(NativeKernelsLoader.CapAbiV1Base, symbol, out address);
    }

    internal static unsafe bool CompatibleLayout =>
        sizeof(Offer) == 36 && sizeof(OrderBook) == 212 && sizeof(Endpoint) == 16 && sizeof(Frame) == 36;

    [StructLayout(LayoutKind.Sequential)]
    internal struct Offer
    {
        public int Nation;
        public float Production, Demand, ExportAccess, ImportAccess, Ceiling;
        public float Reserve, ImportLimit, Priority;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Seller
    {
        public int Nation;
        public float Capacity;
    }

    [InlineArray(Seats)]
    internal struct SellerList { private Seller _first; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct OrderBook
    {
        public SellerList Sellers;
        public int SellerCount, BuyerCount;
        public float Surplus, Pool, Ration;

        internal unsafe bool TryFill(nint address, ReadOnlySpan<Offer> offers, Span<int> buyers, Span<float> keys)
        {
            if (address == 0 || !CompatibleLayout || offers.IsEmpty) return false;
            int capacity = Math.Min(buyers.Length, keys.Length);
            if (capacity < offers.Length) return false;
            var run = (delegate* unmanaged[Cdecl]<Offer*, int, int*, float*, int, OrderBook*, int>)address;
            var timer = KernelTelemetry.Begin();
            OrderBook result = default;
            int status;
            fixed (Offer* input = offers)
            fixed (int* ids = buyers)
            fixed (float* weights = keys)
                status = run(input, offers.Length, ids, weights, capacity, &result);
            if (status != 0 || (uint)result.SellerCount > Seats || (uint)result.BuyerCount > (uint)offers.Length)
            {
                KernelTelemetry.RecordFallback(KernelId.TradeOffers, KernelFallbackReason.NativeError, timer, offers.Length);
                return false;
            }
            KernelTelemetry.RecordSuccess(KernelId.TradeOffers, timer, offers.Length);
            this = result;
            return true;
        }
    }

    internal const byte Blocked = 1, Border = 2, Allied = 4, Rival = 8, Unused = 16;

    [StructLayout(LayoutKind.Sequential)]
    internal struct Endpoint
    {
        public int Slot;
        public float Reach;
        public ulong Customs;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Frame
    {
        internal int Rows, Columns, DistanceStride, DistanceLength, FlagLength, ScoreLength;
        internal float Inside, Outside, HalfReach;
    }

    internal readonly ref struct AffinitySlice
    {
        internal ReadOnlySpan<Endpoint> Buyers { get; init; }
        internal ReadOnlySpan<Endpoint> Sellers { get; init; }
        internal ReadOnlySpan<float> Distances { get; init; }
        internal int DistanceStride { get; init; }
        internal ReadOnlySpan<byte> Flags { get; init; }
        internal Span<float> Scores { get; init; }
        internal float Inside { get; init; }
        internal float Outside { get; init; }
        internal float HalfReach { get; init; }

        internal unsafe bool TryScore(nint address)
        {
            if (address == 0 || !CompatibleLayout) return false;
            var frame = new Frame
            {
                Rows = Buyers.Length, Columns = Sellers.Length, DistanceStride = DistanceStride,
                DistanceLength = Distances.Length, FlagLength = Flags.Length, ScoreLength = Scores.Length,
                Inside = Inside, Outside = Outside, HalfReach = HalfReach
            };
            var run = (delegate* unmanaged[Cdecl]<Frame*, Endpoint*, Endpoint*, float*, byte*, float*, int>)address;
            var timer = KernelTelemetry.Begin();
            int status;
            fixed (Endpoint* buyers = Buyers)
            fixed (Endpoint* sellers = Sellers)
            fixed (float* distances = Distances)
            fixed (byte* flags = Flags)
            fixed (float* scores = Scores)
                status = run(&frame, buyers, sellers, distances, flags, scores);
            const KernelId kernel = KernelId.TradeComputeAffinity;
            if (status != 0)
            {
                KernelTelemetry.RecordFallback(kernel, KernelFallbackReason.NativeError, timer, Scores.Length);
                return false;
            }
            KernelTelemetry.RecordSuccess(kernel, timer, Scores.Length);
            return true;
        }
    }
}
