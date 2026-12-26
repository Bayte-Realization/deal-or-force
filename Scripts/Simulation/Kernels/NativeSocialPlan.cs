// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using static DealOrForce.Simulation.SocialMemory;

namespace DealOrForce.Simulation.Kernels;

/// <summary>Buffers belong to one campaign. Audience slices contain complete
/// visits on the history path or slots in the day's Due list on the v1 path.</summary>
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

    private static uint MovementFlags(MovementState m, int audience)
    {
        return m is null ? 0u : (m.RecognisedBy.Contains(audience) ? 8u : 0u)
            | (m.DesignatedBy.Contains(audience) ? 16u : 0u);
    }

    // Reading the opinion catalog stays on the managed side. The original
    // traversal order determines rounding and belongs to the relationship.
    private static Edge PackEdge(Campaign c, DiplomaticRelation r, int a, int b, MovementState left, MovementState right)
    {
        float sum = 0;
        for (int j = 0; j < r.Reasons.Count; j++)
            sum += OpinionSystem.Weight(c, r.Reasons[j]);
        uint flags = r.Stance == DiplomaticStance.Allied ? 1u : r.Stance == DiplomaticStance.AtWar ? 2u : 0u;
        if (r.TradeAgreement) flags |= 4;
        flags |= MovementFlags(right, a) | (MovementFlags(left, b) << 2);
        return new Edge { A = a, B = b, Reasons = sum, Flags = flags };
    }

    private void Pack(Campaign c, List<DueRelation> due, int from, int to)
    {
        for (int i = from; i < to; i++)
        {
            var item = due[i];
            _edges[i] = PackEdge(c, item.Relation, item.A.Id, item.B.Id, item.A.Movement, item.B.Movement);
        }
    }

    // Consecutive days differ by just a handful of countries and edges.
    // Leave room for drift without doubling every large packed array.
    private static int Capacity(int count) => count + Math.Max(16, count / 8);

    private bool PrepareCountries(Campaign campaign, int n, DenseIntTable<Nation> byId = null,
        Dictionary<string, Nation> subjects = null)
    {
        if (_countries.Length < n)
        {
            var size = Capacity(n);
            _countries = new Country[size];
            _rows = new Range[size];
            _order = new int[size];
            _audiences = new Nation[size];
        }
        if (byId is not null && _alive.Length < n)
        {
            _alive = new bool[_countries.Length];
            _movements = new MovementState[_countries.Length];
        }
        if (subjects is not null && _keys.Length < n) _keys = new string[_countries.Length];
        for (int i = 0; i < n; i++)
        {
            var nation = campaign.Nations[i];
            if (nation.Id != i || byId is not null && byId.GetOrDefault(i) != nation) return false;
            _audiences[i] = nation;
            if (byId is not null)
            {
                var movement = _movements[i] = nation.Movement;
                _alive[i] = nation.Population > 0 || movement is { Dissolved: false };
                if (!_alive[i]) continue;
                if (subjects is not null)
                {
                    var key = _keys[i] = SocialMemory.NationKey(nation);
                    if (!subjects.TryGetValue(key, out var owner) || owner != nation) _review = 0;
                }
            }
            var ideology = PoliticsCore.IdeologyOf(nation);
            if (ideology is null) return false;
            _countries[i] = new Country { Economy = ideology.Economic, Authority = ideology.Authority,
                Living = nation.StandardOfLiving, Notoriety = nation.Notoriety };
        }
        return true;
    }

    internal unsafe bool TryPlan(Campaign campaign, List<DueRelation> due, RelationReviewResult[] targets)
    {
        Count = 0;
        _review = 0;
        var n = campaign.Nations.Count;
        var m = due.Count;
        if (!NativeKernelsLoader.EnableSocialPlan || n is < 1 or > 1048576 ||
            m is < 256 or > 4194304 || m < n / 2 || targets.Length < m ||
            !NativeKernelsLoader.HasCapability(NativeKernelsLoader.CapSocialPlan)) return false;
        const KernelId id = KernelId.SocialPlan;
        var pack = KernelTelemetry.Begin();
        if (!PrepareCountries(campaign, n))
        {
            KernelTelemetry.RecordFallback(id, KernelFallbackReason.InvalidArgs, pack, m);
            return false;
        }
        if (_edges.Length < m) _edges = new Edge[Math.Max(m, _edges.Length * 2)];
        if (_work.Length < m * 2) _work = new int[Math.Max(m * 2, _work.Length * 2)];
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
