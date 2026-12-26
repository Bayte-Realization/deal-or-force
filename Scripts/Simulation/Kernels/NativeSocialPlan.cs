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
    private readonly record struct Participant(int Id, MovementState Movement);

    private static Edge PackEdge(Campaign c, DiplomaticRelation r, Participant left, Participant right)
    {
        float sum = 0;
        for (int j = 0; j < r.Reasons.Count; j++)
            sum += OpinionSystem.Weight(c, r.Reasons[j]);
        uint flags = r.Stance == DiplomaticStance.Allied ? 1u : r.Stance == DiplomaticStance.AtWar ? 2u : 0u;
        if (r.TradeAgreement) flags |= 4;
        flags |= MovementFlags(right.Movement, left.Id) | (MovementFlags(left.Movement, right.Id) << 2);
        return new Edge { A = left.Id, B = right.Id, Reasons = sum, Flags = flags };
    }

    private void Pack(Campaign c, List<DueRelation> due, int from, int to)
    {
        for (int i = from; i < to; i++)
        {
            var item = due[i];
            _edges[i] = PackEdge(c, item.Relation, new(item.A.Id, item.A.Movement), new(item.B.Id, item.B.Movement));
        }
    }

    // Consecutive days differ by just a handful of countries and edges.
    // Leave room for drift without doubling every large packed array.
    private static int Capacity(int count) => count + Math.Max(16, count / 8);

    private static bool Supported(int countries, int pairs)
    {
        if (countries is < 1 or > 1048576) return false;
        return pairs >= Math.Max(256, countries / 2) && pairs <= 4194304;
    }

    private void ReserveCountries(int n, bool history, bool needKeys)
    {
        if (_countries.Length < n)
        {
            var size = Capacity(n);
            _countries = new Country[size];
            _rows = new Range[size];
            _order = new int[size];
            _audiences = new Nation[size];
        }
        if (history && _alive.Length < n)
        {
            _alive = new bool[_countries.Length];
            _movements = new MovementState[_countries.Length];
        }
        if (needKeys && _keys.Length < n) _keys = new string[_countries.Length];
    }

    private bool PrepareAudience(Nation nation, Dictionary<string, Nation> subjects)
    {
        int i = nation.Id;
        var movement = _movements[i] = nation.Movement;
        _alive[i] = nation.Population > 0 || movement is { Dissolved: false };
        if (!_alive[i]) return false;
        if (subjects is null) return true;
        var key = _keys[i] = SocialMemory.NationKey(nation);
        if (!subjects.TryGetValue(key, out var owner) || owner != nation) _review = 0;
        return true;
    }

    private bool PrepareCountries(Campaign campaign, int n, DenseIntTable<Nation> byId = null,
        Dictionary<string, Nation> subjects = null)
    {
        ReserveCountries(n, byId is not null, subjects is not null);
        for (int i = 0; i < n; i++)
        {
            var nation = campaign.Nations[i];
            if (nation.Id != i) return false;
            _audiences[i] = nation;
            if (byId is not null && byId.GetOrDefault(i) != nation) return false;
            if (byId is not null && !PrepareAudience(nation, subjects)) continue;
            var ideology = PoliticsCore.IdeologyOf(nation);
            if (ideology is null) return false;
            _countries[i] = new Country { Economy = ideology.Economic, Authority = ideology.Authority,
                Living = nation.StandardOfLiving, Notoriety = nation.Notoriety };
        }
        return true;
    }

    private void PackRelations(Campaign campaign, List<DueRelation> due)
    {
        int size = due.Count;
        if (_edges.Length < size) _edges = new Edge[Math.Max(size, _edges.Length * 2)];
        if (_work.Length < size * 2) _work = new int[Math.Max(size * 2, _work.Length * 2)];
        DeterministicParallel.ForRange(campaign, 0, size, (from, to) => Pack(campaign, due, from, to));
    }

    internal unsafe bool TryPlan(Campaign campaign, List<DueRelation> due, RelationReviewResult[] targets)
    {
        Count = 0;
        _review = 0;
        var n = campaign.Nations.Count;
        var m = due.Count;
        if (!NativeKernelsLoader.EnableSocialPlan || !Supported(n, m)) return false;
        if (targets.Length < m || !NativeKernelsLoader.HasCapability(NativeKernelsLoader.CapSocialPlan)) return false;
        const KernelId id = KernelId.SocialPlan;
        var pack = KernelTelemetry.Begin();
        if (!PrepareCountries(campaign, n))
        {
            KernelTelemetry.RecordFallback(id, KernelFallbackReason.InvalidArgs, pack, m);
            return false;
        }
        PackRelations(campaign, due);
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
