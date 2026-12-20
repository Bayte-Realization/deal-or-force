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
        if (_slots is < 1 or > 1048576 || !float.IsFinite(d.SocialOpinionWeight) ||
            !float.IsFinite(d.IdentityOpinionWeight) || !float.IsFinite(d.IdeologyOpinionWeight) ||
            !float.IsFinite(d.ThirdPartyOpinionFloor) || !float.IsFinite(d.ThirdPartyOpinionCeiling)) return false;
        if (_countries.Length < _slots) _countries = new Country[_slots];
        _cultures.Clear();
        _faiths.Clear();
        _policy = new Policy
        {
            Seed = campaign.Seed, Day = campaign.ElapsedDays,
            Shift = regime.HasValue ? GeopoliticalCycle.RealignmentShift(regime.Value) : 0f,
            Ideology = d.IdeologyOpinionWeight, Social = d.SocialOpinionWeight,
            Identity = d.IdentityOpinionWeight, Floor = d.ThirdPartyOpinionFloor, Ceiling = d.ThirdPartyOpinionCeiling
        };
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
        if ((uint)n.Id >= (uint)_slots || n.Tag is not { Length: >= 1 and <= 4 }) return false;
        uint tag = 0;
        for (int i = 0; i < n.Tag.Length; i++)
        {
            int c = n.Tag[i];
            if (c is <= 0 or > 127) return false;
            if (c is >= 'a' and <= 'z') c -= 32;
            tag |= (uint)c << (24 - i * 8);
        }
        _countries[n.Id] = new Country
        {
            Tag = tag, Great = great ? 1 : 0, Economy = ideology.Economic, Authority = ideology.Authority,
            Culture = Code(_cultures, n.DeclaredCulture),
            Faith = Code(_faiths, StateIdentity.CanonicalFaith(n.DeclaredReligion))
        };
        return true;
    }

    internal unsafe bool TryScore(Pair[] pairs, int count, float[] scores)
    {
        if (count is < 1 or > 16384 || count > pairs.Length || count > scores.Length || _slots < 1) return false;
        var policy = _policy;
        var start = KernelTelemetry.Begin();
        int rc;
        fixed (Country* nations = _countries)
        fixed (Pair* input = pairs)
        fixed (float* output = scores)
            rc = dof_opinion_review_v1(&policy, nations, _slots, input, count, output);
        if (rc == 0)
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
        return rc == 0;
    }
}
