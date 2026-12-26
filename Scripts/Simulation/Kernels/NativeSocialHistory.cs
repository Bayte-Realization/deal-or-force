// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation.Kernels;

public static partial class NativeKernelsLoader
{
    internal static bool EnableSocialHistory { get; set; } = ReadEnvFlag("DOF_NATIVE_SOCIAL_HISTORY", true);
    internal static bool EnableSocialImages { get; set; } = ReadEnvFlag("DOF_NATIVE_SOCIAL_IMAGES", true);

    // Optional on a v1 library. Resolve only on the already validated module.
    internal static bool TrySocialHistoryPlan(out nint plan)
    {
        plan = 0;
        return EnableSocialPlan && EnableSocialHistory &&
            TryOptionalExport(CapSocialPlan, "dof_social_history_plan_v1", out plan);
    }

    internal static bool TrySocialImages(out nint review)
    {
        review = 0;
        return EnableSocialPlan && EnableSocialHistory && EnableSocialImages &&
            TryOptionalExport(CapSocialPlan, "dof_social_history_review_v1", out review);
    }
}

internal sealed partial class NativeSocialPlan
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct Visit
    {
        internal int Subject, Window;
        internal float Target;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Belief
    {
        internal float Esteem, Incident, Familiarity, Entrenchment, Target;
        internal float Decay, Memory, Response;
        internal int Consistent, Status, Days, LastIncident, Forget;
    }

    private readonly List<(DiplomaticRelation Relation, int Window, long Key)> _candidates = new();
    private bool[] _alive = Array.Empty<bool>();
    private MovementState[] _movements = Array.Empty<MovementState>();
    private Visit[] _visits = Array.Empty<Visit>();
    private string[] _keys = Array.Empty<string>();

    private nint _review;
    internal bool ReviewsImages => _review != 0 && Count > 0;
    internal string KeyAt(int id) => _keys[id];
    internal Nation SubjectAt(int id) => _audiences[id];

    internal ReadOnlySpan<Visit> VisitsAt(int i)
    {
        var row = _rows[_order[i]];
        return _visits.AsSpan(row.Start, row.End - row.Start);
    }

    internal bool TryReviewImages(Span<Belief> rows, int day, int minimum) =>
        TryReviewImages(_review, rows, day, minimum);

    internal static unsafe bool TryReviewImages(nint address, Span<Belief> rows, int day, int minimum)
    {
        if (address == 0 || rows.IsEmpty) return false;
        var call = (delegate* unmanaged[Cdecl]<Belief*, int, int, int, int>)address;
        fixed (Belief* start = rows) return call(start, rows.Length, day, minimum) == rows.Length;
    }

    private bool Alive(int id, int count) => (uint)id < (uint)count && _alive[id];

    private static bool Canonical(DiplomaticRelation row, long key) =>
        row.A < row.B && (((long)row.A << 32) | (uint)row.B) == key;

    // The serial pass touches only dictionary entries. Read each relation, its
    // reasons and its two participants together on the same worker.
    private void PackCandidates(Campaign c, int n, int from, int to)
    {
        var candidates = CollectionsMarshal.AsSpan(_candidates);
        for (int i = from; i < to; i++)
        {
            var (row, window, key) = candidates[i];
            if (!Alive(row.A, n) || !Alive(row.B, n))
            {
                _edges[i] = new Edge { Flags = 128 };
                continue;
            }
            // Batching images requires at most one visit to each key in an
            // audience. A mod with noncanonical rows retains the original walk.
            if (_review != 0 && !Canonical(row, key))
            {
                _edges[i] = new Edge { Flags = uint.MaxValue };
                continue;
            }
            var edge = PackEdge(c, row, new(row.A, _movements[row.A]), new(row.B, _movements[row.B]));
            // The first seven bits are v1 stance/movement flags, bit seven
            // marks an inactive pair, the original 2048-entry window fits in 20 bits.
            edge.Flags |= (uint)window << 8;
            _edges[i] = edge;
        }
    }

    private int CollectHistory(Campaign c, int interval)
    {
        int position = -1;
        int day = c.ElapsedDays;
        _candidates.Clear();
        if (_candidates.Capacity == 0) _candidates.EnsureCapacity(Capacity(c.Relations.Count / interval));
        foreach (var entry in c.Relations)
        {
            position++;
            if ((day + (int)(entry.Key >> 32) + (int)entry.Key) % interval != 0) continue;
            _candidates.Add((entry.Value, position / SocialMemory.RelationBatchSize, entry.Key));
        }
        return _candidates.Count;
    }

    private void PackHistory(Campaign c, int n, int m)
    {
        if (_edges.Length < m) _edges = new Edge[Capacity(m)];
        if (_visits.Length < m * 2) _visits = new Visit[Capacity(m) * 2];
        DeterministicParallel.ForRange(c, 0, m, (from, to) => PackCandidates(c, n, from, to));
    }

    private static nint ImageReview(int day, int subjects, int countries)
    {
        if (day < 0 || subjects != countries) return 0;
        return NativeKernelsLoader.TrySocialImages(out var address) ? address : 0;
    }

    internal bool TryHistoryPlan(Campaign c, DenseIntTable<Nation> byId,
        Dictionary<string, Nation> subjects, int interval)
    {
        Count = 0;
        _review = 0;
        var n = c.Nations.Count;
        if (interval < 1 || !Supported(n, c.Relations.Count / interval)) return false;
        if (!NativeKernelsLoader.TrySocialHistoryPlan(out var address)) return false;
        const KernelId id = KernelId.SocialPlan;
        var pack = KernelTelemetry.Begin();
        _review = ImageReview(c.ElapsedDays, subjects.Count, n);
        if (!PrepareCountries(c, n, byId, _review != 0 ? subjects : null))
        {
            KernelTelemetry.RecordFallback(id, KernelFallbackReason.InvalidArgs, pack);
            return false;
        }
        int m = CollectHistory(c, interval);
        try
        {
            if (!Supported(n, m)) return false;
            PackHistory(c, n, m);
        }
        finally { _candidates.Clear(); }
        KernelTelemetry.EndPack(id, pack);
        return RunPlan(address, c.Defines.IdeologyOpinionWeight, n, m);
    }

    private unsafe bool RunPlan(nint address, float ideologyWeight, int n, int m)
    {
        const KernelId id = KernelId.SocialPlan;
        var call = (delegate* unmanaged[Cdecl]<Country*, int, Edge*, int, float, Range*, int*, Visit*, int>)address;
        var started = KernelTelemetry.Begin();
        int active;
        fixed (Country* countries = _countries)
        fixed (Edge* pairs = _edges)
        fixed (Range* rows = _rows)
        fixed (int* order = _order)
        fixed (Visit* visits = _visits)
            active = call(countries, n, pairs, m, ideologyWeight, rows, order, visits);
        if (active < 0 || active > n)
        {
            KernelTelemetry.RecordFallback(id, active == -2
                ? KernelFallbackReason.InvalidArgs : KernelFallbackReason.NativeError, started, m);
            return false;
        }
        Count = active;
        KernelTelemetry.RecordSuccess(id, started, m);
        return true;
    }
}
