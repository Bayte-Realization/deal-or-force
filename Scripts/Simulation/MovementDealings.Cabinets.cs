using System;
using System.Collections.Generic;
using DealOrForce.Simulation.Kernels;
using Choices = DealOrForce.Simulation.Kernels.NativeMovementDealings.Actions;
using Policy = DealOrForce.Simulation.Kernels.NativeMovementDealings.Policy;
using Proposal = DealOrForce.Simulation.Kernels.NativeMovementDealings.Proposal;
using Status = DealOrForce.Simulation.Kernels.NativeMovementDealings.Status;
using Target = DealOrForce.Simulation.Kernels.NativeMovementDealings.Target;

namespace DealOrForce.Simulation;

public static partial class MovementDealings
{
    // One country per stage. A newborn movement joins tomorrow, while a
    // movement which has already dissolved is ignored by the very next cabinet.
    internal static IEnumerable<int> AiStages(Campaign campaign)
    {
        var memory = HolderMemories.GetValue(campaign, static _ => new HolderMemory());
        var review = memory.Cabinets ??= new CabinetReview(campaign);
        if (!review.Begin()) yield break;
        int cycle = 4 * Math.Max(1, campaign.Defines.EconomyTickDays);
        try
        {
            for (int i = 0; i < campaign.Nations.Count; i++)
            {
                var country = campaign.Nations[i];
                if (!MovementRules.OnItsDay(campaign, country.Id, cycle)) continue;
                if (!review.RunsCabinet(country)) continue;
                review.Consider(country);
                yield return 0;
            }
        }
        finally { review.Finish(); }
    }

    private sealed class CabinetReview(Campaign world)
    {
        private readonly List<Nation> _roster = new(64);
        private readonly HashSet<long> _wars = new(64, PairKeyComparer.Instance);
        private readonly Dictionary<int, sbyte> _holders = new();
        private int _warRevision;
        private int[] _funded = Array.Empty<int>();
        private int _fundedSlots;
        private Target[] _targets = Array.Empty<Target>();
        private Proposal[] _proposals = Array.Empty<Proposal>();

        internal bool Begin()
        {
            _roster.Clear();
            _fundedSlots = world.Nations.Count;
            foreach (var n in world.Nations)
            {
                if (n.Id >= _fundedSlots && n.Id < 1_048_576) _fundedSlots = n.Id + 1;
                if (n.Movement is { Dissolved: false }) _roster.Add(n);
            }
            if (_roster.Count == 0) return false;
            CountSponsors();
            RefreshWars();
            return true;
        }

        internal void Finish() => _roster.Clear();

        // The count is fixed at the start of the day. A country's own action
        // ends its turn, so no later choice by that country can observe it.
        private void CountSponsors()
        {
            if (_funded.Length < _fundedSlots) _funded = new int[Math.Max(_fundedSlots, 256)];
            else Array.Clear(_funded);
            foreach (var movement in _roster)
                foreach (int id in movement.Movement.SponsoredBy.Keys)
                    if ((uint)id < (uint)_fundedSlots) _funded[id]++;
        }

        private void RefreshWars()
        {
            _warRevision = world.WarRevision;
            RebuildWarPairs(world, _wars);
        }

        internal bool RunsCabinet(Nation country) =>
            Delegation.ComputerRuns(country, Delegation.Cabinet) && country.Movement is null && world.StatesOf(country).Length > 0;

        internal void Consider(Nation country)
        {
            if (_warRevision != world.WarRevision) RefreshWars();
            _holders.Clear();
            int funded = (uint)country.Id < (uint)_fundedSlots ? _funded[country.Id] : Funded(world, country);
            var policy = new Policy(world, country, funded);
            int count = Select(policy);
            if (count < 0)
            {
                ConsiderManaged(country, policy);
                return;
            }

            var start = KernelTelemetry.Begin();
            for (int i = 0; i < count; i++)
            {
                var proposal = _proposals[i];
                ref readonly var target = ref _targets[proposal.Index];
                if (Act(country, _roster[proposal.Index], target.Opinion, proposal.Choices)) break;
            }
            KernelTelemetry.EndApply(KernelId.MovementDealings, start);
        }

        private int Select(in Policy policy)
        {
            int n = _roster.Count;
            if (n < 24 || !NativeMovementDealings.Available) return -1;
            var start = KernelTelemetry.Begin();
            if (_targets.Length < n)
            {
                _targets = new Target[n + 32];
                _proposals = new Proposal[_targets.Length];
            }
            for (int i = 0; i < n; i++) _targets[i] = Read(_roster[i], policy.Country);
            return NativeMovementDealings.Select(policy, _targets.AsSpan(0, n), _proposals, start);
        }

        private Target Read(Nation movement, int country)
        {
            if (movement.Movement is not { Dissolved: false } state) return new Target { Flags = Status.Inactive };
            var flags = state.Support.Count > 0 ? Status.HasSupport : Status.None;
            if (state.Landless && state.HeadquartersStateMapIndex < 0) flags |= Status.WithoutHeadquarters;
            return new Target
            {
                Id = movement.Id, Flags = flags,
                Opinion = Opinion(world, country, movement.Id), Legitimacy = state.Legitimacy
            };
        }

        private void ConsiderManaged(Nation country, in Policy policy)
        {
            foreach (var movement in _roster)
            {
                var target = Read(movement, country.Id);
                var choices = ManagedChoices(policy, target);
                if (choices != Choices.None && Act(country, movement, target.Opinion, choices)) return;
            }
        }

        // A single holder on our own side cancels any earlier rival. Otherwise
        // the first eligible holder, in homeland order, is the one named.
        private bool Threatened(Nation country, Nation movement, float opinion, out Nation rival)
        {
            rival = null;
            if (opinion <= -40f) return true;
            int first = -1;
            foreach (int holder in HomelandHolders(world, movement))
            {
                var status = GetHolderStatus(world, country, holder, _holders, _wars);
                if (status == 1) return true;
                if (status == 2 && first < 0) first = holder;
            }
            if (first >= 0) rival = world.NationById(first);
            return false;
        }

        private bool Act(Nation country, Nation movement, float opinion, Choices choices)
        {
            if (movement.Movement is not { Dissolved: false } state) return false;
            if (Threatened(country, movement, opinion, out var rival))
                return Oppose(country, movement, choices);
            if ((choices & ~(Choices.Designate | Choices.CrackDown)) == 0) return false;
            if (state.DesignatedBy.Contains(country.Id)) return false;
            if (rival is not null && CanBack(country, opinion))
                return BackRival(country, movement, rival, choices) || Support(country, movement, choices);
            return Relevant(country, state, opinion) && Support(country, movement, choices);
        }

        private static bool CanBack(Nation country, float opinion) =>
            opinion > -20f && (!country.IsHuman || Delegation.Holds(country, Delegation.Intelligence));

        // A mod can lower the recognition threshold below the usual 20-point
        // interest gate. Resolve the host only when it can affect the decision.
        private bool Relevant(Nation country, MovementState state, float opinion)
        {
            if (opinion <= -30f || opinion >= 20f) return true;
            if (!state.Landless) return false;
            int hq = state.HeadquartersStateMapIndex;
            return hq < 0 || MovementRules.OwnerOf(world, world.StateByMapIndex(hq)) == country;
        }

        private bool Oppose(Nation country, Nation movement, Choices choices)
        {
            if ((choices & Choices.Designate) != 0 && !EstateCouncil.BeforeMassPolitics(world))
                if (TryDealingAction(world, country, movement, "designate")) return true;
            return (choices & Choices.CrackDown) != 0 &&
                   SumFollowingSupport(world, country, movement.Movement) >= 0.3f &&
                   TryDealingAction(world, country, movement, "crack_down");
        }

        private bool BackRival(Nation country, Nation movement, Nation rival, Choices choices)
        {
            var state = movement.Movement;
            if ((choices & Choices.FundRival) != 0 && TryFund(country, movement))
            {
                DiagnosticLogs.Write("simulation",
                    $"MOVEMENT_INCITED by={country.Tag} movement={movement.Tag} against={rival.Tag} day={world.ElapsedDays}");
                return true;
            }
            return (choices & Choices.RecogniseRival) != 0 && !state.RecognisedBy.Contains(country.Id) &&
                   TryDealingAction(world, country, movement, "recognise");
        }

        private bool TryFund(Nation country, Nation movement) =>
            !movement.Movement.SponsoredBy.ContainsKey(country.Id) &&
            TryDealingAction(world, country, movement, "sponsor");

        private bool Support(Nation country, Nation movement, Choices choices)
        {
            if ((choices & Choices.Recognise) != 0 && TryDealingAction(world, country, movement, "recognise")) return true;
            if ((choices & Choices.OfferAsylum) != 0 && TryDealingAction(world, country, movement, "offer_asylum")) return true;
            return (choices & Choices.Sponsor) != 0 && TryDealingAction(world, country, movement, "sponsor");
        }
    }

    internal static Choices ManagedChoices(in Policy policy, in Target target)
    {
        if ((target.Flags & Status.Inactive) != 0) return Choices.None;
        float roll = MovementRules.Roll(policy.Seed, policy.Country, policy.Day, target.Id);
        var choices = Responses(target, roll);
        if (target.Opinion <= -40f) return choices;
        return choices | Incitement(policy, target.Opinion, roll) | Offers(policy, target, roll);
    }

    private static Choices Responses(in Target target, float roll)
    {
        var choices = Choices.None;
        if (target.Opinion <= -30f && roll < 0.08f) choices |= Choices.Designate;
        if ((target.Flags & Status.HasSupport) != 0 && roll < 0.35f) choices |= Choices.CrackDown;
        return choices;
    }

    private static Choices Incitement(in Policy policy, float opinion, float roll)
    {
        if (policy.Intelligence == 0 || !(opinion > -20f)) return Choices.None;
        var choices = Choices.None;
        if (roll < policy.FundingChance && policy.CanFund) choices |= Choices.FundRival;
        if (roll >= 1f - policy.RecognitionChance) choices |= Choices.RecogniseRival;
        return choices;
    }

    private static Choices Offers(in Policy policy, in Target target, float roll)
    {
        var choices = Choices.None;
        if (roll < 0.03f && target.Opinion >= policy.RecognitionOpinion - target.Legitimacy * 20f + 25f)
            choices |= Choices.Recognise;
        if (target.NeedsAsylum && roll < 0.25f) choices |= Choices.OfferAsylum;
        if (target.Opinion >= 60f && roll < 0.02f && policy.Treasury > 5f) choices |= Choices.Sponsor;
        return choices;
    }
}
