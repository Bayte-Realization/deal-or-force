// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation.Kernels;

/// <summary>One snapshot per synchronous settlement. Country tables can change
/// across yields, including in-place edits by a mod. No live pointers escape.</summary>
internal sealed partial class NativeOpinionReview
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Country
    {
        internal uint Tag;
        internal int Culture, Faith, Great;
        internal float Economy, Authority;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Pair
    {
        internal uint A, B;
        internal float Ab, Ba, Left, Right, Bonus, Base, Against, Support;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Policy
    {
        internal int Seed, Day;
        internal float Shift, Ideology, Social, Identity, Floor, Ceiling;

        internal readonly bool FiniteWeights =>
            float.IsFinite(Ideology) && float.IsFinite(Social) && float.IsFinite(Identity) &&
            float.IsFinite(Floor) && float.IsFinite(Ceiling);
    }

    [LibraryImport(NativeKernelsLoader.LibraryName)]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe partial int dof_opinion_review_v1(Policy* policy,
        Country* countries, int slots, Pair* pairs, int count, float* scores);

    private readonly Dictionary<string, int> _cultures = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _faiths = new(StringComparer.OrdinalIgnoreCase);
    private Country[] _countries = Array.Empty<Country>();
    private Policy _policy;
    private int _slots;
#if DOF_KERNEL_TELEMETRY
    internal static long Calls, Rejected;
#endif

    internal static bool Available => NativeKernelsLoader.EnableOpinionReview &&
        NativeKernelsLoader.EnableDiplomacyDefault && NativeKernelsLoader.HasCapability(NativeKernelsLoader.CapOpinionReview);

    // Once realignment starts the managed scorer mixes two tags and three
    // epochs per pair. For smaller workloads keep the original vector code.
    internal static bool UseFor(int day, int pairs, int slots) =>
        (Force || day > 365 && pairs >= Math.Max(256, slots)) && Available;

#if DOF_KERNEL_TELEMETRY
    internal static bool Force { get; set; }
#else
    private const bool Force = false;
#endif

    internal bool Begin(Campaign campaign, GlobalEraRegime? regime)
    {
        var d = campaign.Defines;
        _slots = campaign.Nations.Count;
        if (_slots is < 1 or > 1048576) return false;
        _policy = new Policy
        {
            Seed = campaign.Seed, Day = campaign.ElapsedDays,
            Shift = regime.HasValue ? GeopoliticalCycle.RealignmentShift(regime.Value) : 0f,
            Ideology = d.IdeologyOpinionWeight, Social = d.SocialOpinionWeight,
            Identity = d.IdentityOpinionWeight, Floor = d.ThirdPartyOpinionFloor, Ceiling = d.ThirdPartyOpinionCeiling
        };
        if (!_policy.FiniteWeights) return false;
        // A newly founded country should not force another copy of a late
        // campaign's country table. Refresh only the active prefix below.
        if (_countries.Length < _slots) _countries = new Country[(_slots + 63) & ~63];
        _cultures.Clear();
        _faiths.Clear();
        return true;
    }

    private static int Code(Dictionary<string, int> names, string name)
    {
        if (string.IsNullOrEmpty(name)) return 0;
        ref int code = ref CollectionsMarshal.GetValueRefOrAddDefault(names, name, out bool found);
        if (!found) code = names.Count;
        return code;
    }

    internal bool Put(Nation n, IdeologyDefinition ideology, bool great)
    {
        // The managed path handles arbitrary Unicode ordering, absent tags and longer mod tags.
        uint tag = NativeDiplomacyKernels.PackAsciiTag(n.Tag);
        if ((uint)n.Id >= (uint)_slots || tag == 0) return false;
        _countries[n.Id] = new Country
        {
            Tag = tag, Great = great ? 1 : 0, Economy = ideology.Economic, Authority = ideology.Authority,
            Culture = Code(_cultures, n.DeclaredCulture),
            Faith = Code(_faiths, StateIdentity.CanonicalFaith(n.DeclaredReligion))
        };
        return true;
    }

    // The v2 settlement uses compact records for just the reasons in this
    // worker's chunk. A missing export keeps the v1 scorer and the ordinary
    // managed reason pass available on older desktop and phone builds.
    [StructLayout(LayoutKind.Sequential)]
    internal struct Reason
    {
        internal float Opinion, Scale;
        internal int Stacks, Granted, Expires, Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Segment
    {
        internal int End, Kept;
    }

    private const int MaxTerms = 65_536;

    internal readonly record struct Settlement(
        List<(DiplomaticRelation Relation, Nation Left, Nation Right)> Rows, Pair[] Pairs, float[] Scores)
    {
        internal int Count => Rows.Count;
    }

    internal sealed class ReasonBatch
    {
        internal readonly Segment[] Segments;
        internal Reason[] Terms;
        internal int[] Survivors;

        internal ReasonBatch(int count)
        {
            Segments = new Segment[count];
            Terms = new Reason[count * 2];
            Survivors = new int[Terms.Length];
        }

        private void Reserve(int needed)
        {
            if (needed <= Terms.Length) return;
            Terms = new Reason[Math.Max(needed, Math.Min(MaxTerms, Terms.Length * 2))];
            Survivors = new int[Terms.Length];
        }

        private static Reason Pack(OpinionReason reason)
        {
            OpinionCatalog.TryFind(reason.Id, out var item);
            return new Reason
            {
                Opinion = item.Opinion, Scale = reason.Scale, Stacks = reason.Stacks,
                Granted = reason.GrantedDay, Expires = reason.ExpiresDay,
                Flags = (item.Decays && item.Days > 0 ? 1 : 0) | (item.ThirdParty ? 2 : 0)
            };
        }

        internal bool TryPack(in Settlement input, int total)
        {
            if (input.Count > Segments.Length) return false;
            Reserve(total);
            var rows = CollectionsMarshal.AsSpan(input.Rows);
            int next = 0;
            for (int i = 0; i < rows.Length; i++)
            {
                var reasons = CollectionsMarshal.AsSpan(rows[i].Relation.Reasons);
                if (reasons.Length > total - next) return false;
                foreach (var reason in reasons) Terms[next++] = Pack(reason);
                Segments[i].End = next;
            }
            return next == total;
        }

        // Survivor offsets are local to the row. Preserve the original objects,
        // including repeated references from saves.
        internal void Prune(in Settlement input)
        {
            var rows = CollectionsMarshal.AsSpan(input.Rows);
            int first = 0;
            for (int i = 0; i < rows.Length; i++)
            {
                ref readonly var segment = ref Segments[i];
                var reasons = rows[i].Relation.Reasons;
                if (segment.Kept < reasons.Count)
                    Compact(reasons, first, segment.Kept);
                first = segment.End;
            }
        }

        private void Compact(List<OpinionReason> reasons, int first, int kept)
        {
            for (int j = 0; j < kept; j++)
            {
                int original = Survivors[first + j];
                if (original != j) reasons[j] = reasons[original];
            }
            reasons.RemoveRange(kept, reasons.Count - kept);
        }
    }

    private static bool ResolveSettlement(out nint address)
    {
        address = 0;
        return NativeKernelsLoader.EnableDiplomacyDefault && NativeKernelsLoader.EnableOpinionReview &&
            NativeKernelsLoader.TryOptionalExport(NativeKernelsLoader.CapOpinionReview, "dof_opinion_settle_v2", out address);
    }

    internal static bool SettlementAvailable => ResolveSettlement(out _);

    private bool CanScore(int count, Pair[] pairs, float[] scores) =>
        _slots > 0 && count is > 0 and <= 16384 && count <= pairs.Length && count <= scores.Length;

    internal bool TrySettle(ref ReasonBatch batch, in Settlement input, int total, long packStart)
    {
        // Stream oversized mod lists through the managed path. Old DLLs with
        // only the v1 scorer do not need a reason buffer.
        if (!CanScore(input.Count, input.Pairs, input.Scores) || (uint)total > MaxTerms) return false;
        if (!ResolveSettlement(out var address)) return false;
        batch ??= new ReasonBatch(Math.Min(input.Pairs.Length, 16384));
        if (!batch.TryPack(input, total)) return false;
        KernelTelemetry.EndPack(KernelId.OpinionReview, packStart);
        var timer = KernelTelemetry.Begin();
        int dropped = InvokeSettlement(address, batch, input, total);
        if (!Record((uint)dropped <= (uint)total, timer, input.Count)) return false;
        if (dropped == 0) return true;
        timer = KernelTelemetry.Begin();
        batch.Prune(input);
        KernelTelemetry.EndApply(KernelId.OpinionReview, timer);
        return true;
    }

    private unsafe int InvokeSettlement(nint address, ReasonBatch batch, in Settlement input, int total)
    {
        var policy = _policy;
        var call = (delegate* unmanaged[Cdecl]<Policy*, Country*, int, Pair*, int, Segment*,
            Reason*, int, int*, float*, int>)address;
        fixed (Country* nations = _countries)
        fixed (Pair* pairs = input.Pairs)
        fixed (Segment* blocks = batch.Segments)
        fixed (Reason* flat = batch.Terms)
        fixed (int* survivors = batch.Survivors)
        fixed (float* output = input.Scores)
            return call(&policy, nations, _slots, pairs, input.Count, blocks, flat, total, survivors, output);
    }

    internal unsafe bool TryScore(Pair[] pairs, int count, float[] scores)
    {
        if (!CanScore(count, pairs, scores)) return false;
        var policy = _policy;
        var start = KernelTelemetry.Begin();
        int rc;
        fixed (Country* nations = _countries)
        fixed (Pair* input = pairs)
        fixed (float* output = scores)
            rc = dof_opinion_review_v1(&policy, nations, _slots, input, count, output);
        return Record(rc == 0, start, count);
    }

    private static bool Record(bool ok, long start, int count)
    {
        if (ok)
        {
#if DOF_KERNEL_TELEMETRY
            System.Threading.Interlocked.Increment(ref Calls);
#endif
            KernelTelemetry.RecordSuccess(KernelId.OpinionReview, start, count);
        }
        else
        {
#if DOF_KERNEL_TELEMETRY
            System.Threading.Interlocked.Increment(ref Rejected);
#endif
            KernelTelemetry.RecordFallback(KernelId.OpinionReview, KernelFallbackReason.NativeError, start, count);
        }
        return ok;
    }
}
