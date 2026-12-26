// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation.Kernels;

/// <summary>One read-only projection of a cabinet's whole movement roster.
/// Every proposal keeps the original row and all possible actions. A refusal
/// may leave a later action in that row eligible.</summary>
internal static class NativeMovementDealings
{
    [Flags]
    internal enum Actions : uint
    {
        None = 0, FundRival = 1, RecogniseRival = 2,
        Designate = 4, CrackDown = 8, Recognise = 16, OfferAsylum = 32, Sponsor = 64
    }

    [Flags]
    internal enum Status : uint { None = 0, Inactive = 1, HasSupport = 2, WithoutHeadquarters = 4 }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Policy
    {
        internal int Seed, Country, Day, Intelligence;
        internal float Treasury, AnnualSubsidy, TreasuryYears;
        internal int Funded, MaxFunded;
        internal float FundingChance, RecognitionChance, RecognitionOpinion;

        internal readonly bool CanFund => Funded < MaxFunded && Treasury >= AnnualSubsidy * TreasuryYears;

        internal Policy(Campaign world, Nation actor, int funded)
        {
            var d = world.Defines;
            Seed = world.Seed;
            Country = actor.Id;
            Day = world.ElapsedDays;
            Intelligence = !actor.IsHuman || Delegation.Holds(actor, Delegation.Intelligence) ? 1 : 0;
            Treasury = actor.Treasury;
            AnnualSubsidy = d.MovementSponsorPerYear;
            TreasuryYears = d.AiIncitementTreasuryYears;
            Funded = funded;
            MaxFunded = d.AiIncitementMaxFunded;
            FundingChance = d.AiIncitementFundChance;
            RecognitionChance = d.AiIncitementRecogniseChance;
            RecognitionOpinion = d.MovementRecognitionOpinion;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Target
    {
        internal int Id;
        internal Status Flags;
        internal float Opinion, Legitimacy;

        internal readonly bool NeedsAsylum => (Flags & Status.WithoutHeadquarters) != 0 && Opinion >= 20f;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Proposal
    {
        internal int Index;
        internal Actions Choices;
    }

    private const string Export = "dof_movement_dealings_v1";

    private static bool Resolve(out nint address)
    {
        address = 0;
        return NativeKernelsLoader.EnableMovementPeople &&
            NativeKernelsLoader.TryOptionalExport(NativeKernelsLoader.CapMovementPeople, Export, out address);
    }

    internal static bool Available => Resolve(out _);

    internal static unsafe int Select(Policy policy, ReadOnlySpan<Target> targets, Span<Proposal> output, long pack)
    {
        const KernelId id = KernelId.MovementDealings;
        int n = targets.Length;
        if (n is < 1 or > 1_048_576 || n > output.Length) return -1;
        if (!Resolve(out var address)) return -1;
        var call = (delegate* unmanaged[Cdecl]<Policy*, Target*, int, Proposal*, int>)address;
        KernelTelemetry.EndPack(id, pack);
        long timer = KernelTelemetry.Begin();
        int count;
        fixed (Target* rows = targets)
        fixed (Proposal* choices = output)
            count = call(&policy, rows, n, choices);
        if ((uint)count > (uint)n)
        {
            KernelTelemetry.RecordFallback(id, KernelFallbackReason.NativeError, timer, n);
            return -1;
        }
        KernelTelemetry.RecordSuccess(id, timer, n);
        return count;
    }
}
