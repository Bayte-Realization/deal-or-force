// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation.Kernels;

/// <summary>
/// One ordered proclamation review. Only opaque ordinal IDs and numeric
/// facts cross the ABI. A caller suspending a review keeps its own scratch,
/// never a pinned address or a pointer to a campaign.
/// </summary>
internal sealed partial class NativeFormableReview : IDisposable
{
    private static readonly string Preference =
        Environment.GetEnvironmentVariable("DOF_NATIVE_FORMABLE_REVIEW")?.ToLowerInvariant();
    internal static bool Enabled { get; set; } = Preference switch
    {
        "1" or "true" => true,
        "0" or "false" => false,
        _ => OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture == Architecture.X64
    };

    // Small founding lists rarely include enough old borders to amortize
    // selector packing. An explicit opt-in permits comparisons on any map.
    internal static bool PreferBatch(int projects) => projects >= 160 || Preference is "1" or "true";

    [StructLayout(LayoutKind.Sequential)]
    private struct Project
    {
        public int Id, Restores;
        public int SupersedesEnd, IdeologyEnd, GovernmentEnd, IdentityEnd, RegionsEnd;
        public float Stability, CostShare;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Cabinet
    {
        public int Tag, Predecessor, Ideology, Government;
        public int ProjectCount, SelectorCount, RegionCount, HistoryEnd, FactCount, HoldingCount;
        public float Stability, Gdp, Treasury, Discretionary, PriceFloor, GroundShare;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Holding
    {
        public int Map, Parent;
        public long Population;
    }

    private const KernelId Kernel = KernelId.FormableReview;
    [ThreadStatic] private static NativeFormableReview _idle;
    private nint _entry;
    private FormableNation[] _source;
    private readonly Dictionary<string, int> _symbols = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Project> _projects = new();
    private readonly List<int> _selectors = new();
    private readonly List<ushort> _regions = new();
    private readonly List<int> _facts = new();
    private readonly List<Holding> _holdings = new();
    private int[] _accepted = Array.Empty<int>();
    private bool _hasGround, _needsFamilies, _needsFaiths;

    internal static unsafe bool CompatibleLayout =>
        sizeof(Project) == 36 && sizeof(Cabinet) == 64 && sizeof(Holding) == 16;

    internal static NativeFormableReview Rent()
    {
        if (!Enabled || !CompatibleLayout ||
            !NativeKernelsLoader.TryOptionalExport(NativeKernelsLoader.CapAbiV1Base, "dof_formable_review_v1", out var entry))
            return null;
        var review = _idle ?? new NativeFormableReview();
        _idle = null;
        review._entry = entry;
        NativeKernelsLoader.TryOptionalExport(NativeKernelsLoader.CapAbiV1Base, "dof_formable_homeland_v1", out review._homeland);
        return review;
    }

    public void Dispose()
    {
        if (_entry == 0) return;
        _entry = 0;
        _homeland = 0;
        int symbols = _symbols.Count;
        Invalidate();
        // A very large one-off scenario must not set the idle footprint for
        // all future campaigns on this worker.
        if (symbols <= 16384 && _visited.Length <= 16384 && _regions.Capacity <= 131072 && _selectors.Capacity <= 32768 &&
            _projects.Capacity <= 4096 && _facts.Capacity <= 4096 && _holdings.Capacity <= 4096)
            _idle = this;
    }

    internal void Invalidate()
    {
        _source = null;
        _symbols.Clear();
        _projects.Clear();
        _selectors.Clear();
        _regions.Clear();
        _facts.Clear();
        _holdings.Clear();
        _hasGround = _needsFamilies = _needsFaiths = false;
    }

    internal int IndexAt(int i) => _accepted[i];

    /// <summary>Negative means evaluate the complete live catalogue on the host.</summary>
    internal int Select(Campaign campaign, Nation nation, FormableNation[] catalogue, float cash)
    {
        if (_entry == 0 || catalogue.Length == 0)
            return -1;

        var timer = KernelTelemetry.Begin();
        if (!ReferenceEquals(catalogue, _source))
        {
            Invalidate();
            if (!PackProjects(catalogue))
            {
                KernelTelemetry.EndPack(Kernel, timer);
                KernelTelemetry.RecordFallback(Kernel, KernelFallbackReason.InvalidArgs, elements: catalogue.Length);
                return -1;
            }
            _source = catalogue;
        }
        var cabinet = PackCabinet(campaign, nation, catalogue, cash);
        KernelTelemetry.EndPack(Kernel, timer);
        return Run(cabinet);
    }

    private unsafe int Run(Cabinet cabinet)
    {
        var call = (delegate* unmanaged[Cdecl]<Cabinet*, Project*, int*, ushort*, int*, Holding*, int*, int, int>)_entry;
        var timer = KernelTelemetry.Begin();
        int count;
        fixed (Project* projects = CollectionsMarshal.AsSpan(_projects))
        fixed (int* selectors = CollectionsMarshal.AsSpan(_selectors))
        fixed (ushort* regions = CollectionsMarshal.AsSpan(_regions))
        fixed (int* facts = CollectionsMarshal.AsSpan(_facts))
        fixed (Holding* holdings = CollectionsMarshal.AsSpan(_holdings))
        fixed (int* result = _accepted)
            count = call(&cabinet, projects, selectors, regions, facts, holdings, result, _accepted.Length);

        if ((uint)count > (uint)_projects.Count)
        {
            KernelTelemetry.RecordFallback(Kernel, KernelFallbackReason.NativeError, timer, _projects.Count);
            return -1;
        }
        KernelTelemetry.RecordSuccess(Kernel, timer, _projects.Count);
        timer = KernelTelemetry.Begin();
        int previous = -1;
        for (int i = 0; i < count; i++)
        {
            int index = _accepted[i];
            if (index <= previous || index >= _projects.Count) return -1;
            previous = index;
        }
        KernelTelemetry.EndApply(Kernel, timer);
        return count;
    }
}
