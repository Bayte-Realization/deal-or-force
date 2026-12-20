// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation.Kernels;

/// <summary>Numeric view of the movement census. A faith can be queried by
/// several movements before the next full build or incremental patch.</summary>
internal sealed partial class NativeMovementPeople
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Group
    {
        internal long Size;
        internal int Culture, First;
    }

    private sealed class Column
    {
        internal Group[] Groups = Array.Empty<Group>();
        internal int Build = -1;
        internal int Count;
    }

    private readonly Dictionary<List<ReligionCultureBucket>, Column> _columns = new();
    private int[] _excluded = Array.Empty<int>();
    private int[] _regions = Array.Empty<int>();
    private long[] _totals = Array.Empty<long>();
    private int _generation;
    internal int Calls { get; private set; }

    [LibraryImport(NativeKernelsLoader.LibraryName)]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe partial int dof_movement_support_v1(
        int rows, Group* groups, int classes, int* excluded, int generation, int* regions, long* totals);

    internal static bool Available => NativeKernelsLoader.EnableMovementPeople &&
        NativeKernelsLoader.HasCapability(NativeKernelsLoader.CapMovementPeople);

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal unsafe bool TryAdd(MovementRules.MovementPeopleCache cache, List<ReligionCultureBucket> buckets,
        string[] peoples, Dictionary<ScenarioState, (long Own, long Faithful)> counted)
    {
        const KernelId id = KernelId.MovementSupport;
        var timer = KernelTelemetry.Begin();
        var count = buckets.Count;
        var classes = cache.CanonicalCultures.Count;
        if (count <= 0 || classes <= 0) return false;
        if (!_columns.TryGetValue(buckets, out var column)) _columns.Add(buckets, column = new Column());
        var rows = CollectionsMarshal.AsSpan(buckets);
        if (column.Build != cache.IndexBuilds || column.Count != count)
        {
            if (column.Groups.Length < count) column.Groups = new Group[Math.Max(count, column.Groups.Length * 2)];
            int first = 0;
            for (var i = 0; i < count; i++)
            {
                ref readonly var row = ref rows[i];
                int code = MovementRules.IndexedCulture(cache, row.Culture);
                if ((uint)code >= (uint)classes)
                {
                    KernelTelemetry.RecordFallback(id, KernelFallbackReason.InvalidArgs);
                    return false;
                }
                if (i > 0 && !ReferenceEquals(row.Region, rows[first].Region)) first = i;
                column.Groups[i] = new Group { First = first, Culture = code, Size = row.Size };
            }
            column.Build = cache.IndexBuilds;
            column.Count = count;
        }

        // The index and the movement both use OrdinalIgnoreCase. A member
        // of the movement's own cultures was counted before the faith pass.
        if (_excluded.Length < classes) _excluded = new int[Math.Max(classes, _excluded.Length * 2)];
        if (++_generation == int.MaxValue) { Array.Clear(_excluded); _generation = 1; }
        foreach (var name in peoples)
            if (name != null && cache.CultureIdIgnoreCase.TryGetValue(name, out var culture))
                _excluded[culture.Id] = _generation;
        if (_regions.Length < count)
        {
            _regions = new int[Math.Max(count, _regions.Length * 2)];
            _totals = new long[_regions.Length];
        }
        KernelTelemetry.EndPack(id, timer);
        timer = KernelTelemetry.Begin();
        int written;
        fixed (Group* groups = column.Groups)
        fixed (int* excluded = _excluded, regions = _regions)
        fixed (long* totals = _totals)
            written = dof_movement_support_v1(count, groups, classes, excluded, _generation, regions, totals);
        if ((uint)written > (uint)count)
        {
            KernelTelemetry.RecordFallback(id, KernelFallbackReason.NativeError, timer);
            return false;
        }
        Calls++;
        KernelTelemetry.RecordSuccess(id, timer, count);
        timer = KernelTelemetry.Begin();
        for (int i = 0; i < written; i++)
        {
            var region = rows[_regions[i]].Region;
            ref var entry = ref CollectionsMarshal.GetValueRefOrAddDefault(counted, region, out _);
            entry.Faithful += _totals[i];
        }
        KernelTelemetry.EndApply(id, timer);
        return true;
    }
}
