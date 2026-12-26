// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation.Kernels;

/// <summary>One campaign's reusable scratch for the weekly movement reviews.</summary>
internal sealed class NativeMovementUpdates
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Exile
    {
        internal int Nation, Origin, Tag, NamedAfter, HomeStart, HomeCount, Flags;
    }

    private const string Export = "dof_movement_exiles_v1";
    internal static bool Available => NativeKernelsLoader.EnableMovementPeople &&
        NativeKernelsLoader.TryOptionalExport(NativeKernelsLoader.CapMovementPeople, Export, out _);

    private const int MinimumExiles = 24;
    private readonly List<Nation> _exiles = new();
    private readonly Dictionary<string, int> _names = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _regions = new(StringComparer.Ordinal);
    private readonly Dictionary<Nation, Nation> _elders = new();
    private Exile[] _rows = Array.Empty<Exile>();
    private int[] _homes = Array.Empty<int>();
    private int[] _results = Array.Empty<int>();
    private int _revision, _count, _cycle;
    private bool _prepared;
    internal int Calls { get; private set; }

    internal static NativeMovementUpdates Begin(Campaign campaign, int cycle)
    {
        if (campaign.Nations.Count < MinimumExiles || !Available) return null;
        var review = campaign.MovementPeople.ExileReview ??= new();
        review._cycle = cycle;
        review.Invalidate();
        return review;
    }

    internal void Invalidate() => _prepared = false;

    // The step runs its own weeks in sequence. A week can still dissolve an
    // exile, return one to its territory or give a former front its final name.
    // Never use a result from before that change for the next movement.
    internal bool TryGetElder(Campaign campaign, Nation nation, out Nation elder)
    {
        if (!_prepared || _revision != campaign.MovementRevision || _count != campaign.Nations.Count)
        {
            _revision = campaign.MovementRevision;
            _count = campaign.Nations.Count;
            _prepared = true;
            _elders.Clear();
            Prepare(campaign);
        }
        return _elders.TryGetValue(nation, out elder);
    }

    private static int ClassOf(Dictionary<string, int> classes, string name)
    {
        // null remains distinct from an empty name except for the cause, where
        // SameCauseOrigin explicitly treats them as equal.
        if (name is null) return 0;
        ref var id = ref CollectionsMarshal.GetValueRefOrAddDefault(classes, name, out var exists);
        if (!exists) id = classes.Count;
        return id;
    }

    private unsafe void Prepare(Campaign campaign)
    {
        const KernelId id = KernelId.MovementSupport;
        const int government = 1, due = 2;
        if (!NativeKernelsLoader.EnableMovementPeople ||
            !NativeKernelsLoader.TryOptionalExport(NativeKernelsLoader.CapMovementPeople, Export, out var address)) return;
        var call = (delegate* unmanaged[Cdecl]<int, Exile*, int, int*, int*, int>)address;
        var timer = KernelTelemetry.Begin();
        _exiles.Clear();
        int homeCount = 0;
        foreach (var nation in campaign.Nations)
        {
            if (nation.Movement is not { Exile: true, Landless: true, Dissolved: false } state) continue;
            if (state.Id is null || state.Homeland.Count > Array.MaxLength - homeCount) return;
            homeCount += state.Homeland.Count;
            _exiles.Add(nation);
        }
        var count = _exiles.Count;
        if (count < MinimumExiles) return;
        if (_rows.Length < count)
        {
            _rows = new Exile[Math.Max(count, _rows.Length * 2)];
            _results = new int[_rows.Length];
        }
        if (_homes.Length < homeCount) _homes = new int[Math.Max(homeCount, _homes.Length * 2)];
        _names.Clear();
        _regions.Clear();
        int at = 0, requests = 0;
        for (var i = 0; i < count; i++)
        {
            var nation = _exiles[i];
            var state = nation.Movement;
            var flags = MovementFall.GovernmentInExile(state) ? government : 0;
            if (MovementRules.OnItsDay(campaign, nation.Id, _cycle)) { flags |= due; requests++; }
            _rows[i] = new Exile
            {
                Nation = nation.Id,
                Origin = ClassOf(_names, nation.GraduatedMovementId ?? ""),
                Tag = ClassOf(_names, nation.Tag),
                NamedAfter = nation.FoundNameKind == "tag" ? ClassOf(_names, nation.FoundNameId) : -1,
                HomeStart = at,
                HomeCount = state.Homeland.Count,
                Flags = flags
            };
            foreach (var home in state.Homeland) _homes[at++] = ClassOf(_regions, home);
        }
        if (requests == 0) return;
        KernelTelemetry.EndPack(id, timer);
        timer = KernelTelemetry.Begin();
        int status;
        fixed (Exile* rows = _rows)
        fixed (int* homes = _homes, results = _results)
            status = call(count, rows, homeCount, homes, results);
        if (status != 0)
        {
            KernelTelemetry.RecordFallback(id, KernelFallbackReason.NativeError, timer, count);
            return;
        }
        KernelTelemetry.RecordSuccess(id, timer, count);
        Calls++;
        timer = KernelTelemetry.Begin();
        for (var i = 0; i < count; i++)
        {
            if ((_rows[i].Flags & due) == 0) continue;
            var elder = _results[i];
            if (elder == -1) _elders[_exiles[i]] = null;
            else if ((uint)elder < (uint)count) _elders[_exiles[i]] = _exiles[elder];
        }
        KernelTelemetry.EndApply(id, timer);
    }
}
