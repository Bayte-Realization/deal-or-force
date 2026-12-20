// SPDX-License-Identifier: GPL-3.0-only
#nullable enable
using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation.Kernels;

/// <summary>
/// Persistent native trade clearing / distance / partner-affinity arena (<c>DofTradeArena*</c>)
/// bound per <see cref="Campaign"/>.
/// </summary>
public sealed partial class NativeTradeArena
{
    private sealed class SafeTradeHandle : SafeHandle
    {
        public SafeTradeHandle() : base(IntPtr.Zero, ownsHandle: true) { }
        public override bool IsInvalid => handle == IntPtr.Zero;
        public void Init(IntPtr ptr) => SetHandle(ptr);
        protected override bool ReleaseHandle()
        {
            if (handle != IntPtr.Zero) dof_trade_destroy_v1(handle);
            handle = IntPtr.Zero;
            return true;
        }
    }

    private static readonly ConditionalWeakTable<Campaign, NativeTradeArena> Cache = new();
    private readonly SafeTradeHandle _handle;
    private readonly object _gate = new();

    private NativeTradeArena(SafeTradeHandle handle) => _handle = handle;

    ~NativeTradeArena() => _handle.Dispose();

    [LibraryImport(NativeKernelsLoader.LibraryName)]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static partial IntPtr dof_trade_create_v1(uint maxSlots);

    [LibraryImport(NativeKernelsLoader.LibraryName)]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static partial void dof_trade_destroy_v1(IntPtr arena);

    [LibraryImport(NativeKernelsLoader.LibraryName)]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe partial int dof_trade_update_distances_v1(
        IntPtr arena,
        int* nationIds,
        float* lats,
        float* lons,
        uint nationCount,
        int* dirtyIndices,
        uint dirtyCount,
        uint fullRebuild,
        uint stride,
        float* outDistTable,
        uint outDistLen);

    [LibraryImport(NativeKernelsLoader.LibraryName)]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe partial int dof_trade_compute_affinity_v1(
        IntPtr arena,
        int* buyerIds,
        ushort* buyerMapIdx,
        float* buyerReach,
        uint buyerCount,
        int* sellerIds,
        ushort* sellerMapIdx,
        float* sellerReach,
        uint sellerCount,
        float* distTable,
        uint distStride,
        uint distNationCount,
        float* pairOpinion,
        byte* pairStance,
        byte* pairFlags,
        uint pairStride,
        float halfReachKm,
        float customsInside,
        float customsOutside,
        float* outAffinity,
        uint outStride);

    [LibraryImport(NativeKernelsLoader.LibraryName)]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe partial int dof_trade_route_matrix_batch_v1(
        float* affinityMatrix,
        uint affinityLen,
        uint affinityStride,
        uint buyerCount,
        int* buyerAffinityRow,
        float* buyerDeficit,
        float* buyerMaxPrice,
        uint sellerCount,
        int* sellerAffinityCol,
        float* sellerCap,
        float* sellerPrices,
        uint sellersPerGood,
        float* outBuyerBought,
        int* outRouteBuyer,
        int* outRouteSeller,
        float* outRouteVolume,
        uint outRouteCapacity,
        uint* outRouteCount);

    public static NativeTradeArena? ForCampaign(Campaign? campaign, int maxSlots = 4096)
    {
        if (campaign is null || !NativeKernelsLoader.IsAvailable) return null;
        if (Cache.TryGetValue(campaign, out var existing)) return existing;

        var ptr = dof_trade_create_v1((uint)Math.Clamp(maxSlots, 64, 65536));
        if (ptr == IntPtr.Zero) return null;

        var sh = new SafeTradeHandle();
        sh.Init(ptr);
        var created = new NativeTradeArena(sh);
        lock (Cache)
        {
            if (Cache.TryGetValue(campaign, out existing))
            {
                sh.Dispose();
                return existing;
            }
            Cache.Add(campaign, created);
            return created;
        }
    }

    public unsafe bool TryUpdateDistances(
        ReadOnlySpan<int> nationIds,
        ReadOnlySpan<float> lats,
        ReadOnlySpan<float> lons,
        ReadOnlySpan<int> dirtyIndices,
        bool fullRebuild,
        int stride,
        Span<float> outDistTable)
    {
        if (!NativeKernelsLoader.IsAvailable || _handle.IsInvalid)
        {
            KernelTelemetry.RecordFallback(KernelId.TradeUpdateDistances, KernelFallbackReason.NoCapability, 0, nationIds.Length);
            return false;
        }
        if (nationIds.Length != lats.Length || nationIds.Length != lons.Length)
        {
            KernelTelemetry.RecordFallback(KernelId.TradeUpdateDistances, KernelFallbackReason.InvalidArgs, 0, nationIds.Length);
            return false;
        }

        var t0 = KernelTelemetry.Begin();
        lock (_gate)
        {
            fixed (int* pIds = nationIds)
            fixed (float* pLat = lats)
            fixed (float* pLon = lons)
            fixed (int* pDirty = dirtyIndices)
            fixed (float* pOut = outDistTable)
            {
                var ok = dof_trade_update_distances_v1(
                    _handle.DangerousGetHandle(),
                    pIds, pLat, pLon, (uint)nationIds.Length,
                    pDirty, (uint)dirtyIndices.Length,
                    fullRebuild ? 1u : 0u, (uint)stride,
                    pOut, (uint)outDistTable.Length) == 0;
                if (ok) KernelTelemetry.RecordSuccess(KernelId.TradeUpdateDistances, t0, nationIds.Length);
                else KernelTelemetry.RecordFallback(KernelId.TradeUpdateDistances, KernelFallbackReason.NativeError, t0, nationIds.Length);
                return ok;
            }
        }
    }

    /// <summary>
    /// Computes buyer x seller affinity scores in C# IEEE-754 parity mode.
    /// <paramref name="pairFlags"/>: bit 0 = has_relation, bit 1 = blocked (writes -1),
    /// bit 2 = shared_customs_union, bit 3 = buyer_has_customs_union, bit 4 = shares_land_border,
    /// bit 5 = self pair (writes 0).
    /// Missing distance entries default to 12000 km.
    /// </summary>
    public unsafe bool TryComputeAffinity(
        ReadOnlySpan<int> buyerIds,
        ReadOnlySpan<ushort> buyerMapIdx,
        ReadOnlySpan<float> buyerReach,
        ReadOnlySpan<int> sellerIds,
        ReadOnlySpan<ushort> sellerMapIdx,
        ReadOnlySpan<float> sellerReach,
        ReadOnlySpan<float> distTable,
        int distStride,
        int distNationCount,
        ReadOnlySpan<float> pairOpinion,
        ReadOnlySpan<byte> pairStance,
        ReadOnlySpan<byte> pairFlags,
        int pairStride,
        float halfReachKm,
        float customsInside,
        float customsOutside,
        Span<float> outAffinity,
        int outStride)
    {
        int buyers = buyerIds.Length, sellers = sellerIds.Length;
        long elems = (long)buyers * sellers;
        if (!NativeKernelsLoader.IsAvailable || _handle.IsInvalid)
        {
            KernelTelemetry.RecordFallback(KernelId.TradeComputeAffinity, KernelFallbackReason.NoCapability, 0, elems);
            return false;
        }

        // Rust borrows whole rows, including the padding after the last seller.
        // A missing distance table is supported and uses the default distance.
        long pairs = (long)buyers * pairStride;
        long output = (long)buyers * outStride;
        long distances = distTable.IsEmpty ? 0 : (long)distNationCount * distStride;
        if (buyerMapIdx.Length < buyers || buyerReach.Length < buyers ||
            sellerMapIdx.Length < sellers || sellerReach.Length < sellers ||
            distStride < 0 || distNationCount < 0 || pairStride < 0 || outStride < 0 ||
            (!distTable.IsEmpty && distStride < distNationCount) || distances > distTable.Length ||
            (buyers > 0 && (pairStride < sellers || outStride < sellers)) ||
            pairs > pairOpinion.Length || pairs > pairStance.Length || pairs > pairFlags.Length ||
            output > outAffinity.Length || outAffinity.IsEmpty)
        {
            KernelTelemetry.RecordFallback(KernelId.TradeComputeAffinity, KernelFallbackReason.InvalidArgs, 0, elems);
            return false;
        }

        // Check the bytes actually borrowed, not the unused tails of pooled arrays.
        // Only the output needs to be disjoint. Inputs may share read-only storage.
        static bool ValidInput<T>(T* data, int length, float* dst, ulong dstBytes) where T : unmanaged
        {
            if (data == null) return length == 0;
            ulong src = (ulong)data, target = (ulong)dst;
            ulong bytes = (ulong)length * (uint)sizeof(T);
            if (src % (uint)sizeof(T) != 0 || bytes > (ulong)nint.MaxValue) return false;
            if (bytes == 0 || dstBytes == 0) return true;
            return src < target ? target - src >= bytes : src - target >= dstBytes;
        }

        var t0 = KernelTelemetry.Begin();
        lock (_gate)
        {
            fixed (int* pBi = buyerIds)
            fixed (ushort* pBm = buyerMapIdx)
            fixed (float* pBr = buyerReach)
            fixed (int* pSi = sellerIds)
            fixed (ushort* pSm = sellerMapIdx)
            fixed (float* pSr = sellerReach)
            fixed (float* pDist = distTable)
            fixed (float* pOp = pairOpinion)
            fixed (byte* pSt = pairStance)
            fixed (byte* pFl = pairFlags)
            fixed (float* pOut = outAffinity)
            {
                ulong bytes = (ulong)output * sizeof(float);
                if (pOut == null || (ulong)pOut % sizeof(float) != 0 || bytes > (ulong)nint.MaxValue ||
                    !ValidInput(pBi, buyers, pOut, bytes) || !ValidInput(pBm, buyers, pOut, bytes) ||
                    !ValidInput(pBr, buyers, pOut, bytes) || !ValidInput(pSi, sellers, pOut, bytes) ||
                    !ValidInput(pSm, sellers, pOut, bytes) || !ValidInput(pSr, sellers, pOut, bytes) ||
                    !ValidInput(pDist, (int)distances, pOut, bytes) ||
                    !ValidInput(pOp, (int)pairs, pOut, bytes) || !ValidInput(pSt, (int)pairs, pOut, bytes) ||
                    !ValidInput(pFl, (int)pairs, pOut, bytes))
                {
                    KernelTelemetry.RecordFallback(KernelId.TradeComputeAffinity, KernelFallbackReason.InvalidArgs, 0, elems);
                    return false;
                }
                var ok = dof_trade_compute_affinity_v1(
                    _handle.DangerousGetHandle(),
                    pBi, pBm, pBr, (uint)buyerIds.Length,
                    pSi, pSm, pSr, (uint)sellerIds.Length,
                    pDist, (uint)distStride, (uint)distNationCount,
                    pOp, pSt, pFl, (uint)pairStride,
                    halfReachKm, customsInside, customsOutside,
                    pOut, (uint)outStride) == 0;
                GC.KeepAlive(this); // The arena's finalizer owns the raw handle.
                if (ok) KernelTelemetry.RecordSuccess(KernelId.TradeComputeAffinity, t0, elems);
                else KernelTelemetry.RecordFallback(KernelId.TradeComputeAffinity, KernelFallbackReason.NativeError, t0, elems);
                return ok;
            }
        }
    }

    /// <summary>Batched top-K deterministic trade route clearing with managed IEEE-754 parity fallback.</summary>
    public static bool RouteMatrixBatch(
        ReadOnlySpan<float> affinityMatrix,
        int affinityStride,
        ReadOnlySpan<int> buyerAffinityRow,
        ReadOnlySpan<int> sellerAffinityCol,
        Span<float> buyerDeficit,
        ReadOnlySpan<float> buyerMaxPrice,
        Span<float> sellerCap,
        ReadOnlySpan<float> sellerPrices,
        int sellersPerGood,
        Span<float> outBuyerBought,
        Span<int> outRouteBuyer,
        Span<int> outRouteSeller,
        Span<float> outRouteVolume,
        out int outRouteCount)
    {
        if (!NativeKernelsLoader.EnableWideMigrationDefault)
        {
            KernelTelemetry.RecordFallback(KernelId.TradeRouteMatrix, KernelFallbackReason.FlagDisabled, 0, buyerDeficit.Length);
        }
        else if (TryNativeRouteMatrixBatch(
                affinityMatrix, affinityStride, buyerAffinityRow, sellerAffinityCol,
                buyerDeficit, buyerMaxPrice, sellerCap, sellerPrices, sellersPerGood,
                outBuyerBought, outRouteBuyer, outRouteSeller, outRouteVolume, out outRouteCount))
        {
            return true;
        }
        ManagedRouteMatrixBatch(
            affinityMatrix, affinityStride, buyerAffinityRow, sellerAffinityCol,
            buyerDeficit, buyerMaxPrice, sellerCap, sellerPrices, sellersPerGood,
            outBuyerBought, outRouteBuyer, outRouteSeller, outRouteVolume, out outRouteCount);
        return false;
    }

    public static unsafe bool TryNativeRouteMatrixBatch(
        ReadOnlySpan<float> affinityMatrix,
        int affinityStride,
        ReadOnlySpan<int> buyerAffinityRow,
        ReadOnlySpan<int> sellerAffinityCol,
        Span<float> buyerDeficit,
        ReadOnlySpan<float> buyerMaxPrice,
        Span<float> sellerCap,
        ReadOnlySpan<float> sellerPrices,
        int sellersPerGood,
        Span<float> outBuyerBought,
        Span<int> outRouteBuyer,
        Span<int> outRouteSeller,
        Span<float> outRouteVolume,
        out int outRouteCount)
    {
        outRouteCount = 0;
        var bc = buyerDeficit.Length;
        var sc = sellerCap.Length;
        if (!NativeKernelsLoader.HasCapability(NativeKernelsLoader.CapWideMigration))
        {
            KernelTelemetry.RecordFallback(KernelId.TradeRouteMatrix, KernelFallbackReason.NoCapability, 0, bc);
            return false;
        }
        if (bc == 0 || sc == 0 || sellersPerGood <= 0)
        {
            outBuyerBought[..Math.Min(bc, outBuyerBought.Length)].Clear();
            KernelTelemetry.RecordSuccess(KernelId.TradeRouteMatrix, 0, 0);
            return true;
        }
        if (affinityStride <= 0 || buyerAffinityRow.Length < bc || buyerMaxPrice.Length < bc ||
            sellerAffinityCol.Length < sc || sellerPrices.Length < sc || outBuyerBought.Length < bc ||
            outRouteBuyer.Length != outRouteSeller.Length || outRouteBuyer.Length != outRouteVolume.Length)
        {
            KernelTelemetry.RecordFallback(KernelId.TradeRouteMatrix, KernelFallbackReason.InvalidArgs, 0, bc);
            return false;
        }

        uint count = 0;
        var t0 = KernelTelemetry.Begin();
        fixed (float* pAff = affinityMatrix)
        fixed (int* pBrow = buyerAffinityRow)
        fixed (float* pBdef = buyerDeficit)
        fixed (float* pBmax = buyerMaxPrice)
        fixed (int* pScol = sellerAffinityCol)
        fixed (float* pScap = sellerCap)
        fixed (float* pSp = sellerPrices)
        fixed (float* pBought = outBuyerBought)
        fixed (int* pRb = outRouteBuyer)
        fixed (int* pRs = outRouteSeller)
        fixed (float* pRv = outRouteVolume)
        {
            var status = dof_trade_route_matrix_batch_v1(
                pAff, (uint)affinityMatrix.Length, (uint)affinityStride,
                (uint)bc, pBrow, pBdef, pBmax,
                (uint)sc, pScol, pScap, pSp, (uint)sellersPerGood,
                pBought, pRb, pRs, pRv, (uint)outRouteBuyer.Length, &count);
            if (status != 0)
            {
                KernelTelemetry.RecordFallback(KernelId.TradeRouteMatrix, KernelFallbackReason.NativeError, t0, bc);
                return false;
            }
        }
        KernelTelemetry.RecordSuccess(KernelId.TradeRouteMatrix, t0, bc);
        outRouteCount = (int)count;
        return true;
    }

    public static void ManagedRouteMatrixBatch(
        ReadOnlySpan<float> affinityMatrix,
        int affinityStride,
        ReadOnlySpan<int> buyerAffinityRow,
        ReadOnlySpan<int> sellerAffinityCol,
        Span<float> buyerDeficit,
        ReadOnlySpan<float> buyerMaxPrice,
        Span<float> sellerCap,
        ReadOnlySpan<float> sellerPrices,
        int sellersPerGood,
        Span<float> outBuyerBought,
        Span<int> outRouteBuyer,
        Span<int> outRouteSeller,
        Span<float> outRouteVolume,
        out int outRouteCount)
    {
        var bc = buyerDeficit.Length;
        var sc = sellerCap.Length;
        outBuyerBought[..bc].Clear();
        outRouteCount = 0;
        if (bc == 0 || sc == 0 || sellersPerGood <= 0) return;

        var capK = Math.Min(sellersPerGood, sc);
        Span<int> seats = capK <= 64 ? stackalloc int[capK] : new int[capK];
        Span<float> scores = capK <= 64 ? stackalloc float[capK] : new float[capK];
        var routesWritten = 0;

        for (var bi = 0; bi < bc; bi++)
        {
            var def = buyerDeficit[bi];
            if (def <= 0.0001f) continue;
            var aRow = buyerAffinityRow[bi];
            if (aRow < 0) continue;
            var rowBase = aRow * affinityStride;
            if (rowBase + affinityStride > affinityMatrix.Length)
                throw new ArgumentException("Affinity matrix out of bounds.");

            var maxPrice = buyerMaxPrice[bi];
            var rLen = 0;
            for (var si = 0; si < sc; si++)
            {
                if (sellerCap[si] <= 0.0001f || sellerPrices[si] > maxPrice) continue;
                var aCol = sellerAffinityCol[si];
                if ((uint)aCol >= (uint)affinityStride) continue;
                var scVal = affinityMatrix[rowBase + aCol];
                if (scVal <= 0.0001f) continue;

                var pos = rLen;
                for (var idx = 0; idx < rLen; idx++)
                {
                    if (scVal > scores[idx] || (scVal == scores[idx] && si < seats[idx]))
                    {
                        pos = idx;
                        break;
                    }
                }
                if (rLen < capK)
                {
                    for (var mv = rLen; mv > pos; mv--) { seats[mv] = seats[mv - 1]; scores[mv] = scores[mv - 1]; }
                    seats[pos] = si;
                    scores[pos] = scVal;
                    rLen++;
                }
                else if (pos < capK)
                {
                    for (var mv = capK - 1; mv > pos; mv--) { seats[mv] = seats[mv - 1]; scores[mv] = scores[mv - 1]; }
                    seats[pos] = si;
                    scores[pos] = scVal;
                }
            }

            for (var r = 0; r < rLen; r++)
            {
                if (def <= 0.0001f) break;
                var si = seats[r];
                var cap = sellerCap[si];
                if (cap <= 0.0001f) continue;
                var take = def < cap ? def : cap;
                if (take <= 0.0001f) continue;
                sellerCap[si] = cap - take;
                def -= take;
                outBuyerBought[bi] += take;
                if (routesWritten < outRouteBuyer.Length)
                {
                    outRouteBuyer[routesWritten] = bi;
                    outRouteSeller[routesWritten] = si;
                    outRouteVolume[routesWritten] = take;
                }
                routesWritten++;
            }
            buyerDeficit[bi] = def;
        }
        outRouteCount = routesWritten;
    }
}
