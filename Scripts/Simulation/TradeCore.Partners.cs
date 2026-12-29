// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using DealOrForce.Simulation.Kernels;

namespace DealOrForce.Simulation;

public static partial class TradeNetwork
{
    /// <summary>Compact buyer and seller slots for the current routing pass.
    /// The masks only rule out pairs that cannot meet on any order book.
    /// Catalogues above 64 goods can cause extra checks, never missed trades.</summary>
    private sealed class PartnerGrid
    {
        private ulong[] _wanted = Array.Empty<ulong>();
        private ulong[] _offered = Array.Empty<ulong>();
        private NativeTradeWeek.Endpoint[] _buyers = Array.Empty<NativeTradeWeek.Endpoint>();
        private NativeTradeWeek.Endpoint[] _sellers = Array.Empty<NativeTradeWeek.Endpoint>();
        private byte[] _flags = Array.Empty<byte>();
        private ulong[] _conditions = Array.Empty<ulong>();
        internal int SettlementRows { get; private set; }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal ulong Conditions(int row) => _conditions[row];

        internal void Index(TradeWorkspace work, int goods, int buyers)
        {
            SettlementRows = 0;
            Reset(ref _wanted, buyers);
            Reset(ref _offered, work.UniqueSellers.Count);
            for (int i = 0; i < goods; i++)
            {
                var book = work.CommodityBuffers[i];
                if (book.Buyers == 0 || book.SellerIds.Count == 0) continue;
                ulong bit = 1UL << (i & 63);
                foreach (int id in book.SellerIds) Mark(_offered, work.SellerSlots, id, bit);
                for (int b = 0; b < book.Buyers; b++) Mark(_wanted, work.BuyerSlots, book.BuyerIds[b], bit);
            }
        }

        private static void Reset(ref ulong[] masks, int count)
        {
            if (masks.Length < count) masks = new ulong[count + 16];
            else Array.Clear(masks, 0, count);
        }

        private static void Mark(ulong[] masks, int[] slots, int id, ulong bit)
        {
            if ((uint)id >= (uint)slots.Length) return;
            int slot = slots[id];
            if (slot >= 0) masks[slot] |= bit;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool CanMeet(int buyer, int seller) => (_wanted[buyer] & _offered[seller]) != 0;

        internal nint Prepare(TradeWorkspace work, int buyers)
        {
            if (!NativeTradeWeek.TryAffinity(out var run)) return 0;
            int sellers = work.AffinityStride;
            int pairs = buyers * sellers;
            if (work.CustomsUnionOverflow || work.DistanceTable is null || pairs < 256 || pairs > 1 << 22) return 0;
            const KernelId kernel = KernelId.TradeComputeAffinity;
            var timer = KernelTelemetry.Begin();
            if (_buyers.Length < buyers) _buyers = new NativeTradeWeek.Endpoint[buyers + 16];
            if (_sellers.Length < sellers) _sellers = new NativeTradeWeek.Endpoint[sellers + 16];
            if (_flags.Length < pairs) _flags = new byte[TradeWorkspace.PairCapacity(pairs, minimumSpare: 1024)];
            for (int b = 0; b < buyers; b++)
                if (!Describe(work, work.ActiveBuyers[b], out _buyers[b])) run = 0;
            for (int s = 0; s < sellers; s++)
                if (!Describe(work, work.UniqueSellers[s], out _sellers[s])) run = 0;
            KernelTelemetry.EndPack(kernel, timer);
            if (run != 0 && BuyerTraceSink is null) PrepareConditions(work, buyers);
            return run;
        }

        // The treaty set was fixed at the start of this week. Keep references
        // in PairTerms so a resumed range still reads the actual cuts by good.
        // Columns sharing a bit require an extra lookup, never a missed rule.
        private void PrepareConditions(TradeWorkspace work, int buyers)
        {
            if (!NativeTradeSettlement.TryEntry(out _)) return;
            var timer = KernelTelemetry.Begin();
            Reset(ref _conditions, buyers);
            SettlementRows = buyers;
            foreach (long key in work.PairTerms.Keys)
            {
                int left = (int)(key >> 32);
                int right = unchecked((int)key);
                MarkTreaty(work, left, right);
                MarkTreaty(work, right, left);
            }
            KernelTelemetry.EndPack(KernelId.TradeSettlement, timer);
        }

        private void MarkTreaty(TradeWorkspace work, int buyer, int seller)
        {
            if ((uint)buyer >= (uint)work.BuyerSlots.Length || (uint)seller >= (uint)work.SellerSlots.Length) return;
            int row = work.BuyerSlots[buyer];
            int column = work.SellerSlots[seller];
            if (row >= 0 && column >= 0) _conditions[row] |= 1UL << (column & 63);
        }

        private static bool Describe(TradeWorkspace work, int id, out NativeTradeWeek.Endpoint endpoint)
        {
            endpoint = default;
            if ((uint)id >= (uint)work.DistanceSlots.Length || work.NationByIdDense[id] is null) return false;
            int slot = work.DistanceSlots[id];
            if ((uint)slot >= (uint)work.DistanceSlotCount) return false;
            endpoint.Slot = slot;
            endpoint.Customs = work.CustomsUnionMaskById[id];
            float reach = work.TransportReachById[id];
            endpoint.Reach = reach >= 0f ? reach : .5f;
            return true;
        }

        internal bool TryFill(Campaign campaign, TradeWorkspace work, Range rows, nint run)
        {
            if (run == 0) return false;
            int first = rows.Start.Value;
            int length = rows.End.Value - first;
            int stride = work.AffinityStride;
            int offset = first * stride;
            int count = length * stride;
            var timer = KernelTelemetry.Begin();
            PackRelations(campaign, work, first, first + length);
            var slice = new NativeTradeWeek.AffinitySlice
            {
                Buyers = _buyers.AsSpan(first, length), Sellers = _sellers.AsSpan(0, stride),
                Distances = work.DistanceTable, DistanceStride = work.DistanceTableStride,
                Flags = _flags.AsSpan(offset, count), Scores = work.AffinityValues.AsSpan(offset, count),
                Inside = campaign.Defines.CustomsUnionInsideTrade,
                Outside = campaign.Defines.CustomsUnionOutsideTrade, HalfReach = HalfReachKilometres
            };
            KernelTelemetry.EndPack(KernelId.TradeComputeAffinity, timer);
            return slice.TryScore(run);
        }

        // Every worker fills and pins disjoint rows. Read live diplomacy and
        // borders here, after the last possible pause for this range.
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        private void PackRelations(Campaign campaign, TradeWorkspace work, int first, int end)
        {
            var sellers = work.UniqueSellers;
            var nations = work.NationByIdDense;
            var scores = work.AffinityValues;
            int stride = work.AffinityStride;
            for (int b = first; b < end; b++)
            {
                int buyer = work.ActiveBuyers[b];
                int map = nations[buyer].MapIndex;
                var neighbours = CampaignDiplomacy.Neighbours(campaign, map);
                int row = b * stride;
                for (int s = 0; s < stride; s++)
                {
                    int seller = sellers[s];
                    int cell = row + s;
                    if (buyer == seller || !CanMeet(b, s))
                    {
                        _flags[cell] = NativeTradeWeek.Unused;
                        continue;
                    }
                    var relation = CampaignDiplomacy.Peek(campaign, buyer, seller);
                    byte flags = Policy(relation);
                    if (flags == NativeTradeWeek.Blocked)
                    {
                        if (SettlementRows != 0) _conditions[b] |= 1UL << (s & 63);
                    }
                    else if (HasBorder(campaign, neighbours, map, nations[seller].MapIndex))
                        flags |= NativeTradeWeek.Border;
                    _flags[cell] = flags;
                    scores[cell] = relation?.Opinion ?? 0f;
                }
            }
        }

        private static byte Policy(DiplomaticRelation relation)
        {
            if (relation is null) return 0;
            if (relation.EmbargoByA || relation.EmbargoByB) return NativeTradeWeek.Blocked;
            return relation.Stance switch
            {
                DiplomaticStance.AtWar => NativeTradeWeek.Blocked,
                DiplomaticStance.Allied => NativeTradeWeek.Allied,
                DiplomaticStance.Rival => NativeTradeWeek.Rival,
                _ => 0
            };
        }
    }

    private static bool HasBorder(Campaign c, IReadOnlyCollection<int> neighbours, int map, int other) =>
        neighbours is HashSet<int> set ? set.Contains(other) :
            neighbours.Count > 0 && CampaignDiplomacy.SharesLandBorder(c, map, other);
}
