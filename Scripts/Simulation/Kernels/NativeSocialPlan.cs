// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using static DealOrForce.Simulation.SocialMemory;

namespace DealOrForce.Simulation.Kernels;

/// <summary>Buffers belong to one campaign. Only the ordered slices survive
/// until the audience stage. They contain slots into the same day's Due list.</summary>
internal sealed partial class NativeSocialPlan
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Country
    {
        internal float Economy, Authority, Living, Notoriety;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Edge
    {
        internal int A, B;
        internal float Reasons;
        internal uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Range
    {
        internal int Start, End;
    }

    [LibraryImport(NativeKernelsLoader.LibraryName)]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe partial int dof_social_plan_v1(Country* countries, int slots,
        Edge* pairs, int count, float weight, Range* rows, int* order, int* work, RelationReviewResult* targets);

    private Country[] _countries = Array.Empty<Country>();
    private Edge[] _edges = Array.Empty<Edge>();
    private Range[] _rows = Array.Empty<Range>();
    private int[] _order = Array.Empty<int>();
    private int[] _work = Array.Empty<int>();
    private Nation[] _audiences = Array.Empty<Nation>();
    internal int Count { get; private set; }
    internal Nation AudienceAt(int i) => _audiences[_order[i]];
    internal ReadOnlySpan<int> WorkAt(int i)
    {
        var row = _rows[_order[i]];
        return _work.AsSpan(row.Start, row.End - row.Start);
    }

    private static uint MovementFlags(Nation subject, int audience)
    {
        var m = subject.Movement;
        return m is null ? 0u : (m.RecognisedBy.Contains(audience) ? 8u : 0u)
            | (m.DesignatedBy.Contains(audience) ? 16u : 0u);
    }

    // Reading the opinion catalog stays on the managed side. The original
    // traversal order determines rounding and belongs to the relationship.
    private void Pack(Campaign c, List<DueRelation> due, int from, int to)
    {
        for (int i = from; i < to; i++)
        {
            var item = due[i];
            var r = item.Relation;
            float sum = 0;
            for (int j = 0; j < r.Reasons.Count; j++)
                sum += OpinionSystem.Weight(c, r.Reasons[j]);
            uint flags = r.Stance == DiplomaticStance.Allied ? 1u : r.Stance == DiplomaticStance.AtWar ? 2u : 0u;
            if (r.TradeAgreement) flags |= 4;
            flags |= MovementFlags(item.B, item.A.Id) | (MovementFlags(item.A, item.B.Id) << 2);
            _edges[i] = new Edge { A = item.A.Id, B = item.B.Id, Reasons = sum, Flags = flags };
        }
    }

    internal unsafe bool TryPlan(Campaign campaign, List<DueRelation> due, RelationReviewResult[] targets)
    {
        Count = 0;
        var n = campaign.Nations.Count;
        var m = due.Count;
        if (!NativeKernelsLoader.EnableSocialPlan || n is < 1 or > 1048576 ||
            m is < 256 or > 4194304 || m < n / 2 || targets.Length < m ||
            !NativeKernelsLoader.HasCapability(NativeKernelsLoader.CapSocialPlan)) return false;
        const KernelId id = KernelId.SocialPlan;
        var pack = KernelTelemetry.Begin();
        for (int i = 0; i < n; i++)
        {
            if (campaign.Nations[i].Id == i) continue;
            KernelTelemetry.RecordFallback(id, KernelFallbackReason.InvalidArgs, pack, m);
            return false;
        }
        if (_countries.Length < n)
        {
            var size = Math.Max(n, _countries.Length * 2);
            _countries = new Country[size];
            _rows = new Range[size];
            _order = new int[size];
            _audiences = new Nation[size];
        }
        for (int i = 0; i < n; i++)
        {
            var nation = campaign.Nations[i];
            var ideology = PoliticsCore.IdeologyOf(nation);
            if (ideology is null)
            {
                KernelTelemetry.RecordFallback(id, KernelFallbackReason.InvalidArgs, pack, m);
                return false;
            }
            _audiences[i] = nation;
            _countries[i] = new Country { Economy = ideology.Economic, Authority = ideology.Authority,
                Living = nation.StandardOfLiving, Notoriety = nation.Notoriety };
        }
        if (_edges.Length < m)
        {
            int size = Math.Max(m, _edges.Length * 2);
            _edges = new Edge[size];
            _work = new int[size * 2];
        }
        DeterministicParallel.ForRange(campaign, 0, m, (from, to) => Pack(campaign, due, from, to));
        KernelTelemetry.EndPack(id, pack);
        var t = KernelTelemetry.Begin();
        int active;
        fixed (Country* countries = _countries)
        fixed (Edge* edges = _edges)
        fixed (Range* rows = _rows)
        fixed (int* order = _order, work = _work)
        fixed (RelationReviewResult* output = targets)
            active = dof_social_plan_v1(countries, n, edges, m, campaign.Defines.IdeologyOpinionWeight,
                rows, order, work, output);
        if (active <= 0 || active > n)
        {
            KernelTelemetry.RecordFallback(id, KernelFallbackReason.NativeError, t, m);
            return false;
        }
        Count = active;
        KernelTelemetry.RecordSuccess(id, t, m);
        return true;
    }
}
